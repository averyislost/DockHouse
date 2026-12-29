; DockHouse's installer. make-release.ps1 runs it:  ISCC /DAppVersion=0.7.0 /DSource=<folder> /DOutput=<folder> [/DTestBuild] dockhouse.iss
; /DTestBuild makes "DockHouse Installer Test": its own id, program folder and data folder, to try uninstalling without risk.
#ifndef AppVersion
  #error Run make-release.cmd instead.
#endif
; The app was called Wheelhouse before. Its id and mutex stay as they were, so an update finds the old version. The app itself moves the
; data folder from OldDataFolder to DataFolder when it starts (Core/Library/DataFolder.cs).
#ifdef TestBuild
  #define AppName "DockHouse Installer Test"
  #define Id "4C0B1E57-93A6-4B0E-8D55-6E1B6F0D7A21"
  #define OldName "Wheelhouse Installer Test"
  #define DataFolder "DockHouse Installer Test Data"
  #define OldDataFolder "Wheelhouse Installer Test Data"
  #define SetupName "DockHouse-Installer-Test"
  #define ModelId "averyislost.DockHouseInstallerTest"
#else
  #define AppName "DockHouse"
  ; Never change this id: it is how a newer installer finds the older one, also from when it was Wheelhouse.
  #define Id "D73E9821-EB7B-4642-AE1C-A6FA1416CDCC"
  #define OldName "Wheelhouse"
  #define DataFolder "DockHouse"
  #define OldDataFolder "Wheelhouse"
  #define SetupName "DockHouse-Setup"
  #define ModelId "averyislost.DockHouse"
#endif

[Setup]
AppId={{{#Id}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=averyislost
AppPublisherURL=https://github.com/averyislost/DockHouse
AppSupportURL=https://github.com/averyislost/DockHouse/issues
VersionInfoVersion={#AppVersion}
; For this person only, so Windows doesn't ask for an administrator. Not %LOCALAPPDATA%\DockHouse: that is the library.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Asks the person to close DockHouse and waits; never closes it itself (an iPod sync may be running). App.xaml.cs holds the mutex.
AppMutex=averyislost.Wheelhouse.Running
CloseApplications=no
RestartApplications=no
WizardStyle=modern
SetupIconFile=..\..\src\DockHouse.App\Assets\DockHouse.ico
UninstallDisplayIcon={app}\DockHouse.exe
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
OutputDir={#Output}
OutputBaseFilename={#SetupName}-{#AppVersion}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Add a shortcut to the desktop"

[InstallDelete]
; Parts of an older version that the new one may no longer have. The program folder holds nothing of the person's.
Type: files; Name: "{app}\*.dll"
Type: files; Name: "{app}\*.json"
Type: files; Name: "{app}\*.pdb"
; The version from before the new name. Only when our own id says it is there: another app is called Wheelhouse too.
Type: filesandordirs; Name: "{localappdata}\Programs\{#OldName}"; Check: HadOldName
Type: files; Name: "{userprograms}\{#OldName}.lnk"; Check: HadOldName
Type: files; Name: "{userdesktop}\{#OldName}.lnk"; Check: HadOldName

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\DockHouse.exe"; AppUserModelID: "{#ModelId}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\DockHouse.exe"; AppUserModelID: "{#ModelId}"; Tasks: desktopicon

[Run]
Filename: "{app}\DockHouse.exe"; Description: "Start DockHouse"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteData, OldNameFound: Boolean;

function HadOldName(): Boolean;
begin
  Result := OldNameFound;
end;

function InitializeSetup(): Boolean;
var
  Old, OldFolder: String;
  OldVersion, NewVersion: Int64;
begin
  Result := True;
  OldNameFound := RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Id}}_is1', 'InstallLocation', OldFolder)
    and (CompareText(RemoveBackslashUnlessRoot(OldFolder), ExpandConstant('{localappdata}\Programs\{#OldName}')) = 0);
  if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Id}}_is1', 'DisplayVersion', Old)
    and StrToVersion(Old, OldVersion) and StrToVersion('{#AppVersion}', NewVersion)
    and (ComparePackedVersion(OldVersion, NewVersion) > 0) then
  begin
    SuppressibleMsgBox('You already have a newer version, {#AppName} ' + Old + '.' + #13#10#13#10 +
      'This older one ({#AppVersion}) might not be able to read your library, so it wasn''t installed.', mbInformation, MB_OK, IDOK);
    Result := False;
  end;
end;

function InitializeUninstall(): Boolean;
var
  Answer: Integer;
begin
  Answer := SuppressibleTaskDialogMsgBox('Keep your library and settings?',
    'Your music files are never deleted.' + #13#10#13#10 +
    'DockHouse also keeps your library, playlists, ratings, settings, podcast subscriptions and iPod backups. If you keep them, they are there again when you install DockHouse later.',
    mbConfirmation, MB_YESNOCANCEL, ['Keep them', 'Delete them too' + #10 + 'This can''t be undone.'], 0, IDYES);
  DeleteData := Answer = IDNO;
  Result := Answer <> IDCANCEL;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Old: String;
begin
  if (CurUninstallStep = usPostUninstall) and DeleteData then
  begin
    // Updated but never started since: the library is still in the old folder. Only with our own files in it.
    Old := ExpandConstant('{localappdata}\{#OldDataFolder}');
    if FileExists(Old + '\wheelhouse.log') and FileExists(Old + '\library.json') then
      DelTree(Old, True, True, True);
    if DirExists(ExpandConstant('{localappdata}\{#DataFolder}')) then
    if not DelTree(ExpandConstant('{localappdata}\{#DataFolder}'), True, True, True) then
      SuppressibleMsgBox('Some of your DockHouse files couldn''t be deleted. They are in:' + #13#10 + ExpandConstant('{localappdata}\{#DataFolder}'), mbInformation, MB_OK, IDOK);
  end;
end;
