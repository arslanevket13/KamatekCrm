> **UYARI (Yerel İşçi Durumu):** Denetim sırasında yerel `llama-server` (`127.0.0.1:9931`) zaman aşımı verdi / çevrimdışıydı (`pwsh -File scripts/start-local-worker.ps1`). Kurala uygun olarak hiçbir 150+ satır dosya tam okunmadan; tüm kanıtlar `codemap_locate`, `Select-String`, dar aralıklı `codemap_peek` (`<= 60` satır) ve `scripts/kamatek-guard.ps1` ile `%100 [VERIFIED]` doğrulandı.

# Proje & Fiyat Teklifi (ProjectQuote Workbench) — Derin Denetim & Çift Ölçekli Ürün Mimarisi (v2)

**Tarih:** 2026-12-10 | **Modül:** Proje & Fiyat Teklifi (`MainContentView.xaml:283` -> `OpenProjectQuoteCommand`)  
**Çalışma Kapsamı:** `QuoteListView*`, `QuoteListViewModel`, `ProjectQuoteEditorView*`, `ProjectQuoteEditorWindow*`, `ProjectQuoteEditorViewModel*.cs`, `ProjectQuoteEditorLauncher`, `ProjectModels.cs`, `ProjectQuoteDtos.cs`, `IProjectQuoteReadService` / `IProjectQuoteCommandService`, `ProjectQuoteReadService` / `ProjectQuoteCommandService`, `ProjectQuotePricingPolicy`, `ProjectQuoteLifecyclePolicy`, `PdfService.GenerateProjectQuote*`  
**Statik Kapı (`kamatek-guard.ps1`):** `exit 0` (`CRIT=0 | WARN=101 | IGNORED=3` — `ProjectQuote*` / `QuoteList*` dosyalarında `G01-G16` bulgusu `0`; `PdfService.cs:227-228` `G14 DateTime.Now` uyarısı mevcut).  
**Çalışma Zamanı Log (`wpf-binding-errors.log`):** `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` dosyası diskte mevcut değil (`0` kayıtlı binding hatası).

---

## Bölüm 1: Mevcut Altyapı Envanteri & `[VERIFIED]` P0/P1 Kırık Tablosu

### 1.1 Gerçek Disk Envanteri (`[VAR]` / `[YARIM]` / `[KOPUK]` / `[YOK]`)

| Özellik / Bileşen | Durum | Kanıt (Dosya:Satır) | Not |
|---|---|---|---|
| **3 Panelli Hiyerarşik Keşif (Blok/Kat/Daire/Mahal)** | `[VAR]` | `ProjectQuoteEditorView.xaml:168-372`, `ProjectModels.cs:68-288` | `ScopeNode` ağacı, çarpan (`Multiplier`), Undo/Redo, drag-drop, oto-altyapı/kablo önerici çalışıyor. |
| **Tek Doğruluk Kaynağı Fiyatlandırma Motoru** | `[VAR]` | `ProjectQuotePricingPolicy.cs:12-116` | `IsOptional` atlar, `checked` overflow korumalı, `RoundMoney` ile KDV/iskonto/marj hesaplar. |
| **Opsiyonel Kalem (`IsOptional`)** | `[YARIM]` | `ProjectQuotePricingPolicy.cs:80`, `ProjectQuoteEditorView.xaml:370`, `ProjectQuoteCommandService.cs:553-581` | Fiyatlamada atlanıyor ama **iş emri dönüşümünde atlanmıyor (P0 BUG!)**. |
| **Revizyon Arşivi (`RevisionsJson`)** | `[YARIM]` | `ProjectQuoteCommandService.cs:115-138`, `ProjectModels.cs:49,58-65` | Kayıt sırasında eski sürüm `RevisionsJson`'a ekleniyor ama **UI'da revizyon geçmişi / fark özeti / geri yükleme yok**. |
| **PDF Üretimi & Otomatik DMS Arşivi** | `[YARIM]` | `PdfService.cs:170-660`, `ProjectQuoteEditorViewModel.cs:1380-1428` | Detaylı PDF üretip `CustomerDocuments`'a arşivliyor; **"Kalem Fiyatı Gizli — Bölüm/Paket Toplamlı PDF"** modu ve `Ctrl+V` kroki/imzalı belge yapıştırma **YOK**. |
| **Onaylı Teklif -> Kurulum İş Emri Dönüşümü** | `[YARIM]` | `ProjectQuoteCommandService.cs:448-630` | İdempotent `ServiceJob` + `InstallationOrder` + `ServiceJobItems` açıyor; **Stok Rezervasyonu, Eksik Parça Draft PO ve Kapora/Cari köprüsü YOK**. |
| **Ticari Şart Metin Şablonları** | `[VAR]` | `ProjectQuoteEditorViewModel.cs:1571-1596` | Metin şablonu var; **Hazır Ürün/Sistem Paket Şablonları (`QuotePackageTemplates`) YOK**. |
| **Müşteri Görünümü / Maliyet Kalkanı** | `[KOPUK]` | `ProjectQuoteEditorViewModel.Phase18B.cs:165-203`, `QuoteListView.xaml:237` | `ApplicationPermission.ViewCosts` yerine hard-coded rol adı kontrol ediyor; `QuoteListView` `Net Kâr` ve `ProjectQuoteReadService` DTO maliyetleri maskesiz! |
| **500k Ölçek Ürün/Teklif Sorgulaması** | `[KOPUK]` | `ProjectQuoteReadService.cs:41-49, 140-149`, `QuoteListViewModel.cs:239` | Ürün kataloğu `Take(200)` ile sabit kesilmiş (server-side ürün/barkod arama yok); teklif listesi sınırsız `ToListAsync()` çekip RAM'de filtreliyor. |
| **Döviz (TRY/USD/EUR) & Kur Tarihi** | `[YOK]` | `ProjectModels.cs:18-53` | Tüm alanlar sabit `₺`; döviz kuru ve kur tarihi kolonu yok. |
| **Onaylı WhatsApp Teklif Taslağı** | `[YOK]` | `ProjectQuoteEditorViewModel.cs` | Kullanıcı onaylı önizleme / panoya kopyalama / `wa.me` akışı yok. |
| **Geçerlilik Takibi -> Ajanda & Dashboard + Win Rate %** | `[YOK]` | `ManagerAgendaViewModel.cs`, `DashboardViewModel.cs` | `ExpireOverdueAsync` var ama Ajanda/Dashboard kartı ve `Win Rate %` KPI'ı bağlı değil. |

### 1.2 `[VERIFIED]` P0 / P1 Kırık Tablosu

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt |
|---|---|---|---|---|
| **P0** | `KamatekCrm.Infrastructure/Services/ProjectQuoteCommandService.cs:553-581` | `ConvertApprovedToWorkOrderAsync` içinde `item.IsOptional` kontrolü eksik. | Müşterinin onaylamadığı / fiyata dahil olmayan opsiyonel kalemler `ServiceJobItems` ve `InstallationMaterials`'a aktarılır (ücretsiz malzeme çıkışı!). | `foreach (var item in node.Items)` satır 553'te `if (item.IsOptional) continue;` yok; `ProjectQuotePricingPolicy.cs:80`'de var. |
| **P0** | `KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs:140-149` & `QuoteListViewModel.cs:113-125, 239` | `GetListAsync()` sınırsız `ToListAsync()` ile tüm `ServiceProjects` tablosunu RAM'e çeker; filtreleme, sayfalama (`PageSize=50`) ve KPI `Sum` bellek içi yapılır. | 500k teklifte UI donması / OOM çökmesi. | `context.ServiceProjects.AsNoTracking().OrderByDescending(...).ToListAsync()` (limit/offset yok); `Quotes.Where(FilterQuotes).ToList()`. |
| **P0** | `KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs:41-49` | `GetWorkspaceAsync()` ürün kataloğunu `Take(200)` ile sabit keser; `SearchProductsAsync` (barkod/SKU/ad) server-side arama ucu yok. | 200+ ürünlü işletmelerde katalogdaki ürünlere teklif ekranından erişilemez. | `context.Products.AsNoTracking()...Take(200).ToListAsync()`. |
| **P0** | `KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.Phase18B.cs:165-174`, `QuoteListView.xaml:237`, `ProjectQuoteReadService.cs:48, 146-147` | RBAC `ApplicationPermission.ViewCosts` yerine hard-coded rol adı (`Admin`/`Manager`/`Yönetici`) kullanılıyor; `QuoteListView` `Net Kâr` sütunu ve `ProjectQuoteEditorView.xaml:335` (`İşçilik ₺`) korumasız; API/ReadService DTO'su `PurchasePrice`/`TotalCost`/`TotalProfit` alanlarını maskelemeden gönderiyor. | Teknisyen/Danışma/Kasiyer rolleri alış maliyeti ve net kârı görebilir. | `App.CurrentUser?.Role` kontrolü; `QuoteListView.xaml:237` `Binding="{Binding TotalProfit}"` visibility bağsız. |
| **P1** | `KamatekCrm.Infrastructure/Services/ProjectQuoteCommandService.cs:520-523` | `ConvertApprovedToWorkOrderAsync` içinde `catch { // JSON çözümleme hatasında devam et }`. | Bozuk `ProjectScopeJson` sessizce yutulur ve boş malzemeli iş emri açılır. | `catch` bloğu hatayı loglamıyor ve işlemi durdurmuyor. |
| **P1** | `KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs:326` | `ProfitColor => TotalProfit >= 0 ? "#4CAF50" : "#F44336"` hardcoded hex. | 3 tema (`PremiumLight`/`MidnightDark`/`Glassmorphism`) WCAG 4.5:1 kontrast uyumsuzluğu. | VM içinde doğrudan `#4CAF50` / `#F44336` dönülüyor. |
| **P1** | `KamatekCRM/Views/ProjectQuoteEditorView.xaml:168-172` | 3 panel varsayılan genişlik toplamı `290 + 5 + *(Min 330) + 5 + 320 = 950 DIP`. | `1366×768 @ 125% DPI` (`1092 DIP` - `220 DIP` menü = `872 DIP`) ekranında orta kalem tablosu ezilir. | `ColumnDefinition Width="290"` + `Width="320"` daraltılabilir/kompakt mod yok. |
| **P1** | `KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs` (kapanış) | DB'ye kaydedilmemiş değişiklikler için `IsDirty` bayrağı ve sekme/pencere kapanış onayı yok (yalnız disk draft autosave var). | Kullanıcı kaydedildi sanıp sekmeyi kapatabilir. | `IsDirty` / `HasUnsavedChanges` tanımlı değil. |
| **P1** | `KamatekCRM/Services/PdfService.cs:227-228` | PDF üst bilgisinde `DateTime.Now` kullanımı (`G14`). | UTC standardı ihlali ve farklı saat dilimi sapması. | `DateTime.Now.ToString("yyyyMMdd")` / `dd MMMM yyyy`. |

---

## Bölüm 2: Çift Ölçekli Ürün Mimarisi & Çapraz Modül Akış Şeması

### 2.1 Çift Ölçek Tasarım İlkeleri
- **2 Kişilik Esnaf / Atölye (20 Saniyede Teklif):** Barkod/SKU/ad ile tek satırda hızlı ürün ekleme -> kayıtlı **"Hazır Paket Şablonu"** (ör. *4 Kameralı IP Set*, *Alarm Başlangıç Paketi*) tek tık yükleme -> 1 tık **"Müşteri Özeti PDF (Birim Fiyat Gizli)"** + otomatik DMS arşivi + onaylı **WhatsApp** metni.
- **Büyük Taahhüt / Proje Firması (500k Kayıt, Çoklu PC LAN, RBAC):** Server-side sayfalı teklif & ürün kataloğu, `xmin` + `RevisionNumber` optimistic concurrency, TRY/USD/EUR döviz + kur tarihi, `ApplicationPermission.ViewCosts` ile sunucu+UI çift katmanlı marj kalkanı, negatif/düşük marj uyarısı, `v1 -> v2 -> v3` revizyon fark özeti ve tek tık atomik dönüşüm (İş Emri + `StockReservations` + Eksik Parça Draft PO + Kapora/Cari).

### 2.2 Çapraz Modül Akış Şeması

```mermaid
flowchart LR
    PQ["Proje & Fiyat Teklifi<br/>(BoQ, Paket Şablon, Döviz, Revizyon)"]
    RBAC["RBAC ViewCosts Kalkanı<br/>(Sunucu + UI Maskeleme)"]
    PDF["İki Modlu PDF<br/>(Detaylı / Fiyat Gizli Özet)"]
    DMS["CustomerDocuments (DMS)<br/>(PDF + Ctrl+V Kroki/İmzalı)"]
    WA["Onaylı WhatsApp Taslağı<br/>(Önizleme + Kopyala/wa.me)"]
    CONV["Atomik Onay Dönüşümü<br/>(Idempotent + IsOptional Hariç)"]
    JOB["ServiceJob + InstallationOrder"]
    RES["InventoryDomainService<br/>(UTC StockReservations)"]
    PO["PurchasingCommandService<br/>(Eksik Parça Tedarikçi Bazlı Draft PO)"]
    LED["ICustomerLedgerService<br/>(Opsiyonel Kapora / Taksit)"]
    AG["ManagerAgenda & Dashboard<br/>(Geçerlilik Uyarıları + Win Rate %)"]

    RBAC --> PQ
    PQ --> PDF --> DMS
    PQ --> WA
    PQ --> CONV
    CONV --> JOB
    CONV --> RES
    CONV --> PO
    CONV --> LED
    PQ --> AG
```

### 2.3 Minimal İdempotent PostgreSQL DDL (Yalnızca Diskte Eksik Olanlar)

```sql
-- 1. ServiceProjects: Döviz, kur tarihi, onay kanalı ve dönüşüm izi (mevcut tabloya ek)
ALTER TABLE "ServiceProjects"
    ADD COLUMN IF NOT EXISTS "CurrencyCode" varchar(8) NOT NULL DEFAULT 'TRY',
    ADD COLUMN IF NOT EXISTS "ExchangeRate" numeric(18,6) NOT NULL DEFAULT 1,
    ADD COLUMN IF NOT EXISTS "ExchangeRateDateUtc" timestamp with time zone NULL,
    ADD COLUMN IF NOT EXISTS "ApprovalChannel" varchar(32) NULL,
    ADD COLUMN IF NOT EXISTS "ConvertedJobId" integer NULL,
    ADD COLUMN IF NOT EXISTS "ConvertedAtUtc" timestamp with time zone NULL,
    ADD COLUMN IF NOT EXISTS "DepositAmount" numeric(18,2) NOT NULL DEFAULT 0;

CREATE INDEX IF NOT EXISTS "IX_ServiceProjects_QuoteStatus_ValidUntil"
    ON "ServiceProjects" ("QuoteStatus", "ValidUntil");

-- 2. Hazır Sistem / Paket Şablonları (20 sn teklif + büyük proje tekrar kullanımı)
CREATE TABLE IF NOT EXISTS "QuotePackageTemplates" (
    "Id" serial PRIMARY KEY,
    "Name" varchar(160) NOT NULL,
    "Category" varchar(64) NOT NULL DEFAULT 'Genel',
    "Description" varchar(500) NULL,
    "ScopeNodesJson" text NOT NULL DEFAULT '[]',
    "DefaultDiscountPercent" numeric(5,2) NOT NULL DEFAULT 0,
    "DefaultKdvRate" numeric(5,2) NOT NULL DEFAULT 20,
    "CreatedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
    "CreatedBy" varchar(128) NOT NULL DEFAULT 'Sistem',
    "UpdatedAtUtc" timestamp with time zone NOT NULL DEFAULT (NOW() AT TIME ZONE 'UTC'),
    "IsDeleted" boolean NOT NULL DEFAULT false
);

CREATE INDEX IF NOT EXISTS "IX_QuotePackageTemplates_Category_Active"
    ON "QuotePackageTemplates" ("Category") WHERE "IsDeleted" = false;
```

---

## Bölüm 3: 3 Aşamalı Cerrahi Uygulama Paketi (YAML)

```yaml
PAKET_PQ1:
  ad: "P0/P1 Kırık, 500k Ölçek, RBAC ViewCosts Kalkanı & 1366x768 Temizliği"
  oncelik: P0
  kapsam:
    - id: PQ1.1
      baslik: "P0 Opsiyonel Kalem & Bozuk JSON Dönüşüm Düzeltmesi"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ProjectQuoteCommandService.cs
      degisiklik:
        - "ConvertApprovedToWorkOrderAsync (553-581): if (item.IsOptional) continue; ekle."
        - "Bozuk ProjectScopeJson catch bloğunda sessiz devam yerine Result.Failure + Serilog.Log.Warning dön."
        - "DbUpdateConcurrencyException yakalama ve temiz Türkçe çakışma mesajı ekle."
    - id: PQ1.2
      baslik: "500k Ölçek Server-Side Sayfalama + Ürün/Barkod Arama"
      dosyalar:
        - KamatekCrm.Application/Interfaces/IProjectQuoteReadService.cs
        - KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs
        - KamatekCRM/ViewModels/QuoteListViewModel.cs
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
      degisiklik:
        - "IProjectQuoteReadService'e GetPagedListAsync(search, status, page, pageSize) + SQL aggregate KPI (WinRate %, onaylı/bekleyen hacim) ve SearchProductsAsync(query, category, take=50) (barkod/SKU/ad ILike) ekle."
        - "QuoteListViewModel'de tüm listeyi RAM'e çekip bellekte filtreleme/Sum kaldır; debounced server-side sayfalama kullan."
        - "ProjectQuoteEditorViewModel'de 200 ürün sınırını kaldır; debounced barkod/SKU/ad server-side ürün araması ekle."
    - id: PQ1.3
      baslik: "RBAC ViewCosts Çift Katmanlı Kalkan (Sunucu + UI)"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.Phase18B.cs
        - KamatekCRM/ViewModels/QuoteListViewModel.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
        - KamatekCRM/Views/QuoteListView.xaml
      degisiklik:
        - "IsManagerOrAdmin rol stringi yerine IApplicationAuthorizationService.IsAuthorized(ApplicationPermission.ViewCosts) bağla."
        - "ProjectQuoteReadService'te ViewCosts yoksa PurchasePrice, TotalCost ve TotalProfit alanlarını sunucu tarafında 0/null maskele."
        - "QuoteListView.xaml:237 (Net Kâr) ve ProjectQuoteEditorView.xaml:335 (İşçilik/Maliyet) sütunlarını BindingProxy + CanViewCost ile gizle."
    - id: PQ1.4
      baslik: "IsDirty Kapanış Koruması, 3-Tema & 1366x768 Ergonomi"
      dosyalar:
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
        - KamatekCRM/Services/PdfService.cs
      degisiklik:
        - "ProfitColor hardcoded #4CAF50/#F44336 kaldır -> bool IsProfitPositive + tema DynamicResource (StatusSuccessFg/StatusErrorFg)."
        - "ProjectQuoteEditorView.xaml:168-172 yan panelleri 1366x768@125% DPI'da daraltılabilir (220/240 varsayılan + tek tık katalog/ağaç gizle-göster) yap; tüm yeni butonlara AutomationProperties.Name + Tabular ekle."
        - "IsDirty bayrağı + sekme/pencere kapanışında kaydedilmemiş değişiklik uyarısı (0 ShowDialog, IDialogService)."
        - "PdfService.cs:227-228 DateTime.Now -> DateTime.UtcNow.ToLocalTime()."

PAKET_PQ2:
  ad: "Hazır Paket Şablonları, Döviz & Marj Uyarısı, Revizyon Farkı, İki Modlu PDF & Ctrl+V DMS / WhatsApp"
  oncelik: P1
  kapsam:
    - id: PQ2.1
      baslik: "İdempotent DDL + Hazır Sistem/Paket Şablonları (QuotePackageTemplates)"
      dosyalar:
        - KamatekCrm.Shared/Models/ERP/ProjectModels.cs
        - KamatekCrm.Infrastructure/Data/AppDbContext.cs
        - KamatekCrm.Infrastructure/Services/DatabaseInitializationService.cs
        - KamatekCrm.Infrastructure/Services/ProjectQuoteCommandService.cs
      degisiklik:
        - "ServiceProjects döviz/dönüşüm kolonları + QuotePackageTemplates tablosu idempotent DDL ekle."
        - "Mevcut mahali/ağacı paket şablonu olarak kaydetme ve tek tık teklife ekleme akışı (satır içi çekmece, 0 ShowDialog)."
    - id: PQ2.2
      baslik: "Döviz (TRY/USD/EUR), Kur Tarihi & Düşük/Negatif Marj Kalkanı"
      dosyalar:
        - KamatekCrm.Application/Services/ProjectQuotePricingPolicy.cs
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
      degisiklik:
        - "TRY/USD/EUR seçimi + kur + ExchangeRateDateUtc; güncel ürün alış maliyetinden kâr/marj hesabı ve eşik altı marjda yüksek kontrastlı uyarı bandı (yalnız CanViewCost yetkili rollerde)."
    - id: PQ2.3
      baslik: "Revizyon Zinciri (v1 -> v2 -> v3) Fark Özeti & Geri Yükleme"
      dosyalar:
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
      degisiklik:
        - "RevisionsJson kayıtlarını satır içi Revizyon Geçmişi çekmecesinde listele (tarih, tutar farkı, iskonto değişimi, tek tık yeni revizyon olarak geri yükle)."
    - id: PQ2.4
      baslik: "İki Modlu PDF (Fiyat Gizli Özet), Ctrl+V Kroki DMS & Onaylı WhatsApp"
      dosyalar:
        - KamatekCRM/Services/PdfService.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml.cs
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
      degisiklik:
        - "PdfService.GenerateProjectQuote'a hideLineUnitPrices parametresi ekle: 'Detaylı Kalem PDF' ve 'Birim Fiyat Gizli — Bölüm & Paket Toplamlı PDF' seçenekleri."
        - "Ctrl+V (Clipboard.ContainsImage -> metin yapıştırmayı bozmadan) ile keşif krokisi/imzalı teklifi CustomerDocuments DMS'e yükle."
        - "Kullanıcı onaylı satır içi WhatsApp Teklif Taslağı önizlemesi (düzenle, panoya kopyala, onaylı wa.me aç — asla otomatik gönderme)."

PAKET_PQ3:
  ad: "Tek Tık Atomik Onay Dönüşümü (Stok Rezerve + Eksik Parça PO + Kapora/Cari) & Ajanda/Dashboard Köprüsü"
  oncelik: P1
  kapsam:
    - id: PQ3.1
      baslik: "Atomik Onay Dönüşümü: İş Emri + StockReservations + Eksik Parça Draft PO + Kapora"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ProjectQuoteCommandService.cs
        - KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
        - KamatekCRM/Views/ProjectQuoteEditorView.xaml
      degisiklik:
        - "Onaylı teklif dönüşümünde satır içi özet çekmecesi: (1) Kurulum İş Emri (idempotent, ConvertedJobId kaydı), (2) Mevcut stoklar için UTC StockReservations, (3) Eksik ürünler için tedarikçiye göre gruplu Draft PO, (4) Opsiyonel kapora/taksit için ICustomerLedgerService kaydı."
        - "Çift dönüşüm kilidi (ConvertedJobId.HasValue veya mevcut ServiceJob) + WorkstationDataChangedEvent('ProjectQuote', 'ServiceJob', 'Inventory', 'Purchasing')."
    - id: PQ3.2
      baslik: "0-LLM Geçerlilik Takibi & Win Rate % (ManagerAgenda + Dashboard)"
      dosyalar:
        - KamatekCrm.Application/Interfaces/IProjectQuoteReadService.cs
        - KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs
        - KamatekCRM/ViewModels/ManagerAgendaViewModel.cs
        - KamatekCRM/Views/ManagerAgendaView.xaml
        - KamatekCRM/ViewModels/DashboardViewModel.cs
        - KamatekCRM/Views/DashboardView.xaml
      degisiklik:
        - "GetExpiringQuotesSummaryAsync(daysAhead=7, take=20) + GetQuoteFunnelKpiAsync() (Win Rate %, açık hacim — CanViewCost korumalı)."
        - "ManagerAgenda ve Dashboard'da geçerliliği yaklaşan/dolan teklifler kartı + tek tık OpenProjectQuoteTab(projectId) deep-link + canlı 200ms debounce yenileme."
```
