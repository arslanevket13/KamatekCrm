# KamatekCRM — Tek-EXE Windows Kurulum Paketi Rehberi (PostgreSQL 17 Dahil)

Bu rehber, KamatekCRM uygulamasını **.NET 9 Self-Contained (`win-x64`) + Resmi EDB PostgreSQL 17.12-4 (`win-x64`)** ile sıfırdan tak-çalıştır `KamatekCRM-Setup-vX.Y.Z-x64.exe` haline getirmek içindir.

## 1. Ön Koşullar (Yalnız Paketleme Makinesinde)
1. **Inno Setup 6** kurulu olmalıdır (`C:\Program Files (x86)\Inno Setup 6\ISCC.exe`).
2. `PostgresRuntime` hazırlamanıza **gerek yoktur** — `scripts\build-installer.ps1`, resmi EDB PostgreSQL 17.12-4 (x64) kurulum dosyasını otomatik indirip `installer\prereqs\postgresql-17-windows-x64.exe` altına önbellekler ve **SHA-256** doğrular.

## 2. Tek Satır Paketleme Komutları
- **Tam Çevrimdışı Tek-EXE (Önerilen — PostgreSQL 17 içinde gömülü):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version "1.0.0"
  ```
- **İnce Çevrimiçi Paket (PostgreSQL 17 kurulum anında Inno Setup tarafından indirilir):**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version "1.0.0" -OnlineDownloadMode
  ```
- **Yerel İndirilmiş PG17 Dosyasıyla Çevrimdışı Paketleme:**
  ```powershell
  powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -Version "1.0.0" -PgInstallerPath "C:\Downloads\postgresql-17.12-4-windows-x64.exe"
  ```

Çıktılar `dist\` altında oluşur:
- `dist\KamatekCRM-Setup-v1.0.0-x64.exe`
- `dist\KamatekCRM-Setup-v1.0.0-x64.exe.sha256`

## 3. Kurulum Akışı
1. `>= 1500 MB` boş disk ve `Win10 1809+ / Win11 x64` kontrolü.
2. Mevcut `C:\ProgramData\KamatekCRM\pgdata\PG_VERSION` varsa ve *"Mevcut veritabanı verilerini koru"* seçiliyse PostgreSQL kurulumu atlanır, mevcut servis başlatılır.
3. Temiz kurulumda `5439..5459` aralığında ilk boş port bulunur; resmi EDB PostgreSQL 17 sessizce `{app}\PostgreSQL` dizinine (`KamatekCrmPostgres` servisi, `--locale C`, `pgAdmin/stackbuilder` kapalı, `--install_runtimes 1`) kurulur.
4. `KamatekCrm.exe --setup-provision --use-installed-postgres=true` çalışır: `kamatek_crm` DB'sini açar, `C:\ProgramData\KamatekCRM\runtime_settings.json` (`LocalMachine` DPAPI) yazar, EF Core migration + ilk admin hesabını oluşturur ve `--setup-verify` ile `SELECT 1` doğrular.
5. `BackupService`, `{app}\PostgreSQL\bin\pg_dump.exe` (`C:\Program Files\KamatekCRM\PostgreSQL\bin\pg_dump.exe`) yolunu en yüksek öncelikle çözer.

## 4. Loglar & Çıkış Kodları
- PostgreSQL kurulum logu: `C:\ProgramData\KamatekCRM\Logs\pg-install.log`
- KamatekCRM provizyon logu: `C:\ProgramData\KamatekCRM\Logs\setup-provision.log`
- Çıkış kodları: `0=OK`, `10=MissingRuntime`, `20=PortBusy`, `30=InitDbFailed`, `40=StartTimeout`, `50=MigrationFailed`, `60=VerificationFailed`.
