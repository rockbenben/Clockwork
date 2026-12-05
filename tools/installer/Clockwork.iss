#ifndef AppVersion
  #error AppVersion must come from the release tag
#endif

[Setup]
#include "setup-x64.isi"
AppId=Clockwork
AppName=Clockwork
AppVersion={#AppVersion}
AppPublisher=rockbenben
AppPublisherURL=https://github.com/rockbenben/Clockwork
AppUpdatesURL=https://github.com/rockbenben/Clockwork/releases/latest
SourceDir=..\..
DefaultDirName={localappdata}\Programs\Clockwork
PrivilegesRequired=lowest
MinVersion=10.0
ShowLanguageDialog=no
SetupIconFile=assets\logo.ico
UninstallDisplayName=Clockwork
UninstallDisplayIcon={app}\Clockwork.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "app\bin\Release\publish-x64\Clockwork.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "tools\installer\installed.mode"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{userprograms}\Clockwork"; Filename: "{app}\Clockwork.exe"

[Code]
#define CleanupExe "Clockwork.exe"
#define CleanupArgs "--prepare-uninstall"
#include "per-user-uninstall.isi"
