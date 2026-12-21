# KamatekCRM — Sınırları Aşan Öz-İnceleme, Radikal Fikir Üretimi & Ürün Vizyon Manifestosu

> **Mod:** `STRICT READ-ONLY` — 0 kaynak kod değişikliği, 0 DDL, 0 yeni NuGet, 0 `dotnet build/test/run`
> **Tarih:** 2026-12-21 · **HEAD:** `c41344c` · **Kapsam:** Gerçek disk taraması, `file:line [VERIFIED]` kanıtlı
> **Tez:** KamatekCRM bir "bakım bekleyen yerel CRM" değil. İçinde **çarpanlı bir BOM motoru**, **polimorfik cihaz şeması** ve **kurulu ama hiç çizim yapmamış bir grafik yığını** taşıyan uyuyan bir dev. Eksik olan yetenek değil, **bağlantı**.

---

## 1. Kod Tabanında Gizli Cevherler & Kullanılmayan Süper Güçler

### 1.1 ASIL CEVHER — `ScopeNode`: Çarpanlı, Özyinelemeli, Marjı Canlı BOM Ağacı

Bu repoda zaten **inşa edilmiş bir teklif motoru** var ve kimse farkında değil. `ScopeNode` sadece bir ağaç görseli değil:

| Yetenek | Kanıt | Neden kritik |
|---|---|---|
| **Bina topolojisi enum'u** | `KamatekCrm.Shared/Enums/StubsEnum.cs` → `NodeType { Root, Group, Item, Project, Block, Entrance, Floor, Flat, Garden, Parking, Zone, CommonArea }` | Kat/blok/daire/bahçe/otopark — **CCTV/alarm keşif şemasının tamamı** zaten modellenmiş |
| **Çarpan (`Multiplier`)** | `ProjectModels.cs:115-122` — "10 adet tip daire, veya 3 blok. Altındaki tüm kalem ve düğümlerin toplamını çarpar" | Tipik daire × 40 kuralı **kodda çalışıyor**; aynı daireye 6 kamera koy, 240 kamera otomatik |
| **Özyinelemeli toplam + canlı marj** | `ProjectModels.cs:131-137` (`RecursiveTotal`, `NodeCost`, `NodeProfit`, `NodeMarginDisplay`) | Her düğümde kâr yüzdesi; `RecalculateTreeTotals` (`:149`) ile ağaç kendini topluyor |
| **Ürün → satır dönüşümü** | `ProjectModels.cs:363` `ScopeNodeItem.FromProduct(Product p)` — maliyet/fiyat/işçilik otomatik | Katalogdan sürükle-bırak → satır. Sıfır yeniden iş |
| **JSONB kalıcılık** | `ServiceProject.ProjectScopeJson` (`ProjectModels.cs:25`), `TotalUnitCount` (`:33`) | Şema değişikliği **gerekmiyor** |
| **Non-destructive merge** | `ProjectScopeService.cs:82-89` "Önceden eklenmiş blok, kat, daire düğümleri ve içlerindeki malzemeler kesinlikle silinmez" | Kullanıcı 3 katı 5 kata çıkarınca emeği kaybolmuyor |
| **Ağaç → PDF** | `PdfService.cs:182` `GenerateProjectQuote(ServiceProject, List<ScopeNode>, string, bool hideLineUnitPrices)` | Kapsam ağacını **doğrudan** kurumsal PDF'e basan 39 üreticiden biri (`Generate*` = 39 adet) |
| **Hazır yapı üreticileri** | `StructureGeneratorService.cs:32` `GenerateApartment(floorCount, unitsPerFloor, entrance, garden, parking)`, `:83` `GenerateSite(blocks…)`, `:136` `GenerateCommercial` | Apartman/site/ticari iskeleti **tek satırda** kuruluyor |

> **Sonuç:** "Keşif → teklif" hattının veri modeli, matematiği ve PDF'i **%100 mevcut**. Eksik olan tek şey: bu ağaca **mekân** besleyen bir katman.

### 1.2 EN BÜYÜK BULGU — Kodun İçinde Bir Yalan: `"Geometri + %10 fire"`

Kablo asistanı zaten var. Ama "geometri" hesaplamıyor:

```
ProjectQuoteEditorViewModel.Phase18B.cs:265   switchCount = ceil(flats / 4.0)
ProjectQuoteEditorViewModel.Phase18B.cs:266   psuCount    = ceil(flats / 16.0)
ProjectQuoteEditorViewModel.Phase18B.cs:267   cableMeters = ceil((blocks*floors*14 + flats*18) * (1 + fire/100))
ProjectQuoteEditorViewModel.Phase18B.cs:300   FormulaHint = $"Geometri + %{InfraWastePercent} fire"
```

`14 m/kat`, `18 m/daire`, `4 daire/switch`, `16 daire/PSU` — **dört sihirli sabit**. Ve kullanıcıya gösterilen etiket **"Geometri"** diyor. `BlockCount = 1`, `FloorCount = 5` (`ProjectQuoteEditorViewModel.cs:152,159`) — yani **bütün bina üç tam sayıdan ibaret**.

Bir güvenlik/elektronik firmasının teklif kârı **kablo metresinde** ve **PoE bütçesinde** yaşar. Bugün bu sayı tahmin; yarın gerçek olabilir. **Bu raporun amiral gemisi buradan doğuyor.**

### 1.3 Kurulu Ama Uyuyan NuGet & Proje Güçleri

| Varlık | Konum `[VERIFIED]` | Gerçek kullanım | Uyuyan güç |
|---|---|---|---|
| **`Microsoft.Web.WebView2` 1.0.3595.46** | `KamatekCRM/KamatekCrm.csproj`; **tek host**: `Views/RoutePlanningView.xaml:514`, `:26 EnsureCoreWebView2Async`, `:32 AreHostObjectsAllowed = false` | 1 ekran, `NavigateToString` ile statik HTML | **`WebMessageReceived` = 0 hit** → tuval bugün **tek yönlü**. Çift yönlü köprü = tüm uygulamaya etkileşimli yüzey |
| **`SkiaSharp` 2.88.6** | `KamatekCrm.csproj`, `KamatekCrm.API.csproj` | Yalnızca `SKBitmap` (8) — logo/ürün görseli küçültme | **`SKCanvas` = 0 hit.** Kurulu bir çizim motoru hiç çizim yapmamış |
| **`LiveChartsCore.SkiaSharpView.WPF`** | `KamatekCrm.csproj` | 5 grafik, 19 referans | Etkileşimli/simülasyon grafiği (hover, brush, canlı eksen) |
| **`PdfPig` 0.1.13** | `KamatekCrm.csproj` | `InvoiceScannerService.cs:11`, `PdfInvoiceParserService.cs:11` — **elle** `OpenFileDialog` (`PurchasingViewModel.cs:426`) | **`FileSystemWatcher` = 0** → otomatik fatura avcısı için tüm ayrıştırma hazır |
| **`ClosedXML` 0.102.3** | `KamatekCrm.csproj` | 6 referans | Tedarikçi fiyat listesi delta analizi |
| **`ExcelDataReader.DataSet` 3.8.0** | `KamatekCrm.csproj` | **0 hit** | Eski `.xls` fiyat listelerini streaming okuma |
| **`gong-wpf-dragdrop` 4.0.0** | `ProjectQuoteEditorView.xaml:5`, `ProjectQuoteEditorViewModel.cs:9` | **Tek ekran** | Teknisyen atama panosu, tuval üzerine cihaz bırakma |
| **`QuestPDF` 2024.12.2** | `PdfService.cs` (39 `Generate*` üretici) | Olgun | **Şema/plan görseli gömen PDF** — PDF'e tuval karesi basma |
| **`Velopack` 1.2.0** | `Services/Update/VelopackUpdateService.cs` | Otomatik güncelleme | Sürüm sonrası otomatik duman testi |
| **`KamatekCrm.Web` (HTMX + PWA)** | `KamatekCrm.Web/Program.cs` (port 7000), **31 endpoint**, `wwwroot/sw.js:1-24` (Network-First + offline fallback) | Teknisyen/dashboard arayüzü, cookie auth | **`AllowAnonymous` = 2** → sıfır-login portal için iskelet hazır |
| **`NotificationHub` (SignalR)** | `KamatekCrm.API/Hubs/NotificationHub.cs:17`; `role:{role}` + `user:{userId}` grupları, 6 belgelenmiş event | Sunucu tarafı tam | **`HubConnection` = 0 hit** → **yayın var, abone yok.** Push altyapısı boşta çalışıyor |
| **`PostgresLanSyncService`** | `Services/LanSync/PostgresLanSyncService.cs:21`, kanal `kamatek_workstation_sync` (`:23`), `pg_notify` (`:154`), `LISTEN` (`:198`), 250 ms coalesce (`:115`) | PC'ler arası canlı tazeleme | Ek sunucu gerektirmeyen **olay omurgası**; kasa↔müşteri ekranı, canlı undo yayını |
| **`AppDbContext.CaptureAuditLogs()`** | `AppDbContext.cs:1111`; 13 kritik tip (`Product, Customer, ServiceJob, User, Transaction, CashTransaction, PosTransaction, SalesOrder, PurchaseOrder, PurchaseInvoice, StockTransaction, WorkOrderQuotation, InstallationOrder`), alan bazlı `Old`/`New` | Denetim izi | **Time-Travel / Explain-Why çekirdeği** — veri zaten yakalanıyor, kimse okumuyor |
| **Telafi doktrini (emsal!)** | `AppDbContext.cs:1119-1135` `ProtectCompletedReturns()`: *"Tamamlanmış iade kayıtları değiştirilemez… düzeltme için **telafi işlemi** oluşturulmalıdır"* | İade güvenliği | Geri alınabilirlik **zaten bir mimari ilke** — global undo bu doktrinin doğal uzantısı, yabancı değil |
| **`DebugAutomationBridge`** | `Diagnostics/DebugAutomationBridge.cs:27`, prefix `http://127.0.0.1:19876/`, `#if DEBUG`; handler'lar: `health`, `ui-tree`, `action`, `navigate`, `screenshot`, `diagnostics` (`:160-438`) | Sadece debug | **Uygulama içi RPC** — makro kaydedici/oynatıcı için hazır motor |
| **`QrCodeSvgRenderer` / `BarcodeSvgRenderer`** | `QrCodeSvgRenderer.cs:12`, `BarcodeSvgRenderer.cs:13` | Etiket/PDF | Saf C# QR → portal linki, raf etiketi, cihaz kimliği |
| **`ThermalReceiptPrintService`** | `ThermalReceiptPrintService.cs:17` | Fiş | Müşteri ekranı + fiş akışı |

### 1.4 Sıfır Kullanımlı / Uykuda Yetenekler

| Yetenek | Kanıt | Yorum |
|---|---|---|
| `SKCanvas` | **0 hit** | Çizim motoru hiç çizmedi |
| `WebMessageReceived` | **0 hit** | Tuval → C# geri kanalı yok |
| `HubConnection` | **0 hit** | SignalR abonesiz |
| `FileSystemWatcher` | **0 hit** | Klasör izleme yok |
| `SerialPort` | **0 hit** | Barkod/terazi/caller-ID donanımı yok |
| `AllScreens` | **0 hit** | *(Not: `WorkspaceTabEngine` ile sekmeyi 2. monitöre koparma **var** — `c79b4fe` "multi-monitor mode". Eksik olan **müşteriye dönük ekran**, çoklu monitör değil.)* |
| `ExcelDataReader` | **0 hit** | Kurulu, kullanılmıyor |
| `ProductBundleItem` | 4 dosya — **UI'da 0** (`InventoryIntelligenceService.cs` hesaplıyor, ekran yok) | Paket zekâsı var, kullanıcı göremiyor |
| `CustomerPaymentInstrument` | 4 dosya — **UI'da 0** (`CustomerLedgerService.cs`) | Çek/senet enstrümanı modellenmiş, ekranda yakalanmıyor |

> ⚠️ **Düzeltme notu:** `MaterialKit` **uykuda değil** — 10 dosyada (yönetici ekranı dâhil) aktif. Önceki varsayımı düzeltiyorum.

### 1.5 En Büyük 5 Bilişsel Sürtünme Noktası

| # | Sürtünme | Kanıt `[VERIFIED]` | İnsan ne yapıyor? |
|---|---|---|---|
| **1** | **"Geometri" yalanı** — kablo/PoE/NVR tahmini | `Phase18B.cs:265-267, 300` | Telefonda müşteriye *"kablo yetmezse"* riskini sırtlanıyor; teklif kârı fireyle eriyor |
| **2** | **Fatura PDF'i elle içeri alma** | `PurchasingViewModel.cs:426` + `FileSystemWatcher` 0 | Her faturada pencere değiştir, klasörde dosya ara, satır satır onayla |
| **3** | **Geri alma korkusu** | `UndoCommand` yalnız `ProjectQuoteEditorViewModel.cs:54` (`_undoStack`, JSON snapshot); 13 tipte audit **var** ama okunmuyor | Toplu fiyat güncellemesi / yanlış stok düşümü sonrası "eyvah" → DB/log karıştırma |
| **4** | **"Cihazım ne durumda?" telefon trafiği** | Portal token'ı **yok** (`PublicToken/PortalToken/ShareToken` = 0 hit); Web+`sw.js`+QR hazır | Personel işi bırakıp ekrandan bakıyor; günde 10-15 kez |
| **5** | **Kasa tek ekran, fare bağımlı** | `AllScreens` 0; `SerialPort` 0; barkod = keyboard-wedge | Fiyat/IBAN sözlü iletilir, QR gösterilemez, her satır tıklama |

### 1.6 Üç Çarpan Dikişi (1 küçük sıçrama → 5-10 süper güç)

1. **`ScopeNode` + Geometri Motoru köprüsü** — saf, test edilebilir bir `SiteGeometryEngine` (girdi: topoloji + cihaz konumları + `CameraSpecs`/`CableSpecs`; çıktı: metre, watt, kanal, TB). Tek sıçrama: **(a)** gerçek kablo metresi, **(b)** PoE bütçe doğrulaması, **(c)** NVR kanal+disk, **(d)** gerilim düşümü, **(e)** malzeme kiti otomatik patlatma, **(f)** çarpanlı BOM, **(g)** aynı PDF.
2. **`WebView2` çift yönlü köprü (`CanvasBridge`)** — `WebMessageReceived` açıldığında: **(a)** kapsam tuvali, **(b)** depo/raf haritası, **(c)** önce/sonra sürgüsü, **(d)** etkileşimli zaman çizelgesi. Hepsi **tek** host kontrolü.
3. **`CaptureAuditLogs` → `CompensatingCommand`** — `CorrelationId` + ters uygulama: **(a)** kapsamlı Ctrl+Z, **(b)** "Neden bu fiyat?" izlenebilirliği, **(c)** toplu işlem önizleme/rollback.

---

## 2. Altı Radikal Mercekte 23 Yeni Fikir

> **Wow** = işletme sahibi videosunu çekip rakibe yollar mı? (1-10) · **Acı** = haftalık kazanılan zaman/para (1-10) · **Kaldıraç** = mevcut repo varlığını yeniden kullanma (1-10) · **Risk** = bakım maliyeti.

### Mercek 1 — Görünmez / Sıfır-Tık

| ID | Fikir | Ne yapar | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **I1** | **DropFolder Fatura Avcısı** | `C:\Kamatek\Gelen` izlenir; düşen PDF/e-Arşiv `PdfInvoiceParserService` ile ayrıştırılır, güven skorlu **taslak** `PurchaseInvoice` kuyruğa girer. Tek tuş onay | 7 | 9 | 9 | Low |
| **I2** | **Pano Dedektifi** | Pano metnini tanır (seri no / telefon / IBAN / takip no) → tek eylem çipi | 7 | 7 | 7 | Med |
| **I3** | **Sessiz Tezgah** | `BurnInStartedAtUtc` (`ServiceJob.cs:310`) hedefi geçince onarım durumu **kendiliğinden** ilerler; `BenchLocation` (`:274`) ile tezgah doluluk görünümü | 6 | 6 | 8 | Low |
| **I4** | **Sabah Ön-Yazım Kartı** | Gece hosted service yarının ilk 3 eylemini tek `Space` onaylık karta derler | 8 | 7 | 7 | Med |

> ⚠️ I4, mevcut `BossDigest` ile **örtüşüyor** → KILL LIST'te eleniyor.

### Mercek 2 — Matematik, Simülasyon & Karar Zekâsı (0-LLM)

| ID | Fikir | Formül özü | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **M1** | **Geometri Motoru** | `L = Σ ortogonal güzergâh + Σ dikey iniş + fire`; `PoE = Σ cihaz watt`; `kanal = Σ kamera`; `TB = bitrate × kanal × gün × 86400 / 8` | **10** | **9** | **9** | Med |
| **M2** | **Gerilim Düşümü & PoE Bütçe Çözücü** | `ΔV = 2·I·ρ·L/A` (CAT6 AWG23, ρ=0.0175); 802.3af/at/bt sınıf bütçesi → switch port/sınıf önerisi | 8 | 8 | 8 | Low |
| **M3** | **NVR Depolama Simülatörü** | H.265 bitrate tablosu × kanal × saklama günü → HDD TB + RAID önerisi | 7 | 7 | 8 | Low |
| **M4** | **Vade vs Peşin İndirim Matrisi** | `2/10 net 30` → yıllıklandırılmış getiri; `SupplierProduct`/`PurchaseOrderPayment` üzerinden hangi faturayı erken öde | 6 | 7 | 7 | Low |

### Mercek 3 — Etkileşimli Görsel & Mekânsal

| ID | Fikir | Ne yapar | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **V1** | **Kapsam Tuvali** | Müşteri planı/fotoğrafı üzerine kamera/sensör bırak; `ScopeNode` ağacına **geri yaz** | **10** | **9** | **8** | Med |
| **V2** | **Kablo Güzergâhı Otomatik Rotası** | Bırakılan cihazlar arası ortogonal (Manhattan) güzergâh + dikey iniş → gerçek metre | 9 | 8 | 8 | Med |
| **V3** | **Depo Isı Haritası & Raf Bulucu** | `SKCanvas` ile depo fotoğrafı üzerine yoğunluk katmanı; `ProductSerial` → raf | 7 | 6 | 7 | Med |
| **V4** | **Önce/Sonra Onarım Sürgüsü** | `ServiceJobEvidence` fotoğrafları üzerinde etkileşimli slider; PDF'e iki kare | 7 | 5 | 9 | Low |

### Mercek 4 — Dış Ekosistem & Self-Servis

| ID | Fikir | Ne yapar | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **E1** | **Sıfır-Login Takip `/p/{token}`** | İmzalı, süreli, salt-okunur token → kargo takibi gibi canlı onarım durumu | 9 | 9 | 9 | Med |
| **E2** | **Eko/Std/Pro Teklif Onayı + Parmak İmza** | Aynı token ile 3 paket seçimi; `CustomerSignature` (`ServiceJob.cs:138`) yeniden kullanılır | 9 | 8 | 9 | Med |
| **E3** | **e-Fatura/e-Arşiv Adaptör İskeleti** | `IEFaturaProvider` + UBL-TR XML üretimi | 5 | 8 | 6 | **High** |
| **E4** | **Pazaryeri Stok Aynası** | Trendyol/HB/N11 birleşik stok | 6 | 7 | 4 | **High** |

### Mercek 5 — Donanım, Offline & Saha Gerçeği

| ID | Fikir | Ne yapar | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **H1** | **Müşteri Ekranı (2. monitör kasa)** | Kenarlıksız pencere: canlı sepet + `QrCodeSvgRenderer` ile dinamik ödeme QR'ı; koparma altyapısı `WorkspaceTabEngine`'den | 9 | 7 | 7 | Med |
| **H2** | **Offline Teknisyen Kuyruğu** | `sw.js` + IndexedDB kuyruğu, bağlantı gelince replay | 6 | 7 | 6 | **High** |
| **H3** | **Barkod → Tek Tuş Tezgah** | GS1 ayrıştırma; seri okutunca iş emri açılır, `ProductSerial` + `Serial360` zinciri | 7 | 8 | 8 | Low |

### Mercek 6 — Bilişsel Hız, Craft & "Time Machine"

| ID | Fikir | Ne yapar | Wow | Acı | Kaldıraç | Risk |
|---|---|---|---|---|---|---|
| **C1** | **"Neden Bu Fiyat?" Explain-Why** | `AuditLog` `Old/New` + `MinMarginPercent` (`InventoryModels.cs:45`) + `LastCustomerSalePrice` → fiyatın soy kütüğü | 8 | 8 | 9 | Low |
| **C2** | **Global Ctrl+Z** | 13 tipte telafi uygulaması | 9 | 7 | 7 | **High** |
| **C3** | **Makro Kaydedici** | `DebugAutomationBridge` (`:27`, action/navigate/ui-tree) sürüm moduna terfi | 8 | 6 | 7 | Med |
| **C4** | **Klavye-Only Kasa Speedrun** | Vim-benzeri mod; 100% fare-siz satış | 6 | 6 | 7 | Low |

---

## 3. Acımasız Eleme — `KILL LIST`

Kendi en havalı fikirlerimi kesiyorum. Sebep **teknik değil, ticari**:

| # | Elenen | Neden öldü |
|---|---|---|
| **K1** | **E4 — Pazaryeri Stok Aynası** | Tek kiracılı, yerel PostgreSQL'li, LAN'da çalışan bir masaüstü ERP'ye **üç ayrı bulut API'sinin kimlik doğrulama + rate-limit + şema kayması** yükleniyor. Bakım yükü gelirinden büyük. Sipariş hacmi o noktaya gelirse **önce** ticari SaaS kararı verilmeli. |
| **K2** | **E3 — e-Fatura Adaptörü** | Bu bir **kod kapısı değil, hukuki/ticari kapı**: GİB entegratör akreditasyonu, mali mühür, test ortamı. Adaptör yazmak 3 gün; **canlıya çıkmak** 3 ay + sözleşme. Erken. |
| **K3** | **C2 — Global Ctrl+Z** | 13 kritik tip + FK zincirleri + soft-delete + `ProtectCompletedReturns` doktrini. **Global** telafi uygulaması bir doğruluk mayın tarlası; tek bir yanlış geri alma muhasebeyi bozar ve güven biter. **Kısmi versiyonu yaşatıyorum:** yalnız *fiyat, stok düzeltmesi, cari tahsilat* üçü için. |
| **K4** | **H2 — Offline Teknisyen Kuyruğu** | Çakışma çözümü (conflict resolution) başlı başına bir dağıtık sistem projesi. Üstelik `KamatekCrm.Web` zaten **LAN içinde** `localhost:7000` — "offline" senaryosunun %80'i zaten yok. Yatırım/geri dönüş oranı kötü. |
| **K5** | **V3 — Depo Isı Haritası** | Wow'u yüksek, günlük acısı düşük. Ayrıca **kalibrasyon verisi** istiyor (raf koordinatları elle girilecek). İlk ay güzel demo, üçüncü ay ölü ekran. `Serial360` zaten "hangi rafta" sorusunun %70'ini cevaplıyor. |
| **K6** | **I2 — Pano Dedektifi** | `PersonalDataProtectionService` **fail-closed** maskeleme yaparken, global pano dinleyicisi KVKK açısından ters yönde bir varlık. Ayrıca yanlış-pozitif oranı yüksek (telefon numarası her yerde). Güveni ilk günden yakma riski. |
| **K7** | **I4 — Sabah Ön-Yazım Kartı** | `BossDigest` + `ManagerAgenda` zaten var. Yeni bir sabah kartı **tekrar** olurdu; tekrar özellik, özellik değildir. |

---

## 4. Zaman Ufku Yol Haritası

### `H1 — Hafta Sonu Büyüsü` (2-3 gün, mevcut altyapı, şaşırtıcı etki)

| # | İş | Dokunulan yer | Neden hafta sonu işi |
|---|---|---|---|
| **H1.1** | **Dört sihirli sabiti öldür** — `14 m/kat`, `18 m/daire`, `/4`, `/16` yerine `ScopeNode` derinliğinden türeyen **parametreli uzunluk modeli** (`ScopeNodeItem` düğüm sayısı + kat başına dikey iniş + daire içi ortalama hat). Hâlâ form; tuval yok. | `ProjectQuoteEditorViewModel.Phase18B.cs:263-304` — **tek metot** | Saf matematik, UI değişmiyor, PDF aynı. Etiket artık **doğru** |
| **H1.2** | **DropFolder Fatura Avcısı** | Yeni `Services/Ingest/InvoiceDropFolderWatcher.cs` + mevcut `PdfInvoiceParserService` | `FileSystemWatcher` = 0; ayrıştırma zaten yazılı |
| **H1.3** | **"Neden Bu Fiyat?"** | `AuditLog` okuma (yeni read metodu) + fiyat hücresine popover | Veri `CaptureAuditLogs` (`:1111`) ile **zaten** yakalanıyor |

> **H1.1 tek başına en yüksek getirili iştir:** kod bir yalanı söylemeyi bırakır. Bir teklifte 40 daire × 18 m = 720 m yerine gerçek topoloji metresi çıkınca **kâr farkı doğrudan patronun cebine** girer.

### `H2 — Kategori Katili` (1-2 hafta, rakipte olmayan fark)

| # | İş | Öz |
|---|---|---|
| **H2.1** | **Kapsam Stüdyosu v1** (M1 + V1 + V2) | WebView2 tuvali + cihaz bırakma + ortogonal kablo rotası + PoE/NVR matematiği + `ScopeNode`'a **geri yazma** + mevcut `GenerateProjectQuote` PDF'i |
| **H2.2** | **Sıfır-Login Portal** (E1 + E2) | `/p/{token}`: canlı onarım durumu + Eko/Std/Pro onay + `CustomerSignature` |
| **H2.3** | **Müşteri Ekranı** (H1 donanım) | 2. monitörde canlı sepet + QR; `WorkspaceTabEngine` koparma altyapısı yeniden kullanılır |

### `H3 — Platform / Moonshot` (ticari sıçrama)

| # | İş | Öz |
|---|---|---|
| **H3.1** | **"Site Studio" ürünleşmesi** | Kapsam Stüdyosu + şablon kütüphanesi (`QuotePackageTemplate` zaten var) + çok kiracılı lisans |
| **H3.2** | **`CanvasBridge` genel host** | Tek kontrol: kapsam tuvali, depo haritası, önce/sonra, zaman çizelgesi — hepsi aynı köprüden |
| **H3.3** | **Makro motoru** | `DebugAutomationBridge` terfi → "şu 4 adımı 1 kısayola bağla" |
| **H3.4** | **Hibrit dağıtım** | `Velopack` + Web portal aynı sürüm hattında |

---

## 5. Top 5 Pre-Mortem — "6 ay sonra battı, neden?"

| # | Özellik | Batış senaryosu | İlk gün kalkanı |
|---|---|---|---|
| **1** | **Kapsam Stüdyosu** | *"Teknisyen planı yüklemedi."* Tuval boş kalınca kimse kullanmadı; çünkü **plan dosyası** müşteriden gelmiyor. Sonra "cihazları elle koymak 40 daireden sonra işkence" oldu ve herkes eski forma döndü. | **Gün 1:** Tuval **zorunlu değil** — form modu birinci sınıf vatandaş kalır. Ayrıca **tipik daire şablonu + `Multiplier`** ile "1 daire çiz, 40'a çarp" akışı tuvalden **önce** çalışmalı. `ScopeNode` zaten çarpanı destekliyor; bu yüzden mimari risk düşük. |
| **2** | **DropFolder Avcısı** | *"Yanlış ayrıştırdı, muhasebe bozuldu."* Tek bir hatalı KDV satırı tedarikçi bakiyesini kaydırdı; kullanıcı bir daha klasöre dosya atmadı. | **Gün 1:** Çıktı **asla** doğrudan `PurchaseInvoice` değil — `DraftIngestItem` kuyruğu + **güven skoru** + satır bazlı onay. `PdfInvoiceParserService` hataları yutuyor (`:39` `Debug.WriteLine`) → **sessiz başarısızlık yasak**: her ayrıştırma sonucu görünür loglanmalı. |
| **3** | **Sıfır-Login Portal** | *"Token sızdı."* Müşteri linki WhatsApp grubuna düştü, rakip fiyatları gördü. Ya da token süresi dolmadı ve 2 yıl açık kaldı. | **Gün 1:** Token = HMAC + `exp` + `scope` (yalnız kendi işi) + tek kullanımlık seçeneği; **hassas alan allowlist'i** (maliyet/marj asla). `PersonalDataProtectionService` fail-closed mantığı **portalda da** uygulanır. Her erişim `ActivityLog`'a yazılır. |
| **4** | **Explain-Why** | *"Yanlış sebep gösterdi."* Audit log `Old/New` farkı, bir toplu işlemde satırları karıştırdı; kullanıcı "sistem yalan söylüyor" dedi ve kapattı. | **Gün 1:** **Salt-okunur ve kaynak-gösterimli** — asla yorum katma. "Bu fiyat X kaydında Y→Z değişti, kullanıcı A, tarih B" dışında cümle kurma. Toplu işlemlerde `CorrelationId` **zorunlu**; yoksa "kaynak belirsiz" yaz, tahmin etme. |
| **5** | **Müşteri Ekranı** | *"İkinci monitör yoktu."* Küçük dükkânda tek ekran; özellik hiç açılmadı ve kod ölü ağırlık oldu. | **Gün 1:** Monitör yoksa **aynı pencere içinde** "müşteriye çevir" modu (tam ekran kart, `Esc` ile dön). `AllScreens` 0 olduğu için monitör keşfi **opsiyonel** olmalı, zorunlu değil. |

---

## 6. Amiral Gemisi — `Kapsam Stüdyosu` Mini-RFC

### 6.1 Neden bu? (Diğerlerinden farkı)

Çünkü bu, **kodun içinde zaten var olan bir yalanı** gerçeğe çeviriyor:

```
ProjectQuoteEditorViewModel.Phase18B.cs:300
FormulaHint = $"Geometri + %{InfraWastePercent} fire"
```

Bu satır bugün **yalan söylüyor**. `cableMeters` (`:267`) geometri değil, `blocks*floors*14 + flats*18`. Bir güvenlik firmasının teklif kârı tam olarak bu sayıda yaşıyor. Kategori katili olmak için yeni bir modül icat etmek gerekmiyor — **var olan modülün söylediği şeyi yapması** gerekiyor.

### 6.2 İlk 30 saniye — demo senaryosu

1. **0-5 sn** — Patron `Keşif → Proje Teklifi` açar. Ekranda `ScopeNode` ağacı: `A Blok › 3. Kat › Daire 7`.
2. **5-12 sn** — Daire 7'yi seçer, **"Tuval"** sekmesi açılır. Müşterinin telefonla çektiği kroki fotoğrafı arka planda.
3. **12-20 sn** — Paletinden **kamera** sürükler, köşeye bırakır. Tekrar: **2 kamera + 1 NVR + 1 PoE switch**. Kablolar **kendiliğinden** çizilir (ortogonal rota).
4. **20-26 sn** — Sağ panel canlı yazar: `Kablo 47 m (+%10 fire = 52 m)` · `PoE 34 W / 60 W ✓` · `Kanal 3/8` · `Depolama 30 gün @ 4 TB`.
5. **26-30 sn** — `Daire 7` düğümüne **çarpan 40** verir. Ağaç anında: `1.240 m kablo, 2× 24-port PoE switch, 4 TB ×2`. Patron `Teklife Yaz` → mevcut `GenerateProjectQuote` PDF'i çıkar. **Toplam 30 saniye, sıfır hesap makinesi.**

### 6.3 Yeniden kullanılan repo varlıkları

| Varlık | Kanıt `[VERIFIED]` | Rolü |
|---|---|---|
| `ScopeNode` + `Multiplier` | `ProjectModels.cs:101-175` | Hedef veri modeli (geri yazma) |
| `ScopeNodeItem.FromProduct` | `ProjectModels.cs:363` | Cihaz → satır |
| `RecalculateTreeTotals` | `ProjectModels.cs:149` | Canlı toplam |
| `ServiceProject.ProjectScopeJson` | `ProjectModels.cs:25` | Kalıcılık — **DDL yok** |
| `GenerateProjectQuote` | `PdfService.cs:182` | PDF — **değişmiyor** |
| WebView2 host deseni | `RoutePlanningView.xaml:514`, `.xaml.cs:26` | Tuval kabuğu |
| `CameraSpecs` (`IsPoE`, `IRDistance`, `Resolution`) | `SpecsAndJobDetails.cs:31-41` | Cihaz fiziği |
| `Product.Specifications` (JSONB) | `InventoryModels.cs:35`, `AppDbContext.cs:458-460` | Şema değişikliği yok |
| `ProductCategoryType.Cable` | `StubsEnum.cs` | Kablo birinci sınıf ürün |
| `ProductBundleItem` | `InventoryIntelligenceService.cs` | Kiti otomatik patlatma |
| `QrCodeSvgRenderer` | `QrCodeSvgRenderer.cs:12` | Sahada cihaz etiketi |
| `PdfService.GenerateDiscoveryReportPdf` | `PdfService.cs:2901` | Keşif raporuna tuval karesi |

### 6.4 Mimari — sıfır şişme

```mermaid
flowchart LR
    subgraph UI["WPF (mevcut kabuk)"]
        A["ProjectQuoteEditorView<br/>+ Tuval sekmesi"]
        B["ScopeNode ağacı<br/>(değişmiyor)"]
    end

    subgraph BRIDGE["CanvasBridge (tek yeni host)"]
        C["WebView2<br/>NavigateToString"]
        D["WebMessageReceived<br/>JSON ⇄ C#"]
    end

    subgraph CORE["Saf C# — UI'sız, test edilebilir"]
        E["SiteGeometryEngine"]
        F["PoE & Gerilim<br/>Bütçe Çözücü"]
        G["NVR Depolama<br/>Hesabı"]
    end

    subgraph EXIST["Mevcut, dokunulmuyor"]
        H["GenerateProjectQuote<br/>QuestPDF"]
        I["ProjectScopeJson<br/>jsonb"]
    end

    A --> C --> D
    D --> E
    E --> F
    E --> G
    D --> B
    B --> I
    B --> H
    E -.->|"metre / watt / TB"| B
```

**Kritik tasarım kararı:** `SiteGeometryEngine` **hiçbir WPF/WebView2 tipi bilmez**. Girdi POCO, çıktı POCO. Bu yüzden:
- xUnit ile **%100** test edilir (mevcut 65 test dosyası altyapısı),
- tuval çökse bile teklif bozulmaz,
- H3'te web portalında **aynı motor** çalışır.

### 6.5 Sınırlar (0 riskli yeniden yazım)

| Katman | Sınır | Not |
|---|---|---|
| **Veri** | **0 DDL** | `ProjectScopeJson` + `Product.Specifications` yeterli. Cihaz konumu `ScopeNodeItem`'a opsiyonel alan olarak JSON içinde yaşar |
| **API** | **0 yeni endpoint** | Tek kullanıcı masaüstü akışı; portal H2'de |
| **UI** | **1 yeni sekme** | `ProjectQuoteEditorView`'a eklenir, mevcut paneller korunur |
| **Motor** | **1 yeni servis** | `SiteGeometryEngine` — saf fonksiyon |
| **Formül** | **1 metot değişir** | `BuildInfraSuggestions` (`Phase18B.cs:263`) artık motoru çağırır; **fallback** eski formülde kalır |
| **PDF** | **0 değişiklik** | `GenerateProjectQuote` aynı imzayla |

### 6.6 48 Saatlik PoC Planı (güvenli dal: `spike/scope-canvas`)

**Hedef:** "Büyülü mü?" sorusunu **UI bitmeden** cevaplamak. Bu yüzden önce **motor**, sonra **tuval**.

| # | Dosya | Ne | Süre |
|---|---|---|---|
| **1** | `KamatekCRM/Services/Geometry/SiteGeometryEngine.cs` **(yeni)** | Girdi: `SiteGraph { Nodes[], Devices[] }` (her cihaz: `NodeId`, `X`, `Y`, `Kind`, `Spec`). Çıktı: `GeometryResult { CableMeters, VerticalDrop, PoeWatts, Channels, StorageTb, Warnings[] }`. Ortogonal Manhattan rota + dikey iniş + fire. **UI referansı sıfır.** | 8 saat |
| **2** | `KamatekCrm.Tests/Geometry/SiteGeometryEngineTests.cs` **(yeni)** | 6 test: boş liste (`0` cihaz → `0` metre, çökmez), tek cihaz, 3 kat × 2 daire, çarpan 40, PoE aşımı uyarısı, negatif/`null` koordinat | 3 saat |
| **3** | `KamatekCRM/Views/ScopeCanvasView.xaml` + `.xaml.cs` **(yeni)** | `RoutePlanningView` deseninin **kopyası**: `EnsureCoreWebView2Async` + `NavigateToString`. Fark: `WebMessageReceived` **açık**. İçerik: 20 satır SVG/Canvas + `postMessage` | 6 saat |
| **4** | `KamatekCRM/ViewModels/ScopeCanvasViewModel.cs` **(yeni)** | Köprü: JSON → `SiteGraph` → `SiteGeometryEngine` → sağ panel metrikleri | 5 saat |
| **5** | `ProjectQuoteEditorViewModel.Phase18B.cs` **(cerrahi, ~15 satır)** | `BuildInfraSuggestions` içindeki 4 sabit → motor çağrısı; motor `null`/hata dönerse **eski formül** (fail-safe) | 3 saat |

**Toplam ≈ 25 saat → 2 gün.** Kalan süre: 3 gerçek teklifle ölçüm.

**PoC "başarılı" sayılma kriteri (ölçülebilir):**
1. Gerçek bir 40 dairelik teklifte `cableMeters` **eski formülden ±%25 içinde** çıkıyor (yoksa model yanlış, tuval erken).
2. Motor **< 5 ms**'de 200 cihaz hesaplıyor.
3. Tuval çöktüğünde teklif **hiç** etkilenmiyor (izolasyon kanıtı).
4. Aynı çıktı `GenerateProjectQuote` PDF'inde görünüyor (entegrasyon kanıtı).

> **Eşik:** 1. kriter tutmazsa **tuvali iptal et**, sadece H1.1'i (parametreli formül) yayınla. Bu PoC'un asıl değeri: **ucuz yoldan yanılma hakkı**.

---

## Kapanış — Tek Cümle

KamatekCRM'in bir sonraki sıçraması yeni bir modül eklemek değil; **`ScopeNode`'un zaten bildiği binayı, `WebView2`'nin zaten açabildiği tuvale çizmek ve `Phase18B.cs:300`'deki "Geometri" kelimesini doğru hale getirmek.** Gerisi — PoE, NVR, PDF, çarpan, marj — zaten yazılmış.
