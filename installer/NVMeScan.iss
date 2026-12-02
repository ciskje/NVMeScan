; NVMeScan installer (Inno Setup 6/7, machine install into Program Files, needs admin).
; Payload: framework-dependent multi-file in ..\publish\app (no bundled runtime).
; Requires the .NET 8 Desktop Runtime (x64) — checked in [Code] below.
; The app itself requires admin at runtime (requireAdministrator manifest for
; raw \\.\PhysicalDrive reads), so a machine install is the right shape.
; Run JSONs/audit go to %LOCALAPPDATA%\NVMeScan\runs (Program Files is read-only).
; Version is injected by setup.bat via /DAppVersion + /DAppVersion4 (x.y.z.w);
; the #ifndef defaults below keep the script compilable standalone.
; Build: setup.bat

#ifndef AppVersion
#define AppVersion "1.2.30"
#endif
#ifndef AppVersion4
#define AppVersion4 "1.2.30.0"
#endif
#define AppSource "..\publish\app\*"

[Setup]
AppId={{CC5A6C10-E833-4B71-86E3-CC612ED98F69}
AppName=NVMeScan
AppVersion={#AppVersion}
AppPublisher=Francesco Ferrara
AppCopyright=Copyright (C) 2026 Francesco Ferrara
LicenseFile=..\LICENSE
DefaultDirName={autopf}\NVMeScan
DefaultGroupName=NVMeScan
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=.
OutputBaseFilename=NVMeScan-Setup
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
VersionInfoVersion={#AppVersion4}
VersionInfoProductName=NVMeScan
VersionInfoDescription=NVMeScan setup
SetupIconFile=..\src\icon.ico
UninstallDisplayIcon={app}\NVMeScan.exe

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "italian"; MessagesFile: "compiler:Languages\Italian.isl"

[Tasks]
Name: "desktopicon"; Description: "Create a &desktop shortcut"; GroupDescription: "Additional shortcuts:"

[Files]
Source: "{#AppSource}"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs; Excludes: "*.pdb"

[Icons]
Name: "{group}\NVMeScan"; Filename: "{app}\NVMeScan.exe"
Name: "{autodesktop}\NVMeScan"; Filename: "{app}\NVMeScan.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\NVMeScan.exe"; Description: "Launch NVMeScan"; Flags: nowait postinstall skipifsilent

[Code]
function HasDotNet8Desktop(): Boolean;
var
  Ver: String;
  FindRec: TFindRec;
begin
  Result := False;
  { 1) Standard installs register the runtime version here. }
  if RegQueryStringValue(HKLM64, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App', 'Version', Ver) then
    if Copy(Ver, 1, 2) = '8.' then
    begin
      Result := True;
      Exit;
    end;
  { 2) VS/zip/winget layouts may skip the registry: look for the runtime folder. }
  if FindFirst(ExpandConstant('{pf}\dotnet\shared\Microsoft.WindowsDesktop.App\8.*'), FindRec) then
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0)
         and (FindRec.Name <> '.') and (FindRec.Name <> '..') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function InitializeSetup(): Boolean;
begin
  Result := True;
  if not HasDotNet8Desktop() then
  begin
    MsgBox('NVMeScan requires the .NET 8 Desktop Runtime (x64).' + #13#10 + #13#10 +
           'Download it, then run this setup again.',
           mbError, MB_OK);
    Result := False;
  end;
end;
