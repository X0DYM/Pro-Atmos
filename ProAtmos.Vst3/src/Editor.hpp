#pragma once

#include <filesystem>
#include <functional>

namespace Steinberg {
class FUnknown;
class IPlugView;
}

namespace proatmos {
Steinberg::IPlugView* createProfileEditor(
    std::function<bool(const std::filesystem::path&)> onLoad,
    Steinberg::FUnknown* hostContext = nullptr,
    bool snapshotLoaded = false);
}
