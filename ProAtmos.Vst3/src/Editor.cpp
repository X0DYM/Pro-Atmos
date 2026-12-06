#include "Editor.hpp"
#include "EditorText.hpp"

#include "public.sdk/source/common/pluginview.h"
#include "pluginterfaces/base/keycodes.h"

#include <nlohmann/json.hpp>
#include <algorithm>
#include <cstdlib>
#include <cstring>
#include <fstream>
#include <string>
#include <utility>
#include <vector>

#if defined(_WIN32)
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <commdlg.h>
#include "pluginterfaces/gui/iplugviewcontentscalesupport.h"
#include <cmath>
#elif defined(__linux__)
#include <X11/Xlib.h>
#include <X11/keysym.h>
#include <cairo-xlib.h>
#include <dlfcn.h>
#include <fontconfig/fontconfig.h>
#include <pango/pangocairo.h>
#include <pango/pangofc-fontmap.h>
#include <array>
#include <cerrno>
#include <csignal>
#include <cstdint>
#include <fcntl.h>
#include <spawn.h>
#include <sys/wait.h>
#include <unistd.h>

extern char** environ;
#endif

namespace proatmos {
namespace {

using namespace Steinberg;
using LoadProfile = std::function<bool(const std::filesystem::path&)>;

const ViewRect editorSize(0, 0, 420, 136);
constexpr char fontFile[] = "NotoSansSC-Regular.otf";
constexpr char fontFamily[] = "Noto Sans SC";

std::filesystem::path userConfigDirectory()
{
#if defined(_WIN32)
    if (const auto* local = _wgetenv(L"LOCALAPPDATA"); local && *local)
        return std::filesystem::path(local) / "ProAtmos";
#else
    if (const auto* xdg = std::getenv("XDG_CONFIG_HOME"); xdg && std::filesystem::path(xdg).is_absolute())
        return std::filesystem::path(xdg) / "pro-atmos";
    if (const auto* home = std::getenv("HOME"); home && *home)
        return std::filesystem::path(home) / ".config" / "pro-atmos";
#endif
    return {};
}

EditorLanguage systemLanguage()
{
#if defined(_WIN32)
    wchar_t locale[LOCALE_NAME_MAX_LENGTH]{};
    if (GetUserDefaultLocaleName(locale, LOCALE_NAME_MAX_LENGTH) != 0) {
        const char prefix[]{static_cast<char>(locale[0]), static_cast<char>(locale[1]), 0};
        return languageFor(prefix);
    }
#else
    for (const char* name : {"LC_ALL", "LC_MESSAGES", "LANG"}) {
        if (const auto* locale = std::getenv(name); locale && *locale)
            return languageFor(locale);
    }
#endif
    return EditorLanguage::English;
}

std::size_t readLanguageSettings(const std::filesystem::path& path, std::array<char, 4097>& buffer)
{
#if defined(_WIN32)
    const auto file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE)
        return 0;
    DWORD length = 0;
    const bool success = ReadFile(file, buffer.data(), static_cast<DWORD>(buffer.size()), &length, nullptr);
    CloseHandle(file);
    return success ? length : 0;
#else
    std::ifstream input(path, std::ios::binary);
    input.read(buffer.data(), buffer.size());
    return input.eof() ? static_cast<std::size_t>(input.gcount()) : 0;
#endif
}

EditorLanguage configuredLanguage() noexcept
{
    try {
        const auto directory = userConfigDirectory();
        if (!directory.empty()) {
            const auto path = directory / "user-interface.json";
            std::error_code error;
            if (std::filesystem::is_regular_file(path, error) && !error) {
                std::array<char, 4097> data{};
                const auto length = readLanguageSettings(path, data);
                if (length != 0 && length < data.size()) {
                    const auto settings = nlohmann::json::parse(data.data(), data.data() + length, nullptr, false);
                    if (const auto language = settings.find("Language"); language != settings.end() && language->is_string()) {
                        const auto& value = language->get_ref<const std::string&>();
                        if (value == "ru-RU" || value == "en-US" || value == "zh-Hans")
                            return languageFor(value);
                    }
                }
            }
        }
    } catch (const std::exception&) {
    }
    return systemLanguage();
}

std::filesystem::path bundledFont()
{
    static const char moduleAnchor = 0;
    std::filesystem::path module;
#if defined(_WIN32)
    HMODULE handle{};
    if (GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&moduleAnchor), &handle)) {
        std::wstring path(32768, L'\0');
        const auto length = GetModuleFileNameW(handle, path.data(), static_cast<DWORD>(path.size()));
        if (length != 0 && length < path.size())
            module = path.substr(0, length);
    }
#else
    Dl_info info{};
    if (dladdr(&moduleAnchor, &info) && info.dli_fname)
        module = info.dli_fname;
#endif
    return module.empty() ? module : module.parent_path().parent_path() / "Resources" / "fonts" / fontFile;
}

bool isActivationKey(char16 key, int16 keyMessage)
{
    return key == u'\r' || key == u' ' || keyMessage == KEY_RETURN || keyMessage == KEY_SPACE;
}

bool loadProfile(const LoadProfile& onLoad, const std::filesystem::path& path) noexcept
{
    try {
        return onLoad(path);
    } catch (...) {
        return false;
    }
}

#if defined(_WIN32)

std::wstring wide(const char* text)
{
    const auto count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, nullptr, 0);
    if (!count)
        return {};
    std::wstring result(count, L'\0');
    MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text, -1, result.data(), count);
    result.pop_back();
    return result;
}

class ProfileEditor final : public CPluginView, public IPlugViewContentScaleSupport {
public:
    ProfileEditor(LoadProfile onLoad, bool snapshotLoaded)
        : CPluginView(&editorSize), onLoad(std::move(onLoad)),
          state(snapshotLoaded ? LoadState::Restored : LoadState::Initial) {}

    ~ProfileEditor() override { close(); }

    tresult PLUGIN_API isPlatformTypeSupported(FIDString type) override
    {
        return type && std::strcmp(type, kPlatformTypeHWND) == 0 ? kResultTrue : kResultFalse;
    }

    tresult PLUGIN_API attached(void* parent, FIDString type) override
    {
        if (!parent || window || isPlatformTypeSupported(type) != kResultTrue)
            return kInvalidArgument;

        auto parentWindow = static_cast<HWND>(parent);
        window = CreateWindowExW(WS_EX_CONTROLPARENT, L"STATIC", L"", WS_CHILD | WS_CLIPCHILDREN,
            0, 0, getRect().getWidth(), getRect().getHeight(), parentWindow, nullptr, nullptr, nullptr);
        if (!window)
            return kResultFalse;

        SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(this));
        SetLastError(ERROR_SUCCESS);
        auto previous = SetWindowLongPtrW(window, GWLP_WNDPROC, reinterpret_cast<LONG_PTR>(windowProcedure));
        if (!previous && GetLastError() != ERROR_SUCCESS) {
            close();
            return kResultFalse;
        }
        originalProcedure = reinterpret_cast<WNDPROC>(previous);

        title = CreateWindowExW(0, L"STATIC", L"", WS_VISIBLE | WS_CHILD,
            0, 0, 0, 0, window, nullptr, nullptr, nullptr);
        status = CreateWindowExW(0, L"STATIC", L"", WS_VISIBLE | WS_CHILD,
            0, 0, 0, 0, window, nullptr, nullptr, nullptr);
        button = CreateWindowExW(0, L"BUTTON", L"", WS_VISIBLE | WS_CHILD | WS_TABSTOP | BS_PUSHBUTTON,
            0, 0, 0, 0, window, reinterpret_cast<HMENU>(loadButtonId), nullptr, nullptr);
        if (!title || !status || !button) {
            close();
            return kResultFalse;
        }

        brush = CreateSolidBrush(background);
        privateFont = bundledFont();
        fontRegistered = !privateFont.empty() && AddFontResourceExW(privateFont.c_str(), FR_PRIVATE, nullptr) > 0;
        refreshLanguage(true);
        if (!scaleFromHost)
            useParentDpi();
        else
            setFont(dpi);
        arrange();
        SetTimer(window, languageTimerId, 1000, nullptr);
        ShowWindow(window, SW_SHOWNA);
        return CPluginView::attached(parent, type);
    }

    tresult PLUGIN_API onSize(ViewRect* rectangle) override
    {
        if (!rectangle || rectangle->getWidth() <= 0 || rectangle->getHeight() <= 0)
            return kInvalidArgument;
        CPluginView::onSize(rectangle);
        if (window) {
            MoveWindow(window, 0, 0, rectangle->getWidth(), rectangle->getHeight(), TRUE);
            arrange();
        }
        return kResultOk;
    }

    tresult PLUGIN_API onKeyDown(char16 key, int16 keyMessage, int16) override
    {
        if (window && isActivationKey(key, keyMessage)) {
            chooseProfile();
            return kResultTrue;
        }
        return kResultFalse;
    }

    tresult PLUGIN_API setContentScaleFactor(ScaleFactor factor) override
    {
        if (!(factor >= 0.5f && factor <= 4.0f))
            return kInvalidArgument;
        const auto nextDpi = static_cast<UINT>(std::lround(96 * factor));
        const auto result = resizeForDpi(nextDpi);
        if (result == kResultOk)
            scaleFromHost = true;
        return result;
    }

    tresult PLUGIN_API removed() override
    {
        close();
        return CPluginView::removed();
    }

    OBJ_METHODS(ProfileEditor, CPluginView)
    DEFINE_INTERFACES
        DEF_INTERFACE(IPlugViewContentScaleSupport)
    END_DEFINE_INTERFACES(CPluginView)
    REFCOUNT_METHODS(CPluginView)

private:
    static constexpr INT_PTR loadButtonId = 1001;
    static constexpr UINT_PTR languageTimerId = 1002;
    static constexpr COLORREF background = RGB(26, 30, 34);
    static constexpr COLORREF foreground = RGB(226, 231, 236);

    static LRESULT CALLBACK windowProcedure(HWND handle, UINT message, WPARAM wParam, LPARAM lParam)
    {
        auto* editor = reinterpret_cast<ProfileEditor*>(GetWindowLongPtrW(handle, GWLP_USERDATA));
        if (editor) {
            switch (message) {
            case WM_COMMAND:
                if (LOWORD(wParam) == loadButtonId && HIWORD(wParam) == BN_CLICKED) {
                    editor->chooseProfile();
                    return 0;
                }
                break;
            case WM_TIMER:
                if (wParam == languageTimerId) {
                    editor->refreshLanguage();
                    return 0;
                }
                break;
            case WM_ERASEBKGND:
                if (editor->brush) {
                    RECT area{};
                    GetClientRect(handle, &area);
                    FillRect(reinterpret_cast<HDC>(wParam), &area, editor->brush);
                    return 1;
                }
                break;
            case WM_CTLCOLORSTATIC:
                if (editor->brush) {
                    auto context = reinterpret_cast<HDC>(wParam);
                    SetTextColor(context, foreground);
                    SetBkColor(context, background);
                    return reinterpret_cast<LRESULT>(editor->brush);
                }
                break;
            case WM_DPICHANGED_AFTERPARENT:
                if (!editor->scaleFromHost)
                    editor->useParentDpi();
                return 0;
            case WM_NCDESTROY:
                editor->window = nullptr;
                editor->title = nullptr;
                editor->status = nullptr;
                editor->button = nullptr;
                SetWindowLongPtrW(handle, GWLP_USERDATA, 0);
                break;
            default:
                break;
            }
            if (editor->originalProcedure)
                return CallWindowProcW(editor->originalProcedure, handle, message, wParam, lParam);
        }
        return DefWindowProcW(handle, message, wParam, lParam);
    }

    tresult resizeForDpi(UINT nextDpi)
    {
        if (nextDpi == 0)
            return kInvalidArgument;
        const auto previousDpi = dpi;
        dpi = nextDpi;
        ViewRect requested(0, 0, scaled(editorSize.getWidth()), scaled(editorSize.getHeight()));
        if (plugFrame && plugFrame->resizeView(this, &requested) != kResultOk) {
            dpi = previousDpi;
            return kResultFalse;
        }
        onSize(&requested);
        if (window)
            setFont(nextDpi);
        return kResultOk;
    }

    void useParentDpi()
    {
        const auto actualDpi = GetDpiForWindow(window);
        if (actualDpi && actualDpi != dpi && resizeForDpi(actualDpi) == kResultOk)
            return;
        setFont(dpi);
    }

    void setFont(UINT newDpi)
    {
        dpi = newDpi ? newDpi : 96;
        auto newFont = CreateFontW(-scaled(14), 0, 0, 0, FW_NORMAL, FALSE, FALSE, FALSE,
            DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, DEFAULT_QUALITY,
            DEFAULT_PITCH | FF_DONTCARE,
            language == EditorLanguage::Chinese && fontRegistered ? wide(fontFamily).c_str() : L"Segoe UI");
        if (!newFont)
            return;
        for (auto handle : {title, status, button})
            SendMessageW(handle, WM_SETFONT, reinterpret_cast<WPARAM>(newFont), TRUE);
        if (font)
            DeleteObject(font);
        font = newFont;
    }

    int scaled(int units) const { return MulDiv(units, static_cast<int>(dpi), 96); }

    void arrange()
    {
        const int contentWidth = std::max(1, getRect().getWidth() - scaled(32));
        MoveWindow(title, scaled(16), scaled(13), contentWidth, scaled(21), TRUE);
        MoveWindow(button, scaled(16), scaled(39), scaled(168), scaled(32), TRUE);
        MoveWindow(status, scaled(16), scaled(84), contentWidth, scaled(36), TRUE);
    }

    void updateState(LoadState nextState)
    {
        state = nextState;
        if (status)
            SetWindowTextW(status, wide(editorText(language).status[static_cast<std::size_t>(state)]).c_str());
    }

    void refreshLanguage(bool force = false)
    {
        const auto next = configuredLanguage();
        if (!force && next == language)
            return;
        language = next;
        const auto& text = editorText(language);
        SetWindowTextW(title, wide(text.heading).c_str());
        SetWindowTextW(button, wide(text.load).c_str());
        updateState(state);
        if (!force)
            setFont(dpi);
    }

    void chooseProfile()
    {
        if (state == LoadState::Selecting)
            return;
        const auto previousState = state;
        refreshLanguage();
        updateState(LoadState::Selecting);
        const IPtr<IPlugView> keepAlive(this);
        std::vector<wchar_t> filename(32768);
        OPENFILENAMEW dialog{};
        dialog.lStructSize = sizeof(dialog);
        dialog.hwndOwner = window;
        const auto& text = editorText(language);
        auto filter = wide(text.profiles);
        filter.push_back(L'\0');
        filter += L"*.proatmos.json";
        filter.push_back(L'\0');
        filter += wide(text.allFiles);
        filter.push_back(L'\0');
        filter += L"*.*";
        filter.push_back(L'\0');
        const auto dialogTitle = wide(text.fileDialog);
        dialog.lpstrFilter = filter.c_str();
        dialog.lpstrFile = filename.data();
        dialog.nMaxFile = static_cast<DWORD>(filename.size());
        dialog.lpstrTitle = dialogTitle.c_str();
        dialog.Flags = OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR | OFN_EXPLORER;
        if (GetOpenFileNameW(&dialog)) {
            if (window) {
                const bool loaded = loadProfile(onLoad, std::filesystem::path(filename.data()));
                updateState(loaded ? LoadState::Loaded : LoadState::Invalid);
            }
        } else {
            updateState(CommDlgExtendedError() == 0 ? previousState : LoadState::DialogUnavailable);
        }
    }

    void close()
    {
        if (window) {
            KillTimer(window, languageTimerId);
            DestroyWindow(window);
        }
        window = nullptr;
        title = nullptr;
        status = nullptr;
        button = nullptr;
        originalProcedure = nullptr;
        if (brush) {
            DeleteObject(brush);
            brush = nullptr;
        }
        if (font) {
            DeleteObject(font);
            font = nullptr;
        }
        if (fontRegistered) {
            RemoveFontResourceExW(privateFont.c_str(), FR_PRIVATE, nullptr);
            fontRegistered = false;
        }
    }

    const LoadProfile onLoad;
    LoadState state;
    EditorLanguage language = EditorLanguage::English;
    std::filesystem::path privateFont;
    HWND window = nullptr;
    HWND title = nullptr;
    HWND status = nullptr;
    HWND button = nullptr;
    WNDPROC originalProcedure = nullptr;
    HBRUSH brush = nullptr;
    HFONT font = nullptr;
    UINT dpi = 96;
    bool scaleFromHost = false;
    bool fontRegistered = false;
};

#elif defined(__linux__)

class ProfileEditor final : public CPluginView, public Linux::IEventHandler, public Linux::ITimerHandler {
public:
    ProfileEditor(LoadProfile onLoad, FUnknown* hostContext, bool snapshotLoaded)
        : CPluginView(&editorSize), onLoad(std::move(onLoad)), hostContext(hostContext),
          state(snapshotLoaded ? LoadState::Restored : LoadState::Initial) {}

    ~ProfileEditor() override { close(); }

    tresult PLUGIN_API isPlatformTypeSupported(FIDString type) override
    {
        return type && std::strcmp(type, kPlatformTypeX11EmbedWindowID) == 0 ? kResultTrue : kResultFalse;
    }

    tresult PLUGIN_API attached(void* parent, FIDString type) override
    {
        if (!parent || display || isPlatformTypeSupported(type) != kResultTrue)
            return kInvalidArgument;
        runLoop = FUnknownPtr<Linux::IRunLoop>(plugFrame.get());
        if (!runLoop)
            runLoop = FUnknownPtr<Linux::IRunLoop>(hostContext.get());
        if (!runLoop)
            return kResultFalse;
        display = XOpenDisplay(nullptr);
        if (!display) {
            close();
            return kResultFalse;
        }

        const auto parentId = static_cast<Window>(reinterpret_cast<std::uintptr_t>(parent));
        XWindowAttributes attributes{};
        if (!XGetWindowAttributes(display, parentId, &attributes)) {
            close();
            return kResultFalse;
        }
        const auto background = BlackPixelOfScreen(attributes.screen);
        window = XCreateSimpleWindow(display, parentId, 0, 0, getRect().getWidth(), getRect().getHeight(),
            0, background, background);
        surface = cairo_xlib_surface_create(display, window, attributes.visual,
            getRect().getWidth(), getRect().getHeight());
        fontMap = pango_cairo_font_map_new_for_font_type(CAIRO_FONT_TYPE_FT);
        if (cairo_surface_status(surface) != CAIRO_STATUS_SUCCESS || !fontMap) {
            close();
            return kResultFalse;
        }
        if (auto* fonts = FcInitLoadConfigAndFonts()) {
            const auto path = bundledFont();
            fontRegistered = !path.empty() &&
                FcConfigAppFontAddFile(fonts, reinterpret_cast<const FcChar8*>(path.c_str()));
            pango_fc_font_map_set_config(PANGO_FC_FONT_MAP(fontMap), fonts);
            FcConfigDestroy(fonts);
        }
        language = configuredLanguage();
        constexpr long events = ExposureMask | ButtonPressMask | KeyPressMask | FocusChangeMask | StructureNotifyMask;
        XSelectInput(display, window, events);
        const auto embedInfo = XInternAtom(display, "_XEMBED_INFO", False);
        const unsigned long information[] = {0, 1};
        XChangeProperty(display, window, embedInfo, embedInfo, 32, PropModeReplace,
            reinterpret_cast<const unsigned char*>(information), 2);
        if (runLoop->registerEventHandler(this, ConnectionNumber(display)) != kResultOk) {
            close();
            return kResultFalse;
        }
        listening = true;
        polling = runLoop->registerTimer(this, 100) == kResultOk;
        XMapWindow(display, window);
        XFlush(display);
        return CPluginView::attached(parent, type);
    }

    tresult PLUGIN_API onSize(ViewRect* rectangle) override
    {
        if (!rectangle || rectangle->getWidth() <= 0 || rectangle->getHeight() <= 0)
            return kInvalidArgument;
        CPluginView::onSize(rectangle);
        if (display && window) {
            XResizeWindow(display, window, rectangle->getWidth(), rectangle->getHeight());
            cairo_xlib_surface_set_size(surface, rectangle->getWidth(), rectangle->getHeight());
            draw();
        }
        return kResultOk;
    }

    tresult PLUGIN_API onKeyDown(char16 key, int16 keyMessage, int16) override
    {
        if (display && window && isActivationKey(key, keyMessage)) {
            chooseProfile();
            return kResultTrue;
        }
        return kResultFalse;
    }

    tresult PLUGIN_API removed() override
    {
        close();
        return CPluginView::removed();
    }

    void PLUGIN_API onFDIsSet(Linux::FileDescriptor) override
    {
        while (display && XPending(display) > 0) {
            XEvent event{};
            XNextEvent(display, &event);
            switch (event.type) {
            case Expose:
                if (event.xexpose.count == 0)
                    draw();
                break;
            case ButtonPress:
                if (event.xbutton.button == Button1 && event.xbutton.x >= 16 && event.xbutton.x <= 184 &&
                    event.xbutton.y >= 39 && event.xbutton.y <= 72)
                    chooseProfile();
                break;
            case KeyPress: {
                const auto key = XLookupKeysym(&event.xkey, 0);
                if (key == XK_Return || key == XK_KP_Enter || key == XK_space)
                    chooseProfile();
                break;
            }
            case FocusIn:
                focused = true;
                language = configuredLanguage();
                draw();
                break;
            case FocusOut:
                focused = false;
                draw();
                break;
            case DestroyNotify:
                window = 0;
                break;
            default:
                break;
            }
        }
    }

    void PLUGIN_API onTimer() override
    {
        if (++ticks == 10) {
            ticks = 0;
            const auto next = configuredLanguage();
            if (next != language) {
                language = next;
                draw();
            }
        }
        if (child <= 0)
            return;
        const IPtr<IPlugView> keepAlive(this);
        if (!readDialogOutput())
            return;

        int result = 0;
        const auto waited = waitpid(child, &result, WNOHANG);
        if (waited == 0 || (waited < 0 && errno == EINTR))
            return;
        child = -1;
        if (!readDialogOutput())
            return;
        closePipe();

        if (waited > 0 && WIFEXITED(result) && WEXITSTATUS(result) == 0 &&
            !selected.empty() && selected.back() == '\n') {
            selected.pop_back();
            const bool loaded = !selected.empty() && loadProfile(onLoad, std::filesystem::path(selected));
            updateState(loaded ? LoadState::Loaded : LoadState::Invalid);
        } else {
            updateState(previousState);
        }
        selected.clear();
    }

    OBJ_METHODS(ProfileEditor, CPluginView)
    DEFINE_INTERFACES
        DEF_INTERFACE(Linux::IEventHandler)
        DEF_INTERFACE(Linux::ITimerHandler)
    END_DEFINE_INTERFACES(CPluginView)
    REFCOUNT_METHODS(CPluginView)

private:
    bool readDialogOutput()
    {
        std::array<char, 4096> bytes{};
        for (;;) {
            const auto count = read(pipeIn, bytes.data(), bytes.size());
            if (count < 0 && errno == EINTR)
                continue;
            if (count <= 0)
                return true;
            selected.append(bytes.data(), static_cast<std::size_t>(count));
            if (selected.size() > 32768) {
                stopDialog();
                updateState(LoadState::Invalid);
                return false;
            }
        }
    }

    void draw()
    {
        if (!display || !window)
            return;
        auto* graphics = cairo_create(surface);
        const auto setColor = [&](unsigned red, unsigned green, unsigned blue) {
            cairo_set_source_rgb(graphics, red / 255.0, green / 255.0, blue / 255.0);
        };
        setColor(26, 30, 34);
        cairo_paint(graphics);
        if (focused)
            setColor(226, 231, 236);
        else
            setColor(159, 225, 197);
        cairo_rectangle(graphics, 16.5, 39.5, 167, 32);
        cairo_set_line_width(graphics, 1);
        cairo_stroke(graphics);
        setColor(226, 231, 236);

        auto* context = pango_font_map_create_context(fontMap);
        const char* locale = language == EditorLanguage::Chinese ? "zh-cn" :
            language == EditorLanguage::Russian ? "ru" : "en";
        pango_context_set_language(context, pango_language_from_string(locale));
        pango_cairo_update_context(graphics, context);
        auto* layout = pango_layout_new(context);
        auto* description = pango_font_description_new();
        pango_font_description_set_family(description, fontRegistered ? fontFamily : "sans-serif");
        pango_font_description_set_absolute_size(description, 14 * PANGO_SCALE);
        pango_layout_set_font_description(layout, description);
        pango_font_description_free(description);
        pango_layout_set_wrap(layout, PANGO_WRAP_WORD_CHAR);
        pango_layout_set_ellipsize(layout, PANGO_ELLIPSIZE_END);
        const auto drawText = [&](const char* value, double x, double y, int width, int lines) {
            pango_layout_set_width(layout, width * PANGO_SCALE);
            pango_layout_set_height(layout, -lines);
            pango_layout_set_text(layout, value, -1);
            cairo_move_to(graphics, x, y);
            pango_cairo_show_layout(graphics, layout);
        };
        const auto& text = editorText(language);
        const int contentWidth = std::max(1, getRect().getWidth() - 32);
        drawText(text.heading, 16, 9, contentWidth, 1);
        drawText(text.load, 29, 46, 141, 1);
        drawText(text.status[static_cast<std::size_t>(state)], 16, 84, contentWidth, 2);
        g_object_unref(layout);
        g_object_unref(context);
        cairo_destroy(graphics);
        cairo_surface_flush(surface);
        XFlush(display);
    }

    void updateState(LoadState nextState)
    {
        state = nextState;
        draw();
    }

    void stopDialog()
    {
        closePipe();
        if (child > 0) {
            pid_t pending;
            do {
                pending = waitpid(child, nullptr, WNOHANG);
            } while (pending < 0 && errno == EINTR);
            if (pending == 0) {
                kill(child, SIGKILL);
                while (waitpid(child, nullptr, 0) < 0 && errno == EINTR) {}
            }
            child = -1;
        }
        selected.clear();
    }

    void closePipe()
    {
        if (pipeIn >= 0) {
            ::close(pipeIn);
            pipeIn = -1;
        }
    }

    void chooseProfile()
    {
        if (child > 0)
            return;
        language = configuredLanguage();
        selected.clear();
        previousState = state;
        if (!startDialog()) {
            updateState(LoadState::DialogUnavailable);
            return;
        }
        updateState(LoadState::Selecting);
    }

    bool startDialog()
    {
        if (!polling)
            return false;
        int pipeEnds[2];
        if (pipe2(pipeEnds, O_CLOEXEC) != 0)
            return false;
        pipeIn = pipeEnds[0];
        const int out = pipeEnds[1];
        posix_spawn_file_actions_t actions;
        int error = posix_spawn_file_actions_init(&actions);
        if (error == 0) {
            error = posix_spawn_file_actions_adddup2(&actions, out, STDOUT_FILENO);
            if (error == 0 && fcntl(pipeIn, F_SETFL, O_NONBLOCK) != -1) {
                char executable[] = "/usr/bin/zenity";
                char selectFile[] = "--file-selection";
                const auto& text = editorText(language);
                std::string windowTitle = std::string("--title=") + text.fileDialog;
                std::string filter = std::string("--file-filter=") + text.profiles + " | *.proatmos.json";
                char* arguments[] = {executable, selectFile, windowTitle.data(), filter.data(), nullptr};
                std::string fontSetting;
                std::vector<char*> pickerEnvironment;
                if (language == EditorLanguage::Chinese && fontRegistered) {
                    const auto config = bundledFont().parent_path() / "font-picker.conf";
                    std::error_code fileError;
                    if (std::filesystem::is_regular_file(config, fileError)) {
                        for (char** setting = environ; *setting; ++setting)
                            if (!std::string_view(*setting).starts_with("FONTCONFIG_FILE="))
                                pickerEnvironment.push_back(*setting);
                        fontSetting = "FONTCONFIG_FILE=" + config.string();
                        pickerEnvironment.push_back(fontSetting.data());
                        pickerEnvironment.push_back(nullptr);
                    }
                }
                error = posix_spawn(&child, executable, &actions, nullptr, arguments,
                    pickerEnvironment.empty() ? environ : pickerEnvironment.data());
            } else if (error == 0) {
                error = errno;
            }
            posix_spawn_file_actions_destroy(&actions);
        }
        ::close(out);
        if (error == 0)
            return true;
        stopDialog();
        return false;
    }

    void close()
    {
        stopDialog();
        if (listening) {
            runLoop->unregisterEventHandler(this);
            listening = false;
        }
        if (polling) {
            runLoop->unregisterTimer(this);
            polling = false;
        }
        if (fontMap) {
            g_object_unref(fontMap);
            fontMap = nullptr;
        }
        if (surface) {
            cairo_surface_destroy(surface);
            surface = nullptr;
        }
        if (display) {
            XCloseDisplay(display);
            display = nullptr;
            window = 0;
        }
        if (state == LoadState::Selecting)
            state = previousState;
        runLoop = FUnknownPtr<Linux::IRunLoop>();
    }

    const LoadProfile onLoad;
    IPtr<FUnknown> hostContext;
    LoadState state;
    LoadState previousState = LoadState::Initial;
    EditorLanguage language = EditorLanguage::English;
    FUnknownPtr<Linux::IRunLoop> runLoop;
    Display* display = nullptr;
    Window window = 0;
    cairo_surface_t* surface = nullptr;
    PangoFontMap* fontMap = nullptr;
    int ticks = 0;
    bool fontRegistered = false;
    bool listening = false;
    bool polling = false;
    bool focused = false;
    int pipeIn = -1;
    pid_t child = -1;
    std::string selected;
};

#endif

}

Steinberg::IPlugView* createProfileEditor(LoadProfile onLoad, [[maybe_unused]] Steinberg::FUnknown* hostContext,
    bool snapshotLoaded)
{
#if defined(_WIN32)
    return new ProfileEditor(std::move(onLoad), snapshotLoaded);
#elif defined(__linux__)
    return new ProfileEditor(std::move(onLoad), hostContext, snapshotLoaded);
#else
    return nullptr;
#endif
}

}
