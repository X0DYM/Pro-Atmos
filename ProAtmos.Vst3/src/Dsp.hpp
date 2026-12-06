#pragma once

#include "Profile.hpp"
#include <array>
#include <cstddef>
#include <memory>

namespace proatmos {

inline constexpr std::size_t roomBlock = 128;

struct Stereo {
    double left{};
    double right{};
};

class StereoDsp {
public:
    StereoDsp(const Profile& profile, double sampleRate);
    ~StereoDsp();
    StereoDsp(StereoDsp&&) noexcept;
    StereoDsp& operator=(StereoDsp&&) noexcept;

    Stereo process(Stereo in, Stereo dry) noexcept;
    void reset() noexcept;

private:
    class Impl;
    std::unique_ptr<Impl> data;
};

}
