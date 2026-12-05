; ============================================================================
;  HONEST AppRouter — ядро установки (Inno Setup 6)
;
;  Используется двумя способами:
;   1) напрямую — обычный установщик со стандартным мастером;
;   2) как payload для HONEST Cyber Launcher (WPF), который запускает этот
;      установщик в /VERYSILENT и получает реальный прогресс через /STATUSFILE.
;
;  Сборка: scripts\build-installer.ps1
; ============================================================================

#ifndef AppVersion
  #define AppVersion "0.2.0-alpha"
#endif
#ifndef AppVersionNumeric
  #define AppVersionNumeric "0.2.0.0"
#endif

#define AppName        "HONEST AppRouter"
#define AppPublisher   "HONEST VPN"
#define AppPublisherUrl "https://honest.vpn"
#define AppExeName     "Honest.AppRouter.exe"
#define AppId          "{{8F3C71A2-5B4D-4E19-9A77-2C6F1D8B4E30}"

#define SourceRoot     "..\dist\windows-release"
#define AppSourceDir   SourceRoot + "\app"
#define AssetsDir      "assets"

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppPublisherUrl}
AppSupportURL={#AppPublisherUrl}
AppUpdatesURL={#AppPublisherUrl}
VersionInfoVersion={#AppVersionNumeric}
VersionInfoCompany={#AppPublisher}
VersionInfoDescription={#AppName} Setup — Intelligent Application Routing
VersionInfoProductName={#AppName}
VersionInfoProductVersion={#AppVersionNumeric}

DefaultDirName={autopf}\HONEST\AppRouter
DefaultGroupName={#AppName}
AllowNoIcons=no
DisableProgramGroupPage=yes
DisableWelcomePage=no

PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=commandline dialog

OutputDir={#SourceRoot}\..
OutputBaseFilename=HONEST-AppRouter-Setup-v{#AppVersion}-x64
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
InternalCompressLevel=max

WizardStyle=modern
WizardSizePercent=110
WizardImageFile={#AssetsDir}\wizard-large.bmp,{#AssetsDir}\wizard-large-2x.bmp
WizardSmallImageFile={#AssetsDir}\wizard-small.bmp,{#AssetsDir}\wizard-small-2x.bmp
WizardImageStretch=no
SetupIconFile={#AssetsDir}\setup.ico
UninstallDisplayIcon={app}\{#AppExeName}
UninstallDisplayName={#AppName}

MinVersion=10.0.17763
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible

LicenseFile={#AssetsDir}\EULA.txt
InfoBeforeFile={#AssetsDir}\README-SETUP.txt
ShowLanguageDialog=auto

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Дополнительно:"
Name: "startmenuicon"; Description: "Создать ярлык в меню «Пуск»"; GroupDescription: "Дополнительно:"; Flags: checkedonce
Name: "autostart"; Description: "Запускать при входе в Windows (можно изменить позже)"; GroupDescription: "Дополнительно:"; Flags: unchecked

[Components]
Name: "main"; Description: "HONEST AppRouter (интерфейс, ядро, Xray)"; Types: full custom; Flags: fixed
Name: "proxybridge"; Description: "ProxyBridge + WinDivert — маршрутизация по приложениям"; Types: full custom

[Files]
Source: "{#AppSourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb,*.xml,proxybridge\*"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#AppSourceDir}\proxybridge\*"; DestDir: "{app}\proxybridge"; Components: proxybridge; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: startmenuicon
Name: "{autoprograms}\Удалить {#AppName}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExeName}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; \
    ValueName: "HONEST AppRouter"; ValueData: """{app}\{#AppExeName}"" --minimized"; \
    Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "Software\HONEST\AppRouter"; ValueType: string; ValueName: "InstallDir"; \
    ValueData: "{app}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\HONEST\AppRouter"; ValueType: string; ValueName: "Version"; \
    ValueData: "{#AppVersion}"; Flags: uninsdeletekey

[UninstallRun]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -Command ""Get-NetFirewallRule -DisplayName 'HONEST-AppRouter-KS*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveKsRules"
Filename: "powershell.exe"; Parameters: "-NoProfile -Command ""Remove-Item -LiteralPath ([Environment]::GetFolderPath('ApplicationData') + '\HONEST\AppRouter\runtime') -Recurse -Force -ErrorAction SilentlyContinue"""; Flags: runhidden waituntilterminated; RunOnceId: "ClearRuntime"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\xray"
Type: filesandordirs; Name: "{app}\proxybridge"
Type: filesandordirs; Name: "{app}"

[Code]
var
  KeepUserData: Boolean;
  UserDataDir: String;
  StatusDir: String;
  EventCounter: Integer;
  LastPercent: Integer;

{ ---------- канал состояния для HONEST Cyber Launcher ---------- }

procedure AppendStatus(const Line: String);
var
  F: TStringList;
  FileName: String;
begin
  if StatusDir = '' then Exit;
  EventCounter := EventCounter + 1;
  // Каждое событие — отдельный файл с уникальным именем: читатель никогда не
  // конкурирует за тот же дескриптор, что и установщик.
  FileName := AddBackslash(StatusDir) + Format('evt-%.5d.txt', [EventCounter]);
  F := TStringList.Create;
  try
    F.Add(Line);
    try
      F.SaveToFile(FileName);
    except
      // запись статуса не должна ломать установку
    end;
  finally
    F.Free;
  end;
end;

procedure ResetStatusDir();
var
  FindRec: TFindRec;
  Pattern: String;
begin
  if StatusDir = '' then Exit;
  if not DirExists(StatusDir) then
    ForceDirectories(StatusDir)
  else
  begin
    Pattern := AddBackslash(StatusDir) + 'evt-*.txt';
    if FindFirst(Pattern, FindRec) then
    begin
      try
        repeat
          DeleteFile(AddBackslash(StatusDir) + FindRec.Name);
        until not FindNext(FindRec);
      finally
        FindClose(FindRec);
      end;
    end;
  end;
  EventCounter := 0;
end;

function GetParamValue(const Name: String): String;
var
  I: Integer;
  Param: String;
begin
  Result := '';
  for I := 1 to ParamCount do
  begin
    Param := ParamStr(I);
    if CompareText(Copy(Param, 1, Length(Name) + 1), Name + '=') = 0 then
    begin
      Result := Copy(Param, Length(Name) + 2, Length(Param));
      Result := RemoveQuotes(Result);
      Exit;
    end;
  end;
end;

function AppDataDir(): String;
begin
  Result := ExpandConstant('{userappdata}\HONEST\AppRouter');
end;

function GetProductVersionExe(): String;
var
  VersionMS, VersionLS: Cardinal;
begin
  Result := '';
  if GetVersionNumbers(ExpandConstant('{app}\{#AppExeName}'), VersionMS, VersionLS) then
    Result := Format('%d.%d.%d', [VersionMS shr 16, VersionMS and $FFFF, VersionLS shr 16]);
end;

procedure StopOurProcesses();
var
  ResultCode: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM {#AppExeName} /F /T', '',
       SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Sleep(600);
end;

function InitializeSetup(): Boolean;
begin
  StatusDir := GetParamValue('/STATUSDIR');
  EventCounter := 0;
  LastPercent := -1;
  if StatusDir <> '' then
    ResetStatusDir();
  AppendStatus('stage|prepare');
  Result := True;
end;

{ ---------- реальный прогресс ---------- }

procedure CurInstallProgressChanged(CurProgress, MaxProgress: Integer);
var
  Percent: Integer;
begin
  if MaxProgress <= 0 then Exit;
  Percent := (CurProgress * 100) div MaxProgress;
  if Percent = LastPercent then Exit;
  LastPercent := Percent;
  AppendStatus('progress|' + IntToStr(Percent));
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopOurProcesses();
  AppendStatus('stage|prepare-files');
  Result := '';
end;

function ComponentStatus(): String; forward;

procedure CurStepChanged(CurStep: TSetupStep);
var
  LogText: String;
begin
  if CurStep = ssInstall then
    AppendStatus('stage|extract');

  if CurStep = ssPostInstall then
  begin
    AppendStatus('stage|verify');

    LogText := ComponentStatus();
    Log('--- Проверка компонентов ---');
    Log(LogText);

    if FileExists(ExpandConstant('{app}\{#AppExeName}')) then
      AppendStatus('check|app|ok')
    else
      AppendStatus('check|app|fail');

    if FileExists(ExpandConstant('{app}\xray\xray.exe')) then
      AppendStatus('check|xray|ok')
    else
      AppendStatus('check|xray|fail');

    if FileExists(ExpandConstant('{app}\proxybridge\ProxyBridge_CLI.exe')) then
      AppendStatus('check|proxybridge|ok')
    else
      AppendStatus('check|proxybridge|skip');

    if FileExists(ExpandConstant('{app}\proxybridge\WinDivert64.sys')) then
      AppendStatus('check|windivert|ok')
    else
      AppendStatus('check|windivert|skip');

    if FileExists(AppDataDir() + '\data\approuter.json') then
      AppendStatus('check|profiles|kept')
    else
      AppendStatus('check|profiles|none');

    AppendStatus('stage|done');

    if not WizardSilent then
      MsgBox('Проверка установленных компонентов:' + #13#10#13#10 + LogText,
             mbInformation, MB_OK);
  end;
end;

function ComponentStatus(): String;
var
  Status: String;
begin
  Status := '';
  if FileExists(ExpandConstant('{app}\{#AppExeName}')) then
    Status := Status + 'HONEST AppRouter: OK (' + GetProductVersionExe() + ')' + #13#10
  else
    Status := Status + 'HONEST AppRouter: ОТСУТСТВУЕТ' + #13#10;

  if FileExists(ExpandConstant('{app}\xray\xray.exe')) then
    Status := Status + 'Xray-core: OK' + #13#10
  else
    Status := Status + 'Xray-core: ОТСУТСТВУЕТ' + #13#10;

  if FileExists(ExpandConstant('{app}\proxybridge\ProxyBridge_CLI.exe')) then
  begin
    Status := Status + 'ProxyBridge CLI: OK' + #13#10;
    if FileExists(ExpandConstant('{app}\proxybridge\WinDivert.dll')) and
       FileExists(ExpandConstant('{app}\proxybridge\WinDivert64.sys')) then
      Status := Status + 'WinDivert (dll+sys): OK' + #13#10
    else
      Status := Status + 'WinDivert: неполный комплект' + #13#10;
  end
  else
    Status := Status + 'ProxyBridge: не выбран' + #13#10;

  if FileExists(AppDataDir() + '\data\approuter.json') then
    Status := Status + 'Профили пользователя: найдены (сохранены при обновлении)' + #13#10
  else
    Status := Status + 'Профили пользователя: отсутствуют (норма для чистой установки)' + #13#10;

  Result := Status;
end;

{ ---------- деинсталляция ---------- }

function InitializeUninstall(): Boolean;
begin
  KeepUserData := True;
  UserDataDir := AppDataDir();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Answer: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    StopOurProcesses();

    if not UninstallSilent then
    begin
      if DirExists(UserDataDir) then
      begin
        Answer := MsgBox('Удалить ваши VPN-профили, подписки и настройки?' + #13#10#13#10 +
                         UserDataDir + #13#10#13#10 +
                         '«Да» — удалить полностью.' + #13#10 +
                         '«Нет» — сохранить данные (по умолчанию).',
                         mbConfirmation, MB_YESNO or MB_DEFBUTTON2);
        if Answer = IDYES then
          KeepUserData := False
        else
          KeepUserData := True;
      end;
    end;
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    if not KeepUserData then
    begin
      DelTree(UserDataDir, True, True, True);
      Log('Пользовательские данные удалены: ' + UserDataDir);
    end
    else
      Log('Пользовательские данные сохранены: ' + UserDataDir);
  end;
end;
