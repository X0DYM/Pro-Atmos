#ifndef PackageDir
  #error PackageDir must point to a self-contained win-x64 publish folder.
#endif
#ifndef AppVersion
  #error AppVersion must match the published ProAtmos executable.
#endif
#ifndef FileVersion
  #error FileVersion must match the published ProAtmos executable.
#endif
#define EngineName "EqualizerAPO-component-1.4.2.exe"
#define HelperName "ProAtmosEndpoint.exe"
#define EngineDigest GetSHA256OfFile(AddBackslash(PackageDir) + "AudioBackend\" + EngineName)
#define HelperDigest GetSHA256OfFile(AddBackslash(PackageDir) + "AudioBackend\" + HelperName)
#define VstModule "Contents\x86_64-win\ProAtmos.vst3"
#define VstDigest GetSHA256OfFile(AddBackslash(PackageDir) + "VST3\ProAtmos.vst3\" + VstModule)

[Setup]
AppId={{DA10203E-E123-4D56-8212-39E9901CCEEE}
AppName=Pro-Atmos
AppVersion={#AppVersion}
AppPublisher=Pro-Atmos contributors
VersionInfoVersion={#FileVersion}
VersionInfoProductName=Pro-Atmos
VersionInfoDescription=Pro-Atmos Setup
DefaultDirName={localappdata}\Programs\Pro-Atmos
DefaultGroupName=Pro-Atmos
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
WizardStyle=modern
OutputBaseFilename=ProAtmos-Setup-x64
SetupIconFile=ProAtmos.ico
Compression=lzma2/fast
SolidCompression=yes
CloseApplications=yes
CloseApplicationsFilter=ProAtmos.exe,ProAtmos.Desktop.exe
RestartApplications=no
UninstallDisplayName=Pro-Atmos
UninstallDisplayIcon={app}\ProAtmos.Desktop.exe

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[LangOptions]
chinesesimplified.DialogFontName=Microsoft YaHei UI
chinesesimplified.WelcomeFontName=Microsoft YaHei UI

[Messages]
russian.WelcomeLabel2=Мастер установит Pro-Atmos для текущего пользователя Windows. Вы сможете выбрать звуковой выход во время установки. Среда выполнения и компоненты обработки входят в комплект.
english.WelcomeLabel2=Install Pro-Atmos for the current Windows user and choose the audio output to configure. The runtime and audio components are included.
chinesesimplified.WelcomeLabel2=此向导将为当前 Windows 用户安装 Pro-Atmos。您可以在安装时选择音频输出设备。安装包已包含运行环境及音频处理组件。

[CustomMessages]
russian.DesktopIcon=Создать ярлык на рабочем столе
english.DesktopIcon=Create a desktop shortcut
chinesesimplified.DesktopIcon=创建桌面快捷方式
russian.LaunchProAtmos=Открыть Pro-Atmos
english.LaunchProAtmos=Open Pro-Atmos
chinesesimplified.LaunchProAtmos=打开 Pro-Atmos
russian.BackgroundAudio=Следить за сменой звуковых устройств в фоне после входа в Windows
english.BackgroundAudio=Monitor audio output changes in the background after signing in to Windows
chinesesimplified.BackgroundAudio=登录 Windows 后在后台监视音频输出设备的变化
russian.BackgroundStopFailed=Не удалось завершить фоновый процесс Pro-Atmos. Завершите его через Диспетчер задач и повторите попытку.
english.BackgroundStopFailed=Could not stop the Pro-Atmos background process. Close it in Task Manager and try again.
chinesesimplified.BackgroundStopFailed=无法停止 Pro-Atmos 后台进程。请在任务管理器中结束该进程，然后重试。
russian.OutputTitle=Подключение обработки звука
english.OutputTitle=Connect an audio output
chinesesimplified.OutputTitle=为音频输出启用处理
russian.OutputSubtitle=Выберите один выход Windows. Подключить остальные можно позже в приложении.
english.OutputSubtitle=Choose one Windows output. You can connect additional outputs from the application.
chinesesimplified.OutputSubtitle=选择一个 Windows 音频输出设备。安装完成后可在应用中配置其他输出设备。
russian.OutputPrompt=Для нового подключения потребуется разрешение администратора. На чистой системе мастер установит Equalizer APO и изменит системную проверку подписей аудиоэффектов Windows. Перезагрузка может потребоваться для применения.
english.OutputPrompt=Connecting an output may require administrator approval. A fresh installation adds Equalizer APO and changes signature enforcement for Windows audio effects. A restart may be needed.
chinesesimplified.OutputPrompt=为输出设备启用处理可能需要管理员授权。首次安装将添加 Equalizer APO，并更改 Windows 音频效果的签名验证设置。可能需要重启才能生效。
russian.SkipOutput=Выбрать устройство позже
english.SkipOutput=Choose an output later
chinesesimplified.SkipOutput=稍后选择输出设备
russian.OutputUnavailable=Windows не сообщила доступных выходов. Подключите устройство и вернитесь к этому шагу или выберите его позже в приложении.
english.OutputUnavailable=Windows reported no available outputs. Connect a device and return to this step, or choose it later in the application.
chinesesimplified.OutputUnavailable=Windows 未找到可用的音频输出设备。请连接设备后返回此步骤，或稍后在应用中选择设备。
russian.OutputFailed=Приложение установлено. Регистрация обработки выбранного выхода не подтверждена. Откройте настройки этого устройства в Pro-Atmos или в Equalizer APO Device Selector. Код
english.OutputFailed=Pro-Atmos was installed. Setup could not confirm the effect registration on your selected output. Open device settings in Pro-Atmos or Equalizer APO Device Selector. Code
chinesesimplified.OutputFailed=Pro-Atmos 已安装，但无法确认所选输出设备的音频效果已注册。请在 Pro-Atmos 或 Equalizer APO 设备选择器中查看设备设置。错误代码
russian.OutputReady=Регистрация обработки выбранного выхода подтверждена. Включите нужный профиль в Pro-Atmos.
english.OutputReady=Audio effect registration was verified on the selected output. Enable your profile in Pro-Atmos.
chinesesimplified.OutputReady=已确认所选输出设备的音频效果已注册。请在 Pro-Atmos 中启用所需的配置。
russian.RestartAudio=Перезагрузите Windows для применения.
english.RestartAudio=Restart Windows to apply the change.
chinesesimplified.RestartAudio=请重启 Windows 以应用更改。
russian.RestartCleanup=Чтобы завершить удаление аудиокомпонента, перезагрузите Windows.
english.RestartCleanup=Restart Windows to finish removing the audio component.
chinesesimplified.RestartCleanup=请重启 Windows 以完成音频组件的卸载。
russian.SharedAudio=Другие настройки звука или программы используют общий компонент. Управлять им можно в Equalizer APO Device Selector.
english.SharedAudio=Other audio settings or applications use the shared component. You can manage it in Equalizer APO Device Selector.
chinesesimplified.SharedAudio=其他音频设置或应用仍在使用此共享组件。可在 Equalizer APO 设备选择器中管理该组件。
russian.CleanupFailed=Windows не подтвердила полную очистку аудиоэффекта. Проверьте зарегистрированные выходы в Equalizer APO Device Selector. Код
english.CleanupFailed=Windows could not confirm complete removal of the audio effect. Review output registrations in Equalizer APO Device Selector. Code
chinesesimplified.CleanupFailed=Windows 无法确认音频效果已完全移除。请在 Equalizer APO 设备选择器中检查已注册的输出设备。错误代码
russian.VstCollision=Существующий комплект ProAtmos.vst3 в папке плагинов сохранён. Новая версия доступна в папке приложения.
english.VstCollision=The existing ProAtmos.vst3 in your plug-in folder was preserved. The new version is available in the application folder.
chinesesimplified.VstCollision=已保留插件目录中原有的 ProAtmos.vst3。新版位于应用的安装目录中。

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "background"; Description: "{cm:BackgroundAudio}"

[Files]
Source: "{#PackageDir}\AudioBackend\{#HelperName}"; DestName: "ProAtmosSetupEndpoints.exe"; Flags: dontcopy
Source: "{#PackageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "ProAtmos.ico"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PackageDir}\VST3\ProAtmos.vst3\*"; DestDir: "{usercf}\VST3\ProAtmos.vst3"; Flags: ignoreversion recursesubdirs createallsubdirs; Check: CanInstallVst

[Icons]
Name: "{userprograms}\Pro-Atmos"; Filename: "{app}\ProAtmos.Desktop.exe"; WorkingDir: "{app}"; IconFilename: "{app}\ProAtmos.ico"
Name: "{userdesktop}\Pro-Atmos"; Filename: "{app}\ProAtmos.Desktop.exe"; WorkingDir: "{app}"; IconFilename: "{app}\ProAtmos.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "ProAtmosAudioMonitor"; ValueData: """{app}\ProAtmos.exe"" --background"; Flags: uninsdeletevalue; Tasks: background
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "ProAtmosAudioMonitor"; Flags: deletevalue dontcreatekey; Tasks: not background
Root: HKCU; Subkey: "Software\Pro-Atmos\Setup"; ValueType: string; ValueName: "VstPath"; ValueData: "{usercf}\VST3\ProAtmos.vst3"; Flags: uninsdeletevalue uninsdeletekeyifempty; Check: CanInstallVst
Root: HKCU; Subkey: "Software\Pro-Atmos\Setup"; ValueType: string; ValueName: "VstModuleDigest"; ValueData: "{#VstDigest}"; Flags: uninsdeletevalue uninsdeletekeyifempty; Check: CanInstallVst

[Run]
Filename: "{app}\ProAtmos.exe"; Parameters: "--background"; WorkingDir: "{app}"; Flags: nowait runhidden; Tasks: background
Filename: "{app}\ProAtmos.Desktop.exe"; Parameters: "{code:LaunchArguments}"; Description: "{cm:LaunchProAtmos}"; WorkingDir: "{app}"; Flags: postinstall nowait skipifsilent

[Code]
var
  StoppedBackground: Boolean;
  CompletedInstallation: Boolean;
  Outputs: TInputOptionWizardPage;
  EndpointIds: TArrayOfString;
  SelectedGuid: String;
  ResultMessage: String;
  OutputFailed: Boolean;
  OwnVstPath: Boolean;
  CleanupNeedsRestart: Boolean;

function CanInstallVst: Boolean;
begin
  Result := OwnVstPath;
end;

procedure InitializeWizard;
var
  CurrentVst, PreviousVst, PreviousDigest, Module: String;
begin
  CurrentVst := ExpandConstant('{usercf}\VST3\ProAtmos.vst3');
  Module := AddBackslash(CurrentVst) + '{#VstModule}';
  OwnVstPath := (not DirExists(CurrentVst) and not FileExists(CurrentVst)) or
    (RegQueryStringValue(HKCU, 'Software\Pro-Atmos\Setup', 'VstPath', PreviousVst) and
    (CompareText(CurrentVst, PreviousVst) = 0) and FileExists(Module) and
    RegQueryStringValue(HKCU, 'Software\Pro-Atmos\Setup', 'VstModuleDigest', PreviousDigest) and
    (CompareText(GetSHA256OfFile(Module), PreviousDigest) = 0));
  Outputs := CreateInputOptionPage(wpSelectTasks, CustomMessage('OutputTitle'), CustomMessage('OutputSubtitle'), CustomMessage('OutputPrompt'), True, False);
  Outputs.Add(CustomMessage('SkipOutput'));
  SetArrayLength(EndpointIds, 1);
  Outputs.SelectedValueIndex := 0;
end;

procedure LoadOutputs;
var
  Rows: TArrayOfString;
  I, J, Index, Code: Integer;
  Helper, Listing, Id, Friendly, Previous: String;
  Locked: TFileStream;
begin
  Previous := EndpointIds[Outputs.SelectedValueIndex];
  Outputs.CheckListBox.Items.Clear;
  Outputs.Add(CustomMessage('SkipOutput'));
  Outputs.SelectedValueIndex := 0;
  SetArrayLength(EndpointIds, 1);
  Helper := ExpandConstant('{tmp}\ProAtmosSetupEndpoints.exe');
  Listing := ExpandConstant('{tmp}\ProAtmos-outputs.tsv');
  try
    try
      if not FileExists(Helper) then ExtractTemporaryFile('ProAtmosSetupEndpoints.exe');
      Locked := TFileStream.Create(Helper, fmOpenRead or fmShareDenyWrite);
      try
        if CompareText(GetSHA256OfFile(Helper), '{#HelperDigest}') <> 0 then Exit;
        if not Exec(Helper, '--list "' + Listing + '"', ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then Exit;
      finally
        Locked.Free;
      end;
      if not LoadStringsFromFile(Listing, Rows) then Exit;
      for I := 0 to GetArrayLength(Rows) - 1 do
      begin
        if (Pos(#9, Rows[I]) = 39) and (Length(Rows[I]) > 39) then
        begin
          Id := Copy(Rows[I], 1, 38);
          Friendly := Copy(Rows[I], 40, Length(Rows[I]));
          for J := 0 to GetArrayLength(Rows) - 1 do
            if (J <> I) and (CompareText(Copy(Rows[J], 40, Length(Rows[J])), Friendly) = 0) then
            begin
              Friendly := Friendly + '  [' + Copy(Id, 30, 8) + ']';
              Break;
            end;
          Index := Outputs.Add(Friendly);
          SetArrayLength(EndpointIds, Index + 1);
          EndpointIds[Index] := Id;
          if CompareText(Previous, Id) = 0 then Outputs.SelectedValueIndex := Index;
        end;
      end;
    except
      Log(GetExceptionMessage);
    end;
  finally
    DeleteFile(Listing);
    if GetArrayLength(EndpointIds) = 1 then Outputs.SubCaptionLabel.Caption := CustomMessage('OutputUnavailable')
    else Outputs.SubCaptionLabel.Caption := CustomMessage('OutputPrompt');
  end;
end;

function LaunchArguments(Param: String): String;
begin
  Result := '';
  if (SelectedGuid <> '') and not OutputFailed then Result := '--output-guid ' + SelectedGuid;
end;

function RunSetupClient(Args: String): Integer;
var
  Engine, Helper: String;
  LockedEngine, LockedHelper: TFileStream;
begin
  Result := -1;
  Engine := ExpandConstant('{app}\AudioBackend\{#EngineName}');
  Helper := ExpandConstant('{app}\AudioBackend\{#HelperName}');
  LockedEngine := TFileStream.Create(Engine, fmOpenRead or fmShareDenyWrite);
  try
    LockedHelper := TFileStream.Create(Helper, fmOpenRead or fmShareDenyWrite);
    try
      if (CompareText(GetSHA256OfFile(Engine), '{#EngineDigest}') <> 0) or
        (CompareText(GetSHA256OfFile(Helper), '{#HelperDigest}') <> 0) then Exit;
      if not Exec(ExpandConstant('{app}\ProAtmos.exe'), Args, ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Result) then
        Log('Windows did not launch ProAtmos.exe. Code ' + IntToStr(Result));
    finally
      LockedHelper.Free;
    end;
  finally
    LockedEngine.Free;
  end;
end;

procedure ConfigureOutput;
var
  Requested: String;
  I, Code: Integer;
begin
  Requested := ExpandConstant('{param:ENDPOINT|}');
  if Requested <> '' then
  begin
    LoadOutputs;
    for I := 1 to GetArrayLength(EndpointIds) - 1 do
      if CompareText(Requested, EndpointIds[I]) = 0 then SelectedGuid := EndpointIds[I];
    if SelectedGuid = '' then
    begin
      OutputFailed := True;
      ResultMessage := CustomMessage('OutputFailed') + ' 1168';
      Log(ResultMessage);
      Exit;
    end;
  end
  else if not WizardSilent then SelectedGuid := EndpointIds[Outputs.SelectedValueIndex];
  if SelectedGuid = '' then Exit;
  Code := -1;
  try
    Code := RunSetupClient('--setup-output ' + SelectedGuid);
  except
    Code := -1;
    Log(GetExceptionMessage);
  end;
  OutputFailed := (Code <> 0) and (Code <> 10);
  if OutputFailed then ResultMessage := CustomMessage('OutputFailed') + ' ' + IntToStr(Code)
  else
  begin
    ResultMessage := CustomMessage('OutputReady');
    if Code = 10 then ResultMessage := ResultMessage + ' ' + CustomMessage('RestartAudio');
  end;
  Log(ResultMessage);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = Outputs.ID then LoadOutputs;
  if CurPageID = wpFinished then
  begin
    if ResultMessage <> '' then WizardForm.FinishedLabel.Caption := ResultMessage;
    if not CanInstallVst then WizardForm.FinishedLabel.Caption := WizardForm.FinishedLabel.Caption + #13#10 + CustomMessage('VstCollision');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Code: Integer;
  Executable, MessageText: String;
begin
  if CurUninstallStep <> usUninstall then Exit;
  Executable := ExpandConstant('{app}\ProAtmos.exe');
  if not FileExists(Executable) then Exit;
  if not Exec(Executable, '--stop-background', ExtractFileDir(Executable), SW_HIDE, ewWaitUntilTerminated, Code) then begin
    Log('Could not launch the audio monitor stop command: ' + IntToStr(Code));
    RaiseException(CustomMessage('BackgroundStopFailed'));
  end;
  Log('Audio monitor stop exit code: ' + IntToStr(Code));
  if (Code <> 0) and (Code <> 3) then
    RaiseException(CustomMessage('BackgroundStopFailed'));
  try
    Code := RunSetupClient('--cleanup-setup');
  except
    Code := -1;
    Log(GetExceptionMessage);
  end;
  CleanupNeedsRestart := Code = 10;
  if CleanupNeedsRestart then MessageText := CustomMessage('RestartCleanup')
  else if Code = 16 then MessageText := CustomMessage('SharedAudio')
  else if Code <> 0 then MessageText := CustomMessage('CleanupFailed') + ' ' + IntToStr(Code);
  if MessageText <> '' then
  begin
    Log(MessageText);
    if not UninstallSilent and not CleanupNeedsRestart then MsgBox(MessageText, mbInformation, MB_OK);
  end;
end;

function UninstallNeedRestart: Boolean;
begin
  Result := CleanupNeedsRestart and not UninstallSilent;
end;

function GetCustomSetupExitCode: Integer;
begin
  if OutputFailed then Result := 65 else Result := 0;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Executable: String;
  InstalledVersion: Int64;
  ExitCode: Integer;
begin
  Result := '';
  Executable := ExpandConstant('{app}\ProAtmos.exe');
  if GetPackedVersion(Executable, InstalledVersion) and
     (ComparePackedVersion(InstalledVersion, PackVersionComponents(0, 6, 0, 0)) >= 0) then
  begin
    if not Exec(Executable, '--stop-background', '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or
       ((ExitCode <> 0) and (ExitCode <> 3)) then
      Result := CustomMessage('BackgroundStopFailed')
    else if ExitCode = 0 then
      StoppedBackground := True;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then ConfigureOutput;
  if CurStep = ssDone then
    CompletedInstallation := True;
end;

procedure DeinitializeSetup;
var
  ExitCode: Integer;
begin
  if StoppedBackground and not CompletedInstallation then
    Exec(ExpandConstant('{app}\ProAtmos.exe'), '--background', '', SW_HIDE, ewNoWait, ExitCode);
end;
