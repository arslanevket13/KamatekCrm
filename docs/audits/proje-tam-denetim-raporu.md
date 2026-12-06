# KamatekCRM — Uçtan Uca Salt-Okuma Denetim Raporu

| Alan | Değer |
|---|---|
| Depo | `D:\Antigravity\KamatekCrm` |
| Hedef framework | `net9.0-windows7.0` (`KamatekCRM\KamatekCRM.csproj:9`), `Nullable=enable` (`:12`) |
| Çözüm ölçeği | 10 proje (2'si bayat `*_wpftmp.csproj`), 680 `.cs`/`.xaml` (bin/obj/migrations hariç), 6,66 MB |
| Statik kapı | `kamatek-guard.ps1` — 6.149 ms, 72 view, 629 `.cs` |
| Çalışma zamanı kanıtı | `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` (1.039 B, son yazım 04.12.2026 21:39) |
| Yöntem | Yalnız okuma: `Select-String`, `Get-Content`, `kamatek-guard.ps1`. `dotnet build/test/run` **çalıştırılmadı**. Hiçbir kaynak dosya değiştirilmedi. |
| Etiketler | `[VERIFIED]` = satır kanıtlı; `[LIKELY]` = kanıttan türetilmiş, çalıştırma ile doğrulanmamış |

> Puanlar mühendislik değerlendirmesidir (0–100); her puan aynı satırdaki kanıtla gerekçelendirilmiştir. Puan tek başına ölçüm değil, önceliklendirme aracıdır.

---

## 1. Proje Sağlık Karnesi & Yönetici Özeti

### 1.1 Statik kapı sonucu

`powershell -NoProfile -ExecutionPolicy Bypass -File scripts\kamatek-guard.ps1` → **exit 0** [VERIFIED]

| Kapı | Seviye | Sayı | Durum |
|---|---|---:|---|
| G01 sabit `#hex` (Views) | CRIT | 0 | ✅ |
| G02 `{StaticResource ...Brush}` (Views) | CRIT | 0 | ✅ |
| G03 tanımsız `{StaticResource}` | CRIT | 0 | ✅ |
| G04 tema `x:Key` paritesi | CRIT | 0 | ✅ (3 tema: PremiumLight 19,1 KB / MidnightDark 19,2 KB / Glassmorphism 20,5 KB) |
| G05 boş `catch` | CRIT | 0 | ✅ |
| G06 DialogSvc dışı `MessageBox.Show` | CRIT | 0 | ✅ |
| G07 çıplak `BeginTransaction` | CRIT | 0 | ✅ |
| G08 DialogSvc dışı `ShowDialog` | WARN | **40** | ⚠️ |
| G09 `e.Cancel`'sız `async void *Closing` | CRIT | 0 | ✅ |
| G10 `TextBlock` yanı `DropShadowEffect` | WARN | 0 | ✅ |
| G11 kırık `Command="{Binding}"` | WARN | 0 | ✅ **ama yanlış negatif** (bkz. 2.1) |

**Yorum:** Statik kapı temiz görünüyor; fakat G11 yalnız `Command=` metnini denetliyor ve yalnız `DataContext.` önekini View'un kendi VM'ine göre çözüyor (`scripts\kamatek-guard.ps1:295`). Log'daki bağlama hataları bu kapıdan **sessizce geçiyor**; ayrıca canlı sekmede `AncestorType=Window` yüzünden ölen komutlar (P0-2) hiç görülmüyor. Kapının "0" sonucu, "kırık bağlama yok" değil, "kapının görmediği kırık yok" anlamına geliyor.

### 1.2 Çalışma zamanı sinyali — 3 kayıt, 3'ü de bayat/doğrulanmalı

| # | Zaman | Hata | Değerlendirme |
|---|---|---|---|
| 1 | 2026-12-04T18:38:14.599 | `'DisplayName' property not found on 'ServiceJobStatusFilterOption'` (ComboBox) | **Bayat.** Kayıt `Label` taşıyor (`ServiceJobViewModel.cs:26`), XAML `DisplayMemberPath="Label"` kullanıyor (`ServiceJobsView.xaml:235`). Log sonrası düzeltilmiş; log rotasyonu olmadığı için iz kalıyor. [VERIFIED] |
| 2 | 2026-12-04T18:38:14.621 | `'DisplayName' ...` (TextBlock) | Aynı bayat kayıt. [VERIFIED] |
| 3 | 2026-12-04T18:39:03.055 | `'RemoveChecklistItemCommand' not found on 'NavigationService'` — `DataItem='MainWindow'` | **Bayat / doğrulanmalı.** Komut VM'de **var** (`ServiceJobViewModel.SmartRadar.cs:414-419` → `RemoveChecklistItemCommand`); görünüm DataContext'i `ServiceJobViewModel` bekliyor (`NewServiceJobView.xaml.cs:54`). Log, yeni sekme sarmalayıcısı (`NewServiceJobTabViewModel`) öncesine ait. Yeniden çalıştırıp log'a bakmadan P0 sayılmamalı. [VERIFIED satırlar; güncel durum LIKELY] |

> **Ders:** Tek 1.039 B'lik log, 04.12 kodunu anlatıyor; bugünkü ağacı değil. Rotasyonsuz log, yanlış P0 avına yol açıyor (bkz. P1-12). Bu raporda yalnız **kod düzeyinde doğrulanmış** kırıklar P0'a alındı.

### 1.3 Modül karnesi

| Modül | Ana kanıt | Puan | Durum | En kritik bulgu |
|---|---|---:|---|---|
| Kontrol Paneli (Dashboard) | `DashboardViewModel.cs:496,526,550` SQL `CountAsync` + `Take(10)`; DTO projeksiyonu | **88** | ✅ İyi | Yalnız grafik toplamları bellekte (`:612-641`) |
| Kabuk & Navigasyon | `App.xaml.cs:1150` `async void OnExit`; 40 `ShowDialog` | **52** | ⚠️ Orta | Kapanışta yedek/pg stop yarıda kesilebilir |
| Proje & Fiyat Teklifi | `ProjectQuoteReadService.cs:132-146` sayfasız tam yükleme | **60** | ⚠️ Orta | 500k teklifte bellek şişmesi |
| Müşteriler & Cari | `ProjectQuoteEditorView.xaml:511` RBAC guard; canlı senkron yok | **66** | ⚠️ Orta | Modüller arası tazeleme kopuk |
| Tamir / Servis / PDF | `RepairListView.xaml` 35 emoji; `PdfService.cs:50-65` fire-and-forget | **61** | ⚠️ Orta | Denetim izi sessizce kaybolabilir |
| Stok / Ürün / Tedarikçi | `InventoryDomainService.cs:705` offset sayfalama | **58** | ⚠️ Orta | Derin sayfada yavaşlama |
| İş Emirleri & Yeni İş Emri | `ServiceJobViewModel.cs:2454` sabit 50; `Phase17.cs:204` PageSize=50 | **44** | 🔴 Zayıf | Sayfalama ölü: 50'den fazlası erişilemez |
| İletişim & Talep Merkezi | 140,8 KB tek view; `VM:1302` `PageSize=500` sayaç | **42** | 🔴 Zayıf | Sayaçlar 500'de doyuyor = **yanlış sayı** |
| Yönetici Gündemi | `CustomerInteractionReadService.cs:288-308` sınırsız `ToListAsync` | **38** | 🔴 Zayıf | 500k'da tam tablo + 6 kez bellek taraması |
| Genel (500k ölçek) | 77 `DateTime.Now`; legacy timestamp switch | **45** | 🔴 Zayıf | Sessiz saat dilimi bozulması |
| Kapanış / Yaşam döngüsü | `App.xaml.cs:1180-1182` CTS erken dispose | **35** | 🔴 Zayıf | "exe kilitli kaldı" sınıfı hata |

**Genel puan: 57/100** — mimari katmanlar (Application/Infrastructure/Shared, `AsNoTracking`+DTO, RBAC permission katmanı, EventAggregator zayıf referans) sağlam; **ölçek, kapanış ve kırık bağlama** zayıf.

### 1.4 Yönetici özeti (5 hüküm)

1. **En büyük risk çökme değil, sessiz yanlış.** İletişim sayaçları 500 kayıtta doyuyor (`VM:1302-1313`), iş emri listesi 50'de tavanlanıyor (`ServiceJobReadService.cs:108`). Kullanıcı "az kayıt var" sanıyor; sistem hata vermiyor.
2. **Kapanış yolu yarım.** `async void OnExit` (`App.xaml.cs:1150`) WPF tarafından beklenmiyor; yedek (`:1232`), `_host.StopAsync()` (`:1248`), gömülü PostgreSQL durdurma (`:1254`) proses kapanırken kesilebilir. `_appCts.Dispose()` (`:1182`) ise StopAsync'ten **önce** çalışıyor.
3. **Kırık bağlama kapıdan kaçıyor.** `WorkOrderWorkspaceView` canlı sekmede 5 komutu `AncestorType=Window` yüzünden kaybediyor; G11 bunu görmüyor çünkü yalnız `Command=` metnini ve View'un kendi VM'ini denetliyor, gerçek görsel ağacı çözmüyor.
4. **Tema tarafı gerçekten iyi.** G01/G02/G04 = 0; 3 tema anahtar paritesi tam. Buraya dokunmak gereksiz risk. Sorun tema değil, **emoji glifleri** ve 1366×768 geometrisi.
5. **Bazı modüller referans kalitesinde.** Dashboard SQL'de sayıyor, teklif okuma `AsNoTracking`+DTO projeksiyonu yapıyor, EventAggregator zayıf referansla sızıntısız. Bu desenler diğer modüllere kopyalanmalı — yeniden yazım değil, **yerinde evrim**.

---

## 2. P0 — Kritik Hatalar, Kırık Özellikler & Süreç Kilitleri

| # | Dosya:Satır | Modül | Hata | Kesin kök neden | Çözüm |
|---|---|---|---|---|---|
| P0-1 | `KamatekCRM\App.xaml.cs:1150` (+ `:1180-1182`, `:1232`, `:1248-1254`) | Kabuk / kapanış | Kapanışta yedek ve PostgreSQL durdurma yarıda kalabilir; `KamatekCrm.exe` asılı kalır | `async void OnExit` WPF tarafından await edilmez; `_appCts.Dispose()` `_host.StopAsync()`'ten önce | Kapanışı `MainWindow.OnClosing`'e taşı: `e.Cancel=true` → `await ((App)Application.Current).ShutdownAsync()` → `Application.Current.Shutdown()`. `OnExit` yalnız `Log.CloseAndFlush()` yapsın. `_appCts.Dispose()`'u StopAsync sonrasına al. |
| P0-2 | `WorkOrderWorkspaceView.xaml:276,280,392,443,477` | İş Emirleri | Canlı sekmede 5 buton ölü: alt görev ekle/kaldır, keşif kiti uygula, malzeme kaldır, foto kaldır | Beş satır da `DataContext.X, AncestorType=Window`; `WorkspaceTabLauncher.cs:21` bu View'ı **sekme** olarak açıyor → `Window` = `MainWindow`, DataContext yanlış | Beş satırı `AncestorType=UserControl` yap (View kendi UserControl'ü, DataContext = iş emri VM'i). `WorkOrderWorkspaceWindow` içinde de doğru. |
| P0-3 | `KamatekCRM\ViewModels\ServiceJobViewModel.cs:2454-2455`; `ServiceJobViewModel.Phase17.cs:204`; `KamatekCrm.Infrastructure\Services\ServiceJobReadService.cs:108` | İş Emirleri | Sayfalama ölü: 51. ve sonraki iş emrine ulaşılamaz | İstemci `Take:50` gönderiyor, sunucu `Take(Math.Clamp(request.Take,1,500))` ile 50 döndürüyor; `Skip` yok, toplam sayı yok. İstemci 50 kaydı tekrar sayfalıyor | `ServiceJobSearchRequest`'e `Skip` ekle (`KamatekCrm.Application\DTOs\ServiceJobs\ServiceJobReadDtos.cs:7-13`), sunucuda `Skip(request.Skip).Take(request.PageSize)` + `CountAsync`; istemci sayfa değişiminde yeniden çağırsın. |
| P0-4 | `KamatekCRM\ViewModels\CustomerInteractionsViewModel.cs:1302` (+ `:1310-1313`) | İletişim & Talep | Klasör sayaçları 500'de doyuyor → **yanlış sayı** | `FilterAsync(new { PageNumber=1, PageSize=500 })`, `CountAll = items.Count` ve tüm sayaçlar bu 500'lük dilimden | Sayaçlar için ayrı SQL aggregate: `CountAsync`/`GroupBy` projeksiyonu; liste için ayrı sayfalı çağrı. Sayaç sorgusu tek round-trip olsun. |
| P0-5 | `KamatekCRM\MainWindow.xaml:11` | Kabuk / ergonomi | 1366×768'de pencere ekrana sığmıyor (alt kırpılıyor) | `Height="780"` > 768; görev çubuğu ile kullanılabilir yükseklik ≈728 | `Height="720"` + code-behind'da `MaxHeight = SystemParameters.WorkArea.Height;` |
| P0-6 | `KamatekCRM\Views\WorkOrderWorkspaceWindow.xaml.cs` (tam dosya) | İş Emirleri | Satır içi düzenlemeler kapatınca kayboluyor | Dosyada `Closing` / `ConfirmClose` / `IsDirty` / `e.Cancel` **yok** (0 eşleşme). Aynı çözüm `ProjectQuoteEditorWindow.xaml.cs:22,39` ve `NewServiceJobWindow.xaml.cs:69-99`'da **zaten var** | `ProjectQuoteEditorWindow.xaml.cs:22,39` desenini uyarla: `Closing` → kirli ise onay; VM'de `IsDirty` bayrağı (düzenleme komutlarında `true`, kayıtta `false`). |

### 2.1 G11 neden bunları görmedi?

| Körlük | Kanıt | Sonuç |
|---|---|---|
| Yalnız `Command=` metni | `scripts\kamatek-guard.ps1:295` | `AncestorType` yanlış olsa da metin "temiz" görünür |
| `DataContext.` çözümü View'un VM'ine sabit | `:330-352` | Gerçek DataContext bir servis (`NavigationService`) ise yanlış negatif |
| `Text`/`ItemsSource`/`SelectedValue` yolları denetlenmiyor | aynı blok | `DisplayName`/`Label` sınıfı hatalar kapıdan geçer |
| `Guard:ignore` sayımı raporlanmıyor | `:25-27` | Kaçış kapısı denetimsiz |

---

## 3. P1 — Veritabanı, 500k Ölçek, Bellek Sızıntısı & Senkronizasyon

| # | Dosya:Satır | Risk | Etki | Çözüm |
|---|---|---|---|---|
| P1-1 | `App.xaml.cs:201` + 77 `DateTime.Now` (ör. `AttachmentService.cs:70,119`; `InventoryDomainService.cs:784`) | `EnableLegacyTimestampBehavior=true` Npgsql korumasını kapatıyor; `timestamp with time zone` kolonlarına `Kind=Unspecified` yazılıyor | Yaz saati/sunucu TZ kayması; sıralama ve SLA yanlış; hata sessiz | Önce yazma noktalarını `DateTime.UtcNow`'a çevir (kalıcılık + karşılaştırma), sonra `:201` satırını kaldır. UI gösterimi `ToLocalTime()`'da kalsın. |
| P1-2 | `KamatekCrm.Infrastructure\Services\CustomerInteractionReadService.cs:288-308` | `GetManagerAgendaAsync` iki sınırsız `ToListAsync` (etkileşim + açık iş emri) | 500k'da tam tablo okuma; UI donması/OOM | Sunucuda filtreli `Count`/`GroupBy` aggregate; liste için sayfalama (`Skip/Take`) veya tarih penceresi zorunlu |
| P1-3 | `KamatekCRM\ViewModels\ManagerAgendaViewModel.cs:384-435` | `_allAgendaItems` üzerinde 6 ayrı `.Count()` (gün şeridi + metrikler) | Her yenilemede O(6n) bellek taraması | Metrikleri SQL'den tek projeksiyonla al; gün şeridi için `GroupBy(FollowUpDate.Date)` |
| P1-4 | `KamatekCrm.Infrastructure\Services\ProjectQuoteReadService.cs:132-146`; `QuoteListViewModel.cs:306-315,236-244` | Teklif listesi **tamamı** yükleniyor, sayfalama bellekte | 500k teklifte bellek şişmesi + yavaş açılış | `GetListAsync(page,pageSize,filter)` + `CountAsync`; `RebuildPaged` içindeki `Quotes.Where(...).ToList()` kaldırılır |
| P1-5 | `KamatekCrm.Infrastructure\Services\ServiceJobReadService.cs:106-108` | `Skip` yok, toplam yok (P0-3 ile aynı kök) | Sayfa 2+ görülemez | `Skip` + `CountAsync`; keyset (`CreatedDate,Id`) tercih |
| P1-6 | `KamatekCrm.Infrastructure\Services\Domain\InventoryDomainService.cs:703-707` | Offset sayfalama (`Skip/Take`) | Derin sayfada PostgreSQL artan maliyet | Keyset: `WHERE (Date,Id) < (@lastDate,@lastId) ORDER BY Date DESC, Id DESC LIMIT n` |
| P1-7 | `KamatekCRM\Services\PdfService.cs:50-66`; `EmailService.cs:138-157`; `SmsService.cs:110,171` | Fire-and-forget + hata yalnız `Debug.WriteLine`/`Log.Debug` | Release'te denetim izi sessizce kaybolur; iptal edilemez | `IHostedService` kuyruğu veya `Channel<T>`; hata `Log.Warning` + kullanıcıya toast; kapanışta drain |
| P1-8 | `WorkOrderWorkspaceWindow.xaml.cs:39-50` var; `ServiceJobViewModel`, `RepairListViewModel`, `StockCountViewModel`, `CustomersViewModel`, `QuoteListViewModel` **abone değil** | Modüller arası canlı senkron kopuk | İletişim'de değişen kayıt iş emri/teklif/stok ekranında bayat kalır | Her VM'de `EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>` (zayıf referans, sızıntı yok) + `Scope` filtresi |
| P1-9 | `AddProductWindow.xaml` 30,8 KB ↔ `AddProductView.xaml` 30,6 KB; `CustomerAdd` 18,3↔18,1 KB; `WorkOrderWorkspace` 67,9↔67,7 KB | Çift XAML kopyaları | Bakımda sürüklenme; bir kopya sessizce eskiyor | Window sarmalayıcıları yalnız kabuk olsun; içerik tek View'da. Kopya gövdeleri sil. |
| P1-10 | `KamatekCRM\Resources\Styles\GlobalControls.xaml` (89,6 KB) | Tek dev stil dosyası | Tema değişikliğinde regresyon alanı geniş | `DesignSystem\` altına konu bazlı böl; anahtar adları korunur (G04 yeşil kalır) |
| P1-11 | 40 `ShowDialog` (G08) — ör. `DashboardViewModel.cs:385`, `CustomerInteractionsViewModel.cs:2449` | VM'den modal çağrı | Ana pencere kilitlenir; owner'sız pencere arka planda kalabilir | `IWpfDialogService.ShowDialogAsync` (owner zorunlu); VM'den `Window` tipi geçmesin |
| P1-12 | `KamatekCrm_pqkiw3ki_wpftmp.csproj`, `KamatekCrm_ymzwbk0m_wpftmp.csproj` (depo kökü); tek 1.039 B log, rotasyon yok | Depo/teşhis hijyeni | Yanlış proje seçimi; bayat log yanlış yönlendiriyor (bkz. 1.2) | `*.csproj` temp dosyalarını sil + `.gitignore`; Serilog `rollingInterval: Day` + 7 gün saklama |

**Olumlu not (sızıntı değil):** `EventAggregator` `WeakSubscription` kullanıyor (`Services\EventAggregator.cs:27-41`) ve ölü referansları `Publish` sırasında temizliyor. Abonelik iptali unutulsa bile VM'ler GC'ye engel değil. [VERIFIED]

---

## 4. P2 — 3-Tema, Koyu Tema, `1366×768` Ergonomi & Kurumsal Dil

| # | Dosya:Satır | Kusur | Çözüm |
|---|---|---|---|
| P2-1 | `MainWindow.xaml:11` | `Height="780"` — 768 px ekranda alt kırpılır | 720 + `SystemParameters.WorkArea.Height` sınırı (P0-5) |
| P2-2 | `WorkOrderWorkspaceWindow.xaml:11` `MinWidth="1120"`; `ProjectQuoteEditorWindow.xaml:10` `MinWidth="1024"` | %125 DPI'da mantıksal genişlik ≈1093 px → 1120 min ekran dışına taşar | `MinWidth` ≤ 960; içerik `ScrollViewer` + yıldızlı kolon ile daralsın |
| P2-3 | `DetachedModuleWindow.xaml:6` 1280; `DirectSalesWindow.xaml:9` 1160; `DiscoveryEditorWindow.xaml:11` 1060; `FaultTicketWindow.xaml:10` 1080 | Sabit genişlikler 1366×768 + %125'te taşma | `Width` yerine `MaxWidth` + `SizeToContent`; açılışta `WorkArea` ile clamp |
| P2-4 | `RepairListView.xaml:40,51,56,71,91,100,138,278,303,325,352,360` (35 emoji); `DirectSalesWindow` 22; `StockCountView` 20; `FinanceView` 16 | Ham emoji/dingbat → fonta bağlı tofu, tema rengini almaz | Emojiyi metinden çıkar; ikon gerekiyorsa mevcut `ui:SymbolIcon`/vektör `Path`. Aynı tarama `SettingsView`, `RoutePlanningView`, `InstallationEditorWindow`, `QuickAssetAddWindow`, `FieldJobListView` için de geçerli. |
| P2-5 | `DashboardViewModel.cs:540` `GetCategoryIcon(...)` | Emoji **kodda** üretilip DTO'ya yazılıyor | Kategorileri `JobCategory` enum'u + ikon anahtarı olarak taşı; görsel eşlemeyi XAML'de yap |
| P2-6 | 263 `DataGridTextColumn` ↔ 110 `NumeralAlignment="Tabular"` | Sayısal kolonların çoğunda hizalama yok → titreyen rakamlar | Sayısal/tarih kolonlarına `Typography.NumeralAlignment="Tabular"`; `QuoteListView.xaml:243` doğru örnek |
| P2-7 | `MainWindow.xaml:10` `Title="Kamatek CRM - Workspace Shell"`; `AnalyticsView.xaml:172` `"En İyi Teknisyenler (Top 5)"`; `AnalyticsView.xaml:70` `"Rapor İndir (PDF)"` | İngilizce sızıntı / gereksiz parantez | `"Kamatek CRM"`, `"En İyi Teknisyenler (İlk 5)"`, `"Rapor İndir (PDF)"` → `"PDF Rapor İndir"` |
| P2-8 | 3 tema dosyası | **Kusur yok**: G01/G02/G04 = 0; anahtar paritesi tam | Dokunma. Yeni anahtar eklerken üçüne birden ekle. |
| P2-9 | `Resources\Styles\GlobalControls.xaml` 89,6 KB | Dev stil dosyası, tek noktada regresyon | Yalnız böl; anahtar adları ve `DynamicResource` çağrıları korunur |

**Tema yargısı:** Koyu tema "açık gri patlaması" riski bu denetimde **doğrulanmadı**; sabit hex ve `StaticResource` fırça kullanımı sıfır. Varsa kalan risk, emoji gliflerinin (P2-4) ve `GlobalControls` içindeki gölge/opaklık sabitlerinin tema fırçası yerine sabit değer kullanmasıdır — bunun için G10 benzeri bir kapı gerekir.

---

## 5. P3 — Modül Bazlı Eksik Yetenekler & Yüksek Kaldıraçlı Fırsatlar

> Hepsi **yerinde evrim**: mevcut düzen korunur, yeni ekran yazılmaz, var olan veri/komut görünür kılınır.

### 5.1 İş Emirleri & Yeni İş Emri
1. **Stok rezervasyon durumu görünmüyor.** `ServiceJob.IsStockReserved` (`Shared\Models\ServiceJob.cs:49`) ve `IsStockDeducted` (`:50`) var ama XAML'de **0 bağlama**. → `ServiceJobsView` satırına "Rezerve" rozeti + `WorkOrderWorkspace` başlığında "rezervasyonu çöz" komutu. [VERIFIED alan var, bağlama yok]
2. **Gerçek sayfalama** (P0-3) + "Toplam N iş emri" göstergesi; mevcut `PageRangeDisplay` (`Phase17.cs:240-249`) doğru çalışsın.
3. **SLA geri sayımı renk kodu.** `SlaDeadline` birçok view'da bağlı (`ServiceJobsView.xaml:561`); kalan süreye göre `StatusSuccessFg/Warning/Danger` eşlemesi tek converter ile.

### 5.2 Proje & Fiyat Teklifi
1. **Revizyon karşılaştırma yalnız iş emri teklifinde.** `QuotationRevisionDiffRow` + `RevisionDiffs` (`WorkOrderQuotationViewModel.cs:120-186`) ve XAML bağlaması (`WorkOrderQuotationView.xaml:342-346`) hazır; `ProjectQuoteEditor`'a taşınmamış. → Aynı kaydı `ProjectQuoteEditorViewModel`'a kopyala, 3 kolonlu editörün sağ panelinde göster.
2. **Kâr marjı eşiği uyarısı.** `TotalProfit` ve `CanViewProfitMargins` var (`QuoteListViewModel.cs:169-176`, `QuoteListView.xaml:236-247`); eşik altı satırı sarıya boyayan `DataTrigger` ekle.
3. **Sayfalı okuma** (P1-4) — 500k teklifte açılış süresi.

### 5.3 Müşteriler & Cari
1. **Yaşlandırma kovaları.** `FinancialTransactionPolicy.CalculateCustomerBalance` ve vade hesabı zaten kullanılıyor (`DirectSalesViewModel.cs:874-883`). → Cari ekranında 0-30 / 31-60 / 61-90 / 90+ kovaları; ekstre PDF'i (`CustomerDetailView.xaml:175`) korunur.
2. **Canlı senkron** (P1-8): iletişim/iş emri/teklif değişince cari ekranı tazelensin.
3. **Mükerrer müşteri uyarısı** — mevcut `SearchAsync` (`CustomerAppService.cs:61`) ile kayıt öncesi telefon/isim kontrolü.

### 5.4 Stok / Ürün / Tedarikçi
1. **Kritik stok → satın alma taslağı.** Dashboard kritik stoğu zaten SQL'de sayıyor (`DashboardViewModel.cs:493-516`); `PurchasingCommandService` var. → "Kritikleri taslağa aktar" tek komut.
2. **Son kullanma takibi.** `InventoryDomainService.cs:784` `ExpiresAt` filtresi var; lot bazlı "yakında bitecek" listesi UI'da yok. → Stok raporlarına sekme.
3. **Derin sayfalar için keyset** (P1-6).

### 5.5 Tamir / Servis / PDF
1. **Garanti takibi yok.** `Shared`/`Application` içinde yalnız `CompanyBrandProfile.WarrantyTermsText` (`CompanyBrandProfile.cs:85`) var; iş emri bazlı `WarrantyEndDate` yok. → `ServiceJob`'a alan + `RepairListView` rozeti + PDF'e garanti bloğu.
2. **Servis zaman çizelgesi.** `Components\KmTimeline.cs:49-57` hazır; `RepairListView`'a "geçmiş" çekmecesi.
3. **Emoji → ikon** (P2-4/P2-5) ve PDF üretiminin kuyruğa alınması (P1-7).

### 5.6 İletişim & Talep Merkezi
1. **140,8 KB view'ı böl** (liste / detay / zaman çizelgesi) — yetenek kaybı yok, yalnız dosya ayrıştırma.
2. **Sayaçları SQL'den al** (P0-4) — doğruluk + hız.
3. **Toplu işlemler** (ata, kapat, ertele) mevcut komutlardan yeniden kullanılarak.

### 5.7 Yönetici Gündemi
1. **Sunucu tarafı aggregate** (P1-2/P1-3).
2. **Kayıtlı görünümler** ("benim gündemim", "geciken kararlar") — mevcut `GetRoleAndUserScopedItems` (`:392-410`) filtresinin kaydı.
3. **Karar yaşı** göstergesi: `BallInCourt=Manager` kayıtlarında bekletme süresi.

### 5.8 Kontrol Paneli
1. **Grafik toplamlarını SQL'e indir** (`:612-641` sonrası bellekte `Sum/Count`).
2. **Drill-down tutarlılığı**: karttan gelen liste, kart sayısıyla aynı filtreyi kullansın (şu an `Take(10)` önizleme + ayrı `CountAsync` — doğru, korunmalı).

---

## 6. Asıl Ajan İçin Cerrahi Uygulama Paketleri

> Her paket tek turda uygulanabilir. `dotnet build/test/run` **yok**; doğrulama `kamatek-guard.ps1` + hedefli `Select-String`. Paketler bağımsızdır; sıra önerisi 1 → 2 → 3 → 4 → 5 → 6.

### Paket 1 — Kapanış Kilidi & Yaşam Döngüsü (P0-1)

```yaml
package: 1-kapanis-kilidi
goal: Kapanista yedek + PostgreSQL durdurma tamamlansin; exe asili kalmasin
steps:
  - file: KamatekCRM/App.xaml.cs
    line: 1150
    do: "OnExit govdesini yeni 'public async Task ShutdownAsync()' metoduna tasi (imza: protected override void OnExit -> yalniz Log.CloseAndFlush + base.OnExit)"
  - file: KamatekCRM/App.xaml.cs
    line: 1180
    do: "_appCts.Cancel() kalsin; _appCts.Dispose() satirini 1250'ye (_host.Dispose sonrasi) tasi"
  - file: KamatekCRM/App.xaml.cs
    line: 1232
    do: "backupService.BackupDatabase() cagrisini Task.Run(...).Wait(TimeSpan.FromSeconds(15)) ile sinirla; donus degeri false ise Log.Warning"
  - file: KamatekCRM/App.xaml.cs
    line: 1248
    do: "await _host.StopAsync(TimeSpan.FromSeconds(8)); sonra _host.Dispose()"
  - file: KamatekCRM/MainWindow.xaml.cs
    line: 33
    do: "ctor sonuna: Closing += async (s,e) => { if (_shutdownReady) return; e.Cancel = true; try { await ((App)Application.Current).ShutdownAsync(); } finally { _shutdownReady = true; Application.Current.Shutdown(); } }; private bool _shutdownReady;"
  - file: KamatekCRM/App.xaml
    line: 9
    do: "ShutdownMode='OnExplicitShutdown' yap (MainWindow kapanisi artik Shutdown() cagiriyor)"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "Elle: kapat -> 8 sn icinde KamatekCrm.exe prosesi yok; log '=== KamatekCRM Desktop Stopped ===' iceriyor"
```

### Paket 2 — Kırık Bağlama & Kaybolan Veri (P0-2, P0-5, P0-6)

```yaml
package: 2-binding-veri-kaybi
goal: Canli sekmede 5 is emri komutu calissin; kapatinca veri kaybolmasin; 1366x768 sigsin
steps:
  - file: KamatekCRM/Views/WorkOrderWorkspaceView.xaml
    line: 276
    do: "AncestorType=Window -> AncestorType=UserControl (ayni degisiklik :280, :392, :443, :477)"
  - file: KamatekCRM/ViewModels/WorkOrderWorkspaceViewModel.cs
    line: 161
    do: "ctor'a 'private bool _isDirty; public bool IsDirty { get => _isDirty; set => SetProperty(ref _isDirty, value); }' ekle; duzenleme komutlarinda true, kaydet basarisinda false"
  - file: KamatekCRM/Views/WorkOrderWorkspaceWindow.xaml.cs
    line: 32
    do: "Closing += OnClosingGuard; ProjectQuoteEditorWindow.xaml.cs:22,39 desenini uyarla (e.Cancel + onay)"
  - file: KamatekCRM/MainWindow.xaml
    line: 11
    do: "Height='780' -> Height='720'"
  - file: KamatekCRM/MainWindow.xaml.cs
    line: 33
    do: "ctor'a MaxHeight = SystemParameters.WorkArea.Height; ekle"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "Is Emri sekmesi + WorkOrderWorkspaceWindow: alt gorev ekle/kaldir, malzeme/foto kaldir calisir"
  - "Dogrulama (kod degisikligi yok): Yeni Is Emri sekmesi -> kontrol listesi sil; log'da YENI BindingExpression hatasi YOK"
```

### Paket 3 — 500k Ölçek: Gerçek Sayfalama & Sayaç Doğruluğu (P0-3, P0-4, P1-2, P1-3, P1-4, P1-6)

```yaml
package: 3-olcek-sayfalama
goal: Liste ve sayaçlar 500k kayitta dogru ve hizli; bellekte tam tablo yok
steps:
  - file: KamatekCrm.Application/DTOs/ServiceJobs/ServiceJobReadDtos.cs
    line: 7
    do: "record'a 'int Skip = 0' ekle; Take varsayilani 50 kalsin"
  - file: KamatekCrm.Infrastructure/Services/ServiceJobReadService.cs
    line: 106
    do: ".Skip(request.Skip).Take(Math.Clamp(request.Take,1,500)) + ayri 'await query.CountAsync(ct)' ile toplam don (Result tipine Total ekle veya yeni SearchPagedAsync)"
  - file: KamatekCRM/ViewModels/ServiceJobViewModel.cs
    line: 2454
    do: "SearchAsync cagrisina Skip=(CurrentPage-1)*DefaultPageSize ekle; sayfa degisiminde LoadServiceJobs() cagir; RebuildPagedServiceJobs icindeki Skip/Take kaldir"
  - file: KamatekCrm.Application/Interfaces/IProjectQuoteReadService.cs
    line: 10
    do: "GetListAsync(int page,int pageSize) imzasi; TotalCount don"
  - file: KamatekCrm.Infrastructure/Services/ProjectQuoteReadService.cs
    line: 140
    do: "OrderByDescending(CreatedDate).Skip((page-1)*pageSize).Take(pageSize); toplam icin CountAsync"
  - file: KamatekCRM/ViewModels/QuoteListViewModel.cs
    line: 306
    do: "GetListAsync(CurrentPage,PageSize); Quotes'a yalniz o sayfa; :236-244 RebuildPaged kaldir; sayfa komutlari yeniden yuklesin"
  - file: KamatekCRM/ViewModels/CustomerInteractionsViewModel.cs
    line: 1302
    do: "PageSize=500 sayac sorgusunu sil; yeni 'GetSmartFolderCountsAsync()' SQL Count/GroupBy projeksiyonu kullan; CountAll ve 6 sayaci oradan besle"
  - file: KamatekCrm.Infrastructure/Services/CustomerInteractionReadService.cs
    line: 280
    do: "GetManagerAgendaAsync'i tarih penceresi (son 90 gun + gelecek) ile sinirla; ayri 'GetManagerAgendaMetricsAsync' ile 6 CountAsync"
  - file: KamatekCRM/ViewModels/ManagerAgendaViewModel.cs
    line: 378
    do: "UpdateDayStripCounts + UpdateMetrics'i SQL metriklerinden besle; _allAgendaItems uzerinde Count() dongusu kalmasin"
  - file: KamatekCrm.Infrastructure/Services/Domain/InventoryDomainService.cs
    line: 703
    do: "Skip/Take yerine keyset: .Where(t => t.Date < lastDate || (t.Date == lastDate && t.Id < lastId)).OrderByDescending(t => t.Date).ThenByDescending(t => t.Id).Take(pageSize)"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "SELECT count(*) FROM \"ServiceJobs\"; >50 iken liste 2. sayfaya geciyor"
  - "Iletisim klasor sayilari 500'den buyukken toplamla tutarli"
```

### Paket 4 — UTC / timestamptz Disiplini (P1-1)

```yaml
package: 4-utc-timestamp
goal: timestamptz kolonlarina yalniz UtcNow yazilsin; legacy switch kaldirilabilsin
steps:
  - file: KamatekCRM/Services/AttachmentService.cs
    line: 70
    do: "UploadDate = DateTime.Now -> DateTime.UtcNow (ayni dosya :119)"
  - file: KamatekCrm.Infrastructure/Services/Domain/InventoryDomainService.cs
    line: 784
    do: "r.ExpiresAt > DateTime.Now -> DateTime.UtcNow"
  - file: KamatekCRM/Components/KmTimeline.cs
    line: 49
    do: "Timestamp = DateTime.UtcNow; :57 farki UtcNow ile hesapla; gosterimde ToLocalTime()"
  - file: KamatekCRM
    line: 0
    do: "Kalan DateTime.Now taramasi: powershell -c \"Select-String -Path 'KamatekCRM\\**\\*.cs' -Pattern 'DateTime.Now'\" ; yalniz kalicilik/karsilastirma satirlarini UtcNow yap, UI formatlama satirlarini degistirme"
  - file: KamatekCRM/App.xaml.cs
    line: 201
    do: "SON ADIM: AppContext.SetSwitch(\"Npgsql.EnableLegacyTimestampBehavior\", true); satirini sil (ancak tum yazma noktalari UtcNow olduktan sonra)"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "Uygulamada kayit olustur; SELECT \"UploadDate\" FROM \"Attachments\" ORDER BY \"Id\" DESC LIMIT 1; deger UTC olmali"
  - "Yeni Serilog 'Cannot write DateTime with Kind=Unspecified' hatasi YOK"
```

### Paket 5 — 1366×768 Geometri, Emoji & Dil (P2-1..P2-7)

```yaml
package: 5-ergonomi-dil
goal: 1366x768 + %125 DPI'da tasma yok; emoji glifi yok; kurumsal Turkce
steps:
  - file: KamatekCRM/Views/WorkOrderWorkspaceWindow.xaml
    line: 11
    do: "MinWidth='1120' -> '960'"
  - file: KamatekCRM/Views/ProjectQuoteEditorWindow.xaml
    line: 10
    do: "MinWidth='1024' -> '960'"
  - file: KamatekCRM/Views/DetachedModuleWindow.xaml
    line: 6
    do: "Width='1280' -> MaxWidth='1280' + WindowStartupLocation=CenterScreen"
  - file: KamatekCRM/Views/DirectSalesWindow.xaml
    line: 9
    do: "Width='1160' -> MaxWidth='1160' (ayni desen DiscoveryEditorWindow:11, FaultTicketWindow:10)"
  - file: KamatekCRM/Views/RepairListView.xaml
    line: 40
    do: "Emoji karakterlerini metinden cikar (:51,56,71,91,100,138,278,303,325,352,360); ikon gerekliyse mevcut ui:SymbolIcon kullan"
  - file: KamatekCRM/ViewModels/DashboardViewModel.cs
    line: 540
    do: "GetCategoryIcon cagrisini kaldir; Category = GetCategoryName(...) birak"
  - file: KamatekCRM/MainWindow.xaml
    line: 10
    do: "Title='Kamatek CRM - Workspace Shell' -> 'Kamatek CRM'"
  - file: KamatekCRM/Views/AnalyticsView.xaml
    line: 172
    do: "'(Top 5)' -> '(Ilk 5)'; :70 'Rapor Indir (PDF)' -> 'PDF Rapor Indir'"
  - file: KamatekCRM/Views
    line: 0
    do: "Sayisal DataGridTextColumn'lara Typography.NumeralAlignment='Tabular' ekle; referans QuoteListView.xaml:243"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "1366x768 + %125: MainWindow, WorkOrderWorkspace, ProjectQuoteEditor tam gorunur; yatay kaydirma yok"
  - "powershell -c \"Select-String -Path 'KamatekCRM\\Views\\*.xaml' -Pattern '[\\uD83C-\\uDBFF]'\"  # 0"
```

### Paket 6 — Canlı Senkron & Yüksek Getirili Eksikler (P1-8, P3)

```yaml
package: 6-senkron-ozellik
goal: Moduller arasi bayat ekran kalmasin; hazir veri UI'ya cikarilsin
steps:
  - file: KamatekCRM/ViewModels/ServiceJobViewModel.cs
    line: 1095
    do: "InitializeAsync sonuna EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(e => { if (e.Scope is \"ServiceJob\" or \"Quote\" or \"CustomerLedger\") Application.Current?.Dispatcher.InvokeAsync(LoadServiceJobs); }); ekle"
  - file: KamatekCRM/ViewModels/RepairListViewModel.cs
    line: 1
    do: "Ayni abonelik deseni; Scope is \"ServiceJob\" -> RefreshAsync"
  - file: KamatekCRM/ViewModels/StockCountViewModel.cs
    line: 1
    do: "Scope is \"Stock\" -> yeniden yukle"
  - file: KamatekCRM/Views/ServiceJobsView.xaml
    line: 561
    do: "SLA rozetinin yanina IsStockReserved/IsStockDeducted bagli 'Rezerve' rozeti ekle (alanlar Shared/Models/ServiceJob.cs'te var)"
  - file: KamatekCRM/Views/QuoteListView.xaml
    line: 237
    do: "Net Kar hucre stiline DataTrigger: TotalProfit < 0 -> Foreground StatusDangerFg; < esik -> StatusWarningFg"
  - file: KamatekCRM/ViewModels/ProjectQuoteEditorViewModel.cs
    line: 334
    do: "WorkOrderQuotationViewModel.cs:120-186 QuotationRevisionDiffRow + RevisionDiffs + HasRevisionDiff blokunu kopyala; yukleme sonunda diff hesapla"
  - file: KamatekCRM/Views/ProjectQuoteEditorView.xaml
    line: 505
    do: "Sag panele WorkOrderQuotationView.xaml:342-346 deseniyle revizyon diff listesi ekle (mevcut 3 kolonlu duzen korunur)"
  - file: KamatekCRM/Views/CustomerDetailView.xaml
    line: 175
    do: "Ekstre butonunun yanina 0-30/31-60/61-90/90+ yaslandirma seridi; FinancialTransactionPolicy.CalculateCustomerBalance kullan"
verify:
  - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1  # exit 0"
  - "Iletisim'de musteri adi degistir -> Is Emri + Teklif sekmesi kendiliginden tazelenir"
  - "Rezerve is emrinde rozet gorunur; negatif karli teklif satiri kirmizi"
```

---

## Ek A — 7 Eksen Kapsama Matrisi

| Eksen | Durum | Ana kanıt |
|---|---|---|
| 1. Kırık özellik & sessiz WPF | ✅ Denetlendi | P0-2, P0-3, 3 runtime log, 30 `AncestorType` eşleşmesi |
| 2. DB / 500k / eşzamanlılık | ✅ Denetlendi | P0-3/4, P1-1..6, `timestamp with time zone` snapshot |
| 3. Yaşam döngüsü & senkron | ✅ Denetlendi | P0-1/6, P1-8, `ShutdownMode=OnMainWindowClose`, 40 `ShowDialog` |
| 4. 3-tema & 1366 ergonomi | ✅ Denetlendi | G01/G02/G04=0, P2-1..6, 3 tema KB paritesi |
| 5. Güvenlik / RBAC | ✅ Denetlendi | Permission katmanı (`ProjectQuoteReadService.cs:135`), UI guard 6 nokta, P1-7 denetim izi |
| 6. Eksik yetenek / ürün | ✅ Denetlendi | Bölüm 5 (9 modül), `IsStockReserved` 0 bağlama, garanti alanı yok |
| 7. Token-verimli paketler | ✅ Üretildi | Bölüm 6, 6 paket, her biri ≤700 token |

## Ek B — Ölçüm Yöntemi & Sınırlar

- Satır/karakter sayıları `Get-Content`/`Select-String` ile doğrudan dosyadan alındı; token tahmini **karakter/4** (±%15).
- `AppDbContextModelSnapshot.cs` incelendi: `UploadDate` → `timestamp with time zone` (satır 136). [VERIFIED]
- Statik kapı yalnız `kamatek-guard.ps1` çıktısıdır; **derleme yapılmadı**, bu yüzden derleme zamanı hataları bu raporun kapsamı dışındadır.
- Çalışma zamanı kanıtı tek log dosyasıdır (1.039 B); daha eski oturumların hataları kayıtlı değildir.
- `KamatekCRM.Tests` mevcut ancak proje kuralı gereği `dotnet test` çalıştırılmadı; testlerin gerçekten geçtiği **doğrulanmadı**.
- Modül puanları heuristiktir; itiraz edilebilir, ancak her puan aynı satırdaki kanıta bağlanmıştır.
- Emoji taraması Unicode aralıklarıyla yapıldı; konsol kod sayfası nedeniyle bazı satırlar `?` görünse de eşleşme sayıları güvenilirdir.
- Tüm `Dosya:Satır` referansları **çalışma ağacındaki güncel içeriğe** aittir. Denetim sırasında `git status` çok sayıda önceden var olan değişiklik/silme gösterdi (ör. `AGENTS.md`, `ServiceJobReadService.cs`, yeni `Phase17/Phase18` dosyaları). Bu rapor hiçbirini değiştirmedi; yalnız `docs/audits/proje-tam-denetim-raporu.md` eklendi. Uygulama paketlerini commit etmeden önce bu değişikliklerin size ait olduğunu doğrulayın.
