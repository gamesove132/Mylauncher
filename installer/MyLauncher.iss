; Інсталятор MyLauncher (Inno Setup 6.x)
#define AppName "MyLauncher"
#define AppVersion "2.0.0"

[Setup]
AppId={{7E3A9C52-4B1D-4F6E-9A2C-5D8B1E0F7A34}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
WizardStyle=modern
SetupIconFile=..\assets\mylauncher.ico
WizardImageFile=..\assets\wizard.bmp
WizardSmallImageFile=..\assets\wizard_small.bmp
UninstallDisplayIcon={app}\MyLauncher.exe
CloseApplications=yes
Compression=lzma2
SolidCompression=yes
OutputDir=..\release
OutputBaseFilename=MyLauncher Setup

[Languages]
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"; LicenseFile: "license_uk.txt"
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "license_en.txt"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"; LicenseFile: "license_ru.txt"
Name: "it"; MessagesFile: "compiler:Languages\Italian.isl"; LicenseFile: "license_it.txt"

[CustomMessages]
uk.StartMenu=Створити ярлик у меню «Пуск»
en.StartMenu=Create a Start menu shortcut
ru.StartMenu=Создать ярлык в меню «Пуск»
it.StartMenu=Crea un collegamento nel menu Start

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
Name: "startmenu"; Description: "{cm:StartMenu}"

[InstallDelete]
; під час оновлення прибираємо старі бібліотеки (налаштування лежать в %APPDATA%)
Type: filesandordirs; Name: "{app}\_internal"

[Files]
Source: "..\dist\MyLauncher\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\MyLauncher.exe"; AppUserModelID: "MyLauncher.MyLauncher.2"; Tasks: startmenu
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\MyLauncher.exe"; AppUserModelID: "MyLauncher.MyLauncher.2"; Tasks: desktopicon

[Run]
Filename: "{app}\MyLauncher.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
