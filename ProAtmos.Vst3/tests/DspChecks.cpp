#include "Dsp.hpp"
#include "RoomKernels.hpp"

#include <algorithm>
#include <cmath>
#include <iostream>
#include <numbers>
#include <stdexcept>
#include <string>

namespace {
using namespace proatmos;

void check(bool condition, const char* message) {
    if (!condition) throw std::runtime_error(message);
}

void checkGainAndRouting() {
    Profile settings;
    settings.gainDb = 3;
    settings.usePostProcessingGain = true;
    settings.userBands.push_back({BandType::Peak, 1000, -6, 1, BandChannel::Right, true});
    StereoDsp dsp(settings, 48000);
    double input = 0, left = 0, right = 0;
    for (int i = 0; i < 48000; ++i) {
        const double value = 0.1 * std::sin(i * std::numbers::pi_v<double> / 24);
        const auto out = dsp.process({value, value}, {});
        if (i < 24000) continue;
        input += value * value;
        left += out.left * out.left;
        right += out.right * out.right;
    }
    check(std::abs(10 * std::log10(left / input) - 3) < 0.0001, "Left post gain matches +3 dB");
    check(std::abs(10 * std::log10(right / input) + 3) < 0.0001, "Right EQ matches -6 dB before +3 dB gain");
    dsp.reset();
    for (std::size_t i = 0; i < roomBlock; ++i) {
        const auto out = dsp.process({}, {});
        check(out.left == 0 && out.right == 0, "Reset clears EQ state");
    }
}

void checkImpulse(int style, int depth, int rate) {
    using namespace ProAtmos::RoomKernels;
    const KernelSet* set = nullptr;
    for (const auto& candidate : sets)
        if (candidate.sampleRate == rate && candidate.style == style) set = &candidate;
    check(set != nullptr, "Requested reference kernel exists");
    Profile settings;
    settings.spatial = true;
    settings.depthPercent = depth;
    settings.roomStyle = static_cast<RoomStyle>(style);
    StereoDsp dsp(settings, rate);
    const double k = depth / 50.0;
    const double bound = k < 1 ? (1 - k) * set->baseBound + k * ceiling :
        (2 - k) * ceiling + (k - 1) * set->deepBound;
    const double trim = k == 1 ? 1 : std::min(1.0, ceiling / bound);
    for (const bool inputLeft : {true, false}) {
        dsp.reset();
        for (std::size_t i = 0; i < set->ll.size() + 2 * roomBlock; ++i) {
            const auto response = dsp.process({i == 0 && inputLeft ? 1.0 : 0.0, i == 0 && !inputLeft ? 1.0 : 0.0}, {});
            double left = 0, right = 0;
            if (i >= roomBlock && i - roomBlock < set->ll.size()) {
                const auto frame = i - roomBlock;
                const double cross = set->cross[frame];
                const double same = (frame == static_cast<std::size_t>(set->arrival) ? set->scale : 0) - cross;
                left = trim * (inputLeft ? (1 - k) * same + k * set->ll[frame] : (1 - k) * cross + k * set->rl[frame]);
                right = trim * (inputLeft ? (1 - k) * cross + k * set->lr[frame] : (1 - k) * same + k * set->rr[frame]);
            }
            check(std::abs(response.left - left) < 1e-10 && std::abs(response.right - right) < 1e-10,
                "Partitioned room convolution matches the generated reference and preserves latency");
        }
    }
}

void checkProfile() {
    constexpr std::string_view valid = R"({"Version":1,"Effects":{"Spatial":false,"GainDb":-3,"BassDb":-4,"MidDb":0,"TrebleDb":1,"Crossfeed":true,"Bands":null,"DepthPercent":50,"UseLegacyHeadroom":true},"Headphones":null})";
    const auto settings = parseProfile(valid);
    check(settings && settings->crossfeed && settings->gainDb == -3 && settings->userBands.size() == 3,
        "Loads an exported desktop profile");
    check(!parseProfile(R"({"Version":1,"Version":1})"), "Rejects duplicate keys");
    check(!parseProfile(std::string(maximumProfileBytes + 1U, ' ')), "Rejects oversize profiles");
}

double measure(const Profile& profile, double frequency, double rate) {
    StereoDsp dsp(profile, rate);
    double input = 0, output = 0;
    for (int i = 0; i < static_cast<int>(rate); ++i) {
        const double value = 0.1 * std::sin(i * 2 * std::numbers::pi_v<double> * frequency / rate);
        const auto result = dsp.process({value, value}, {value, value});
        if (i < rate / 2) continue;
        input += value * value;
        output += result.left * result.left;
    }
    return 10 * std::log10(output / input);
}

std::string exportFixture(int version, int strength, bool approximate, double bass, BandType type) {
    return "{\"Version\":" + std::to_string(version) +
        R"(,"Effects":{"Spatial":false,"GainDb":0,"BassDb":0,"MidDb":0,"TrebleDb":0,"Crossfeed":false,"Bands":null,"DepthPercent":50,"UseLegacyHeadroom":true)" +
        (version == 2 ? ",\"HeadphoneBassDb\":" + std::to_string(bass) : "") +
        R"(},"Headphones":{"Model":"beyerdynamic CUSTOM ONE PRO","Pads":)" + (approximate ? "2" : "1") +
        R"(,"LeftSlider":4,"RightSlider":4,"Correction":{"Id":"beyerdynamic:custom_one_pro::autoeq_innerfidelity_step_4","Revision":"fixture","PreampDb":-4,"Bands":[{"Type":)" +
        std::to_string(static_cast<int>(type)) + R"(,"FrequencyHz":3000,"GainDb":0,"Q":0.8}] )" +
        (version == 2 ? ",\"StrengthPercent\":" + std::to_string(strength) +
            ",\"ApproximateMatch\":" + (approximate ? "true" : "false") : "") +
        "}}}";
}

void checkHeadphoneStrength() {
    for (const BandType type : {BandType::LowPass, BandType::HighPass}) {
        const auto legacy = parseProfile(exportFixture(1, 100, false, 0, type));
        check(legacy.has_value(), "Reads original v1 DAW profile");
        for (const double rate : {44100, 48000, 96000}) {
            for (const int strength : {0, 25, 50, 100}) {
                const auto profile = parseProfile(exportFixture(2, strength, true, 0, type));
                check(profile.has_value(), "Reads approximate v2 profile matching physical slider position");
                for (const double frequency : {300.0, 3000.0, 12000.0}) {
                    constexpr double q = 0.8;
                    const double ratio = std::tan(std::numbers::pi_v<double> * frequency / rate) /
                        std::tan(std::numbers::pi_v<double> * 3000 / rate);
                    const double squared = ratio * ratio;
                    const double numerator = type == BandType::LowPass ? 1 : squared * squared;
                    const double full = numerator / ((1 - squared) * (1 - squared) + squared / (q * q));
                    const double floor = 1 - strength / 100.0;
                    const double expected = -4 * strength / 100.0 +
                        10 * std::log10(floor * floor + (1 - floor * floor) * full);
                    check(std::abs(measure(*profile, frequency, rate) - expected) < 0.0001,
                        "Measured partial high/low cut response and author's gain match independent prediction");
                }
            }
            const auto full = parseProfile(exportFixture(2, 100, false, 0, type));
            check(full && measure(*full, 1500, rate) == measure(*legacy, 1500, rate),
                "Full v2 correction keeps original v1 processing exactly");
        }
    }
    const auto bassOnly = parseProfile(exportFixture(2, 0, true, 6, BandType::LowPass));
    check(bassOnly && bassOnly->headphoneBands.size() == 1 && bassOnly->headphonePreampDb == 0,
        "Bass remains independent of bypassed model and original trim");
    const double low = measure(*bassOnly, 10, 48000);
    const double high = measure(*bassOnly, 12000, 48000);
    check(low > -0.03 && low <= 0.00001 && std::abs(low - high - 6) < 0.01,
        "Deep bass uses an 80 Hz shelf with digital headroom");

    check(!parseProfile(exportFixture(2, 101, true, 0, BandType::LowPass)), "Rejects excessive strength");
    check(!parseProfile(exportFixture(2, 25, true, 7, BandType::LowPass)), "Rejects excessive bass");
    auto otherPosition = exportFixture(2, 25, true, 0, BandType::LowPass);
    const auto slider = otherPosition.find("\"RightSlider\":4") + sizeof("\"RightSlider\":") - 1;
    otherPosition[slider] = '3';
    check(!parseProfile(otherPosition), "Approximate matching preserves physical slider setting");
}
}

int main() {
    try {
        checkProfile();
        checkHeadphoneStrength();
        checkGainAndRouting();
        for (const auto rate : {44100, 48000, 96000, 384000})
            for (const auto style : {0, 1})
                for (const auto depth : {0, 31, 50, 84, 100})
                    checkImpulse(style, depth, rate);
        std::cout << "VST3 DSP checks passed\n";
        return 0;
    } catch (const std::exception& failure) {
        std::cerr << failure.what() << '\n';
        return 1;
    }
}
