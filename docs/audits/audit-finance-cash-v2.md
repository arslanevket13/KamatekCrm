# Finans & Kasa — Hazine, Gün Sonu Mutabakatı, Gider & Nakit Akışı 360 Denetim Raporu (v2)

> **Tarih:** 2026-12-14 | **Kapsam:** Yalnızca Finans & Kasa modülü (`FinanceView.xaml*`, `FinanceViewModel.cs`, `CashTransaction`, `FinancialTransactionPolicy.cs`, `TransactionReadService.cs`, `FinanceController.cs`, `PdfService` finans raporları, `Dashboard`/`ManagerAgenda` nakit köprüsü).  
> **Doğrulama:** `kamatek-local-worker` (sıralı 2 grup `deep` tarama) + `codemap_peek (<=60 satır)` `%100 [VERIFIED]` + `Select-String` çapraz modül kasa yazım taraması.

---

## Bölüm 1 — Envanter, Para Akışı Tutarlılık Matrisi & P0/P1 Kırıklar

### 1.1 Modül Envanteri

| Bileşen | Durum | Disk Kanıtı |
|---|---|---|
| `CashTransaction` & `Transaction` Entity | `[YARIM]` | `KamatekCrm.Shared/Models/ERP/SalesModels.cs:74-143` — `CashTransaction`'da `AccountId`, `ReversalOfId`, `IsReversed`, `SourceModule`, `SourceEntityId` yok. |
| `FinanceView.xaml` & `FinanceViewModel.cs` | `[YARIM]` | `337` + `383` satır — VM içinde doğrudan `AppDbContext`, sınırsız `ToListAsync()`, fiziksel `Remove()`, `16` ham emoji, `0` `Tabular`, `1` `AutomationProperties.Name`, `IDisposable` ve canlı event yok. |
| `FinancialAccounts` (Nakit/Banka/POS) & Virman | `[YOK]` | Çoklu hesap tablosu, açılış bakiyesi ve hesaplar arası virman akışı yok. |
| `CashDayClosings` (Gün Sonu Z-Raporu & Gün Kilidi) | `[YOK]` | Fiziksel sayım, fazla/açık fark kaydı ve kapanmış gün kilidi yok. |
| `RecurringExpenses` (Tekrarlayan Sabit Giderler) | `[YOK]` | Aylık kira/elektrik/personel şablonu ve tek tık/otomatik tahakkuk yok. |
| `IFinanceReadService` / `IFinanceCommandService` | `[YOK]` | Sunucu taraflı 500k SQL agregasyon + append-only storno komut servisi yok. |
| `FinanceController.cs` (Web API) | `[KOPUK]` | `KamatekCrm.API/Controllers/FinanceController.cs:1-131` — sınırsız `ToListAsync()`, `CashIncome`/`CardIncome`'ı eksi sayan kritik hesap hatası, `TotalSpent`'i alacak sanan hata, `pageSize` tavanı ve RBAC yok. |
| Finans PDF (Z-Raporu / Defter / Kâr-Zarar) & CSV | `[YOK]` | `PdfService.cs` içinde 0 finans/kasa raporu; mali müşavir UTF-8 BOM CSV ihracı yok. |
| `FinancialTransactionPolicy.cs` | `[VAR]` | `KamatekCrm.Application/Services/FinancialTransactionPolicy.cs:1-51` — gelir/gider sınıflandırması doğru ancak `FinanceController` bunu kullanmıyor! |

### 1.2 Para Akışı Tutarlılık Matrisi (`CashTransactions` Yazım Noktaları — `[VERIFIED]`)

| Kaynak Modül | Dosya:Satır | `CashTransactions` Yazımı | Tutarlılık / Sorun |
|---|---|---|---|
| **Direkt Satış (POS) & Malzeme Teklifi Satışı** | `RetailTransactionService.cs:197, 466` | `CashIncome` / `CardIncome` / `TransferIncome` (satış) + `CashExpense` / `CardExpense` (iade) | `[VAR]` Tutarlı, `SalesOrderId` / `SalesReturnId` bağlı. Ancak `FinanceController.GetCashPosition` (`:35`) yalnız `Income` baktığı için bu gelirleri **EKSİ** topluyor! |
| **Müşteri Tahsilat / Çek-Senet / Storno** | `CustomerLedgerService.cs:206, 317, 553, 704` | `CashIncome` / `CardIncome` / `TransferIncome` ve storno ters kayıt | `[VAR]` Append-only tutarlı; `AccountId` ve `SourceModule` kolonları eksik. |
| **Tedarikçi Ödeme / İade / Storno** | `PurchasingCommandService.cs:397, 484, 684, 1049, 1149` | `CashExpense` / `TransferExpense` + ters kayıt | `[VAR]` Append-only tutarlı; `SupplierId`/`PurchaseOrderId` doğrudan kasa satırında taşınmıyor (`SourceEntityId` yok). |
| **Teknik Servis Tahsilatı** | `ServiceJobCommandService.cs:3718, 3757, 3796` | `CashIncome` / `CardIncome` / `TransferIncome` | `[VAR]` Tutarlı; `SourceModule="ServiceJob"` / `SourceEntityId` eksik. |
| **Manuel Gider & Silme (Finans Ekranı)** | `FinanceViewModel.cs:319, 361` | Doğrudan `AppDbContext.Add` + **FİZİKSEL `Remove()`** | `[KOPUK / P0]` Append-only ihlali, `SaveChanges` senkron, audit/event yok, `IsBusy` koruması yok. |
| **Web API (`FinanceController` / `SalesDomainService`)** | `FinanceController.cs:93`, `SalesDomainService.cs:136` | Doğrudan `_context.CashTransactions.Add` (doğrulamasız) | `[KOPUK / P0]` Overposting, `Amount <= 0` engeli yok, `ViewFinance` RBAC yok, `SalesDomainService` eski bypass yolu. |

### 1.3 P0 / P1 Kırıklar Tablosu (`[VERIFIED]`)

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt |
|---|---|---|---|---|
| **P0-1** | `FinanceViewModel.cs:355-363` | `DeleteTransaction` fiziksel `context.CashTransactions.Remove(transaction)` çalıştırıyor; `AddExpense` (`:318-320`) VM içinde senkron `SaveChanges()` yapıyor. | Append-only finansal denetim zinciri kopar; silinen kasa hareketi geri izlenemez, UI donar. | `[VERIFIED]` |
| **P0-2** | `FinanceViewModel.cs:226-240` | `RefreshAsync` `startDate` öncesi TÜM kasa hareketlerini (`ToListAsync()`) ve dönemin tamamını RAM'e çekip bellek içi `.Sum()` yapıyor (`G16 WARN`). | 500k kayıtta OOM / ekran kilitlenmesi. | `[VERIFIED]` |
| **P0-3** | `FinanceController.cs:32-49` | `GetCashPosition` tüm `CashTransactions` tablosunu `ToListAsync()` ile çekiyor ve `TransactionType == Income ? + : -` yazdığı için `CashIncome`/`CardIncome` gelirlerini **NEGATİF** topluyor! | Kasa bakiyesi ve günlük gelir API'de tamamen yanlış döner + 500k OOM. | `[VERIFIED]` |
| **P0-4** | `FinanceController.cs:59-106` | `GetAccountsSummary` (`:103-105`) müşteri alacağını `Customers.Sum(TotalSpent)` hesaplıyor; `GetCashTransactions` `pageSize` sınırı ve `AsNoTracking` yok; `CreateCashTransaction` overposting/RBAC açık. | Yanlış alacak raporu, API DoS ve yetkisiz kasa kaydı. | `[VERIFIED]` |
| **P0-5** | `FinanceViewModel.cs:214-220` | `DateTime.SpecifyKind(SelectedDate.Date, DateTimeKind.Utc)` yerel gün sınırını UTC'ye çevirmiyor (`UTC+3` kayması) + `TransferIncome` `CashIncome` içine karışıyor (`:249`). | Gece 00:00–03:00 işlemleri önceki güne kayar; Nakit ile Havale birbirine karışır. | `[VERIFIED]` |
| **P1-1** | `FinanceViewModel.cs:24, 180` | `IDisposable` yok, `WorkstationDataChangedEvent` dinlemiyor/yayınlamıyor, `IApplicationAuthorizationService` (`ViewFinance`/`ViewCosts`) yok, `CanExecute` `IsBusy` kontrol etmiyor. | Başka ekranda yapılan satış/tahsilat Finans ekranını canlı güncellemez; çift tıklama riski. | `[VERIFIED]` |
| **P1-2** | `FinanceView.xaml:80-315` | `16` ham emoji, `0` `Typography.NumeralAlignment="Tabular"`, `1` `AutomationProperties.Name`, dar `1366×768 @ 125%` DPI'da sabit genişlikli giriş satırı. | Kurumsal masaüstü erişilebilirlik ve hizalama standart ihlali. | `[VERIFIED]` |
| **P1-3** | `PdfService.cs`, `SalesModels.cs` | Çoklu kasa/banka hesabı, virman, gün sonu Z-raporu, tekrarlayan gider, COGS Kâr/Zarar, 3 modlu finans PDF ve UTF-8 BOM CSV ihracı yok. | KOBİ & kurumsal günlük hazine/mutabakat döngüsü eksik. | `[VERIFIED]` |

> **Elenen False-Positive'ler (Yerel İşçi Doğrulaması):**
> 1. `FinanceViewModel.RefreshAsync` çift sayım iddiası → `CardIncome` açıkça hariç tutuluyor (yalnız `TransferIncome` `CashIncome` içine karışıyor).
> 2. `FinanceController.cs:50, 91` `DateTime.Now` iddiası → diskte `DateTime.UtcNow` kullanılıyor.
> 3. `FinancialTransactionPolicy.CalculateCustomerBalance` hatası iddiası → `Debt`/`Refund` pozitif, `Payment`/`CreditNote` negatif; muhasebe yönü doğru.

---

## Bölüm 2 — Finans & Kasa 360 Mimarisi (Esnaf Sadeliği ↔ 500k Çoklu-PC Hazine)

### 2.1 Sunucu Taraflı 500k Okuma & Çoklu Hesaplar (`IFinanceReadService` / `IFinanceCommandService`)
- **`FinancialAccounts`:** İlk açılışta idempotent 3 varsayılan hesap seed edilir: `Ana Nakit Kasa` (`Cash`), `Banka Hesabı` (`Bank`), `POS Hesabı` (`Pos`). Eski `CashTransactions` kayıtları `AccountId == null` iken `PaymentMethod` üzerinden otomatik varsayılan hesaba eşlenir (veri kaybı `0`).
- **Atomik Hesaplar Arası Virman (`TransferBetweenAccountsAsync`):** Tek DB transaction içinde kaynak hesaptan `TransferExpense` + hedef hesaba `TransferIncome` (ortak `ReferenceNumber` + `SourceModule="Transfer"`); işletme gelir/gider KPI'larını şişirmez.
- **500k SQL Agregasyonu (`GetFinanceWorkspaceAsync` & `GetPagedCashTransactionsAsync`):**
  - Devir bakiye, Nakit, Kart/POS, Havale/Banka, Gider, Net Kasa ve Hesap Bazlı Bakiyeler **tek/hafif SQL agregasyonuyla** (`PostgreSQL` + `SQLite` uyumlu) hesaplanır; `0` sınırsız `ToListAsync()`.
  - Hareket defteri keyset/sayfalı (`Take <= 50`), yerel gün sınırları doğru `[startUtc, endUtc)` dönüşümüyle filtrelenir.

### 2.2 Append-Only Bütünlük, Kategori Giderleri & Tekrarlayan Ödemeler
- **Sıfır Fiziksel Silme:** `DeleteTransaction` kaldırılır; yerine **`ReverseCashTransactionAsync(int transactionId, string reason, string actor)`** gelir (`ReversalOfId`, `IsReversed = true`, ters `TransactionType`, zorunlu gerekçe + `AuditLog` + `WorkstationDataChangedEvent("Finance")`).
- **Kategori Bazlı Hızlı Gelir/Gider & Tekrarlayan Giderler (`RecurringExpenses`):** `Kira`, `Elektrik/Fatura`, `Yakıt/Araç`, `Personel`, `Kargo`, `Vergi`, `Bakım`, `Diğer` kategorileri; aylık sabit gider şablonlarından tek tıkla tahakkuk (`PostRecurringExpenseAsync`).

### 2.3 Gün Sonu Kasa Sayımı (Z-Raporu) & Kapanmış Gün Kilidi (`CashDayClosings`)
- Açılış bakiyesi + gün içi beklenen `Nakit / Kart / Havale / İade` toplamları vs kasiyerin girdiği **`Sayılan Fiziksel Nakit`** → otomatik **`Fazla / Açık`** fark hesabı ve zorunlu açıklama.
- Kapatılan güne (`CashDayClosings.IsLocked = true`) geriye dönük manuel hareket veya storno engellenir; yalnızca `AccessSettings` / yönetici yetkisiyle gerekçeli düzeltme kaydı açılabilir.

### 2.4 Birleşik Alacak/Borç Yaşlandırma, 30 Günlük Nakit Akışı & Gerçek COGS Kâr/Zarar (0-LLM)
- **Birleşik Yaşlandırma:** `Transactions` (Müşteri açık alacakları: `RemainingAmount > 0`) + `SupplierTransactions` / `PurchaseInvoices` (Tedarikçi açık borçları) tek SQL özette `Gecikmiş / 0-7g / 8-30g / 30+g` kırılımı + 30 günlük net nakit projeksiyonu.
- **Gerçek Kâr/Zarar (`GetProfitLossSummaryAsync`):** Dönemlik Satış Hasılatı − İadeler − COGS (`SalesOrderItems` × `Product.AverageCost/PurchasePrice`) − İşletme Giderleri = **Brüt Kâr / Net Kâr**. Sunucu tarafında **`ApplicationPermission.ViewCosts`** yoksa maliyet/COGS/kâr alanları `0m` maskelenir!

### 2.5 3 Modlu PDF, Mali Müşavir CSV, Deep-Link & API Sertleştirme
- **3 Modlu QuestPDF (`PdfService`):** (1) `GenerateCashDayClosingZReportPdf` (Z-Raporu), (2) `GenerateCashLedgerPdf` (Dönemlik Hareket Defteri), (3) `GenerateProfitLossSummaryPdf` (Gelir/Gider & Kâr/Zarar — `ViewCosts` korumalı). Tüm tarihler `DateTime.UtcNow.ToLocalTime()` (`G14=0`).
- **Mali Müşavir UTF-8 BOM CSV:** `Take <= 10.000` + `<= 366 gün` sınırıyla `;` ayraçlı, Excel uyumlu UTF-8 BOM dışa aktarım.
- **Kaynak Deep-Link & API:** Hareket satırından `SalesOrder` / `Customer` / `Supplier` / `PurchaseOrder` tek tık geçiş; `FinanceController` tamamen `IFinanceReadService` / `IFinanceCommandService` üzerine alınır (`pageSize <= 100`, `ViewFinance` RBAC, doğru `FinancialTransactionPolicy` & gerçek `RemainingAmount` alacak hesabı).

### 2.6 Minimal İdempotent PostgreSQL DDL (`DatabaseInitializationService.cs`)

```sql
CREATE TABLE IF NOT EXISTS "FinancialAccounts" (
  "Id" serial PRIMARY KEY,
  "Name" varchar(120) NOT NULL,
  "AccountType" varchar(32) NOT NULL DEFAULT 'Cash',
  "Currency" varchar(8) NOT NULL DEFAULT 'TRY',
  "OpeningBalance" numeric(18,2) NOT NULL DEFAULT 0,
  "IsDefault" boolean NOT NULL DEFAULT false,
  "IsActive" boolean NOT NULL DEFAULT true,
  "CreatedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
);

ALTER TABLE "CashTransactions"
  ADD COLUMN IF NOT EXISTS "AccountId" integer NULL REFERENCES "FinancialAccounts"("Id") ON DELETE SET NULL,
  ADD COLUMN IF NOT EXISTS "ReversalOfId" integer NULL REFERENCES "CashTransactions"("Id") ON DELETE SET NULL,
  ADD COLUMN IF NOT EXISTS "IsReversed" boolean NOT NULL DEFAULT false,
  ADD COLUMN IF NOT EXISTS "SourceModule" varchar(48) NULL,
  ADD COLUMN IF NOT EXISTS "SourceEntityId" integer NULL;

CREATE INDEX IF NOT EXISTS "IX_CashTransactions_Date_Type"
  ON "CashTransactions" ("Date" DESC, "TransactionType");
CREATE INDEX IF NOT EXISTS "IX_CashTransactions_Account_Date"
  ON "CashTransactions" ("AccountId", "Date" DESC);

CREATE TABLE IF NOT EXISTS "CashDayClosings" (
  "Id" serial PRIMARY KEY,
  "ClosingDateLocal" date NOT NULL,
  "AccountId" integer NULL REFERENCES "FinancialAccounts"("Id") ON DELETE SET NULL,
  "OpeningBalance" numeric(18,2) NOT NULL DEFAULT 0,
  "ExpectedCash" numeric(18,2) NOT NULL DEFAULT 0,
  "CountedCash" numeric(18,2) NOT NULL DEFAULT 0,
  "Variance" numeric(18,2) NOT NULL DEFAULT 0,
  "CardTotal" numeric(18,2) NOT NULL DEFAULT 0,
  "BankTotal" numeric(18,2) NOT NULL DEFAULT 0,
  "ExpenseTotal" numeric(18,2) NOT NULL DEFAULT 0,
  "Notes" varchar(500) NULL,
  "IsLocked" boolean NOT NULL DEFAULT true,
  "ClosedBy" varchar(128) NOT NULL DEFAULT 'Sistem',
  "ClosedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_CashDayClosings_Date_Account"
  ON "CashDayClosings" ("ClosingDateLocal", COALESCE("AccountId", 0));

CREATE TABLE IF NOT EXISTS "RecurringExpenses" (
  "Id" serial PRIMARY KEY,
  "Title" varchar(160) NOT NULL,
  "Category" varchar(80) NOT NULL DEFAULT 'Genel',
  "Amount" numeric(18,2) NOT NULL DEFAULT 0,
  "AccountId" integer NULL REFERENCES "FinancialAccounts"("Id") ON DELETE SET NULL,
  "DayOfMonth" integer NOT NULL DEFAULT 1,
  "LastPostedDateUtc" timestamp with time zone NULL,
  "IsActive" boolean NOT NULL DEFAULT true,
  "CreatedBy" varchar(128) NOT NULL DEFAULT 'Sistem',
  "CreatedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC')
);
```

---

## Bölüm 3 — 3 Aşamalı Cerrahi Uygulama Paketleri (YAML)

```yaml
PAKET_F1:
  ad: "500k Sunucu Taraflı Finans & Çoklu Hesaplar + Append-Only Storno + İdempotent DDL + RBAC + 0 Emoji/Tabular/1366"
  kapsam:
    - "DatabaseInitializationService.cs + FinanceModels + AppDbContext.cs: FinancialAccounts, CashDayClosings, RecurringExpenses + CashTransactions ek kolonları & indeksleri + 3 varsayılan hesap seed."
    - "IFinanceReadService / FinanceReadService & IFinanceCommandService / FinanceCommandService: 500k SQL agregasyonu (devir/nakit/banka/POS/gider/net), sayfalı hareket listesi (Take <= 50), yerel gün UTC dönüşümü, hesaplar arası virman, kategori gelir/gider kaydı ve append-only storno (sıfır fiziksel silme)."
    - "FinanceViewModel.cs + FinanceView.xaml: VM içi AppDbContext ve Remove() kaldır, IDisposable + WorkstationDataChangedEvent('Finance'/'Sales'/'CustomerLedger'/'Purchasing'), IApplicationAuthorizationService (ViewFinance/ViewCosts), 16 ham emoji temizliği, Tabular, AutomationProperties.Name, 3 tema ve 1366x768 @ 125% DPI uyum."

PAKET_F2:
  ad: "Gün Sonu Kasa Sayımı (Z-Raporu) & Gün Kilidi + Tekrarlayan Giderler + Birleşik Yaşlandırma/30g Nakit Akışı + COGS Kâr/Zarar"
  kapsam:
    - "IFinanceCommandService / IFinanceReadService: Gün sonu kasa sayımı (CashDayClosings), fazla/açık fark hesabı, kapanmış gün kilidi (yönetici istisnalı) ve tekrarlayan sabit gider tahakkuku (RecurringExpenses)."
    - "Birleşik Müşteri Alacak + Tedarikçi Borç yaşlandırma (Gecikmiş / 0-7g / 8-30g / 30+g) + 30 günlük nakit akışı projeksiyonu."
    - "COGS tabanlı dönemlik Kâr/Zarar özeti (sunucu tarafı ApplicationPermission.ViewCosts maskeli) + hareket satırından kaynak modül (SalesOrder/Customer/Supplier/PurchaseOrder) tek tık deep-link."
    - "FinanceView.xaml: Satır içi çekmeceler (0 ShowDialog) — Gün Sonu Sayım, Virman, Storno Gerekçesi ve Tekrarlayan Giderler."

PAKET_F3:
  ad: "3 Modlu Finans PDF + Mali Müşavir UTF-8 BOM CSV + Dashboard/Ajanda Köprüsü + FinanceController API Sertleştirme"
  kapsam:
    - "PdfService.cs (ve PDF arayüzü): GenerateCashDayClosingZReportPdf, GenerateCashLedgerPdf, GenerateProfitLossSummaryPdf (ViewCosts korumalı, DateTime.UtcNow.ToLocalTime(), G14=0)."
    - "Mali Müşavir UTF-8 BOM CSV ihracı (<= 366 gün, Take <= 10.000) + FinanceView aksiyon çubuğu."
    - "KamatekCrm.API/Controllers/FinanceController.cs: GetCashPosition/GetAccountsSummary/GetCashTransactions/CreateCashTransaction tamamen IFinanceReadService & IFinanceCommandService üzerine alınır (0 ToListAsync OOM, doğru Income/Expense & RemainingAmount, pageSize<=100, ViewFinance RBAC)."
    - "DashboardViewModel & ManagerAgendaViewModel: Canlı nakit/banka bakiyesi ve 7 günlük vade/sabit gider uyarı köprüsü."
```
