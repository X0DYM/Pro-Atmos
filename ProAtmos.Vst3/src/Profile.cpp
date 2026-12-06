#include "Profile.hpp"

#include <nlohmann/json.hpp>

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <initializer_list>
#include <set>
#include <string>

namespace proatmos {
namespace {

using Json = nlohmann::json;

constexpr int maximumBandsPerChannel = 32;
constexpr int maximumDepth = 24;
constexpr std::array supportedChannels{0, 1, 2, 4, 8, 16, 32, 64, 128, 256, 512, 1024, 2048,
                                       4096, 8192, 16384, 32768, 65536, 131072};

struct InvalidProfile {};

void require(bool valid)
{
    if (!valid)
        throw InvalidProfile{};
}

void fields(const Json& object, std::initializer_list<std::string_view> names)
{
    require(object.is_object());
    for (auto item = object.begin(); item != object.end(); ++item)
        require(std::find(names.begin(), names.end(), item.key()) != names.end());
}

const Json& optional(const Json& object, std::string_view name, const Json& fallback)
{
    auto it = object.find(name);
    return it == object.end() ? fallback : *it;
}

const Json& nullable(const Json& object, std::string_view name)
{
    static const Json null;
    return optional(object, name, null);
}

double number(const Json& value, double minimum, double maximum)
{
    require(value.is_number());
    const double result = value.get<double>();
    require(std::isfinite(result) && result >= minimum && result <= maximum);
    return result;
}

int integer(const Json& value, int minimum, int maximum)
{
    require(value.is_number_integer());
    return static_cast<int>(number(value, minimum, maximum));
}

bool flag(const Json& value)
{
    require(value.is_boolean());
    return value.get<bool>();
}

bool isWhitespace(std::uint32_t character)
{
    return (character >= 0x09 && character <= 0x0d) || character == 0x20 || character == 0x85 ||
           character == 0xa0 || character == 0x1680 || (character >= 0x2000 && character <= 0x200a) ||
           character == 0x2028 || character == 0x2029 || character == 0x202f || character == 0x205f ||
           character == 0x3000;
}

std::string_view stringValue(const Json& value, std::size_t limit, bool allowBlank, bool allowControl)
{
    require(value.is_string());
    const std::string_view text = value.get_ref<const std::string&>();
    std::size_t codeUnits = 0;
    bool hasVisible = false;
    for (std::size_t index = 0; index < text.size();) {
        const auto first = static_cast<unsigned char>(text[index++]);
        const int trailing = first < 0x80 ? 0 : first < 0xe0 ? 1 : first < 0xf0 ? 2 : 3;
        std::uint32_t character = trailing == 0 ? first : first & (0x7f >> (trailing + 1));
        for (int i = 0; i < trailing; ++i)
            character = (character << 6) | (static_cast<unsigned char>(text[index++]) & 0x3f);

        codeUnits += character > 0xffff ? 2 : 1;
        hasVisible |= !isWhitespace(character);
        require(allowControl || (character >= 0x20 && (character < 0x7f || character >= 0xa0)));
    }
    require(codeUnits <= limit && (allowBlank || hasVisible));
    return text;
}

bool isSecureSource(std::string_view url)
{
    constexpr std::string_view scheme = "https://";
    if (url.size() <= scheme.size())
        return false;
    for (std::size_t i = 0; i < scheme.size(); ++i) {
        const char actual = url[i];
        const char lower = actual >= 'A' && actual <= 'Z' ? actual + ('a' - 'A') : actual;
        if (lower != scheme[i])
            return false;
    }
    const auto host = url.substr(scheme.size());
    const auto authority = host.substr(0, host.find_first_of("/?#"));
    return !authority.empty() && authority.find_first_of("@ \\") == std::string_view::npos;
}

int channelOf(const Json& band)
{
    const int channel = integer(optional(band, "Channel", 0), 0, supportedChannels.back());
    require(std::find(supportedChannels.begin(), supportedChannels.end(), channel) != supportedChannels.end());
    return channel;
}

Band readBand(const Json& band, int channel)
{
    fields(band, {"Type", "FrequencyHz", "GainDb", "Q", "Channel", "Enabled"});
    const auto type = static_cast<BandType>(integer(optional(band, "Type", 0), 0, 4));
    const double gain = number(optional(band, "GainDb", 0), -24, 24);
    require(gain == 0 || (type != BandType::HighPass && type != BandType::LowPass));

    return {type, number(band.at("FrequencyHz"), 1, 384000), gain, number(band.at("Q"), 0.1, 30),
            channel <= 2 ? static_cast<BandChannel>(channel) : BandChannel::All,
            flag(optional(band, "Enabled", true))};
}

bool isCompatible(std::string_view owner, std::string_view preset, int pads, int left, int right,
                  bool approximate)
{
    constexpr std::string_view demoProduct = "beyerdynamic::custom_one_pro";
    constexpr std::string_view demoPrefix = "beyerdynamic::custom_one_pro_step_";
    const auto vendor = preset.find(':');
    const auto separator = preset.find("::");
    if (vendor == 0 || vendor == std::string_view::npos || separator == std::string_view::npos ||
        separator <= vendor + 1 || separator + 2 >= preset.size())
        return false;
    std::string fromPreset(preset.substr(0, vendor));
    fromPreset += ':';
    fromPreset += preset.substr(vendor, separator - vendor);
    if (fromPreset != owner)
        return false;

    int step = 0;
    if (owner.starts_with(demoPrefix) && owner.size() == demoPrefix.size() + 1 &&
        owner.back() >= '1' && owner.back() <= '4')
        step = owner.back() - '0';
    else if (owner == demoProduct) {
        if (preset.size() < 7 || preset.substr(preset.size() - 7, 6) != "_step_" ||
            preset.back() < '1' || preset.back() > '4')
            return false;
        step = preset.back() - '0';
    }
    return step == 0 || ((approximate ? pads != 1 : pads == 1) && left == step && right == step);
}

std::string_view readCorrection(const Json& correction, int version, Profile* active,
                                bool& approximate)
{
    fields(correction, {"Id", "Revision", "PreampDb", "Bands", "Author", "Details", "SourceUrl",
                        "StrengthPercent", "ApproximateMatch"});
    approximate = flag(optional(correction, "ApproximateMatch", false));
    const auto& strength = nullable(correction, "StrengthPercent");
    require(version >= 2 || (strength.is_null() && !approximate));
    const auto amount = strength.is_null() ? 1 : integer(strength, 0, 100) / 100.0;
    const auto id = stringValue(correction.at("Id"), 120, false, false);
    stringValue(correction.at("Revision"), 100, false, true);
    for (auto key : {"Author", "Details"}) {
        const auto& text = nullable(correction, key);
        if (!text.is_null())
            stringValue(text, 512, true, false);
    }
    const auto& url = nullable(correction, "SourceUrl");
    if (!url.is_null())
        require(isSecureSource(stringValue(url, 2048, false, false)));

    const double preamp = number(optional(correction, "PreampDb", 0), -32, 6);
    const auto& bands = correction.at("Bands");
    require(bands.is_array() && !bands.empty() && bands.size() <= maximumBandsPerChannel);
    if (active && amount > 0) {
        active->headphonePreampDb = preamp * amount;
        active->useLegacyHeadroom = false;
    }
    for (const auto& band : bands) {
        require(channelOf(band) == 0);
        auto result = readBand(band, 0);
        if (active && amount > 0) {
            if (result.type == BandType::LowPass || result.type == BandType::HighPass)
                result.cutFloor = 1 - amount;
            else
                result.gainDb *= amount;
            active->headphoneBands.push_back(result);
        }
    }
    return id;
}

void readHeadphones(const Json& headphones, int version, Profile& profile)
{
    if (headphones.is_null())
        return;
    fields(headphones, {"Model", "ImpedanceOhms", "DriverDiameterMm", "DriverType", "Pads", "LeftSlider",
                        "RightSlider", "Correction", "CatalogProductId", "SelectedPresetId", "RememberedCorrection"});
    const auto model = stringValue(headphones.at("Model"), 120, false, false);
    for (auto key : {"ImpedanceOhms", "DriverDiameterMm"}) {
        const auto& value = nullable(headphones, key);
        if (!value.is_null())
            require(value.is_number() && std::isfinite(value.get<double>()) && value.get<double>() > 0);
    }
    integer(optional(headphones, "DriverType", 0), 0, 6);
    const int pads = integer(optional(headphones, "Pads", 0), 0, 2);
    const auto& left = nullable(headphones, "LeftSlider");
    const auto& right = nullable(headphones, "RightSlider");
    const int leftPosition = left.is_null() ? 0 : integer(left, 1, 4);
    const int rightPosition = right.is_null() ? 0 : integer(right, 1, 4);
    const auto& product = nullable(headphones, "CatalogProductId");
    const auto owner = !product.is_null() ? stringValue(product, 120, false, false) :
                       model == "beyerdynamic CUSTOM ONE PRO" ? "beyerdynamic::custom_one_pro" : "";
    const auto& correction = nullable(headphones, "Correction");
    const auto& remembered = nullable(headphones, "RememberedCorrection");
    require(correction.is_null() || remembered.is_null());
    const bool hasSnapshot = !correction.is_null() || !remembered.is_null();
    bool approximate = false;
    const auto snapshot = !correction.is_null() ? readCorrection(correction, version, &profile, approximate) :
                          !remembered.is_null() ? readCorrection(remembered, version, nullptr, approximate) :
                          std::string_view{};
    const auto& preset = nullable(headphones, "SelectedPresetId");
    if (!preset.is_null() || hasSnapshot) {
        const auto selected = preset.is_null() ? snapshot : stringValue(preset, 120, false, false);
        require(!hasSnapshot || selected == snapshot);
        require(isCompatible(owner, selected, pads, leftPosition, rightPosition, approximate));
    }
}

Profile readEffects(const Json& effects)
{
    fields(effects, {"Spatial", "Crossfeed", "GainDb", "BassDb", "MidDb", "TrebleDb", "Bands",
                     "DepthPercent", "UseLegacyHeadroom", "HeadphoneCorrection", "RoomStyle",
                     "QuickBands", "UsePostProcessingGain", "HeadphoneBassDb"});
    require(nullable(effects, "HeadphoneCorrection").is_null());

    Profile result;
    result.spatial = flag(effects.at("Spatial"));
    result.crossfeed = flag(effects.at("Crossfeed"));
    require(!result.spatial || !result.crossfeed);
    result.gainDb = number(effects.at("GainDb"), -12, 12);
    result.depthPercent = integer(effects.at("DepthPercent"), 0, 100);
    result.roomStyle = static_cast<RoomStyle>(integer(optional(effects, "RoomStyle", 0), 0, 1));
    result.usePostProcessingGain = flag(optional(effects, "UsePostProcessingGain", false));
    const bool legacy = flag(effects.at("UseLegacyHeadroom"));
    const double bass = number(effects.at("BassDb"), -12, 12);
    const double mid = number(effects.at("MidDb"), -12, 12);
    const double treble = number(effects.at("TrebleDb"), -12, 12);

    const auto& quick = nullable(effects, "QuickBands");
    const auto& bands = effects.at("Bands");
    require(bands.is_null() || bands.is_array());
    result.useLegacyHeadroom = legacy && quick.is_null() && bands.empty();
    if (quick.is_null()) {
        result.userBands = {{BandType::Peak, 125, bass, 0.7, BandChannel::All, true},
                            {BandType::Peak, 1000, mid, 1, BandChannel::All, true},
                            {BandType::Peak, 6000, treble, 0.7, BandChannel::All, true}};
    } else {
        require(quick.is_array() && quick.size() == 3);
        for (const auto& band : quick) {
            require(channelOf(band) == 0);
            result.userBands.push_back(readBand(band, 0));
        }
    }

    std::array<int, supportedChannels.size()> counts{};
    for (const auto& band : bands) {
        const int channel = channelOf(band);
        auto position = std::find(supportedChannels.begin(), supportedChannels.end(), channel);
        auto index = static_cast<std::size_t>(position - supportedChannels.begin());
        require(++counts[index] <= maximumBandsPerChannel);
        const auto parsed = readBand(band, channel);
        if (channel <= 2)
            result.userBands.push_back(parsed);
    }
    return result;
}

Json readDocument(std::string_view input)
{
    require(!input.empty() && input.size() <= maximumProfileBytes &&
            input.find('\0') == std::string_view::npos);
    std::vector<std::set<std::string>> objectKeys;
    auto validate = [&objectKeys](int depth, Json::parse_event_t event, Json& value) {
        using Event = Json::parse_event_t;
        if (event == Event::object_start || event == Event::array_start)
            require(depth < maximumDepth);
        if (event == Event::object_start)
            objectKeys.emplace_back();
        if (event == Event::key)
            require(objectKeys.back().insert(value.get_ref<const std::string&>()).second);
        if (event == Event::object_end)
            objectKeys.pop_back();
        return true;
    };
    return Json::parse(input.begin(), input.end(), validate);
}

}

std::optional<Profile> parseProfile(std::string_view input)
{
    try {
        const auto root = readDocument(input);
        fields(root, {"Version", "Effects", "Headphones"});
        const auto version = integer(root.at("Version"), 1, 2);
        const auto& effects = root.at("Effects");
        auto result = readEffects(effects);
        readHeadphones(root.at("Headphones"), version, result);
        const double bass = number(optional(effects, "HeadphoneBassDb", 0), -6, 6);
        require(version >= 2 || bass == 0);
        if (bass != 0) {
            result.headphoneBands.push_back({BandType::LowShelf, 80, bass, 0.7071067811865476,
                BandChannel::All, true});
            result.useLegacyHeadroom = false;
        }
        return result;
    } catch (const InvalidProfile&) {
        return std::nullopt;
    } catch (const Json::exception&) {
        return std::nullopt;
    }
}

}
