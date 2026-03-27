#define MyAppName "DuctTagger"
#define MyAppVersion "1.0.0"
#define MyAppPublisher "Teplov"
#define MyAppExeName "DuctTagger.dll"
#define MyAppId "{{D413D512-ADB0-46AE-9850-BC7A54B78F4A}"
#define MyRevitYear "2025"
#define MySourceDir "..\bin\Release\net8.0-windows"

[Setup]
AppId={#MyAppId}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\Teplov\DuctTagger
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=Output
OutputBaseFilename=DuctTaggerSetup
PrivilegesRequired=admin
UninstallDisplayIcon={app}\Assets\DuctTaggerIcon-32.png

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#MySourceDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs createallsubdirs

[UninstallDelete]
Type: files; Name: "{commonappdata}\Autodesk\Revit\Addins\{#MyRevitYear}\DuctTagger.addin"

[Code]
procedure WriteAddinManifest;
var
  ManifestPath: string;
  ManifestText: string;
begin
  ManifestPath := ExpandConstant('{commonappdata}\Autodesk\Revit\Addins\{#MyRevitYear}\DuctTagger.addin');
  ForceDirectories(ExtractFileDir(ManifestPath));

  ManifestText :=
    '<?xml version="1.0" encoding="utf-8"?>' + #13#10 +
    '<RevitAddIns>' + #13#10 +
    '  <AddIn Type="Application">' + #13#10 +
    '    <Name>DuctTagger</Name>' + #13#10 +
    '    <Assembly>' + ExpandConstant('{app}\DuctTagger.dll') + '</Assembly>' + #13#10 +
    '    <AddInId>D413D512-ADB0-46AE-9850-BC7A54B78F4A</AddInId>' + #13#10 +
    '    <FullClassName>DuctTaggerApplication</FullClassName>' + #13#10 +
    '    <VendorId>TEPL</VendorId>' + #13#10 +
    '    <VendorDescription>Teplov DuctTagger for Autodesk Revit</VendorDescription>' + #13#10 +
    '  </AddIn>' + #13#10 +
    '</RevitAddIns>' + #13#10;

  SaveStringToFile(ManifestPath, ManifestText, False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    WriteAddinManifest;
  end;
end;
