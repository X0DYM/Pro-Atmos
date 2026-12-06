#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#ifndef PROATMOS_NATIVE_FIXTURE
LSTATUS fixtureOpen(HKEY root, LPCWSTR path, DWORD flags, REGSAM access, PHKEY key, HANDLE, PVOID) {
    return RegOpenKeyExW(root, path, flags, access, key);
}
LSTATUS fixtureCreate(HKEY root, LPCWSTR path, DWORD reserved, LPWSTR type, DWORD options, REGSAM access,
    LPSECURITY_ATTRIBUTES security, PHKEY key, LPDWORD disposition, HANDLE, PVOID) {
    return RegCreateKeyExW(root, path, reserved, type, options, access, security, key, disposition);
}
LSTATUS fixtureErase(HKEY root, LPCWSTR path, REGSAM view, DWORD reserved, HANDLE, PVOID) {
    return RegDeleteKeyExW(root, path, view, reserved);
}
#define RegOpenKeyTransactedW fixtureOpen
#define RegCreateKeyTransactedW fixtureCreate
#define RegDeleteKeyTransactedW fixtureErase
#endif
#define wmain endpointEntry
#include "endpoint.cpp"
#undef wmain
#include <sddl.h>

namespace {
void require(bool result) {
    if (!result) throw std::runtime_error("Registry transaction fixture assertion failed");
}

#ifndef PROATMOS_NATIVE_FIXTURE
void makeFixture(const wchar_t* path) {
    HMODULE library = LoadLibraryExW(L"offreg.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!library) throw std::runtime_error("Windows Offline Registry library is required for verification");
    using CreateHive = DWORD (WINAPI*)(void**);
    using SaveHive = DWORD (WINAPI*)(void*, const wchar_t*, DWORD, DWORD);
    using CloseHive = DWORD (WINAPI*)(void*);
    using SetSecurity = DWORD (WINAPI*)(void*, SECURITY_INFORMATION, PSECURITY_DESCRIPTOR);
    CreateHive createHive{};
    SaveHive saveHive{};
    CloseHive closeHive{};
    SetSecurity setSecurity{};
    FARPROC entry = GetProcAddress(library, "ORCreateHive");
    memcpy(&createHive, &entry, sizeof(entry));
    entry = GetProcAddress(library, "ORSaveHive");
    memcpy(&saveHive, &entry, sizeof(entry));
    entry = GetProcAddress(library, "ORCloseHive");
    memcpy(&closeHive, &entry, sizeof(entry));
    entry = GetProcAddress(library, "ORSetKeySecurity");
    memcpy(&setSecurity, &entry, sizeof(entry));
    require(createHive && saveHive && closeHive && setSecurity);
    void* hive{};
    check(createHive(&hive));
    PSECURITY_DESCRIPTOR security{};
    auto sid = ownerSid(nullptr);
    auto descriptor = L"O:" + sid + L"G:SYD:(A;CI;KA;;;" + sid + L")";
    require(ConvertStringSecurityDescriptorToSecurityDescriptorW(descriptor.c_str(), SDDL_REVISION_1, &security, nullptr));
    check(setSecurity(hive, OWNER_SECURITY_INFORMATION|GROUP_SECURITY_INFORMATION|DACL_SECURITY_INFORMATION, security));
    LocalFree(security);
    auto result = saveHive(hive, path, 6, 1);
    closeHive(hive);
    FreeLibrary(library);
    check(result);
}
#endif

void createFixtureKey(Key& key, HKEY root, const wstring& path) {
    auto error = RegCreateKeyExW(root, path.c_str(), 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &key.value, nullptr);
    if (error) throw Failure{1, L"Could not populate private app hive", error};
}

const wstring fixtureTarget = L"{00000000-0000-0000-0000-000000000001}";
const wstring fixtureOther = L"{00000000-0000-0000-0000-000000000002}";
const wstring fixtureVendor = L"{00000000-0000-0000-0000-000000000003}";
const wstring fixtureFirst = L"S-1-5-21-1-2-3-1000";
const wstring fixtureSecond = L"S-1-5-21-1-2-3-1001";

#ifdef PROATMOS_NATIVE_FIXTURE
void restrictFxToExistingValues(HKEY root) {
    const wstring path = render + fixtureTarget + L"\\FxProperties";
    Key settings;
    require(open(settings, path, WRITE_DAC, nullptr, root));
    const wstring sid = ownerSid(nullptr);
    const wstring acl = L"D:P(D;;0x4;;;" + sid + L")(A;;KA;;;" + sid + L")(A;;KA;;;SY)";
    PSECURITY_DESCRIPTOR descriptor{};
    require(ConvertStringSecurityDescriptorToSecurityDescriptorW(acl.c_str(), SDDL_REVISION_1, &descriptor, nullptr));
    auto applied = RegSetKeySecurity(settings.value, DACL_SECURITY_INFORMATION, descriptor);
    LocalFree(descriptor);
    check(applied);

    Handle transaction(CreateTransaction(nullptr, nullptr, 0, 0, 0, 0, nullptr));
    require(transaction.value != INVALID_HANDLE_VALUE);
    Key broad, narrow;
    require(RegOpenKeyTransactedW(root, path.c_str(), 0, KEY_READ | KEY_WRITE | KEY_WOW64_64KEY,
        &broad.value, transaction.value, nullptr) == ERROR_ACCESS_DENIED);
    require(open(narrow, path, KEY_QUERY_VALUE | KEY_SET_VALUE, transaction.value, root));
}
#endif

void populate(HKEY root) {
    for (const wstring& id : {fixtureTarget, fixtureOther}) {
        Key device, effects;
        createFixtureKey(device, root, render + id);
        DWORD state = DEVICE_STATE_ACTIVE;
        check(RegSetValueExW(device.value, L"DeviceState", 0, REG_DWORD, reinterpret_cast<BYTE*>(&state), sizeof(state)));
        createFixtureKey(effects, root, render + id + L"\\FxProperties");
        writeString(effects, fxProperty(5), fixtureVendor);
    }
}

void exercise(HKEY root) {
    auto apply = [&](const wstring& id, const wstring& owner, bool canAttach = true, bool detach = false, bool commit = true) {
#ifdef PROATMOS_NATIVE_FIXTURE
        Handle transaction(CreateTransaction(nullptr, nullptr, 0, 0, 0, 0, nullptr));
        require(transaction.value != INVALID_HANDLE_VALUE);
        HANDLE fixture = transaction.value;
#else
        HANDLE fixture = reinterpret_cast<HANDLE>(static_cast<uintptr_t>(1));
        require(commit);
#endif
        int result = detach ? detachOne(root, id, owner, fixture) : registerPostMix(root, id, fixture, canAttach, owner);
#ifdef PROATMOS_NATIVE_FIXTURE
        if (commit) require(CommitTransaction(fixture));
#endif
        return result;
    };
#ifdef PROATMOS_NATIVE_FIXTURE
    require(apply(fixtureTarget, fixtureFirst, true, false, false) == 10);
    {
        Key unchanged, missing;
        require(open(unchanged, render + fixtureTarget + L"\\FxProperties", KEY_READ, nullptr, root));
        require(!get(unchanged, fxProperty(7)) && !open(missing, receiptPath(fixtureTarget), KEY_READ, nullptr, root)
            && !open(missing, children + fixtureTarget, KEY_READ, nullptr, root));
    }
#endif
    require(apply(fixtureTarget, fixtureFirst) == 10);
    require(registerPostMix(root, fixtureTarget, nullptr, false, fixtureFirst) == 0);
    require(apply(fixtureTarget, fixtureFirst, false) == 0);
    {
        Key saved, fx;
        require(open(saved, children + fixtureTarget, KEY_READ, nullptr, root));
        require(get(saved, fxProperty(5))->string() == fixtureVendor && get(saved, fxProperty(7))->string() == L"!VALUE");
        require(open(fx, render + fixtureTarget + L"\\FxProperties", KEY_READ, nullptr, root));
        require(get(fx, fxProperty(5))->string() == fixtureVendor);
    }
    require(apply(fixtureTarget, fixtureSecond) == 0);
    require(apply(fixtureTarget, fixtureFirst, true, true) == 0 && registerPostMix(root, fixtureTarget, nullptr, false, fixtureSecond) == 0);
    {
        Key fx;
        require(open(fx, render + fixtureTarget + L"\\FxProperties", KEY_READ | KEY_WRITE, nullptr, root));
        writeString(fx, fxProperty(5), fixtureOther);
        bool preserved{};
        try { apply(fixtureTarget, fixtureSecond, true, true); } catch (const Failure& error) { preserved = error.status == standaloneSelector; }
        require(preserved && equals(fx, fxProperty(5), fixtureOther) && equals(fx, fxProperty(7), postMix));
        writeString(fx, fxProperty(5), fixtureVendor);
    }
#ifdef PROATMOS_NATIVE_FIXTURE
    restrictFxToExistingValues(root);
#endif
    require(apply(fixtureTarget, fixtureSecond, true, true) == 10);
    Key fx, missing, independent;
    require(open(fx, render + fixtureTarget + L"\\FxProperties", KEY_READ, nullptr, root));
    require(!get(fx, fxProperty(7)) && !get(fx, efxModes) && equals(fx, fxProperty(5), fixtureVendor)
        && !open(missing, receiptPath(fixtureTarget), KEY_READ, nullptr, root) && !open(missing, children + fixtureTarget, KEY_READ, nullptr, root));
    require(open(independent, render + fixtureOther + L"\\FxProperties", KEY_READ | KEY_WRITE, nullptr, root));
    require(!get(independent, fxProperty(7)));
    writeString(independent, fxProperty(7), fixtureVendor);
    bool refused{};
    try { apply(fixtureOther, fixtureFirst); } catch (const Failure& error) { refused = error.status == standaloneSelector; }
    require(refused && get(independent, fxProperty(7))->string() == fixtureVendor);
    check(RegDeleteValueW(independent.value, fxProperty(7).c_str()));
    wstring composite = fixtureVendor + L'\0' + postMix + L'\0';
    check(RegSetValueExW(independent.value, fxProperty(15).c_str(), 0, REG_MULTI_SZ,
        reinterpret_cast<const BYTE*>(composite.c_str()), static_cast<DWORD>((composite.size() + 1) * sizeof(wchar_t))));
    require(registerPostMix(root, fixtureOther, nullptr, false, fixtureFirst) == 0);
    require(apply(fixtureOther, fixtureFirst, false) == 0 && !open(missing, receiptPath(fixtureOther), KEY_READ, nullptr, root));
}
}

int wmain(int argc, wchar_t** argv) {
#ifdef PROATMOS_NATIVE_FIXTURE
    if (argc != 2 || wcscmp(argv[1], L"--disposable-windows") != 0) return 2;
    GUID id{};
    wchar_t suffix[39]{};
    if (FAILED(CoCreateGuid(&id)) || !StringFromGUID2(id, suffix, ARRAYSIZE(suffix))) return 1;
    const wstring scratch = wstring(L"Software\\ProAtmos-EndpointTest-") + suffix;
    Key root;
    DWORD disposition{};
    if (RegCreateKeyExW(HKEY_CURRENT_USER, scratch.c_str(), 0, nullptr, 0, KEY_ALL_ACCESS, nullptr, &root.value, &disposition)
        || disposition != REG_CREATED_NEW_KEY) return 1;
    struct Cleanup {
        const wstring& path;
        ~Cleanup() { RegDeleteTreeW(HKEY_CURRENT_USER, path.c_str()); }
    } scratchCleanup{scratch};
#else
    if (argc != 2 || GetFileAttributesW(argv[1]) != INVALID_FILE_ATTRIBUTES) return 2;
#endif
    try {
#ifndef PROATMOS_NATIVE_FIXTURE
        makeFixture(argv[1]);
        Key root;
        auto loaded = RegLoadAppKeyW(argv[1], &root.value, KEY_READ | KEY_WRITE, REG_PROCESS_APPKEY, 0);
        if (loaded) throw Failure{1, L"Could not load private app hive", loaded};
#endif
        populate(root.value);
        exercise(root.value);
#ifdef PROATMOS_NATIVE_FIXTURE
        puts("Disposable user hive: native KTM commit, aborted transaction, retry, shared ownership and OEM restoration passed.");
#else
        puts("Private hive: registration, retry, per-user ownership, OEM preservation, external changes and endpoint isolation passed. KTM commit requires a system hive test.");
#endif
        return 0;
    } catch (const Failure& error) {
        fwprintf(stderr, L"%ls (%ld)\n", error.message, error.windowsError);
    } catch (const std::exception& error) {
        fprintf(stderr, "%s\n", error.what());
    }
    return 1;
}
