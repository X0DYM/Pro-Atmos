# Проверка редактора и Windows-пакета

`dotnet run --project tests/Release09 -c Release -- artifacts/verification-0.9.0/ui` запускает редактор с реальными контролами Avalonia и двумя имитированными аудиовыходами. Тест меняет только данные в памяти. Снимки сохраняются в указанную папку.

`powershell -NoProfile -File tests/Release09/Test-Package.ps1 -PackageDirectory artifacts/publish/win-x64 -EvidenceDirectory artifacts/verification-0.9.0 -CheckWindow` проверяет хеши файлов, команду версии и отчёт выходов Windows. Параметр `-CheckWindow` открывает и закрывает окно из проверяемого пакета на отдельном рабочем столе Windows. Перед этим нужно закрыть другие окна Pro-Atmos Studio. Тест сверяет SHA-256 пользовательских настроек и обнаруженных файлов конфигурации APO до и после проверки.

Действие эквалайзера на физическом выходе, установку и перезапуск служб этими проверками не измеряют.
