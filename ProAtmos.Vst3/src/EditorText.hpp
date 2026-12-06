#pragma once

#include <array>
#include <string_view>

namespace proatmos {

enum class LoadState { Initial, Selecting, Loaded, Restored, Invalid, DialogUnavailable };
enum class EditorLanguage { English, Russian, Chinese };

struct EditorText {
    const char* heading;
    const char* load;
    const char* fileDialog;
    const char* profiles;
    const char* allFiles;
    std::array<const char*, 6> status;
};

inline const EditorText& editorText(EditorLanguage language)
{
    static constexpr std::array<EditorText, 3> languages {{
        {"Pro-Atmos profile", "Load profile…", "Load Pro-Atmos profile", "Pro-Atmos profiles", "All files", {
            "Choose a .proatmos.json file exported from Pro-Atmos.",
            "Select a profile file.",
            "Profile applied. Save this project to keep it.",
            "Saved profile active.",
            "Could not load this profile. Previous settings kept.",
            "Could not open the file picker."
        }},
        {"Профиль Pro-Atmos", "Загрузить профиль…", "Загрузка профиля Pro-Atmos", "Профили Pro-Atmos", "Все файлы", {
            "Выберите файл .proatmos.json, экспортированный из Pro-Atmos.",
            "Выберите файл профиля.",
            "Профиль применён. Сохраните проект, чтобы оставить его.",
            "Сохранённый профиль активен.",
            "Не удалось загрузить профиль. Прежние настройки сохранены.",
            "Не удалось открыть окно выбора файла."
        }},
        {"Pro-Atmos 配置", "加载配置…", "加载 Pro-Atmos 配置", "Pro-Atmos 配置文件", "所有文件", {
            "请选择从 Pro-Atmos 导出的 .proatmos.json 文件。",
            "请选择配置文件。",
            "配置已应用。保存项目即可保留此配置。",
            "已保存的配置正在生效。",
            "无法加载此配置。已保留原有设置。",
            "无法打开文件选择窗口。"
        }}
    }};
    return languages[static_cast<std::size_t>(language)];
}

inline EditorLanguage languageFor(std::string_view locale)
{
    const auto is = [&](std::string_view language) {
        return locale.starts_with(language) &&
            (locale.size() == language.size() ||
             std::string_view("-_.@").find(locale[language.size()]) != std::string_view::npos);
    };
    if (is("ru")) return EditorLanguage::Russian;
    if (is("zh")) return EditorLanguage::Chinese;
    return EditorLanguage::English;
}

}
