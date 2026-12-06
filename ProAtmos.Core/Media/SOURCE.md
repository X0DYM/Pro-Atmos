# Компоненты локального плеера

Публичный пакет Pro-Atmos загружает оригинальные mpv-omniphony 0.7.0 и Harletty Bridge 0.9.0 напрямую из официальных релизов после подтверждения в плеере. `PlayerPackage.cs` проверяет размеры и SHA-256 обоих архивов перед распаковкой. В Linux используется официальный AppImage, включая каталог `usr/share/doc` с уведомлениями и лицензиями библиотек. В Windows используются исходные ZIP.

Опубликованный вместе с исходниками `THIRD-PARTY-NOTICES.md` относится к mpv-omniphony `v0.7.0`. `Stage-BundledPlayer.ps1` восстанавливает этот файл и `COPYING` из закреплённой ревизии для локальной сборки. Издатель mpv-omniphony распространяет декодеры отдельно и направляет пользователей к релизу Harletty. [Уведомления mpv-omniphony](https://github.com/mgth/mpv-omniphony/blob/e7cc05acc116ecfa88d6e38bea81388552daafe5/THIRD-PARTY-NOTICES.md) · [Правило упаковки](https://github.com/mgth/mpv-omniphony/blob/e7cc05acc116ecfa88d6e38bea81388552daafe5/.github/workflows/release.yml#L829-L832)

- [mpv-omniphony 0.7.0 — пакеты, условия совместимости и исходные патчи](https://github.com/mgth/Omniphony/releases/tag/mpv-v0.7.0)
- [Исходники упаковки mpv-omniphony, тег v0.7.0](https://github.com/mgth/mpv-omniphony/tree/e7cc05acc116ecfa88d6e38bea81388552daafe5) · [Журнал сборки пакетов](https://github.com/mgth/mpv-omniphony/actions/runs/38448450674)
- [Исходники mpv, тег orender-v0.7.0.1](https://github.com/mgth/mpv/tree/e006f5ca04a1f6c3838ef6e683993eb596c6065a)
- [Исходники Omniphony, тег v0.7.0](https://github.com/mgth/Omniphony/tree/353e135fa01e181bea36d83099a5951fd5c34180)
- [Релиз Harletty Bridge 0.9.0](https://github.com/harletty/harletty-bridge/releases/tag/v0.9.0) · [Исходники](https://github.com/harletty/harletty-bridge/tree/9556bcedfd6e71461d49fd3f03fcfdf87351b67f) · [Лицензии и зависимости](https://github.com/harletty/harletty-bridge/blob/9556bcedfd6e71461d49fd3f03fcfdf87351b67f/README.md#license)

Сценарий сборки Windows использует пакеты Martchus `mingw-w64`, отдельно собирает SRT 1.5.5 и Lua 5.2.4. `mpv.exe --version` сообщает FFmpeg n9.0.2 и libplacebo v7.360.1. В `THIRD-PARTY-NOTICES.md` перечислены основные библиотеки. Он не содержит полный перечень ревизий и патчей всех DLL из Windows ZIP. [Рецепт сборки](https://github.com/mgth/mpv-omniphony/blob/e7cc05acc116ecfa88d6e38bea81388552daafe5/.github/workflows/release.yml) · [Исходники SRT](https://github.com/Haivision/srt/tree/v1.5.5) · [Исходники Lua](https://www.lua.org/ftp/lua-5.2.4.tar.gz)
