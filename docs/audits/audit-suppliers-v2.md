# KamatekCRM — Tedarikçiler (Suppliers 360) Derin Denetim ve Çift Ölçekli Ürün Mimarisi (v2)

> **Denetim Modu:** Kapı 1 (Strict Read-Only — hiçbir `.cs`/`.xaml` dosyasına dokunulmadı; `dotnet build/test/run` çalıştırılmadı)  
> **Yerel İşçi Durumu:** `kamatek-local-worker` (`127.0.0.1:9931`, Qwen3.5-4B-MTP) çevrimiçi; `-np 1` kuralına uygun olarak **3 ana dosya** (`SuppliersViewModel.cs`, `SuppliersController.cs`, `SuppliersView.xaml`) sırayla tekil çağrılarla tarandı, kritik satırlar `Select-String` + `codemap_peek` ile doğrulandı.  
> **Çalışma Zamanı Logu:** `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` diskte mevcut değil.  
> **Statik Kapı (`kamatek-guard.ps1`):** `exit 0 | CRIT=0 | WARN=101 | IGNORED=3` — `Supplier*` dosyalarında **0 CRIT, 0 WARN** (`G01-G16` temiz).

---

## Bölüm 1: Güncel Altyapı Envanteri & `[VERIFIED]` P0/P1 Kırık Tablosu

### 1.1 Güncel Altyapı Envanteri (S1/S2/S3 Sonrası Disk Gerçeği)

| Katman / Yetenek | Mevcut Durum (Diskte Doğrulanmış) | Etiket | Detay & Boşluk |
| :--- | :--- | :---: | :--- |
| **Tedarikçi Temel Modeli & DDL** (`SupplierModels.cs:7-23`, `DatabaseInitializationService.cs`) | `Supplier` (`Balance`, `PaymentTermDays`, `CreditLimit`, `Iban`, `TaxNumber`, `IsActive`) + `SupplierTransactions` + `PurchaseOrderDocuments` tablosu ve idempotent DDL mevcut | `[VAR]` | `SupplierContacts`, `SupplierProducts`, `SupplierDocuments`, `SupplierRmas` tabloları yok. |
| **Tedarikçi Cari Defteri & Tekil Ödeme** (`PurchasingCommandService.cs`, `SuppliersViewModel.cs:58-227`, `SuppliersView.xaml:225-320`) | `RecordSupplierPaymentAsync` (`CashTransaction` + `SupplierTransaction(Payment)` + `Balance` düşümü), `GetSupplierLedgerAsync`, 3 KPI kartı, `IBAN Kopyala` ve satır içi `Ödeme Yap` overlay çekmecesi mevcut | `[YARIM]` | **4 Kova Vade Yaşlandırma** (`Güncel / 1-30 / 31-60 / 61+`), **append-only Storno (ters kayıt)**, karma ödeme/çek-senet, `Ctrl+V` ödeme dekontu ve **PDF Cari Ekstre / WhatsApp Mutabakat** yok. |
| **RBAC `ViewCosts` Kalkanı** (`SuppliersViewModel.cs`, `SuppliersView.xaml:261`) | `ApplicationPermission.ViewCosts` S1'de eklendi ancak `SuppliersViewModel`'e bağlanmadı | `[KOPUK]` | `SuppliersView.xaml:261` bağlı ürünlerdeki `PurchasePrice` (`Alış`) sütunu, `Balance` ve `CreditLimit` tüm rollere açık! |
| **500k Ölçek & API Sorguları** (`SuppliersViewModel.cs:239,317`, `SuppliersController.cs:24-98`) | Temel arama ve listeleme çalışıyor | `[KOPUK]` | `repo.GetAllAsync()` / `FindAsync()` tüm tedarikçi ve ürünleri belleğe çekiyor; API `GetSuppliers` ve `GetSupplierBalances` `AsNoTracking()` ve sayfalama (`Skip/Take`) kullanmıyor. |
| **Yaklaşan Vade Ajanda Köprüsü** (`ManagerAgendaViewModel.cs`, `ManagerAgendaView.xaml`, `DashboardViewModel.cs`) | `ManagerAgendaViewModel` içinde `UpcomingSupplierDues` verisi yükleniyor | `[KOPUK]` | `ManagerAgendaView.xaml` ve `DashboardViewModel.cs` içinde `UpcomingSupplierDues` için **hiçbir UI binding'i yok**; veri bellekte kalıp ekrana yansımıyor. |
| **PDF Tedarikçi Ekstresi & PO PDF** (`PdfService.cs:1486, 2675`) | `GeneratePurchaseOrder(PurchaseOrder, ...)` var; `GenerateCustomerStatement(...)` var | `[YARIM]` | `GenerateSupplierStatement(Supplier, ...)` yok; kullanıcı onaylı WhatsApp mutabakat metni yok. |
| **Çoklu Yetkili Kişiler** (`SupplierContacts`) | Yalnızca tek `Supplier.ContactPerson` metin alanı var | `[YOK]` | Satış / Muhasebe / Teknik yetkililerini ayrı telefon/e-posta/birincil işaretleme ile yönetme yok. |
| **Ürün-Fiyat Kataloğu & Kıyaslama** (`SupplierProducts`) | `Product.SupplierId` yalnızca 1:1 tek tedarikçi tutuyor | `[YOK]` | Aynı ürünü birden fazla tedarikçiden (`SupplierSku`, `LastUnitCost`, `LeadTimeDays`, `MinOrderQty`, `LastPurchasedAtUtc`) kıyaslama ve son fiyat artış geçmişi yok. |
| **0-LLM Performans Karnesi** | `PurchaseOrders`, `PurchaseOrderReceipts`, `PurchaseReturns` verisi mevcut | `[YOK]` | Zamanında teslimat %, ortalama teslim günü, iade/kusur oranı ve 12 aylık alım hacmi hesaplaması/UI yok. |
| **Tedarikçi RMA / Garanti İade Motoru** (`SupplierRmas`) | Yalnızca satın alma faturası iadesi (`PurchaseReturn`) var | `[YOK]` | Arızalı/garantili parça çıkışı -> durum takibi (`Gönderildi -> İncelemede -> Değişim / Alacak Dekontu / Red`) -> Alacak Dekontunun borçtan otomatik mahsubu yok. |
| **Tedarikçi Belge/Fiyat Listesi DMS** (`SupplierDocuments`) | `PurchaseOrderDocuments` sipariş bazlı var | `[YOK]` | Tedarikçi kartı düzeyinde sözleşme, fiyat listesi, vergi levhası ve ödeme dekontu `Ctrl+V` arşivi (müşteri FK'sına zorlamadan) yok. |

---

### 1.2 `[VERIFIED]` P0 / P1 Kırık ve Risk Tablosu

| Öncelik | Dosya:Satır | Sorun | Risk / Etki | Kanıt |
| :---: | :--- | :--- | :--- | :--- |
| **P0** | `KamatekCRM/Views/SuppliersView.xaml:261` & `SuppliersViewModel.cs:22-35` | `SuppliersViewModel` `IApplicationAuthorizationService` almıyor, `CanViewCost` yok; `SuppliersView.xaml:261` `Alış` (`PurchasePrice`) sütunu + `Balance`/`CreditLimit` herkese açık | Teknisyen/danışma tedarikçi alış fiyatlarını ve firma borç bakiyesini görür | `SuppliersView.xaml:261` (`Binding="{Binding PurchasePrice}"`, `BindingProxy` yok) |
| **P0** | `KamatekCRM/ViewModels/SuppliersViewModel.cs:317-321, 239-243` | Sınırsız `repo.GetAllAsync()` ve `FindAsync()` (sayfalama, `Take`, `AsNoTracking` yok) | 500k ürün/büyük tedarikçi listesinde UI donması ve bellek şişmesi | `SuppliersViewModel.cs:317` `GetAllAsync`, `239` `FindAsync` |
| **P0** | `KamatekCRM/ViewModels/SuppliersViewModel.cs:370-373` | `repo.Update(SelectedSupplier)` tüm entity'yi detached güncelliyor + `DbUpdateConcurrencyException` yakalamıyor | Başka PC'de mal kabul/ödeme ile değişen `Supplier.Balance` değerini eski bellekteki bakiye ile sessizce ezme riski | `SuppliersViewModel.cs:370` `repo.Update(SelectedSupplier)` |
| **P0** | `KamatekCRM/ViewModels/SuppliersViewModel.cs:388-401` | `DeleteSupplier()` içinde RBAC (`DeleteRecords`) yok, bakiye/açık PO kontrolü yok, hard `Remove()` yapıyor | Borçlu/açık siparişli tedarikçinin yetkisizce silinmesi veya FK hatası | `SuppliersViewModel.cs:400` `Remove(SelectedSupplier)` |
| **P0** | `KamatekCrm.API/Controllers/SuppliersController.cs:24-49, 84-99` | `GetSuppliers` & `GetSupplierBalances` sınırsız `ToListAsync()` + `AsNoTracking()` eksik; `GetSupplier` sınırsız `Include(PurchaseOrders)` | Büyük veri setinde API bellek/gecikme ve gereksiz EF change-tracker yükü | `SuppliersController.cs:24, 44, 84-99` |
| **P1** | `KamatekCRM/ViewModels/SuppliersViewModel.cs:272-273` | `CanSaveSupplier` ve `CanDeleteSupplier` `!IsBusy` kontrolü yapmıyor | Çift tıklamada eşzamanlı `SaveSupplier`/`DeleteSupplier` yarışı | `SuppliersViewModel.cs:272-273` |
| **P1** | `KamatekCRM/ViewModels/ManagerAgendaViewModel.cs` ↔ `ManagerAgendaView.xaml` & `DashboardViewModel.cs` | `UpcomingSupplierDues` VM'de yükleniyor ama XAML'de ve Dashboard'da hiç gösterilmiyor | Yaklaşan/geciken tedarikçi vadeleri yönetici gözünden kaçıyor | `Select-String` `ManagerAgendaView.xaml` & `DashboardViewModel.cs`: `0` eşleşme |
| **P1** | `KamatekCRM/ViewModels/SuppliersViewModel.cs:58-227` | `SupplierTransaction.IsReversed` kolonu olmasına rağmen append-only **storno (ters kayıt)** metodu ve 4 kova vade yaşlandırma yok | Hatalı ödeme/borç kaydı düzeltilemiyor; geciken borç yaşlandırması görülemiyor | `PurchasingCommandService.cs` & `SuppliersViewModel.cs` |
| **P1** | `KamatekCRM/Views/SuppliersView.xaml:260-262` | `LinkedProducts` DataGrid'deki `TotalStockQuantity`, `PurchasePrice`, `SalePrice` sütunlarında `Typography.NumeralAlignment="Tabular"` ve sağ hizalama eksik; VKN kopyalama butonu yok | `1366×768 @ 125% DPI` ekranda rakam hizasızlığı ve kopyalama sürtünmesi | `SuppliersView.xaml:260-262` |
| **P1** | `KamatekCRM/Services/PdfService.cs:2673-2705` | `GenerateCustomerStatement` var ama `GenerateSupplierStatement` yok | Tedarikçiyle cari mutabakat için PDF ekstre alınamıyor | `PdfService.cs:2675` |

---

## Bölüm 2: Tedarikçiler 360 Çift Ölçekli Mimari & Çapraz Modül Akış Şeması

### 2.1 Çift Ölçek Tasarım İlkeleri (Aynı Ekran, İki Tempo)

| Boyut | 2 Kişilik Atölye / Esnaf (15 sn) | Büyük İşletme (500k Kayıt, Çoklu PC LAN, RBAC) |
| :--- | :--- | :--- |
| **Tedarikçi Listesi & Kart** | Anında arama → tek tık IBAN/VKN kopyala → "Ödeme Yap" veya "WhatsApp Mutabakat" | Server-side sayfalı `AsNoTracking` liste (`PageSize=40`), `xmin` güvenli alan bazlı update (`Balance` asla formdan ezilmez), soft-delete + bakiye/PO kilidi |
| **Cari (AP) & Ödeme** | Satır içi `Ödeme Yap` çekmecesi (Nakit/Havale/Kart/Çek) + `Ctrl+V` dekont yapıştır | 4 kova yaşlandırma (`Güncel / 1-30 / 31-60 / 61+`), append-only storno (ters kayıt + kasa storno), PDF Cari Ekstre, tam audit izi |
| **Fiyat Kıyaslama & Karne** | "Bu ürünü kim daha ucuza/hızlı veriyor?" tek bakışta gör | `SupplierProducts` çoklu katalog (`SupplierSku`, `LastUnitCost`, `LeadTimeDays`, `MinOrderQty`), 0-LLM Performans Karnesi (Zamanında %, Ort. Teslim Günü, İade %, 12 Ay Hacim) — tüm maliyetler `ViewCosts` korumalı |
| **RMA / Garanti İadesi** | Bozuk parçayı "Tedarikçiye RMA Aç" → değişim veya alacak dekontuyla kapat | `SupplierRmas` durum makinesi (`Sent -> Inspecting -> Replaced / CreditNote / Rejected`), Alacak Dekontu onayında atomik `SupplierTransaction(Return)` + `Supplier.Balance` düşümü |
| **Ergonomi & 3 Tema** | `0` yeni `ShowDialog()`, satır içi overlay çekmeceler, tek tık aksiyon şeridi | `1366×768 @ 125% DPI` uyumlu sekmeli detay (`Genel & Yetkililer` / `Cari & Yaşlandırma` / `Ürün Kataloğu & Karne` / `RMA & Belgeler`), `PremiumLight` / `MidnightDark` / `Glassmorphism` paritesi (`G04=0`), `Tabular` sayılar |

### 2.2 Çapraz Modül Akış Şeması

```mermaid
flowchart LR
    subgraph SUP360["Tedarikciler 360 (SuppliersView)"]
        CARD["Tedarikci Karti\n(VKN/IBAN Kopyala + Coklu Yetkili)"]
        AP["Cari (AP) & 4 Kova Yaslandirma\n(Odeme + Storno + PDF Ekstre + WA)"]
        CAT["Urun-Fiyat Katalogu\n(SupplierProducts + En Ucuz/Hizli)"]
        PERF["0-LLM Performans Karnesi\n(Zamaninda % / Ort. Gun / Iade %)"]
        RMA["RMA / Garanti Iade\n(Sent -> CreditNote / Replaced)"]
        SDOC["Tedarikci DMS (Ctrl+V)\n(Sozlesme / Fiyat Listesi / Dekont)"]
    end

    subgraph CROSS["Capraz Moduller"]
        PO["Satin Alma (PurchaseOrders)\n(Tek Tik Kritik Stok PO + Kismi Kabul)"]
        INV["Stok & Urunler\n(Burn-Rate + Maliyet + Stok Hareketi)"]
        FIN["Finans & Kasa\n(CashTransaction Odeme / Storno)"]
        AG["ManagerAgenda & Dashboard\n(Yaklasan Vade + Acik RMA Uyarisi)"]
    end

    CARD -->|"Tek Tik Kritik Stok PO"| PO
    PO -->|"Mal Kabul -> Son Alis & Termin Guncelle"| CAT
    PO -->|"Teslim & Iade Verisi"| PERF
    PO -->|"Borc + Vade"| AP
    AP -->|"Atomik Odeme / Storno"| FIN
    AP -->|"Ctrl+V Dekont"| SDOC
    RMA -->|"Alacak Dekontu -> Borctan Mahsup"| AP
    RMA -->|"Parca Cikisi / Degisim Girisi"| INV
    AP -->|"Vadesi Yaklasan / Geciken Borclar"| AG
    RMA -->|"Bekleyen Acik RMA"| AG
```

### 2.3 Minimal İdempotent PostgreSQL DDL (Yalnız Diskte Eksik Olan Tablo/Kolonlar)

> `Suppliers` (`PaymentTermDays`, `CreditLimit`, `Iban`), `SupplierTransactions` ve `PurchaseOrderDocuments` zaten S2A'da eklendi; aşağıdakiler **yalnızca yeni** 4 tablo ve 1 ek kolondur.

```sql
-- 1) SupplierTransactions: Ödeme dekontu bağı & ters kayıt (storno) referansı
ALTER TABLE "SupplierTransactions"
    ADD COLUMN IF NOT EXISTS "ReversedTransactionId" bigint NULL,
    ADD COLUMN IF NOT EXISTS "DocumentId" bigint NULL;

-- 2) Çoklu Yetkili Kişiler (Satış / Muhasebe / Teknik)
CREATE TABLE IF NOT EXISTS "SupplierContacts" (
    "Id" serial PRIMARY KEY,
    "SupplierId" integer NOT NULL REFERENCES "Suppliers"("Id") ON DELETE CASCADE,
    "FullName" varchar(150) NOT NULL,
    "RoleTitle" varchar(80) NOT NULL DEFAULT 'Satış',
    "Phone" varchar(40) NOT NULL DEFAULT '',
    "Email" varchar(150) NOT NULL DEFAULT '',
    "IsPrimary" boolean NOT NULL DEFAULT false,
    "Notes" varchar(300) NULL,
    "IsDeleted" boolean NOT NULL DEFAULT false,
    "CreatedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
);
CREATE INDEX IF NOT EXISTS "IX_SupplierContacts_SupplierId"
    ON "SupplierContacts" ("SupplierId") WHERE "IsDeleted" = false;

-- 3) Tedarikçi Ürün-Fiyat Kataloğu (Çoklu Tedarikçi Kıyaslama)
CREATE TABLE IF NOT EXISTS "SupplierProducts" (
    "Id" serial PRIMARY KEY,
    "SupplierId" integer NOT NULL REFERENCES "Suppliers"("Id") ON DELETE CASCADE,
    "ProductId" integer NOT NULL REFERENCES "Products"("Id") ON DELETE CASCADE,
    "SupplierSku" varchar(80) NOT NULL DEFAULT '',
    "LastUnitCost" numeric(18,2) NOT NULL DEFAULT 0,
    "Currency" varchar(8) NOT NULL DEFAULT 'TRY',
    "LeadTimeDays" integer NOT NULL DEFAULT 3,
    "MinOrderQty" integer NOT NULL DEFAULT 1,
    "LastPurchasedAtUtc" timestamptz NULL,
    "IsPreferred" boolean NOT NULL DEFAULT false,
    "UpdatedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc')
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_SupplierProducts_Supplier_Product"
    ON "SupplierProducts" ("SupplierId", "ProductId");
CREATE INDEX IF NOT EXISTS "IX_SupplierProducts_ProductId"
    ON "SupplierProducts" ("ProductId");

-- 4) Tedarikçi Belge / Sözleşme / Fiyat Listesi / Dekont DMS (Müşteri FK'sı YOK)
CREATE TABLE IF NOT EXISTS "SupplierDocuments" (
    "Id" bigserial PRIMARY KEY,
    "SupplierId" integer NOT NULL REFERENCES "Suppliers"("Id") ON DELETE CASCADE,
    "SupplierTransactionId" bigint NULL REFERENCES "SupplierTransactions"("Id") ON DELETE SET NULL,
    "Category" varchar(40) NOT NULL DEFAULT 'General', -- Contract|PriceList|TaxPlate|PaymentReceipt|Rma|General
    "FileName" varchar(260) NOT NULL,
    "RelativePath" varchar(500) NOT NULL,
    "MimeType" varchar(100) NOT NULL DEFAULT 'application/octet-stream',
    "SizeBytes" bigint NOT NULL DEFAULT 0,
    "Sha256" varchar(64) NOT NULL DEFAULT '',
    "UploadedAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
    "UploadedBy" varchar(128) NOT NULL DEFAULT '',
    "IsDeleted" boolean NOT NULL DEFAULT false
);
CREATE INDEX IF NOT EXISTS "IX_SupplierDocuments_SupplierId"
    ON "SupplierDocuments" ("SupplierId") WHERE "IsDeleted" = false;

-- 5) Tedarikçi RMA / Garanti İade Takibi
CREATE TABLE IF NOT EXISTS "SupplierRmas" (
    "Id" serial PRIMARY KEY,
    "RmaNumber" varchar(40) NOT NULL,
    "SupplierId" integer NOT NULL REFERENCES "Suppliers"("Id") ON DELETE RESTRICT,
    "ProductId" integer NOT NULL REFERENCES "Products"("Id") ON DELETE RESTRICT,
    "PurchaseOrderId" integer NULL REFERENCES "PurchaseOrders"("Id") ON DELETE SET NULL,
    "ServiceJobId" integer NULL REFERENCES "ServiceJobs"("Id") ON DELETE SET NULL,
    "SerialNumber" varchar(128) NULL,
    "Quantity" integer NOT NULL DEFAULT 1 CHECK ("Quantity" > 0),
    "UnitCost" numeric(18,2) NOT NULL DEFAULT 0,
    "Status" integer NOT NULL DEFAULT 0, -- 0:Sent, 1:Inspecting, 2:Replaced, 3:CreditNote, 4:Rejected
    "Reason" varchar(500) NOT NULL DEFAULT '',
    "ResolutionNote" varchar(500) NULL,
    "CreditNoteAmount" numeric(18,2) NOT NULL DEFAULT 0,
    "SupplierTransactionId" bigint NULL REFERENCES "SupplierTransactions"("Id") ON DELETE SET NULL,
    "SentAtUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
    "ResolvedAtUtc" timestamptz NULL,
    "CreatedBy" varchar(128) NOT NULL DEFAULT ''
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_SupplierRmas_RmaNumber"
    ON "SupplierRmas" ("RmaNumber");
CREATE INDEX IF NOT EXISTS "IX_SupplierRmas_Supplier_Status"
    ON "SupplierRmas" ("SupplierId", "Status");
```

---

## Bölüm 3: 3 Aşamalı Cerrahi Uygulama Paketi (YAML)

```yaml
PAKET_T1:
  ad: "P0/P1 Kırık & 500k Ölçek Onarımı + RBAC ViewCosts Kalkanı + AP 4 Kova Yaşlandırma & Storno"
  hedef: "SuppliersView/VM ve SuppliersController'daki tüm P0 kırıkları kapatmak; güvenli AP cari, 4 kova yaşlandırma ve append-only storno getirmek."
  kapsam:
    - id: T1.1
      baslik: "500k Ölçek & Concurrency-Safe CRUD (SuppliersViewModel + SuppliersController)"
      degisiklikler:
        - "SuppliersViewModel: GetAllAsync/FindAsync yerine IDbContextFactory ile server-side sayfalı (PageSize=40) AsNoTracking tedarikçi listesi + LinkedProducts Take(100)."
        - "SaveSupplier: detached repo.Update yerine yalnız profil alanlarını (CompanyName, ContactPerson, Phone, Email, TaxNumber, Address, PaymentTermDays, CreditLimit, Iban) güncelleyip Balance'ı asla ezmeme + DbUpdateConcurrencyException yakalama."
        - "DeleteSupplier: ApplicationPermission.DeleteRecords RBAC kontrolü + Balance != 0 veya açık PO varsa engelleme + hard Remove yerine soft-delete (IsActive=false, IsDeleted=true)."
        - "CanSaveSupplier / CanDeleteSupplier: !IsBusy koruması."
        - "SuppliersController: GetSuppliers & GetSupplierBalances AsNoTracking + sayfalama (Skip/Take)."
    - id: T1.2
      baslik: "RBAC ViewCosts Kalkanı & 1366x768 / Tabular / VKN Kopyala"
      degisiklikler:
        - "SuppliersViewModel: IApplicationAuthorizationService? + CanViewCost; CopyTaxNumberCommand."
        - "SuppliersView.xaml: BindingProxy ile LinkedProducts Alış (PurchasePrice) sütunu, Cari Bakiye ve Kredi Limiti kartlarını CanViewCost ile koruma; tüm sayısal sütunlara Tabular + sağ hizalama; 3 tema (PremiumLight/MidnightDark/Glassmorphism) paritesi."
    - id: T1.3
      baslik: "4 Kova Vade Yaşlandırma & Append-Only Storno (Ters Kayıt)"
      degisiklikler:
        - "IPurchasingCommandService / PurchasingCommandService: GetSupplierAgingSummaryAsync (Güncel / 1-30 / 31-60 / 61+ gün) + ReverseSupplierTransactionAsync (append-only storno: ters SupplierTransaction + bağlıysa ters CashTransaction + Supplier.Balance düzeltme + ActivityLog)."
        - "SuppliersView: 4 kova yaşlandırma şeridi (Tabular) + Cari Hareketler satırında yetkili Storno aksiyonu + karma/çek-senet ödeme yöntemi desteği."
  dogrulama:
    - "local_preflight_check + KamatekCrm.Tests mock kontrolü"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0, G04=0"

PAKET_T2:
  ad: "Çoklu Yetkili + Ürün-Fiyat Kataloğu & Kıyaslama + 0-LLM Performans Karnesi + Ctrl+V DMS + PDF/WA Ekstre"
  hedef: "Tedarikçi kartını gerçek bir satın alma & finans 360° çalışma istasyonuna dönüştürmek."
  kapsam:
    - id: T2.1
      baslik: "İdempotent DDL + Çoklu Yetkili (SupplierContacts) & Tedarikçi DMS (SupplierDocuments)"
      degisiklikler:
        - "DatabaseInitializationService.cs + AppDbContext + SupplierModels: SupplierContacts, SupplierProducts, SupplierDocuments, SupplierRmas idempotent PostgreSQL DDL."
        - "SuppliersView: 'Genel & Yetkililer' sekmesinde çoklu yetkili (Satış/Muhasebe/Teknik) satır içi ekleme/silme + tek tık arama/e-posta."
        - "SuppliersView.xaml.cs PreviewKeyDown: Ctrl+V (yalnız Clipboard.ContainsImage()) + Dosya Seç ile sözleşme/fiyat listesi/vergi levhası/ödeme dekontu SHA-256 arşivleme (SupplierDocuments)."
    - id: T2.2
      baslik: "Tedarikçi Ürün-Fiyat Kataloğu & Kıyaslama + 0-LLM Performans Karnesi"
      degisiklikler:
        - "Mal kabulde (PurchasingCommandService) SupplierProducts (LastUnitCost, LastPurchasedAtUtc) otomatik güncelleme; SuppliersView 'Ürün Kataloğu & Kıyaslama' sekmesinde aynı ürünün diğer tedarikçilerle en ucuz/en hızlı kıyaslaması (ViewCosts korumalı)."
        - "0-LLM Performans Karnesi: tek SQL agregasyon ile Zamanında Teslimat %, Ortalama Teslim Günü, İade/Kusur Oranı %, 12 Aylık Alım Hacmi kartları."
    - id: T2.3
      baslik: "PDF Tedarikçi Cari Ekstresi & Onaylı WhatsApp Mutabakat"
      degisiklikler:
        - "PdfService.GenerateSupplierStatement(Supplier, ledger, aging, filePath) + SuppliersView 'PDF Ekstre' ve 'WhatsApp Mutabakat Metni Kopyala' aksiyonları."
  dogrulama:
    - "local_preflight_check + KamatekCrm.Tests kontrolü"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0, G04=0"

PAKET_T3:
  ad: "Tedarikçi RMA / Garanti İade Motoru + ManagerAgenda/Dashboard Vade & RMA Köprüsü + Tek Tık Kritik Stok PO"
  hedef: "Arızalı parça/garanti iadesini tedarikçi borcundan otomatik mahsup etmek ve vade/RMA uyarılarını yönetici ekranlarına taşımak."
  kapsam:
    - id: T3.1
      baslik: "Tedarikçi RMA / Garanti İade Motoru (SupplierRmas)"
      degisiklikler:
        - "CreateSupplierRmaAsync & ResolveSupplierRmaAsync (Sent -> Inspecting -> Replaced / CreditNote / Rejected)."
        - "CreditNote (Alacak Dekontu) seçildiğinde tek Serializable transaction'da SupplierTransaction(Return) + Supplier.Balance düşümü + AuditLog; Replaced seçildiğinde stok girişi."
        - "SuppliersView 'RMA & Belgeler' sekmesi + satır içi 'Yeni RMA Aç' ve 'Sonuçlandır' çekmecesi (0 ShowDialog)."
    - id: T3.2
      baslik: "ManagerAgenda & Dashboard Vade/RMA Köprüsü + Tek Tık Kritik Stok PO"
      degisiklikler:
        - "ManagerAgendaView.xaml: UpcomingSupplierDues + açık RMA uyarı kartlarını görünür kılma (mevcut gündem akışını bozmadan)."
        - "DashboardViewModel / Dashboard: yaklaşan tedarikçi vadesi & bekleyen RMA özet rozeti."
        - "SuppliersView: tek tık 'Bu Tedarikçinin Kritik Stoklarından PO Aç' komutu (Burn-Rate + MinStockLevel filtreli)."
  dogrulama:
    - "local_preflight_check + KamatekCrm.Tests kontrolü"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0, G04=0"
```
