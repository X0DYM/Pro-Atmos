# Pro-Atmos spatial audio format for Windows

Draft technical inquiry for Microsoft. Project maintainers can use this text after identifying the applicable partner intake and contact.

Pro-Atmos is a free Windows 11 x64 headphone renderer and equalizer. The current public application configures an endpoint effect through Equalizer APO for PCM processing. We would like to develop a Windows Spatial Sound format that renders the application's audio objects to stereo headphones and is selectable and persistently configurable through Windows Settings.

We found the public client contract for submitting objects and the companion-app contract for selecting a format an app already owns. Which partner intake, agreements and technical interfaces are required to develop and register a new headphone format and its companion app? Is that path available for a free open-source project, and what parts of the implementation could be distributed as open source? [Windows Spatial Sound API](https://learn.microsoft.com/en-us/windows/win32/coreaudio/spatial-sound) · [Companion-app format selection contract](https://learn.microsoft.com/en-us/uwp/api/windows.media.audio.spatialaudiodeviceconfiguration.setdefaultspatialaudioformatasync?view=winrt-26100)

Please identify the applicable Windows, SDK and WDK versions, test package and signing path, store or OEM distribution requirements, and functional acceptance criteria. We propose testing the installed entry in the standard Spatial Sound list on supported stock Windows, selection persistence across reboot, and object localization with representative built-in, USB and Bluetooth stereo endpoints. We can provide an architecture description and synthetic renderer test assets.
