# KamatekCRM — Akıllı Saha & Rota Otopilotu (RP1) Gate 1 Salt-Okunur İnceleme

> **Tarih:** 2026-12-21  
> **Durum:** Gate 1 Salt-Okunur Envanter Tamamlandı (0 kod değişikliği, 0 `dotnet build/test/run`)  
> **Statik Kapı (`kamatek-guard.ps1`):** `SUMMARY: CRIT=0 | WARN=67 | IGNORED=3` — `RoutePlanning*` veya `FieldJobList*` için `G08` / `G14` / `G16` uyarısı **0** adet.

---

## 1. Disk Envanteri & Mevcut Rota Altyapısı

| Dosya / Model | Durum | Gerçek Alanlar / Metotlar | Eksikler & Teknik Borç | Kanıt `file:line` |
| --- | --- | --- | --- | --- |
| `RoutePlanningViewModel.cs` | `[YARIM]` | `RoutePoints`, `AvailableJobs`, `Technicians`, `OptimizeRoute()`, `SaveRoute()`, `ClearRoute()`, `MarkVisited()`, `HaversineDistance()`, `GenerateMapHtml()` (Leaflet 1.9.4, Eskişehir merkez `39.7766, 30.5206`) | **Ham senkron `AppDbContext _context`** kullanıyor (`IDbContextFactory` yok). `SaveRoute()` sil-ekle yapıyor, `ActivityLog` ve `WorkstationDataChangeNotifier` yayını yok. `OptimizeRoute()` yalnızca Nearest-Neighbor+öncelik yapıyor; 2-Opt, Stop 0 (merkez), vardiya kapasitesi, çoklu-teknisyen dengeleme ve WhatsApp brifingi yok. | `KamatekCRM/ViewModels/RoutePlanningViewModel.cs:25,128,158,221,337,423,456,531,547` |
| `RoutePlanningViewModel.PickList.cs` | `[VAR]` | W09 köprüsü mevcut: `LoadPickListWarehousesAsync()`, `CalculateMorningPickListAsync()`, `TransferPickListToVehicleAsync()`, `ExportPickListPdfAsync()`. `IDbContextFactory<AppDbContext>` + `AsNoTracking()` kullanıyor. | Teknisyenin varsayılan araç deposu bağı (`Warehouse.AssignedUserId` veya `User.DefaultVehicleWarehouseId`) olmadığı için ilk `WarehouseType.Vehicle` kaydını seçiyor. | `KamatekCRM/ViewModels/RoutePlanningViewModel.PickList.cs:20,45,68,78` |
| `RoutePlanningView.xaml` | `[YARIM]` | Sol panel (380px): Teknisyen/Tarih, istatistikler, aksiyonlar, `Sabah Çıkış` Pick-List sekmesi. Sağ panel: `WebView2` (`MapWebView`). | Çoklu-teknisyen panosu, "Kim En Yakın?" acil ekleme, tek tık WhatsApp / Grup brifing butonları ve adres->koordinat çözümleme arayüzü yok. | `KamatekCRM/Views/RoutePlanningView.xaml:56,256,307` |
| `FieldJobListViewModel.cs` & `.xaml` | `[VAR]` | `IDbContextFactory<AppDbContext>`, kategori filtre toggle'ları, tarih aralığı, `OpenMap()` (`https://www.google.com/maps/search/?api=1&query=...`), `ShowFieldPhotos()`, `CompleteFieldJob()`. | Tek tıkla rota otopilotuna gönderme ve koordinat durumu göstergesi yok. `OpenMap` mevcut Google Maps fallback URL desenini zaten kullanıyor. | `KamatekCRM/ViewModels/FieldJobListViewModel.cs:26,104,211,222` |
| `RoutePoint` & `TechnicianLocation` | `[VAR]` | `RoutePoints` tablosu ve `TechnicianLocations` tablosu DB'de mevcut. `RoutePoint`: `UserId`, `ServiceJobId`, `CustomerId`, `Latitude`, `Longitude`, `Address`, `OrderIndex`, `EstimatedArrival`, `ActualArrival`, `IsVisited`, `Date`. | `RoutePoint` üzerinde kilitli/sabitlenmiş durak (`IsLocked`), tahmini sürüş km/dk (`EstimatedTravelKm`, `EstimatedTravelMinutes`), kaynak (`DispatchSource`) alanları yok. | `KamatekCrm.Shared/Models/TechnicianLocation.cs:9,36` |
| `Customer.cs` | `[YARIM]` | `FullName`, `PhoneNumber`, `City`, `District`, `Neighborhood`, `Street`, `BuildingNo`, `ApartmentNo`, `Latitude` (`double?`), `Longitude` (`double?`). | `LocationUrl` / `MapsUrl` ve `GeocodedAtUtc` (`DateTime?`) **YOK** (repo-wide `KamatekCrm.Shared/Models` taraması: 0 eşleşme). | `KamatekCrm.Shared/Models/Customer.cs:14-43` |
| `ServiceJob.cs` | `[YARIM]` | `CustomerId`, `AssignedUserId`, `AssignedTechnician`, `WorkOrderType` (`Repair/Installation/Maintenance/Inspection/Replacement/Discovery`), `JobCategory`, `ServiceJobType` (`Fault/Project`), `JobStatus` (`0..14`), `Priority` (`Low/Normal/Medium/High/Urgent/Critical`), `ScheduledDate`, `SlaDeadline`, `EstimatedDuration`, `GpsLocation` (`string?`), `IsOffSite`, `ServiceJobItems`. | Sayısal `Latitude`, `Longitude`, `LocationUrl`, `GeocodedAtUtc` ve `IsRouteLocked` alanları **YOK** (yalnızca `GpsLocation` metin alanı var). | `KamatekCrm.Shared/Models/ServiceJob.cs:13-155,182` |
| `User.cs` (Teknisyen) | `[VAR]` | `IsTechnician`, `IsOnDuty`, `TotalJobsCompleted`, `Phone`, `VehiclePlate`, `ServiceArea`, `ExpertiseAreas`, `[NotMapped] CurrentLatitude`, `CurrentLongitude`, `LocationUpdatedAt`, `IsAvailable`. | Araç deposu FK'sı (`VehicleWarehouseId`) ve günlük vardiya limiti (`MaxDailyJobs`/`ShiftMinutes`) yok. | `KamatekCrm.Shared/Models/User.cs:66-135` |
| `Warehouse` (`InventoryModels.cs`) | `[YARIM]` | `Name`, `Type` (`WarehouseType.Vehicle` mevcut), `IsActive`, `IsQuarantine`. | Teknisyen bağı (`AssignedUserId`) **YOK**. | `KamatekCrm.Shared/Models/ERP/InventoryModels.cs:87-94` |
| `CompanyBrandProfile.cs` & `AppSettings.cs` | `[YARIM]` | `Address = "Kurtuluş, Ziya Paşa Cd. 72/A Odunpazarı / Eskişehir"`, `Phone`. | `OfficeLatitude`, `OfficeLongitude`, `OfficeMapsUrl` **YOK** (0 eşleşme). Stop 0 için şimdilik sabit Eskişehir fallback `39.7766, 30.5206` kullanılıyor. | `KamatekCrm.Shared/Models/CompanyBrandProfile.cs:20-21`; `RoutePlanningViewModel.cs:571` |
| `QuickMessageTemplateService.cs` | `[VAR]` | `IQuickMessageTemplateService`, `NormalizeTrPhoneForWhatsApp()` (`905XXXXXXXXX`), `BuildWhatsAppUrl(phone, message)` (`https://wa.me/...`). | `wa.me` karakter sınırı (`ShellExecute` ~2000–4000 karakter) koruması, otomatik kompakt mod ve pano (clipboard) fallback yardımcısı yok. | `KamatekCRM/Services/Messaging/QuickMessageTemplateService.cs:34,111,125` |
| `LocationController.cs` (API) | `[VAR]` | `GET api/location/history/{userId}` (Haversine), `GET api/location/nearest` ("Kim En Yakın?"), `POST/GET/DELETE api/location/route-plan`. | Masaüstü WPF tarafından doğrudan tüketilmiyor; Haversine helper'ı `RoutePlanningViewModel` ve `LocationController` içinde iki kez kopyalanmış. | `KamatekCrm.API/Controllers/LocationController.cs:118,162,199,215,334` |
| `IFieldLogisticsService` & `FieldLogisticsService` | `[VAR]` | `BuildDailyPickListAsync()`, `TransferPickListToVehicleAsync()` (`IDbContextFactory` + `IWorkstationDataChangeNotifier`). | RP1 sabah brifinginde "Gerekli Malzemeler" listesini üretmek için doğrudan yeniden kullanılabilir. | `KamatekCrm.Application/Interfaces/IFieldLogisticsService.cs:54`; `KamatekCrm.Infrastructure/Services/FieldLogisticsService.cs:17` |
| `IPersonalDataProtectionService` | `[VAR]` | `CanView(PersonalDataKind)`, `Protect(value, kind)` — yetkisiz kullanıcıda telefon/adres maskeleme. | WhatsApp brifingi üretilirken telefon/adres erişim kontrolü bu servis üzerinden geçirilmelidir. | `KamatekCrm.Application/Services/PersonalDataProtectionService.cs:6-34` |
| **Repo-wide Geocoding / Maps Link Tarama** | `[YOK]` | **0 eşleşme:** `Nominatim`, `Geocode`, `maps.app.goo.gl`, `goo.gl/maps`, `DailyRoute`, `TechnicianRoute`. | Sıfır maliyetli link çözücü, Nominatim önbellekli geocoder ve SSRF koruması sıfırdan (temiz servis olarak) yazılacak. | Repo-wide `Select-String` (`*.cs`, `*.xaml`, Migrations hariç): `0 hit` |

---

## 2. Minimal İdempotent PostgreSQL DDL Taslağı

Mevcut `RoutePoints`, `TechnicianLocations`, `Customers.Latitude/Longitude`, `ServiceJobs.GpsLocation`, `Users.Phone/VehiclePlate/ServiceArea/ExpertiseAreas` alanlarına **dokunulmaz**. Yalnızca diskte gerçekten eksik olan sütunlar eklenir:

```sql
-- 1. Customers: Google Maps link + geocoding önbellek zaman damgası
ALTER TABLE "Customers"
    ADD COLUMN IF NOT EXISTS "LocationUrl" varchar(500) NULL,
    ADD COLUMN IF NOT EXISTS "GeocodedAtUtc" timestamptz NULL;

-- 2. ServiceJobs: İş bazlı koordinat override, kilitli rota & konum URL
ALTER TABLE "ServiceJobs"
    ADD COLUMN IF NOT EXISTS "Latitude" double precision NULL,
    ADD COLUMN IF NOT EXISTS "Longitude" double precision NULL,
    ADD COLUMN IF NOT EXISTS "LocationUrl" varchar(500) NULL,
    ADD COLUMN IF NOT EXISTS "GeocodedAtUtc" timestamptz NULL,
    ADD COLUMN IF NOT EXISTS "IsRouteLocked" boolean NOT NULL DEFAULT false;

-- 3. RoutePoints: Kilitli durak ve tahmini mesafe/süre izleme
ALTER TABLE "RoutePoints"
    ADD COLUMN IF NOT EXISTS "IsLocked" boolean NOT NULL DEFAULT false,
    ADD COLUMN IF NOT EXISTS "EstimatedTravelKm" double precision NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS "EstimatedTravelMinutes" integer NOT NULL DEFAULT 0;

-- 4. Users: Varsayılan araç deposu ve günlük vardiya limiti (opsiyonel FK)
ALTER TABLE "Users"
    ADD COLUMN IF NOT EXISTS "VehicleWarehouseId" integer NULL,
    ADD COLUMN IF NOT EXISTS "ShiftMinutesCap" integer NOT NULL DEFAULT 480;

-- 5. Kısmi performans indeksleri (günlük rota ve aktif iş sorguları)
CREATE INDEX IF NOT EXISTS "IX_RoutePoints_User_Date_Order"
    ON "RoutePoints" ("UserId", "Date", "OrderIndex");

CREATE INDEX IF NOT EXISTS "IX_ServiceJobs_ScheduledDate_Active"
    ON "ServiceJobs" ("ScheduledDate", "AssignedUserId")
    WHERE "IsDeleted" = false;
```

> **Not:** `CompanyBrandProfile` JSON dosyasında tutulduğu için `OfficeLatitude`, `OfficeLongitude` ve `OfficeMapsUrl` alanları DDL gerektirmez; `CompanyBrandProfile` sınıfına nullable property olarak eklenir.

---

## 3. Akıllı Optimizasyon, Konum Çözücü & WhatsApp Brifing Mimarisi

### 3.1 Sıfır Maliyetli Konum Çözücü (`ILocationResolverService`)
1. **Google Maps Link Parser (0 ağ isteği önce):**
   - `@lat,lng`, `q=lat,lng`, `!3d<lat>!4d<lng>`, `destination=lat,lng` desenleri regex ile çıkarılır ve Türkiye sınırları (`35.5 <= lat <= 42.5`, `25.5 <= lng <= 45.0`) + `(0,0)` koruması uygulanır.
2. **SSRF-Güvenli Kısaltılmış Link Çözümleyici (`maps.app.goo.gl` / `goo.gl/maps`):**
   - Yalnızca `https://` ve **host allowlist**: `maps.app.goo.gl`, `goo.gl` (`/maps` prefix), `www.google.com` (`/maps` prefix), `maps.google.com`.
   - `AllowAutoRedirect = false`, maksimum 3 hop, her hop'ta host allowlist + IP private-range (`127/8`, `10/8`, `169.254/16`, `172.16/12`, `192.168/16`) reddi, 4 sn timeout.
3. **Rate-Limited OpenStreetMap Nominatim Geocoder:**
   - Önbellek öncelikli: `GeocodedAtUtc != null` olan kayıt asla tekrar sorgulanmaz.
   - `SemaphoreSlim(1,1)` ile **≥1100 ms** minimum aralık, özel `User-Agent: KamatekCRM-Desktop/1.0`.
   - Koordinat yoksa veya offline ise anında fallback URL: `https://www.google.com/maps/search/?api=1&query=<EncodedAddress>`.

### 3.2 Saf C# Optimizasyon & Çoklu-Teknisyen Otopilot (`ISmartRouteDispatchService`)
- **Tek Haversine Kaynağı:** `GeoDistanceCalculator.HaversineKm()` (`KamatekCrm.Shared` veya `Application`) — yol faktörü `1.28`, şehir içi ortalama `30 km/s`.
- **Servis Süre Varsayılanları (`ServiceJob.EstimatedDuration` boşsa):**
  - `Discovery` (Keşif): 30 dk | `Repair` (Arıza/Tamir): 45 dk | `Maintenance` (Bakım): 40 dk | `Installation` (Montaj): 120 dk | `Inspection`: 30 dk.
- **Sert Kısıtlar:**
  1. `Stop 0` = Şirket Merkezi (`OfficeLatitude/Longitude`, fallback `39.7766, 30.5206`).
  2. `IsRouteLocked == true` veya `IsVisited == true` durakların sırası ve teknisyeni korunur.
  3. `Critical` / `Urgent` SLA işleri ve sabit randevu saati olanlar önce yerleştirilir.
- **Rota Kısaltma:** Nearest-Neighbor başlangıç turu → aynı öncelik/zaman penceresi blokları içinde **2-Opt** yerel iyileştirme.
- **Çoklu-Teknisyen Kümeleme & "Kim En Yakın?":**
  - Bölge/ilçe + koordinat yakınlığına göre gruplama (iki teknisyenin aynı mahalleye çapraz girmesini önler), `ExpertiseAreas` eşleşme bonusu, `ShiftMinutesCap` (varsayılan 480 dk) aşım uyarısı.
  - Gün ortası acil iş geldiğinde `SuggestNearestTechnicianAsync(lat, lng, date)` önce son 30 dk `TechnicianLocations` GPS kaydına, yoksa teknisyenin güncel rotasındaki en yakın aktif durağa göre sıralı öneri döner.
- **Veri Bütünlüğü & LAN Sync:**
  - `IDbContextFactory<AppDbContext>` + `AsNoTracking()` okuma, tek transaction yazma, `DateTime.UtcNow` (UI'da `.ToLocalTime()`), `ActivityLog` ve `WorkstationDataChangeNotifier.Notify("ServiceJobs", "Routes")`, `0 ShowDialog` (`G08=0`).

### 3.3 Tek Tık WhatsApp Brifing Motoru (`IRouteBriefingBuilder`)
- Mevcut `IQuickMessageTemplateService.NormalizeTrPhoneForWhatsApp()` ve `BuildWhatsAppUrl()` yeniden kullanılır.
- **`wa.me` Uzunluk Kalkanı:** Windows `ShellExecute` güvenliği için **2000 karakter** eşiği.
  - ≤2000 karakter: doğrudan `wa.me/<phone>?text=...` açılır.
  - >2000 karakter (10+ durak): **otomatik kompakt mod** denenir; hâlâ >2000 ise **tam metin panoya (clipboard) kopyalanır**, `wa.me/<phone>` boş açılır ve kullanıcıya Toast bildirimi verilir.
- **Teknisyen Mesaj Yapısı (Türkçe):**
  - Başlık: Tarih, Teknisyen, Durak sayısı, Toplam tahmini km & süre.
  - **Tek tık çoklu-durak Google Maps URL:** `https://www.google.com/maps/dir/Start/Stop1/Stop2/...` (Google Maps URL limiti gereği en fazla 9 ara durak + parçalı link uyarısı).
  - Numaralı duraklar (`1..N`): `[TÜR / ACİL] #JobNo — Müşteri`, `Saat/Randevu`, `İş Detayı`, `Müşteri Tel`, `Gerekli Malzemeler` (`IFieldLogisticsService` köprüsü), durak başı **1-tık navigasyon linki**.
- **Ekip Grup Modu:** Tüm teknisyenlerin sabah özetini tek metinde üretir, panoya kopyalar ve WhatsApp Web/Desktop paylaşımını açar.
- **KVKK:** `IPersonalDataProtectionService.CanView(PersonalDataKind.Phone/Address)` kontrolü uygulanır.

---

## 4. Cerrahi 2 Kapılı Uygulama Planı (`RP1A` → VS Build → `RP1B`)

```yaml
plan:
  id: RP1-smart-route-autopilot
  strategy: 2-gate-surgical
  build_rule: NO dotnet build/test/run — Visual Studio build only
  gates:
    - gate: RP1A
      title: Backend, Minimal DDL, Location Resolver, Optimizer & WhatsApp Builder
      deliverables:
        - idempotent PostgreSQL migration SQL (Customers, ServiceJobs, RoutePoints, Users columns + partial indexes)
        - CompanyBrandProfile: OfficeLatitude, OfficeLongitude, OfficeMapsUrl
        - GeoDistanceCalculator (shared single-source Haversine * 1.28 road factor)
        - ILocationResolverService / LocationResolverService (Maps link regex + SSRF-safe redirect + rate-limited Nominatim >=1100ms + fallback URL)
        - ISmartRouteDispatchService / SmartRouteDispatchService (Stop 0, Nearest-Neighbor + 2-Opt, locked/SLA/time-window constraints, multi-tech clustering, ShiftMinutesCap, SuggestNearestTechnicianAsync, IDbContextFactory + ActivityLog + WorkstationDataChangedEvent)
        - RouteBriefingBuilder reusing IQuickMessageTemplateService + IFieldLogisticsService + IPersonalDataProtectionService (2000-char wa.me shield + clipboard fallback + multi-stop Google Maps URL)
        - Refactor RoutePlanningViewModel from raw sync _context to IDbContextFactory / ISmartRouteDispatchService async calls
      verify_gate:
        - kamatek-guard.ps1 exit 0 (G08=0, G14=0, G16=0 on touched files)
        - Visual Studio build clean (0 errors)
    - gate: RP1B
      title: Akıllı Rota Stüdyosu, Çoklu-Teknisyen Panosu & Tek Tık WhatsApp UI
      deliverables:
        - RoutePlanningView.xaml: multi-technician dispatch board, shift capacity badge, lock/pin stop toggle, "Kim En Yakın?" emergency insert drawer/panel (0 ShowDialog)
        - Location link paste / auto-geocode action with status badge (Coordinates OK / Fallback URL)
        - One-click WhatsApp Technician Briefing & Team Group Share buttons with clipboard fallback toast
        - Link FieldJobListViewModel -> "Rotaya Gönder" bridge
        - 3-theme parity (DynamicResource) & 1366x768 @ 125% DPI layout verification
      verify_gate:
        - kamatek-guard.ps1 exit 0
        - Visual Studio build clean + smoke test (single tech, 12-stop compact WhatsApp fallback, locked stop, offline fallback URL)
```
