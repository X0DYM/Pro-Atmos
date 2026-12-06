# Pro-Atmos

[Русский](README.md) · [Contributing](docs/CONTRIBUTING.en.md)

Pro-Atmos is a free parametric equalizer and spatial audio processor for headphones and speakers. It processes system audio on Windows 11 and PipeWire-based Linux desktops. A VST3 plug-in applies saved profiles inside your DAW.

[![Download for Windows](https://img.shields.io/badge/Download%20for%20Windows-x64-2563EB)](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/ProAtmos-Setup-x64.exe)

| System | Download |
| --- | --- |
| Windows 11 x64 | [EXE installer](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/ProAtmos-Setup-x64.exe) · [Portable ZIP](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/ProAtmos-win-x64.zip) |
| Ubuntu 26.04 x64 | [DEB](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/pro-atmos_0.10.0_amd64.deb) · [Offline bundle](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/ProAtmos-0.10.0-ubuntu-26.04-x86_64-offline.tar.gz) |
| Fedora 45 x64 | [RPM](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/pro-atmos-0.10.0-1.fc45.x86_64.rpm) · [Offline bundle](https://github.com/666HELPER666/Pro-Atmos/releases/download/v0.10.0/ProAtmos-0.10.0-fedora-45-x86_64-offline.tar.gz) |

The offline installers, system effects, headphone catalogue and VST3 work without internet access. The local player needs a one-time download before its first use.

[Release notes and SHA-256 checksums](https://github.com/666HELPER666/Pro-Atmos/releases/tag/v0.10.0)

![Pro-Atmos in the New layout, with a test USB output selected and the parametric equalizer and virtual room controls open.](docs/screenshots/equalizer-en.png)

## Get started

On Windows, run `ProAtmos-Setup-x64.exe`, then open **Pro-Atmos** from Start. For a portable installation, extract the entire ZIP and run `ProAtmos.Desktop.exe`. On Linux, install the package for your distribution or extract the offline bundle and run `sudo bash install.sh` from its folder. Open **Pro-Atmos** from the application menu or run `pro-atmos`. [Linux installation and removal](installers/linux/README.md)

At first launch, choose Russian, English or Simplified Chinese and preview the two layouts. Classic puts the band controls to the right of the graph. New gives the graph the full width and puts the controls below it. You can switch language or layout from the app menu.

1. Choose the output your app is playing through. The list shows playback devices made available by the operating system, including USB, HDMI, Bluetooth and virtual outputs. Choose **Headphones** or **Speakers** for that output.
2. On Windows, connect Equalizer APO to the selected output using the installer or the in-app processing setup. A system-wide installation asks for administrator permission and consent to change audio-effect signature verification. Windows **Audio enhancements** must be enabled for the output. Pro-Atmos controls room effects in its own window, and the Windows **Spatial sound** list shows separate system formats. On Linux, processing uses PipeWire and WirePlumber in your session. [Windows audio integration](docs/NATIVE-APO.md) · [WirePlumber smart filters](https://pipewire.pages.freedesktop.org/wireplumber/policies/smart_filters.html)
3. Double-click the graph to add an EQ band. Set its filter type, frequency, gain and Q in the band controls. Output gain applies to the whole chain. Use crossfeed or the natural or wide virtual room with stereo headphones. For speakers, adjust channels individually. [EQ and spatial processing](docs/AUDIO.md)
4. Search the offline headphone catalogue and choose the matching measurement. Check the connection, pads and tuning position shown in the preset. **Correction strength** adjusts the preset and **Deep bass** adjusts a separate shelf. Use **Before** and **After** with processing active to hear the difference before saving. [Headphone measurements and licences](docs/HEADPHONE-PRESETS.md)

Processing can continue when the app window is closed. On Windows, the background monitor refreshes enabled profiles when an output’s sample rate or channel layout changes. ASIO and exclusive WASAPI can bypass the shared system path. The diagnostic display shows the Windows mixer and endpoint PCM formats. Those values do not identify the active Bluetooth codec. [Windows integration and diagnostics](docs/NATIVE-APO.md) · [Bluetooth and LDAC](docs/BLUETOOTH.md)

Use **Export profile** and **Import profile** to move an EQ, gain, room and headphone setup to another output. The `.proatmos.json` file also works with the Pro-Atmos VST3 plug-in. [VST3 installation and use](ProAtmos.Vst3/README.md)

The first time you open a local media file, confirm the player setup. Pro-Atmos downloads mpv-omniphony 0.7.0 and Harletty 0.9.0 from their developers' releases and verifies the checksums. You can play local files offline after setup. The player can render a multichannel PCM WAV, including 7.1.4, to binaural stereo or route the original channels to a speaker layout. [Player and renderer](docs/AUDIO.md) · [Upstream sources and licences](ProAtmos.Core/Media/SOURCE.md)

## Build and verify

Use .NET SDK 10.0.404 as pinned in `global.json`. On Windows, run `scripts/publish.ps1` to build and verify the portable package, then `scripts/build-installer.ps1 -Iscc path-to-ISCC.exe` with Inno Setup 7.1.1. On a matching Linux distribution, run `bash installers/linux/publish.sh ubuntu-26.04 artifacts/release-ubuntu` or `bash installers/linux/publish.sh fedora-45 artifacts/release-fedora`. Builds use upstream dependencies or a prepared cache. Build manifests list the source revision and build inputs. [Windows and Linux build details](README.md#сборка-и-проверка) · [Verification results](docs/VERIFICATION.md)

## Licence

The main Pro-Atmos code is available under GPL-3.0-or-later. You can study and change the code, develop a fork, distribute modified builds and propose improvements to this project. When distributing a modified build, identify the changes and provide recipients with the corresponding source under the GPL. [GPL, sections 2, 5 and 6](LICENSE) · [Contributing](docs/CONTRIBUTING.en.md)

The binaural filters use **KEMAR HRTF measurements © 1994 MIT Media Laboratory, Bill Gardner and Keith Martin**. Keep the licences and credits for the Windows audio components, OPRA data, NAudio and player dependencies when releasing a fork. [KEMAR measurements](https://sound.media.mit.edu/resources/KEMAR.html) · [Windows components](installers/windows/NOTICE.txt) · [OPRA data and credits](docs/HEADPHONE-PRESETS.md) · [NAudio](scripts/licenses/NAudio.txt) · [Player dependencies](ProAtmos.Core/Media/SOURCE.md)
