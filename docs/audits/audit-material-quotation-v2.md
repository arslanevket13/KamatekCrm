> [!NOTE]
> **Yerel İşçi Durumu:** `127.0.0.1:9931` (`qwen3.5-4b`) aktif olmakla birlikte arka plandaki Hindsight `retain` kuyruğu nedeniyle `local_batch_map` 3 dk zaman aşımına uğradı; kural gereği tam dosya okumadan `codemap_locate` + dar satır okumaları (`<=60` satır) + `Select-String` ile `%100 [VERIFIED]` kanıtlı denetim tamamlandı.  
> **Kapsam Kilidi:** Yalnızca malzeme listesinden toptan/perakende fiyat teklifi verilen **Fiyat Teklifi (`QuotationView*` / `QuotationViewModel` / `StandardQuote*` / `Quotes`)** modülü ve ortak stok/satış/cari/PDF/DMS servisleri incelendi. `ProjectQuoteEditor*` (`ServiceProjects`) kapsam dışındadır.  
> **Guard & Log Özeti:** `kamatek-guard.ps1` `CRIT=0` (`Quotation*` dosyalarında `G01-G11` kritik hata yok); `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` dosyası mevcut değil.

---

# Fiyat Teklifi — Malzeme Satışı, Rezervasyon & Emanet (Material Quotation 360) Derin Denetim & Mimari Raporu (v2)

## Bölüm 1 — Mevcut Altyapı Envanteri & P0/P1 Kırık Tablosu

### 1.1 Disk Envanteri (`[VAR]` / `[YARIM]` / `[KOPUK]` / `[YOK]`)

| Bileşen | Durum | Disk Kanıtı (`[VERIFIED]`) | Not |
|---|---|---|---|
| **Veri Modeli (`Quote`, `QuoteLine`)** | `[VAR]` | `KamatekCrm.Shared/Models/ERP/QuoteModels.cs:8-70` | `QuoteNumber`, `CustomerId`, `Status`, `Currency`, `RevisionNumber`, `ParentQuoteId`, `Lines` mevcut; `WarehouseId`, `ExchangeRate`, `ReservationExpiresAtUtc`, `FulfillmentStatus`, `SalesOrderId`, `DeliveredQuantity` **YOK**. |
| **Stok Rezervasyonu (`StockReservation`)** | `[VAR]` | `KamatekCrm.Shared/Models/ERP/InventoryModels.cs:158-170` | `ProductId`, `WarehouseId`, `Quantity`, `ReferenceType`, `ReferenceId`, `ExpiresAt` (UTC), `IsActive`, `ReservedBy` **ZATEN VAR** — `StandardQuote` ile bağlantısı **KOPUK**. |
| **Fiyat Teklifi Okuma/Yazma Servisleri** | `[YARIM]` | `StandardQuoteReadService.cs:10-84`, `StandardQuoteCommandService.cs:15-259` | Yalnız `Draft`/`Sent` tek seferlik kayıt (`SaveAsync`) ve `GetDocumentAsync` var; liste/sayfalama, güncelleme, revizyon, rezervasyon, satışa dönüşüm ve emanet teslimat **YOK**. |
| **Fiyat Teklifi UI (`QuotationView*`)** | `[YARIM]` | `QuotationView.xaml:1-397`, `QuotationViewModel.cs:14-585` | Tek yeni teklif formu + PDF + DMS (`CustomerDocuments`) var; kayıtlı teklif listesi, rezerve/emanet yönetimi, satışa dönüşüm çekmecesi ve barkod/Excel hızlı girişi **YOK**. |
| **Perakende Satış Motoru (`RetailTransactionService`)** | `[VAR]` / `[KOPUK]` | `RetailTransactionService.cs:16-595` | `CompleteSaleAsync` idempotent (`IdempotencyKey`), karma ödeme (`Cash`/`Card`/`BankTransfer`/`OnAccount`) ve `SalesOrder` + `CashTransaction` + `Transaction` (Cari) yazıyor; ancak `Inventory.Quantity` anında düşer (rezervasyonu hesaba katmaz, **Emanet / Teslim Bekleyen** satış modu **YOK**). |
| **Cari / Kasa / DMS / PDF** | `[VAR]` | `ICustomerLedgerService`, `ICustomerDocumentService`, `PdfService.cs:1156` (`GenerateStandardQuote`) | `GenerateStandardQuote` ve DMS arşivi (`QuotationViewModel.cs:429-444`) çalışıyor; **Satış Makbuzu PDF** ve **Fiyatsız Teslim/Emanet İrsaliyesi PDF** **YOK**. |
| **Ajanda / Dashboard Köprüsü** | `[KOPUK]` | `ManagerAgendaViewModel`, `DashboardViewModel` | Süresi dolan/dolacak malzeme teklifi rezervasyonları ve 7+ gündür mağazada bekleyen emanet satışlar henüz bağlı değil. |

### 1.2 P0 / P1 Kırık ve Risk Tablosu (`%100 [VERIFIED]`)

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt |
|---|---|---|---|---|
| **P0-1** | `StandardQuoteReadService.cs:30-36` | `GetWorkspaceAsync` tüm `Customers` tablosunu sınırsız `ToListAsync()` ile RAM'e yüklüyor. | 500k müşteri ölçeğinde ekran donması / OOM çökmesi. | `context.Customers.AsNoTracking().OrderBy(...).ToListAsync()` (`Take` yok). |
| **P0-2** | `StandardQuoteReadService.cs:62`, `QuotationViewModel.cs:118-124`, `QuotationView.xaml:45-59` | **RBAC `ViewCosts` Sızıntısı:** `PurchasePrice` sunucuda maskelenmiyor; `ProfitDisplay` (`Net Kâr / %Marj`) kasiyer/teknisyen dahil herkese açık. | Ticari alış maliyeti ve kâr marjının yetkisiz personele ifşası. | `QuotationViewModel` içinde `IApplicationAuthorizationService` enjeksiyonu yok. |
| **P0-3** | `QuotationViewModel.cs:358-363`, `StandardQuoteCommandService.cs:32-46` | Teklif bir kez kaydedildikten sonra kilitleniyor; kayıtlı teklif listesi, düzenleme, durum geçişi (`Reserved`/`SoldPendingPickup`/`Delivered`/`Cancelled`) ve revizyon yok. | Gerçek ticarette teklif takip edilemiyor, rezerve/satışa dönemiyor. | `"Bu teklif zaten ... kaydedildi. Yeni teklif için ekranı yeniden açın."` |
| **P0-4** | `RetailTransactionService.cs:65, 117` | Satış anında diğer müşterilerin aktif `StockReservations` miktarını kontrol etmiyor ve **Emanet (Teslim Bekliyor)** modunu desteklemiyor. | Başka müşteriye ayrılan malın yanlışlıkla satılması / mağazada bekleyen emanet malın stokta serbest görünmesi. | `inventory.Quantity < requested.Value` (aktif rezervasyon düşülmeden). |
| **P1-1** | `StandardQuoteReadService.cs:54-58` | Ürün araması `ProductName.ToLower().Contains(...)` yapıyor; `Barcode` alanı aranmıyor ve PostgreSQL indeksi kullanılmıyor. | 500k üründe yavaş tam tablo taraması; barkod okutucuyla 1 sn satır ekleme çalışmıyor. | `Where(p => p.ProductName.ToLower().Contains(...) \|\| p.SKU.ToLower().Contains(...))` |
| **P1-2** | `StandardQuoteCommandService.cs:42-44`, `QuotationViewModel.cs:133-143` | Para birimi `"TRY"`'ye kilitli; dövizli (`USD`/`EUR`) toptan malzeme teklifi verilemiyor. | Dövizle malzeme satan firmalar teklif çıkaramıyor. | `Currencies = ["TRY"]`, servis non-TRY'yi reddediyor. |
| **P1-3** | `QuotationView.xaml:45-82` | Sabit `Width="300"` sol kart (`1366×768 @ 125%` = `1093×614 DIP` sıkışma riski), `StatusSuccessBgBrush` üstü `TextOnPrimaryBrush` kontrast riski, tutarlarda `Tabular` eksik, `CanExecute` eksikliği. | Küçük dizüstü ekranda tablo daralır; 3 temada WCAG 4.5:1 riski ve çift tıklama. | `QuotationView.xaml:48, 58, 79`, `QuotationViewModel.cs:343-353`. |

---

## Bölüm 2 — Malzeme Teklifi 360 Ürün Mimarisi (Çift Ölçek: 2 Kişilik Esnaf <-> 500k Toptancı)

### 2.1 4 Aşamalı Stok, Rezervasyon & Emanet Motoru (Sıfır Karışıklık)
Mevcut `Quote` + `StockReservation` üzerine tek doğruluk kaynağı:
1. **`Draft` / `Sent` (Taslak / Gönderildi):** Stokta **0 değişiklik**. Müşteri teklif incelerken stok kilitlenmez.
2. **`Reserved` (Müşteriye Ayrıldı):** Seçili depoda süreli UTC `StockReservations` (`ReferenceType = "StandardQuote"`, `ReferenceId = quote.Id.ToString()`, `ExpiresAt = DateTime.UtcNow.AddDays(n)`) açılır.
   - **Fiziksel Mağaza Stoğu:** Değişmez (mal rafta durur).
   - **Ayrılan / Emanet Stok:** `+Quantity`.
   - **Satılabilir (Kullanılabilir) Stok:** `Math.Max(0, Fiziksel - AktifRezerve - EmanetBekleyen)`.
   - Süre dolunca (`ExpiresAt <= DateTime.UtcNow`) veya iptalde rezervasyon atomik olarak serbest kalır (`IsActive = false`).
3. **`SoldPendingPickup` (Satıldı — Mağazada Teslim Bekliyor / Emanet):**
   - Satış (`SalesOrder`), Kasa (`CashTransaction`) ve Cari (`Transaction` / `ICustomerLedgerService`) **hemen atomik olarak işlenir**; varsa eski teklif rezervasyonu kapatılır.
   - Fiziksel stok **henüz düşmez** (veya sadece o an teslim alınan `InitialDeliveredQty` kadar düşer); kalan `Quantity - DeliveredQuantity` adet **"Mağazada Müşteri Emaneti"** (`StockReservation` `ReferenceType = "CustomerCustody"`, `ExpiresAt = null`, `IsActive = true`) olarak kilitli kalır.
   - Müşteri mağazaya gelip parça parça aldıkça **Parçalı Teslimat (`RecordCustodyDeliveryAsync`)** kaydı (`QuoteDelivery` + `StockTransaction(Sale)`) ile `DeliveredQuantity` artar, fiziksel stok ve emanet rezervasyonu atomik olarak birebir azalır.
4. **`Delivered` (Tamamı Teslim Edildi)** / **`Cancelled` (İptal):** Tüm satırlarda `DeliveredQuantity == Quantity` olduğunda otomatik `Delivered` olur.

### 2.2 Tek Tık Satışa Dönüşüm & Karma Tahsilat (Idempotent — Çift Satış Korumalı)
- **Satır İçi Çekmece (`0 ShowDialog`):** `Draft`, `Sent` veya `Reserved` durumundaki tekliften tek tıkla **"Satışa Dönüştür"** çekmecesi açılır.
- **Ödeme Modları:** Peşin Nakit, Kredi Kartı, Havale/EFT, **Vadeli (Açık Hesap / Taksit Cari)** veya **Karma Ödeme** (ör. %30 Nakit + %70 30 Gün Vadeli Cari).
- **Risk Uyarısı:** Vadeli/karma satış seçildiğinde müşterinin mevcut cari bakiyesi + gecikmiş borcu canlı gösterilir (`ICustomerLedgerService`, `AsNoTracking`).
- **Teslimat Seçeneği:** *"Hemen Teslim Et (Stoktan Düş)"* vs *"Mağazada Emanet Beklesin (Parçalı Teslimat)"*.
- **Çift Satış Kilidi:** `Quote.ConvertedSalesOrderId.HasValue` + `IdempotencyKey` unique kontrolü ile ikinci kez satışa dönüşüm kesin olarak engellenir.

### 2.3 Toptan Fiyatlandırma Zekâsı (0-LLM, `ViewCosts` RBAC Korumalı)
- **"Bu Müşteriye En Son Kaça Sattım?":** Ürün eklendiğinde tek hafif SQL sorgusuyla (`SalesOrderItems` / `QuoteLines`, `AsNoTracking`) aynı müşteriye yapılan son satış birim fiyatı + tarihi rozet olarak gösterilir (tek tıkla fiyata uygula).
- **Satır İskontosu + Dip İskonto + "Toplamı Yuvarla":** Örn. toplam `₺14.380,40` çıkınca esnaf hedef tutara `14.000` yazar -> fark tüm satırlara tutar ağırlıklı orantılı iskonto olarak `FinancialCalculator.RoundMoney` hassasiyetiyle dağıtılır.
- **Döviz (`TRY / USD / EUR`) + Kur Tarihi:** `ExchangeRate` + `ExchangeRateDateUtc` saklanır; satışa dönerken *"Teklif Kuruyla Faturala"* veya *"Güncel Kurla Tazele"* seçeneği sunulur.
- **RBAC Maliyet Kalkanı:** `CanViewCost == false` rollerinde `PurchasePrice = 0`, `TotalCost = 0`, `TotalProfit = 0` sunucu tarafında maskelenir; UI'daki kâr/marj rozeti ve maliyet altı uyarısı tamamen gizlenir.

### 2.4 Operasyonel Hız, Eksik Stok PO, 3 Modlu PDF & Ajanda Köprüsü
- **Barkod & Excel Yapıştır (`Ctrl+V`):** Barkod okutucuyla tam eşleşmede `1 sn` içinde satır ekleme/adet artırma; Excel'den kopyalanan `SKU/Barkod <TAB> Adet` satırlarını panodan tek tıkla toplu ekleme.
- **Eksik Stok Tek Tık Draft PO:** Seçili depoda satılabilir stoğu yetersiz kalemleri tedarikçiye göre (`SupplierProducts` `IsPreferred DESC` -> `Product.SupplierId`) gruplayıp mevcut `IPurchasingCommandService` ile taslak sipariş açma.
- **3 Modlu PDF + Otomatik DMS + Onaylı WhatsApp:**
  1. **Toptan Fiyat Teklifi PDF** (mevcut `GenerateStandardQuote` geliştirilir — döviz/geçerlilik/şartlar),
  2. **Satış & Tahsilat Makbuzu PDF** (karma ödeme dökümü + kalan cari),
  3. **Fiyatsız Mağaza / Emanet Teslim İrsaliyesi PDF** (yalnız ürün, SKU, sipariş adedi, teslim edilen, kalan emanet + imza alanı — depocu/müşteri teslimi için sıfır fiyat!).
  - Hepsi otomatik `ICustomerDocumentService` (`CustomerDocuments`) arşivine yazılır; WhatsApp gönderimi her zaman kullanıcı onaylı metin kopyalama/önizleme ile çalışır.
- **Ajanda & Dashboard (0-LLM):** Süresi 48 saat içinde dolacak/dolmuş `StandardQuote` rezervasyonları ve `>= 7` gündür mağazada bekleyen `CustomerCustody` emanet satışları `ManagerAgendaViewModel` ve `DashboardViewModel`'e canlı aksiyon kartı olarak düşer.

### 2.5 Minimal İdempotent PostgreSQL DDL (Mevcut `Quotes` / `QuoteLines` Üzerine)
Yeni paralel tablo açılmaz; mevcut `Quotes` ve `QuoteLines` genişletilir + parçalı emanet teslimat izi için tek hafif `QuoteDeliveries` tablosu eklenir (`DatabaseInitializationService.cs` içinde idempotent):

```sql
ALTER TABLE "Quotes"
  ADD COLUMN IF NOT EXISTS "WarehouseId" integer NULL REFERENCES "Warehouses"("Id") ON DELETE SET NULL,
  ADD COLUMN IF NOT EXISTS "ExchangeRate" numeric(18,6) NOT NULL DEFAULT 1,
  ADD COLUMN IF NOT EXISTS "ExchangeRateDateUtc" timestamp with time zone NULL,
  ADD COLUMN IF NOT EXISTS "GlobalDiscountPercent" numeric(5,2) NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS "FulfillmentStatus" integer NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS "ReservationExpiresAtUtc" timestamp with time zone NULL,
  ADD COLUMN IF NOT EXISTS "ConvertedSalesOrderId" integer NULL REFERENCES "SalesOrders"("Id") ON DELETE SET NULL,
  ADD COLUMN IF NOT EXISTS "ConvertedAtUtc" timestamp with time zone NULL,
  ADD COLUMN IF NOT EXISTS "UpdatedAtUtc" timestamp with time zone NULL,
  ADD COLUMN IF NOT EXISTS "IsDeleted" boolean NOT NULL DEFAULT false;

CREATE INDEX IF NOT EXISTS "IX_Quotes_Status_Fulfillment_Active"
  ON "Quotes" ("Status", "FulfillmentStatus", "ReservationExpiresAtUtc") WHERE "IsDeleted" = false;

ALTER TABLE "QuoteLines"
  ADD COLUMN IF NOT EXISTS "DeliveredQuantity" integer NOT NULL DEFAULT 0,
  ADD COLUMN IF NOT EXISTS "LastCustomerSalePrice" numeric(18,2) NULL;

CREATE TABLE IF NOT EXISTS "QuoteDeliveries" (
  "Id" serial PRIMARY KEY,
  "QuoteId" integer NOT NULL REFERENCES "Quotes"("Id") ON DELETE CASCADE,
  "QuoteLineId" integer NOT NULL REFERENCES "QuoteLines"("Id") ON DELETE CASCADE,
  "ProductId" integer NOT NULL REFERENCES "Products"("Id") ON DELETE RESTRICT,
  "WarehouseId" integer NOT NULL REFERENCES "Warehouses"("Id") ON DELETE RESTRICT,
  "QuantityDelivered" integer NOT NULL,
  "DeliveredBy" varchar(128) NOT NULL DEFAULT 'Sistem',
  "ReceiverName" varchar(160) NULL,
  "Notes" varchar(500) NULL,
  "DeliveredAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
);
CREATE INDEX IF NOT EXISTS "IX_QuoteDeliveries_QuoteId" ON "QuoteDeliveries" ("QuoteId", "DeliveredAtUtc" DESC);
```

---

## Bölüm 3 — 3 Aşamalı Cerrahi Uygulama Paketleri (YAML)

```yaml
PAKET_Q1:
  ad: "500k Ölçek + İdempotent Şema + Kayıtlı Teklif Listesi + 4 Aşamalı Rezervasyon Motoru + RBAC ViewCosts"
  kapsam:
    - "DatabaseInitializationService.cs + QuoteModels.cs: Bölüm 2.5 idempotent DDL (Quotes/QuoteLines kolonları + QuoteDeliveries) + QuoteFulfillmentStatus enum (None, Reserved, SoldPendingPickup, PartiallyDelivered, Delivered, Cancelled)."
    - "StandardQuoteReadService.cs: GetWorkspaceAsync sınırsız Customers.ToListAsync() kaldır -> server-side SearchCustomersAsync(Take=30) + ILike Barkod/SKU/Ad ürün araması + tek toplu SQL Fiziksel/Rezerve/Satılabilir stok hesabı + GetPagedQuotesAsync(search, status, fulfillment, page=50) + sunucu tarafı ViewCosts maskelemesi."
    - "StandardQuoteCommandService.cs: Taslak güncelleme (UpdateAsync), kopyalama/yeni revizyon (DuplicateOrReviseAsync), süreli UTC stok rezervasyonu (ReserveStockAsync -> StockReservations ReferenceType='StandardQuote') ve rezerve iptali/süre dolumu temizliği (ReleaseReservationAsync)."
    - "QuotationViewModel.cs + QuotationView.xaml: IApplicationAuthorizationService (CanViewCost) kalkanı, CanExecute/IsBusy koruması, kayıtlı teklifler + aktif rezervasyonlar sekmesi/listesi, 1366x768 uyumlu esnek sütunlar, 3 temada WCAG >=4.5:1 rozetler, Tabular sayılar, 0 ShowDialog."

PAKET_Q2:
  ad: "Tek Tık Satışa Dönüşüm & Karma Ödeme + Mağazada Emanet & Parçalı Teslimat + Toptan Fiyat Zekâsı"
  kapsam:
    - "StandardQuoteCommandService.cs + RetailTransactionService.cs: ConvertQuoteToSaleAsync (IdempotencyKey + ConvertedSalesOrderId çift satış kilidi) — Peşin/Kart/Havale/Vadeli Cari/Karma ödeme + 'Hemen Teslim' veya 'Mağazada Emanet (SoldPendingPickup)' modu + vadeli satışta canlı müşteri bakiye/risk kontrolü."
    - "Parçalı Emanet Teslimat Motoru: RecordCustodyDeliveryAsync (QuoteDeliveries + StockTransaction(Sale) + StockReservations(CustomerCustody) azaltma + tamamlanınca otomatik Delivered)."
    - "Fiyatlandırma Zekâsı: GetLastCustomerProductPricesAsync ('Bu Müşteriye En Son Kaça Sattım?'), Toplamı Yuvarla (orantılı iskonto dağıtımı), TRY/USD/EUR döviz + kur tarihi, maliyet altı/düşük marj uyarısı (yalnız CanViewCost=true)."
    - "QuotationView.xaml: Satır içi Satışa Dönüştür & Karma Ödeme çekmecesi + 'Mağazada Teslim Bekleyenler (Emanet)' kuyruğu ve satır bazlı teslimat çekmecesi (0 ShowDialog)."

PAKET_Q3:
  ad: "3 Modlu PDF (Teklif / Makbuz / Fiyatsız İrsaliye) + DMS/WhatsApp + Eksik Stok Draft PO + Ajanda & Barkod/Excel"
  kapsam:
    - "PdfService.cs: GenerateStandardQuote (döviz/şartlar), GenerateMaterialSaleReceipt (karma ödeme makbuzu), GenerateCustodyDeliveryNote (fiyatsız teslim/emanet irsaliyesi) + otomatik ICustomerDocumentService DMS arşivi + onaylı WhatsApp metni."
    - "Eksik Stok PO: CreateShortageDraftPosForQuoteAsync -> tedarikçiye göre gruplu IPurchasingCommandService Draft PO."
    - "Hızlı Operasyon: Barkod tam eşleşme 1 sn satır ekleme + Excel (SKU/Barkod + Adet) Ctrl+V toplu yapıştırma."
    - "Ajanda & Dashboard (0-LLM): Süresi dolacak/dolmuş rezervasyonlar ve >=7 gün mağazada bekleyen emanet satışlar ManagerAgendaViewModel + DashboardViewModel kartlarına deep-link ile bağlanır."
```
