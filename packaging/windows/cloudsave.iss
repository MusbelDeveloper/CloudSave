; Instalador de CloudSave para Windows (Inno Setup 6).
;
;   iscc /DAppVersion=1.2.3 /DPublishDir=<carpeta de dotnet publish> packaging\windows\cloudsave.iss
;
; Se instala para el usuario actual (sin permisos de administrador), igual que el
; servicio en segundo plano, que arranca al iniciar sesión de ese usuario.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\..\build\win-x64"
#endif

[Setup]
AppId={{46B1F96E-C8FE-4965-9AE0-F1FFD9D628A0}
AppName=CloudSave
AppVersion={#AppVersion}
AppVerName=CloudSave {#AppVersion}
AppPublisher=MusbelDeveloper
AppPublisherURL=https://github.com/MusbelDeveloper/CloudSave
AppSupportURL=https://github.com/MusbelDeveloper/CloudSave/issues
DefaultDirName={localappdata}\Programs\CloudSave
DisableProgramGroupPage=yes
; Carpeta fija (por usuario): así nadie instala por error en una carpeta con otros archivos
DisableDirPage=yes
PrivilegesRequired=lowest
OutputDir=..\..\dist
OutputBaseFilename=CloudSave-{#AppVersion}-Setup
SetupIconFile=..\..\src\CloudSave.Desktop\Assets\cloudSave.ico
UninstallDisplayIcon={app}\CloudSave.exe
UninstallDisplayName=CloudSave
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Cierra CloudSave si está abierto al actualizar
CloseApplications=force
RestartApplications=no

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
; Hasta la 0.1.1 las claves iban en texto plano junto al programa; ahora van cifradas dentro
Type: files; Name: "{app}\appsettings.json"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\CloudSave"; Filename: "{app}\CloudSave.exe"
Name: "{autodesktop}\CloudSave"; Filename: "{app}\CloudSave.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\CloudSave.exe"; Description: "{cm:LaunchProgram,CloudSave}"; Flags: nowait postinstall skipifsilent
; Cuando CloudSave se actualiza solo (/SILENT /RELAUNCH=1), se vuelve a abrir al terminar
Filename: "{app}\CloudSave.exe"; Flags: nowait; Check: RelaunchRequested

[UninstallRun]
; Para el servicio en segundo plano antes de borrar sus archivos
Filename: "{app}\CloudSave.exe"; Parameters: "--stop-worker"; Flags: runhidden waituntilterminated; RunOnceId: "StopWorker"

[Registry]
; Al desinstalar, quita el arranque al iniciar sesión (lo crea CloudSave desde Ajustes)
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "CloudSave"; ValueType: none; Flags: uninsdeletevalue dontcreatekey

[Code]
function RelaunchRequested: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:RELAUNCH|0}') = '1');
end;

// Al actualizar: para el servicio en segundo plano de la versión instalada, que tiene
// sus archivos abiertos. CloudSave lo vuelve a arrancar al abrirse.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
  OldExe: String;
begin
  OldExe := ExpandConstant('{app}\CloudSave.exe');
  if FileExists(OldExe) then
    Exec(OldExe, '--stop-worker', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Result := '';
end;
