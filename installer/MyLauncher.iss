; Інсталятор MyLauncher (Inno Setup 6.x)
#define AppName "MyLauncher"
#ifndef AppVersion
  #define AppVersion "2.9.3"
#endif
; Збірка: ISCC /DEdition=Legacy або /DEdition=Modern (SourceDir - готова публікація)
#ifndef Edition
  #define Edition "Modern"
#endif
#ifndef SourceDir
  #define SourceDir "..\publish\" + Edition
#endif

[Setup]
AppId={{7E3A9C52-4B1D-4F6E-9A2C-5D8B1E0F7A34}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
; За замовчуванням C:\Program Files\MyLauncher (потрібні права адміністратора).
; У діалозі можна обрати «лише для мене» (тоді папка в профілі) або будь-який інший шлях.
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog commandline
DisableWelcomePage=no
DisableDirPage=no
DisableProgramGroupPage=yes
#if Edition == "Modern"
MinVersion=10.0
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#else
; Windows 7 SP1, 8, 8.1 (32 і 64 біти)
MinVersion=6.1sp1
ArchitecturesInstallIn64BitMode=x64compatible
#endif
WizardStyle=modern
SetupIconFile=..\src\MyLauncher.App\Assets\mylauncher.ico
WizardImageFile=wizard.bmp
WizardSmallImageFile=wizard_small.bmp
UninstallDisplayIcon={app}\MyLauncher.exe
CloseApplications=yes
Compression=lzma2
SolidCompression=yes
OutputDir=..\release
OutputBaseFilename=MyLauncher-{#Edition}-Setup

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

uk.DataTitle=Папка ігрових даних
uk.DataSub=Де зберігати версії, моди, світи та акаунти?
uk.DataBody=Ігрові дані зберігаються окремо від програми. Оберіть диск, де достатньо місця (наприклад D:\MyLauncher\GameData). Видалення чи оновлення лаунчера цю папку не торкається. Змінити розташування можна й пізніше в лаунчері: «Розташування файлів».
en.DataTitle=Game data folder
en.DataSub=Where should versions, mods, worlds and accounts be stored?
en.DataBody=Game data is stored separately from the program. Choose a drive with enough space (for example D:\MyLauncher\GameData). Uninstalling or updating the launcher does not touch this folder. You can change it later in the launcher: "File locations".
ru.DataTitle=Папка игровых данных
ru.DataSub=Где хранить версии, моды, миры и аккаунты?
ru.DataBody=Игровые данные хранятся отдельно от программы. Выберите диск с достаточным местом (например D:\MyLauncher\GameData). Удаление или обновление лаунчера эту папку не затрагивает. Расположение можно изменить позже в лаунчере: «Расположение файлов».
it.DataTitle=Cartella dei dati di gioco
it.DataSub=Dove salvare versioni, mod, mondi e account?
it.DataBody=I dati di gioco sono separati dal programma. Scegli un disco con spazio sufficiente (ad esempio D:\MyLauncher\GameData). Disinstallare o aggiornare il launcher non tocca questa cartella. Puoi cambiarla in seguito nel launcher: "Posizione dei file".

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"
Name: "startmenu"; Description: "{cm:StartMenu}"

[InstallDelete]
; під час оновлення прибираємо лише файли програми. Ігрові дані та налаштування лежать поза {app}
; (%APPDATA%\MyLauncher та папка гри) і ніколи не видаляються ні оновленням, ні видаленням програми.
Type: filesandordirs; Name: "{app}\_internal"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\MyLauncher.exe"; AppUserModelID: "MyLauncher.MyLauncher.2"; Tasks: startmenu
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\MyLauncher.exe"; AppUserModelID: "MyLauncher.MyLauncher.2"; Tasks: desktopicon

[Run]
Filename: "{app}\MyLauncher.exe"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[Code]
var
  DataPage: TInputDirWizardPage;

#if Edition == "Legacy"
{ .NET Framework 4.6 або новіший: значення Release від 393295 }
function InitializeSetup(): Boolean;
var
  Release: Cardinal;
  Code: Integer;
begin
  Result := RegQueryDWordValue(HKLM, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release) and (Release >= 393295);
  if not Result then
    if MsgBox('MyLauncher Legacy: потрібен .NET Framework 4.6 або новіший.' + #13#10 +
      '.NET Framework 4.6 or newer is required.' + #13#10#13#10 + 'Відкрити сторінку завантаження Microsoft?', mbConfirmation, MB_YESNO) = IDYES then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet-framework', '', '', SW_SHOWNORMAL, ewNoWait, Code);
end;
#endif

function PointerFile(): String;
begin
  Result := ExpandConstant('{userappdata}\MyLauncher\storage.json');
end;

function LegacyDir(): String;
begin
  Result := ExpandConstant('{userappdata}\.mylauncher');
end;

{ Є вже налаштований шлях або дані 2.0: тоді сторінку не показуємо, лаунчер сам збереже їх на місці }
function HasExistingData(): Boolean;
begin
  Result := FileExists(PointerFile()) or FileExists(LegacyDir() + '\launcher_config.json')
    or DirExists(LegacyDir() + '\versions') or FileExists(LegacyDir() + '\accounts.json');
end;

procedure InitializeWizard();
begin
  DataPage := CreateInputDirPage(wpSelectDir, CustomMessage('DataTitle'), CustomMessage('DataSub'),
    CustomMessage('DataBody'), False, '');
  DataPage.Add('');
  DataPage.Values[0] := LegacyDir();
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if PageID = DataPage.ID then
    Result := HasExistingData();
end;

function JsonEscape(const S: String): String;
var
  R: String;
begin
  R := S;
  StringChangeEx(R, '\', '\\', True);
  Result := R;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Lines: TArrayOfString;
  Dir: String;
begin
  if (CurStep = ssPostInstall) and (not HasExistingData()) then
  begin
    Dir := RemoveBackslashUnlessRoot(Trim(DataPage.Values[0]));
    if Dir = '' then
      Exit;
    { корінь диска не займаємо: D:\ -> D:\MyLauncher\GameData }
    if (Length(Dir) = 3) and (Dir[2] = ':') then
      Dir := Dir + 'MyLauncher\GameData';
    ForceDirectories(ExtractFilePath(PointerFile()));
    SetArrayLength(Lines, 1);
    Lines[0] := '{"game_dir": "' + JsonEscape(Dir) + '", "version": 1}';
    SaveStringsToUTF8File(PointerFile(), Lines, False);
  end;
end;
