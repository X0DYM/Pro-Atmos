# Pro-Atmos

[Русский](README.md) · [Contributing](docs/CONTRIBUTING.en.md)

Pro-Atmos is a free parametric equalizer and spatial audio processor for headphones and speakers. It processes system audio on Windows 11 and PipeWire-based Linux desktops. A VST3 plug-in applies saved profiles inside your DAW.

**Version 0.11.0** · A new home screen, sound variants for each output and a separate draft for each variant.

[![Download for Windows](https://img.shields.io/badge/Download%20for%20Windows-x64-2563EB)](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/ProAtmos-Setup-x64.exe)

| System | Download |
| --- | --- |
| Windows 11 x64 | [EXE installer](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/ProAtmos-Setup-x64.exe) · [Portable ZIP](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/ProAtmos-win-x64.zip) |
| Ubuntu 26.04 x64 | [DEB](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/pro-atmos_0.11.0_amd64.deb) · [Offline bundle](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/ProAtmos-0.11.0-ubuntu-26.04-x86_64-offline.tar.gz) |
| Fedora 45 x64 | [RPM](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/pro-atmos-0.11.0-1.fc45.x86_64.rpm) · [Offline bundle](https://github.com/X0DYM/Pro-Atmos/releases/download/v0.11.0/ProAtmos-0.11.0-fedora-45-x86_64-offline.tar.gz) |

The offline installers, system effects, headphone catalogue and VST3 work without internet access. The local player needs a one-time download before its first use. When you first attach Equalizer APO, the installer may ask you to restart Windows. Restart before testing the sound. Close all dialogs and the main window before uninstalling.

[Release notes and SHA-256 checksums](https://github.com/X0DYM/Pro-Atmos/releases/tag/v0.11.0)

![Pro-Atmos 0.11.0 home screen](docs/screenshots/sound-en.png)

[Parametric equalizer](docs/screenshots/equalizer-en.png)

## Get started

On Windows, run `ProAtmos-Setup-x64.exe`, then open **Pro-Atmos** from Start. For a portable installation, extract the entire ZIP and run `ProAtmos.Desktop.exe`. On Linux, install the package for your distribution or extract the offline bundle and run `sudo bash install.sh` from its folder. Open **Pro-Atmos** from the application menu or run `pro-atmos`. [Linux installation and removal](installers/linux/README.md)

### First steps in 0.11.0

1. Choose English, Russian or Simplified Chinese. You can change the language in the app menu. The **Sound** and **Equalizer** tabs adjust to the size of the window.
2. Select the output playing your audio. The list includes USB, HDMI, Bluetooth and virtual outputs exposed by the operating system. Choose **Headphones** or **Speakers**. Pro-Atmos remembers your choice when a DAC disconnects.
3. On Windows, attach Equalizer APO to the selected output using the installer or the in-app processing setup. A system-wide installation asks for administrator permission and consent to change audio-effect signature verification. Enable **Audio enhancements** for the output. On Linux, processing uses PipeWire and WirePlumber in your session. [Equalizer APO 1.4.2](https://sourceforge.net/projects/equalizerapo/files/1.4.2/) · [WirePlumber smart filters](https://pipewire.pages.freedesktop.org/wireplumber/policies/smart_filters.html)
4. For stereo headphones, find your model in the offline catalogue. Match the measurement to your pads and the tuning positions on both earcups, where applicable. **Correction strength** adjusts the preset. **Deep bass** adjusts a separate shelf. [Headphone measurements and licences](docs/HEADPHONE-PRESETS.md) · [Manufacturer data](docs/HEADPHONE-CATALOG-SOURCES.md)
5. Turn processing on. Choose Crossfeed to blend the stereo channels, or select a natural or wide virtual room. **Depth** adjusts early room reflections. At the bottom of the window, choose the room, Crossfeed or the headphone profile with deep bass. **Before** temporarily bypasses just that effect on the selected system output. **After** restores it. Loudness can change during comparison. [Measurements on speech, bass and wide stereo](docs/LOUDNESS-011.md)

### Save a sound variant

Each output has its own variants. When upgrading from 0.10.0, your existing settings become the **Main** variant for that output. To make a second variant for games, click **+**, copy your current settings and name it “Games”. Select a variant by name to switch.

- With processing on, you hear edits as you make them. Each variant keeps its own draft across switches and restarts. **Save** updates the saved variant. **Discard changes** restores its saved settings.
- Each variant stores the headphone model, correction, deep bass, EQ and spatial settings. All variants on the same output share **Output gain**, the headphones or speakers setting and the processing switch. Different EQ curves can still sound louder or quieter at the same gain. Open **Gain details** below the slider to see the static gain applied at each stage.
- Use the variant menu to rename or delete a variant. Deletion requires confirmation and leaves at least one variant per output.

### Equalizer and profile transfer

With Crossfeed selected or spatial processing off, the home screen shows a frequency response graph and three quick bands. Open **Equalizer** to fine-tune those same bands. Double-click the graph to add a band, then set the filter type, frequency, gain and Q. To correct one speaker, select its channel first. Use Ctrl and the mouse wheel to zoom, drag the grid to pan and press Home to reset the view. Resetting the EQ requires confirmation and leaves the shared output gain unchanged. [EQ settings and REW filter import](docs/AUDIO.md)

Choose **Export profile** to transfer your current settings. Select another output and choose **Import profile**. Check the gain before confirming because it applies to every variant on that output. A `.proatmos.json` file contains one profile with manual EQ, output gain, spatial settings and headphone settings. You can also load it in the [VST3 plug-in](ProAtmos.Vst3/README.md).

## Diagnostics and local playback

Processing can continue when the app window is closed. On Windows, the background monitor refreshes enabled profiles when an output’s sample rate or channel layout changes. On Linux, the filter runs in your user session.

If you hear no change, check which output your game or browser uses. Select **Check output**, review the effect connection and click **Check signal** while audio is playing. Detecting audio alone cannot prove that the filters ran. Use **Support** to review and copy a short report. The detailed local report can contain device names.

On Windows, ASIO and exclusive WASAPI can bypass the shared system path. Pro-Atmos controls room effects in its own window, and the Windows **Spatial sound** list shows separate system formats. PCM sample rate and bit depth alone cannot identify the active Bluetooth codec. [Windows integration and diagnostics](docs/NATIVE-APO.md) · [Bluetooth and LDAC](docs/BLUETOOTH.md)

The first time you open a local media file, confirm the player setup. Pro-Atmos downloads mpv-omniphony 0.7.0 and Harletty 0.9.0 from their developers' releases and verifies the checksums. You can play local files offline after setup. The player can render a multichannel PCM WAV, including 7.1.4, to binaural stereo or route the original channels to a speaker layout. On Windows, the player uses shared WASAPI by default, so the system profile may also affect playback. It has no separate built-in A/B control. [Player and renderer](docs/AUDIO.md) · [Upstream sources and licences](ProAtmos.Core/Media/SOURCE.md)

## Build and verify

Use .NET SDK 10.0.404 as pinned in `global.json`. On Windows, run `scripts/publish.ps1` to build and verify the portable package, then `scripts/build-installer.ps1 -Iscc path-to-ISCC.exe` with Inno Setup 7.1.1. On a matching Linux distribution, run `bash installers/linux/publish.sh ubuntu-26.04 artifacts/release-ubuntu` or `bash installers/linux/publish.sh fedora-45 artifacts/release-fedora`. Builds use upstream dependencies or a prepared cache. Build manifests list the source revision and build inputs. [Windows and Linux build details](README.md#сборка-и-проверка) · [Verification results](docs/VERIFICATION.md)

## Licence

The main Pro-Atmos code is available under GPL-3.0-or-later. You can study and change the code, develop a fork, distribute modified builds and propose improvements to this project. When distributing a modified build, identify the changes and provide recipients with the corresponding source under the GPL. [GPL, sections 2, 5 and 6](LICENSE) · [Contributing](docs/CONTRIBUTING.en.md)

The binaural filters use **KEMAR HRTF measurements © 1994 MIT Media Laboratory, Bill Gardner and Keith Martin**. Keep the licences and credits for the Windows audio components, OPRA data, NAudio and player dependencies when releasing a fork. [KEMAR measurements](https://sound.media.mit.edu/resources/KEMAR.html) · [Windows components](installers/windows/NOTICE.txt) · [OPRA data and credits](docs/HEADPHONE-PRESETS.md) · [NAudio](scripts/licenses/NAudio.txt) · [Player dependencies](ProAtmos.Core/Media/SOURCE.md)
