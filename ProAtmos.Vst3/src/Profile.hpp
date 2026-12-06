#pragma once

#include <cstddef>
#include <optional>
#include <string_view>
#include <vector>

namespace proatmos {

inline constexpr std::size_t maximumProfileBytes = 512 * 1024;
enum class BandType { Peak, LowShelf, HighShelf, HighPass, LowPass };
enum class BandChannel { All, Left, Right };
enum class RoomStyle { Natural, Wide };

struct Band {
    BandType type;
    double frequencyHz;
    double gainDb;
    double q;
    BandChannel channel;
    bool enabled;
    double cutFloor = 0;
};

struct Profile {
    bool spatial = false;
    bool crossfeed = false;
    double gainDb = 0;
    int depthPercent = 50;
    bool useLegacyHeadroom = false;
    bool usePostProcessingGain = false;
    RoomStyle roomStyle = RoomStyle::Natural;
    std::vector<Band> userBands;
    std::vector<Band> headphoneBands;
    double headphonePreampDb = 0;
};

std::optional<Profile> parseProfile(std::string_view input);

}
