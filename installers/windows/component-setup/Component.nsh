!include "FileFunc.nsh"

Var ComponentMode
Var PreviousProtection
Var ComponentOwner

!define AudioPolicyKey "SOFTWARE\Microsoft\Windows\CurrentVersion\Audio"
!define ProtectionValue "DisableProtectedAudioDG"
!define ProtectionReceipt "ProAtmosProtectedAudioPolicyBefore"

!macro RunComponentState Operation
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "ComponentState.ps1"
  File "OwnedFile.cs"
  File "payload.json"
  SetOutPath "$WINDIR"
  ClearErrors
  ExecWait '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -WindowStyle Hidden -NoLogo -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "$PLUGINSDIR\ComponentState.ps1" -Action ${Operation} -Owner "$ComponentOwner"' $0
  ${If} ${Errors}
    StrCpy $0 17
  ${EndIf}
!macroend

!macro GuardRegistration Set Id
  System::Call 'advapi32::RegOpenKeyExW(p 0x80000002, w "Software\Classes\${Set}\${Id}", i 0, i 0x20119, *p .r1)i.r0'
  ${If} $0 == 0
    System::Call 'advapi32::RegCloseKey(p r1)'
    Goto existing
  ${ElseIf} $0 != 2
    Goto invalid
  ${EndIf}
!macroend

Function InitComponent
  StrCpy $ComponentMode 0
  IfSilent 0 finish
  ${GetParameters} $R0
  ${GetOptions} $R0 "/PROATMOSCLEANIFUNUSED=" $ComponentOwner
  StrCmp $R0 "/S /PROATMOSCLEANIFUNUSED=$ComponentOwner" cleanup
  ${GetOptions} $R0 "/PROATMOSCOMPONENT=" $ComponentOwner
  StrCmp $R0 "/S /PROATMOSCOMPONENT=$ComponentOwner" 0 invalid
  StrCpy $ComponentMode 1
  Goto checkOwner
  cleanup:
    StrCpy $ComponentMode 2
  checkOwner:
  StrLen $0 $ComponentOwner
  StrCmp $0 38 0 invalid
  StrCpy $1 $ComponentOwner
  System::Call 'shlwapi::StrSpnW(w r1, w "{0123456789abcdefABCDEF-}")i.r0'
  StrCmp $0 38 0 invalid
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Global\ProAtmosEqualizerAPOComponentInstall")p.r0 ?e'
  Pop $1
  StrCmp $0 0 invalid
  StrCmp $1 183 existing
  ${If} $ComponentMode == 2
    !insertmacro RunComponentState Remove
    SetErrorLevel $0
    Quit
  ${EndIf}
  ClearErrors
  EnumRegValue $0 HKLM "SOFTWARE\Pro-Atmos\Components\EqualizerAPO-1.4.2-x64" 0
  IfErrors +2
  Goto existing
  ClearErrors
  EnumRegValue $0 HKLM ${REGPATH} 0
  IfErrors +2
  Goto existing
  ClearErrors
  EnumRegKey $0 HKLM ${REGPATH} 0
  IfErrors +2
  Goto existing
  ClearErrors
  EnumRegValue $0 HKLM ${UNINST_REGPATH} 0
  IfErrors +2
  Goto existing
  !insertmacro GuardRegistration "CLSID" "{eacd2258-fcac-4ff4-b36d-419e924a6d79}"
  !insertmacro GuardRegistration "CLSID" "{ec1cc9ce-faed-4822-828a-82a81a6f018f}"
  !insertmacro GuardRegistration "AudioEngine\AudioProcessingObjects" "{eacd2258-fcac-4ff4-b36d-419e924a6d79}"
  !insertmacro GuardRegistration "AudioEngine\AudioProcessingObjects" "{ec1cc9ce-faed-4822-828a-82a81a6f018f}"
  IfFileExists "$PROGRAMFILES64\EqualizerAPO\*.*" existing
  IfFileExists "$SMPROGRAMS\Equalizer APO 1.4.2\*.*" existing
  System::Call 'advapi32::RegGetValueW(p 0x80000002, w "${AudioPolicyKey}", w "${ProtectionValue}", i 0x10010, p 0, *i .r1, *i 4)i.r0'
  StrCmp $0 2 missing
  StrCmp $0 0 0 invalid
  StrCpy $PreviousProtection $1
  Goto finish
  missing:
    StrCpy $PreviousProtection "missing"
    Goto finish
  existing:
    SetErrorLevel 16
    Quit
  invalid:
    SetErrorLevel 17
    Quit
  finish:
FunctionEnd

!macro SetAudioPolicy
  ${If} $ComponentMode == 1
    !insertmacro RunComponentState Prepare
    StrCmp $0 0 componentPrepared
    SetErrorLevel $0
    Quit
    componentPrepared:
    SetOutPath "$INSTDIR"
    ClearErrors
    WriteRegStr HKLM ${REGPATH} "${ProtectionReceipt}" "$PreviousProtection"
    IfErrors componentRegistrationFailed
  ${EndIf}
  ClearErrors
  WriteRegDWORD HKLM "${AudioPolicyKey}" "${ProtectionValue}" 1
  ${If} $ComponentMode == 1
    IfErrors componentRegistrationFailed
  ${EndIf}
!macroend

!macro RegisterAndSelect
  ${If} $ComponentMode == 1
    ClearErrors
    ExecWait '"$WINDIR\Sysnative\regsvr32.exe" /s "$INSTDIR\EqualizerAPO.dll"' $0
    IfErrors componentRegistrationFailed
    StrCmp $0 0 componentRegistered
    componentRegistrationFailed:
      !insertmacro RunComponentState Remove
      SetErrorLevel 17
      Quit
    componentRegistered:
      StrCpy $0 0
  ${Else}
    ExecWait '"$SYSDIR\regsvr32.exe" /s "$INSTDIR\EqualizerAPO.dll"'
    ExecWait '"$INSTDIR\DeviceSelector.exe" /i' $0
  ${EndIf}
!macroend

!macro RestoreAudioPolicy
  ClearErrors
  ReadRegStr $1 HKLM ${REGPATH} "${ProtectionReceipt}"
  ${If} ${Errors}
    DeleteRegValue HKLM "${AudioPolicyKey}" "${ProtectionValue}"
  ${Else}
    ClearErrors
    ReadRegDWORD $0 HKLM "${AudioPolicyKey}" "${ProtectionValue}"
    ${IfNot} ${Errors}
    ${AndIf} $0 == 1
      ${If} $1 == "missing"
        DeleteRegValue HKLM "${AudioPolicyKey}" "${ProtectionValue}"
      ${Else}
        WriteRegDWORD HKLM "${AudioPolicyKey}" "${ProtectionValue}" $1
      ${EndIf}
    ${EndIf}
    DeleteRegValue HKLM ${REGPATH} "${ProtectionReceipt}"
    DeleteRegKey HKLM "SOFTWARE\Pro-Atmos\Components\EqualizerAPO-1.4.2-x64"
  ${EndIf}
!macroend
