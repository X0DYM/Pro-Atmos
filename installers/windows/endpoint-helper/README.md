# Pro-Atmos endpoint helper

`Build-EndpointHelper.ps1 -OutputDirectory <directory>` builds a Windows x64 executable with the MSVC C++ toolset and Windows SDK. The static runtime is included. The helper uses the property and backup formats of Equalizer APO 1.4.2, as defined in `DeviceAPOInfo.cpp` in the original Equalizer APO 1.4.2 source archive. The helper is distributed under GPL-2.0-or-later. Equalizer APO retains its upstream notices and license. [Equalizer APO 1.4.2 sources](https://sourceforge.net/projects/equalizerapo/files/1.4.2/)

`ProAtmosEndpoint.exe --probe {GUID}` reads the registration for an active Windows render endpoint. `--attach {GUID} [SID]` checks the SHA-256 of the registered post-mix DLL from the pinned x64 release. A new registration, Device Selector restore metadata and an ownership record are committed together through a Windows registry transaction. An interrupted transaction rolls back. The installer passes the initiating user's SID before requesting elevation. Another user's successful attach adds a claim to the shared registration. An existing independently installed attachment remains independently owned. [Windows registry transactions](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeytransactedw)

`--probe-owned SID` checks for the user's ownership records. `--detach-owned SID` releases only that user's claims. Removing the last claimant restores the original endpoint configuration when the owned property values still match their recorded state. An external change leaves the chain available for inspection in Device Selector. Each endpoint cleanup can be retried.

`--list <absolute path to ProAtmos-outputs.tsv>` enumerates active Windows playback endpoints for the installer. Run the helper from its private setup directory and request the file beside that executable. Each UTF-8 BOM TSV row contains the endpoint GUID and display name. The helper publishes a new file atomically and refuses an occupied destination.

| Exit code | Result |
|---|---|
| 0 | Registration exists, an ownership query found a claim, or no further cleanup is required. Audio output needs a separate signal test. |
| 2 | Invalid command or endpoint GUID. |
| 10 | An attachment was added or removed. Restart Windows to load the new chain and verify bypass. |
| 20 | The read-only probe did not find the requested registration or claim. |
| 21 | The endpoint is unavailable or inactive. |
| 22 | Open Equalizer APO Device Selector to inspect a driver-specific chain, backend, or Windows settings. |
| 23 | Administrator confirmation is required for a new attachment. |

On an unused EFX slot the helper preserves other modern SFX and MFX registrations. A legacy or composite chain, an occupied EFX slot, disabled enhancements, unexpected backend binary, or insufficient access uses the Device Selector fallback. The operating system retains ownership of permissions, service lifetime and audio protection. A user can remove the shared attachment later in Equalizer APO Device Selector.

`-Verify` exercises the registration and ownership rules using a private hive file with substitute transaction handles. Windows private app hives cannot commit KTM transactions. On a disposable Windows VM, `-VerifyInDisposableWindows` runs the same scenarios and the abort-before-commit check with native KTM in a unique temporary HKCU subtree. It removes the test subtree afterwards. Hardware-level verification still requires a selected endpoint, a restart and an audio signal comparison.
