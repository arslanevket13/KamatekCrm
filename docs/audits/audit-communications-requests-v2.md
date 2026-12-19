# İletişim & Talepler — Akıllı Talep Komuta Merkezi 360 Denetim Raporu (`audit-communications-requests-v2`)

> **Mod:** SALT OKUNUR (Gate 1) | **Tarih:** 2026-12-16 | **Doğrulama:** `%100 [VERIFIED]` (disk + `Select-String` + dar `<=60` satır okuma + `kamatek-guard.ps1`)

---

## 1. Disk Envanteri ve Doğrulanmış Bulgular

### 1.1 Gerçek Disk Envanteri (`[VAR] / [YARIM] / [KOPUK] / [YOK]`)

| Bileşen | Durum | Diskteki Konum & Kanıt |
|---|---|---|
| Ana Görünüm & ViewModel | `[YARIM]` | `KamatekCRM/Views/CustomerInteractionsView.xaml` (1653 satır), `CustomerInteractionsViewModel.cs` (2504 satır monolith!) + `.Omnichannel.cs` (220) + `.SavedViews.cs` (191). |
| Hızlı Ekleme Penceresi | `[YARIM]` | `QuickInteractionAddView.xaml` (146) + `QuickInteractionAddWindow.xaml` (151) + `QuickInteractionAddViewModel.cs` (461); `DateTime.Now` kullanır, ayrı pencere parçalanması yaratır. |
| Domain Modelleri | `[YARIM]` | `KamatekCrm.Shared/Models/CustomerInteraction.cs` (149 satır: `CallerPhone`, `Channel`, `RequestType`, `Priority`, `Status`, `BallInCourt`, `EntriesJson`, `ChecklistJson`, `RelatedEntity*` var) + `CustomerInteractionHistory.cs` (47); **SlaDueAtUtc**, **ConvertedEntityType/Id** (tutarlı) ve **Attachment** tablosu **YOK**. |
| Read / Command Servisleri | `[YARIM]` | `CustomerInteractionReadService.cs` (785 satır, `AsNoTracking` + sayfalı + `LookupCallerContextAsync` var); `CustomerInteractionCommandService.cs` (711 satır: taslak için `ActivityLogs` tablosunu siliyor, dönüşümlerde RBAC ve mükerrer dönüşüm kilidi yok!). |
| ERP Dönüşüm Köprüleri | `[KOPUK]` | `ConvertToQuote`, `ConvertToServiceJobAsync`, `ConvertToFaultTicketAsync` var ancak: (1) `AppDbContext` VM içinde doğrudan açılıyor, (2) `FaultTicketWindow.ShowDialog()` (`G08`), (3) **Lead -> Müşteri Kartı** ve **Proje vs Malzeme Teklifi** ayrımı / mükerrer dönüşüm kilidi **YOK**. |
| Ajanda & Dashboard Bağlantısı | `[YARIM]` | `ManagerAgendaViewModel` `CustomerInteractionChangedEvent` dinliyor; ancak Dashboard/Ajanda'dan tek tıkla belirli talep satırına deep-link (`FocusInteraction(id)`) ve atanmamış talep nabzı eksik. |
| Ekler (Attachments) | `[YOK]` | Talebe sürükle-bırak dosya/fotoğraf ekleme (`CustomerInteractionAttachments`) **YOK**. |
| Web API & İdempotent DDL | `[YOK]` | `KamatekCrm.API/Controllers/` altında `InteractionsController` **YOK**; `DatabaseInitializationService.cs` içinde `CustomerInteractions` genişletme DDL'i **YOK**. |

### 1.2 Doğrulanmış P0/P1 Bulgular Tablosu (`%100 [VERIFIED]`)

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt `[VERIFIED]` |
|---|---|---|---|---|
| **P0** | `KamatekCrm.Infrastructure/Services/CustomerInteractionCommandService.cs:413-435` | `SaveDraftAsync`/`ClearDraftAsync` taslak saklamak için append-only `ActivityLogs` tablosuna yazıp `context.ActivityLogs.Remove(log)` ile fiziksel silme yapıyor. | Denetim izi (audit trail) bütünlüğünün ve değişmezlik kuralının ihlali. | `:431 context.ActivityLogs.Remove(log);` doğrudan `ActivityLogs` satırını siliyor. |
| **P0** | `KamatekCrm.Infrastructure/Services/CustomerInteractionCommandService.cs:339-381,437-450` | `ConvertToQuoteAsync`, `ConvertToServiceJobAsync`, `AddThreadEntryAsync` ve `DeleteChecklistItemAsync` metotlarında RBAC (`_authorization.Authorize`) ve mükerrer dönüşüm kilidi yok. | Yetkisiz kullanıcıların kayıt dönüştürmesi / mevcut `RelatedEntityId` bağlantısının sessizce ezilmesi (çift iş emri / çift teklif). | `:349-355` ve `:371-377` mevcut `RelatedEntityId` kontrolü yapmadan üzerine yazıyor; `_authorization.Authorize` çağrısı yok. |
| **P0** | `KamatekCRM/ViewModels/CustomerInteractionsViewModel.cs:2349-2351,2449` | `ConvertToServiceJobAsync` VM içinde doğrudan `AppDbContext` çözümlüyor; `ConvertToFaultTicketAsync` modal `window.ShowDialog()` (`G08 WARN`) açıyor ve oluşan kaydın `RelatedEntityId`'sini geri yazmıyor. | Katman ihlali, `G08` modal kilitlenmesi, talep ile oluşan tamir/iş emri arasında kopuk iz. | `:2350 var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();` ve `:2449 if (window.ShowDialog() == true)` (`kamatek-guard.ps1 G08` doğruladı). |
| **P1** | `KamatekCRM/ViewModels/CustomerInteractionsViewModel.cs` (2504 satır) & `CustomerInteractionsView.xaml` (1653 satır) | Monolitik VM/View yapısı; yerel `DateTime.Now` kullanımı (`:2032, :2183`, `QuickInteractionAddViewModel:135, :321`); dosya eki (attachment) ve Lead->Müşteri tek tık dönüşümü yok. | Bakım zorluğu, saat dilimi kayması (UTC yerine yerel saat), saha fotoğrafı/PDF eklenememesi. | Dosya satır sayıları ve `Select-String` `DateTime.Now` eşleşmeleri doğrulandı. |
| **P1** | `KamatekCrm.API/Controllers/` & `DatabaseInitializationService.cs` | İletişim & Talepler için Web API denetleyicisi (`InteractionsController`) ve idempotent PostgreSQL şema genişletmesi yok. | Mobil/Web istemcilerden talep oluşturma ve takip yapılamıyor. | `Controllers/` listesinde `Interaction*` yok; `DatabaseInitializationService.cs` içinde `CustomerInteraction` eşleşmesi 0. |

### 1.3 Elenen Yanlış Pozitifler (False Positives Dropped)

- **Ana kuyrukta sınırsız `ToListAsync()` — ELENDİ:** `CustomerInteractionReadService.cs:68,124` zaten `AsNoTracking()` ve `.Take(filter.PageSize)` kullanıyor.
- **Hardcoded `#hex` veya 3 tema uyumsuzluğu — ELENDİ:** `kamatek-guard.ps1` `G01 CRIT=0`, `G04 CRIT=0`, `G11 WARN=0` doğruladı.
- **Arayan telefon tanıma (`CallerContext`) eksikliği — ELENDİ:** `CustomerInteractionReadService.LookupCallerContextAsync` zaten çalışıyor ve aktif iş/teklif sayılarını dönüyor.
- **`ManagerAgenda` entegrasyonu tamamen kopuk — ELENDİ:** `ManagerAgendaViewModel.cs:323` zaten `CustomerInteractionChangedEvent` abonesi.

---

## 2. Hedef Mimari: Akıllı Talep Komuta Merkezi 360

### 2.1 Çift Modlu Tek Ekran Çalışma Alanı (`0 ShowDialog` / Popupsuz)
- **Sol Akıllı Kuyruk (Sunucu Taraflı `Take <= 50`):**
  - Akıllı öncelik skoru: `SLA Gecikmiş > Kritik/Acil > Bugün Vadeli > Atanmamış > Normal`.
  - Tek bakışta aciliyet şeridi, geri sayım rozeti (`SlaDueAtUtc`), sorumlu/atanmamış rozeti, kanal/talep türü çipleri, anlık kuyruk filtreleri (`Tümü | Geciken | Bugün | Atanmamış | Bana Atanan | Tamamlanan`).
- **Sağ Geniş Stüdyo (Çift Modlu):**
  - **Varsayılan Mod — Akıllı Yeni Talep Stüdyosu:** Canlı telefon/ad arayan tanıma (`LookupCallerContextAsync` ile Müşteri 360 mini özeti veya hızlı Aday/Lead kaydı), tıklanabilir Kanal/Tür/Aciliyet çipleri, tek tık hızlı arıza/teklif şablonları, tek tık geri arama ön ayarları (`+1 Saat`, `Bugün 17:00`, `Yarın 10:00`, `+3 Gün`), sürükle-bırak dosya ekleri, `Ctrl+Enter` ile kayıt.
  - **Seçili Talep Modu — Talep 360 Süreç Yönetimi:** Herhangi bir kuyruk satırına tıklandığında anında geçiş; aşama hattı (`Yeni -> İşlemde -> Müşteri Bekleniyor -> Yönetici Onayı -> Tamamlandı`), kronolojik çağrı/WhatsApp/not zaman çizelgesi, sorumlu atama, geri arama erteleme (snooze), ekler ve dönüştürülen ERP kayıt linkleri.

### 2.2 Tek Tık ERP Dönüşüm Köprüleri (Sıfır Yeniden Yazım + Mükerrer Koruması)
- Seçili talepten tek tıkla (müşteri/iletişim/notlar ön-doldurularak):
  1. **Tamir Kaydı / Arıza (`Repair`)** — `0 ShowDialog` (sekme/drawer üzerinden)
  2. **Malzeme Fiyat Teklifi (`StandardQuote`)**
  3. **Proje & Fiyat Teklifi (`ProjectQuote`)**
  4. **Müşteri Kartı (`Lead -> Customer`)** — kayıtsız arayanı tek tıkla müşteriye çevirir ve talebe bağlar.
- **Mükerrer Dönüşüm Kilidi:** `ConvertedEntityType` / `ConvertedEntityId` doluysa ikinci dönüşümü uyarıyla durdurur ve doğrudan mevcut kayda deep-link açar.

### 2.3 Sıfır Kayıp SLA, Ajanda, Taslak Temizliği & Web API
- `SaveDraftAsync`/`ClearDraftAsync` `ActivityLogs` tablosundan tamamen çıkarılır (`IDraftStorageService` yerel taslak deposuna taşınır -> `ActivityLogs` %100 append-only kalır).
- `ManagerAgenda` & `Dashboard` üzerinde canlı geciken/bugün/atanmamış talep nabzı + tek tıkla ilgili talep satırına deep-link (`FocusInteraction(id)`).
- Yeni `KamatekCrm.API/Controllers/InteractionsController.cs`: `[Authorize]`, RBAC (`ViewCustomerContactData` / `ManageServiceJobs`), `pageSize <= 100`, `AsNoTracking`, DTO tabanlı (0 overposting).

### 2.4 Minimal İdempotent PostgreSQL DDL (`DatabaseInitializationService.cs`)
Mevcut `CustomerInteractions` tablosu korunarak yalnızca eksik kolonlar, ek tablo ve indeksler eklenir:
```sql
ALTER TABLE "CustomerInteractions"
  ADD COLUMN IF NOT EXISTS "SlaDueAtUtc" timestamptz NULL,
  ADD COLUMN IF NOT EXISTS "ConvertedEntityType" varchar(48) NULL,
  ADD COLUMN IF NOT EXISTS "ConvertedEntityId" integer NULL,
  ADD COLUMN IF NOT EXISTS "ConvertedEntityNumber" varchar(80) NULL,
  ADD COLUMN IF NOT EXISTS "IsArchived" boolean NOT NULL DEFAULT false;

CREATE INDEX IF NOT EXISTS "IX_CustomerInteractions_Queue_Priority"
  ON "CustomerInteractions" ("IsActive", "IsArchived", "Status", "Priority", "SlaDueAtUtc");

CREATE INDEX IF NOT EXISTS "IX_CustomerInteractions_Assigned_Status"
  ON "CustomerInteractions" ("AssignedToUserId", "Status", "FollowUpDate");

CREATE TABLE IF NOT EXISTS "CustomerInteractionAttachments" (
  "Id" bigserial PRIMARY KEY,
  "InteractionId" integer NOT NULL REFERENCES "CustomerInteractions"("Id") ON DELETE CASCADE,
  "FileName" varchar(260) NOT NULL,
  "RelativePath" varchar(500) NOT NULL,
  "MimeType" varchar(100) NOT NULL DEFAULT 'application/octet-stream',
  "SizeBytes" bigint NOT NULL DEFAULT 0,
  "Sha256" varchar(64) NOT NULL DEFAULT '',
  "UploadedBy" varchar(128) NOT NULL DEFAULT '',
  "UploadedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
  "IsDeleted" boolean NOT NULL DEFAULT false
);
CREATE INDEX IF NOT EXISTS "IX_CustomerInteractionAttachments_InteractionId"
  ON "CustomerInteractionAttachments" ("InteractionId") WHERE "IsDeleted" = false;
```

---

## 3. Üç Cerrahi Uygulama Paketi (YAML)

```yaml
PAKET_C1:
  ad: "P0 Güvenlik & Audit Onarımı + İdempotent DDL + Akıllı Öncelik Kuyruğu & Çift Modlu Stüdyo"
  kapsam:
    - "CustomerInteraction.cs + yeni CustomerInteractionAttachment modeli + AppDbContext DbSet (0 mevcut DbSet silinmez) + DatabaseInitializationService idempotent DDL"
    - "CustomerInteractionCommandService.cs: ActivityLogs.Remove taslak ihlalinin kaldırılması (IDraftStorageService), tüm mutasyonlara RBAC + mükerrer dönüşüm kilidi, DateTime.UtcNow temizliği"
    - "CustomerInteractionReadService.cs: sunucu taraflı Akıllı Öncelik Skoru kuyruğu (SLA geciken > kritik > bugün > atanmamış > normal, Take<=50)"
    - "CustomerInteractionsViewModel.CommandCenter.cs (partial) + CustomerInteractionsView.xaml evrimi: VM'deki direkt AppDbContext & ShowDialog kaldırılır (G08=0); sol Akıllı Kuyruk + sağ varsayılan Akıllı Yeni Talep Stüdyosu (canlı arayan tanıma, Kanal/Tür/Aciliyet çipleri, hızlı şablonlar, +1s/17:00/Yarın 10:00/+3g geri arama ön ayarları, Ctrl+Enter), 3 tema G04=0, explicit Foreground, 1366x768 @ 125%"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0, CustomerInteractionsViewModel G08=0 + VS derleme"

PAKET_C2:
  ad: "Talep 360 Süreç Yönetimi + Sürükle-Bırak Ekler + Tek Tık ERP Dönüşüm Köprüleri"
  kapsam:
    - "CustomerInteractionCommandService & ReadService: CustomerInteractionAttachments yükleme/listeleme/soft-delete (%ProgramData%\\KamatekCRM\\Media\\Interactions\\, SHA-256) + Lead->Customer dönüşümü"
    - "CustomerInteractionsViewModel.Conversions.cs (partial): Tamir Kaydı, Malzeme Teklifi, Proje Teklifi ve Lead->Müşteri Kartı tek tık dönüşümleri (sıfır yeniden yazım, mükerrer dönüşüm kilidi, ConvertedEntityType/Id deep-link)"
    - "CustomerInteractionsView.xaml: Seçili talep 360 görünümünde aşama hattı, kronolojik çağrı/WhatsApp/not zaman çizelgesi, sorumlu atama, geri arama erteleme, sürükle-bırak ek listesi ve dönüşüm kartları"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0, 0 ShowDialog + VS derleme"

PAKET_C3:
  ad: "Ajanda/Dashboard Canlı Nabız & Deep-Link + Talep PDF/CSV + Web API Sertleştirme + Kısayollar"
  kapsam:
    - "ManagerAgendaViewModel & DashboardViewModel: canlı geciken/bugün/atanmamış talep nabzı + tek tık FocusInteraction(id) deep-link"
    - "PdfService.InteractionSummary.cs (partial) + InteractionCsvExporter.cs (UTF-8 BOM, ;, formül koruması)"
    - "KamatekCrm.API/Controllers/InteractionsController.cs: [Authorize], RBAC, pageSize<=100, AsNoTracking, 0 overposting"
    - "Klavye kısayolları: Ctrl+N (Yeni Talep Stüdyosu), Ctrl+F (Kuyruk Arama), Ctrl+Enter (Kaydet)"
  dogrulama: "kamatek-guard.ps1 CRIT=0, G04=0 + VS derleme"
```
