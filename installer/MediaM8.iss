#ifndef AppVersion
  #define AppVersion "0.6.0"
#endif

[Setup]
AppId=Zeekroket.MediaM8
AppName=Media M8
AppVersion={#AppVersion}
VersionInfoVersion={#AppVersion}.0
VersionInfoProductVersion={#AppVersion}.0
AppPublisher=Zeekroket
AppPublisherURL=https://github.com/Zeekroket/Media-M8
AppSupportURL=https://github.com/Zeekroket/Media-M8/issues
AppUpdatesURL=https://github.com/Zeekroket/Media-M8/releases
DefaultDirName={autopf}\Media M8
DefaultGroupName=Media M8
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\MediaM8.exe
SetupIconFile=..\assets\MediaM8.ico
LicenseFile=..\LICENSE
OutputDir=..\dist
OutputBaseFilename=MediaM8-{#AppVersion}-win-x64-setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "..\dist\MediaM8.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\licenses\dotnet-10.0.15\*.txt"; DestDir: "{app}\dotnet-licenses"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Media M8"; Filename: "{app}\MediaM8.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\MediaM8.exe"; Description: "Launch Media M8"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]

function HasStableNet10Framework(const Root, Framework, RequiredFile: String): Boolean;
var
  Rec: TFindRec;
  Dir, Patch: String;
  I: Integer;
  Valid: Boolean;
begin
  Result := False;
  Dir := AddBackslash(Root) + 'shared\' + Framework + '\';
  if FindFirst(Dir + '10.0.*', Rec) then
  begin
    try
      repeat
        Patch := Copy(Rec.Name, 6, Length(Rec.Name));
        Valid := Length(Patch) > 0;
        for I := 1 to Length(Patch) do
          if (Patch[I] < '0') or (Patch[I] > '9') then
            Valid := False;
        if Valid and ((Rec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and
           FileExists(Dir + Rec.Name + '\' + RequiredFile) then
        begin
          Result := True;
          Exit;
        end;
      until not FindNext(Rec);
    finally
      FindClose(Rec);
    end;
  end;
end;

function HasDesktopRuntime: Boolean;
var
  Root: String;
begin
  Root := '';
  if not RegQueryStringValue(HKLM64,
    'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root) then
    Root := ExpandConstant('{pf64}\dotnet');
  Result := (Root <> '') and FileExists(AddBackslash(Root) + 'dotnet.exe') and
    HasStableNet10Framework(Root, 'Microsoft.NETCore.App', 'coreclr.dll') and
    HasStableNet10Framework(Root, 'Microsoft.WindowsDesktop.App', 'System.Windows.Forms.dll');
end;

function InitializeSetup: Boolean;
var
  ErrorCode: Integer;
begin
  Result := HasDesktopRuntime;
  if not Result then
  begin
    if not WizardSilent then
    begin
      if MsgBox('Media M8 requires Microsoft .NET 10 Desktop Runtime (x64).' + #13#10 +
        'Install it directly from Microsoft, then run this setup again.' + #13#10#13#10 +
        'Open the official Microsoft download page now?',
        mbConfirmation, MB_YESNO) = IDYES then
        ShellExec('open', 'https://dotnet.microsoft.com/en-us/download/dotnet/10.0',
          '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    end;
    Log('Required global Microsoft .NET 10 Desktop Runtime (x64) was not detected.');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\portable.flag')) then
    Result := 'This folder contains a portable copy of Media M8. Choose a different installation folder to keep the two copies separate.';
end;
