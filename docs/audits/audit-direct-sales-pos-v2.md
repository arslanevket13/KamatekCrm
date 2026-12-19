# KamatekCRM — Direkt Satış (POS) 360 Derin Denetim & Mimari Raporu (v2)

> **Tarih:** 2026-12-14 | **Kapsam:** `DirectSalesWindow.xaml*`, `DirectSalesViewModel.cs`, `DirectSalesService.cs`, `SalesReturnWindow.xaml*`, `SalesReturnViewModel.cs`, `RetailTransactionService.cs`, `SalesController.cs`, `PosModels.cs`, `PdfService.cs`
> **Kapsam Kilidi:** `ProjectQuoteEditor*` ve `QuotationView*` iş mantığına dokunulmaz; ortak `IRetailTransactionService` sözleşmesinin geriye dönük uyumluluğu korunur.

---

## Bölüm 1 — Mevcut Envanter & `[VERIFIED]` P0/P1 Kırıklar

### 1.1 Disk Gerçeği Envanteri (Sahte Pozitifler Elenmiş)

| Yetenek | Durum | Disk Kanıtı (`[VERIFIED]`) |
|---|---|---|
| Atomik Satış Motoru + Aktif Rezervasyon Kalkanı + `DeferPhysicalStockDeduction` | `[VAR]` | `RetailTransactionService.cs:29-245` (`StockReservations`, `IdempotencyKey`, `DbUpdateConcurrencyException`, `DateTime.UtcNow`) |
| Append-Only Tam/Kısmi İade Motoru (Storno) | `[VAR]` | `RetailTransactionService.cs:254-505` (`SearchSalesAsync`, `GetReturnableSaleAsync`, `ReturnSaleAsync`, `SalesReturns` + ters kasa/cari/stok) |
| Klavye Kısayolları (`F5..F12`, `Enter` Barkod) & Akışkan 2 Sütun (`6*/5*`) | `[VAR]` | `DirectSalesWindow.xaml:16-23, 86-88, 153` (`0` `#hex`) |
| Barkod Tarama, Banknot/Para Üstü & Karma Ödeme | `[YARIM]` | `DirectSalesViewModel.cs:534-555, 772-960` (bellekteki `AllProducts` üzerinden arar; 500k'da OOM) |
| Sepet Askıya Alma (Park Et) | `[YARIM]` | `DirectSalesViewModel.cs:69, 697-761` (yalnız RAM `ObservableCollection`; kapanınca/çökünce silinir) |
| İade & Hızlı Müşteri Akışı | `[KOPUK]` | `DirectSalesViewModel.cs:387, 482` (`ShowDialog()` modal pencere; entegre satış geçmişi yok) |
| 500k Sunucu Taraflı Ürün/Müşteri Arama + 3 Stok (`Rafta/Ayrılan/Satılabilir`) | `[YOK]` | `DirectSalesViewModel.cs:323-326` sınırsız `Inventories.Include(Product).ToListAsync()` |
| RBAC Kasiyer Kalkanı (`ViewCosts`, İskonto Tavanı, Maliyet Altı Satış Koruması) | `[YOK]` | `DirectSalesViewModel.cs` içinde `IApplicationAuthorizationService` yok (`GlobalDiscountPercent` sınırsız) |
| Canlı Event Yayını (`WorkstationDataChangedEvent`) & `IDisposable` Temizliği | `[YOK]` | Satış sonrası `Sales/Inventory/CustomerLedger/Finance` yayınlanmıyor; `_customerSearchCts` ve `PropertyChanged` sızıyor |
| 80mm Termal Fiş PDF + A4 Satış/İade Makbuzu PDF + Otomatik DMS Arşivi | `[YOK]` | `PdfService.cs` yalnız `GenerateInvoice` (`:1803`) ve `GenerateMaterialSaleReceipt` (`:1189`) içerir; DMS kaydı yok |
| Günlük Kasa/Vardiya Özeti Şeridi & Opsiyonel Mağaza Emanet Geçişi | `[YOK]` | POS ekranında günlük `Nakit/Kart/Havale/Vadeli/İade` özeti ve `DeferPhysicalStockDeduction` anahtarı yok |

### 1.2 P0 / P1 Kırıklar Tablosu

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt (`[VERIFIED]`) |
|---|---|---|---|---|
| **P0-1** | `DirectSalesViewModel.cs:299, 323-326, 434-441, 880` | VM içinde doğrudan `AppDbContext` ile sınırsız `Inventories.Include(Product).ToListAsync()`, `Warehouses.ToListAsync()` ve `.ToLower().Contains()` | 500k üründe OOM/donma; ayrılan/emanet stokları düşmeden hatalı stok gösterimi | `DirectSalesViewModel.cs:323-326` (`StockQuantity = inventory.Quantity`) |
| **P0-2** | `SalesController.cs:43, 60-71, 100-106, 129-147` | `GetSalesOrders` `pageSize` sınırı yok; `GetDailySummary` günün tüm `SalesOrders`/`CashTransactions` satırlarını `ToListAsync()` ile RAM'e çeker; `ExportSales` satır/tarih sınırsız; `ProcessSale` ayrı `ISalesDomainService` çağırır | API DoS/OOM riski; `StockReservations` ve birleşik defter bypass riski | `SalesController.cs:69-71, 100-106, 129-147` |
| **P0-3** | `DirectSalesViewModel.cs:138-145, 515-520` | `IApplicationAuthorizationService` yok; kasiyer sınırsız `%100` dip iskonto veya maliyet altı fiyat ezmesi yapabilir, gerekçe/audit yok | Yetkisiz gelir kaybı ve maliyet sızıntısı | `DirectSalesViewModel.cs:28-38, 138-145` |
| **P0-4** | `DirectSalesViewModel.cs:387, 482, 706, 1001-1027` & `DirectSalesWindow.xaml.cs:20` | 2 adet `ShowDialog()` (`G08`); `IDisposable` yok (`_customerSearchCts` + `PropertyChanged` sızıntısı); `DateTime.Now`; satış sonrası `WorkstationDataChangedEvent` yok | Pencere sızıntısı, bayat Dashboard/Stok/Cari ekranları, saat dilimi sapması | `DirectSalesViewModel.cs:387, 482, 706, 1105` |
| **P1-1** | `DirectSalesWindow.xaml` (genel) & `DirectSalesViewModel.cs:550, 701, 731, 761, 1002` | `DirectSalesWindow.xaml` içinde `20` ham emoji, `0` `Tabular`, `0` `AutomationProperties.Name`; VM `StatusMessage` ham emoji içeriyor | 3 tema / erişilebilirlik / masaüstü ERP kalite standardı ihlali | `Select-String`: `EMOJI=20, TABULAR=0, AUTO_NAME=0` |
| **P1-2** | `DirectSalesViewModel.cs:69, 697-761` | Park edilen sepetler yalnız RAM'de tutulur (`PosParkedCart`) | Pencere kapanınca veya çökmede müşteri sepeti kaybolur; çoklu PC'de paylaşılamaz | `DirectSalesViewModel.cs:69, 1101-1108` |
| **P1-3** | `DirectSalesViewModel.cs:1006-1063` & `PdfService.cs` | 80mm termal fiş PDF ve A4 satış/iade makbuzu PDF + `ICustomerDocumentService` DMS arşivi yok; satış geçmişi & günlük kasa şeridi yok | Müşteri 360 belgelerinde POS fişi eksik; kasiyer gün sonu mutabakatı göremiyor | `DirectSalesViewModel.cs:1006-1063`, `PdfService.cs:1189, 1803` |

---

## Bölüm 2 — Direkt Satış (POS) 360 Mimarisi (2 Kişilik Tezgâh Hızı <-> 500k Çoklu-PC)

### 2.1 Sunucu Taraflı 500k POS Okuma Katmanı (`IPosReadService` / `PosReadService`)
- `DirectSalesViewModel` içindeki tüm doğrudan `AppDbContext` sorguları kaldırılır (`0` sınırsız `ToListAsync()`).
- `GetPosWorkspaceAsync`: Yalnız aktif & karantina olmayan depolar (`Warehouses`) + sık satılan top 12 hızlı erişim ürünü (`AsNoTracking`).
- `SearchPosProductsAsync(warehouseId, query, take <= 40)`: Barkod tam eşleşme öncelikli + `EF.Functions.ILike` (SQLite test uyumlu) + tek gruplu SQL ile **`Fiziksel / Ayrılan-Emanet / Satılabilir`** stok + sunucu tarafı `ViewCosts` maskelemesi (`PurchasePrice = 0m` yetkisizde).
- `ResolveByBarcodeAsync(warehouseId, barcode)`: 1 sn barkod okutma -> tam eşleşme -> anında sepete ekle/artır + kutuyu temizle ve odakla.
- `SearchPosCustomersAsync(query, take <= 30)`: `EF.Functions.ILike` + `IPersonalDataProtectionService` telefon arama koruması + tek tık cari risk özeti (`ICustomerLedgerService`).
- `GetDailyCashSummaryAsync(dateUtc, warehouseId?)`: Günlük `Nakit / Kart / Havale / Vadeli / İade` kırılımı + toplam fiş adedi (tek SQL agregasyonu, `0-LLM`).

### 2.2 Kalıcı Sepet Askıya Alma (`ParkedPosCarts`), Ödeme & Mağaza Emanet
- **Kalıcı Park (`ParkedPosCarts` tablosu):** Stok kilitlemeden çoklu sepeti JSON satırlarıyla DB'ye kaydeder (`WarehouseId`, `CustomerId`, `Label`, `CashierName`, `ParkedAtUtc`, `ExpiresAtUtc`); kapanış/çökmede kaybolmaz, tek tık geri çağrılır veya silinir.
- **Ödeme, Banknot & Para Üstü:** Hızlı banknot tuşları (`50/100/200/500/1000 ₺`) + canlı `Para Üstü` (`Tabular`) + `F2` Barkod, `F4` Müşteri, `F5` Temizle, `F6` Park Et, `F8` Nakit, `F9` Kart, `F10` Vadeli, `F12` Tamamla.
- **Opsiyonel Mağazada Emanet:** Mevcut `CompleteSaleCommand.DeferPhysicalStockDeduction = true` yeniden kullanılarak fiziksel stok düşülmeden `StockReservations(ReferenceType="CustomerCustody", ExpiresAt=null)` kaydı açılır (sıfır kod tekrarı).
- **Canlı Eventler:** Satış veya iade tamamlandığında `WorkstationDataChangedEvent` (`"Sales"`, `"Inventory"`, `"CustomerLedger"`, `"Finance"`) yayınlanır.

### 2.3 RBAC Kasiyer Kalkanı & Entegre Satış Geçmişi / İade
- `IApplicationAuthorizationService` zorunlu:
  - `ViewCosts` yetkisi yoksa alış maliyeti ve marj hiç gösterilmez (`0m`).
  - Rol bazlı iskonto üst sınırı (standart kasiyer max `%15`, yönetici sınırsız) + maliyet altı satışta yönetici yetkisi & zorunlu gerekçe (`ActivityLog`).
  - `ProcessReturns` yetkisi olmadan iade aksiyonu kapalı.
- **Satır İçi Çekmeceler (`0` yeni `ShowDialog()`):** `SalesReturnWindow.ShowDialog()` ve `QuickAddCustomer` modalı yerine `DirectSalesWindow` içinde kaydırılabilir satır içi **Satış Geçmişi & Kısmi/Tam İade** (mevcut `IRetailTransactionService.SearchSalesAsync` + `GetReturnableSaleAsync` + `ReturnSaleAsync` append-only storno motorunu kullanır) ve **Hızlı Müşteri** çekmecesi.

### 2.4 Çift Modlu Fiş/Makbuz PDF (80mm Termal + A4) & Otomatik DMS
- `PdfService.GenerateThermalPosReceipt(SalesOrder, filePath)`: 80mm genişlik (`226pt`), keskin kurumsal başlık, kalem/iskonto/KDV, karma ödeme & para üstü, `DateTime.UtcNow.ToLocalTime()` (`G14=0`).
- `PdfService.GeneratePosReturnReceipt(SalesReturn, filePath)`: Append-only iade/storno makbuzu (A4).
- Kayıtlı müşterili her POS satış/iade PDF'i otomatik `ICustomerDocumentService.UploadBytesAsync` (`Category = InvoiceReceipt`, `SourceModule = "DirectSales"`) ile arşivlenir.

### 2.5 Minimal İdempotent PostgreSQL DDL (`DatabaseInitializationService.cs`)
Mevcut `SalesOrders`, `SalesOrderItems`, `SalesReturns`, `SalesReturnItems`, `SalesReturnPayments` tabloları diskte zaten mevcuttur; yalnız kalıcı sepet parkı ve 500k sorgu performansı için 1 hafif tablo + 2 indeks eklenir:

```sql
CREATE TABLE IF NOT EXISTS "ParkedPosCarts" (
  "Id" serial PRIMARY KEY,
  "WarehouseId" integer NOT NULL REFERENCES "Warehouses"("Id") ON DELETE CASCADE,
  "CustomerId" integer NULL REFERENCES "Customers"("Id") ON DELETE SET NULL,
  "Label" varchar(160) NOT NULL,
  "CashierName" varchar(128) NOT NULL DEFAULT 'Kasiyer',
  "GlobalDiscountPercent" numeric(5,2) NOT NULL DEFAULT 0,
  "ItemsJson" text NOT NULL DEFAULT '[]',
  "ParkedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
  "ExpiresAtUtc" timestamp with time zone NULL
);
CREATE INDEX IF NOT EXISTS "IX_ParkedPosCarts_Warehouse_ParkedAt"
  ON "ParkedPosCarts" ("WarehouseId", "ParkedAtUtc" DESC);

CREATE INDEX IF NOT EXISTS "IX_SalesOrders_Date_Status"
  ON "SalesOrders" ("Date" DESC, "Status");
```

---

## Bölüm 3 — 3 Aşamalı Cerrahi Uygulama Paketleri (YAML)

```yaml
PAKET_DS1:
  ad: "500k Sunucu Taraflı POS Okuma + RBAC Kasiyer Kalkanı + İdempotent DDL + IDisposable/Event + 1366x768 & 3-Tema"
  kapsam:
    - "DatabaseInitializationService.cs + PosModels.cs + AppDbContext.cs: ParkedPosCart entity & Bölüm 2.5 idempotent DDL + IX_SalesOrders_Date_Status."
    - "IPosReadService / PosReadService: Sınırsız Inventories.ToListAsync() ve VM içi AppDbContext kaldır -> Barkod öncelikli ILike arama + tek gruplu SQL Fiziksel/Ayrılan/Satılabilir stok + sık satılanlar + ILike müşteri araması + sunucu tarafı ViewCosts maskesi."
    - "DirectSalesViewModel.cs + DirectSalesWindow.xaml.cs: IApplicationAuthorizationService (ViewCosts, iskonto/maliyet altı kalkanı), IDisposable + PropertyChanged/CTS temizliği, DateTime.UtcNow, satış sonrası WorkstationDataChangedEvent(Sales/Inventory/CustomerLedger/Finance)."
    - "DirectSalesWindow.xaml: 20 ham emoji temizliği, tüm tutar/stok/tarih alanlarında Tabular, tüm buton/girdilerde AutomationProperties.Name, 3 tema WCAG >=4.5:1 kontrast ve 1366x768 @ 125% DPI tam klavye kısayol matrisi (F2/F4/F5/F6/F8/F9/F10/F12)."

PAKET_DS2:
  ad: "Kalıcı Sepet Park Et + Satır İçi Satış Geçmişi & Append-Only İade + Hızlı Banknot/Emanet + 0 ShowDialog"
  kapsam:
    - "IPosCartParkService (veya IRetailTransactionService): ParkedPosCarts DB kalıcı park/geri çağır/sil (çoklu PC uyumlu, stok kilitlemez)."
    - "DirectSalesWindow.xaml + DirectSalesViewModel.cs: SalesReturnWindow.ShowDialog() ve QuickAddCustomer ShowDialog() kaldır -> satır içi 'Satış Geçmişi & Tam/Kısmi İade' çekmecesi (mevcut IRetailTransactionService.SearchSalesAsync/GetReturnableSaleAsync/ReturnSaleAsync üzerine) + satır içi Hızlı Müşteri çekmecesi."
    - "Ödeme & Emanet: Hızlı banknot tuşları (50/100/200/500/1000 ₺) + canlı para üstü (Tabular) + opsiyonel 'Mağazada Emanet Bırak' (DeferPhysicalStockDeduction=true + CustomerCustody rezervasyonu) + vadeli satışta canlı ICustomerLedgerService risk bandı."

PAKET_DS3:
  ad: "80mm Termal & A4 Satış/İade Makbuzu PDF + Otomatik DMS + Günlük Kasa Özeti + SalesController API Sertleştirme"
  kapsam:
    - "PdfService.cs: GenerateThermalPosReceipt (80mm termal fiş PDF) + GeneratePosReturnReceipt (A4 iade/storno makbuzu PDF, DateTime.UtcNow.ToLocalTime(), G14=0) + kayıtlı müşteride otomatik ICustomerDocumentService.UploadBytesAsync DMS arşivi."
    - "Günlük Kasa & Satış Özeti: GetDailyCashSummaryAsync (Nakit/Kart/Havale/Vadeli/İade, 0-LLM) -> POS alt/üst şeridinde canlı özet + Dashboard/Finance köprüsü."
    - "KamatekCrm.API/Controllers/SalesController.cs: pageSize<=100 tavanı, GetDailySummary SQL agregasyonu (ToListAsync kaldırma), ExportSales tarih/satır sınırı ve ProcessSale -> IRetailTransactionService birleştirmesi (StockReservations bypass kapatma)."
```
