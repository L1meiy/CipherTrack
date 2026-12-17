; Установщик CipherTrack для Windows (Inno Setup 6).
; Собирается на GitHub при выпуске релиза:
;   iscc /DAppVersion=1.0.0 /DSourceExe=..\..\publish\CipherTrack.exe CipherTrack.iss
; Ставится в профиль пользователя (%LOCALAPPDATA%\Programs\CipherTrack), права администратора не нужны.

#ifndef AppVersion
  #define AppVersion "1.0.1"
#endif
#ifndef SourceExe
  #define SourceExe "..\..\publish\CipherTrack.exe"
#endif

[Setup]
AppId={{7C3E2A51-5B8F-4D2E-9F4A-1C6B8E0D3A72}
AppName=CipherTrack
AppVersion={#AppVersion}
AppVerName=CipherTrack {#AppVersion}
AppPublisher=CipherTrack
AppPublisherURL=https://github.com/L1meiy/CipherTrack
AppSupportURL=https://github.com/L1meiy/CipherTrack/issues
AppUpdatesURL=https://github.com/L1meiy/CipherTrack/releases/latest
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Установщик CipherTrack
DefaultDirName={autopf}\CipherTrack
DefaultGroupName=CipherTrack
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\..\dist
OutputBaseFilename=CipherTrack-Setup-{#AppVersion}
SetupIconFile=..\CipherTrack.Desktop\app.ico
UninstallDisplayIcon={app}\CipherTrack.exe
UninstallDisplayName=CipherTrack
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; GroupDescription: "Ярлыки:"

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "CipherTrack.exe"; Flags: ignoreversion

[Icons]
Name: "{group}\CipherTrack"; Filename: "{app}\CipherTrack.exe"
Name: "{group}\Удалить CipherTrack"; Filename: "{uninstallexe}"
Name: "{autodesktop}\CipherTrack"; Filename: "{app}\CipherTrack.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\CipherTrack.exe"; Description: "Запустить CipherTrack"; Flags: nowait postinstall skipifsilent

[Code]
// Окно приложения — это Microsoft Edge WebView2. В Windows 11 он есть всегда, в Windows 10 — почти всегда.
// Если его нет, предлагаем открыть страницу загрузки (установка WebView2 бесплатная, ~2 минуты).
function HasWebView2(): Boolean;
var
  V: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'pv', V) and (V <> '') and (V <> '0.0.0.0'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if (CurStep = ssPostInstall) and (not WizardSilent()) and (not HasWebView2()) then
  begin
    if MsgBox('Для работы CipherTrack нужен компонент Microsoft Edge WebView2, а на этом компьютере его не нашлось.' + #13#10#13#10 +
              'Открыть страницу загрузки? Там нажмите «Evergreen Bootstrapper» → Download, установите и запустите CipherTrack снова.',
              mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://developer.microsoft.com/microsoft-edge/webview2/', '', '', SW_SHOWNORMAL, ewNoWait, Code);
  end;
end;
