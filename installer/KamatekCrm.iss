; =============================================================================
; KamatekCRM — Tak-Çalıştır (Plug-and-Play) Windows Kurulum Sihirbazı
; Inno Setup 6 | Self-Contained .NET 9 (win-x64) + Resmi EDB PostgreSQL 17 (x64)
; =============================================================================

#ifndef MyAppVersion
  #define MyAppVersion "1.0.0"
#endif

#ifndef StageDir
  #define StageDir "..\dist\stage\app"
#endif

#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define MyAppName "KamatekCRM"
#define MyAppPublisher "Kamatek Elektrik ve Güvenlik Sistemleri"
#define MyAppExeName "KamatekCrm.exe"
#define DataRoot "C:\ProgramData\KamatekCRM"
#define PgUrl "https://get.enterprisedb.com/postgresql/postgresql-17.12-4-windows-x64.exe"
#define PgSha256 "26f260324a9e78330f8d7b2d5cac2e2aab32c6662cf38a9f11bb78f1e20315e2"

[Setup]
AppId={{7B4E2D9A-9F1C-4B63-A82E-51C0E34F92D1}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} v{#MyAppVersion}
AppPublisher={#MyAppPublisher}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
PrivilegesRequired=admin
CloseApplications=force
RestartApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=KamatekCRM-Setup-v{#MyAppVersion}-x64
Compression=lzma2/normal
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\{#MyAppExeName}
ShowLanguageDialog=no

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; GroupDescription: "Kısayollar:"

[Dirs]
Name: "{#DataRoot}"
Name: "{#DataRoot}\pgdata"
Name: "{#DataRoot}\Logs"
Name: "{#DataRoot}\Backups"

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifndef OnlinePgDownload
  #if FileExists("prereqs\postgresql-17-windows-x64.exe")
Source: "prereqs\postgresql-17-windows-x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
  #endif
#endif
#if FileExists("prereqs\vc_redist.x64.exe")
Source: "prereqs\vc_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall
#endif

[Icons]
Name: "{group}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{group}\{#MyAppName} Kaldır"; Filename: "{uninstallexe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
#if FileExists("prereqs\vc_redist.x64.exe")
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "Visual C++ çalışma zamanı kuruluyor..."; Check: NeedsVcRedist; Flags: waituntilterminated
#endif
Filename: "{app}\{#MyAppExeName}"; Description: "{#MyAppName} uygulamasını şimdi başlat"; Flags: nowait postinstall skipifsilent unchecked

[UninstallRun]
Filename: "{app}\{#MyAppExeName}"; Parameters: "--setup-uninstall-service"; Flags: runhidden waituntilterminated; RunOnceId: "KamatekStopPgService"

[Code]
var
  ModePage: TWizardPage;
  StandaloneRadio: TNewRadioButton;
  ClientRadio: TNewRadioButton;
  AllowLanCheck: TNewCheckBox;

  ConfigPage: TWizardPage;
  ExistingClusterLabel: TNewStaticText;
  KeepExistingCheck: TNewCheckBox;
  ServerHostLabel: TNewStaticText;
  ServerHostEdit: TNewEdit;
  PortLabel: TNewStaticText;
  PortEdit: TNewEdit;
  DbPassLabel: TNewStaticText;
  DbPassEdit: TPasswordEdit;
  ShowPassCheck: TNewCheckBox;
  AdminUserLabel: TNewStaticText;
  AdminUserEdit: TNewEdit;
  AdminPassLabel: TNewStaticText;
  AdminPassEdit: TPasswordEdit;

  DownloadPage: TDownloadWizardPage;
  ProvisionSuccess: Boolean;
  ResolvedPort: Integer;

function GenerateStrongPassword(): String;
var
  Chars: String;
  I: Integer;
begin
  Chars := 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789';
  Result := 'Km!';
  for I := 1 to 11 do
    Result := Result + Chars[Random(Length(Chars)) + 1];
end;

function NeedsVcRedist(): Boolean;
var
  Installed: Cardinal;
begin
  Result := True;
  if RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) then
    if Installed = 1 then
      Result := False;
end;

function FindFreePort(StartPort, EndPort: Integer): Integer;
var
  OutFile: String;
  ResultCode: Integer;
  Lines: TArrayOfString;
  Parsed: Integer;
begin
  Result := StartPort;
  OutFile := ExpandConstant('{tmp}\freeport.txt');
  if Exec('powershell.exe',
          '-NoProfile -ExecutionPolicy Bypass -Command "for($p=' + IntToStr(StartPort) + ';$p -le ' + IntToStr(EndPort) + ';$p++){try{$l=[System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback,$p);$l.Start();$l.Stop();Set-Content -Path ''' + OutFile + ''' -Value $p;break}catch{}}"',
          '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
  begin
    if LoadStringsFromFile(OutFile, Lines) and (GetArrayLength(Lines) > 0) then
    begin
      Parsed := StrToIntDef(Trim(Lines[0]), StartPort);
      if (Parsed >= StartPort) and (Parsed <= EndPort) then
        Result := Parsed;
    end;
  end;
end;

function InitializeSetup(): Boolean;
var
  FreeMB, TotalMB: Cardinal;
begin
  Result := True;
  if GetSpaceOnDisk('C:\', True, FreeMB, TotalMB) then
  begin
    if FreeMB < 1500 then
    begin
      MsgBox('Kurulum için C: sürücüsünde en az 1500 MB boş alan gereklidir.' + #13#10 +
             'Mevcut boş alan: ' + IntToStr(FreeMB) + ' MB.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;
end;

procedure ToggleShowPassword(Sender: TObject);
begin
  if ShowPassCheck.Checked then
  begin
    DbPassEdit.Password := False;
    AdminPassEdit.Password := False;
  end
  else
  begin
    DbPassEdit.Password := True;
    AdminPassEdit.Password := True;
  end;
end;

procedure UpdateConfigPageVisibility();
var
  IsClient: Boolean;
  HasExisting: Boolean;
begin
  IsClient := ClientRadio.Checked;
  HasExisting := FileExists('{#DataRoot}\pgdata\PG_VERSION');

  AllowLanCheck.Enabled := not IsClient;
  if IsClient then AllowLanCheck.Checked := False;

  ExistingClusterLabel.Visible := (not IsClient) and HasExisting;
  KeepExistingCheck.Visible := (not IsClient) and HasExisting;

  ServerHostLabel.Visible := IsClient;
  ServerHostEdit.Visible := IsClient;

  AdminUserLabel.Visible := not IsClient;
  AdminUserEdit.Visible := not IsClient;
  AdminPassLabel.Visible := not IsClient;
  AdminPassEdit.Visible := not IsClient;

  if IsClient then
  begin
    if (Trim(PortEdit.Text) = '') or (LowerCase(Trim(PortEdit.Text)) = 'auto') then
      PortEdit.Text := '5439';
  end
  else
  begin
    if Trim(PortEdit.Text) = '' then
      PortEdit.Text := 'auto';
  end;
end;

procedure OnModeChanged(Sender: TObject);
begin
  UpdateConfigPageVisibility();
end;

procedure InitializeWizard();
var
  TopY: Integer;
begin
  ProvisionSuccess := False;
  ResolvedPort := 5439;

  DownloadPage := CreateDownloadPage(
    'Resmi PostgreSQL 17 İndiriliyor',
    'KamatekCRM veritabanı motoru indiriliyor, lütfen bekleyin...',
    nil);

  // ── SAYFA 1: KURULUM TİPİ ──
  ModePage := CreateCustomPage(wpSelectDir,
    'Kurulum Tipi Seçimi',
    'KamatekCRM bu bilgisayarda nasıl çalışacak?');

  StandaloneRadio := TNewRadioButton.Create(ModePage);
  StandaloneRadio.Parent := ModePage.Surface;
  StandaloneRadio.Left := 0;
  StandaloneRadio.Top := 8;
  StandaloneRadio.Width := ModePage.SurfaceWidth;
  StandaloneRadio.Caption := 'Tek Bilgisayar / Ana Sunucu (Tak-Çalıştır — PostgreSQL 17 Otomatik Kurulur)';
  StandaloneRadio.Checked := True;
  StandaloneRadio.OnClick := @OnModeChanged;

  AllowLanCheck := TNewCheckBox.Create(ModePage);
  AllowLanCheck.Parent := ModePage.Surface;
  AllowLanCheck.Left := 20;
  AllowLanCheck.Top := 34;
  AllowLanCheck.Width := ModePage.SurfaceWidth - 20;
  AllowLanCheck.Caption := 'Ağdaki diğer bilgisayarların bağlanmasına izin ver (Güvenlik Duvarı kuralı aç)';
  AllowLanCheck.Checked := False;

  ClientRadio := TNewRadioButton.Create(ModePage);
  ClientRadio.Parent := ModePage.Surface;
  ClientRadio.Left := 0;
  ClientRadio.Top := 76;
  ClientRadio.Width := ModePage.SurfaceWidth;
  ClientRadio.Caption := 'İstemci Bilgisayar (Ağdaki Ana Sunucuya Bağlan)';
  ClientRadio.OnClick := @OnModeChanged;

  // ── SAYFA 2: VERİTABANI & İLK YÖNETİCİ ──
  ConfigPage := CreateCustomPage(ModePage.ID,
    'Veritabanı ve İlk Yönetici Ayarları',
    'Varsayılan değerler hazırdır; isterseniz değiştirebilirsiniz.');

  TopY := 0;
  ExistingClusterLabel := TNewStaticText.Create(ConfigPage);
  ExistingClusterLabel.Parent := ConfigPage.Surface;
  ExistingClusterLabel.Left := 0;
  ExistingClusterLabel.Top := TopY;
  ExistingClusterLabel.Width := ConfigPage.SurfaceWidth;
  ExistingClusterLabel.Caption := 'Bilgi: Bu bilgisayarda mevcut KamatekCRM veritabanı algılandı.';

  KeepExistingCheck := TNewCheckBox.Create(ConfigPage);
  KeepExistingCheck.Parent := ConfigPage.Surface;
  KeepExistingCheck.Left := 0;
  KeepExistingCheck.Top := TopY + 18;
  KeepExistingCheck.Width := ConfigPage.SurfaceWidth;
  KeepExistingCheck.Caption := 'Mevcut veritabanı verilerini koru (önerilen)';
  KeepExistingCheck.Checked := True;

  TopY := 46;
  ServerHostLabel := TNewStaticText.Create(ConfigPage);
  ServerHostLabel.Parent := ConfigPage.Surface;
  ServerHostLabel.Left := 0;
  ServerHostLabel.Top := TopY;
  ServerHostLabel.Caption := 'Ana Sunucu IP Adresi veya Bilgisayar Adı:';

  ServerHostEdit := TNewEdit.Create(ConfigPage);
  ServerHostEdit.Parent := ConfigPage.Surface;
  ServerHostEdit.Left := 0;
  ServerHostEdit.Top := TopY + 16;
  ServerHostEdit.Width := 220;
  ServerHostEdit.Text := '192.168.1.100';

  PortLabel := TNewStaticText.Create(ConfigPage);
  PortLabel.Parent := ConfigPage.Surface;
  PortLabel.Left := 240;
  PortLabel.Top := TopY;
  PortLabel.Caption := 'Port (auto = 5439+):';

  PortEdit := TNewEdit.Create(ConfigPage);
  PortEdit.Parent := ConfigPage.Surface;
  PortEdit.Left := 240;
  PortEdit.Top := TopY + 16;
  PortEdit.Width := 110;
  PortEdit.Text := 'auto';

  TopY := 96;
  DbPassLabel := TNewStaticText.Create(ConfigPage);
  DbPassLabel.Parent := ConfigPage.Surface;
  DbPassLabel.Left := 0;
  DbPassLabel.Top := TopY;
  DbPassLabel.Caption := 'Veritabanı Şifresi (otomatik güçlü şifre):';

  DbPassEdit := TPasswordEdit.Create(ConfigPage);
  DbPassEdit.Parent := ConfigPage.Surface;
  DbPassEdit.Left := 0;
  DbPassEdit.Top := TopY + 16;
  DbPassEdit.Width := 220;
  DbPassEdit.Text := GenerateStrongPassword();

  ShowPassCheck := TNewCheckBox.Create(ConfigPage);
  ShowPassCheck.Parent := ConfigPage.Surface;
  ShowPassCheck.Left := 240;
  ShowPassCheck.Top := TopY + 18;
  ShowPassCheck.Width := 160;
  ShowPassCheck.Caption := 'Şifreleri göster';
  ShowPassCheck.OnClick := @ToggleShowPassword;

  TopY := 146;
  AdminUserLabel := TNewStaticText.Create(ConfigPage);
  AdminUserLabel.Parent := ConfigPage.Surface;
  AdminUserLabel.Left := 0;
  AdminUserLabel.Top := TopY;
  AdminUserLabel.Caption := 'İlk Yönetici Kullanıcı Adı:';

  AdminUserEdit := TNewEdit.Create(ConfigPage);
  AdminUserEdit.Parent := ConfigPage.Surface;
  AdminUserEdit.Left := 0;
  AdminUserEdit.Top := TopY + 16;
  AdminUserEdit.Width := 160;
  AdminUserEdit.Text := 'admin';

  AdminPassLabel := TNewStaticText.Create(ConfigPage);
  AdminPassLabel.Parent := ConfigPage.Surface;
  AdminPassLabel.Left := 180;
  AdminPassLabel.Top := TopY;
  AdminPassLabel.Caption := 'İlk Yönetici Şifresi:';

  AdminPassEdit := TPasswordEdit.Create(ConfigPage);
  AdminPassEdit.Parent := ConfigPage.Surface;
  AdminPassEdit.Left := 180;
  AdminPassEdit.Top := TopY + 16;
  AdminPassEdit.Width := 180;
  AdminPassEdit.Text := 'Admin123!';

  UpdateConfigPageVisibility();
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  ShouldDownloadPg: Boolean;
begin
  Result := True;
  if CurPageID = ModePage.ID then
    UpdateConfigPageVisibility();

  if CurPageID = ConfigPage.ID then
  begin
    if Trim(DbPassEdit.Text) = '' then
    begin
      MsgBox('Lütfen bir veritabanı şifresi girin.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    if ClientRadio.Checked and (Trim(ServerHostEdit.Text) = '') then
    begin
      MsgBox('Lütfen ana sunucu IP adresini veya adını girin.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
    if StandaloneRadio.Checked and (Length(Trim(AdminPassEdit.Text)) < 6) then
    begin
      MsgBox('İlk yönetici şifresi en az 6 karakter olmalıdır.', mbError, MB_OK);
      Result := False;
      Exit;
    end;
  end;

  if CurPageID = wpReady then
  begin
    ShouldDownloadPg := StandaloneRadio.Checked
                        and not (FileExists('{#DataRoot}\pgdata\PG_VERSION') and KeepExistingCheck.Checked)
                        and not FileExists(ExpandConstant('{tmp}\postgresql-17-windows-x64.exe'));
#ifdef OnlinePgDownload
    if ShouldDownloadPg then
    begin
      DownloadPage.Clear;
      DownloadPage.Add('{#PgUrl}', 'postgresql-17-windows-x64.exe', '{#PgSha256}');
      DownloadPage.Show;
      try
        try
          DownloadPage.Download;
        except
          MsgBox('PostgreSQL 17 indirilemedi: ' + GetExceptionMessage, mbError, MB_OK);
          Result := False;
        end;
      finally
        DownloadPage.Hide;
      end;
    end;
#endif
  end;
end;

function DescribeProvisionExitCode(Code: Integer): String;
begin
  case Code of
    10: Result := 'PostgreSQL çalışma zamanı bulunamadı (Kod: 10).';
    20: Result := '5439-5459 aralığındaki tüm veritabanı portları kullanımda (Kod: 20).';
    30: Result := 'Veritabanı kümesi oluşturulamadı — initdb başarısız (Kod: 30).';
    40: Result := 'PostgreSQL sunucusu zaman aşımı içinde başlatılamadı (Kod: 40).';
    50: Result := 'Veritabanı şeması (migration) veya ilk yönetici kaydı oluşturulamadı (Kod: 50).';
    60: Result := 'Veritabanı bağlantı doğrulaması başarısız oldu (Kod: 60).';
  else
    Result := 'Veritabanı kurulumu beklenmeyen bir hata ile sonlandı (Kod: ' + IntToStr(Code) + ').';
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  ResultCode: Integer;
  Params: String;
  PgParams: String;
  LogFile, PgLogFile, PgInstallerExe: String;
  KeepStr, LanStr, PortVal: String;
  HasExisting: Boolean;
begin
  if CurStep <> ssPostInstall then Exit;

  LogFile := '{#DataRoot}\Logs\setup-provision.log';
  PgLogFile := '{#DataRoot}\Logs\pg-install.log';
  PgInstallerExe := ExpandConstant('{tmp}\postgresql-17-windows-x64.exe');
  HasExisting := FileExists('{#DataRoot}\pgdata\PG_VERSION');

  // 1. C:\ProgramData\KamatekCRM izinlerini güvenli biçimde ayarla
  Exec('icacls.exe', '"{#DataRoot}" /grant "*S-1-5-32-545:(OI)(CI)M" /grant "SYSTEM:(OI)(CI)F" /T /Q',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode);

  PortVal := Trim(PortEdit.Text);
  if (PortVal = '') or (LowerCase(PortVal) = 'auto') then
  begin
    ResolvedPort := FindFreePort(5439, 5459);
    PortVal := IntToStr(ResolvedPort);
  end
  else
  begin
    ResolvedPort := StrToIntDef(PortVal, 5439);
    PortVal := IntToStr(ResolvedPort);
  end;

  // 2. Standalone modda: Mevcut veri korunmuyorsa Resmi PostgreSQL 17 (x64) sessiz kur
  if StandaloneRadio.Checked then
  begin
    if HasExisting and KeepExistingCheck.Checked then
    begin
      Exec('sc.exe', 'start KamatekCrmPostgres', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end
    else
    begin
      if not FileExists(PgInstallerExe) then
      begin
        MsgBox('PostgreSQL 17 kurulum dosyası bulunamadı: ' + PgInstallerExe, mbError, MB_OK);
        Exit;
      end;

      PgParams := '--mode unattended --unattendedmodeui none' +
                  ' --prefix "' + ExpandConstant('{app}\PostgreSQL') + '"' +
                  ' --datadir "{#DataRoot}\pgdata"' +
                  ' --servicename "KamatekCrmPostgres"' +
                  ' --serverport ' + PortVal +
                  ' --superaccount postgres' +
                  ' --superpassword "' + DbPassEdit.Text + '"' +
                  ' --locale C' +
                  ' --disable-components pgAdmin,stackbuilder' +
                  ' --install_runtimes 1' +
                  ' --enable_acledit 1' +
                  ' --create_shortcuts 0' +
                  ' --debugtrace "' + PgLogFile + '"';

      if not Exec(PgInstallerExe, PgParams, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
      begin
        if MsgBox('Resmi PostgreSQL 17 kurulumu başarısız oldu (Kod: ' + IntToStr(ResultCode) + ').' + #13#10 + #13#10 +
                  'PostgreSQL kurulum log dosyasını açmak ister misiniz?' + #13#10 + PgLogFile,
                  mbError, MB_YESNO) = IDYES then
        begin
          ShellExec('open', PgLogFile, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
        end;
        Exit;
      end;
    end;

    // LAN erişimi isteniyorsa Güvenlik Duvarı kuralı ekle
    if AllowLanCheck.Checked then
    begin
      Exec('netsh.exe', 'advfirewall firewall add rule name="KamatekCRM PostgreSQL" dir=in action=allow protocol=TCP localport=' + PortVal,
           '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    end;

    if KeepExistingCheck.Checked then KeepStr := 'true' else KeepStr := 'false';
    if AllowLanCheck.Checked then LanStr := 'true' else LanStr := 'false';

    Params := '--setup-provision --mode=standalone --use-installed-postgres=true' +
              ' --pgbindir="' + ExpandConstant('{app}\PostgreSQL\bin') + '"' +
              ' --datadir="{#DataRoot}\pgdata"' +
              ' --port=' + PortVal +
              ' --dbpass="' + DbPassEdit.Text + '"' +
              ' --adminuser="' + Trim(AdminUserEdit.Text) + '"' +
              ' --adminpass="' + AdminPassEdit.Text + '"' +
              ' --keep-existing=' + KeepStr +
              ' --allow-lan=' + LanStr +
              ' --log="' + LogFile + '"';
  end
  else
  begin
    Params := '--setup-provision --mode=client' +
              ' --serverhost="' + Trim(ServerHostEdit.Text) + '"' +
              ' --port=' + PortVal +
              ' --dbpass="' + DbPassEdit.Text + '"' +
              ' --log="' + LogFile + '"';
  end;

  // 3. Headless CLI provizyonunu çalıştır (DB oluştur, makine-geneli ayar, migration & ilk admin)
  if not Exec(ExpandConstant('{app}\{#MyAppExeName}'), Params, '', SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) then
  begin
    if MsgBox(DescribeProvisionExitCode(ResultCode) + #13#10 + #13#10 +
              'Kurulum log dosyasını açmak ister misiniz?' + #13#10 + LogFile,
              mbError, MB_YESNO) = IDYES then
    begin
      ShellExec('open', LogFile, '', '', SW_SHOWNORMAL, ewNoWait, ResultCode);
    end;
    Exit;
  end;

  // 4. Son canlı doğrulama (--setup-verify)
  if Exec(ExpandConstant('{app}\{#MyAppExeName}'), '--setup-verify --log="' + LogFile + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then
    ProvisionSuccess := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  PgUninstaller: String;
  ResultCode: Integer;
begin
  if CurUninstallStep = usUninstall then
  begin
    PgUninstaller := ExpandConstant('{app}\PostgreSQL\uninstall-postgresql.exe');
    if FileExists(PgUninstaller) then
    begin
      if MsgBox('KamatekCRM ile birlikte kurulan PostgreSQL 17 veritabanı sunucusu da kaldırılsın mı?',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      begin
        Exec(PgUninstaller, '--mode unattended', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
      end;
    end;
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    if DirExists('{#DataRoot}') then
    begin
      if MsgBox('Veritabanı ve yedek verileriniz ({#DataRoot}) korunsun mu?' + #13#10 +
                '"Evet" seçerseniz tüm müşteri, stok ve finans kayıtlarınız güvende kalır.',
                mbConfirmation, MB_YESNO or MB_DEFBUTTON1) = IDNO then
      begin
        DelTree('{#DataRoot}', True, True, True);
      end;
    end;
  end;
end;
