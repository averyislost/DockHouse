; Wheelhouse's installer. make-release.ps1 runs it:  ISCC /DAppVersion=0.7.0 /DSource=<folder> /DOutput=<folder> [/DTestBuild] wheelhouse.iss
; /DTestBuild makes "Wheelhouse Installer Test": its own id, program folder and data folder, to try uninstalling without risk.
#ifndef AppVersion
  #error Run make-release.cmd instead.
#endif
#ifdef TestBuild
  #define AppName "Wheelhouse Installer Test"
  #define Id "4C0B1E57-93A6-4B0E-8D55-6E1B6F0D7A21"
  #define DataFolder "Wheelhouse Installer Test Data"
  #define SetupName "Wheelhouse-Installer-Test"
  #define ModelId "averyislost.WheelhouseInstallerTest"
#else
  #define AppName "Wheelhouse"
  ; Never change this id: it is how a newer installer finds the older Wheelhouse.
  #define Id "D73E9821-EB7B-4642-AE1C-A6FA1416CDCC"
  #define DataFolder "Wheelhouse"
  #define SetupName "Wheelhouse-Setup"
  #define ModelId "averyislost.Wheelhouse"
#endif

[Setup]
AppId={{{#Id}}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=averyislost
AppPublisherURL=https://github.com/averyislost/Wheelhouse
AppSupportURL=https://github.com/averyislost/Wheelhouse/issues
VersionInfoVersion={#AppVersion}
; For this person only, so Windows doesn't ask for an administrator. Not %LOCALAPPDATA%\Wheelhouse: that is the library.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\{#AppName}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
; Asks the person to close Wheelhouse and waits; never closes it itself (an iPod sync may be running). App.xaml.cs holds the mutex.
AppMutex=averyislost.Wheelhouse.Running
CloseApplications=no
RestartApplications=no
WizardStyle=modern
SetupIconFile=..\..\src\Wheelhouse.App\Assets\Wheelhouse.ico
UninstallDisplayIcon={app}\Wheelhouse.exe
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

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\Wheelhouse.exe"; AppUserModelID: "{#ModelId}"
Name: "{userdesktop}\{#AppName}"; Filename: "{app}\Wheelhouse.exe"; AppUserModelID: "{#ModelId}"; Tasks: desktopicon

[Run]
Filename: "{app}\Wheelhouse.exe"; Description: "Start Wheelhouse"; Flags: nowait postinstall skipifsilent

[Code]
var
  DeleteData: Boolean;

function InitializeSetup(): Boolean;
var
  Old: String;
  OldVersion, NewVersion: Int64;
begin
  Result := True;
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
    'Wheelhouse also keeps your library, playlists, ratings, settings, podcast subscriptions and iPod backups. If you keep them, they are there again when you install Wheelhouse later.',
    mbConfirmation, MB_YESNOCANCEL, ['Keep them', 'Delete them too' + #10 + 'This can''t be undone.'], 0, IDYES);
  DeleteData := Answer = IDNO;
  Result := Answer <> IDCANCEL;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and DeleteData then
    if not DelTree(ExpandConstant('{localappdata}\{#DataFolder}'), True, True, True) then
      SuppressibleMsgBox('Some of your Wheelhouse files couldn''t be deleted. They are in:' + #13#10 + ExpandConstant('{localappdata}\{#DataFolder}'), mbInformation, MB_OK, IDOK);
end;
