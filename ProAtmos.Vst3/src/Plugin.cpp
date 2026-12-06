#include "Dsp.hpp"
#include "Editor.hpp"
#include "base/source/fstreamer.h"
#include "pluginterfaces/base/ibstream.h"
#include "pluginterfaces/vst/ivstmessage.h"
#include "pluginterfaces/vst/ivstparameterchanges.h"
#include "public.sdk/source/vst/vstaudioeffect.h"
#include "public.sdk/source/vst/vsteditcontroller.h"
#include "public.sdk/source/main/pluginfactory_constexpr.h"

#include <atomic>
#include <cmath>
#include <cstring>
#include <fstream>
#include <limits>
#include <memory>
#include <mutex>
#include <string>

namespace proatmos {
using namespace Steinberg;
using namespace Steinberg::Vst;

static DECLARE_UID(processorId, 0x67279B04, 0xD97740FA, 0x8B6DA88E, 0x817D635D)
static DECLARE_UID(controllerId, 0x0090D925, 0xCE4E4F30, 0x837FF43F, 0x1829CABD)
constexpr ParamID bypassId = 0;
constexpr int32 stateMagic = 0x534D4150;
constexpr int32 stateVersion = 1;
constexpr char importMessage[] = "ProAtmos.ImportProfile";
constexpr char profileAttribute[] = "profile";

struct State {
    std::string json;
    bool bypass{};

    bool read(IBStream* input) {
        if (!input) return false;
        IBStreamer stream(input, kLittleEndian);
        int32 magic = 0, version = 0, storedBypass = 0, length = 0;
        if (!stream.readInt32(magic) || magic != stateMagic ||
            !stream.readInt32(version) || version != stateVersion ||
            !stream.readInt32(storedBypass) || (storedBypass != 0 && storedBypass != 1) ||
            !stream.readInt32(length) || length < 0 || static_cast<std::size_t>(length) > maximumProfileBytes)
            return false;
        bypass = storedBypass != 0;
        json.resize(length);
        return length == 0 || stream.readRaw(json.data(), length) == length;
    }

    bool write(IBStream* output) const {
        if (!output) return false;
        IBStreamer stream(output, kLittleEndian);
        const auto length = static_cast<int32>(json.size());
        return stream.writeInt32(stateMagic) && stream.writeInt32(stateVersion) &&
            stream.writeInt32(bypass ? 1 : 0) && stream.writeInt32(length) &&
            (length == 0 || stream.writeRaw(json.data(), length) == length);
    }
};

class Processor final : public AudioEffect {
    struct Engine {
        Engine(const Profile& profile, double rate) : dsp(profile, rate) {}
        StereoDsp dsp;
        Engine* next{};
    };

public:
    Processor() { setControllerClass(controllerId); }
    ~Processor() override {
        delete configured.exchange(nullptr);
        delete active;
        reclaimEngines();
    }

    static FUnknown* make(void*) { return static_cast<IAudioProcessor*>(new Processor); }

    tresult PLUGIN_API initialize(FUnknown* context) override {
        const auto result = AudioEffect::initialize(context);
        if (result != kResultOk) return result;
        addAudioInput(STR16("Stereo In"), SpeakerArr::kStereo);
        addAudioOutput(STR16("Stereo Out"), SpeakerArr::kStereo);
        return kResultOk;
    }

    tresult PLUGIN_API setBusArrangements(SpeakerArrangement* inputs, int32 inputCount,
        SpeakerArrangement* outputs, int32 outputCount) override {
        if (inputCount != 1 || outputCount != 1 || !inputs || !outputs ||
            inputs[0] != SpeakerArr::kStereo || outputs[0] != SpeakerArr::kStereo)
            return kResultFalse;
        return AudioEffect::setBusArrangements(inputs, inputCount, outputs, outputCount);
    }

    tresult PLUGIN_API canProcessSampleSize(int32 size) override {
        return size == kSample32 || size == kSample64 ? kResultTrue : kResultFalse;
    }

    tresult PLUGIN_API setupProcessing(ProcessSetup& setup) override {
        if (!(setup.sampleRate >= 8000 && setup.sampleRate <= 768000) ||
            canProcessSampleSize(setup.symbolicSampleSize) != kResultTrue)
            return kResultFalse;
        try {
            std::lock_guard lock(control);
            auto prepared = std::make_unique<Engine>(profile, setup.sampleRate);
            const auto result = AudioEffect::setupProcessing(setup);
            if (result != kResultOk) return result;
            rate = setup.sampleRate;
            install(std::move(prepared));
            tail.store(static_cast<uint32>(std::ceil(rate * 0.1)), std::memory_order_relaxed);
            return kResultOk;
        } catch (...) {
            return kInternalError;
        }
    }

    uint32 PLUGIN_API getLatencySamples() override { return static_cast<uint32>(roomBlock); }
    uint32 PLUGIN_API getTailSamples() override { return tail.load(std::memory_order_relaxed) + getLatencySamples(); }

    tresult PLUGIN_API setProcessing(TBool processing) override {
        if (processing) {
            delay.fill({});
            delayIndex = 0;
            if (active) active->dsp.reset();
        }
        return kResultOk;
    }

    tresult PLUGIN_API process(ProcessData& data) override {
        if (auto* engine = configured.exchange(nullptr, std::memory_order_acq_rel)) {
            if (active) retire(active);
            active = engine;
        }
        auto* changes = data.inputParameterChanges;
        IParamValueQueue* queue = nullptr;
        if (changes) {
            for (int32 i = 0; i < changes->getParameterCount(); ++i) {
                auto* item = changes->getParameterData(i);
                if (item && item->getParameterId() == bypassId) queue = item;
            }
        }
        bool bypassSnapshot = bypass.load(std::memory_order_relaxed);
        if (data.numSamples > 0 && data.numInputs == 1 && data.numOutputs == 1 &&
            data.inputs && data.outputs && data.inputs[0].numChannels == 2 && data.outputs[0].numChannels == 2) {
            if (data.symbolicSampleSize == kSample32)
                render(data, data.inputs[0].channelBuffers32, data.outputs[0].channelBuffers32, queue, bypassSnapshot);
            else if (data.symbolicSampleSize == kSample64)
                render(data, data.inputs[0].channelBuffers64, data.outputs[0].channelBuffers64, queue, bypassSnapshot);
            else
                return kInvalidArgument;
        } else if (queue && queue->getPointCount() > 0) {
            int32 offset = 0;
            ParamValue value = 0;
            if (queue->getPoint(queue->getPointCount() - 1, offset, value) == kResultTrue)
                bypassSnapshot = value > 0.5;
        }
        if (queue) bypass.store(bypassSnapshot, std::memory_order_relaxed);
        return kResultOk;
    }

    tresult PLUGIN_API getState(IBStream* output) override {
        try {
            std::lock_guard lock(control);
            return State{json, bypass.load(std::memory_order_relaxed)}.write(output) ? kResultOk : kResultFalse;
        } catch (...) {
            return kInternalError;
        }
    }

    tresult PLUGIN_API setState(IBStream* input) override {
        try {
            State next;
            if (!next.read(input) || !setProfile(next.json)) return kResultFalse;
            bypass.store(next.bypass, std::memory_order_relaxed);
            return kResultOk;
        } catch (...) {
            return kInternalError;
        }
    }

    tresult PLUGIN_API notify(IMessage* message) override {
        if (!message || !message->getMessageID() || std::strcmp(message->getMessageID(), importMessage) != 0)
            return AudioEffect::notify(message);
        try {
            const void* input = nullptr;
            uint32 length = 0;
            auto* attributes = message->getAttributes();
            if (!attributes || attributes->getBinary(profileAttribute, input, length) != kResultTrue ||
                !input || length == 0 || length > maximumProfileBytes)
                return kResultFalse;
            return setProfile(std::string_view(static_cast<const char*>(input), length)) ? kResultOk : kResultFalse;
        } catch (...) {
            return kInternalError;
        }
    }

private:
    template <class Sample>
    void render(ProcessData& data, Sample** input, Sample** output, IParamValueQueue* queue, bool& isBypassed) noexcept {
        if (!input || !output || !input[0] || !input[1] || !output[0] || !output[1]) return;
        const auto inputSilent = data.inputs[0].silenceFlags;
        uint64 outputSilent = 3;
        const int32 count = queue ? queue->getPointCount() : 0;
        int32 point = 0, offset = 0;
        ParamValue value = 0;
        bool available = point < count && queue->getPoint(point, offset, value) == kResultTrue;
        for (int32 frame = 0; frame < data.numSamples; ++frame) {
            while (available && offset <= frame) {
                isBypassed = value > 0.5;
                available = ++point < count && queue->getPoint(point, offset, value) == kResultTrue;
            }
            const double left = (inputSilent & 1) ? 0 : input[0][frame];
            const double right = (inputSilent & 2) ? 0 : input[1][frame];
            const Stereo in{std::isfinite(left) ? left : 0, std::isfinite(right) ? right : 0};
            const Stereo dry = delay[delayIndex];
            delay[delayIndex] = in;
            delayIndex = (delayIndex + 1) % delay.size();
            const auto wet = active ? active->dsp.process(in, dry) : dry;
            const auto result = isBypassed ? dry : wet;
            output[0][frame] = checkedSample<Sample>(result.left);
            output[1][frame] = checkedSample<Sample>(result.right);
            if (output[0][frame] != 0) outputSilent &= ~uint64{1};
            if (output[1][frame] != 0) outputSilent &= ~uint64{2};
        }
        data.outputs[0].silenceFlags = outputSilent;
    }

    template <class Sample>
    static Sample checkedSample(double value) noexcept {
        return std::abs(value) <= std::numeric_limits<Sample>::max() ? static_cast<Sample>(value) : 0;
    }

    bool setProfile(std::string_view text) {
        auto parsed = text.empty() ? std::optional<Profile>(Profile{}) : parseProfile(text);
        if (!parsed) return false;
        std::string snapshot(text);
        std::lock_guard lock(control);
        auto prepared = std::make_unique<Engine>(*parsed, rate);
        json = std::move(snapshot);
        profile = std::move(*parsed);
        install(std::move(prepared));
        return true;
    }

    void install(std::unique_ptr<Engine> next) noexcept {
        delete configured.exchange(next.release(), std::memory_order_acq_rel);
        reclaimEngines();
    }

    void retire(Engine* engine) noexcept {
        auto* head = retired.load(std::memory_order_relaxed);
        do {
            engine->next = head;
        } while (!retired.compare_exchange_weak(head, engine, std::memory_order_release, std::memory_order_relaxed));
    }

    void reclaimEngines() noexcept {
        auto* engine = retired.exchange(nullptr, std::memory_order_acquire);
        while (engine) {
            auto* next = engine->next;
            delete engine;
            engine = next;
        }
    }

    std::mutex control;
    std::atomic<Engine*> configured{}, retired{};
    Engine* active{};
    std::atomic<bool> bypass{};
    std::atomic<uint32> tail{4800};
    std::string json;
    Profile profile;
    double rate{48000};
    std::array<Stereo, roomBlock> delay{};
    std::size_t delayIndex{};
};

class Controller final : public EditController {
public:
    static FUnknown* make(void*) { return static_cast<IEditController*>(new Controller); }

    tresult PLUGIN_API initialize(FUnknown* context) override {
        const auto result = EditController::initialize(context);
        if (result != kResultOk) return result;
        parameters.addParameter(STR16("Bypass"), nullptr, 1, 0,
            ParameterInfo::kCanAutomate | ParameterInfo::kIsBypass, bypassId);
        return kResultOk;
    }

    tresult PLUGIN_API setComponentState(IBStream* input) override {
        try {
            State state;
            if (!state.read(input)) return kResultFalse;
            snapshotLoaded = !state.json.empty();
            return setParamNormalized(bypassId, state.bypass ? 1 : 0);
        } catch (...) {
            return kInternalError;
        }
    }

    IPlugView* PLUGIN_API createView(FIDString name) override {
        if (!name || std::strcmp(name, ViewType::kEditor) != 0) return nullptr;
        return createProfileEditor([self = IPtr<Controller>(this)](const auto& file) { return self->load(file); },
            getHostContext(), snapshotLoaded);
    }

private:
    bool load(const std::filesystem::path& file) {
        try {
            std::ifstream input(file, std::ios::binary | std::ios::ate);
            const auto length = input.tellg();
            if (!input || length <= 0 || length > static_cast<std::streamoff>(maximumProfileBytes))
                return false;
            std::string json(static_cast<std::size_t>(length), '\0');
            input.seekg(0);
            if (!input.read(json.data(), length) || input.peek() != std::char_traits<char>::eof() || !parseProfile(json))
                return false;
            const auto message = owned(allocateMessage());
            if (!message || !message->getAttributes()) return false;
            message->setMessageID(importMessage);
            if (message->getAttributes()->setBinary(profileAttribute, json.data(), static_cast<uint32>(json.size())) != kResultTrue)
                return false;
            if (sendMessage(message) != kResultOk) return false;
            snapshotLoaded = true;
            setDirty(true);
            return true;
        } catch (...) {
            return false;
        }
    }

    bool snapshotLoaded{};
};

}

BEGIN_FACTORY_DEF("Pro-Atmos contributors", "", "", 2)

DEF_CLASS(proatmos::processorId, Steinberg::PClassInfo::kManyInstances,
    kVstAudioEffectClass, "Pro-Atmos", Steinberg::Vst::kDistributable, "Fx|EQ|Spatial",
    PROATMOS_VERSION, kVstVersionString, proatmos::Processor::make, nullptr)

DEF_CLASS(proatmos::controllerId, Steinberg::PClassInfo::kManyInstances,
    kVstComponentControllerClass, "Pro-Atmos Controller", 0, "",
    PROATMOS_VERSION, kVstVersionString, proatmos::Controller::make, nullptr)

END_FACTORY

bool InitModule() { return true; }
bool DeinitModule() { return true; }
