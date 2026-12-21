# Analitik & Raporlar — Akıllı BI, Anomali Dedektörü & Otomatik Rapor Motoru 360 (Gate 1 Denetim)

> **Mod:** STRICT READ-ONLY (Gate 1) · Kod değişikliği yok · `dotnet build/test/run` yok
> **Tarih:** 2026-12-20
> **Kapsam:** Yalnızca Analitik & Raporlar modülü ve salt-okunur dokunma noktaları (`FinanceReadService`, `DashboardController`, `AppDbContext`)
> **Statik Kapı (`kamatek-guard.ps1`):** `CRIT=0 | WARN=88 | IGNORED=3` (10146ms) — Analitik/Rapor dosyalarındaki isabetler aşağıda listelendi.

---

## 1. Envanter ve Doğrulanmış Kusurlar (`1_inventory_and_verified_defects`)

### 1.1 Disk Envanteri

| Dosya / Bileşen | Durum | Rol / Not |
|---|---|---|
| `KamatekCRM/Views/AnalyticsView.xaml` (215 satır) | `[YARIM]` | `LiveChartsCore.SkiaSharpView.WPF` ile 1 PieChart + 2 CartesianChart; sadece `ServiceJobs` verisi gösteriyor, Finans/Satış/Stok BI yok |
| `KamatekCRM/Views/AnalyticsView.xaml.cs` (12 satır) | `[VAR]` | Sadece `InitializeComponent()` |
| `KamatekCRM/ViewModels/AnalyticsViewModel.cs` (333 satır) | `[YARIM]` | Doğrudan `IDbContextFactory<AppDbContext>`, sınırsız `ToListAsync()`, bellek-içi `GroupBy`, sabit `SKColors.*`, `DateTime.Now`, `IDisposable`/CTS/`IsBusy` yok |
| `KamatekCRM/Views/StockReportsView.xaml` (592 satır) | `[VAR]` | `ColumnHeaderHeight="40"` ve `Tabular` sayı hizalaması mevcut (iyi referans desen) |
| `KamatekCRM/ViewModels/StockReportsViewModel.cs` (631 satır) | `[YARIM]` | `CanViewCost` (L33) maskelemesi var, ancak doğrudan `IDbContextFactory<AppDbContext>` ve çoklu `ToListAsync()` mevcut |
| `KamatekCRM/Services/ReportService.cs` (337 satır) | `[YARIM]` | Senkron EF Core `.ToList()`, N+1 sorgu (`Inventories`), durum filtresi eksik (`Draft`/`Cancelled`), sahte CSV `ExportToExcel` (BOM/RFC-4180/formül koruması yok) |
| `KamatekCrm.Shared/Enums/ReportType.cs` (23 satır) | `[VAR]` | Rapor türleri enum'ı |
| `KamatekCrm.Shared/Models/ReportModels.cs` (52 satır) | `[VAR]` | `ReportResult` modeli |
| `KamatekCRM/Services/PdfService.cs:3752` | `[YARIM]` | `GenerateAnalyticsReport(...)` monolitik `PdfService.cs` (4321 satır) içinde; `PdfService.Analytics.cs` partial dosyası henüz yok |
| `KamatekCrm.API/Controllers/ReportsController.cs` (188 satır) | `[YARIM]` | `[Authorize]` var, RBAC/`ViewCosts` yok, tarih sınırı yok, `AsNoTracking` eksik, bellek-içi `Sum`/`Count` |
| `KamatekCrm.API/Controllers/ExportController.cs` (115 satır) | `[YARIM]` | Sınırsız `.ToListAsync()`, tarih/satır limiti yok, `AsNoTracking` yok, `LaborCost` için `ViewCosts` kontrolü yok |
| `KamatekCrm.API/Controllers/DashboardController.cs` (346 satır) | `[YARIM]` | Salt-okunur dokunma noktası: L193 `SalesOrders` UTC tarih ve sınırsız `ToListAsync()` |
| `KamatekCrm.API/Services/PdfReportService.cs` (468 satır) | `[VAR]` | QuestPDF tabanlı API PDF servisi |
| `KamatekCrm.Application/Services/FinanceCsvExporter.cs` (92 satır) | `[VAR]` | Altın standart referans: UTF-8 BOM, `;` ayırıcı, `tr-TR`, RFC-4180 + Excel formül enjeksiyonu koruması |
| `KamatekCrm.Infrastructure/Services/FinanceReadService.cs:356` | `[VAR]` | Altın standart referans (`// @anchor: finance-f2a-read-analytics`): yerel gün -> UTC `[startUtc, endUtc)` dönüşümü (L370-372) |
| `IAnalyticsReadService` / `AnalyticsReadService` | `[YOK]` | Uygulama/altyapı katmanında merkezi BI okuma servisi yok |
| `SavedReportTemplates` / `ScheduledReportRuns` | `[YOK]` | Kayıtlı rapor şablonu ve zamanlanmış rapor paketi altyapısı yok |
| `ScheduledReportRunner` | `[YOK]` | Arka plan haftalık/aylık PDF+CSV rapor paketleyici yok |
| `PdfService.Analytics.cs` | `[YOK]` | Modüler analitik PDF partial sınıfı yok |
| `AnalyticsController` (API) | `[KOPUK]` | Şu an `ReportsController` ve `DashboardController` dağınık durumda; sertleştirilmiş tekil BI uç noktası yok |

### 1.2 Doğrulanmış Grafik & Dışa Aktarma NuGet Paketleri (`.csproj`)

| Proje | Paket | Sürüm | Satır |
|---|---|---|---|
| `KamatekCRM/KamatekCrm.csproj` | `LiveChartsCore` | `2.0.0-rc2` | L42 |
| `KamatekCRM/KamatekCrm.csproj` | `LiveChartsCore.SkiaSharpView` | `2.0.0-rc2` | L44 |
| `KamatekCRM/KamatekCrm.csproj` | `LiveChartsCore.SkiaSharpView.WPF` | `2.0.0-rc2` | L46 |
| `KamatekCRM/KamatekCrm.csproj` | `ClosedXML` | `0.102.3` | L64 |
| `KamatekCRM/KamatekCrm.csproj` | `QuestPDF` | `2024.12.2` | L68 |
| `KamatekCRM/KamatekCrm.csproj` | `SkiaSharp` | `2.88.6` | L86 |
| `KamatekCrm.API/KamatekCrm.API.csproj` | `ClosedXML` | `0.104.2` | L17 |
| `KamatekCrm.API/KamatekCrm.API.csproj` | `QuestPDF` | `2024.12.3` | L32 |
| `KamatekCrm.API/KamatekCrm.API.csproj` | `SkiaSharp` | `2.88.6` | L43 |

> **Önemli:** Yeni bir grafik NuGet'i eklenmeyecek; projede zaten kurulu olan **`LiveChartsCore.SkiaSharpView.WPF` (`2.0.0-rc2`)** + **`SkiaSharp` (`2.88.6`)** + **`QuestPDF`** + **`ClosedXML`** kullanılacak.

### 1.3 Metrik Doğruluk ve Ölçek Denetim Matrisi

| Boyut | Mevcut Durum | Risk / Kusur |
|---|---|---|
| **Gelir / İade / Transfer Hariç Tutma** | `ReportsController.cs:62-84` `SalesOrders` (Completed) topluyor ama **`SalesReturns` düşmüyor**. `ReportService.cs:47-60` `SalesOrders` durum filtresi olmadan (Draft/Cancelled dahil!) topluyor ve `SalesReturns` düşüyor. `ReportService.cs:288-293` `FinancialTransactionPolicy` ile transferleri ayırıyor. | Yanlış net ciro ve şişkin gelir metrikleri |
| **Etiket ↔ Hesaplama Uyumu** | `AnalyticsView.xaml:200` `"Aylık tamamlanan servis talepleri değişimi"` yazıyor ama `AnalyticsViewModel.cs:289` tüm durumları (`Cancelled`/`Pending` dahil!) sayıyor. | Yönetici kararlarında yanıltıcı grafik |
| **COGS & `ViewCosts` Maskeleme** | `StockReportsViewModel.cs:33` `CanViewCost` kullanıyor. Ancak `ReportsController.cs:108-126` (`AverageCost`, `StockValue`, `PotentialProfit`) ve `ExportController.cs:53` (`LaborCost`) **yetkisiz sızıntı** yapıyor. | Finansal gizlilik ihlali (RBAC bypass) |
| **Yerel Gün → UTC+3 Sınırları** | `FinanceReadService.cs:370-372` doğru `[startUtc, endUtc)` dönüşümünü yapıyor. Buna karşılık `AnalyticsViewModel.cs:189-195,284,292`, `ReportsController.cs:59-60` ve `DashboardController.cs:33,193` doğrudan `DateTime.UtcNow` / `DateTimeKind.Utc` kullanıyor. | Türkiye (UTC+3) 00:00–02:59 arası işlemler yanlış güne/aya kayar |
| **500k SQL Toplama & Bellek** | `AnalyticsViewModel.cs:205-209,285-289`, `ReportService.cs:54,60,106,143,194,285`, `ReportsController.cs:123,168`, `ExportController.cs:56,84` sınırsız `.ToListAsync()`/`.ToList()` + bellek-içi `GroupBy`/`Sum`/`Count`. | 500k kayıtta **OOM / UI donması / API timeout** |
| **RBAC & Tarih Aralığı Sınırı** | `ReportsController` ve `ExportController` yalnızca `[Authorize]` taşıyor; rol/izin ve `<= 366` gün sınırı yok. | Yetkisiz erişim & DoS riski |
| **Dışa Aktarma Güvenliği** | `ReportService.cs:312-324` `ExportToExcel` aslında ham CSV döndürüyor; UTF-8 BOM, RFC-4180 tırnaklama ve Excel formül enjeksiyonu (`=,+,-,@`) koruması yok. | Türkçe karakter bozulması ve CSV injection |

### 1.4 Doğrulanmış P0/P1 Kusur Tablosu

| Öncelik | Dosya:Satır | Sorun | Risk | Kanıt `[VERIFIED]` |
|---|---|---|---|---|
| **P0** | `KamatekCRM/ViewModels/AnalyticsViewModel.cs:205-209` | `ServiceJobs` üzerinde `Include(j => j.AssignedUser)` ile **sınırsız `.ToListAsync()`** (kullanılmayan navigation include!) + bellek-içi `GroupBy`/`Count` (L218, L248) | 500k OOM, gereksiz JOIN, UI donması | `var allJobs = await context.ServiceJobs.AsNoTracking().Include(j => j.AssignedUser).Where(...).ToListAsync();` |
| **P0** | `KamatekCrm.API/Controllers/ReportsController.cs:108-126` | `stock-valuation` sınırsız `.ToListAsync()`, bellek-içi `Sum()` (`G16 WARN`) ve **`AverageCost`/`PotentialProfit` için `ViewCosts` maskesi yok** | Maliyet sızıntısı + 500k bellek patlaması | `[Authorize]` (L13) altında `p.AverageCost` ve `PotentialProfit` filtresiz dönüyor |
| **P0** | `KamatekCrm.API/Controllers/ReportsController.cs:62-84` | `monthly-revenue` **SalesReturns düşmüyor**, `Task.FromResult(await ...)` anti-deseni, `DateTimeKind.Utc` ay sınırı (UTC+3 hatası) | Yanlış ciro ve kâr marjı | `salesRevenue + serviceRevenue - expenses` (`SalesReturns` yok) |
| **P0** | `KamatekCrm.API/Controllers/ReportsController.cs:42-43` | `technician-performance` `CompletedJobs` sorgusunda **üst tarih sınırı (`j.CreatedDate <= end`) eksik** | Geçmiş/gelecek tarihli işler tamamlanan sayısına karışıyor | `CompletedJobs = _context.ServiceJobs.Count(j => j.AssignedUserId == u.Id && j.Status == JobStatus.Completed && j.CreatedDate >= start)` |
| **P0** | `KamatekCrm.API/Controllers/ReportsController.cs:162-176` | `sla-performance` **tarih sınırı (`days`) kontrolsüz**, sınırsız `.ToListAsync()` + bellek-içi `Count()` | API DoS / OOM | `var jobs = await _context.ServiceJobs.Where(j => j.CreatedDate >= since && j.SlaDeadline.HasValue).ToListAsync();` |
| **P0** | `KamatekCrm.API/Controllers/ExportController.cs:27-88` | Sınırsız `.ToListAsync()`, `AsNoTracking` yok, tarih/satır limiti yok, `LaborCost` için **`ViewCosts` kontrolü yok** | Maliyet sızıntısı & OOM | `LaborCost = j.LaborCost` (L53), `[Authorize]` (L11) dışında yetki yok |
| **P0** | `KamatekCRM/Services/ReportService.cs:47-60, 143-163` | Senkron `.ToList()`, `SalesOrders` durum filtresi eksik (`Draft`/`Cancelled`), **`Inventories` N+1 sorgu** döngü içinde | Yanlış ciro + ciddi DB yükü | `context.Inventories.Where(i => i.ProductId == product.Id).Sum(...)` (L147, L163) |
| **P0** | `KamatekCRM/Services/ReportService.cs:312-324` | `ExportToExcel` sahte CSV döndürüyor; UTF-8 BOM, RFC-4180 ve formül enjeksiyon koruması (`=,+,-,@`) yok | Veri bozulması & Excel CSV injection | `return System.Text.Encoding.UTF8.GetBytes(csv);` (L323) |
| **P1** | `KamatekCRM/ViewModels/AnalyticsViewModel.cs:232,241,264,312-313` | Sabit `SKColors.Black`, `LightGray`, `CornflowerBlue`, `LightBlue`, `Blue` ve `Axis.LabelsPaint` eksikliği | Koyu temada okunmayan pasta/eksen etiketleri | `DataLabelsPaint = new SolidColorPaint(SKColors.Black)` (L232) |
| **P1** | `KamatekCRM/Views/AnalyticsView.xaml:200` ↔ `AnalyticsViewModel.cs:289` | Grafik alt başlığı "tamamlanan servis talepleri" diyor ama sorgu tüm durumları sayıyor | Yanıltıcı KPI trendi | `Where(j => j.CreatedDate >= ...)` — `Status == JobStatus.Completed` filtresi yok |
| **P1** | `KamatekCRM/ViewModels/AnalyticsViewModel.cs:19-47, 101` | `IDisposable`, `CancellationTokenSource`, `IsBusy`/`CanExecute` yok; `DateTime.Now` (`G14 WARN` benzeri) | Çakışan asenkron yenilemeler, sızıntı | Hızlı dönem değiştirme yarış durumu |
| **P1** | `KamatekCRM/Views/AnalyticsView.xaml:14,91,153,180,208` | `Margin="32"` / `Padding="24"` / sabit grafik `Height="320"/"220"` | `1366x768 @ 125%` ölçeğinde sıkışma ve gereksiz kaydırma | `UniformGrid Columns="3"` + yüksek iç boşluklar |
| **P1** | `KamatekCRM/Services/PdfService.cs:3676,3681-3682` | `kamatek-guard.ps1` `G14 WARN`: `DateTime.Now` kullanımı | Sunucu/istemci zaman farkı | `kamatek-guard.ps1` çıktısında doğrulandı |
| **P1** | `KamatekCrm.Infrastructure/Data/AppDbContext.cs` | `SalesOrders` ve `ServiceJobs` için bileşik analitik indeks eksik (`CashTransactions` L934-935 mevcut) | 500k dönem sorgularında tam tablo taraması | `Select-String` ile doğrulandı |

### 1.5 Elenen Yanlış Pozitifler (Dropped False Positives)
- `kamatek-guard.ps1` `G01 CRIT=0`: `Views/*.xaml` dosyalarında sabit `#hex` yok (sabit renkler yalnız C# `AnalyticsViewModel.cs` içinde `SKColors.*` olarak tespit edildi).
- `CashTransactions` indeksleri: `IX_CashTransactions_Date_Type` ve `IX_CashTransactions_Account_Date` `AppDbContext.cs:934-935` satırlarında zaten tanımlı — yeniden eklenmeyecek.
- `StockReportsView.xaml`: `ColumnHeaderHeight="40"` ve `Tabular` sayı hizalaması zaten mevcut; yalnız VM katmanındaki `AppDbContext` bağımlılığı ve sınırsız `ToListAsync()` riski var.

---

## 2. Akıllı BI ve Otomasyon 360 Mimarisi (`2_smart_bi_and_automation_360_architecture`)

### 2.1 500k Sunucu-Taraflı BI Okuma Motoru (`IAnalyticsReadService`)
- **Sıfır VM `AppDbContext`**, **sıfır sınırsız `ToListAsync()`**.
- Tüm agregasyonlar SQL'e çevrilebilir anonim tip projeksiyonu (`GroupBy(...).Select(g => new { ... })` ardından `OrderByDescending`) ile EF Core tarafından PostgreSQL'de çalıştırılır.
- **Dönem-karşılaştırmalı delta (`%`):** Her KPI için seçili `[startUtc, endUtc)` ile bir önceki eşit uzunluktaki `[prevStartUtc, prevEndUtc)` karşılaştırılarak artış/azalış yüzdesi ve yön oku üretilir.
- **Sunucu-taraflı `ViewCosts` maskelemesi:** `IAuthorizationService` üzerinden `ApplicationPermission.ViewCosts` yoksa COGS, brüt kâr, marj ve stok maliyeti sunucudan `null` / gizli döner (UI gizlemesine asla güvenilmez).
- **Yerel Gün → UTC Dönüşümü:** `FinanceReadService.cs:370-372` içindeki kanıtlanmış desen standart alınır (`DateTime.SpecifyKind(localDate.Date, DateTimeKind.Local).ToUniversalTime()`).

### 2.2 Kural Tabanlı Anomali & Fırsat Dedektörü (`0-LLM`)
1. **Marj Erozyonu:** Satış brüt marjı `< %10` olan ürün/kategoriler.
2. **Ölü Stok (Dead Stock):** `90+` gündür hiç satışı olmayan, stoğu `> 0` ürünler (değer sırasıyla).
3. **Kayıp Riskli VIP Müşteriler:** Son `30` günde harcaması önceki döneme göre `> %40` düşen üst segment müşteriler.
4. **Anormal İade Sıçraması:** İade oranı dönem ortalamasının `> 2x` üstüne çıkan ürünler.
5. **SLA İhlalli Servis Kategorileri:** SLA uyum oranı `< %85` olan kategoriler.
- Her anomali kartı **tek tık derin bağlantı (deep-link)** sağlar: `Customer`, `Product`, `Interactions`, `Finance`.

### 2.3 ABC Envanter, RFM Müşteri ve Personel Karneleri
- **Ürün ABC Analizi:** Ciro veya kâr katkısına göre `A (%80) / B (%15) / C (%5)` sınıflandırması.
- **Müşteri RFM Segmentasyonu:** `Şampiyon`, `Sadık`, `Riskli`, `Kayıp Adayı` + `Interactions` modülüne **tek tık takip kaydı** başlatma.
- **Personel Karneleri:**
  - *Teknisyen:* Tamamlanan iş, SLA uyum `%`, ortalama çözüm süresi, tekrar arıza oranı.
  - *Kasiyer/Satış:* Toplam ciro, indirim oranı, iade adedi ve oranı.

### 2.4 Akıllı Rapor Oluşturucu, Kayıtlı Preset'ler & Otomatik Paketler
- Tıklanabilir dönem/modül çipleri (form duvarı yok): `Bugün / 7G / 30G / Bu Ay / Bu Çeyrek / Bu Yıl` + `Özet / Satış / Finans / Servis / Stok / Personel`.
- `SavedReportTemplates`: Sık kullanılan filtre+modül kombinasyonlarını sabitleme (pin).
- `ScheduledReportRunner` (hafif arka plan servisi): Harici cron gerektirmeden haftalık/aylık **Yönetici PDF** + **Mali Müşavir UTF-8 BOM CSV** paketlerini yapılandırılmış klasöre üretir (`FinanceCsvExporter` formül enjeksiyon koruması ile).

### 2.5 Web API & Minimal İdempotent PostgreSQL DDL
- Sertleştirilmiş `AnalyticsController`: RBAC izin kontrolü (`ViewFinance`/`ViewCosts`), tarih aralığı sınırı (`<= 366` gün), `AsNoTracking()`, `pageSize` limiti.
- Yalnızca gerçekten eksik tablolar ve indeksler (idempotent DDL):
  - `SavedReportTemplates` (id, name, module_key, period_key, filters_json, is_pinned, created_by, created_at_utc)
  - `ScheduledReportRuns` (id, template_id, period_start_utc, period_end_utc, output_format, file_path, status, error_message, executed_at_utc)
  - Bileşik indeksler (mevcut `IX_CashTransactions_*` hariç):
    - `IX_SalesOrders_Status_Date` ON `SalesOrders (Status, Date)`
    - `IX_SalesReturns_Date` ON `SalesReturns (Date)`
    - `IX_ServiceJobs_Status_CreatedDate` ON `ServiceJobs (Status, CreatedDate)`
    - `IX_ServiceJobs_AssignedUser_Status_CompletedDate` ON `ServiceJobs (AssignedUserId, Status, CompletedDate)`

---

## 3. Üç Cerrahi Uygulama Paketi (`3_three_surgical_packages`)

```yaml
PAKET_AN1:
  baslik: "P0 Doğruluk/Ölçek/RBAC Onarımı + İdempotent DDL + 500k IAnalyticsReadService + Modern 3-Tema AnalyticsView"
  kapsam:
    - "IAnalyticsReadService + AnalyticsReadService (SQL agregasyon, period-over-period delta %, server-side ViewCosts maskeleme, yerel-gün -> UTC [startUtc, endUtc) sınırı)"
    - "İdempotent PostgreSQL DDL: SavedReportTemplates, ScheduledReportRuns ve eksik SalesOrders/SalesReturns/ServiceJobs bileşik indeksleri"
    - "ReportService.cs P0 onarımı: durum filtresi, N+1 Inventory kaldırma, async AsNoTracking, SalesReturns tutarlılığı"
    - "AnalyticsViewModel refactor: AppDbContext kaldır, CTS/IsBusy/IDisposable/CanExecute ekle, DateTime.Now kaldır, tema-duyarlı LiveChartsCore (SKColor kaynak okuması + Axis LabelsPaint)"
    - "AnalyticsView.xaml yenileme: tıklanabilir dönem/modül çipleri, explicit Foreground, ColumnHeaderHeight=36, Tabular numerals, 1366x768 @ 125% uyumlu boşluklar, 0 #hex/emoji/ShowDialog"
    - "Grafik etiket ↔ sorgu uyumunu düzelt (tamamlanan iş trendi)"
  risk: "Orta (VM/Servis sözleşmesi değişikliği, DI kaydı gerekli)"
  dogrulama: "kamatek-guard.ps1 exit 0 + 0 sabit SKColor + 0 VM AppDbContext"

PAKET_AN2:
  baslik: "Akıllı Anomali & Fırsat Dedektörü + ABC/RFM Segmentasyonu + Personel Karneleri + Tek Tık Deep-Link"
  kapsam:
    - "0-LLM kural tabanlı anomali motoru (Marj < %10, Ölü stok 90g+, VIP kayıp riski > %40, İade sıçraması, SLA < %85)"
    - "Ürün ABC (A/B/C) ve Müşteri RFM (Şampiyon/Sadık/Riskli/Kayıp Adayı) SQL hesaplamaları"
    - "Teknisyen (SLA, çözüm süresi, tekrar arıza) ve Kasiyer (ciro, indirim, iade) performans karneleri"
    - "Tek tık deep-link aksiyonları: Customer, Product, Interactions takip oluşturma, Finance"
  risk: "Düşük-Orta (mevcut IAnalyticsReadService genişletmesi)"
  dogrulama: "kamatek-guard.ps1 exit 0 + ViewCosts maskesi test kontrolü"

PAKET_AN3:
  baslik: "Kayıtlı Rapor Preset'leri + Otomatik Zamanlanmış Paketleyici + PdfService.Analytics.cs + API Sertleştirme"
  kapsam:
    - "SavedReportTemplates CRUD ve pin/favori UI çipleri"
    - "ScheduledReportRunner arka plan servisi (haftalık/aylık Yönetici PDF + Mali Müşavir UTF-8 BOM CSV, formül enjeksiyon korumalı)"
    - "PdfService.Analytics.cs partial ayrımı + ReportService.ExportToExcel gerçek UTF-8 BOM + RFC-4180 + formül koruması (FinanceCsvExporter yeniden kullanımı)"
    - "ReportsController / ExportController -> AnalyticsController sertleştirme (RBAC, ViewCosts maske, <=366 gün sınırı, upper-bound düzeltmesi, AsNoTracking, SalesReturns düşümü)"
  risk: "Orta (API sözleşmesi ve arka plan servis yaşam döngüsü)"
  dogrulama: "kamatek-guard.ps1 exit 0 + API yetki/tarih sınırı statik kontrolü"
```
