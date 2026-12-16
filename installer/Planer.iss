; Установщик нового планировщика каптов (сборка Inno Setup 7: ISCC.exe WaveCaptPlanner2.iss)
#define AppName "Планер"
#define BinDir "..\CodeWalker\bin\Release\net48"
; версия — из собранной программы (<Version> в CodeWalker.csproj)
#define VerMajor
#define VerMinor
#define VerRev
#define VerBuild
#expr GetVersionComponents(BinDir + "\CodeWalker.exe", VerMajor, VerMinor, VerRev, VerBuild)
#define AppVer Str(VerMajor) + "." + Str(VerMinor) + "." + Str(VerRev)

[Setup]
AppId={{2150DC2C-0F0F-4736-AA68-445420AA9565}
AppName={#AppName}
AppVersion={#AppVer}
AppVerName={#AppName} {#AppVer}
AppPublisher=Wave
DefaultDirName={localappdata}\Programs\Планер
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=Output
OutputBaseFilename=Планер-установка-{#AppVer}
SetupIconFile=..\CodeWalker\Planer.ico
UninstallDisplayIcon={app}\CodeWalker.exe
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Ярлык на рабочем столе"; GroupDescription: "Ярлыки:"

[Files]
Source: "{#BinDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; ярлыки со старым названием
Type: files; Name: "{userdesktop}\Wave Capt Planner 2.lnk"
Type: filesandordirs; Name: "{userprograms}\Wave Capt Planner 2"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\CodeWalker.exe"; WorkingDir: "{app}"
Name: "{group}\Удалить {#AppName}"; Filename: "{uninstallexe}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\CodeWalker.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\CodeWalker.exe"; Description: "Запустить {#AppName}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
; обновление из самой программы (тихая установка с /update=1) — открыть Планер снова
Filename: "{app}\CodeWalker.exe"; WorkingDir: "{app}"; Flags: nowait; Check: IsUpdate

[Code]
function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:update|0}') = '1';
end;

