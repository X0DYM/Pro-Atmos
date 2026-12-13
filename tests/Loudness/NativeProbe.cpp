#define NOMINMAX
#include <windows.h>
#include <mmdeviceapi.h>
#include <audioenginebaseapo.h>
#include <propsys.h>
#include <propvarutil.h>
#include <wrl/client.h>
#include <algorithm>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>

using Microsoft::WRL::ComPtr;
namespace fs = std::filesystem;

void check(HRESULT result, const char* operation) {
    if (FAILED(result)) {
        std::cerr << "HRESULT 0x" << std::hex << result << " ";
        throw std::runtime_error(operation);
    }
}

struct TestRegistry {
    HKEY root{};
    std::wstring name;
    bool redirected{};

    void redirect() {
        GUID id;
        check(CoCreateGuid(&id), "CoCreateGuid");
        wchar_t text[39];
        StringFromGUID2(id, text, 39);
        name = L"Software\\ProAtmos-NativeProbe-" + std::wstring(text);
        DWORD disposition;
        check(HRESULT_FROM_WIN32(RegCreateKeyExW(HKEY_CURRENT_USER, name.c_str(), 0, nullptr,
            REG_OPTION_VOLATILE, KEY_ALL_ACCESS, nullptr, &root, &disposition)), "create test registry");
        if (disposition != REG_CREATED_NEW_KEY) {
            RegCloseKey(root);
            root = nullptr;
            throw std::runtime_error("scope collision");
        }
        check(HRESULT_FROM_WIN32(RegOverridePredefKey(HKEY_LOCAL_MACHINE, root)), "redirect HKLM");
        redirected = true;
    }

    void set(const std::wstring& sub, LPCWSTR key, DWORD type, const void* bytes, DWORD size) {
        HKEY handle;
        check(HRESULT_FROM_WIN32(RegCreateKeyExW(root, sub.c_str(), 0, nullptr,
            REG_OPTION_VOLATILE, KEY_ALL_ACCESS, nullptr, &handle, nullptr)), "create test key");
        auto result = RegSetValueExW(handle, key, 0, type, static_cast<const BYTE*>(bytes), size);
        RegCloseKey(handle);
        check(HRESULT_FROM_WIN32(result), "set test key");
    }

    void text(const std::wstring& sub, LPCWSTR key, const std::wstring& value) {
        set(sub, key, REG_SZ, value.c_str(), static_cast<DWORD>((value.size() + 1) * sizeof(wchar_t)));
    }

    ~TestRegistry() {
        if (redirected) RegOverridePredefKey(HKEY_LOCAL_MACHINE, nullptr);
        if (root) {
            RegCloseKey(root);
            RegDeleteTreeW(HKEY_CURRENT_USER, name.c_str());
        }
    }
};

void render(const fs::path& directory, const fs::path& input, const fs::path& output, LPCWSTR guid) {
    auto size = fs::file_size(input);
    if (!fs::is_regular_file(directory / L"config.txt") || fs::exists(output) ||
        size == 0 || size % (2 * sizeof(float)) != 0)
        throw std::runtime_error("invalid arguments");
    std::ifstream source(input, std::ios::binary);
    std::ofstream destination(output, std::ios::binary);
    if (!source || !destination) throw std::runtime_error("cannot open test files");

    ComPtr<IPropertyStore> properties;
    check(PSCreateMemoryPropertyStore(IID_PPV_ARGS(&properties)), "property store");
    const PROPERTYKEY endpointKey = {{0x1da5d803,0xd492,0x4edd,{0x8c,0x23,0xe0,0xc0,0xff,0xee,0x7f,0x0e}},4};
    PROPVARIANT value{};
    check(InitPropVariantFromString(guid, &value), "property allocation");
    check(properties->SetValue(endpointKey, value), "endpoint id");
    PropVariantClear(&value);
    GUID endpoint, clsid;
    check(CLSIDFromString(guid, &endpoint), "endpoint GUID");
    check(CLSIDFromString(L"{EC1CC9CE-FAED-4822-828A-82A81A6F018F}", &clsid), "APO class");
    UNCOMPRESSEDAUDIOFORMAT format{};
    check(CLSIDFromString(L"{00000003-0000-0010-8000-00AA00389B71}", &format.guidFormatType), "float GUID");
    format.dwSamplesPerFrame = 2;
    format.dwBytesPerSampleContainer = 4;
    format.dwValidBitsPerSample = 32;
    format.dwChannelMask = 3;
    format.fFramesPerSecond = 48000;
    ComPtr<IAudioMediaType> media;
    check(CreateAudioMediaTypeFromUncompressedAudioFormat(&format, &media), "media type");

    TestRegistry registry;
    registry.redirect();
    auto config = L"SOFTWARE\\EqualizerAPO";
    registry.text(config, L"ConfigPath", directory.wstring());
    std::wstring device = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\MMDevices\\Audio\\Render\\" + std::wstring(guid);
    DWORD state = DEVICE_STATE_ACTIVE;
    registry.set(device, L"DeviceState", REG_DWORD, &state, sizeof(state));
    registry.text(device + L"\\Properties", L"{a45c254e-df1c-4efd-8020-67d146a850e0},2", L"Offline endpoint");
    registry.text(device + L"\\Properties", L"{b3f8fa53-0004-438e-9003-51a46e139bfc},6", L"Test output");
    wchar_t readback[32768]{};
    DWORD length = sizeof(readback);
    check(HRESULT_FROM_WIN32(RegGetValueW(HKEY_LOCAL_MACHINE, config, L"ConfigPath", RRF_RT_REG_SZ,
        nullptr, readback, &length)), "registry readback");
    if (directory.wstring() != readback) throw std::runtime_error("test registry unavailable");

    HMODULE library = LoadLibraryExW(L"C:\\Program Files\\EqualizerAPO\\EqualizerAPO.dll", nullptr,
        LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!library) throw std::runtime_error("cannot load installed APO DLL");
    using GetFactory = HRESULT (STDAPICALLTYPE*)(REFCLSID, REFIID, LPVOID*);
    auto getFactory = reinterpret_cast<GetFactory>(GetProcAddress(library, "DllGetClassObject"));
    if (!getFactory) throw std::runtime_error("cannot find class factory");
    {
        ComPtr<IClassFactory> factory;
        check(getFactory(clsid, IID_PPV_ARGS(&factory)), "class factory");
        ComPtr<IAudioProcessingObject> apo;
        check(factory->CreateInstance(nullptr, IID_PPV_ARGS(&apo)), "APO instance");
        ComPtr<IAudioProcessingObjectConfiguration> cfg;
        ComPtr<IAudioProcessingObjectRT> rt;
        check(apo.As(&cfg), "configuration");
        check(apo.As(&rt), "RT");
        APOInitSystemEffects init{};
        init.APOInit.cbSize = sizeof(init);
        init.APOInit.clsid = clsid;
        init.pAPOEndpointProperties = init.pAPOSystemEffectsProperties = properties.Get();
        check(apo->Initialize(sizeof(init), reinterpret_cast<BYTE*>(&init)), "initialize");
        constexpr UINT32 block = 256;
        float in[2 * block], out[2 * block];
        APO_CONNECTION_DESCRIPTOR di{APO_CONNECTION_BUFFER_TYPE_EXTERNAL, (UINT_PTR)in, block,
            media.Get(), APO_CONNECTION_DESCRIPTOR_SIGNATURE};
        APO_CONNECTION_DESCRIPTOR result{APO_CONNECTION_BUFFER_TYPE_EXTERNAL, (UINT_PTR)out, block,
            media.Get(), APO_CONNECTION_DESCRIPTOR_SIGNATURE};
        auto* ip = &di;
        auto* op = &result;
        check(cfg->LockForProcess(1, &ip, 1, &op), "LockForProcess");
        for (auto remaining = size / (2 * sizeof(float)); remaining;) {
            UINT32 count = static_cast<UINT32>(std::min<uint64_t>(remaining, block));
            source.read(reinterpret_cast<char*>(in), count * 2 * sizeof(float));
            if (!source) throw std::runtime_error("short input");
            APO_CONNECTION_PROPERTY pi{(UINT_PTR)in, count, BUFFER_VALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            APO_CONNECTION_PROPERTY po{(UINT_PTR)out, 0, BUFFER_INVALID, APO_CONNECTION_PROPERTY_SIGNATURE};
            auto* p = &pi;
            auto* q = &po;
            rt->APOProcess(1, &p, 1, &q);
            if (po.u32BufferFlags != BUFFER_VALID || po.u32ValidFrameCount != count)
                throw std::runtime_error("invalid output properties");
            destination.write(reinterpret_cast<char*>(out), count * 2 * sizeof(float));
            if (!destination) throw std::runtime_error("short output");
            remaining -= count;
        }
        check(cfg->UnlockForProcess(), "UnlockForProcess");
    }
    FreeLibrary(library);
}

int wmain(int argc, wchar_t** argv) {
    try {
        if (argc != 5) throw std::runtime_error("expected CONFIGDIR INPUT.f32 OUTPUT.f32 GUID");
        check(CoInitializeEx(nullptr, COINIT_MULTITHREADED), "COM initialization");
        render(fs::absolute(argv[1]), argv[2], argv[3], argv[4]);
        CoUninitialize();
        return 0;
    } catch (const std::exception& e) {
        std::cerr << e.what() << "\n";
        return 1;
    }
}
