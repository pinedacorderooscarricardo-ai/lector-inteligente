; Script de Inno Setup para Lector Inteligente (Windows x64)
; Compilar: ISCC.exe LectorInteligente.iss
; Empaqueta la carpeta publicada por:
;   dotnet publish src\Lector.App -f net10.0-windows10.0.19041.0 -c Release --self-contained true -p:WindowsPackageType=None
; (sin -r: el TFM de Windows ya resuelve win-x64 en hosts x64; pasar -r win-x64
;  globalmente hace que la restauración del TFM de Android pida el runtime Mono
;  de win-x64, que no existe. Verificado el 2026-12-23.)
; El .csproj de Lector.App activa WindowsAppSDKSelfContained en Windows: la app
; lleva el Windows App SDK, así que la publicación no exige el Windows App
; Runtime instalado en la máquina destino (--self-contained true cubre .NET).
; Las rutas se resuelven relativas a este script (SourcePath), sin rutas de usuario.
; Para empaquetar otra compilación:
;   ISCC.exe /DPublishDir="C:\ruta\a\publish" LectorInteligente.iss

#define MyAppName "Lector Inteligente"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Lector Inteligente"
#define MyAppExeName "Lector.App.exe"
#ifndef PublishDir
  #define PublishDir SourcePath + "..\src\Lector.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish"
#endif
#define AppIcon PublishDir + "\appicon.ico"

[Setup]
AppId={{B4A71D2E-9C35-4F08-8E6A-1D5C3B7A92F0}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\LectorInteligente
DefaultGroupName=Lector Inteligente
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
; Relativa al script (installer\): el setup se genera en la raíz del repositorio.
OutputDir=..
OutputBaseFilename=LectorInteligente_Setup
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Mismo mínimo que SupportedOSPlatformVersion de Lector.App (10.0.19041.0):
; el instalador no debe ofrecer la app en sistemas donde la UI MAUI no pinta.
MinVersion=10.0.19041
LicenseFile=
InfoBeforeFile=

[Languages]
Name: "spanish"; MessagesFile: "compiler:Languages\Spanish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Lector Inteligente"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\appicon.ico"
Name: "{autodesktop}\Lector Inteligente"; Filename: "{app}\{#MyAppExeName}"; IconFilename: "{app}\appicon.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,Lector Inteligente}"; Flags: nowait postinstall skipifsilent
