#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <ktmw32.h>
#include <initguid.h>
#include <mmdeviceapi.h>
#include <functiondiscoverykeys_devpkey.h>
#include <wincrypt.h>
#include <sddl.h>
#include <wrl/client.h>
#include <algorithm>
#include <array>
#include <cstdio>
#include <cwctype>
#include <memory>
#include <optional>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
using std::wstring;
using Microsoft::WRL::ComPtr;

constexpr auto machineAudio = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Audio";
constexpr auto render = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\MMDevices\\Audio\\Render\\";
constexpr auto children = L"SOFTWARE\\EqualizerAPO\\Child APOs\\";
constexpr auto managed = L"SOFTWARE\\Pro-Atmos\\EndpointAttachments";
constexpr auto postMix = L"{EC1CC9CE-FAED-4822-828A-82A81A6F018F}";
constexpr auto preMix = L"{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";
constexpr auto sysFx = L"{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
constexpr auto efxModes = L"{d3993a3f-99c2-4402-b5ec-a92a0367664b},7";
constexpr wchar_t defaultMode[] = L"{C18E2F7E-933D-4965-B7D1-1EEF228D2AF3}\0";
constexpr int incomplete = 20;
constexpr int unavailable = 21;
constexpr int standaloneSelector = 22;
constexpr int administratorRequired = 23;

struct Failure {
    int status;
    const wchar_t* message;
    LSTATUS windowsError{};
};

struct Key {
    HKEY value{};
    ~Key() { if (value) RegCloseKey(value); }
    Key() = default;
    Key(const Key&) = delete;
    Key& operator=(const Key&) = delete;
};

struct Handle {
    HANDLE value;
    ~Handle() { if (value != INVALID_HANDLE_VALUE && value) CloseHandle(value); }
    explicit Handle(HANDLE handle) : value(handle) {}
    Handle(const Handle&) = delete;
    Handle& operator=(const Handle&) = delete;
};

void check(LSTATUS error) {
    if (error != ERROR_SUCCESS)
        throw Failure{standaloneSelector, L"Windows could not read or update this endpoint. Use Equalizer APO Device Selector.", error};
}

bool open(Key& key, const wstring& path, REGSAM access = KEY_READ, HANDLE tx = nullptr, HKEY root = HKEY_LOCAL_MACHINE) {
    LSTATUS result = tx
        ? RegOpenKeyTransactedW(root, path.c_str(), 0, access | KEY_WOW64_64KEY, &key.value, tx, nullptr)
        : RegOpenKeyExW(root, path.c_str(), 0, access | KEY_WOW64_64KEY, &key.value);
    if (result == ERROR_FILE_NOT_FOUND || result == ERROR_PATH_NOT_FOUND) return false;
    check(result);
    return true;
}

void create(Key& key, const wstring& path, HANDLE tx, HKEY root) {
    DWORD disposition{};
    check(RegCreateKeyTransactedW(root, path.c_str(), 0, nullptr, 0,
        KEY_READ | KEY_WRITE | KEY_WOW64_64KEY, nullptr, &key.value, &disposition, tx, nullptr));
    if (disposition != REG_CREATED_NEW_KEY)
        throw Failure{standaloneSelector, L"The attachment changed during setup. Inspect it in Device Selector."};
}

struct Property {
    DWORD type{};
    std::vector<BYTE> bytes;

    wstring string() const {
        if (type != REG_SZ || bytes.size() < sizeof(wchar_t) || bytes.size() % sizeof(wchar_t))
            throw Failure{standaloneSelector, L"The driver exposes an unexpected property format. Use Device Selector."};
        wstring result(bytes.size() / sizeof(wchar_t), L'\0');
        memcpy(result.data(), bytes.data(), bytes.size());
        if (result.back() != L'\0' || result.find(L'\0') != result.size() - 1)
            throw Failure{standaloneSelector, L"The driver exposes an invalid string. Use Device Selector."};
        result.pop_back();
        return result;
    }

    DWORD number() const {
        DWORD result{};
        if (type != REG_DWORD || bytes.size() != sizeof(result))
            throw Failure{standaloneSelector, L"The driver exposes an unexpected numeric property."};
        memcpy(&result, bytes.data(), sizeof(result));
        return result;
    }

    bool containsGuid(const wchar_t* expected) const {
        if (type == REG_SZ) return _wcsicmp(string().c_str(), expected) == 0;
        if (type != REG_MULTI_SZ || bytes.size() < 2 * sizeof(wchar_t) || bytes.size() % sizeof(wchar_t))
            throw Failure{standaloneSelector, L"The driver exposes an unexpected effect list. Use Device Selector."};
        wstring items(bytes.size() / sizeof(wchar_t), L'\0');
        memcpy(items.data(), bytes.data(), bytes.size());
        if (items.back() != L'\0' || items[items.size() - 2] != L'\0')
            throw Failure{standaloneSelector, L"The driver's effect list is incomplete."};
        for (size_t start = 0; start < items.size() && items[start] != L'\0'; start = items.find(L'\0', start) + 1)
            if (_wcsicmp(items.c_str() + start, expected) == 0) return true;
        return false;
    }
};

std::optional<Property> get(const Key& key, const wstring& name) {
    if (!key.value) return {};
    Property result;
    DWORD size{};
    LSTATUS status = RegQueryValueExW(key.value, name.c_str(), nullptr, &result.type, nullptr, &size);
    if (status == ERROR_FILE_NOT_FOUND) return {};
    check(status);
    if (size > 65536) throw Failure{standaloneSelector, L"Unexpected property size. Use Device Selector."};
    result.bytes.resize(size);
    check(RegQueryValueExW(key.value, name.c_str(), nullptr, &result.type, result.bytes.data(), &size));
    result.bytes.resize(size);
    return result;
}

void writeString(const Key& key, const wstring& name, const wstring& value) {
    check(RegSetValueExW(key.value, name.c_str(), 0, REG_SZ, reinterpret_cast<const BYTE*>(value.c_str()),
        static_cast<DWORD>((value.size() + 1) * sizeof(wchar_t))));
}

void eraseKey(HKEY root, const wstring& path, HANDLE tx) {
    check(RegDeleteKeyTransactedW(root, path.c_str(), KEY_WOW64_64KEY, 0, tx, nullptr));
}

bool equals(const Key& key, const wstring& name, const wstring& value) {
    auto property = get(key, name);
    return property && property->string() == value;
}

bool shape(const Key& key, DWORD expectedValues) {
    DWORD subkeys{}, values{};
    check(RegQueryInfoKeyW(key.value, nullptr, nullptr, nullptr, &subkeys, nullptr, nullptr,
        &values, nullptr, nullptr, nullptr, nullptr));
    return !subkeys && values == expectedValues;
}

wstring fxProperty(int index) {
    return L"{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}," + std::to_wstring(index);
}

std::optional<wstring> guid(const wstring& input) {
    if (input.size() != 38 || input.front() != L'{' || input.back() != L'}') return {};
    for (size_t i = 1; i < 37; ++i) {
        if (i == 9 || i == 14 || i == 19 || i == 24) {
            if (input[i] != L'-') return {};
        } else if (!iswxdigit(input[i])) return {};
    }
    GUID id{};
    wchar_t result[39]{};
    if (FAILED(CLSIDFromString(input.c_str(), &id)) || !StringFromGUID2(id, result, 39)) return {};
    return result;
}

template<class Visitor>
bool visitActiveRender(Visitor visit) {
    ComPtr<IMMDeviceEnumerator> enumerator;
    ComPtr<IMMDeviceCollection> devices;
    UINT count{};
    if (FAILED(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&enumerator)))
        || FAILED(enumerator->EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, &devices)) || FAILED(devices->GetCount(&count)))
        throw Failure{unavailable, L"Windows could not enumerate active playback devices."};
    for (UINT i = 0; i < count; ++i) {
        ComPtr<IMMDevice> device;
        ComPtr<IPropertyStore> store;
        if (FAILED(devices->Item(i, &device)) || FAILED(device->OpenPropertyStore(STGM_READ, &store))) continue;
        PROPVARIANT value{};
        std::optional<wstring> id;
        if (SUCCEEDED(store->GetValue(PKEY_AudioEndpoint_GUID, &value)) && value.vt == VT_LPWSTR && value.pwszVal)
            id = guid(value.pwszVal);
        PropVariantClear(&value);
        if (id && visit(*id, store.Get())) return true;
    }
    return false;
}

bool activeRender(const wstring& target) {
    return visitActiveRender([&](const wstring& id, IPropertyStore*) { return id == target; });
}

bool elevated() {
    HANDLE raw{};
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw)) return false;
    Handle token(raw);
    TOKEN_ELEVATION elevation{};
    DWORD size{};
    return GetTokenInformation(token.value, TokenElevation, &elevation, sizeof(elevation), &size) && elevation.TokenIsElevated;
}

#include "endpoint-list.h"

wstring ownerSid(const wchar_t* supplied) {
    PSID sid{};
    std::vector<BYTE> buffer;
    if (supplied) {
        if (wcslen(supplied) > 184 || wcsncmp(supplied, L"S-1-", 4) != 0 || !ConvertStringSidToSidW(supplied, &sid))
            throw Failure{2, L"Expected a Windows user SID."};
    } else {
        HANDLE raw{};
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw)) throw Failure{2, L"Cannot identify the Windows user."};
        Handle token(raw);
        DWORD length{};
        GetTokenInformation(token.value, TokenUser, nullptr, 0, &length);
        buffer.resize(length);
        if (!length || !GetTokenInformation(token.value, TokenUser, buffer.data(), length, &length))
            throw Failure{2, L"Cannot identify the Windows user."};
        sid = reinterpret_cast<TOKEN_USER*>(buffer.data())->User.Sid;
    }
    LPWSTR text{};
    bool ok = ConvertSidToStringSidW(sid, &text) != FALSE;
    if (supplied) LocalFree(sid);
    if (!ok) throw Failure{2, L"Could not read the Windows user SID."};
    wstring result = text;
    LocalFree(text);
    if (supplied && result != supplied) throw Failure{2, L"Expected a canonical Windows user SID."};
    return result;
}

bool matchesPackage(const wstring& file) {
    static constexpr std::array<BYTE,32> expected = {
        0xfb,0x73,0xfc,0x8b,0x94,0xf2,0x71,0x46,0x4a,0xe4,0xf8,0x39,0x18,0xbb,0x3c,0xb3,
        0x24,0x3c,0x4f,0x50,0xa8,0x03,0x5c,0x07,0xfa,0x53,0x8a,0xd1,0x6a,0xd6,0x6a,0xa4};
    if (file.size() < 3 || file[1] != L':' || file[2] != L'\\' || !iswalpha(file[0])) return false;
    Handle stream(CreateFileW(file.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, 0, nullptr));
    LARGE_INTEGER size{};
    if (stream.value == INVALID_HANDLE_VALUE || !GetFileSizeEx(stream.value, &size) || size.QuadPart != 647680) return false;
    HCRYPTPROV provider{};
    HCRYPTHASH hash{};
    if (!CryptAcquireContextW(&provider, nullptr, nullptr, PROV_RSA_AES, CRYPT_VERIFYCONTEXT)) return false;
    bool ok = CryptCreateHash(provider, CALG_SHA_256, 0, 0, &hash) != FALSE;
    std::array<BYTE,16384> buffer{};
    DWORD read{};
    while (ok) {
        ok = ReadFile(stream.value, buffer.data(), static_cast<DWORD>(buffer.size()), &read, nullptr) != FALSE;
        if (!ok || !read) break;
        ok = CryptHashData(hash, buffer.data(), read, 0) != FALSE;
    }
    std::array<BYTE,32> digest{};
    DWORD length = static_cast<DWORD>(digest.size());
    ok = ok && CryptGetHashParam(hash, HP_HASHVAL, digest.data(), &length, 0) && length == expected.size() && digest == expected;
    if (hash) CryptDestroyHash(hash);
    CryptReleaseContext(provider, 0);
    return ok;
}

void verifyBackend(HANDLE tx) {
    Key server, registration, policy;
    open(server, wstring(L"SOFTWARE\\Classes\\CLSID\\") + postMix + L"\\InprocServer32", KEY_READ, tx);
    auto file = get(server, L"");
    if (!file || !open(registration, wstring(L"SOFTWARE\\Classes\\AudioEngine\\AudioProcessingObjects\\") + postMix, KEY_READ, tx)
        || !matchesPackage(file->string()))
        throw Failure{standaloneSelector, L"Install the packaged Equalizer APO 1.4.2 x64 or use its Device Selector."};
    open(policy, machineAudio, KEY_READ, tx);
    auto enabled = get(policy, L"DisableProtectedAudioDG");
    if (!enabled || enabled->number() != 1)
        throw Failure{standaloneSelector, L"Windows audio protection is active. Review the backend in its installer."};
}

wstring receiptPath(const wstring& target) { return wstring(managed) + L"\\" + target; }

int registerPostMix(HKEY root, const wstring& target, HANDLE tx, bool canAttach, const wstring& owner) {
    wstring path = render + target;
    Key endpoint, properties, fx;
    open(endpoint, path, KEY_READ, tx, root);
    auto state = get(endpoint, L"DeviceState");
    if (!state || !(state->number() & DEVICE_STATE_ACTIVE)) throw Failure{unavailable, L"The output is disconnected."};
    open(properties, path + L"\\Properties", KEY_READ, tx, root);
    bool hadFx = open(fx, path + L"\\FxProperties", KEY_READ, tx, root);
    for (const Key* source : {&properties, &fx}) {
        auto disabled = get(*source, sysFx);
        if (disabled && disabled->number()) throw Failure{standaloneSelector, L"Enable audio enhancements for this output in Windows."};
    }
    for (int i : {2,6,7,14,15}) {
        auto property = get(fx, fxProperty(i));
        if (property && property->containsGuid(postMix)) {
            Key receipt;
            if (!tx || !open(receipt, receiptPath(target), KEY_READ, tx, root) || equals(receipt, owner, L"1")) return 0;
            if (!canAttach) throw Failure{administratorRequired, L"Administrator confirmation is required to share this attachment."};
            Key writableReceipt;
            if (!equals(receipt, L"Version", L"1") || i != 7 || !open(writableReceipt, receiptPath(target), KEY_WRITE, tx, root))
                throw Failure{standaloneSelector, L"The managed attachment changed. Open Device Selector."};
            writeString(writableReceipt, owner, L"1");
            return 0;
        }
    }
    if (!tx) throw Failure{incomplete, L"Post-mix attachment was not found on the selected endpoint."};
    if (!canAttach) throw Failure{administratorRequired, L"Windows administrator confirmation is required to attach an endpoint."};
    for (int i : {1,2,7,13,14,15})
        if (get(fx, fxProperty(i))) throw Failure{standaloneSelector, L"An existing driver effect chain requires Device Selector."};
    Key prior;
    if (open(prior, children + target, KEY_READ, tx, root))
        throw Failure{standaloneSelector, L"This endpoint already has saved APO settings. Use Device Selector."};

    std::array<int,5> slots{1,2,5,6,7};
    std::array<wstring,5> originals;
    for (size_t i = 0; i < slots.size(); ++i) {
        auto previous = get(fx, fxProperty(slots[i]));
        originals[i] = previous ? previous->string() : (hadFx ? L"!VALUE" : L"!KEY");
        if (previous && (!guid(originals[i]) || _wcsicmp(originals[i].c_str(), preMix) == 0))
            throw Failure{standaloneSelector, L"The pre-existing effect needs review in Device Selector."};
    }
    Key saved, writable, receipt;
    create(receipt, receiptPath(target), tx, root);
    writeString(receipt, L"Version", L"1");
    writeString(receipt, L"PriorFxKey", hadFx ? L"1" : L"0");
    writeString(receipt, L"AddedModes", get(fx, efxModes) ? L"0" : L"1");
    writeString(receipt, L"SavedSfx", originals[2]);
    writeString(receipt, L"SavedMfx", originals[3]);
    writeString(receipt, owner, L"1");
    create(saved, children + target, tx, root);
    for (size_t i = 0; i < slots.size(); ++i) writeString(saved, fxProperty(slots[i]), originals[i]);
    writeString(saved, L"Version", L"2");
    writeString(saved, L"PreMixChild", L"");
    writeString(saved, L"PostMixChild", L"");
    writeString(saved, L"AllowSilentBufferModification", L"false");
    if (hadFx) {
        if (!open(writable, path + L"\\FxProperties", KEY_QUERY_VALUE | KEY_SET_VALUE, tx, root))
            throw Failure{standaloneSelector, L"The endpoint changed. Reopen Device Selector."};
    } else {
        create(writable, path + L"\\FxProperties", tx, root);
        writeString(writable, L"{b725f130-47ef-101a-a5f1-02608c9eebac},10", L"Equalizer APO");
    }
    writeString(writable, fxProperty(7), postMix);
    if (!get(writable, efxModes))
        check(RegSetValueExW(writable.value, efxModes, 0, REG_MULTI_SZ, reinterpret_cast<const BYTE*>(defaultMode), sizeof(defaultMode)));
    return 10;
}

int configure(const wstring& target, bool attach, const wstring& owner) {
    if (!activeRender(target)) throw Failure{unavailable, L"The selected endpoint is not an active Windows playback device."};
    Handle tx(attach ? CreateTransaction(nullptr, nullptr, 0, 0, 0, 0, nullptr) : nullptr);
    if (attach && tx.value == INVALID_HANDLE_VALUE)
        throw Failure{standaloneSelector, L"Atomic endpoint configuration is unavailable. Use Device Selector."};
    verifyBackend(tx.value);
    int status = registerPostMix(HKEY_LOCAL_MACHINE, target, tx.value, attach && elevated(), owner);
    if (attach && (!activeRender(target) || !CommitTransaction(tx.value)))
        throw Failure{standaloneSelector, L"The endpoint changed or Windows could not commit. Reopen Device Selector."};
    return status;
}

void requireOwned(bool matches) {
    if (!matches)
        throw Failure{standaloneSelector, L"The attachment changed outside Pro-Atmos. Its current configuration was preserved."};
}

int detachOne(HKEY root, const wstring& target, const wstring& owner, HANDLE tx) {
    Key receipt;
    if (!open(receipt, receiptPath(target), KEY_READ | KEY_WRITE, tx, root) || !equals(receipt, owner, L"1")) return 0;
    requireOwned(equals(receipt, L"Version", L"1"));
    bool anotherOwner{};
    for (DWORD i = 0;; ++i) {
        wchar_t name[256]{};
        DWORD length = ARRAYSIZE(name);
        auto status = RegEnumValueW(receipt.value, i, name, &length, nullptr, nullptr, nullptr, nullptr);
        if (status == ERROR_NO_MORE_ITEMS) break;
        check(status);
        if (wcsncmp(name, L"S-1-", 4) == 0 && name != owner && equals(receipt, name, L"1")) anotherOwner = true;
    }
    if (anotherOwner) {
        check(RegDeleteValueW(receipt.value, owner.c_str()));
        return 0;
    }
    requireOwned(shape(receipt, 6));
    bool hadFx = equals(receipt, L"PriorFxKey", L"1");
    bool addedModes = equals(receipt, L"AddedModes", L"1");
    requireOwned((hadFx || equals(receipt, L"PriorFxKey", L"0")) && (addedModes || equals(receipt, L"AddedModes", L"0")));
    wstring fxPath = render + target + L"\\FxProperties";
    Key fx, saved;
    open(fx, fxPath, KEY_QUERY_VALUE | KEY_SET_VALUE, tx, root);
    open(saved, children + target, KEY_READ, tx, root);
    if (!saved.value && !get(fx, fxProperty(7))) {
        eraseKey(root, receiptPath(target), tx);
        return 0;
    }
    requireOwned(fx.value && saved.value && equals(fx, fxProperty(7), postMix)
        && shape(saved, 9) && equals(saved, L"Version", L"2") && equals(saved, L"PreMixChild", L"")
        && equals(saved, L"PostMixChild", L"") && equals(saved, L"AllowSilentBufferModification", L"false"));
    for (int i : {1,2,5,6,7}) {
        auto original = get(saved, fxProperty(i));
        requireOwned(original.has_value());
        wstring previous = original->string();
        if (i == 5 || i == 6) requireOwned(equals(receipt, i == 5 ? L"SavedSfx" : L"SavedMfx", previous));
        else requireOwned(previous == (hadFx ? L"!VALUE" : L"!KEY"));
        if (i != 7) {
            auto current = get(fx, fxProperty(i));
            requireOwned(previous == (hadFx ? L"!VALUE" : L"!KEY") ? !current : current && current->string() == previous);
        }
    }
    for (int i : {13,14,15}) requireOwned(!get(fx, fxProperty(i)));
    if (addedModes) {
        auto value = get(fx, efxModes);
        requireOwned(value && value->type == REG_MULTI_SZ && value->bytes.size() == sizeof(defaultMode)
            && memcmp(value->bytes.data(), defaultMode, sizeof(defaultMode)) == 0);
    }
    if (hadFx) {
        check(RegDeleteValueW(fx.value, fxProperty(7).c_str()));
        if (addedModes) check(RegDeleteValueW(fx.value, efxModes));
    } else {
        requireOwned(addedModes && shape(fx, 3) && equals(fx, L"{b725f130-47ef-101a-a5f1-02608c9eebac},10", L"Equalizer APO"));
        eraseKey(root, fxPath, tx);
    }
    eraseKey(root, children + target, tx);
    eraseKey(root, receiptPath(target), tx);
    return 10;
}

int owned(const wstring& owner, bool detach) {
    Key attachments;
    if (!open(attachments, managed)) return detach ? 0 : incomplete;
    std::vector<wstring> targets;
    for (DWORD i = 0;; ++i) {
        wchar_t name[256]{};
        DWORD length = ARRAYSIZE(name);
        LSTATUS status = RegEnumKeyExW(attachments.value, i, name, &length, nullptr, nullptr, nullptr, nullptr);
        if (status == ERROR_NO_MORE_ITEMS) break;
        check(status);
        auto id = guid(name);
        Key receipt;
        if (!id || !open(receipt, receiptPath(*id)) || !equals(receipt, owner, L"1")) continue;
        if (!detach) return 0;
        targets.push_back(*id);
    }
    if (!detach) return incomplete;
    if (targets.empty()) return 0;
    if (!elevated()) throw Failure{administratorRequired, L"Administrator confirmation is required to remove owned attachments."};
    int result = 0;
    for (const auto& id : targets) {
        Handle tx(CreateTransaction(nullptr, nullptr, 0, 0, 0, 0, nullptr));
        if (tx.value == INVALID_HANDLE_VALUE)
            throw Failure{standaloneSelector, L"Atomic endpoint configuration is unavailable."};
        try {
            int change = detachOne(HKEY_LOCAL_MACHINE, id, owner, tx.value);
            if (!CommitTransaction(tx.value)) throw Failure{standaloneSelector, L"Failed to commit endpoint cleanup."};
            if (change == 10 && result == 0) result = 10;
        } catch (const Failure& error) {
            fwprintf(stderr, L"%ls (%ld)\n", error.message, error.windowsError);
            result = standaloneSelector;
        }
    }
    return result;
}
}

int wmain(int argc, wchar_t** argv) {
    bool list = argc == 3 && wcscmp(argv[1], L"--list") == 0;
    bool cleanup = argc == 3 && wcscmp(argv[1], L"--detach-owned") == 0;
    bool inventory = argc == 3 && wcscmp(argv[1], L"--probe-owned") == 0;
    bool attach = (argc == 3 || argc == 4) && wcscmp(argv[1], L"--attach") == 0;
    bool probe = argc == 3 && wcscmp(argv[1], L"--probe") == 0;
    if (!list && !probe && !attach && !cleanup && !inventory) {
        fputws(L"Usage: --list new-file | --probe {GUID} | --attach {GUID} [SID] | --probe-owned SID | --detach-owned SID\n", stderr);
        return 2;
    }
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return unavailable;
    int status = standaloneSelector;
    try {
        if (list) {
            listRenderOutputs(argv[2]);
            status = 0;
        } else if (inventory || cleanup) {
            status = owned(ownerSid(argv[2]), cleanup);
        } else {
            auto target = guid(argv[2]);
            if (!target) throw Failure{2, L"Expected a braced endpoint GUID."};
            status = configure(*target, attach, attach ? ownerSid(argc == 4 ? argv[3] : nullptr) : L"");
            puts(status == 10 ? "Endpoint attached. Restart Windows to load the effect." : "Post-mix attachment is registered.");
        }
    } catch (const Failure& error) {
        fwprintf(stderr, L"%ls (%ld)\n", error.message, error.windowsError);
        status = error.status;
    } catch (const std::exception&) {
        fputws(L"Could not inspect the endpoint. Use Equalizer APO Device Selector.\n", stderr);
    }
    CoUninitialize();
    return status;
}
