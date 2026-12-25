; CD Info Works installer (Inno Setup 6).
; Built by scripts/Build-Installer.ps1 from the folder Publish-Windows.ps1 makes; do not compile by hand.
;
; Installs for the current user only, into %LOCALAPPDATA%\Programs, so the app can update itself
; without administrator rights. The in-app updater downloads the next setup and runs it with /UPDATE.

#ifndef AppVersion
  #error Define AppVersion (for example /DAppVersion=1.3.0).
#endif
#ifndef PackageDir
  #error Define PackageDir (the CDInfoWorks-<version>-win-x64 folder).
#endif
#ifndef OutputBaseName
  #define OutputBaseName "CDInfoWorks-" + AppVersion + "-win-x64-setup"
#endif

; The same pinned FFmpeg archive as src/CDInfoWorks.Infrastructure/Encoding/FfmpegSetup.cs.
#define FfmpegBuild "ffmpeg-9.0.2-essentials_build"
#define FfmpegUrl "https://github.com/GyanD/codexffmpeg/releases/download/9.0.2/" + FfmpegBuild + ".zip"
#define FfmpegHash "60f467265b1e312373dbcd92200c2618a74850f98d3d078e94296bb3fa2047ba"

#define AppName "CD Info Works"
#define AppExe "CD Info Works.exe"
#define AppPublisher "CD Info Master Project"
#define AppUrl "https://github.com/sake-mikan/cd-info-works"

[Setup]
; Keep this id: it identifies the installation for upgrades and for the uninstaller.
AppId={{7C1E2A57-3D2B-4B7E-9A51-CD1F0A0B2025}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppCopyright=Copyright (c) 2026 {#AppPublisher}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases
VersionInfoVersion={#AppVersion}
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DefaultGroupName={#AppName}
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
SetupIconFile={#SourcePath}..\src\CDInfoWorks.Desktop\Assets\CDInfoWorks.ico
OutputBaseFilename={#OutputBaseName}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "ja"; MessagesFile: "compiler:Languages\Japanese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ja.SetupPageTitle=初期設定
ja.SetupPageDescription=あとからアプリの［設定］でいつでも変更できます。
ja.SetupLanguage=アプリの表示言語:
ja.SetupLanguageAuto=自動（Windows の表示言語に合わせる）
ja.SetupOutput=取り込んだ曲の保存先（空欄なら最初の取り込み時に選びます）:
ja.SetupBrowse=参照...
ja.SetupLookup=CD を入れたら曲情報を自動で検索する（MusicBrainz・freedb 日本語・CD Info Master）
ja.SetupUpdates=起動時に新しいバージョンを確認する（1日1回）
ja.SetupKeptSettings=このPCにはすでに CD Info Works の設定があるため、そのまま使います。
ja.DesktopIcon=デスクトップにショートカットを作る
ja.FfmpegGroup=FFmpeg（FLAC・ALAC・MP3・AAC などでの保存に必要です。WAV には不要です）:
ja.FfmpegTask=FFmpeg 9.0.2 をダウンロードして入れる（約 110 MB・GPLv3・GitHub から取得）
ja.FfmpegPageTitle=FFmpeg のダウンロード
ja.FfmpegPageDescription=ダウンロードして内容を確認しています。
ja.FfmpegFailed=FFmpeg をダウンロードできませんでした。%n%nFFmpeg なしでインストールを続けますか？ FFmpeg はあとからアプリの中でも入れられます。
ja.FfmpegCancelled=FFmpeg のダウンロードを中止しました。%n%nFFmpeg なしでインストールを続けますか？ FFmpeg はあとからアプリの中でも入れられます。
ja.FfmpegExtractFailed=FFmpeg を配置できませんでした。CD Info Works のインストールは完了しています。FFmpeg はアプリの中から入れられます。
ja.UninstallShortcut=CD Info Works をアンインストール
ja.LaunchApp=CD Info Works を起動する
ja.RemoveUserData=設定や保存した選択、ダウンロードしたツール（FFmpeg など）も削除しますか？%n%n取り込んだ曲のファイルは削除されません。
en.SetupPageTitle=First-time setup
en.SetupPageDescription=You can change these at any time in the app's Settings.
en.SetupLanguage=App language:
en.SetupLanguageAuto=Automatic (match the Windows display language)
en.SetupOutput=Where to save ripped music (leave empty to choose at the first rip):
en.SetupBrowse=Browse...
en.SetupLookup=Look up track information when a CD is inserted (MusicBrainz, freedb Japanese, CD Info Master)
en.SetupUpdates=Check for a new version at startup (once a day)
en.SetupKeptSettings=CD Info Works settings already exist on this PC and will be kept.
en.DesktopIcon=Create a desktop shortcut
en.FfmpegGroup=FFmpeg (needed to save as FLAC, ALAC, MP3, AAC and others; not needed for WAV):
en.FfmpegTask=Download and install FFmpeg 9.0.2 (about 110 MB, GPLv3, from GitHub)
en.FfmpegPageTitle=Downloading FFmpeg
en.FfmpegPageDescription=Setup is downloading and checking FFmpeg.
en.FfmpegFailed=FFmpeg could not be downloaded.%n%nContinue installing without FFmpeg? You can also get it later inside the app.
en.FfmpegCancelled=The FFmpeg download was cancelled.%n%nContinue installing without FFmpeg? You can also get it later inside the app.
en.FfmpegExtractFailed=FFmpeg could not be put in place. CD Info Works itself is installed. You can get FFmpeg inside the app.
en.UninstallShortcut=Uninstall CD Info Works
en.LaunchApp=Start CD Info Works
en.RemoveUserData=Also delete settings, saved choices and downloaded tools (such as FFmpeg)?%n%nYour ripped music files are not deleted.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "ffmpeg"; Description: "{cm:FfmpegTask}"; GroupDescription: "{cm:FfmpegGroup}"

[Files]
Source: "{#PackageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; The bundled .NET runtime changes folder names between versions; replace it rather than leave old copies.
Type: filesandordirs; Name: "{app}\runtime"
; Test setups put a single shortcut outside the Start menu folder.
Type: files; Name: "{autoprograms}\{#AppName}.lnk"

[UninstallDelete]
; The app writes its diagnostic log beside itself. Only that folder: the install folder may hold the user's own files.
Type: filesandordirs; Name: "{app}\logs"
Type: dirifempty; Name: "{app}"

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallShortcut}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent
; After an in-app update the setup runs silently; start the new version the way the ZIP updater does.
Filename: "{app}\{#AppExe}"; Parameters: "--updated"; Flags: nowait; Check: IsUpdate

[Code]
var
  SetupPage: TWizardPage;
  LanguageBox: TNewComboBox;
  OutputEdit: TNewEdit;
  LookupBox, UpdatesBox: TNewCheckBox;
  FfmpegPage: TDownloadWizardPage;
  FfmpegReady: Boolean;

function IsUpdate: Boolean;
begin
  Result := ExpandConstant('{param:UPDATE|0}') = '1';
end;

{ Where the app keeps its settings. A test build can point it elsewhere with /DTestUserRoot=<folder>. }
function UserRoot(Folder: String): String;
begin
#ifdef TestUserRoot
  Result := '{#TestUserRoot}\' + Folder;
#else
  Result := ExpandConstant('{localappdata}\') + Folder;
#endif
end;

function SettingsPath: String;
begin
  Result := UserRoot('CDInfoWorks') + '\settings.json';
end;

{ The app leaves this file once it has taken over the settings of its former name, DiscStudio, and then never does so again. }
function MigratedMarker: String;
begin
  Result := UserRoot('CDInfoWorks') + '\.preferences-migrated';
end;

{ The wizard only writes first-time settings. Existing settings (including ones from the ZIP version) are kept. }
function HasSettings: Boolean;
begin
  Result := FileExists(SettingsPath) or
    (FileExists(UserRoot('DiscStudio') + '\settings.json') and not FileExists(MigratedMarker));
end;

procedure BrowseOutput(Sender: TObject);
var
  Folder: String;
begin
  Folder := OutputEdit.Text;
  if BrowseForFolder(SetupMessage(msgBrowseDialogLabel), Folder, True) then OutputEdit.Text := Folder;
end;

procedure InitializeWizard;
var
  Top: Integer;
  Caption: TNewStaticText;
  Browse: TNewButton;
begin
  FfmpegPage := CreateDownloadPage(CustomMessage('FfmpegPageTitle'), CustomMessage('FfmpegPageDescription'), nil);
  SetupPage := CreateCustomPage(wpSelectTasks, CustomMessage('SetupPageTitle'), CustomMessage('SetupPageDescription'));

  Caption := TNewStaticText.Create(SetupPage);
  Caption.Parent := SetupPage.Surface;
  Caption.Caption := CustomMessage('SetupLanguage');
  LanguageBox := TNewComboBox.Create(SetupPage);
  LanguageBox.Parent := SetupPage.Surface;
  LanguageBox.Style := csDropDownList;
  LanguageBox.Top := Caption.Top + Caption.Height + ScaleY(4);
  LanguageBox.Width := ScaleX(320);
  LanguageBox.Items.Add(CustomMessage('SetupLanguageAuto'));
  LanguageBox.Items.Add('日本語');
  LanguageBox.Items.Add('English');
  LanguageBox.Items.Add('Deutsch');
  LanguageBox.Items.Add('Español');
  LanguageBox.Items.Add('Français');
  LanguageBox.Items.Add('Italiano');
  LanguageBox.Items.Add('Nederlands');
  LanguageBox.Items.Add('Polski');
  LanguageBox.Items.Add('Português (Brasil)');
  LanguageBox.Items.Add('Türkçe');
  LanguageBox.Items.Add('Русский');
  LanguageBox.Items.Add('한국어');
  LanguageBox.Items.Add('简体中文');
  LanguageBox.Items.Add('繁體中文');
  LanguageBox.ItemIndex := 0;
  Top := LanguageBox.Top + LanguageBox.Height + ScaleY(14);

  Caption := TNewStaticText.Create(SetupPage);
  Caption.Parent := SetupPage.Surface;
  Caption.Top := Top;
  Caption.Width := SetupPage.SurfaceWidth;
  Caption.AutoSize := False;
  Caption.WordWrap := True;
  Caption.Height := ScaleY(28);
  Caption.Caption := CustomMessage('SetupOutput');
  OutputEdit := TNewEdit.Create(SetupPage);
  OutputEdit.Parent := SetupPage.Surface;
  OutputEdit.Top := Caption.Top + Caption.Height + ScaleY(2);
  OutputEdit.Width := SetupPage.SurfaceWidth - ScaleX(90);
  if DirExists(ExpandConstant('{%USERPROFILE}\Music')) then OutputEdit.Text := ExpandConstant('{%USERPROFILE}\Music');
  Browse := TNewButton.Create(SetupPage);
  Browse.Parent := SetupPage.Surface;
  Browse.Caption := CustomMessage('SetupBrowse');
  Browse.Left := OutputEdit.Left + OutputEdit.Width + ScaleX(8);
  Browse.Top := OutputEdit.Top - ScaleY(1);
  Browse.Width := ScaleX(82);
  Browse.Height := OutputEdit.Height + ScaleY(2);
  Browse.OnClick := @BrowseOutput;
  Top := OutputEdit.Top + OutputEdit.Height + ScaleY(16);

  LookupBox := TNewCheckBox.Create(SetupPage);
  LookupBox.Parent := SetupPage.Surface;
  LookupBox.Top := Top;
  LookupBox.Width := SetupPage.SurfaceWidth;
  LookupBox.Height := ScaleY(22);
  LookupBox.Caption := CustomMessage('SetupLookup');
  LookupBox.Checked := True;
  UpdatesBox := TNewCheckBox.Create(SetupPage);
  UpdatesBox.Parent := SetupPage.Surface;
  UpdatesBox.Top := LookupBox.Top + LookupBox.Height + ScaleY(6);
  UpdatesBox.Height := ScaleY(22);
  UpdatesBox.Width := SetupPage.SurfaceWidth;
  UpdatesBox.Caption := CustomMessage('SetupUpdates');
  UpdatesBox.Checked := True;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (SetupPage <> nil) and (PageID = SetupPage.ID) and HasSettings;
end;

{ The same place the app itself uses, so the app finds it and does not ask again. }
function FfmpegPath: String;
begin
  Result := ExpandConstant('{app}\tools\ffmpeg.exe');
end;

{ An update or an unattended setup never downloads FFmpeg by itself; an administrator can ask with /TASKS="ffmpeg". }
function WantsFfmpeg: Boolean;
begin
  Result := WizardIsTaskSelected('ffmpeg') and not IsUpdate and not FileExists(FfmpegPath) and
    (not WizardSilent or (Pos('ffmpeg', Lowercase(ExpandConstant('{param:TASKS|}') + ExpandConstant('{param:MERGETASKS|}'))) > 0));
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Question: String;
begin
  Result := True;
  if (CurPageID <> wpReady) or FfmpegReady or not WantsFfmpeg then Exit;
  FfmpegPage.Clear;
  FfmpegPage.Add('{#FfmpegUrl}', 'ffmpeg.zip', '{#FfmpegHash}');
  FfmpegPage.Show;
  try
    try
      FfmpegPage.Download;
      FfmpegReady := True;
    except
      Log('FFmpeg download: ' + GetExceptionMessage);
      if FfmpegPage.AbortedByUser then Question := CustomMessage('FfmpegCancelled')
      else Question := CustomMessage('FfmpegFailed');
      Result := SuppressibleMsgBox(Question, mbConfirmation, MB_YESNO, IDYES) = IDYES;
    end;
  finally
    FfmpegPage.Hide;
  end;
end;

{ Windows 10 1809 and later include tar.exe, which reads ZIP files. The license goes first, as in the app. }
procedure InstallFfmpeg;
var
  Code: Integer;
  Source, License: String;
begin
  if not FfmpegReady or not WantsFfmpeg then Exit;
  Source := ExpandConstant('{tmp}\{#FfmpegBuild}');
  if Exec(ExpandConstant('{sys}\tar.exe'), '-xf ffmpeg.zip {#FfmpegBuild}/bin/ffmpeg.exe {#FfmpegBuild}/LICENSE*',
    ExpandConstant('{tmp}'), SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0) then
  begin
    License := Source + '\LICENSE';
    if not FileExists(License) then License := License + '.txt';
    ForceDirectories(ExtractFileDir(FfmpegPath));
    if CopyFile(License, ExpandConstant('{app}\tools\ffmpeg.LICENSE.txt'), False) and
       CopyFile(Source + '\bin\ffmpeg.exe', FfmpegPath, False) then Exit;
    DeleteFile(FfmpegPath);
  end;
  Log('FFmpeg could not be extracted.');
  SuppressibleMsgBox(CustomMessage('FfmpegExtractFailed'), mbInformation, MB_OK, IDOK);
end;

function JsonBool(Value: Boolean): String;
begin
  if Value then Result := 'true' else Result := 'false';
end;

{ Matches the order of LanguageBox. An empty code leaves the language to the system setting. }
function LanguageCode(Index: Integer): String;
begin
  case Index of
    1: Result := 'ja';
    2: Result := 'en';
    3: Result := 'de';
    4: Result := 'es';
    5: Result := 'fr';
    6: Result := 'it';
    7: Result := 'nl';
    8: Result := 'pl';
    9: Result := 'pt';
    10: Result := 'tr';
    11: Result := 'ru';
    12: Result := 'ko';
    13: Result := 'zh-Hans';
    14: Result := 'zh-Hant';
  else
    Result := '';
  end;
end;

function JsonString(Value: String): String;
begin
  StringChangeEx(Value, '\', '\\', True);
  StringChangeEx(Value, '"', '\"', True);
  Result := '"' + Value + '"';
end;

procedure WriteFirstSettings;
var
  Language, Json: String;
  Lines: TArrayOfString;
begin
  if HasSettings then Exit;
  Language := LanguageCode(LanguageBox.ItemIndex);
  Json := '{';
  if Language <> '' then Json := Json + '"Language":' + JsonString(Language) + ',';
  Json := Json + '"OutputDirectory":' + JsonString(Trim(OutputEdit.Text)) +
    ',"AutoLookupMusicBrainz":' + JsonBool(LookupBox.Checked) +
    ',"AutoLookupFreedb":' + JsonBool(LookupBox.Checked) +
    ',"AutoLookupCdInfoMaster":' + JsonBool(LookupBox.Checked) +
    ',"CheckForUpdates":' + JsonBool(UpdatesBox.Checked) + '}';
  ForceDirectories(ExtractFileDir(SettingsPath));
  { UTF-8 with a BOM, which System.Text.Json accepts. }
  SetArrayLength(Lines, 1);
  Lines[0] := Json;
  SaveStringsToUTF8File(SettingsPath, Lines, False);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then Exit;
  if not WizardSilent then WriteFirstSettings;
  InstallFfmpeg;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent and
     (MsgBox(CustomMessage('RemoveUserData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
  begin
    DelTree(UserRoot('CDInfoWorks'), True, True, True);
    { Without the marker, the next installation would bring back the old DiscStudio settings. }
    if DirExists(UserRoot('DiscStudio')) then
    begin
      ForceDirectories(UserRoot('CDInfoWorks'));
      SaveStringToFile(MigratedMarker, '', False);
    end;
    { FFmpeg from this setup or from the app. Other files in the folder may be the user's own. }
    DeleteFile(FfmpegPath);
    DeleteFile(ExpandConstant('{app}\tools\ffmpeg.LICENSE.txt'));
    RemoveDir(ExpandConstant('{app}\tools'));
    RemoveDir(ExpandConstant('{app}'));
  end;
end;
