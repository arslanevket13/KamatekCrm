# IAM 360 Modül Denetim Raporu: Kullanıcılar, Roller & Yetki Yönetimi (`audit-users-rbac-v2`)

> **Mod:** SALT OKUNUR (Gate 1) | **Tarih:** 2026-12-16 | **Doğrulama:** `%100 [VERIFIED]` (disk + `Select-String` + `codemap_peek` + `kamatek-guard.ps1`)
> **Not:** Yerel işçi (`9931`) `local_batch_map` çağrılarında 3 dk zaman aşımına uğradığı için tüm kritik bulgular doğrudan deterministik disk taraması ve `<=60` satır cerrahi okuma ile doğrulandı.

---

## 1. Envanter ve Güvenlik & RBAC Matrisi

### 1.1 Disk Envanteri (`[VAR] / [YARIM] / [KOPUK] / [YOK]`)

| Bileşen | Durum | Diskteki Konum & Kanıt |
|---|---|---|
| Kullanıcı Modeli (`User`) | `[YARIM]` | `KamatekCrm.Shared/Models/User.cs` — `IsActive`, `MustChangePassword`, `LastLoginDate`, 5 eski boolean (`CanViewFinance` vb.) var; `SecurityStamp`, `FailedLoginCount`, `LockoutEndUtc`, `AvatarPath`, `MaxDiscountPercent`, `CanSellBelowCost`, `AllowedWarehouseIdsJson` **YOK**. |
| Parola Politikası & Hashing | `[YARIM]` | `AuthService.cs` ve `UserAppService.cs` BCrypt + PBKDF2 şeffaf geçişi içerir; `API/UsersController.cs` parola politikası uygulamaz ve ölü PBKDF2 kodu barındırır. |
| Brute-Force Kilitleme | `[KOPUK]` | WPF `AuthService.cs:22` yalnızca RAM (`ConcurrentDictionary`) içi kilitleme yapar (uygulama yeniden başlayınca / LAN'da başka PC'den sıfırlanır); `API/AuthController.cs` kilitleme **YOK**. |
| Last-Admin & Self-Demotion Koruması | `[YOK]` | `UserAppService.DeactivateAsync`, `UsersController.DeactivateUser`, `UsersController.UpdateUser` son aktif Admin'in pasife alınmasını veya rolünün düşürülmesini engellemez. |
| Merkezi RBAC (`ApplicationPermission`) | `[YARIM]` | 14 enum değeri (`ApplicationPermission.cs`) var ve 34+ serviste kullanılıyor; ancak `AuthService`, `DesktopCurrentUserContext` ve `ApiCurrentUserContext` içinde 3 farklı hardcoded `switch` ile çözümleniyor (`Manager` rolü API'de tam yetkili, WPF'de değil!). |
| Kişiye Özel Yetki Override & Limitler | `[YOK]` | `UserPermissionOverrides` (Allow/Deny), `MaxDiscountPercent`, `CanSellBelowCost`, `AllowedWarehouseIds` tabloları ve arayüzü **YOK**. |
| Oturum Yönetimi & Zorla Çıkış (`UserSessions`) | `[YOK]` | `SecurityStamp` doğrulaması ve aktif oturum tablosu **YOK**; pasife alınan kullanıcının 7 günlük JWT'si geçerli kalır. |
| Kullanıcı Yönetim UI (`UsersView`) | `[YARIM]` | `UsersView.xaml` + `UsersViewModel.cs` çalışır durumda; ancak 5 ayrı `ShowDialog()` (`G08 WARN`), `ColumnHeaderHeight="36"` / `Tabular` eksikliği, aktivite zaman çizelgesi ve görsel yetki matrisi yok. |
| Denetim İzi (`ActivityLog`) | `[VAR]` | `ActivityLogIntegrity.cs` mevcut; ancak `PasswordResetViewModel.SaveAsync` ve `API/UsersController` mutasyonları kullanıcı bazlı 360 zaman çizelgesine bağlı değil. |

### 1.2 Güvenlik & RBAC Denetim Matrisi

| Kontrol Alanı | WPF İstemci | Web API | Risk Seviyesi |
|---|---|---|---|
| **Password Hashing** | BCrypt + şeffaf PBKDF2 -> BCrypt (`AuthService.cs:153-200`) | BCrypt verify + PBKDF2 verify (şeffaf rehash yok, `AuthController.cs:134-154`) | **P1** |
| **Brute-Force Lockout** | RAM içi 5 hata -> 15 dk (`AuthService.cs:22,175-183`) | **YOK** (`AuthController.cs:36-60`) | **P0** |
| **Last-Admin / Self-Lockout Guard** | Yalnızca UI `CanDeleteUser` self-check (`UsersViewModel.cs:299`); serviste **YOK** | **YOK** (`UsersController.cs:113-154`) | **P0** |
| **Soft-Deactivate (No Hard Delete)** | `IsActive = false` (`UserAppService.cs:176`) | `IsActive = false` (`UsersController.cs:150`) | **OK** |
| **Per-User Permission Overrides** | **YOK** (sabit 5 boolean + switch) | **YOK** (`ApiCurrentUserContext.cs:39-44` rol switch) | **P1** |
| **Discount / Warehouse Guardrails** | **YOK** | **YOK** | **P1** |
| **Session Revocation (`SecurityStamp`)** | **YOK** | **YOK** (7 günlük iptal edilemeyen JWT, `AuthController.cs:64,121`) | **P0** |
| **API Auth / Overposting / Paging** | — | `GetUsers` sınırsız `ToListAsync()` + yetki flag'lerini herkese döner (`UsersController.cs:24-70`); `CreateUser`/`ChangePassword` parola politikası yok | **P0** |

### 1.3 Doğrulanmış P0/P1 Bulgular Tablosu (`%100 [VERIFIED]`)

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt `[VERIFIED]` |
|---|---|---|---|---|
| **P0** | `KamatekCrm.Application/Services/UserAppService.cs:163-188` & `KamatekCrm.API/Controllers/UsersController.cs:113-154` | Son aktif `Admin` pasife alınabiliyor veya rolü düşürülebiliyor; self-demotion/self-deactivate sunucu tarafında engellenmiyor. | Sistemin tüm yönetici erişiminin kalıcı olarak kilitlenmesi. | `DeactivateAsync` ve `UpdateUser`/`DeactivateUser` içinde aktif admin sayısı ve `CurrentUserId` kontrolü yok. |
| **P0** | `KamatekCRM/Services/AuthService.cs:22,175-183` & `KamatekCrm.API/Controllers/AuthController.cs:36-60` | Lockout WPF'de yalnızca bellek içi (`ConcurrentDictionary`), Web API'de hiç yok; API `MustChangePassword` kontrolü yapmıyor. | Çoklu PC / API üzerinden sınırsız kaba kuvvet parola denemesi ve geçici parola zorlamasının aşılması. | `_lockoutTracker` static RAM; `AuthController.Login` içinde lockout/deneme sayacı ve `MustChangePassword` kontrolü yok. |
| **P0** | `KamatekCrm.Shared/Models/User.cs` & `KamatekCrm.API/Controllers/AuthController.cs:64,102,121` | `SecurityStamp` ve `UserSessions` yok; pasife alınan veya parolası sıfırlanan kullanıcının 7 günlük JWT token'ı geçerli kalıyor. | İşten ayrılan / ele geçirilen hesabın 7 gün boyunca API'ye erişmeye devam etmesi. | `expires: DateTime.UtcNow.AddDays(expireDays)` (varsayılan 7), token doğrulamada DB stamp kontrolü yok. |
| **P0** | `KamatekCrm.API/Controllers/UsersController.cs:24-70,159-206` | `GET /api/users` sınırsız `ToListAsync()` (500k ölçekte OOM) + tüm kullanıcılara yetki flag'leri/telefon/plaka sızdırıyor; `CreateUser`/`ChangePassword` parola politikası ve `MustChangePassword` uygulamıyor. | Bilgi ifşası, DoS/OOM, zayıf/boş parola ile hesap açma. | `[HttpGet]` yalnızca `[Authorize]`, `Take`/`pageSize` yok; `CreateUser` & `ChangePassword` `UserPasswordPolicy.Validate` çağırmıyor. |
| **P1** | `KamatekCRM/ViewModels/PasswordResetViewModel.cs:191-205` & `KamatekCrm.Application/Services/UserAppService.cs:34-39` | VM içinde doğrudan `AppDbContext` yazımı (audit log yok); `UserAppService.GetAllAsync()` sınırsız liste çekiyor. | Mimari katman ihlali, denetim izi boşluğu, büyük veri setinde performans düşüşü. | `context.Users.FindAsync(_user.Id)` + `SaveChangesAsync()` doğrudan VM içinde; `GetAllAsync()` sayfalama/filtre olmadan çalışıyor. |
| **P1** | `KamatekCRM/Services/DesktopCurrentUserContext.cs:26-53` vs `KamatekCrm.API/Services/ApiCurrentUserContext.cs:39-44` | 14 `ApplicationPermission` 3 ayrı dosyada hardcoded `switch` ile çözülüyor ve WPF/API davranışları çelişiyor (`Manager` rolü API'de tam yetkili). | Yetki tutarsızlığı, kişiye özel Allow/Deny ve iskonto/depo kısıtı tanımlanamaması. | `ApiCurrentUserContext.HasPermission` `Role == "Manager"` için `true` dönerken `DesktopCurrentUserContext` yalnızca `Admin` için döner. |
| **P1** | `KamatekCRM/ViewModels/UsersViewModel.cs:255,260,279,293,397` & `UsersView.xaml:120-217` | 5 modal `ShowDialog()` (`G08 WARN` — Login/ForcedPasswordChange ile toplam 9 hit); `ColumnHeaderHeight="36"`, `Tabular`, aktivite zaman çizelgesi ve görsel yetki matrisi eksik. | `1366x768 @ 125%` DPI'da pencere taşması, modern slide-over UX standardından sapma. | `kamatek-guard.ps1` `G08` çıktısı: `UsersViewModel.cs` 5 hit, `LoginViewModel.cs` 2 hit, `ForcedPasswordChangeService.cs` 1 hit, `TemporaryPasswordDialog.xaml.cs` 1 hit. |

### 1.4 Elenen Yanlış Pozitifler (False Positives Dropped)

- **Fiziksel `Remove(user)` iddiası — ELENDİ:** `UserAppService.DeactivateAsync:176` ve `UsersController.DeactivateUser:150` zaten `IsActive = false` (soft-deactivate) yapıyor.
- **Düz metin / zayıf MD5-SHA1 parola hashleme — ELENDİ:** `AuthService.cs:153-200` BCrypt kullanıyor, düz metin dalı `else if (false && ...)` ile kapalı, PBKDF2 kayıtları girişte şeffaf olarak BCrypt'e yükseltiliyor.
- **`API/Program.cs` JWT anahtar doğrulaması eksik — ELENDİ:** `Program.cs:63-85` `Jwt:Key` >= 32 karakter ve `ValidateIssuerSigningKey = true` zorunlu kılıyor.
- **`UsersView.xaml` içinde hardcoded `#hex` veya tema uyumsuzluğu — ELENDİ:** `kamatek-guard.ps1` `G01 CRIT=0` ve `G04 CRIT=0` doğruladı.

---

## 2. Hedef IAM 360 Mimarisi

### 2.1 Sunucu Tarafı 500k Read/Command Servisleri
- **`IUserManagementReadService` / `UserManagementReadService`** (`AsNoTracking`, `pageSize <= 100`):
  - Sunucu taraflı arama (`Username`, `Ad`, `Soyad`, `Phone`), `Role`, `IsActive`, `IsLockedOut` filtreleri ve KPI sayaçları (`Total`, `Active`, `Locked`, `Admins`, `Technicians`).
  - Kullanıcı 360 detay paketi: profil + `UserPermissionOverrides` + son 50 `ActivityLog` + aktif `UserSessions`.
- **`IUserManagementCommandService` / `UserManagementCommandService`**:
  - VM'lerdeki **0 doğrudan `AppDbContext` yazımı** (`PasswordResetViewModel` dahil tüm yazımlar bu servise taşınır).
  - **0 fiziksel kullanıcı silme** (yalnızca soft-deactivate + `SecurityStamp` yenileme).
  - **Last-Admin & Self-Lockout Hard Block:** Aktif `Admin` sayısı `<= 1` ise son Admin'in pasife alınması veya rolünün değiştirilmesi `Result.Failure` ile engellenir; kullanıcı kendi rolünü düşüremez / kendini pasife alamaz.
  - **DB Kalıcı Brute-Force Lockout (`5 hata -> 15 dk`):** `Users.FailedLoginCount` + `Users.LockoutEndUtc` hem WPF `AuthService` hem API `AuthController` tarafından ortak kullanılır; başarılı girişte sıfırlanır ve PBKDF2 hash varsa her iki uçta da şeffaf BCrypt'e yükseltilir.
  - **Geçici Parola Sıfırlama:** `MustChangePassword = true` + `SecurityStamp = Guid.NewGuid().ToString("N")` + `ActivityLog` kaydı.

### 2.2 Dinamik RBAC, Rol Şablonları & Operasyonel Korkuluklar
- **Hazır Rol Şablonları:** `Admin (Patron/Yönetici)`, `Accounting (Muhasebe)`, `Cashier (Kasiyer)`, `Technician (Teknisyen)`, `Warehouse (Depo)`, `Sales (Satış)`, `Viewer (İzleyici)`.
- **Kişiye Özel Override (`UserPermissionOverrides`):** Her `ApplicationPermission` için `Effect` (`Allow` / `Deny`) — öncelik sırası: `Explicit Deny > Explicit Allow > Role Template > Legacy Boolean`.
- **Operasyonel Limitler (geriye dönük uyumlu):**
  - `Users.MaxDiscountPercent` (`decimal(5,2)?` — `null` = limitsiz/rol varsayılanı)
  - `Users.CanSellBelowCost` (`bool`, default `false`, `Admin` için `true`)
  - `Users.AllowedWarehouseIdsJson` (`text?` — `null` = tüm depolar)
  - `IApplicationAuthorizationService` mevcut imzaları korunarak `CanApplyDiscount(decimal percent)`, `CanAccessWarehouse(int warehouseId)` ve tek merkezli `HasPermission` çözümlemesi eklenir (WPF & API %100 aynı motoru kullanır).

### 2.3 Kullanıcı 360 Aktivite, Oturumlar & Akıllı UX
- **`UserSessions`:** Giriş anında oturum kaydı (`DeviceName`, `ClientType: WPF|API`, `IpAddress`, `CreatedAtUtc`, `LastSeenAtUtc`, `RevokedAtUtc`); yönetici tek tıkla **"Tüm Oturumları Sonlandır"** (`SecurityStamp` döndürür + aktif session'ları `RevokedAtUtc` işaretler).
- **Modern `UsersView`:** Üst KPI şeridi (`Tabular`), sol/ana kullanıcı tablosu (`ColumnHeaderHeight="36"`, `36x36` Avatar/Monogram, kilitli hesap rozeti), sağ **Slide-Over Drawer** (`0 ShowDialog`): *Profil & Limitler*, *Gruplu Görsel Yetki Matrisi + "Yetki Kopyala"*, *Oturumlar & Güvenlik*, *Aktivite Zaman Çizelgesi*. 3 temada `G04=0`, explicit `Foreground`, `1366x768 @ 125% DPI` uyumlu.

### 2.4 Web API Güvenlik Sertleştirmesi
- `UsersController`: `GET /api/users` -> `pageSize <= 100` zorunlu; yalnızca `Admin`/`ManageUsers` tam yetki alanlarını görür, teknisyen dropdown'ı için minimal `/api/users/technicians` DTO'su (`Id, FullName, IsOnDuty`) ayrılır. Tüm `POST/PUT/DELETE/change-password` uçları `IUserManagementCommandService` üzerinden geçer (0 overposting, parola politikası zorunlu, last-admin korumalı).
- `AuthController`: DB tabanlı lockout, `MustChangePassword` kontrolü, `SecurityStamp` claim'i ve JWT doğrulama middleware'inde stamp/aktiflik kontrolü, kısa ömürlü access token + refresh/revocation desteği.

### 2.5 Minimal İdempotent PostgreSQL DDL (`DatabaseInitializationService.cs`)
Yalnızca gerçekten eksik kolon ve tablolar eklenir:
```sql
ALTER TABLE "Users"
  ADD COLUMN IF NOT EXISTS "SecurityStamp" varchar(64) NOT NULL DEFAULT '',
  ADD COLUMN IF NOT EXISTS "FailedLoginCount" integer NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS "LockoutEndUtc" timestamptz NULL,
  ADD COLUMN IF NOT EXISTS "AvatarPath" varchar(500) NULL,
  ADD COLUMN IF NOT EXISTS "MaxDiscountPercent" numeric(5,2) NULL,
  ADD COLUMN IF NOT EXISTS "CanSellBelowCost" boolean NOT NULL DEFAULT false,
  ADD COLUMN IF NOT EXISTS "AllowedWarehouseIdsJson" text NULL;

CREATE TABLE IF NOT EXISTS "UserPermissionOverrides" (
  "Id" serial PRIMARY KEY,
  "UserId" integer NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
  "Permission" varchar(64) NOT NULL,
  "IsAllowed" boolean NOT NULL,
  "UpdatedBy" varchar(128) NOT NULL DEFAULT '',
  "UpdatedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_UserPermissionOverrides_User_Perm"
  ON "UserPermissionOverrides" ("UserId", "Permission");

CREATE TABLE IF NOT EXISTS "UserSessions" (
  "Id" bigserial PRIMARY KEY,
  "UserId" integer NOT NULL REFERENCES "Users"("Id") ON DELETE CASCADE,
  "SessionTokenHash" varchar(64) NOT NULL,
  "ClientType" varchar(16) NOT NULL DEFAULT 'WPF',
  "DeviceName" varchar(128) NULL,
  "IpAddress" varchar(64) NULL,
  "CreatedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
  "LastSeenAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
  "RevokedAtUtc" timestamptz NULL,
  "RevokedBy" varchar(128) NULL
);
CREATE INDEX IF NOT EXISTS "IX_UserSessions_User_Active"
  ON "UserSessions" ("UserId", "RevokedAtUtc");
```

---

## 3. Üç Cerrahi Uygulama Paketi (YAML)

```yaml
PAKET_U1:
  ad: "P0 Güvenlik Sertleştirmesi + İdempotent DDL + Modern UsersView & Slide-Over Profil"
  kapsam:
    - "User.cs + yeni Iam360Models.cs (UserPermissionOverride, UserSession) + AppDbContext DbSet & Fluent config (0 mevcut DbSet silinmez)"
    - "DatabaseInitializationService.cs: Users güvenlik/limit kolonları + UserPermissionOverrides + UserSessions idempotent DDL"
    - "IUserManagementReadService / IUserManagementCommandService (Infrastructure): 500k sayfalama/arama, DB lockout (5 hata -> 15 dk), Last-Admin & Self-Demotion hard block, 0 fiziksel silme, PasswordResetViewModel direkt AppDbContext yazımının kaldırılması, ActivityLog kaydı"
    - "AuthService.cs: DB kalıcı lockout + SecurityStamp yenileme"
    - "UsersView.xaml + UsersViewModel (partial): 5 ShowDialog yerine Slide-Over Profil & Parola Sıfırlama çekmecesi, ColumnHeaderHeight=36, Tabular, explicit Foreground, 0 #hex/emoji, 3 tema G04=0, 1366x768 @ 125%"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0, UsersViewModel G08=0 + VS derleme"

PAKET_U2:
  ad: "Dinamik Görsel Yetki Matrisi + Rol Şablonları + Operasyonel Korkuluklar"
  kapsam:
    - "RolePermissionTemplates (Admin, Muhasebe, Kasiyer, Teknisyen, Depo, Satış, İzleyici)"
    - "Tek merkezli RBAC çözümleyici (Explicit Deny > Explicit Allow > Role Template > Legacy Boolean): DesktopCurrentUserContext & ApiCurrentUserContext %100 eşitlenir"
    - "Operasyonel limitler: MaxDiscountPercent, CanSellBelowCost, AllowedWarehouseIds -> IApplicationAuthorizationService genişletmesi (geriye dönük uyumlu)"
    - "UsersView Slide-Over içinde gruplu Görsel Yetki Matrisi (Finans, Satış/POS, Stok/Depo, Servis, Sistem) + 'Başka Kullanıcıdan Yetki Kopyala' komutu"
    - "Login MustChangePassword akışının yeni komut servisiyle birleştirilmesi"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0, mevcut 34+ ApplicationPermission çağrısında 0 kırık + VS derleme"

PAKET_U3:
  ad: "Aktif Oturumlar (Force Logout) + Kullanıcı 360 Zaman Çizelgesi + Avatar + Web API Sertleştirme"
  kapsam:
    - "UserSessions kayıt/izleme + 'Tüm Oturumları Sonlandır' (SecurityStamp döndürme) + JWT middleware SecurityStamp/IsActive doğrulaması"
    - "UsersView 360: kullanıcı bazlı ActivityLog zaman çizelgesi, kilit açma (Unlock) butonu, LogoUploadControl ile 36x36 Avatar/Monogram"
    - "API AuthController & UsersController sertleştirme: DB lockout, MustChangePassword, şeffaf BCrypt rehash, UserPasswordPolicy zorunluluğu, pageSize<=100, non-admin için minimal /api/users/technicians DTO"
    - "Güvenlik & Yetki Denetim Raporu CSV/PDF dışa aktarım"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0 + VS derleme"
```
