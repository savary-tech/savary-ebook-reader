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
#define MyAppVersion   "0.4.0"
#define MyAppPublisher "Savary Tech"
#define MyAppURL       "https://github.com/savary-tech/savary-ebook-reader"
#define MyAppExeName   "SavaryEBookReader.exe"

; Name Windows uses for "an EPUB opened by this app" (a "ProgID").
; Like AppId, don't change it later: uninstall/upgrade rely on it.
#define EpubProgId     "SavaryEBookReader.epub"

; Where the app describes itself to Settings -> Default apps.
#define CapabilitiesKey "Software\Savary Tech\Savary EBook Reader\Capabilities"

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

; Output: dist\SavaryEBookReader-Setup-<version>.exe
OutputDir=..\dist
OutputBaseFilename=SavaryEBookReader-Setup-{#MyAppVersion}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern

; Icon of Setup.exe itself.
SetupIconFile=..\SavaryEBookReader\Assets\Icon.ico

; How it appears in Settings -> Apps.
UninstallDisplayName={#MyAppName}
UninstallDisplayIcon={app}\{#MyAppExeName}

; If the reader is running during install/uninstall, offer to close it.
CloseApplications=yes

; We register a file type: tell File Explorer to refresh its icons
; after install and uninstall.
ChangesAssociations=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
; Optional desktop shortcut, unticked by default.
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

; Make the reader the default for .epub files, ticked by default.
Name: "epubdefault"; Description: "Open .epub files with {#MyAppName}"; GroupDescription: "File types:"

[Files]
; Everything dotnet publish produced, including subfolders.
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Registry]
; HKA = HKCU for a per-user install, HKLM for "all users". Inno picks.

; ---- 1. The file type: name, icon, and how to open it ----
Root: HKA; Subkey: "Software\Classes\{#EpubProgId}"; ValueType: string; ValueName: ""; ValueData: "EPUB eBook"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\{#EpubProgId}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"
Root: HKA; Subkey: "Software\Classes\{#EpubProgId}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

; ---- 2. Offer the reader under "Open with" for .epub ----
Root: HKA; Subkey: "Software\Classes\.epub\OpenWithProgids"; ValueType: string; ValueName: "{#EpubProgId}"; ValueData: ""; Flags: uninsdeletevalue

; ---- 3. The default for .epub (only if the checkbox is ticked) ----
Root: HKA; Subkey: "Software\Classes\.epub"; ValueType: string; ValueName: ""; ValueData: "{#EpubProgId}"; Flags: uninsdeletevalue; Tasks: epubdefault

; ---- 4. Describe the app to "Open with" ----
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#MyAppName}"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\SupportedTypes"; ValueType: string; ValueName: ".epub"; ValueData: ""
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"",0"
Root: HKA; Subkey: "Software\Classes\Applications\{#MyAppExeName}\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\{#MyAppExeName}"" ""%1"""

; ---- 5. List the app in Settings -> Apps -> Default apps ----
Root: HKA; Subkey: "Software\Savary Tech"; Flags: uninsdeletekeyifempty
Root: HKA; Subkey: "Software\Savary Tech\Savary EBook Reader"; Flags: uninsdeletekey
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#MyAppName}"
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "A clean, distraction-free EPUB reader."
Root: HKA; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#MyAppExeName}"",0"
Root: HKA; Subkey: "{#CapabilitiesKey}\FileAssociations"; ValueType: string; ValueName: ".epub"; ValueData: "{#EpubProgId}"
Root: HKA; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "{#MyAppName}"; ValueData: "{#CapabilitiesKey}"; Flags: uninsdeletevalue

[Run]
; "Launch Savary EBook Reader" checkbox on the last page.
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

; Optional, unticked: open Windows' Default apps page, for when another
; app already owns .epub and Windows won't let us take over by ourselves.
Filename: "ms-settings:defaultapps"; Description: "Open Windows Default apps settings"; Flags: shellexec nowait postinstall skipifsilent unchecked

[UninstallDelete]
; The WebView2 cache the app creates in %LOCALAPPDATA%\SavaryEBookReader.
Type: filesandordirs; Name: "{localappdata}\SavaryEBookReader"