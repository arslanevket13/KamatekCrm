# KamatekCRM — Stok & Satın Alma Modülü Derin Denetim ve Çift Ölçekli Ürün Mimarisi (v2)

> **Denetim Modu:** Kapı 1 (Strict Read-Only — hiçbir `.cs`/`.xaml` dosyasına dokunulmadı; `dotnet build/test/run` çalıştırılmadı)  
> **Yerel İşçi Durumu:** `kamatek-local-worker` (`127.0.0.1:9931`, Qwen3.5-4B-MTP) başlangıçta çevrimiçiydi ve Grup A + Grup B toplam **15 dosyayı** taradı; Grup C'de 8 paralel çağrı altında bağlantı kesildiği (`WinError 10054/10061`) için Grup C, XAML görünüm taraması ve kritik satır doğrulamaları tam dosya okumadan `Select-String` + `codemap_peek` (`<=60` satır) ile tamamlandı. (`local-qwen-worker` Ollama `11434` çevrimdışı.)  
> **Çalışma Zamanı Logu:** `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` diskte mevcut değil (yeni oturum / temiz kurulum).  
> **Statik Kapı (`kamatek-guard.ps1`):** `CRIT=0 | WARN=121 | IGNORED=3` — Bu modüle ait **24 uyarı** (`G08`: 9 `ShowDialog`, `G12`: 7 `ProductsView` DataContext uyumsuzluğu, `G14`: 4 `DateTime.Now`, `G15`: 3 detached `Products.Update`, `G16`: 1 `ProductsController` post-ToList).

---

## Bölüm 1: Mevcut Altyapı Envanteri & P0/P1 Kırık Tablosu

### 1.1 Mevcut Altyapı Envanteri (Ne Var, Ne Yarım, Ne Kopuk?)

| Katman / Bileşen | Mevcut Durum | Durum Etiketi | Detay & Boşluk |
| :--- | :--- | :---: | :--- |
| **PostgreSQL `xmin` Concurrency** (`AppDbContext.cs:184-194`) | Tüm entity'lerde global `xmin` (`xid`) concurrency token tanımlı | `[VAR]` | `ProductViewModel` ve `AddProductViewModel` doğrudan `SaveChanges()` yaptığında `DbUpdateConcurrencyException` yakalamıyor; `InventoryDomainService` sadece process-içi `SemaphoreSlim` kullanıyor. |
| **Stok Rezervasyonu** (`StockReservations` tablosu + `InventoryDomainService.cs:727-786`) | Tablo ve `GetReservedQuantityAsync` mevcut; `ServiceJobCommandService.cs:298,3136-3395` rezervasyon açıyor | `[YARIM]` | `ProductsView` / `ProductViewModel` sadece `TotalStockQuantity` (fiziksel) gösteriyor; **Fiziksel / Rezerve / Kullanılabilir** ayrımı UI'da yok. `InventoryDomainService.cs:784` `ExpiresAt > DateTime.Now` ile UTC karşılaştırmasını bozuyor. |
| **Atomik Stok Sayımı** (`StockCountCommandService.cs:37-200`, `StockCountSession`) | `IsolationLevel.Serializable` + idempotency + `StockTransaction` kaydı var | `[VAR / YARIM]` | Kör sayım modu (sistem stoğunu sayım ekibinden gizleme) yok; `StockCountReadService.cs:192-202` legacy geçmiş sorgusu sınırsız ve sayfalama (`Skip/Take`) yok. |
| **Satın Alma Komut Servisi** (`PurchasingCommandService.cs:118-465`) | `Create`, `Receive`, `Cancel`, `Return` + `Serializable` transaction + Ağırlıklı Ortalama Maliyet (`427-436`) + `Supplier.Balance` (`456`) var | `[YARIM]` | **Kısmi mal kabul YOK:** `ApplyReceiptAsync` tüm siparişi tek seferde teslim alıyor ve `settlements.Sum == order.TotalAmount` zorluyor (`409-410`). `PurchaseOrderItem` üzerinde `ReceivedQuantity` kolonu yok. |
| **Satın Alma Çift Şema Bölünmesi** (`PurchaseOrders` vs `PurchaseInvoices`) | WPF `PurchaseOrders` yazar; API (`PurchasesController.cs:71`, `FinanceController.cs:111`, `ReportsController.cs:66`) ve `PdfService.cs:1486` `PurchaseInvoices` okur | `[KOPUK]` | WPF'den girilen satın almalar API raporlarında, ödenmemiş borç listesinde ve PDF sipariş çıktısında **görünmez** kalıyor. |
| **Mal Kabul → Saha Otomasyonu** (`PurchasingCommandService.cs:178-211`) | `StockReceivedEvent` + `_fieldChaosService.PromoteReadyInstallationsOnStockReceivedAsync` var | `[YARIM]` | Yalnızca kurulumları (`Installation`) terfi ettiriyor; **`RepairStatus.WaitingForParts`** durumundaki tamir kayıtlarını sorgulamıyor ve operatöre *"Bu parçayı bekleyen N tamir var"* uyarısı vermiyor. |
| **Tedarikçi Yönetimi** (`SuppliersViewModel.cs`, `SuppliersView.xaml`) | Temel CRUD + ürün listeleme var; `Supplier.Balance` kolonu var | `[KOPUK]` | Tedarikçi cari ekstresi, borç/alacak hareketleri, vade günü (`PaymentTermDays`), ödeme yapma (kasa/banka çıkışı) ve kredi limiti UI/servis akışı tamamen eksik. |
| **Depo & Araç Transferi** (`StockTransferViewModel.cs`, `Warehouse.Type=Vehicle`, `Warehouse.IsQuarantine`) | Merkez Depo + Servis Aracı 1 seed edilmiş; `InventoryDomainService.TransferStock` atomik | `[YARIM]` | VM başlangıçta tüm depo ve ürünleri senkron `ToList()` ile çekiyor (`141-142`); seri no bazlı transfer yok; araç stoğu sayım/zimmet özeti yok. |
| **Seri No & Lot İzlenebilirliği** (`ProductSerials` tablosu, `InventoryModels.cs`) | Entity ve `AppDbContext` mevcut; `InventoryDomainService.cs:955-970` son kullanma tarihi taraması var | `[YARIM]` | Satın alma mal kabul, depo transferi, tamir parça kullanımı ve garanti sorgusunda seri no girişi/izleme zinciri UI'a bağlı değil; `DateTime.Now` hatası var. |
| **DMS / İrsaliye-Fatura Arşivi** (`CustomerDocumentService`, `AttachmentService`) | Müşteri/iş emri tarafında `Ctrl+V` dosya ekleme altyapısı mevcut | `[KOPUK]` | Satın alma ekranında irsaliye/fatura görseli veya PDF'i `Ctrl+V` ile yapıştırıp `PurchaseOrder` kaydına bağlama yok. |
| **RBAC Maliyet Kalkanı** | `ApplicationPermission.ApprovePurchase` / `ProcessReturns` komutlarda var | `[YOK]` | Alış fiyatı (`PurchasePrice`), ortalama maliyet (`AverageCost`), kâr marjı, stok toplam değeri ve sayım finansal farkı **hiçbir ekranda** RBAC ile gizlenmiyor. |
| **Direkt Satış & Teklif Kesişimi** (`DirectSalesService.cs:14-67`, `ProjectQuoteEditorViewModel.cs:1526`) | `DirectSalesService` temiz şekilde `IRetailTransactionService.CompleteSaleAsync`'e delege ediyor; Teklif `PurchasePrice` kopyalıyor | `[YARIM]` | Tekliften onaylanan proje kalemleri için otomatik stok rezervasyonu veya eksik ürünlerden tek tık PO oluşturma bağlantısı yok. |

---

### 1.2 P0 / P1 Kırık ve Risk Tablosu (`[VERIFIED]` Kanıtlı)

| Öncelik | Dosya:Satır | Sorun | Risk / Etki | Kanıt |
| :---: | :--- | :--- | :--- | :--- |
| **P0** | `KamatekCRM/ViewModels/ProductViewModel.cs:250-254, 162` | Sınırsız, senkron `context.Products.Include(Category).Include(Inventories).ToList()` + bellekte `Products.Sum(...)` | 500k üründe UI thread donması & OOM çökmesi | `ProductViewModel.cs:254` `.ToList()`, `162` `Products.Sum(...)` |
| **P0** | `KamatekCRM/ViewModels/ProductViewModel.cs:562, 581, 597, 624` | Excel import içinde detached `context.Products.Update(existingProduct)` (`G15`) + transaction olmadan döngü içi `SaveChanges()` + doğrudan `Inventory.Quantity = stockQty` yazımı | Kısmi import bozulması, eşzamanlı stok ezilmesi, audit/ledger kaybı | `kamatek-guard` `G15` + `ProductViewModel.cs:562, 605` |
| **P0** | `KamatekCRM/ViewModels/AddProductViewModel.cs:1156, 1225` | Detached `context.Products.Update(NewProduct)` (`G15`) + VM içi doğrudan `SaveChanges()` (`869, 964, 1001, 1129, 1158, 1227`) | `xmin` çakışmasında sessiz/kontrolsüz hata, `IInventoryDomainService` bypass | `kamatek-guard` `G15` + `AddProductViewModel.cs:1156, 1225` |
| **P0** | `KamatekCrm.Infrastructure/Services/PurchasingCommandService.cs:406-410` | Kısmi mal kabul yok; tüm sipariş tek seferde teslim alınıyor ve `settlements.Sum == order.TotalAmount` zorunlu | Gerçek sahada parçalı gelen siparişler (örn. 10 kameralık siparişin 6'sı geldi) sisteme girilemiyor | `PurchasingCommandService.cs:406-410`, `SupplierModels.cs:54-65` (`ReceivedQuantity` yok) |
| **P0** | `KamatekCrm.Infrastructure/Services/PurchasingCommandService.cs` ↔ `KamatekCrm.API/Controllers/PurchasesController.cs:71` | Çift şema bölünmesi: WPF `PurchaseOrders` tablosuna, API/Raporlar `PurchaseInvoices` tablosuna bakıyor | Finans/Borç raporları ve API ekranları WPF satın almalarını görmüyor | `PurchasesController.cs:71`, `FinanceController.cs:111`, `ReportsController.cs:66` |
| **P0** | `KamatekCRM/Views/ProductsView.xaml:142, 306`, `PurchasingView.xaml:308`, `StockCountView.xaml:361, 431, 719`, `AddProductView.xaml` | Sıfır RBAC maliyet kalkanı — tüm roller alış fiyatı, kâr marjı, stok toplam değeri ve finansal farkı görüyor | Ticari gizlilik ihlali (teknisyen/danışma tedarikçi maliyetini ve marjı görür) | XAML taramasında `CanViewCost` / `ViewCosts` binding'i `0` adet |
| **P0** | `KamatekCRM/ViewModels/StockReportsViewModel.cs:63-64, 190-192, 250-251` | Constructor içinde senkron `Products.ToList()` + rapor metodlarında sınırsız `ToListAsync()` + `MinStockLevel > 0` filtresi (`202`) | 500k üründe ekran açılırken donma; `MinStockLevel=0` olup tükenen/sipariş bekleyen ürünlerin rapor dışı kalması | `StockReportsViewModel.cs:64, 192, 202, 251` |
| **P1** | `KamatekCRM/Services/Domain/InventoryDomainService.cs:784, 805, 955, 970` | 4 adet `DateTime.Now` kullanımı (`G14`) — özellikle `r.ExpiresAt > DateTime.Now` UTC alanıyla karşılaştırılıyor | Saat dilimi (UTC+3) nedeniyle rezervasyonların 3 saat erken/geç düşmesi ve SKT hesabı sapması | `kamatek-guard` `G14` |
| **P1** | `KamatekCRM/ViewModels/ProductViewModel.cs:383,420,687`, `AddProductViewModel.cs:761`, `PurchasingViewModel.cs:389,421` | 6 adet (picker dahil 9) `ShowDialog()` modal kilit (`G08`) | Çoklu ekran/akış kilitlenmesi, DPI/owner kaybı, `WpfDialogService` dışı pencere yönetimi | `kamatek-guard` `G08` |
| **P1** | `KamatekCRM/Views/ProductsView.xaml:41,47,54,60,67,221,222` | `G12` DataContext uyumsuzluğu (`ProductsView` ↔ `ProductViewModel` tekil/çoğul ad farkı) | Statik analiz kör noktası, komut kırılmalarının `G11/G12` ile yakalanamaması | `kamatek-guard` `G12` (7 uyarı) |
| **P1** | `KamatekCrm.Infrastructure/Services/PurchasingCommandService.cs:178-211` | `NotifyStockReceivedAndPromoteAsync` yalnızca kurulumları terfi ettiriyor, `RepairStatus.WaitingForParts` tamirlerini es geçiyor | Parça depoya girdiğinde tamir bekleyen cihazlar atölyede unutuluyor | `PurchasingCommandService.cs:200-205` |
| **P1** | `KamatekCRM/ViewModels/StockTransferViewModel.cs:118-121, 141-142` & `AddProductViewModel.cs:137-142` | VM içinde doğrudan `AppDbContext` + sınırsız senkron `ToList()` | 500k üründe transfer ve ürün ekleme ekranı açılış gecikmesi | `StockTransferViewModel.cs:141-142`, `AddProductViewModel.cs:142` |
| **P1** | `KamatekCrm.Infrastructure/Services/StockCountReadService.cs:161, 192-202` | `GetHistoryDetailAsync` legacy satırlarında `Take`/`Skip` yok | Uzun yıllar çalışan işletmede sayım geçmişi açılırken bellek şişmesi | `StockCountReadService.cs:161, 192-202` |
| **P1** | `KamatekCRM/Views/PurchasingView.xaml:263` & `SuppliersView.xaml:13` | Sabit `Width="400"` sağ panel (`PurchasingView`) ve `Width="360"` sol kolon (`SuppliersView`); 4 view'da da `Typography.NumeralAlignment="Tabular"` yok | `1366×768 @ 125% DPI` (~873px içerik genişliği) ekranda DataGrid'in ~470px'e sıkışması, rakam sütunlarının hizasız görünmesi | `PurchasingView.xaml:263`, `SuppliersView.xaml:13` |
| **P1** | `KamatekCRM/Views/StockCountView.xaml:226-389` | Kör sayım (sistem stoğu gizleme) yok; sayım yapan personel `SystemQuantity` değerini görüp kopyalayabiliyor | Gerçek envanter açığının/firenin gizlenmesi | `StockCountView.xaml` taraması |
| **P1** | `KamatekCRM/ViewModels/ProductViewModel.cs:762-778` | Ürün fotoğrafı/ürün silme sırasında RBAC kontrolü ve `xmin` concurrency yakalama eksik | Yetkisiz silme ve eşzamanlı düzenleme çakışması | `ProductViewModel.cs:762-778` |

---

## Bölüm 2: Çift Ölçekli Ürün Mimarisi & Çapraz Modül Akış Şeması

### 2.1 Çift Ölçek Felsefesi (Aynı Ekran, İki Tempo)

| Boyut | 2 Kişilik Atölye / Esnaf (10–30 sn) | 500k Ürün + Çoklu Depo + Çoklu PC (LAN) + RBAC |
| :--- | :--- | :--- |
| **Ürün & Stok Görünümü** | Barkod okut / yaz → 1 sn'de kartı gör, tek tıkla `+Giriş / -Çıkış` çekmecesi | Server-side keyset/paged sorgu (`PageSize=50`), `Fiziksel / Rezerve / Kullanılabilir` sütunları, `AsNoTracking` + SQL aggregate KPI |
| **Satın Alma** | Tedarikçi seç → Ürün tara/seç → "Hemen Teslim Al (Tek Tık)" | PO Taslak → Onay → Parçalı Mal Kabul (`PurchaseOrderReceipt`) → Maliyet/KDV güncelleme → Cari Vade + Kasa/Banka parçalı ödeme |
| **Sayım** | Barkod okut → `Enter` → Otomatik `+1` artış → Tek tıkla farkı işle | Kör Sayım Modu (sistem stoğu maskeli), depo/raf bazlı oturum, çoklu kullanıcı çakışma koruması (`Serializable` + `xmin`), yönetici onayı |
| **Maliyet Güvenliği** | Patron (Admin) tam alış/kâr marjı görür | `ApplicationPermission.ViewCosts` olmayan teknisyen/kasiyerde alış fiyatı, ortalama maliyet, kâr marjı, finansal fark kolonları ve KPI'ları otomatik gizlenir |
| **UI & Ergonomi** | `0` yeni `ShowDialog()`, satır içi açılır çekmeceler, `Ctrl+V` irsaliye yapıştırma | `1366×768 @ 125% DPI` uyumlu akışkan grid (drawer overlay / daraltılabilir yan panel), `Tabular` sayılar, 3 tema WCAG 4.5:1 paritesi |

### 2.2 Çapraz Modül Akış Şeması

```mermaid
flowchart LR
    subgraph STOK["Stok & Envanter (Atomik Defter)"]
        P["Product + Inventory\n(Fiziksel / Rezerve / Kullanilabilir)"]
        ST["StockTransaction\n(Gerekceli Hareket + Seri No)"]
        SR["StockReservation\n(UTC ExpiresAt)"]
        PS["ProductSerial\n(Alis -> Depo -> Musteri/Garanti)"]
    end

    subgraph PO["Akilli Satin Alma & Tedarikci"]
        SUP["Supplier\n(Cari Bakiye + Vade + Limit)"]
        ORD["PurchaseOrder + Items\n(Ordered vs ReceivedQty)"]
        REC["PurchaseOrderReceipt\n(Kismi/Tam Mal Kabul + Maliyet/KDV)"]
        DMS["DMS / Ctrl+V\n(Irsaliye & Fatura Arsivi)"]
    end

    subgraph AUTO["0-LLM Otomasyonlar"]
        BURN["Burn-Rate Motoru\n(30/90 Gun Tukenme + LeadTime)"]
        WFP["WaitingForParts Koprusu\n(Parca Geldi -> Tamir Bildirimi)"]
    end

    subgraph CROSS["Capraz Moduller"]
        REP["Tamir / Servis\n(WaitingForParts + Parca Dusum)"]
        QTE["Proje / Teklif\n(Maliyet + Rezervasyon)"]
        POS["Direkt Satis (POS)\n(Kullanilabilir Stok Kontrolu)"]
        FIN["Finans & Kasa / Ajanda\n(Vade Hatirlatici + Odeme)"]
    end

    BURN -->|"Kritik Stok -> Tedarikciye Gore Tek Tik PO"| ORD
    ORD -->|"Kismi/Tam Teslim"| REC
    REC -->|"Atomik Artis + Agirlikli Ort. Maliyet + Ani Fiyat Uyarisi"| P
    REC --> ST
    REC --> PS
    REC -->|"Ctrl+V Irsaliye/Fatura"| DMS
    REC -->|"Borc / Vade / Nakit-Banka"| SUP
    SUP -->|"Vade Takibi & Odeme"| FIN
    REC -->|"StockReceivedEvent"| WFP
    WFP -->|"Bu parcayi bekleyen N tamir var -> Ac"| REP
    REP <-->|"Rezervasyon & Parca Dusum"| SR
    QTE -->|"Onayda Rezerve / Eksikte PO"| SR
    POS -->|"Net Kullanilabilir Kontrol"| P
```

### 2.3 6 Temel Ürün Yeteneği (Yerinde Evrim)

1. **Atomik Hareket Defteri & Fiziksel / Rezerve / Kullanılabilir Ayrımı:**
   - `Inventory.Quantity` hiçbir VM veya import akışında doğrudan set edilmez; her değişim (Excel import, hızlı düzeltme, mal kabul, sayım, transfer) `IInventoryDomainService` / `IProductCommandService` üzerinden gerekçeli `StockTransaction` + `xmin` retry ile yapılır.
   - `ProductsView` ve tüm ürün seçicilerde `Fiziksel`, `Rezerve` (aktif `StockReservations` toplamı, `DateTime.UtcNow` ile), `Kullanılabilir = Fiziksel - Rezerve` canlı hesaplanır.
2. **Akıllı Satın Alma & Kısmi Mal Kabul + Çift Şema Birleştirme:**
   - `PurchaseStatus.PartiallyReceived` durumu ve `PurchaseOrderItem.ReceivedQuantity` + `PurchaseOrderReceipt` ile 10 adetlik siparişin 6'sı bugün, 4'ü haftaya ayrı irsaliyelerle teslim alınabilir.
   - Her mal kabulde **Ağırlıklı Ortalama Maliyet**, **Son Alış Fiyatı** ve **KDV oranı** güncellenir; önceki ortalama/son alışa göre `>= %15` ani fiyat artışı varsa satırda dikkat çekici uyarı rozeti ve onay sorusu gösterilir.
   - Teslim anında `Ctrl+V` (pano görseli/PDF) veya sürükle-bırak ile irsaliye/fatura doğrudan DMS (`CustomerDocuments` / `PurchaseOrderDocument`) arşivine eklenir.
   - Tedarikçi cari bakiyesi (`Supplier.Balance`) ve vade tarihi (`PaymentDueDateUtc`) otomatik işlenir; vade tarihi Ajanda/Finans ödeme takvimine düşer. API `PurchasesController` / `FinanceController` / `ReportsController` tek gerçek kaynak olarak `PurchaseOrders` + `PurchaseOrderReceipts` üzerinden (veya senkron görünüm ile) beslenir.
3. **0-LLM Akıllı Otomasyonlar:**
   - **Parça Geldi → `WaitingForParts` Köprüsü:** Mal kabul commit edildiğinde aynı `ProductId`'yi bekleyen `RepairStatus.WaitingForParts` tamir işleri (ve kurulumlar) sorgulanır; `PurchaseCommandResult` içinde dönen liste ile ekranda anında eylem çubuğu açılır: *"Bu parçayı bekleyen 2 tamir kaydı var → Tamirleri Aç"*.
   - **Tükenme Hızı (Burn-Rate) & Kritik Stoktan Tek Tık PO:** Son 30/90 günlük çıkış hızına (`DailyBurnRate`), `MinStockLevel` ve `LeadTimeDays` değerine göre *"X gün içinde tükenecek"* listesi üretilir; kullanıcı ürünleri **tedarikçiye göre gruplayıp tek tıkla PO taslağı** oluşturabilir ve kullanıcı onaylı **WhatsApp / PDF tedarikçi sipariş metni** panoya/PDF'e aktarabilir.
4. **Barkod/QR Merkezli Hızlı Operasyon & Akıllı Kör Sayım:**
   - `ProductsView` ve `StockCountView`'da klavye odak korumalı barkod okuyucu akışı (1 sn'de ürün bul, `Enter` ile `+1` sayım veya hızlı giriş/çıkış çekmecesi).
   - `StockCountView`'da **Kör Sayım Modu** anahtarı: açıkken `SystemQuantity` ve `Difference` sütunları sayım personeline gizlenir; yalnızca sayım onayı ekranında yetkili kullanıcı farkları ve (RBAC varsa) finansal etkiyi görerek onaylar.
5. **Çoklu Depo / Teknisyen Araç Stoğu & Seri No İzlenebilirliği:**
   - `WarehouseType.Vehicle` depoları için teknisyen zimmet/araç stoğu görünümü ve barkodlu hızlı transfer.
   - `ProductSerial` zinciri: Mal kabulde seri no girişi → transferde seri no taşıma → tamir/satışta seri no düşümü → tek kutudan seri no sorgulayarak `Alış (PO/Tedarikçi) → Depo → Müşteri/Tamir → Garanti Bitiş` zaman çizelgesi.
6. **RBAC Maliyet Kalkanı & Masaüstü Ergonomi:**
   - Yeni yetki: `ApplicationPermission.ViewCosts` (Admin & Muhasebe/Satın Alma rollerinde açık; Teknisyen/Kasiyer/Danışma rollerinde kapalı).
   - Tüm para ve adet kolonlarında `Typography.NumeralAlignment="Tabular"`, `0` yeni `ShowDialog()` (satır içi drawer/flyout), `PurchasingView` sağ paneli `1366×768 @ 125% DPI` altında otomatik daraltılabilir overlay drawer, `3 tema` (`Light`, `Dark`, `HighContrast`) dinamik kaynak paritesi.

---

### 2.4 Minimal İdempotent PostgreSQL DDL (Yalnız Gerçekten Eksik Alanlar)

> Mevcut `Products`, `Inventories`, `StockTransactions`, `StockReservations`, `ProductSerials`, `Warehouses`, `Suppliers`, `PurchaseOrders`, `PurchaseOrderItems`, `PurchaseOrderPayments`, `PurchaseReturns`, `StockCountSessions` tabloları **korunur**, yeniden icat edilmez.

```sql
-- 1) Ürün: Tedarik süresi (Burn-Rate / Reorder hesabı için)
ALTER TABLE "Products"
    ADD COLUMN IF NOT EXISTS "LeadTimeDays" integer NOT NULL DEFAULT 3;

-- 2) Tedarikçi: Vade, kredi limiti ve IBAN
ALTER TABLE "Suppliers"
    ADD COLUMN IF NOT EXISTS "PaymentTermDays" integer NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS "CreditLimit" numeric(18,2) NOT NULL DEFAULT 0,
    ADD COLUMN IF NOT EXISTS "Iban" varchar(34) NULL;

-- 3) Satın Alma Siparişi & Satırları: Kısmi mal kabul, vade, irsaliye ve DMS bağı
ALTER TABLE "PurchaseOrders"
    ADD COLUMN IF NOT EXISTS "PaymentDueDateUtc" timestamptz NULL,
    ADD COLUMN IF NOT EXISTS "WaybillNumber" varchar(64) NULL,
    ADD COLUMN IF NOT EXISTS "AttachmentDocumentId" integer NULL;

ALTER TABLE "PurchaseOrderItems"
    ADD COLUMN IF NOT EXISTS "ReceivedQuantity" integer NOT NULL DEFAULT 0;

-- 4) Kısmi Mal Kabul Başlık & Satır Defteri (Idempotent, per-receipt maliyet & irsaliye kaydı)
CREATE TABLE IF NOT EXISTS "PurchaseOrderReceipts" (
    "Id" serial PRIMARY KEY,
    "PurchaseOrderId" integer NOT NULL REFERENCES "PurchaseOrders"("Id") ON DELETE CASCADE,
    "WarehouseId" integer NOT NULL REFERENCES "Warehouses"("Id"),
    "ReceiptDateUtc" timestamptz NOT NULL DEFAULT (now() AT TIME ZONE 'utc'),
    "WaybillNumber" varchar(64) NULL,
    "InvoiceNumber" varchar(64) NULL,
    "AttachmentDocumentId" integer NULL,
    "IdempotencyKey" varchar(64) NOT NULL,
    "ReceivedBy" varchar(128) NOT NULL,
    "Notes" varchar(500) NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_PurchaseOrderReceipts_IdempotencyKey"
    ON "PurchaseOrderReceipts" ("IdempotencyKey");
CREATE INDEX IF NOT EXISTS "IX_PurchaseOrderReceipts_PurchaseOrderId"
    ON "PurchaseOrderReceipts" ("PurchaseOrderId");

CREATE TABLE IF NOT EXISTS "PurchaseOrderReceiptItems" (
    "Id" serial PRIMARY KEY,
    "PurchaseOrderReceiptId" integer NOT NULL REFERENCES "PurchaseOrderReceipts"("Id") ON DELETE CASCADE,
    "PurchaseOrderItemId" integer NOT NULL REFERENCES "PurchaseOrderItems"("Id") ON DELETE CASCADE,
    "ProductId" integer NOT NULL REFERENCES "Products"("Id"),
    "QuantityReceived" integer NOT NULL CHECK ("QuantityReceived" > 0),
    "UnitCost" numeric(18,2) NOT NULL,
    "VatRate" numeric(5,2) NOT NULL DEFAULT 20,
    "PreviousAverageCost" numeric(18,2) NOT NULL DEFAULT 0,
    "NewAverageCost" numeric(18,2) NOT NULL DEFAULT 0
);

-- 5) Seri No İzlenebilirliği & Hareket Bağlantısı
ALTER TABLE "StockTransactions"
    ADD COLUMN IF NOT EXISTS "SerialNumber" varchar(128) NULL;

ALTER TABLE "ProductSerials"
    ADD COLUMN IF NOT EXISTS "CurrentWarehouseId" integer NULL REFERENCES "Warehouses"("Id"),
    ADD COLUMN IF NOT EXISTS "PurchaseOrderId" integer NULL REFERENCES "PurchaseOrders"("Id"),
    ADD COLUMN IF NOT EXISTS "ServiceJobId" integer NULL REFERENCES "ServiceJobs"("Id"),
    ADD COLUMN IF NOT EXISTS "WarrantyEndDateUtc" timestamptz NULL;

CREATE INDEX IF NOT EXISTS "IX_ProductSerials_SerialNumber"
    ON "ProductSerials" ("SerialNumber");
CREATE INDEX IF NOT EXISTS "IX_StockTransactions_Product_Date"
    ON "StockTransactions" ("ProductId", "Date" DESC);
```

---

## Bölüm 3: 3 Aşamalı Cerrahi Uygulama Paketi (YAML)

```yaml
PAKET_S1:
  ad: "Temel Güvenlik, 500k Ölçek Onarımı, Atomik Stok Defteri, RBAC Maliyet Kalkanı & 3-Tema/DPI Temizliği"
  hedef: "Tüm P0 kırıkları, G14/G15/G12/G08 uyarılarını kapatmak; 500k ürün ölçeğini ve RBAC maliyet gizliliğini garantiye almak."
  kapsam:
    - id: S1.1
      baslik: "500k Ölçek Sayfalama & Server-Side KPI (ProductViewModel, StockReportsViewModel, StockTransferViewModel, StockCountReadService)"
      degisiklikler:
        - "ProductViewModel.LoadProducts() senkron ToList() yerine async keyset/sayfalı sorgu (PageSize=50, server-side arama/kategori/stok filtresi) ve SQL Sum KPI."
        - "StockReportsViewModel constructor senkron Products.ToList() kaldırma; async arama + SQL aggregate raporlar + MinStockLevel==0 ama stok<=0 veya açık PO bekleyen ürün desteği."
        - "StockTransferViewModel ve AddProductViewModel'deki sınırsız ToList() sorgularını async filtrelenmiş/limitli sorguya çevirme."
        - "StockCountReadService.GetHistoryDetailAsync legacy sorgusuna Skip/Take ekleme."
    - id: S1.2
      baslik: "Atomik Stok Defteri & G15/G14 Temizliği"
      degisiklikler:
        - "ProductViewModel Excel import (550-628) ve AddProductViewModel (1156, 1225) detached context.Products.Update() + doğrudan Inventory yazımlarını tek transaction + IInventoryDomainService/IProductCommandService akışına taşıma (G15: 3 -> 0)."
        - "InventoryDomainService.cs:784, 805, 955, 970 DateTime.Now -> DateTime.UtcNow dönüşümü (G14: 4 -> 0)."
        - "ProductViewModel & ProductsView: Fiziksel / Rezerve / Kullanılabilir stok sütunları (StockReservations UTC filtresiyle)."
        - "ProductViewModel fotoğraf/ürün silmede RBAC yetki kontrolü + DbUpdateConcurrencyException yönetimi."
    - id: S1.3
      baslik: "RBAC Maliyet Kalkanı (ApplicationPermission.ViewCosts)"
      degisiklikler:
        - "ApplicationPermission.ViewCosts ekleme ve rol matrisine bağlama."
        - "ProductsView, PurchasingView, StockCountView, StockReportsView, AddProductView içinde PurchasePrice, AverageCost, ProfitAmount, TotalInventoryValue, FinancialDifference kolon/kartlarını CanViewCost ile koruma."
    - id: S1.4
      baslik: "G08 Modal Kilit, G12 DataContext & 1366x768 DPI / Tabular Temizliği"
      degisiklikler:
        - "ProductViewModel, AddProductViewModel, PurchasingViewModel'deki 6 ShowDialog() çağrısını WpfDialogService veya satır içi drawer'a taşıma (0 yeni ShowDialog)."
        - "ProductsView.xaml DataContext/VM eşleşmesini G12=0 olacak şekilde düzeltme."
        - "PurchasingView (Width=400 -> daraltılabilir overlay drawer) ve SuppliersView (Width=360 -> oransal/MinWidth) 1366x768 @ 125% DPI optimizasyonu; tüm sayısal sütunlara Typography.NumeralAlignment=Tabular."
  dogrulama:
    - "local_preflight_check(target_files, planned_symbols)"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0, modül G14=0, G15=0, G12=0"

PAKET_S2:
  ad: "Akıllı Satın Alma: Kısmi Mal Kabul, Maliyet/KDV, Tedarikçi Cari/Vade, Ctrl+V DMS & WaitingForParts Köprüsü"
  hedef: "Gerçek ticaret/atölye satın alma döngüsünü uçtan uca bağlamak ve WPF ↔ API/Finans şema bölünmesini kapatmak."
  kapsam:
    - id: S2.1
      baslik: "Kısmi Mal Kabul Motoru (PurchaseOrderReceipt + ReceivedQuantity)"
      degisiklikler:
        - "DDL + EF Core: PurchaseOrderItem.ReceivedQuantity, PurchaseOrderReceipt, PurchaseOrderReceiptItems, PurchaseStatus.PartiallyReceived."
        - "PurchasingCommandService.ReceivePurchasePartialAsync: satır bazlı teslim adedi, per-receipt idempotency, Ağırlıklı Ortalama / Son Alış / KDV güncelleme, >= %15 ani fiyat artışı uyarısı."
        - "Parçalı ödeme desteği (kabul edilen tutar kadar nakit/banka veya tedarikçi cariye borç yazımı)."
    - id: S2.2
      baslik: "Tedarikçi Cari, Vade & Ödeme Akışı + Şema Birleştirme"
      degisiklikler:
        - "SuppliersView & SuppliersViewModel: Cari bakiye kartı, borç/ödeme hareket geçmişi, vade günü (PaymentTermDays), kredi limiti ve satır içi Tedarikçi Ödeme çekmecesi (CashTransaction bağlantılı)."
        - "PurchaseOrder.PaymentDueDateUtc -> Finans/Ajanda vade hatırlatıcı köprüsü."
        - "API PurchasesController / FinanceController / ReportsController sorgularını PurchaseOrders + PurchaseOrderReceipts ile uyumlu tek kaynak haline getirme."
    - id: S2.3
      baslik: "Ctrl+V İrsaliye/Fatura DMS Arşivi"
      degisiklikler:
        - "PurchasingView ve Mal Kabul çekmecesinde Ctrl+V (pano görseli/PDF) ile irsaliye/fatura yapıştırıp DMS arşivine bağlama (PurchaseOrderReceipt.AttachmentDocumentId)."
    - id: S2.4
      baslik: "0-LLM 'Parça Geldi -> WaitingForParts' Köprüsü"
      degisiklikler:
        - "PurchasingCommandService.NotifyStockReceivedAndPromoteAsync içinde RepairStatus.WaitingForParts bekleyen tamir işlerini (ServiceJob) ürün bazında bulma."
        - "PurchaseCommandResult içinde WaitingRepairs listesi dönme; PurchasingView üstünde eylem çubuğu: 'Bu parçayı bekleyen N tamir kaydı var -> Aç' + 360° Timeline / Toast bildirimi."
  dogrulama:
    - "local_preflight_check + KamatekCrm.Tests mock doğrulaması"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0"

PAKET_S3:
  ad: "Burn-Rate & Tek Tık PO + Barkodlu Hızlı Operasyon/Kör Sayım + Araç Stoğu & Seri No İzlenebilirliği"
  hedef: "Sıfır-LLM proaktif stok yenileme, 1 sn barkod operasyonu ve uçtan uca seri no/garanti izlenebilirliği."
  kapsam:
    - id: S3.1
      baslik: "Tükenme Hızı (Burn-Rate) & Kritik Stoktan Tek Tık PO"
      degisiklikler:
        - "Son 30/90 gün StockTransaction çıkışlarından SQL tabanlı DailyBurnRate + DaysRemaining + SuggestedOrderQty (LeadTimeDays dahil) servisi."
        - "StockReportsView & ProductsView: Kritik/tükenmek üzere olan ürünleri tedarikçiye göre gruplayıp tek tıkla PO taslağı oluşturma."
        - "Kullanıcı onaylı WhatsApp sipariş metni kopyalama ve PDF tedarikçi sipariş formu (PurchaseOrder bazlı)."
    - id: S3.2
      baslik: "Barkod/QR Merkezli Hızlı Operasyon & Kör Sayım Modu"
      degisiklikler:
        - "ProductsView: Barkod tarama ile 1 sn'de ürün odağı + satır içi Hızlı Giriş/Çıkış çekmecesi (gerekçe zorunlu, atomik)."
        - "StockCountView: Kör Sayım Modu anahtarı (SystemQuantity/Difference maskeli) + barkod okutunca otomatik +1 artış + yetkili onay ekranı."
    - id: S3.3
      baslik: "Teknisyen Araç Stoğu & Seri No İzlenebilirliği"
      degisiklikler:
        - "StockTransferView: Teknisyen araç deposu zimmet özeti + barkod/seri no seçimli atomik transfer."
        - "Seri No İzleme Çekmecesi: Tek kutudan seri no arayıp Alış (PO/Tedarikçi) -> Depo/Araç -> Müşteri/Tamir -> Garanti Bitiş zaman çizelgesi."
        - "ProjectQuoteEditorViewModel onayında eksik stok kalemleri için rezervasyon / tek tık PO önerisi."
  dogrulama:
    - "local_preflight_check + KamatekCrm.Tests mock doğrulaması"
    - "scripts/kamatek-guard.ps1 -> exit 0, CRIT=0"
```
