# KamatekCRM — 10 Modüller Arası Akıllı İş Akışı Köprüsü Denetim Raporu (`v1`)

> **Kapsam:** Gate 1 Salt-Okunur Disk Taraması (`W01..W10`) — kod değişikliği yok, `dotnet build/test/run` yok.  
> **Kanıt Standardı:** Her mevcut kanca `<=60` satır dar `read_file` / `Select-String` ile doğrulanmıştır (`[VERIFIED]`); her `[YOK]` iddiası repo genelinde `Select-String` (0 hit) ile teyit edilmiştir.  
> **Tarih:** 2026-12-21 | **Hedef:** Yarım/uyuyan altyapıyı yeniden yazmadan (`NO duplication`) 3 cerrahi uygulama paketine (`WF1`, `WF2`, `WF3`) bölmek.

---

## 1. 10 Akış Köprüsü Disk Durum Matrisi

| Kod | Akış | Mevcut Altyapı | Bulunan Gerçek Dosyalar & Yarım/Ölü Kod (`[VERIFIED]`) | Gerekli Minimal DDL (varsa) | Günlük İş Etkisi (1-5) | Efor |
|---|---|---|---|---|---|---|
| **W01** | Onaylı Teklif / Montaj İş Emri → Stok Rezervasyonu & Eksik Malzeme Taslak `PO` | **`[VAR]` / `[YARIM]`** | `ProjectQuoteCommandService.cs:810-1035` (`PreviewApprovedConversionAsync`, `ExecuteApprovedConversionAsync` → `StockReservations` + `SupplierProducts` (`IsPreferred`) + gruplu Draft PO). `StandardQuoteCommandService.cs:546,1399-1575` (`ReserveStockAsync`, `CreateShortageDraftPosForQuoteAsync` → açık PO bekleyen miktarını da düşer). **Yarım:** Proje teklifinde sabit `20m` KDV kullanılıyor ve `openPoPending` düşülmüyor; doğrudan açılan montaj iş emrinde tek tık eksik PO önerisi yok. `ReservedQuantity`/`ReservationStatus` kolonu `[YOK]` (gerekmez, `StockReservations` canlı sorgulanır). | **YOK** (mevcut `StockReservations`, `SupplierProducts`, `PurchaseOrders` yeterli) | **5** | **D** |
| **W02** | Satın Alma Mal Kabulü → "Parça Bekleyen" Tamir/Montajları Otomatik Uyandırma | **`[VAR]` / `[YARIM]`** | `PurchasingCommandService.cs:422,816-902` (`NotifyStockReceivedAndPromoteAsync` → `StockReceivedEvent` + `_fieldChaosService.PromoteReadyInstallationsOnStockReceivedAsync` + `WaitingForParts` `ServiceJobItems` eşleştirmesi → `WaitingRepairMatchDto`). `PurchasingViewModel.cs:613,722-727,993,1111-1136` (`WaitingRepairs` şeridi). **Yarım:** Uyarı yalnız anlık satın alma ekranında; `NotificationService` / `ManagerAgenda` / `WorkstationDataChangedEvent` yayını ve tek tık "Tamiri Hazır'a Al" aksiyonu kopuk. | **YOK** | **5** | **D** |
| **W03** | Satın Alma Faturası Girişi → Akıllı Maliyet & Satış Fiyatı Koruma Asistanı | **`[YARIM]`** | `PurchasingCommandService.cs:283-318` (ağırlıklı `AverageCost`, `PurchasePrice`, `>=15%` artışta `PriceSpikeWarningDto`, `PurchaseOrderReceiptItem` üzerinde `PreviousAverageCost`/`NewAverageCost`/`PriceSpikePercent`). `PurchasingViewModel.cs:983` (`PriceSpikeWarnings`). **Yarım/Yok:** `MinMargin` (`Select-String`: 0 hit) ve `SalePrice` koruma/öneri asistanı yok. `ViewCosts` (66 hit) sunucu maskelemesi ile birlikte bağlanmalı. | `Products.MinMarginPercent` (opsiyonel, `numeric(5,2) NULL`) | **4** | **O** |
| **W04** | Tamir/Montaj Kapanışı → Otomatik Stok Düşümü + Müşteri Kurulu Cihaz/Garanti Envanteri + Tek Tık Tahsilat | **`[YARIM]`** | Stok düşümü: `ServiceJobCommandService.cs:3500-3560` (`StockReservations` üzerinden otomatik düşüm). Kurulu cihaz: `CustomerAsset` (`MiscModels.cs:8-22`, `AppDbContext.cs:72`) + `ServiceJobCommandService.cs:3005-3065` (`SerialNumber` ve `InstallationMaterials.Notes` içinden otomatik `CustomerAsset` açar). **Yarım/Yok:** `CustomerAsset` üzerinde `ProductId`, `InstalledDateUtc`, `WarrantyEndDateUtc` `[YOK]` (0 hit). Kapanıştan tek tık tahsilat (`ICustomerLedgerService`/`IFinanceCommandService`) bağlantısı yarım. | `CustomerAssets`: `ProductId`, `InstalledDateUtc`, `WarrantyEndDateUtc` | **5** | **O** |
| **W05** | Onaylı Malzeme Teklifi (`StandardQuote`) → Tek Tık POS Sepeti / Direkt Satış & İrsaliye | **`[VAR]` / `[YARIM]`** | `StandardQuoteCommandService.cs:823-875` (`ConvertQuoteToSaleAsync`, `STANDARD-QUOTE-CONVERT:{key}` idempotency, `ConvertedSalesOrderId`, `_retailTransactionService` + `RecordCustodyDeliveryAsync:1188`). **Yarım:** Tekliften `DirectSalesViewModel` POS sepetine aktarım (`LoadFromQuote`/`ImportFromQuote` = 0 hit) yok; doğrudan sabit ödeme satırlarıyla satışa dönüyor. | **YOK** | **4** | **D** |
| **W06** | Tamir ↔ Tedarikçi RMA & Emanet/İkame Cihaz Köprüsü | **`[KOPUK]`** | `SupplierRma` (`SupplierModels.cs:228-256`, `AppDbContext.cs:111`) tablosunda **`ServiceJobId` ZATEN VAR**! `Supplier360Service.cs:431-765` (`CreateSupplierRmaAsync`, `TransitionSupplierRmaStatusAsync` → `Inspecting`/`CreditNote`/`Replaced`/`Rejected`). **Kopuk/Yok:** (1) `RepairListViewModel`/`WorkOrderWorkspace` içinden tek tık RMA açma yok (0 hit). (2) `TransitionSupplierRmaStatusAsync` kapandığında bağlı `ServiceJobId` iş emrini uyandırmıyor. (3) `LoanerDevice`/`Loaner`/`Ikame` `[YOK]` (0 hit; mevcut 50 `Emanet` hit'i mağaza emanet teslimidir). | `ServiceJobLoaners` veya `ServiceJobs` ikame cihaz kolonları | **4** | **O** |
| **W07** | Tamamlanan Montaj → Periyodik Bakım Planı & Otomatik `CustomerInteraction` Takibi | **`[KOPUK]`** | `MaintenanceContract` (`MiscModels.cs:24-36`, `AppDbContext.cs:47`) **dormant** (0 servis, 0 VM, `DatabaseInitializationService.cs` içinde DDL = 0 hit). `InteractionSlaMonitorHostedService.cs` (60sn poll + atomik DB sahiplenme) `API` ve `WPF` tarafında **VAR**. **Yok:** `PeriodicMaintenance` = 0 hit; montaj kapanışında sözleşme açma ve 15 gün önceden otomatik `CustomerInteraction` üreten hosted job yok. | `MaintenanceContracts` CREATE TABLE + `LastGeneratedPeriodKey` | **4** | **O** |
| **W08** | POS Satış İadesi → Sağlam (Ana Stok) vs Arızalı (Karantina / Tamir-RMA Havuzu) Yönlendirme | **`[VAR]` / `[YARIM]`** | `RetailTransactionService.cs:380-440,674-676` (`ReturnDisposition.Restock` vs `Quarantine`, otomatik `İade / Karantina` deposu `IsQuarantine=true`, emanet rezervasyonu düşme). `SalesReturnViewModel.cs:18,56,112,152-170`. **Yarım:** Karantinaya düşen arızalı satırdan tek tık `SupplierRma` veya dahili tamir (`ServiceJob`) açma köprüsü yok. | **YOK** (`SalesReturnItems` + `SupplierRmas` mevcut) | **4** | **D** |
| **W09** | Saha İşleri & Rota Planlama → Teknisyen "Sabah Çıkış Çantası" (Toplu Pick-List & Araç Transferi) | **`[KOPUK]`** | `WarehouseType.Vehicle` enum **VAR**. `StockTransferViewModel.cs:33,195-197` (`GetVehicleStockSummaryAsync`). `RoutePlanningViewModel.cs:1-250` (`Technicians`, `AvailableJobs`, `RoutePoints` var ancak raw senkron `_context` kullanıyor, `AsNoTracking` yok). `FieldJobListViewModel.cs:30,79` (`PdfService` enjekte). **Yok:** Toplu Pick-List PDF ve rota → `StockTransfer` (araç deposuna transfer) köprüsü (0 hit). | **YOK** (`Warehouses`, `RoutePoints`, `StockTransfers` mevcut) | **3** | **O** |
| **W10** | 30 Günlük Canlı Nakit Akışı Radarı & Tek Tık Tahsilat/Ödeme | **`[VAR]` / `[YARIM]`** | `FinanceReadService.cs:600-795` (`GetUnifiedAgingAndCashFlowAsync` → `currentLiquidBalance`, `expectedReceivables30d`, `scheduledPayables30d`, `upcomingRecurring30d`, `projectedNetCash30d`, 4 haftalık `weeklyForecast`). `FinanceReadService.cs:1126-1265` (`GetFinancePulseForDashboardAndAgendaAsync`). **Yarım:** Gün-gün (30 günlük) nakit dibi projeksiyonu ve `FinanceViewModel` içinde geciken alacak/borçtan `IQuickMessageTemplateService` tek tık hatırlatma (0 hit) yok. | **YOK** (salt okunur projeksiyon + mevcut DTO/şablon servisleri) | **5** | **D** |

> **Özet Dağılım:** 5 akış `[VAR]/[YARIM]` (`W01, W02, W05, W08, W10`), 2 akış `[YARIM]` (`W03, W04`), 3 akış `[KOPUK]` (`W06, W07, W09`). Sıfırdan modül yazılması gereken akış **0**.

---

## 2. Kritik Mimari & Veri Bütünlüğü Notları

1. **Çift Stok Düşümü / Çift Dönüşüm Kilitleri:**
   - `W01` & `W05`: Mevcut `ProjectQuoteCommandService` (`ConvertedJobId`) ve `StandardQuoteCommandService` (`STANDARD-QUOTE-CONVERT:{IdempotencyKey}`, `ConvertedSalesOrderId`, `ActivityLogs.ReferenceId`) kilitleri korunmalı. `DirectSalesViewModel` sepet aktarımı yapıldığında teklif ID'si sepet meta verisine taşınıp satış anında aynı idempotency anahtarıyla `ConvertedSalesOrderId` yazılmalı.
   - `W01` (`ProjectQuoteCommandService.cs:990`): Sabit `20m` KDV yerine ürünün gerçek `VatRate` değeri kullanılmalı; `openPoPending` (açık PO bekleyen adet) `StandardQuoteCommandService.cs:1460-1473` mantığıyla eşitlenmeli (mükerrer PO önlenir).
   - `W04`: `ServiceJobCommandService.cs:3500-3560` rezervasyon düşümü ve `IsStockDeducted` bayrağı tek otorite kalmalı; kapanış ekranındaki tek tık tahsilat, iş emri stok düşümünü tekrar tetiklememeli.
   - `W08`: `RetailTransactionService.cs:392-423` zaten emanet rezervasyonu düşümünü ve `IsQuarantine` deposuna yönlendirmeyi güvenli yapıyor; arızalı satırdan `SupplierRma` açılırken `WarehouseId = quarantine.Id` ve `DeductFromWarehouse = true` geçilerek çift stok şişmesi önlenmeli.
2. **`ViewCosts` Sunucu Maskelemesi (W03):**
   - `PurchasingCommandService` içinde yeni maliyet/marj/satış fiyatı öneri DTO'ları döndürülürken `ApplicationPermission.ViewCosts` (repo genelinde 66 hit) sunucu tarafında kontrol edilmeli; yetkisiz kullanıcıya `AverageCost`, `MinMarginPercent`, `SuggestedSalePrice` alanları maskelenmeli.
3. **`WorkstationDataChangedEvent` + LAN Senkron Kapsamları:**
   - `W02` (mal kabul sonrası uyanan tamirler), `W06` (RMA kapanışı sonrası uyanan tamirler) ve `W07` (otomatik bakım `CustomerInteraction` üretimi) yalnızca `PurchasingViewModel` içi toast değil, `StockReceivedEvent` / `WorkstationDataChangedEvent` + `NotificationService` üzerinden diğer LAN istemcilerine de yansıtılmalı.
4. **Zaman Damgası, Modal & Sorgu Disiplini:**
   - Tüm yeni `DateTime` alanları `DateTime.UtcNow` (`*Utc`) olacak.
   - Tüm onay/önizleme pencereleri `ShowDialog` (`G08=0`) olmadan, `IDialogService` / inline panel / toast ile açılacak.
   - `RoutePlanningViewModel` (W09) içinde yeni pick-list ve araç stok okuma sorguları async `IDbContextFactory` + `AsNoTracking()` ile yazılacak (mevcut raw senkron `_context` borcu büyütülmeyecek).
   - Tüm agregasyonlar PostgreSQL uyumlu `decimal?` / SQL-safe `SumAsync` / `GroupBy` olarak yazılacak (`FinanceReadService.cs:1226` örneği).

---

## 3. Minimal İdempotent PostgreSQL DDL Taslağı

Yalnızca diskte gerçekten `[YOK]` olduğu doğrulanan alan ve tablolar:

```sql
-- W03: Ürün bazlı isteğe bağlı asgari kâr marjı (%)
ALTER TABLE "Products"
    ADD COLUMN IF NOT EXISTS "MinMarginPercent" numeric(5,2) NULL;

-- W04: CustomerAssets üzerinde garanti ve montaj bağlamı
ALTER TABLE "CustomerAssets"
    ADD COLUMN IF NOT EXISTS "ProductId" integer NULL,
    ADD COLUMN IF NOT EXISTS "InstalledDateUtc" timestamp with time zone NULL,
    ADD COLUMN IF NOT EXISTS "WarrantyEndDateUtc" timestamp with time zone NULL;

CREATE INDEX IF NOT EXISTS "IX_CustomerAssets_WarrantyEndDateUtc"
    ON "CustomerAssets" ("WarrantyEndDateUtc")
    WHERE "WarrantyEndDateUtc" IS NOT NULL;

-- W06: Tamir için Emanet / İkame Cihaz takibi (mağaza emanet tesliminden ayrı)
CREATE TABLE IF NOT EXISTS "ServiceJobLoaners" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "ServiceJobId" integer NOT NULL REFERENCES "ServiceJobs"("Id") ON DELETE CASCADE,
    "CustomerId" integer NULL REFERENCES "Customers"("Id"),
    "ProductId" integer NULL REFERENCES "Products"("Id"),
    "WarehouseId" integer NULL REFERENCES "Warehouses"("Id"),
    "DeviceDescription" character varying(200) NOT NULL,
    "SerialNumber" character varying(100) NULL,
    "IssuedAtUtc" timestamp with time zone NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
    "ReturnedAtUtc" timestamp with time zone NULL,
    "IssuedBy" character varying(100) NOT NULL DEFAULT '',
    "Notes" character varying(500) NULL
);

CREATE INDEX IF NOT EXISTS "IX_ServiceJobLoaners_Open_Job"
    ON "ServiceJobLoaners" ("ServiceJobId")
    WHERE "ReturnedAtUtc" IS NULL;

-- W07: Dormant MaintenanceContracts tablosunun idempotent garantisi + tekrar üretim kilidi
CREATE TABLE IF NOT EXISTS "MaintenanceContracts" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "Title" character varying(200) NOT NULL DEFAULT '',
    "IsActive" boolean NOT NULL DEFAULT true,
    "NextDueDate" timestamp with time zone NOT NULL,
    "CustomerId" integer NULL REFERENCES "Customers"("Id"),
    "JobDescriptionTemplate" text NOT NULL DEFAULT '',
    "PricePerVisit" numeric(18,2) NOT NULL DEFAULT 0,
    "FrequencyInMonths" integer NOT NULL DEFAULT 12,
    "LastGeneratedPeriodKey" character varying(32) NULL
);

ALTER TABLE "MaintenanceContracts"
    ADD COLUMN IF NOT EXISTS "LastGeneratedPeriodKey" character varying(32) NULL;

CREATE INDEX IF NOT EXISTS "IX_MaintenanceContracts_Due_Active"
    ON "MaintenanceContracts" ("IsActive", "NextDueDate")
    WHERE "IsActive" = true;
```

> `W01`, `W02`, `W05`, `W08`, `W09`, `W10` için **sıfır DDL** gerekir.

---

## 4. 3 Cerrahi Uygulama Paketi (`WF1`, `WF2`, `WF3`)

```yaml
WF1_Core_Revenue_And_Stock_Loops:
  goal: "DDL gerektirmeyen (veya tek nullable kolonlu) en yüksek günlük hız kazancına sahip akışları tek tık kapatmak"
  includes:
    - W01: "ProjectQuoteCommandService gerçek VatRate + openPoPending hizalaması; doğrudan montaj iş emrinden tek tık eksik Draft PO"
    - W02: "NotifyStockReceivedAndPromoteAsync -> NotificationService/ManagerAgenda/WorkstationDataChangedEvent + PurchasingViewModel tek tık 'Tamiri Hazır'a Al'"
    - W05: "StandardQuote -> DirectSalesViewModel POS sepetine tek tık aktarım (ConvertedSalesOrderId idempotency korunarak)"
    - W10: "FinanceReadService 30 günlük gün-gün nakit dibi projeksiyonu + FinanceViewModel geciken alacak/borç IQuickMessageTemplateService tek tık hatırlatma"
  gates:
    A_Backend_Service: "DDL=0; ProjectQuote/Purchasing/FinanceRead servis güncellemeleri"
    VS_Build: "Visual Studio derleme onayı"
    B_Smart_UI: "Tek tık aksiyon butonları, deep-link ve WhatsApp hatırlatma bağları (0 ShowDialog)"

WF2_Repair_Rma_Margin_And_Warranty:
  goal: "Tamir-RMA kapalı döngüsü, garanti envanteri ve satın alma maliyet/marj koruma asistanı"
  includes:
    - W03: "Products.MinMarginPercent + PurchasingCommandService ViewCosts maskeli SuggestedSalePrice + tek tık satış fiyatı güncelleme"
    - W04: "CustomerAssets ProductId/InstalledDateUtc/WarrantyEndDateUtc + kapanış ekranından tek tık tahsilat köprüsü"
    - W06: "RepairList/WorkOrderWorkspace -> tek tık SupplierRma açma + RMA kapanışında bağlı ServiceJobId uyandırma + ServiceJobLoaners ikame cihaz"
    - W08: "SalesReturnWindow karantina satırından tek tık SupplierRma veya dahili ServiceJob (tamir) yönlendirmesi"
  gates:
    A_Backend_DDL_Service: "Products/CustomerAssets ALTER + ServiceJobLoaners CREATE + Supplier360/Purchasing/ServiceJob servis köprüleri"
    VS_Build: "Visual Studio derleme onayı"
    B_Smart_UI: "Maliyet koruma şeridi, garanti rozeti, ikame cihaz paneli, iade->RMA tek tık"

WF3_Field_Logistics_And_Recurring_Maintenance:
  goal: "Saha operasyonu sabah çıkış otomasyonu ve periyodik bakım gelir makinesi"
  includes:
    - W07: "MaintenanceContracts DDL + montaj kapanışından tek tık sözleşme + InteractionSlaMonitorHostedService benzeri 15 gün öncesi otomatik CustomerInteraction üretimi"
    - W09: "RoutePlanningViewModel async AsNoTracking sabah çıkış toplu Pick-List PDF (PdfService) + WarehouseType.Vehicle araç deposuna tek tık StockTransfer"
  gates:
    A_Backend_DDL_Service: "MaintenanceContracts CREATE/ALTER + hosted job + async pick-list/transfer servisi"
    VS_Build: "Visual Studio derleme onayı"
    B_Smart_UI: "Montaj kapanışı bakım planı önerisi + Rota Planlama 'Sabah Çıkış Çantası' aksiyonu"
```
