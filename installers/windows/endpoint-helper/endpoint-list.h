wstring label(const wstring& raw) {
    wstring clean;
    bool space{};
    for (wchar_t ch : raw) {
        if (iswspace(ch) || ch <= 0x20 || (ch >= 0x7f && ch <= 0x9f)
            || (ch >= 0x2028 && ch <= 0x202e) || (ch >= 0x2066 && ch <= 0x2069)) {
            space = !clean.empty();
        } else {
            if (space) clean.push_back(L' ');
            space = false;
            clean.push_back(ch);
        }
    }
    if (clean.rfind(L"\\\\", 0) == 0 || clean.rfind(L"\\Device\\", 0) == 0
        || (clean.size() >= 3 && clean[1] == L':' && (clean[2] == L'\\' || clean[2] == L'/'))) return {};
    return clean;
}

wstring readLabel(IPropertyStore* properties, REFPROPERTYKEY key) {
    PROPVARIANT value{};
    wstring result;
    if (SUCCEEDED(properties->GetValue(key, &value)) && value.vt == VT_LPWSTR && value.pwszVal)
        result = label(value.pwszVal);
    PropVariantClear(&value);
    return result;
}

std::string renderList() {
    std::vector<std::pair<wstring,wstring>> devices;
    visitActiveRender([&](const wstring& id, IPropertyStore* properties) {
        auto name = readLabel(properties, PKEY_Device_FriendlyName);
        if (name.empty()) {
            auto type = readLabel(properties, PKEY_Device_DeviceDesc);
            auto adapter = readLabel(properties, PKEY_DeviceInterface_FriendlyName);
            if (adapter.empty() || type == adapter) name = type;
            else if (type.empty()) name = adapter;
            else name = type + L" (" + adapter + L")";
        }
        devices.emplace_back(id, name.empty() ? L"Windows audio output" : name);
        return false;
    });
    std::sort(devices.begin(), devices.end());
    devices.erase(std::unique(devices.begin(), devices.end(), [](const auto& a, const auto& b) {
        return a.first == b.first;
    }), devices.end());
    std::sort(devices.begin(), devices.end(), [](const auto& a, const auto& b) {
        int cmp = CompareStringOrdinal(a.second.c_str(), -1, b.second.c_str(), -1, TRUE);
        return cmp == CSTR_EQUAL ? a.first < b.first : cmp == CSTR_LESS_THAN;
    });
    wstring rows;
    for (const auto& endpoint : devices)
        rows += endpoint.first + L"\t" + endpoint.second + L"\r\n";
    std::string bytes("\xef\xbb\xbf", 3);
    if (!rows.empty()) {
        int count = WideCharToMultiByte(CP_UTF8, 0, rows.c_str(), -1, nullptr, 0, nullptr, nullptr);
        if (count < 1) throw Failure{unavailable, L"Could not encode the playback device list."};
        bytes.resize(3ULL + count);
        if (WideCharToMultiByte(CP_UTF8, 0, rows.c_str(), -1, bytes.data() + 3, count, nullptr, nullptr) != count)
            throw Failure{unavailable, L"Could not encode the playback device list."};
        bytes.pop_back();
    }
    return bytes;
}

void writeList(HANDLE output, const std::string& bytes) {
    DWORD written{};
    if (bytes.size() > MAXDWORD || !WriteFile(output, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr)
        || written != bytes.size()) throw Failure{2, L"Could not write the playback device list."};
}

void listRenderOutputs(const wchar_t* file) {
    wstring path(file);
    std::vector<wchar_t> module(32768);
    auto size = GetModuleFileNameW(nullptr, module.data(), static_cast<DWORD>(module.size()));
    if (!size || size >= module.size()) throw Failure{2, L"Cannot identify the running setup helper."};
    wstring executable(module.data(), size);
    size_t moduleSlash = executable.find_last_of(L'\\');
    if (moduleSlash == wstring::npos || executable.size() < 4 || !iswalpha(executable[0]) || executable[1] != L':' || executable[2] != L'\\'
        || executable.find_first_of(L":/*?\"<>|", 2) != wstring::npos
        || _wcsicmp((executable.substr(0, moduleSlash + 1) + L"ProAtmos-outputs.tsv").c_str(), path.c_str()) != 0)
        throw Failure{2, L"The setup list must be named ProAtmos-outputs.tsv and located beside the running helper."};
    size_t slash = path.find_last_of(L'\\');
    std::vector<std::unique_ptr<Handle>> parents;
    for (size_t separator = 2; separator < path.size(); separator = path.find(L'\\', separator + 1)) {
        wstring directory = separator == 2 ? path.substr(0, 3) : path.substr(0, separator);
        if (separator > 2 && (directory.back() == L'.' || directory.back() == L' ' || directory.back() == L'\\'))
            throw Failure{2, L"Expected a regular directory."};
        auto locked = std::make_unique<Handle>(CreateFileW(directory.c_str(), FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
        BY_HANDLE_FILE_INFORMATION info{};
        if (locked->value == INVALID_HANDLE_VALUE || !GetFileInformationByHandle(locked->value, &info)
            || !(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT))
            throw Failure{2, L"Expected an existing local directory without reparse points."};
        parents.push_back(std::move(locked));
    }
    auto bytes = renderList();
    GUID nonce{};
    wchar_t suffix[39]{};
    if (FAILED(CoCreateGuid(&nonce)) || !StringFromGUID2(nonce, suffix, ARRAYSIZE(suffix))) throw Failure{2, L"Could not create a temporary name."};
    wstring temp = path.substr(0, slash + 1) + L"pro-atmos-" + suffix + L".tmp";
    Handle output(CreateFileW(temp.c_str(), GENERIC_WRITE | DELETE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr));
    if (output.value == INVALID_HANDLE_VALUE) throw Failure{2, L"Could not create a temporary device list."};
    try {
        writeList(output.value, bytes);
        if (!FlushFileBuffers(output.value)) throw Failure{2, L"Could not finish the device list."};
        DWORD length = static_cast<DWORD>(path.size() * sizeof(wchar_t));
        std::vector<BYTE> storage(sizeof(FILE_RENAME_INFO) + length);
        auto* rename = reinterpret_cast<FILE_RENAME_INFO*>(storage.data());
        rename->FileNameLength = length;
        memcpy(rename->FileName, path.data(), length);
        if (!SetFileInformationByHandle(output.value, FileRenameInfo, rename, static_cast<DWORD>(storage.size())))
            throw Failure{2, L"The file already exists or Windows could not publish the device list."};
    } catch (...) {
        FILE_DISPOSITION_INFO remove{TRUE};
        SetFileInformationByHandle(output.value, FileDispositionInfo, &remove, sizeof(remove));
        throw;
    }
}
