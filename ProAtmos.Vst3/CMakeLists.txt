cmake_minimum_required(VERSION 3.25)
project(ProAtmosVst3 VERSION 0.10.0 LANGUAGES CXX)

include(CTest)
set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

set(vendorDir "${CMAKE_CURRENT_LIST_DIR}/../artifacts/vst3-dependencies")
set(PROATMOS_VST3_SDK_DIR "${vendorDir}/vst3sdk" CACHE PATH "VST 3 SDK 3.8.1 source directory")
set(PROATMOS_JSON_INCLUDE_DIR "${vendorDir}" CACHE PATH "Directory containing nlohmann/json.hpp")
find_program(PROATMOS_DOTNET NAMES dotnet REQUIRED)
if(NOT EXISTS "${PROATMOS_VST3_SDK_DIR}/public.sdk/source/vst/vstaudioeffect.h" OR
   NOT EXISTS "${PROATMOS_JSON_INCLUDE_DIR}/nlohmann/json.hpp" OR
   NOT EXISTS "${PROATMOS_JSON_INCLUDE_DIR}/nlohmann/LICENSE.MIT")
    message(FATAL_ERROR "Prepare the pinned dependencies with python ProAtmos.Vst3/prepare-vendors.py artifacts/vst3-dependencies")
endif()

list(APPEND CMAKE_MODULE_PATH "${PROATMOS_VST3_SDK_DIR}/cmake/modules")
include(SMTG_VST3_SDK)
set(public_sdk_SOURCE_DIR "${PROATMOS_VST3_SDK_DIR}/public.sdk")
set(SMTG_ENABLE_VSTGUI_SUPPORT OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VST3_PLUGIN_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_ENABLE_VST3_HOSTING_EXAMPLES OFF CACHE BOOL "" FORCE)
set(SMTG_CREATE_PLUGIN_LINK OFF CACHE BOOL "" FORCE)
set(SMTG_RUN_VST_VALIDATOR ON CACHE BOOL "" FORCE)
set(SMTG_USE_STATIC_CRT ON CACHE BOOL "" FORCE)
set(SMTG_CREATE_BUNDLE_FOR_WINDOWS ON CACHE BOOL "" FORCE)
add_subdirectory("${PROATMOS_VST3_SDK_DIR}" "${CMAKE_BINARY_DIR}/sdk" EXCLUDE_FROM_ALL)

set(generatedDir "${CMAKE_CURRENT_BINARY_DIR}/generated")
file(MAKE_DIRECTORY "${generatedDir}")
set(roomHeader "${generatedDir}/RoomKernels.hpp")
set(roomGenerator "${CMAKE_CURRENT_SOURCE_DIR}/room-generator/RoomGenerator.csproj")
file(GLOB roomSources CONFIGURE_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/room-generator/*.cs")
add_custom_command(
    OUTPUT "${roomHeader}"
    COMMAND "${PROATMOS_DOTNET}" run --project "${roomGenerator}" -c Release -- "${roomHeader}"
    DEPENDS "${roomGenerator}" ${roomSources}
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Dsp/HeadphoneRoom.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Dsp/SpatialFilter.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Dsp/KemarData.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Direct/RoomStyle.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Localization/UiLanguage.cs"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Core/Localization/CoreText.tsv"
    VERBATIM
)
add_library(ProAtmosDsp STATIC src/Dsp.cpp src/Profile.cpp "${roomHeader}")
set_property(TARGET ProAtmosDsp PROPERTY POSITION_INDEPENDENT_CODE ON)
target_include_directories(ProAtmosDsp PRIVATE "${PROATMOS_JSON_INCLUDE_DIR}" "${generatedDir}")
set_source_files_properties(src/Dsp.cpp PROPERTIES OBJECT_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Dsp.hpp;${CMAKE_CURRENT_SOURCE_DIR}/src/Profile.hpp;${roomHeader}")
set_source_files_properties(src/Profile.cpp PROPERTIES OBJECT_DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/src/Profile.hpp")
set_source_files_properties(src/Editor.cpp PROPERTIES OBJECT_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Editor.hpp;${CMAKE_CURRENT_SOURCE_DIR}/src/EditorText.hpp")
set_source_files_properties(src/Plugin.cpp PROPERTIES OBJECT_DEPENDS
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Dsp.hpp;${CMAKE_CURRENT_SOURCE_DIR}/src/Editor.hpp;${CMAKE_CURRENT_SOURCE_DIR}/src/Profile.hpp")

smtg_add_vst3plugin(ProAtmos
    src/Plugin.cpp
    src/Editor.cpp
)
target_include_directories(ProAtmos PRIVATE "${PROATMOS_VST3_SDK_DIR}" "${PROATMOS_JSON_INCLUDE_DIR}")
target_compile_definitions(ProAtmos PRIVATE PROATMOS_VERSION="${PROJECT_VERSION}")
target_link_libraries(ProAtmos PRIVATE sdk ProAtmosDsp)
smtg_target_add_plugin_resource(ProAtmos "${PROATMOS_VST3_SDK_DIR}/LICENSE.txt" "licenses/Steinberg")
smtg_target_add_plugin_resource(ProAtmos "${PROATMOS_JSON_INCLUDE_DIR}/nlohmann/LICENSE.MIT" "licenses/nlohmann")
smtg_target_add_plugin_resource(ProAtmos "${CMAKE_CURRENT_SOURCE_DIR}/KEMAR.txt" "licenses")
smtg_target_add_plugin_resource(ProAtmos "${CMAKE_CURRENT_SOURCE_DIR}/../LICENSE" "licenses/ProAtmos")
set(fontsDir "${CMAKE_CURRENT_SOURCE_DIR}/../ProAtmos.Desktop/Assets/Fonts")
smtg_target_add_plugin_resource(ProAtmos "${fontsDir}/NotoSansSC-Regular.otf" "fonts")
smtg_target_add_plugin_resource(ProAtmos "${fontsDir}/OFL-NotoSansSC.txt" "licenses")
if(WIN32)
    target_compile_definitions(ProAtmos PRIVATE UNICODE _UNICODE NOMINMAX WIN32_LEAN_AND_MEAN)
    target_link_libraries(ProAtmos PRIVATE comdlg32 user32 gdi32)
    if(MSVC)
        target_compile_options(ProAtmos PRIVATE /utf-8)
    endif()
elseif(CMAKE_SYSTEM_NAME STREQUAL "Linux")
    smtg_target_add_plugin_resource(ProAtmos "${CMAKE_CURRENT_SOURCE_DIR}/assets/font-picker.conf" "fonts")
    find_package(X11 REQUIRED)
    find_package(PkgConfig REQUIRED)
    pkg_check_modules(EDITOR_TEXT REQUIRED IMPORTED_TARGET pangocairo pangoft2 cairo-xlib fontconfig)
    target_link_libraries(ProAtmos PRIVATE X11::X11 PkgConfig::EDITOR_TEXT ${CMAKE_DL_LIBS})
else()
    message(FATAL_ERROR "Pro-Atmos VST3 supports Windows and Linux")
endif()

if(BUILD_TESTING)
    add_executable(ProAtmosDspChecks tests/DspChecks.cpp)
    set_source_files_properties(tests/DspChecks.cpp PROPERTIES OBJECT_DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Dsp.hpp;${CMAKE_CURRENT_SOURCE_DIR}/src/Profile.hpp;${roomHeader}")
    target_include_directories(ProAtmosDspChecks PRIVATE src "${generatedDir}")
    target_link_libraries(ProAtmosDspChecks PRIVATE ProAtmosDsp)
    add_test(NAME ProAtmosDspChecks COMMAND ProAtmosDspChecks)
endif()
