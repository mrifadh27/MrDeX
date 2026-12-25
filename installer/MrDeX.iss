; MrDeX installer (Inno Setup 6.3 or newer).
; Per-user: no administrator rights are requested and nothing is written outside the user's profile.
; Build with scripts/publish-windows.ps1, or: iscc /DAppVersion=1.0.0 /DSourceDir=<publish folder> installer\MrDeX.iss

#ifndef AppVersion
  #define AppVersion "1.0.0-dev"
#endif
#ifndef SourceDir
  #define SourceDir "..\dist\app"
#endif

[Setup]
AppId={{5B0C2D4E-7A31-4C58-9E1B-3D6F8A20C4B7}
AppName=MrDeX
AppVersion={#AppVersion}
AppVerName=MrDeX {#AppVersion}
AppPublisher=MrDeX contributors
DefaultDirName={autopf}\MrDeX
DefaultGroupName=MrDeX
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir=..\dist
OutputBaseFilename=MrDeX-Windows-Setup-v{#AppVersion}
SetupIconFile=..\assets\mrdex.ico
UninstallDisplayIcon={app}\MrDeX.exe
LicenseFile=..\LICENSE
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Shortcuts:"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\MrDeX"; Filename: "{app}\MrDeX.exe"
Name: "{autodesktop}\MrDeX"; Filename: "{app}\MrDeX.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\MrDeX.exe"; Description: "Start MrDeX"; Flags: nowait postinstall skipifsilent

[Code]
// MrDeX keeps settings, the list of paired phones and its protected identity in %LOCALAPPDATA%\MrDeX.
// An uninstall keeps them unless the person asks to remove them (never asked during a silent uninstall).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
begin
  if (CurUninstallStep = usPostUninstall) and (not UninstallSilent) then
  begin
    DataDir := ExpandConstant('{localappdata}\MrDeX');
    if DirExists(DataDir) then
    begin
      if MsgBox('Also delete MrDeX''s settings, paired phones and logs?' + #13#10 + #13#10 + DataDir,
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(DataDir, True, True, True);
    end;
  end;
end;
