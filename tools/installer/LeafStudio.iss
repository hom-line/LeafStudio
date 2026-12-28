; S6.83q (spec _handoff/S6_83q_UPDATE_INSTALL_SPEC_zh_TW.md, Q1 A, Q2 A, the user 2026-12-27): Leaf Studio's installer (Inno Setup 6).
; Written in S6.83q, built in V1b (the user agreed in R4 A to install Inno Setup then). Not built here.
;   iscc /DSourceDir="<dist\Leaf Studio>" /DAppVersion=1.0.0 tools\installer\LeafStudio.iss
; Q1 A: for this user only, in %LOCALAPPDATA%\Programs\Leaf Studio: installing and updating need no administrator.
; Updates are LeafUpdate.exe's (it swaps the folder for the new Portable.zip and sets DisplayVersion below, Q2 A).
; Uninstalling removes the program folder and the previous version beside it, never the person's data
; (%APPDATA%\Leaf Studio, %LOCALAPPDATA%\Leaf Studio stay).

#ifndef SourceDir
  #error Pass /DSourceDir=<the folder tools\make_dist.py made>
#endif
#ifndef AppVersion
  #error Pass /DAppVersion=<1.0.0>
#endif

[Setup]
; the same AppId as DuplexScanPDF.Update.AppFolder.SetupAppId (LeafUpdate sets this entry's DisplayVersion)
AppId={{6C1E8C1A-3B7F-4F5E-9C2D-83A0E5B1F7D4}
AppName=Leaf Studio
AppVersion={#AppVersion}
AppPublisher=hom-line
DefaultDirName={localappdata}\Programs\Leaf Studio
DefaultGroupName=Leaf Studio
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=Leaf-Studio-V{#AppVersion}-Setup
SetupIconFile={#SourceDir}\Assets\leaf.ico
UninstallDisplayIcon={app}\Leaf Studio.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "install-kind.json"

[Icons]
Name: "{autoprograms}\Leaf Studio"; Filename: "{app}\Leaf Studio.exe"
Name: "{autodesktop}\Leaf Studio"; Filename: "{app}\Leaf Studio.exe"; Tasks: desktopicon

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Run]
Filename: "{app}\Leaf Studio.exe"; Description: "{cm:LaunchProgram,Leaf Studio}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; what LeafUpdate put there after installing (the files of a newer version, the previous version beside it)
Type: filesandordirs; Name: "{app}"
Type: filesandordirs; Name: "{app}.previous"

[CustomMessages]
en.FolderNotEmpty=This folder already has other files in it. Uninstalling Leaf Studio removes its whole folder, so it is installed only in an empty folder or over an older Leaf Studio. Choose another folder, for example one ending in \Leaf Studio.

[Code]
// V1.0.0 (the user's Windows 11 check 2026-12-28, 「全部照這樣修」): Windows' folder dialog with a "Make New Folder" button, and
// never a folder that holds other files (uninstalling removes {app} with everything in it).
procedure BrowseClick(Sender: TObject);
var
  Dir: String;
begin
  Dir := WizardForm.DirEdit.Text;
  if BrowseForFolder(SetupMessage(msgBrowseDialogLabel), Dir, True) then
  begin
    // as Inno does itself: the program's own folder inside the one chosen
    if CompareText(ExtractFileName(RemoveBackslashUnlessRoot(Dir)), 'Leaf Studio') <> 0 then
      Dir := AddBackslash(Dir) + 'Leaf Studio';
    WizardForm.DirEdit.Text := Dir;
  end;
end;

procedure InitializeWizard;
begin
  WizardForm.DirBrowseButton.OnClick := @BrowseClick;
end;

function HoldsOtherFiles(Dir: String): Boolean;
var
  F: TFindRec;
begin
  Result := False;
  if not DirExists(Dir) or FileExists(AddBackslash(Dir) + 'Leaf Studio.exe') then Exit;
  if FindFirst(AddBackslash(Dir) + '*', F) then
  try
    repeat
      if (F.Name <> '.') and (F.Name <> '..') then
      begin
        Result := True;
        Exit;
      end;
    until not FindNext(F);
  finally
    FindClose(F);
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpSelectDir) and HoldsOtherFiles(WizardDirValue) then
  begin
    MsgBox(CustomMessage('FolderNotEmpty'), mbError, MB_OK);
    Result := False;
  end;
end;

// a silent install (/DIR=) never sees the page above: checked again here
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if HoldsOtherFiles(WizardDirValue) then Result := CustomMessage('FolderNotEmpty');
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    SaveStringToFile(ExpandConstant('{app}\install-kind.json'), '{"kind": "setup"}' + #10, False);
end;
