#ifndef MyAppVersion
  #define MyAppVersion "0.11.66"
#endif
#ifndef PublishDir
  #define PublishDir "..\out\Touchdown"
#endif

[Setup]
AppId={{7E8B3D24-4A19-4C8F-9B62-2F1A8E50C911}
AppName=Touchdown
AppVersion={#MyAppVersion}
AppPublisher=Touchdown
AppPublisherURL=https://github.com/halilogia/touchdown
AppSupportURL=https://github.com/halilogia/touchdown/issues
AppUpdatesURL=https://github.com/halilogia/touchdown/releases
DefaultDirName={autopf}\Touchdown
PrivilegesRequired=lowest
DisableDirPage=no
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
SetupIconFile=..\assets\touchdown.ico
UninstallDisplayIcon={app}\Touchdown.exe
OutputBaseFilename=Touchdown-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern dynamic
WizardImageFile=wizard-side.bmp
WizardSmallImageFile=wizard-small.bmp
WizardImageStretch=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
ShowLanguageDialog=auto

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
turkish.VoiceGroup=Ses tanıma modelleri (çevrimdışı, isteğe bağlı):
english.VoiceGroup=Speech recognition models (offline, optional):
turkish.VoiceTrTask=Türkçe ses modeli (68 MB — önerilen)
english.VoiceTrTask=Turkish speech model (68 MB — recommended)
turkish.VoiceEnTask=İngilizce ses modeli (68 MB)
english.VoiceEnTask=English speech model (68 MB)
turkish.DownloadTitle=Ses modeli indiriliyor
english.DownloadTitle=Downloading speech model
turkish.DownloadDesc=Seçtiğiniz çevrimdışı ses modeli indiriliyor ve doğrulanıyor...
english.DownloadDesc=Downloading and verifying your selected offline speech model...
turkish.DownloadFailed=Ses modeli indirilemedi (%1). Touchdown yine de kurulacak; modeli daha sonra uygulama içinden indirebilirsiniz.
english.DownloadFailed=Could not download the speech model (%1). Touchdown will still install; you can download the model later inside the app.

[Tasks]
Name: "voice_tr"; Description: "{cm:VoiceTrTask}"; GroupDescription: "{cm:VoiceGroup}"
Name: "voice_en"; Description: "{cm:VoiceEnTask}"; GroupDescription: "{cm:VoiceGroup}"; Flags: unchecked
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\Touchdown"; Filename: "{app}\Touchdown.exe"
Name: "{autodesktop}\Touchdown"; Filename: "{app}\Touchdown.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\Touchdown.exe"; Description: "{cm:LaunchProgram,Touchdown}"; Flags: nowait postinstall

[Code]
var
  DownloadPage: TDownloadWizardPage;
  QueuedTmp: array of String;
  QueuedDestDir: array of String;
  QueuedFileName: array of String;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(
    CustomMessage('DownloadTitle'),
    CustomMessage('DownloadDesc'),
    nil);
end;

procedure QueueModelFile(const Folder, BaseUrl, FileName, Sha256: String);
var
  DestDir, DestPath, RelTmp: String;
  Idx: Integer;
begin
  DestDir := ExpandConstant('{localappdata}\Touchdown\models\') + Folder;
  DestPath := DestDir + '\' + FileName;
  if FileExists(DestPath) then Exit;

  RelTmp := Folder + '\' + FileName;
  DownloadPage.Add(BaseUrl + FileName, RelTmp, Sha256);
  Idx := GetArrayLength(QueuedTmp);
  SetArrayLength(QueuedTmp, Idx + 1);
  SetArrayLength(QueuedDestDir, Idx + 1);
  SetArrayLength(QueuedFileName, Idx + 1);
  QueuedTmp[Idx] := RelTmp;
  QueuedDestDir[Idx] := DestDir;
  QueuedFileName[Idx] := FileName;
end;

procedure QueueTurkishModel;
var
  BaseUrl: String;
begin
  BaseUrl := 'https://huggingface.co/mihuai/turkish-stt-66m-v2/resolve/e93f4b6269d2b13329e0c031c9fdb6d1f2b29e7a/';
  QueueModelFile('turkish-stt-66m-v2', BaseUrl, 'encoder.int8.onnx', 'bb045300f990cd17216f21213069e40e494d9f997b39276efdc74df5a0c25ea5');
  QueueModelFile('turkish-stt-66m-v2', BaseUrl, 'decoder.int8.onnx', '9aabfabc289ce9ae738c1a0d77b7105d26678e75651bf9b696f52d6eb2e33a51');
  QueueModelFile('turkish-stt-66m-v2', BaseUrl, 'joiner.int8.onnx', 'ce373faa5d418a66f853406282a247c352e03f00c4d24a8a60bc73e310066757');
  QueueModelFile('turkish-stt-66m-v2', BaseUrl, 'tokens.txt', 'fc8914b269d37890a06052c7e63cb096e80edf66e63eb73d3409b05e13267f75');
  QueueModelFile('turkish-stt-66m-v2', BaseUrl, 'LICENSE', '551e083575847adf8be6217ead3f305b7433f0f4c0360c972d66294312659a0e');
end;

procedure QueueEnglishModel;
var
  BaseUrl: String;
begin
  BaseUrl := 'https://huggingface.co/csukuangfj/sherpa-onnx-streaming-zipformer-en-kroko-2025-08-06/resolve/572aaf4e2e0c603c3fc2a574d096e755a178faa1/';
  QueueModelFile('kroko-en-2025-08-06', BaseUrl, 'encoder.onnx', 'd4881c57449d581e0770fd53fa66c2fdc6cd167d92ece7c715e603defc96d9d4');
  QueueModelFile('kroko-en-2025-08-06', BaseUrl, 'decoder.onnx', '455ba38466fce8d5a57e7db68a323b684079ca4d9e1dd93a740d9b2429aae3b1');
  QueueModelFile('kroko-en-2025-08-06', BaseUrl, 'joiner.onnx', 'd406f616736350e2a7df3e39398b78eb2fc1a2ca6973a19d3853fa3227e25b52');
  QueueModelFile('kroko-en-2025-08-06', BaseUrl, 'tokens.txt', '396dbeb5f4858875690716084f54e90d339679d0ba3e6b5b584f3d7589254d2d');
  QueueModelFile('kroko-en-2025-08-06', BaseUrl, 'README.md', 'f42a5c6d54eb811dd0dd624cbee0e86205fc7bcb05507097f3278cf1b0b5c6af');
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  I: Integer;
  SrcPath: String;
begin
  Result := True;
  if (CurPageID = wpReady) and (not WizardSilent) then
  begin
    DownloadPage.Clear;
    SetArrayLength(QueuedTmp, 0);
    SetArrayLength(QueuedDestDir, 0);
    SetArrayLength(QueuedFileName, 0);

    if WizardIsTaskSelected('voice_tr') then QueueTurkishModel;
    if WizardIsTaskSelected('voice_en') then QueueEnglishModel;

    if GetArrayLength(QueuedTmp) > 0 then
    begin
      DownloadPage.Show;
      try
        try
          DownloadPage.Download;
          for I := 0 to GetArrayLength(QueuedTmp) - 1 do
          begin
            SrcPath := ExpandConstant('{tmp}\') + QueuedTmp[I];
            if FileExists(SrcPath) then
            begin
              ForceDirectories(QueuedDestDir[I]);
              FileCopy(SrcPath, QueuedDestDir[I] + '\' + QueuedFileName[I], False);
            end;
          end;
        except
          if DownloadPage.AbortedByUser then
            Log('Voice model download aborted by user.')
          else
            SuppressibleMsgBox(
              FmtMessage(CustomMessage('DownloadFailed'), [GetExceptionMessage]),
              mbInformation, MB_OK, IDOK);
        end;
      finally
        DownloadPage.Hide;
      end;
    end;
  end;
end;
