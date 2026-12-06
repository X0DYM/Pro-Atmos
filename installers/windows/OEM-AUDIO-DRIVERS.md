# Автономная установка драйвера аудиоинтерфейса

Windows использует комплектные USB Audio Class и другие системные драйверы там, где их поддерживает оборудование. Для интерфейса со своим драйвером возьмите пакет производителя для точной модели и версии Windows. Частные драйверы производителей распространяются в составе их собственных пакетов. [Системные драйверы USB в Windows](https://learn.microsoft.com/en-us/windows-hardware/drivers/usbcon/supported-usb-classes)

Для распакованного пакета с INF и CAT используйте `Install-OemAudioDriver.ps1` из папки `Support` комплекта Pro-Atmos. В Windows PowerShell выберите аудиоконтроллер по имени и идентификатору, который покажет команда.

```powershell
Get-PnpDevice -Class Media -PresentOnly | Select-Object FriendlyName, InstanceId
.\Install-OemAudioDriver.ps1 -InfPath 'D:\Drivers\Audio\driver.inf' -DeviceInstanceId '<InstanceId>'
```

Проверка по умолчанию использует `SetupAPI`, чтобы проверить класс `Media`, подпись выбранного INF в соответствующем каталоге и применимость пакета к указанному контроллеру. Полноту драйвера и пригодность его файлов при добавлении проверяет Windows. [Проверка подписи INF](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupverifyinffilew) · [Проверка совместимых драйверов](https://learn.microsoft.com/en-us/windows/win32/api/setupapi/nf-setupapi-setupdibuilddriverinfolist)

В PowerShell от имени администратора добавьте `-Action Stage` для записи в хранилище драйверов. `-Action Install` также предлагает Windows установить драйвер для всех подходящих устройств. Для предварительного просмотра любого действия добавьте `-WhatIf`. После установки скрипт выводит активный INF выбранного устройства либо сообщает, что нужна перезагрузка. Windows сохраняет свой порядок выбора драйвера. [Команды PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax)

Если производитель поставляет драйвер вместе с панелью управления, прошивкой или несколькими пакетами, запускайте официальный установщик. Проверьте драйвер в «Диспетчере устройств», затем обновите список выходов в Pro-Atmos. OEM-драйвер обслуживает сам интерфейс, поэтому при удалении Pro-Atmos он остаётся в системе.
