; Script de Inno Setup para Lector Inteligente (Windows x64)
; Compilar: ISCC.exe LectorInteligente.iss
; Empaqueta la carpeta publicada en C:\Users\cordero\Desktop\LectorInteligente
; (salida de: dotnet publish -f net10.0-windows10.0.19041.0 -c Release -r win-x64 --self-contained true -p:WindowsPackageType=None)
; Para empaquetar otra compilacion, cambia PublishDir por la carpeta publish nueva.

#define MyAppName "Lector Inteligente"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Lector Inteligente"
#define MyAppExeName "Lector.App.exe"
#define PublishDir "C:\Users\cordero\Desktop\proyecto de texto\src\Lector.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish"
#define AppIcon "C:\Users\cordero\Desktop\proyecto de texto\src\Lector.App\bin\Release\net10.0-windows10.0.19041.0\win-x64\publish\appicon.ico"

[Setup]
AppId={{B4A71D2E-9C35-4F08-8E6A-1D5C3B7A92F0}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\LectorInteligente
DefaultGroupName=Lector Inteligente
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=C:\Users\cordero\Desktop
OutputBaseFilename=LectorInteligente_Setup
SetupIconFile={#AppIcon}
UninstallDisplayIcon={app}\{#MyAppExeName}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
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
