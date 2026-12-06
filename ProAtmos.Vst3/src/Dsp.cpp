#include "Dsp.hpp"
#include "RoomKernels.hpp"

#include <algorithm>
#include <cmath>
#include <complex>
#include <limits>
#include <numbers>
#include <vector>

namespace proatmos {
namespace {

constexpr auto pi = std::numbers::pi_v<double>;

double level(double db) {
    return std::pow(10.0, db / 20.0);
}

bool active(const Band& band, double rate) {
    return band.enabled && band.frequencyHz < rate * 0.5 &&
        (band.gainDb != 0 || band.type == BandType::LowPass || band.type == BandType::HighPass);
}

struct Biquad {
    double b0{}, b1{}, b2{}, a1{}, a2{};
    double memory1{}, memory2{};

    double process(double input) noexcept {
        const double output = b0 * input + memory1;
        memory1 = b1 * input - a1 * output + memory2;
        memory2 = b2 * input - a2 * output;
        if (std::abs(memory1) < 1e-30) memory1 = 0;
        if (std::abs(memory2) < 1e-30) memory2 = 0;
        return output;
    }

    void reset() noexcept { memory1 = memory2 = 0; }
};

Biquad makeBiquad(const Band& band, double rate) {
    const double w = 2 * pi * band.frequencyHz / rate;
    const double c = std::cos(w);
    const double s = std::sin(w);
    const double alpha = s / (2 * band.q);
    const double a = std::pow(10.0, band.gainDb / 40.0);
    const double f = 2 * std::sqrt(a) * alpha;
    const auto normalize = [](double b0, double b1, double b2, double a0, double a1, double a2) {
        return Biquad{b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0};
    };
    if (band.cutFloor > 0) {
        const double floor = band.cutFloor;
        const double wCut = std::tan(pi * band.frequencyHz / rate);
        const double d0 = band.type == BandType::LowPass ? 1 : floor;
        const double d1 = std::sqrt(floor * floor / (band.q * band.q) + 2 * floor * (1 - floor));
        const double d2 = band.type == BandType::LowPass ? floor : 1;
        const double w2 = wCut * wCut;
        const double damping = wCut / band.q;
        return normalize(d0 * w2 + d1 * wCut + d2, 2 * (d0 * w2 - d2),
                         d0 * w2 - d1 * wCut + d2, w2 + damping + 1,
                         2 * (w2 - 1), w2 - damping + 1);
    }
    switch (band.type) {
        case BandType::Peak:
            return normalize(1 + alpha * a, -2 * c, 1 - alpha * a,
                             1 + alpha / a, -2 * c, 1 - alpha / a);
        case BandType::LowShelf:
            return normalize(a * ((a + 1) - (a - 1) * c + f),
                2 * a * ((a - 1) - (a + 1) * c), a * ((a + 1) - (a - 1) * c - f),
                (a + 1) + (a - 1) * c + f, -2 * ((a - 1) + (a + 1) * c),
                (a + 1) + (a - 1) * c - f);
        case BandType::HighShelf:
            return normalize(a * ((a + 1) + (a - 1) * c + f),
                -2 * a * ((a - 1) + (a + 1) * c), a * ((a + 1) + (a - 1) * c - f),
                (a + 1) - (a - 1) * c + f, 2 * ((a - 1) - (a + 1) * c),
                (a + 1) - (a - 1) * c - f);
        case BandType::HighPass:
            return normalize((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + alpha, -2 * c, 1 - alpha);
        case BandType::LowPass:
            return normalize((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + alpha, -2 * c, 1 - alpha);
    }
    return {};
}

using FilterPair = std::array<std::vector<Biquad>, 2>;

FilterPair buildFilters(const std::vector<Band>& bands, double rate) {
    FilterPair result;
    for (const auto& band : bands) {
        if (!active(band, rate))
            continue;
        if (band.channel != BandChannel::Right)
            result[0].push_back(makeBiquad(band, rate));
        if (band.channel != BandChannel::Left)
            result[1].push_back(makeBiquad(band, rate));
    }
    return result;
}

Stereo filter(FilterPair& chain, Stereo input) noexcept {
    for (auto& biquad : chain[0]) input.left = biquad.process(input.left);
    for (auto& biquad : chain[1]) input.right = biquad.process(input.right);
    return input;
}

struct ResponseSection {
    BandType type;
    double cutoff;
    double amplitude;
    double inverseQ;
    double cutFloor;

    double db(double w) const {
        double c = 1, f = 1;
        if (w < cutoff)
            f = std::pow(w / cutoff, 2);
        else
            c = std::pow(cutoff / w, 2);
        const double damping = f * c * inverseQ;
        const double distance = (c - f) * (c - f);
        const double a2 = amplitude * amplitude;
        double power = 1;
        switch (type) {
            case BandType::Peak:
                power = (distance + damping * a2) / (distance + damping / a2);
                break;
            case BandType::LowShelf:
            case BandType::HighShelf: {
                const double low = std::pow(amplitude * c - f, 2) + amplitude * damping;
                const double high = std::pow(c - amplitude * f, 2) + amplitude * damping;
                power = a2 * (type == BandType::LowShelf ? low / high : high / low);
                break;
            }
            case BandType::LowPass:
                power = c * c / (distance + damping);
                break;
            case BandType::HighPass:
                power = f * f / (distance + damping);
                break;
        }
        const double floorPower = cutFloor * cutFloor;
        return 10 * std::log10(floorPower + (1 - floorPower) * power);
    }

    void addTurningPoints(std::vector<double>& points) const {
        if (type == BandType::Peak) {
            points.push_back(cutoff);
            return;
        }
        const double resonance = 1 - inverseQ / 2;
        if (resonance <= 0)
            return;
        if (type == BandType::LowPass || type == BandType::HighPass) {
            points.push_back(cutoff * std::sqrt(type == BandType::LowPass ? resonance : 1 / resonance));
            return;
        }
        const double sum = 1 + amplitude * amplitude;
        const double slope = 2 * amplitude * resonance;
        const double lower = slope / (sum + std::sqrt(std::max(0.0, (sum - slope) * (sum + slope))));
        points.push_back(cutoff * std::sqrt(lower));
        points.push_back(cutoff / std::sqrt(lower));
    }
};

double headroom(const std::vector<Band>& bands, BandChannel channel, double rate) {
    std::vector<Band> path;
    for (const auto& band : bands) {
        if (!active(band, rate) || (band.channel != BandChannel::All && band.channel != channel))
            continue;
        const auto inverse = std::find_if(path.begin(), path.end(), [&](const Band& other) {
            return band.type != BandType::LowPass && band.type != BandType::HighPass &&
                other.type == band.type && other.frequencyHz == band.frequencyHz && other.q == band.q &&
                other.gainDb == -band.gainDb;
        });
        if (inverse == path.end())
            path.push_back(band);
        else
            path.erase(inverse);
    }
    if (path.empty())
        return 0;

    std::vector<ResponseSection> response;
    std::vector<double> points{0, std::numeric_limits<double>::infinity()};
    for (const auto& band : path) {
        response.push_back({band.type, std::tan(pi * band.frequencyHz / rate),
            std::pow(10.0, band.gainDb / 40), 1 / (band.q * band.q), band.cutFloor});
        response.back().addTurningPoints(points);
    }
    std::sort(points.begin(), points.end());
    points.erase(std::unique(points.begin(), points.end()), points.end());
    double best = 0, upper = 0;
    int evaluations = 24000;
    const auto search = [&](auto&& recurse, double left, double right, int depth) -> void {
        double leftSum = 0, rightSum = 0, bound = 0;
        for (const auto& section : response) {
            const double l = section.db(left), r = section.db(right);
            leftSum += l;
            rightSum += r;
            bound += std::max(l, r);
        }
        best = std::max({best, leftSum, rightSum});
        if (bound <= best + 0.02 || depth == 15 || --evaluations < 0) {
            upper = std::max(upper, bound);
            return;
        }
        const double mid = std::isinf(right) ? left * 2 : left + (right - left) / 2;
        if (mid <= left || mid >= right) {
            upper = std::max(upper, bound);
            return;
        }
        recurse(recurse, left, mid, depth + 1);
        recurse(recurse, mid, right, depth + 1);
    };
    for (std::size_t i = 1; i < points.size(); ++i)
        search(search, points[i - 1], points[i], 0);
    return std::max(best, upper);
}

double inputGain(const Profile& profile, double rate) {
    const double gain = profile.usePostProcessingGain ? 0 : profile.gainDb;
    std::vector<Band> combined = profile.userBands;
    combined.insert(combined.end(), profile.headphoneBands.begin(), profile.headphoneBands.end());
    if (profile.useLegacyHeadroom) {
        double legacy = gain;
        for (const auto& band : profile.userBands)
            if (active(band, rate))
                legacy -= std::max(0.0, band.gainDb);
        return legacy;
    }
    const double peak = std::max({headroom(combined, BandChannel::All, rate),
        headroom(combined, BandChannel::Left, rate), headroom(combined, BandChannel::Right, rate)});
    if (!profile.headphoneBands.empty())
        return std::floor(std::min(gain + profile.headphonePreampDb, -peak) * 100) / 100;
    return gain - std::ceil(peak * 100) / 100;
}

class Convolution {
    static constexpr std::size_t bins = 2 * roomBlock;
    using Spectrum = std::array<std::complex<double>, bins>;
    using Impulses = std::array<std::vector<double>, 4>;

    std::size_t partitions, writeIndex{}, head{};
    std::array<std::vector<Spectrum>, 4> transfer;
    std::array<std::vector<Spectrum>, 2> history;
    std::array<Spectrum, 2> input{}, output{};
    std::array<Stereo, roomBlock> response{}, overlap{};
    std::array<std::complex<double>, bins / 2> roots;
    std::array<std::size_t, bins> reversed{};

public:
    explicit Convolution(const Impulses& kernels) : partitions((kernels[0].size() + roomBlock - 1) / roomBlock) {
        for (std::size_t i = 0; i < roots.size(); ++i)
            roots[i] = std::polar(1.0, -2 * pi * static_cast<double>(i) / bins);
        for (std::size_t i = 1; i < bins; ++i)
            reversed[i] = (reversed[i >> 1] >> 1) | ((i & 1) ? bins / 2 : 0);
        for (std::size_t path = 0; path < transfer.size(); ++path) {
            transfer[path].resize(partitions);
            for (std::size_t block = 0; block < partitions; ++block) {
                const auto offset = block * roomBlock;
                for (std::size_t i = 0; i < roomBlock && offset + i < kernels[path].size(); ++i)
                    transfer[path][block][i] = kernels[path][offset + i];
                transform(transfer[path][block], false);
            }
        }
        for (auto& channel : history) channel.resize(partitions);
    }

    Stereo process(Stereo value) noexcept {
        input[0][writeIndex] = value.left;
        input[1][writeIndex] = value.right;
        const auto sample = response[writeIndex++];
        if (writeIndex == roomBlock) {
            render();
            writeIndex = 0;
        }
        return sample;
    }

    void reset() noexcept {
        input = {};
        output = {};
        response = {};
        overlap = {};
        for (auto& channel : history) std::fill(channel.begin(), channel.end(), Spectrum{});
        writeIndex = head = 0;
    }

private:
    void transform(Spectrum& buffer, bool inverse) const noexcept {
        for (std::size_t i = 0; i < bins; ++i)
            if (i < reversed[i])
                std::swap(buffer[i], buffer[reversed[i]]);
        for (std::size_t length = 2; length <= bins; length *= 2) {
            const auto half = length / 2;
            const auto stride = bins / length;
            for (std::size_t start = 0; start < bins; start += length) {
                for (std::size_t i = 0; i < half; ++i) {
                    const auto root = inverse ? std::conj(roots[i * stride]) : roots[i * stride];
                    const auto a = buffer[start + i];
                    const auto b = buffer[start + i + half] * root;
                    buffer[start + i] = a + b;
                    buffer[start + i + half] = a - b;
                }
            }
        }
    }

    void render() noexcept {
        for (std::size_t channel = 0; channel < 2; ++channel) {
            history[channel][head] = input[channel];
            transform(history[channel][head], false);
            output[channel].fill({});
        }
        std::size_t index = head;
        for (std::size_t block = 0; block < partitions; ++block) {
            for (std::size_t bin = 0; bin < bins; ++bin) {
                const auto l = history[0][index][bin];
                const auto r = history[1][index][bin];
                output[0][bin] += transfer[0][block][bin] * l + transfer[2][block][bin] * r;
                output[1][bin] += transfer[1][block][bin] * l + transfer[3][block][bin] * r;
            }
            index = index == 0 ? partitions - 1 : index - 1;
        }
        head = (head + 1) % partitions;
        for (auto& channel : output) transform(channel, true);
        for (std::size_t i = 0; i < roomBlock; ++i) {
            response[i] = {output[0][i].real() / bins + overlap[i].left,
                           output[1][i].real() / bins + overlap[i].right};
            overlap[i] = {output[0][roomBlock + i].real() / bins,
                          output[1][roomBlock + i].real() / bins};
        }
    }
};

std::array<std::vector<double>, 4> roomKernels(RoomStyle style, int depth, double rate) {
    using namespace ProAtmos::RoomKernels;
    const KernelSet* selected = nullptr;
    for (const auto& set : sets)
        if (set.style == static_cast<int>(style) &&
            (!selected || std::abs(set.sampleRate - rate) < std::abs(selected->sampleRate - rate)))
            selected = &set;

    std::array<std::vector<double>, 4> result;
    const double amount = depth / 50.0;
    const double bound = amount < 1 ? (1 - amount) * selected->baseBound + amount * ceiling :
        (2 - amount) * ceiling + (amount - 1) * selected->deepBound;
    const double trim = amount == 1 ? 1 : std::min(1.0, ceiling / bound);
    const std::array source{selected->ll, selected->lr, selected->rl, selected->rr};
    const auto count = source[0].size();
    for (std::size_t path = 0; path < source.size(); ++path) {
        const bool sameEar = path == 0 || path == 3;
        std::vector<double> samples(count);
        for (std::size_t i = 0; i < count; ++i) {
            const double cross = selected->cross[i];
            const double baseline = sameEar ? (i == static_cast<std::size_t>(selected->arrival) ?
                selected->scale : 0) - cross : cross;
            samples[i] = trim * ((1 - amount) * baseline + amount * source[path][i]);
        }
        if (rate == selected->sampleRate) {
            result[path] = std::move(samples);
            continue;
        }
        const double ratio = rate / selected->sampleRate;
        const double cutoff = std::min(1.0, ratio);
        auto& converted = result[path];
        converted.resize(static_cast<std::size_t>(std::ceil(count * ratio)));
        for (std::size_t frame = 0; frame < converted.size(); ++frame) {
            const double position = frame / ratio;
            const int center = static_cast<int>(position);
            constexpr int radius = 16;
            for (int i = std::max(0, center - radius + 1); i < std::min(static_cast<int>(count), center + radius + 1); ++i) {
                const double distance = position - i;
                if (std::abs(distance) >= radius)
                    continue;
                const double angle = pi * cutoff * distance;
                const double sinc = std::abs(angle) < 1e-8 ? 1 : std::sin(angle) / angle;
                const double window = (1 + std::cos(pi * distance / radius)) / 2;
                converted[frame] += samples[i] * cutoff * sinc * window / ratio;
            }
        }
    }
    return result;
}

}

class StereoDsp::Impl {
public:
    explicit Impl(const Profile& profile, double rate)
        : user(buildFilters(profile.userBands, rate)), headphone(buildFilters(profile.headphoneBands, rate)),
          pre(level(inputGain(profile, rate))), post(level(profile.usePostProcessingGain ? profile.gainDb : 0)) {
        if (profile.spatial) {
            room = std::make_unique<Convolution>(roomKernels(profile.roomStyle, profile.depthPercent, rate));
            if (profile.roomStyle == RoomStyle::Wide && profile.headphoneBands.empty() && !profile.usePostProcessingGain)
                pre *= level(-std::max(0.0, profile.gainDb - 1));
        } else if (profile.crossfeed && rate > 1400) {
            crossfeed.resize(static_cast<std::size_t>(std::max(1.0, std::round(rate * 0.00025))));
            crossLowpass = makeBiquad({BandType::LowPass, 700, 0, 0.5, BandChannel::All, true}, rate);
            pre *= level(-2.7);
        }
        identity = !room && crossfeed.empty() && user[0].empty() && user[1].empty() &&
            headphone[0].empty() && headphone[1].empty() && pre == 1 && post == 1;
    }

    Stereo process(Stereo in, Stereo dry) noexcept {
        if (identity)
            return dry;
        auto wet = filter(user, {in.left * pre, in.right * pre});
        if (!crossfeed.empty()) {
            const double difference = crossfeed[crossIndex] * 0.18;
            crossfeed[crossIndex] = crossLowpass.process(wet.right - wet.left);
            crossIndex = (crossIndex + 1) % crossfeed.size();
            wet.left += difference;
            wet.right -= difference;
        }
        if (room)
            wet = room->process(wet);
        wet = filter(headphone, wet);
        wet = {wet.left * post, wet.right * post};
        if (room)
            return wet;
        const auto output = delay[delayIndex];
        delay[delayIndex] = wet;
        delayIndex = (delayIndex + 1) % delay.size();
        return output;
    }

    void reset() noexcept {
        if (room) room->reset();
        for (auto& channel : user)
            for (auto& section : channel) section.reset();
        for (auto& channel : headphone)
            for (auto& section : channel) section.reset();
        crossLowpass.reset();
        std::fill(crossfeed.begin(), crossfeed.end(), 0);
        delay.fill({});
        delayIndex = crossIndex = 0;
    }

private:
    FilterPair user, headphone;
    double pre, post;
    std::unique_ptr<Convolution> room;
    std::vector<double> crossfeed;
    Biquad crossLowpass{};
    std::array<Stereo, roomBlock> delay{};
    std::size_t crossIndex{}, delayIndex{};
    bool identity{};
};

StereoDsp::StereoDsp(const Profile& profile, double sampleRate)
    : data(std::make_unique<Impl>(profile, sampleRate)) {}
StereoDsp::~StereoDsp() = default;
StereoDsp::StereoDsp(StereoDsp&&) noexcept = default;
StereoDsp& StereoDsp::operator=(StereoDsp&&) noexcept = default;
Stereo StereoDsp::process(Stereo in, Stereo dry) noexcept { return data->process(in, dry); }
void StereoDsp::reset() noexcept { data->reset(); }

}
