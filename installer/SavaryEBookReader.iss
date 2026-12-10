; =====================================================================
;  Savary EBook Reader - Inno Setup script
;
;  Before compiling, publish the app (from the solution folder):
;    dotnet publish SavaryEBookReader\SavaryEBookReader.csproj -c Release
;      -r win-x64 --self-contained true -p:DebugType=none -o publish\win-x64
;
;  Each release: update MyAppVersion here AND <Version> in the .csproj.
; =====================================================================

#define MyAppName      "Savary EBook Reader"
#define MyAppVersion   "0.2.0"
#define MyAppPublisher "Savary Tech"
#define MyAppURL       "https://github.com/savary-tech/savary-ebook-reader"
#define MyAppExeName   "SavaryEBookReader.exe"

; Paths are relative to this .iss file.
#define PublishDir     "..\publish\win-x64"

[Setup]
; Identifies the app to Windows. NEVER change it: it's how a new version
; knows to upgrade the old one instead of installing a second copy.
; (The doubled {{ is intentional: Inno's way of writing a literal "{".)
AppId={{7DACEFBA-5795-46EC-AEE3-8254AD868150}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}/issues
AppUpdatesURL={#MyAppURL}/releases
VersionInfoVersion={#MyAppVersion}

; Install for the current user only: no admin password needed.
; Lands in %LOCALAPPDATA%\Programs\Savary EBook Reader.
; ("dialog" lets someone choose "install for all users" instead.)
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DefaultDirName={autopf}\{#MyAppName}
DisableProgramGroupPage=yes

; 64-bit Windows 10 or newer only (that's what we published for).
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

; Output: dist\SavaryEBookReader-Setup-0.1.0.exe
OutputDir=..\dist
OutputBaseFilename=SavaryEBookReader-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

; Icon of Setup.exe itself and of the installer wizard's window.
SetupIconFile=..\SavaryEBookReader\Assets\Icon.ico

; How it appears in Settings -> Apps.
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}

; If the reader is running during install/uninstall, offer to close it.
CloseApplications=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; Optional desktop shortcut, unticked by default.
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
; Everything dotnet publish produced, including subfolders.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; "Launch Savary EBook Reader" checkbox on the last page.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The WebView2 cache the app creates in %LOCALAPPDATA%\SavaryEBookReader.
Type: filesandordirs; Name: "{localappdata}\SavaryEBookReader"