# Ayarlar, Sistem Sağlığı & Yedekleme 360 (Gate 1 Denetim)

> **Mod:** STRICT READ-ONLY (Gate 1) · Kod değişikliği yok · `dotnet build/test/run` yok
> **Tarih:** 2026-12-20
> **Kapsam:** Yalnızca Ayarlar, Yedekleme/Geri Yükleme, Firma Profili, Tema/Tercihler, DB Yapılandırması ve Sistem Sağlığı
> **Statik Kapı (`kamatek-guard.ps1`):** `G04 CRIT=0` (Tema x:Key parity tam) | `SUMMARY: CRIT=0 | WARN=88 | IGNORED=3` (10279ms)

---

## 1. Envanter ve Güvenlik Matrisi (`1_inventory_and_security_matrix`)

### 1.1 Disk Envanteri

| Dosya / Bileşen | Durum | Rol / Not |
|---|---|---|
| `KamatekCRM/Views/SettingsView.xaml` (922 satır) | `[YARIM]` | Geniş ayar ekranı; `ColumnHeaderHeight`/`Tabular` eksik, canlı 80mm/A4 önizleme ve akıllı kural kartları yok |
| `KamatekCRM/Views/SettingsView.xaml.cs` | `[VAR]` | Code-behind |
| `KamatekCRM/ViewModels/SettingsViewModel.cs` (1725 satır) | `[YARIM]` | `EnsureSettingsAuthorized()` (L1558) ve `BitmapCacheOption.OnLoad` (L1231,1272) var; ancak 4 adet `ShowDialog()` (`G08`), ham emoji (L415-417), `IDisposable`/CTS ve `ActivityLog` yok |
| `KamatekCRM/Views/NetworkSettingsView.xaml` (431 satır) | `[VAR]` | Ağ/sunucu yapılandırma ekranı; `PasswordBox` kullanıyor (L274) |
| `KamatekCRM/ViewModels/NetworkSettingsViewModel.cs` (1169 satır) | `[VAR]` | `IDisposable` (L34), `DispatcherTimer` temizliği ve `AccessSettings` yetki kontrolü (L443) mevcut |
| `KamatekCRM/Services/BackupService.cs` (541 satır) | `[VAR]` | `ArgumentList` + `PGPASSWORD` env (L485-495), `ResolvePostgresTool` (L161), otomatik `pre_restore` kurtarma yedeği + rollback (L163-195) |
| `KamatekCRM/Services/BackupIntegrityService.cs` (279 satır) | `[YARIM]` | `SHA256` manifest (L110-111,273-276) ve `pg_restore --list` `ArgumentList` (L155-156) var; **ancak `pg_restore.exe` yolu sabit kodlanmış (L142)** |
| `KamatekCRM/Services/IBackupService.cs` | `[VAR]` | Yedekleme servis arayüzü |
| `KamatekCRM/Settings/AppSettings.cs` (611 satır) | `[VAR]` | **DPAPI şifreleme mevcut** (`ProtectConnectionStringPassword` L325, `ProtectForMachine` L457, `UnprotectConnectionString` L82-85) |
| `KamatekCRM/Services/ThemeService.cs` (158 satır) | `[VAR]` | 3 tema (`PremiumLight`, `MidnightDark`, `Glassmorphism`), `ResolveBrush` (L28), `G04=0` |
| `KamatekCRM/Resources/Themes/Theme.*.xaml` (3 dosya) | `[VAR]` | Tam x:Key parity (`G04 CRIT=0`) |
| `KamatekCrm.Shared/Models/CompanyBrandProfile.cs` | `[VAR]` | Paylaşılan firma marka profili modeli |
| `KamatekCRM/ViewModels/DevCenter/HealthTabViewModel.cs` | `[VAR]` | Geliştirici merkezi sağlık sekmesi |
| `BackupHistoryRecords` / `SystemAutomationSettings` | `[YOK]` | DB'de yedek geçmişi, saklama politikası (retention) veya otomasyon ayar tablosu yok |
| `AutomatedBackupScheduler` / `ISystemHealthService` | `[YOK]` | Günlük `HH:mm` / `OnExit` otomatik yedekleyici, çift-hedef ayna (NAS/cloud) ve canlı `<5 GB` disk uyarısı yok |
| `KamatekCrm.API` `SettingsController` / `BackupController` / `HealthController` | `[YOK]` | API katmanında sistem sağlığı veya ayar uç noktası bulunmuyor |

### 1.2 Yedekleme ve Güvenlik Matrisi

| Kontrol | Durum | Kanıt / Açıklama |
|---|---|---|
| **Process `ArgumentList` Güvenliği** | `[GEÇTİ]` | `BackupService.cs:494` ve `BackupIntegrityService.cs:155-156` string birleştirme yerine `ArgumentList` kullanıyor (0 shell injection). |
| **`PGPASSWORD` Ortam Değişkeni İzolasyonu** | `[GEÇTİ]` | `BackupService.cs:495`: `startInfo.Environment["PGPASSWORD"] = password ?? string.Empty;` (CLI argümanında şifre sızıntısı yok). |
| **SHA-256 + `pg_restore --list` Bütünlük Testi** | `[YARIM]` | `BackupIntegrityService.cs:110-111` SHA-256 doğruluyor; ancak L142 sabit `PostgresTools\pg_restore.exe` yolu yoksa sessizce geçip `Valid` döndürüyor! |
| **Geri Yükleme Öncesi Güvenlik Yedeği** | `[GEÇTİ]` | `BackupService.cs:163-195`: `pre_restore` yedeği alır, hata halinde otomatik geri alma (rollback) dener. |
| **Saklama Politikası (Retention) & Çift Hedef** | `[YOK]` | Eski yedek temizliği, ikincil/NAS ayna kopyalama ve `BackupHistoryRecords` kalıcı kaydı yok. |
| **DPAPI Gizli Bilgi Saklama** | `[GEÇTİ]` | `AppSettings.cs:75-86, 325, 457` bağlantı dizelerini DPAPI (`CurrentUser` / `LocalMachine`) ile koruyor. |
| **`AccessSettings` RBAC + `ActivityLog`** | `[YARIM]` | `EnsureSettingsAuthorized()` (L1558) ve `NetworkSettingsViewModel.cs:443` yetki kontrolü yapıyor; ancak yedekleme/geri yükleme/ayar değişimleri `ActivityLog`/`AuditTrail`'e yazılmıyor. |
| **API Yüzeyi & Path Traversal** | `[YOK]` | `KamatekCrm.API/Controllers/` altında `SettingsController`/`BackupController`/`HealthController` yok. |

### 1.3 Doğrulanmış P0/P1 Kusur Tablosu

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt `[VERIFIED]` |
|---|---|---|---|---|
| **P0** | `KamatekCRM/Services/BackupIntegrityService.cs:142-143, 185` | Sabit `pg_restore.exe` yolu (`BaseDirectory\PostgresTools\pg_restore.exe`); dosya yoksa **doğrulama atlanarak `Valid` dönüyor** | Bozuk `.backup` arşivi "geçerli" sanılabilir | `if (File.Exists(pgRestorePath))` bloğu atlanıp L185 `return BackupValidationResult.Valid(null!);` dönüyor |
| **P0** | `KamatekCRM/ViewModels/SettingsViewModel.cs:472, 502, 751, 1133` | 4 adet doğrudan **`ShowDialog()`** (`G08 WARN`); `RestoreBackup` (L751) `_dialogService.ShowOpenFileDialogAsync` yerine ham `OpenFileDialog.ShowDialog()` kullanıyor | Modal yaşam döngüsü / tema / testlenebilirlik ihlali | `if (dialog.ShowDialog() != true) return;` (L751) |
| **P0** | `BackupService.cs` / `AppDbContext.cs` | **`BackupHistoryRecords`, otomatik retention, günlük/çıkışta zamanlayıcı, çift-hedef ayna ve `ActivityLog` kaydı `[YOK]`** | Sessiz yedekleme unutulması, disk dolması, izlenebilirlik eksikliği | `Select-String` ile tüm `BackupService.cs` ve `AppDbContext.cs` tarandı — 0 eşleşme |
| **P1** | `KamatekCRM/ViewModels/SettingsViewModel.cs:415-417` | Tema seçeneklerinde ham emoji (`"☀️"`, `"🌙"`, `"✨"`) ve L37-38/302-304/386 sabit `#hex` varsayılanları | Tipografik tutarsızlık, tema standart ihlali | `Icon = "☀️", ColorHex = "#FFFFFF"` |
| **P1** | `KamatekCRM/ViewModels/SettingsViewModel.cs:1-1725` | `IDisposable` ve `CancellationTokenSource` yok; 1725 satırlık monolitik VM | İptal edilemeyen uzun işlemler, bakım zorluğu | `EnsureSettingsAuthorized` var, `IDisposable`/`CancellationToken` 0 eşleşme |
| **P1** | `KamatekCRM/Views/SettingsView.xaml` (922 satır) | `ColumnHeaderHeight`/`Tabular` eksik; canlı yan yana 80mm fiş & A4 başlık önizlemesi yok | `1366x768 @ 125%` ergonomisi ve baskı doğrulama eksikliği | `Select-String` ile 0 eşleşme |
| **P1** | `KamatekCrm.API/Controllers/` | Uzak izleme için `HealthController` / sertleştirilmiş sağlık uç noktası `[YOK]` | Merkezi/çoklu-PC izlenememesi | `Controllers/` listesinde doğrulandı |
| **P1** | `SettingsViewModel.cs` | Gizli bilgiden arındırılmış (secret-stripped) JSON ayar dışa/içe aktarma yok | Yeni kurulum / çoklu PC konfigürasyon taşıma zorluğu | Mevcut dosyada `ExportSettings`/`ImportSettings` yok |

### 1.4 Elenen Yanlış Pozitifler (Dropped False Positives)
- **Komut enjeksiyonu / CLI şifre sızıntısı (`BackupService.cs`):** YANLIŞ POZİTİF — `BackupService.cs:494-495` zaten `ArgumentList` + `PGPASSWORD` env kullanıyor.
- **Düz metin bağlantı dizesi (`AppSettings.cs`):** YANLIŞ POZİTİF — `AppSettings.cs:75-86, 325, 457` zaten DPAPI ile şifreliyor.
- **Tema `x:Key` uyuşmazlığı:** YANLIŞ POZİTİF — `kamatek-guard.ps1` `G04 CRIT=0`.
- **Pre-restore yedek eksikliği:** YANLIŞ POZİTİF — `BackupService.cs:163-195` zaten `pre_restore` yedeği alıp hata halinde otomatik geri alma deniyor.
- **Logo dosya kilidi:** YANLIŞ POZİTİF — `SettingsViewModel.cs:1231, 1272` zaten `BitmapCacheOption.OnLoad` kullanıyor.

---

## 2. Ayarlar, Sistem Sağlığı & Yedekleme 360 Mimarisi (`2_settings_and_backup_360_architecture`)

### 2.1 Sıfır Veri Kaybı Yedekleme & Geri Yükleme Motoru (`IBackupManagementService` + `AutomatedBackupScheduler`)
- `BackupIntegrityService.ValidateCustomArchive` sabit yolu yerine `BackupService.ResolvePostgresTool("pg_restore.exe", ...)` ortak çözümleyicisi kullanılır; araç bulunamazsa **sessiz `Valid` yerine açık `Invalid`/uyarı** üretilir.
- Doğrulanmış yedekleme hattı: `.backup` (`pg_dump --format custom`) → `SHA-256` manifest → `pg_restore --list` bütünlük kontrolü → opsiyonel ikincil/NAS/bulut klasörüne ayna kopya → otomatik retention temizliği → `BackupHistoryRecords` tablosuna ve `ActivityLog`'a kayıt.
- Güvenli geri yükleme sihirbazı: Zorunlu `pre_restore` güvenlik yedeği (mevcut akış korunur) + **yazılı onay** (typed confirmation) + `ActivityLog` kaydı + temiz yeniden başlatma istemi.
- Hafif uygulama-içi zamanlayıcı: `Daily HH:mm` / `OnExit` seçimi + son doğrulanmış yedek `> 24 saat` eskiyse `Dashboard` / `ManagerAgenda` uyarı rozeti.

### 2.2 Canlı Sistem Sağlığı & DB Tanılama (`ISystemHealthService`)
- PostgreSQL ping (`ms`), DB boyutu, boş disk alanı (`< 5 GB` kritik uyarı), API erişilebilirlik kontrolü, `pg_dump`/`pg_restore` sürüm ve yol durumu.
- DPAPI korumalı bağlantı profili düzenleyicisi (mevcut `NetworkSettingsViewModel` ve `AppSettings` altyapısı yeniden kullanılır).

### 2.3 Firma Kimliği, Belge Numaralandırma & Canlı Önizleme Stüdyosu
- Sürükle-bırak firma logosu (`BitmapCacheOption.OnLoad`), Vergi/IBAN/Adres/Fiş Alt Bilgisi, önek/KDV/varsayılan yazıcı ayarları → **`PdfService` tek doğruluk kaynağına** bağlı yan yana canlı **80mm fiş & A4 başlık önizlemesi**.

### 2.4 Akıllı Otomasyon Kuralları, Görsel Tema Seçici & Ayar Dışa Aktarma
- Tıklanabilir kural kartları (düşük stok eşiği, varsayılan depo/kasa, SLA/vade uyarı günleri, Z-raporu hatırlatması, yedekleme takvimi).
- Görsel 3-tema önizleme kartları (ham emoji yerine `SymbolIcon` + gerçek tema renk fırçaları).
- Gizli bilgiden arındırılmış (`Password`/DPAPI token hariç) JSON ayar dışa/içe aktarma.
- `0 ShowDialog` (tümü `IDialogService`), 3 tema `G04=0`, explicit `Foreground`, `ColumnHeaderHeight=36`, `Tabular`, `1366x768 @ 125%`.

### 2.5 Minimal İdempotent PostgreSQL DDL
- **`BackupHistoryRecords`**: `id`, `file_path`, `sha256`, `size_bytes`, `backup_type` (`Manual`/`Scheduled`/`PreRestore`), `mirror_path`, `integrity_verified`, `status`, `error_message`, `created_by`, `created_at_utc`.
- **`SystemAutomationSettings`**: `key` (PK), `value_json`, `updated_by`, `updated_at_utc` (esnek anahtar-değer; mevcut `AppSettings.cs` yerel DPAPI dosyasını bozmaz).

---

## 3. Üç Cerrahi Uygulama Paketi (`3_three_surgical_packages`)

```yaml
PAKET_AY1:
  baslik: "P0 Yedek/Güvenlik Sertleştirme + İdempotent DDL + BackupHistory/Retention + ISystemHealthService"
  kapsam:
    - "BackupIntegrityService.cs:142 sabit pg_restore.exe yolunu ResolvePostgresTool ile değiştir; araç yoksa sessiz Valid yerine açık doğrulama uyarısı döndür"
    - "İdempotent PostgreSQL DDL: BackupHistoryRecords ve SystemAutomationSettings tabloları"
    - "IBackupManagementService: doğrulanmış yedek + SHA-256 + pg_restore --list + retention temizliği + ikincil/NAS ayna kopya + ActivityLog/AuditTrail kaydı"
    - "ISystemHealthService: PostgreSQL ping (ms), DB boyutu, disk alanı (<5 GB uyarısı), API bağlantı ve pg_dump/pg_restore sürüm kontrolü"
    - "SettingsViewModel: 4 ShowDialog() çağrısını IDialogService'e taşı (G08 temizliği) + IDisposable/CTS + yazılı onaylı geri yükleme"
  risk: "Orta (altyapı servisleri + DI + SettingsViewModel)"
  dogrulama: "kamatek-guard.ps1 exit 0 + 0 ShowDialog in SettingsViewModel"

PAKET_AY2:
  baslik: "Modern Kategorize SettingsView Stüdyosu + Canlı 80mm/A4 Önizleme + Yedekleme/Sağlık UI"
  kapsam:
    - "SettingsView.xaml kategorize modern düzen: explicit Foreground, ColumnHeaderHeight=36, Tabular, 1366x768 @ 125%, 3 tema G04=0"
    - "Firma kimliği + PdfService tek doğruluk kaynağına bağlı yan yana canlı 80mm fiş & A4 başlık önizlemesi"
    - "Ham emoji ThemeOption ikonlarını SymbolIcon + tema fırçalı görsel kartlara çevir"
    - "Yedekleme Geçmişi (BackupHistoryRecords) & Canlı Sistem Sağlığı göstergeleri"
  risk: "Düşük-Orta (XAML/UI odaklı, mevcut iş mantığı korunur)"
  dogrulama: "kamatek-guard.ps1 exit 0 + G04=0"

PAKET_AY3:
  baslik: "Otomatik Zamanlanmış Yedekleyici + Akıllı Kural Kartları + Güvenli JSON Export/Import + API Health"
  kapsam:
    - "AutomatedBackupScheduler (Daily HH:mm / OnExit + ikincil ayna + >24 saat eski yedek uyarısı için Dashboard/ManagerAgenda read-only hook)"
    - "Akıllı otomasyon kural kartları (SystemAutomationSettings)"
    - "Gizli bilgiden arındırılmış JSON ayar dışa/içe aktarma (DPAPI/parola alanları otomatik maskelenir)"
    - "KamatekCrm.API için minimal salt-okunur HealthController (DB ping + sürüm + AccessSettings/admin RBAC)"
  risk: "Orta (arka plan zamanlayıcı + API uç noktası)"
  dogrulama: "kamatek-guard.ps1 exit 0 + secret-free export kontrolü"
```
