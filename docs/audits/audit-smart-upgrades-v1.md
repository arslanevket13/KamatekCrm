# KamatekCRM — "Basit → Düşünen / Akıllı Program" Genişletme Analizi (Gate 1)

> **Tarih:** 2026-12-21  
> **Durum:** Gate 1 Salt-Okunur İnceleme Tamamlandı (`0` kod değişikliği, `0` `dotnet build/test/run`)  
> **Prensip:** Sıfır LLM / deterministik saf C# + SQL kuralları; mevcut servis ve `DbSet`ler korunur, mükerrer kod yazılmaz.

---

## 1. 12 Genişletme Alanı Disk Durum & Fırsat Matrisi

| Kod | Modül | Mevcut Altyapı | Gerçek Dosya & Ölü/Yarım Kanca | En Etkili 2–3 Akıllı Özellik | Gerekli Minimal DDL | İş Etkisi (1–5) | Efor (D/O/Y) |
| --- | --- | --- | --- | --- | --- | :---: | :---: |
| **U01** | **Akıllı POS** (`DirectSales`) | `[YARIM]` | `GetCustomerCreditRiskAsync` (`DirectSalesViewModel.cs:963`), `IPosCartParkService` (`DirectSalesViewModel.cs:41`), `GetLastCustomerProductPricesAsync` (`IStandardQuoteReadService.cs:31`). **Eksik:** Bundle/kit, çapraz satış, WhatsApp fiş, kasiyer anomali. | 1) Müşteri+ürün son satış fiyatı ipucu, 2) Sepet içi birlikte-satılan (co-occurrence) öneri, 3) 1-tık dijital WhatsApp fiş linki (`IQuickMessageTemplateService`), 4) Kasiyer yüksek iskonto/iptal anomali sayacı. | Yok (`0 DDL`) — `ProductBundles` yalnızca kit düşümü istenirse. | **5** | **D** |
| **U02** | **Akıllı Teklif** (`ProjectQuote` & `StandardQuote`) | `[YARIM]` | `QuotePackageTemplateDto` (`ProjectQuoteEditorViewModel.Phase18B.cs:490`), `GetExpiringQuotesSummaryAsync` (`IProjectQuoteReadService.cs:18`), `GetQuoteFunnelKpiAsync`. **Eksik:** Maliyet sapma uyarısı, kademeli (`Eko/Std/Pro`) seçenek, cevapsız teklif otopilotu. | 1) Açık teklif **maliyet sapma alarmı** (`Product.PurchasePrice` / `AverageCost` vs teklif maliyeti), 2) `Eko/Std/Pro` grup alternatifleri, 3) Cevapsız teklif 3/7 gün takip kuyruğu. | Yok (`0 DDL`) | **5** | **D** |
| **U03** | **Akıllı Stok** (`Products` / `Inventory` / `StockCount`) | `[YARIM]` | `AbcClassSummaryDto` (`AnalyticsViewModel.Insights.cs:29`), `DeadStockReportItem` (`StockReportsViewModel.cs:47`), `LeadTimeDays` / `DaysRemaining` (`InventoryDomainService.cs:1058-1098`). **Eksik:** Kit otomatik düşüm, seri/lot 360° yaşam döngüsü, ABC döngüsel sayım önerisi. | 1) ABC sınıfına göre akıllı haftalık sayım listesi (A=haftalık, B=aylık, C=çeyreklik), 2) Seri no/lot tek kutudan tam geçmiş (Alım → Satış/Montaj → Garanti → Tamir), 3) Kit/bundle reçete otomatik düşümü. | `ProductBundleItems` (yalnız kit için, opsiyonel). | **4** | **O** |
| **U04** | **Akıllı Satın Alma** (`Purchasing` / `Supplier360`) | `[YARIM]` | `GetSupplierCatalogWithComparisonAsync` & `GetSupplierPerformanceScorecardAsync` (`ISupplier360Service.cs:27,34`), `LeadTimeDays`. **Eksik:** Birleşik ikmal sepeti, 3'lü eşleşme (`PO`-fatura-irsaliye), mükerrer fatura kalkanı. | 1) **Mükerrer tedarikçi faturası engeli** (`SupplierId + InvoiceNumber`), 2) Kritik stok + açık iş eksiği → tedarikçiye göre gruplanmış **Tek Tık İkmal Sepeti**, 3) 3'lü eşleşme miktar/fiyat sapma uyarısı. | Yok (`0 DDL`) — kısmi indeks önerilir (`IX_PurchaseOrders_Supplier_InvoiceNo`). | **5** | **D** |
| **U05** | **Akıllı Tamir & İş Emri** (`RepairList` / `ServiceJobs`) | `[VAR/YARIM]` | `FindRepeatRepairAsync` (`FaultTicketViewModel.cs:863`), `IsRepeatRepair` (`RepairListViewModel.cs:1353`), `ForceStartUnapprovedRepairCommand` (`RepairListViewModel.cs:371`). **Eksik:** Geçmiş benzer arıza/parça/süre önerisi, giriş aksesuar kontrol listesi, öncesi/sonrası foto karşılaştırma. | 1) Kategori/semptom bazlı kapalı işlerden **en sık arıza, parça ve medyan süre önerisi**, 2) Yapılandırılmış kabul aksesuar/fiziksel durum kontrol listesi, 3) Onaysız bekleyen tamir SLA uyarısı. | Yok (`0 DDL`) — mevcut `Accessories` / `SubTasksJson` kullanılır. | **4** | **D** |
| **U06** | **Akıllı Müşteri CRM** (`Customers` / `CustomerDetail`) | `[YARIM]` | `MergeCustomersAsync` (`CustomersViewModel.cs:1001`), `GetChurnRisk()` API (`CustomersController.cs:366`), `GetCustomerCreditRiskAsync` (`DirectSalesViewModel.cs:963`). **Eksik:** Masaüstü Churn/Win-back UI, tek kart **Sıradaki En İyi Aksiyon (NBA)**. | 1) `CustomerDetail` üstünde **NBA Kartı** (biten garanti, teklife dönmemiş keşif, geciken bakiye, uzun süredir gelmeyen), 2) Kayıp riskli müşteri (Churn) masaüstü listesi + 1-tık WhatsApp kazanım taslağı. | Yok (`0 DDL`) | **4** | **D** |
| **U07** | **Akıllı Finans & Mutabakat** (`Finance` / `StockReports`) | `[YARIM]` | `GetRecurringExpensesAsync`, `GetDayClosingPreviewAsync`, `GetProfitLossSummaryAsync`, `GetDailyCashFlowRadar30dAsync` (`IFinanceReadService.cs`). **Eksik:** Banka/EFT CSV otomatik eşleştirme, sabit gider sapma alarmı, günlük başabaş ilerleme çubuğu, ay sonu muhasebeci paketi. | 1) **Banka/EFT CSV otomatik eşleştirici** (açık alacak/borç tutar + isim eşleşme), 2) Sabit gider 3 aylık ortalamadan >%15 sapma alarmı, 3) Günlük başabaş / hedef marj çubuğu & 1-tık muhasebeci ZIP paketi. | Opsiyonel: `BankStatementImports` (yalnız tekrar yükleme engeli için). | **5** | **O** |
| **U08** | **Vardiya Devir & Güvenlik Radarı** (`StaffHandover` / `ActivityLogs`) | `[YARIM]` | `IHandoverService` (`IHandoverService.cs:29`) ve `StaffHandoverViewModel` (iş devri + çakışma uyarıları). **Eksik:** Otomatik vardiya devir dosyası, teknisyen tahmini-vs-gerçek süre analitiği (RP1'i besler!), kayıp önleme radarı. | 1) **Otomatik Vardiya Devir Dosyası** (kasa farkı, bitmemiş kritik iş, park edilmiş POS sepeti, bekleyen parça), 2) Teknisyen **tahmini vs gerçek süre** kalibrasyonu (`RP1` varsayılanlarını besler!), 3) Mesai dışı iptal/toplu fiyat düşürme güvenlik radarı. | Yok (`0 DDL`) | **4** | **D** |
| **U09** | **Akıllı İletişim & Talep** (`CustomerInteractions`) | `[YOK]` | Repo geneli `0 hit`: `CallerCard`, `Dormant60`, `OptOut`, `DoNotContact`, `MarketingConsent`. (`IA1` hata düzeltmelerinden ayrı tutulmuştur.) | 1) Pano/hızlı telefon numarasından **anlık Arayan Kartı** (bakiye + açık iş + açık teklif), 2) 48 saat cevapsız talep eskalasyon otopilotu, 3) Segmentli taslak kuyruğu (`ExpiringWarranty`, `Dormant60d`, `OpenQuote` — `IPersonalDataProtectionService` + opt-out uyumlu). | `Customers.DoNotContact` (`boolean DEFAULT false`). | **4** | **O** |
| **U10** | **Akıllı Saha & Araç Operasyonu** (`FieldJobList` / `RoutePlanning`) | `[YOK]` | `IFieldLogisticsService` (W09 Pick-List) ve RP1A/RP1B hazır; ancak repo geneli `0 hit`: `VanMinStock`, `CompletionPhoto`, `FuelExpense`, `MandatoryPhoto`. | 1) Standart teknisyen araç min-stok kiti şablonu, 2) **Montaj işleri için zorunlu tamamlama fotoğrafı kapısı**, 3) Planlanan rota km vs yakıt gideri sapma takibi. | Opsiyonel: `VehicleKitTemplates` + `ServiceJob.FuelExpense`. | **3** | **O** |
| **U11** | **Patron Komuta & Akşam Özeti** (`Dashboard` / `ManagerAgenda`) | `[YARIM]` | `Top5CriticalItems` (`ManagerAgendaViewModel.Top5AndQuickActions.cs:30`) yalnızca etkileşim + tedarikçi vadesini puanlıyor. **Eksik:** Tüm modüller arası birleşik karar akışı, 1-tık **Patron Akşam Özeti** (PDF + WhatsApp). | 1) **1-tık "Patron Akşam Özeti"** (günlük ciro, `ViewCosts`-maskeli brüt kâr, kasa pozisyonu, biten/geciken iş, kritik stok → PDF + WhatsApp), 2) Tüm modüllerden (SLA + vade + stok + teklif + anomali) birleşik **Kritik 5 Karar** puanlayıcısı. | Yok (`0 DDL`) | **5** | **D** |
| **U12** | **Veri Hijyeni Doktoru** (`Settings` / `SystemHealthService`) | `[YOK]` | `ISystemHealthService` (`ISystemHealthService.cs:24`) yalnız DB ping, disk ve yedek yaşı ölçüyor. **Eksik:** Veri anomalisi tarayıcısı (`0 hit`: `DataHygiene`, `NegativeStock`, `OrphanRecord`). | 1) **1-tık Veri Hijyeni Doktoru**: `SalePrice < PurchasePrice`, mükerrer SKU/barkod, negatif stok, eksik telefon/koordinat, >30 gün açık bayat iş, yetim kayıt taraması + satır içi hedefe atlama. | Yok (`0 DDL`) | **5** | **D** |

---

## 2. İlk Bakışta "Altın 5" (En Yüksek Etki / En Düşük Efor — `0 DDL` veya Minimal İndeks)

1. **Patron Akşam Özeti (`U11`)** — Gün sonu ciro, kasa, `ViewCosts`-maskeli brüt kâr, tamamlanan/geciken iş ve kritik stok tek tıkta PDF + WhatsApp (`IQuickMessageTemplateService`). **`0 DDL`.**
2. **Veri Hijyeni Doktoru (`U12`)** — `SalePrice < PurchasePrice`, mükerrer barkod/SKU, negatif stok, eksik telefon/koordinat ve 30+ gün açık işleri 1 saniyede yakalar ve ilgili kayda atlatır. **`0 DDL`.**
3. **Açık Teklif Maliyet Sapma Alarmı (`U02`)** — Zamlanan ürünlerin açık tekliflerde zarar/düşük marj üretmesini teklif onaylanmadan önce uyarır. **`0 DDL`.**
4. **Mükerrer Tedarikçi Faturası Kalkanı & İkmal Sepeti (`U04`)** — Aynı tedarikçide mükerrer fatura girişini engeller; kritik stok + açık iş eksiklerini tedarikçiye göre tek tıkta toplar. **Yalnız 1 kısmi indeks.**
5. **Müşteri Next-Best-Action + POS Son Fiyat / WhatsApp Fiş (`U01` + `U06`)** — Mevcut `GetLastCustomerProductPricesAsync` ve `IQuickMessageTemplateService` kancalarını `DirectSales` ve `CustomerDetail` ekranına bağlar. **`0 DDL`.**

---

## 3. Minimal İdempotent PostgreSQL DDL Önerisi (Yalnız Gerçekten Gerekenler)

Mevcut hiçbir `DbSet` silinmez veya değiştirilmez; `Users.ShiftMinutesCap/VehicleWarehouseId`, `Customers.LocationUrl/GeocodedAtUtc`, `ServiceJobs.Latitude/Longitude/LocationUrl/GeocodedAtUtc/IsRouteLocked`, `RoutePoints.IsLocked/EstimatedTravelKm/Minutes` (RP1A) ile çakışma **yoktur**.

```sql
-- U04: Mükerrer tedarikçi faturası tespiti için hızlı indeks
CREATE INDEX IF NOT EXISTS "IX_PurchaseOrders_Supplier_InvoiceNo"
    ON "PurchaseOrders" ("SupplierId", "InvoiceNumber")
    WHERE "InvoiceNumber" IS NOT NULL AND "InvoiceNumber" <> '';

-- U09: KVKK / İletişim izni bayrağı (opt-out)
ALTER TABLE "Customers"
    ADD COLUMN IF NOT EXISTS "DoNotContact" boolean NOT NULL DEFAULT false;

-- U03 (Opsiyonel — yalnız SU3 kit reçetesi açılırsa)
CREATE TABLE IF NOT EXISTS "ProductBundleItems" (
    "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
    "ParentProductId" integer NOT NULL,
    "ChildProductId" integer NOT NULL,
    "Quantity" numeric(18,4) NOT NULL DEFAULT 1,
    "IsActive" boolean NOT NULL DEFAULT true
);
```

> **EF Core Notu:** `ExecuteSqlRawAsync` içinde JSON `DEFAULT` kullanılırsa süslü parantezler mutlaka `'{{}}'` olarak kaçışlanmalıdır.

---

## 4. Güvenlik, Performans & 0-LLM Disiplini

- **Sıfır LLM / Deterministik Kurallar:** Tüm 12 alan saf C# ve PostgreSQL sorgularıyla (sıfır API ücreti, sıfır halüsinasyon) çalışır.
- **500k Ölçek & Asenkronluk:** Tüm okuma sorguları `IDbContextFactory<AppDbContext>` + `AsNoTracking()` + sunucu tarafı `GROUP BY` / `SUM` / `COUNT` (`G16=0`); yerel gün sınırları `UTC+3` -> `UTC` olarak hesaplanır, tüm zaman damgaları `DateTime.UtcNow` (UI'da `.ToLocalTime()`).
- **Yetki & KVKK:** Maliyet/kâr alanları sunucu tarafında `ViewCosts` ile maskelenir; telefon/adres çıktıları `IPersonalDataProtectionService.Protect()` ve `Customers.DoNotContact` kontrolünden geçer.
- **WPF & LAN Disiplini:** `0 ShowDialog` (`G08=0`), 3/3 tema `DynamicResource` uyumu, `1366x768 @ 125% DPI`, her yazma sonrası `IWorkstationDataChangeNotifier.NotifyChanged(...)` ve `ExecuteInTransactionAsync(..., cancellationToken: ct)` (`G07=0`).

---

## 5. 4 Cerrahi Uygulama Dalgası (`SU1`–`SU4`)

```yaml
roadmap:
  id: kamatek-smart-upgrades-v1
  build_rule: NO dotnet build/test/run — Visual Studio build only
  waves:
    - wave: SU1
      title: Altın Hızlı Kazanımlar (Patron Akşam Özeti, Veri Hijyeni Doktoru, Maliyet Sapma, Mükerrer Fatura)
      zones: [U11, U12, U02, U04]
      gate_A: Backend read/audit services (IBossDigestService, IDataHygieneService, OpenQuoteCostDriftCheck, DuplicateInvoiceGuard) + 0/minimal index DDL
      gate_B: Dashboard/Agenda "Patron Akşam Özeti" (PDF+WA), Settings/DevCenter "Veri Hijyeni" sekmesi, Quote cost-drift banner
    - wave: SU2
      title: Satış & Müşteri Zekası (POS Son Fiyat/WA Fiş/Cross-Sell, CRM Next-Best-Action & Churn, Kasiyer Anomali)
      zones: [U01, U06, U08]
      gate_A: Reuse GetLastCustomerProductPricesAsync + co-occurrence query + CRM NBA scorer + Technician Est-vs-Actual analytics + Cashier anomaly query
      gate_B: DirectSales inline chips (last price, cross-sell, WA receipt), CustomerDetail NBA card, StaffHandover auto-dossier
    - wave: SU3
      title: İleri Operasyon (Banka/EFT CSV Mutabakat, ABC Döngüsel Sayım, Kit/Bundle, Seri 360° İzleme)
      zones: [U07, U03, U05]
      gate_A: BankCsvMatcherService + RecurringExpenseDrift + SmartCycleCount + Optional ProductBundleItems + HistoricalFaultSuggestion
      gate_B: Finance CSV match preview, StockCount ABC smart tab, Repair intake suggestion card
    - wave: SU4
      title: İletişim & Saha Tam Otomasyon (Anlık Arayan Kartı, 48h Eskalasyon, Opt-Out, Araç Kiti & Foto Kapısı)
      zones: [U09, U10]
      gate_A: Customers.DoNotContact DDL + CallerCardLookupService + SegmentedDraftQueue + InstallationPhotoGate + VanMinStockTemplate
      gate_B: Interactions quick caller card & segmented draft tab, FieldJobList completion photo warning
```
