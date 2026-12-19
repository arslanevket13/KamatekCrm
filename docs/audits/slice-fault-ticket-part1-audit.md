# Slice Denetim — Tamir Kaydı Açma (`FaultTicket`) — PART 1/2

> **Kapsam:** yalnız standalone "Hızlı Kabul & Arıza Kaydı" ekranı ve onu açan çağrı noktaları.
> `RepairListView` ve `CustomersView` **denetlenmedi** (yalnız çağrı noktası satırları okundu).
> **Mod:** salt-okunur. Bu turda hiçbir `.cs` / `.xaml` dosyası değiştirilmedi, `dotnet build/test/run` çalıştırılmadı.
> **Kanıt işaretleri:** `[VERIFIED]` = dosyada okundu · `[LIKELY]` = kod okumasından güçlü çıkarım, çalıştırma gerekli · `[GUESS]` = kullanılmadı.

| Alan | Değer |
|---|---|
| Giriş noktası | `KamatekCRM/Views/FaultTicketWindow.xaml` + `.xaml.cs` |
| Durum makinesi | `KamatekCRM/ViewModels/FaultTicketViewModel.cs` (1036 satır) |
| Kalıcılık | ViewModel içinden doğrudan `AppDbContext` + `ExecuteInTransactionAsync` |
| Çağrı noktası | 5 adet `ShowDialog()` (Dashboard, MainContent, Main, RepairList, CustomerInteractions) |
| Ortak servis | `IServiceJobCommandService.SaveAsync` **kullanılmıyor** |
| Erişilebilirlik | `AutomationProperties.Name` = **0** |
| Emoji | XAML 3 + ViewModel 3 = **6 kod noktası** |
| Pencere ölçüsü | `1080×660` DIP, `MinWidth=780 / MinHeight=500` |

---

## 1. Dosya haritası ve çağrı noktaları

| Katman | Dosya | Satır | Rol |
|---|---|---|---|
| View | `KamatekCRM/Views/FaultTicketWindow.xaml` | 525 | 4 bölümlü kart düzeni, 3 satırlı Grid (header / ScrollViewer / footer) |
| View code-behind | `KamatekCRM/Views/FaultTicketWindow.xaml.cs` | 34 | `RequestClose → DialogResult`, `CreatedJobId` köprüsü, `WindowControlHelper` |
| ViewModel | `KamatekCRM/ViewModels/FaultTicketViewModel.cs` | 1036 | yükleme, seri geçmişi, kaydet, fotoğraf, PDF/termal |
| DI | `KamatekCRM/Extensions/ServiceCollectionExtensions.cs` | 109, 164 | `AddTransient<FaultTicketViewModel>` / `AddTransient<Views.FaultTicketWindow>` |
| Kalıcılık | `KamatekCrm.Infrastructure/Data/DbContextTransactionExtensions.cs` | 12-26 | `Serializable` + `CreateExecutionStrategy` |
| Servis sözleşmesi | `KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs` | 1-… | `SaveAsync`, `AddJobEvidenceAsync`, `UpdateRepairMetadataAsync` mevcut; **`CreateRepairIntakeAsync` yok** |
| Müşteri arama | `KamatekCrm.Application/Interfaces/ICustomerReadService.cs` | 30-45 | `GetPagedAsync` / `GetKeysetPageAsync` mevcut ama **bu ekranda kullanılmıyor** |
| Olay | `KamatekCRM/Services/EventAggregator.cs` | 277-287 | `WorkstationDataChangedEvent(scope, entityId)` |

**Çağrı noktaları `[VERIFIED]`**

| # | Dosya:satır | Biçim | Owner | Sonuç kullanımı |
|---|---|---|---|---|
| 1 | `DashboardViewModel.cs:379-388` | `ShowDialog()` | ❌ yok | yalnız kapanış |
| 2 | `MainContentViewModel.cs:837-844` | `ShowDialog()` | ❌ yok | yalnız kapanış (ana pencere içi sekme akışında modal) |
| 3 | `MainViewModel.cs:195-203` | `ShowDialog()` | ❌ yok | yalnız kapanış |
| 4 | `RepairListViewModel.cs:1497-1517` | `ShowDialog()==true` | ❌ yok | `RefreshAsync()` + `CreatedJobId` ile satır seçimi + `WorkstationDataChangedEvent` |
| 5 | `CustomerInteractionsViewModel.cs:2430-2450` | `ShowDialog()==true` | ✅ `MainWindow` | talep durumunu `InProgress`'e çeker + thread entry + olay |

> Çağrı noktalarının 4'ünde `Owner` atanmıyor; pencere `WindowStartupLocation="CenterOwner"` (XAML:13) olduğu için sahibi olmayan çağrılarda yerleşim varsayılana düşer.

---

## 2. `FaultTicket` %100 Kontrol Envanteri

Sütunlar: `Satır | Kontrol & Etiket | Binding/Command | VM/CanExecute | Servis/DB | Durum | Kök Neden`

| # | Satır | Kontrol & Etiket | Binding / Command | VM / CanExecute | Servis / DB | Durum | Kök neden |
|---|---|---|---|---|---|---|---|
| 1 | 16 | `KeyBinding Esc` → `CancelCommand` | `CancelCommand` | `Cancel()` :984 | — | ✅ | Kapanış onayı yok (bkz. F-04) |
| 2 | 17 | `KeyBinding Ctrl+S` → `SaveFaultTicketCommand` | `SaveFaultTicketCommand` | `CanSave()` :613 | — | ✅ | Odak `ComboBox` popup'ında iken de tetiklenir |
| 3 | 18 | `KeyBinding F2` → `OpenQuickCustomerAddCommand` | aynı | :646 | `QuickCustomerAddWindow.ShowDialog()` | ⚠️ | Modal üstüne modal; `Owner` = "ilk aktif pencere" |
| 4 | 134-137 | `ComboBox` "Öncelik Seviyesi" | `Priorities` / `SelectedPriority` | `Enum.GetValues` | — | ✅ | Sabit liste, boş seçim yok |
| 5 | 166-172 | `ComboBox` "Müşteri Arayın veya Seçin *" | `Customers` / `SelectedCustomer` | :165-176 | :449-467 `ToListAsync()` | 🔴 **KIRIK** | Sınırsız tam tablo çekimi + `Text` bağlanmamış, yazılan metin filtrelemiyor |
| 6 | 175-190 | `Button` "Yeni Müşteri (F2)" | `OpenQuickCustomerAddCommand` | :646-670 | `QuickCustomerAddWindow` | ✅ | `StatusSuccessFg` metin / `StatusSuccessBg` zemin tüm temalarda ≥6.4:1 |
| 7 | 194-199 | `Border` adres metni | `CustomerAddress` + `SensitiveData` | :240 | — | ✅ | Müşteri yoksa "Müşteri seçilmedi" |
| 8 | 210-212 | `CheckBox` "Yeni Cihaz (Envanterde Yok)" | `IsNewAsset` | :266-275 | — | ✅ | İki alt paneli `BoolToVis` ile değiştirir |
| 9 | 218-232 | `ComboBox` "Müşterinin Kayıtlı Cihazları *" | `CustomerAssets` / `SelectedAsset` | :189-215 | :469-495 (müşteri bazlı) | ⚠️ | Kategori pill'leri ile senkron değil (F-07) |
| 10 | 234-241 | `Border` garanti durumu | `HasWarrantyInfo` / `WarrantyStatusText` | :178-186 | — | 🔴 **KIRIK** | Metin `🛡️/⚠️` emoji + Glass'ta `ThemePrimary` ön plan 2.66:1 |
| 11 | 254-261 | `RadioButton` "Kamera Sys" (`CategoryPill`) | `IsCameraCategory` | :321-334 | `JobCategory.CCTV` | ⚠️ | `SelectedAsset` setter kategoriyi ezer, pill güncellenmez |
| 12 | 263-270 | `RadioButton` "Diafon Sys" | `IsDiafonCategory` | :336-349 | `VideoIntercom` | ⚠️ | aynı |
| 13 | 272-279 | `RadioButton` "Diğer" | `IsOtherCategory` | :351-364 | `Other` | ⚠️ | aynı |
| 14 | 283-287 | `ComboBox IsEditable` "Alt Cihaz Tipi *" | `Text=SelectedDeviceTypeName`, `DeviceTypeOptions` | :366, :582-611 | — | ✅ | Serbest metin doğrulanmıyor (kabul edilebilir) |
| 15 | 298 | `TextBox` "Marka *" | `NewAssetBrand` | :283-293 | her tuşta `CheckSerialHistoryAsync` | ⚠️ | Gereksiz DB turu (F-06) |
| 16 | 304 | `TextBox` "Model *" | `NewAssetModel` | :295-306 | aynı | ⚠️ | aynı |
| 17 | 310 | `TextBox` "Seri Numarası (Varsa)" | `NewAssetSerialNumber` | :308-315 | :499-580 `ILike` tarama | 🔴 **KIRIK** | Tuş başına ayrı `scope` + tam `ServiceJobs` taraması |
| 18 | 314-319 | `Border` "Tekrar Arıza Kalkanı" | `SerialHistoryWarning` | :93-107 | :499-580 | ✅ | 90 gün + garanti penceresi mantığı doğru |
| 19 | 325 | `ToggleButton` "Adaptör" | `AccessoryAdapter` | :371 | `Accessories` string'i | ✅ | |
| 20 | 326 | `ToggleButton` "Güç Kablosu" | `AccessoryCable` | :372 | aynı | ✅ | |
| 21 | 327 | `ToggleButton` "Kumanda" | `AccessoryRemote` | :374 | aynı | ✅ | |
| 22 | 328 | `ToggleButton` "Kutu/Ambalaj" | `AccessoryBox` | :375 | aynı | ✅ | Alan `_accessoryBox` geç tanımlı ama bağlı |
| 23 | 326-328 | `AccessoryChip` şablonu (75-100) | — | — | — | 🔴 **KIRIK** | Seçili çipte metin `StatusSuccessFg` **zemin** `StatusSuccessBg`: Glass'ta zemin alfa 0.16 kompozit → 7.48:1 ✅; ancak `IsMouseOver` trigger'ı `IsChecked`'ten **sonra** gelir → hover'da seçim görseli kaybolur |
| 24 | 336-338 | `ComboBox` "Sektör / Cihaz Grubu" | `SectorPresets` / `SelectedSector` | :110-133 | `DeviceProfileData.SupportedSectors` | ⚠️ | Varsayılan `"Güvenlik Kamerası / NVR"`; `GetFieldKeysForSector(...)[0..3]` indeks güvencesi doğrulanmadı |
| 25 | 350 | `TextBox` profil alanı 1 | `ProfileField1Value` | :137 | `DeviceProfileData` | ✅ | 10.5px etiket |
| 26 | 354 | `TextBox` profil alanı 2 | `ProfileField2Value` | :140 | aynı | ✅ | |
| 27 | 358 | `TextBox` profil alanı 3 | `ProfileField3Value` | :143 | aynı | ✅ | |
| 28 | 362 | `TextBox` profil alanı 4 | `ProfileField4Value` | :146 | aynı | ✅ | |
| 29 | 378-381 | `TextBox` "Müşteri Şikayeti / Arıza Belirtisi *" | `FaultSymptom` | :218-232 → `CanSave` | — | ✅ | `CanSave` yalnız bu alanı zorunlu tutar |
| 30 | 391-397 | 6 `Button` hazır şablon | `DataContext.AddQuickSymptomCommand` **`AncestorType=Window`** | :620-632 | — | ✅ | Canlı sekme dönüşümünde kırılacak 2 bağdan biri |
| 31 | 404-406 | `TextBox` "Fiziksel Durum Tespitleri" | `PhysicalCondition` | :367 | `ServiceJob.PhysicalCondition` | ✅ | |
| 32 | 409-413 | `TextBox` "Teknisyen Ek Notları" (90px) | `Description` | :210-216 | `ServiceJob.Description` | ✅ | `FaultSymptom` metni açıklamaya **tekrar** yazılıyor |
| 33 | 417-426 | `Border` "Fotoğraf Çek / Ekle" + `MouseBinding LeftClick` | `AddPhotoCommand` | :1019-1034 | — | 🟠 **EKSİK** | `Border` odak alamaz → klavye/AT erişimi yok, `AutomationProperties` yok |
| 34 | 444-452 | `Button` `Content="✕"` (20×20) | `RemovePhotoCommand` **`AncestorType=Window`** | :1036-1043 | — | 🔴 **KIRIK** | Emoji glif + 20px hedef (<24px) + isim yok; canlı sekmede bağ kopar |
| 35 | 465-467 | `TextBox` "Tahmini İşçilik Ücreti (₺)" | `LaborCost` (`decimal`) | :309-313 | `FinancialCalculator.RoundMoney` | 🔴 **SESSİZ HATA** | Kültür bağımlı `decimal` parse; `1.500,50` / `1500.50` birinde bağlama hatası → toplam 0 kalır, kullanıcıya mesaj yok `[LIKELY]` |
| 36 | 471-474 | `TextBlock` "Tahmini Toplam" | `TotalEstimate` `N2 ₺` | :315 | — | ⚠️ | `EstimatedPartsTotal`'ın UI'ı yok → toplam sadece işçilik |
| 37 | 493 | `CheckBox` "🖨️ Kabul Fişi Yazdır (Termal)" | `AutoPrintReceipt` (varsayılan `true`) | :149-155 | `IThermalReceiptPrintService` | ⚠️ | Servis yoksa sessizce atlanır, kullanıcı bilgilendirilmez |
| 38 | 494 | `CheckBox` "📄 PDF Kabul Formu Aç" | `AutoPrintPdf` | :157-163 | `PdfService` | ✅ | Masaüstüne `CihazKabul_{id:D6}.pdf` |
| 39 | 499-503 | `Button` "İptal Et (Esc)" | `CancelCommand` | :984 | — | ⚠️ | Kirli formda onay yok; yerel `Background=Transparent` hover trigger'ını ezer |
| 40 | 505-525 | `Button` "KAYDI OLUŞTUR (Ctrl+S)" | `SaveFaultTicketCommand` | `CanSave()` :613 | :674-982 | 🔴 **KIRIK** | (a) `IsSaving` DataTrigger'ının `Content` setter'ı **hiç uygulanmaz**; (b) Midnight'ta beyaz/#3B82F6 = **3.68:1**; (c) yerel `Background` hover/pressed trigger'ını ezer |

**Durum dağılımı (40 kontrol):** 21 ✅ · 11 ⚠️ · 7 🔴 · 1 🟠. Yedi kırmızının biri sessiz hatadır (#35, `LaborCost`); #40 tek satırda üç ayrı kusur taşır.

---

## 3. Altı Kabul Akışı Denetimi

### A1 — Açılış + 500k müşteri/ürün/varlık yüklemesi 🔴

`[VERIFIED]` `FaultTicketViewModel.cs:449-467`

```csharp
var customers = await ctx.Customers.OrderBy(c => c.FullName).ToListAsync();   // 455
Application.Current.Dispatcher.Invoke(() => {
    Customers.Clear();
    foreach (var c in customers) Customers.Add(c);                            // 460-461
});
```

- Sınırsız `ToListAsync`: projeksiyon yok, sayfa yok, üst sınır yok. 500k müşteri ≈ tam `Customer` entity grafiği bellekte; `ComboBox` sanallaştırma kullanmadığı için 500k `ComboBoxItem` üretilir.
- `ObservableCollection.Add` tek tek çağrılıyor → her ekleme bir `CollectionChanged`; UI iş parçacığı saniyeler boyunca kilitlenir.
- Yükleme `ctor`'dan `SafeFireAndForge` (:392, 397) ile başlatılır: pencere açılırken liste **boş**, ilerleme göstergesi **yok**, hata yalnız toast.
- Ürün/varlık: bu ekranda ürün yüklemesi yok. `CustomerAssets` müşteri bazlı (:469-495) ve sınırlı olduğu için kabul edilebilir; 500k'lık tek risk müşteri listesidir.

**Verdict:** kabul edilemez. `ICustomerReadService.GetKeysetPageAsync` projede mevcut ve kullanılmıyor (diğer ekranlar için yazılmış).

### A2 — Müşteri seçimi / hızlı yeni müşteri + `CustomerAsset` seçimi ⚠️

- `[VERIFIED]` `ComboBox` (XAML:166-172): `IsEditable=True`, `IsTextSearchEnabled=True`, `DisplayMemberPath="FullName"` — fakat **`Text=` bağlanmamış**. Kullanıcının yazdığı metin VM'e hiç ulaşmaz; WPF yalnız yüklü listede ön-ek arama yapar. Seçim yapılmadan yazı yazıp `Ctrl+S` basılırsa `SelectedCustomer` eski değerde kalır ve `CanSave` sessizce `false` döner → **SESSİZ HATA**.
- Aynı isimli iki müşteri ayırt edilemez (telefon yok, `DisplayMemberPath` tek alan).
- Hızlı ekleme (:646-670): `Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)` — modal yığınında belirsiz sahip; `F2` müşteri açılır listesi açıkken de tetiklenebilir. Başarıda `Customers.Add(vm.SavedCustomer)` → liste zaten 500k ise tekrar UI maliyeti; mükerrer ekleme koruması yalnız `Customers` içinde arama yapmıyor.
- Varlık seçimi: `SelectedAsset` setter'ı (:189-215) `SelectedCategory = value.Category` yapar, **ama üç pill bool'unu güncellemez** → "Kamera Sys" işaretli kalırken kayıt `VideoIntercom` olarak yazılır. Ayrıca garanti aktifse her seçimde toast (`🛡️ ...`) basılır.

### A3 — Doğrulama + `SaveFaultTicket` 🔴

`[VERIFIED]` :674-982 · `ExecuteInTransactionAsync` :721

| Denetim | Bulgu |
|---|---|
| Katman | **Doğrudan `AppDbContext`**; `IServiceJobCommandService` atlanıyor → stok/numara/tarihçe kuralları tek yerde değil |
| Transaction | ✅ `Serializable` + `ExecutionStrategy` (`DbContextTransactionExtensions.cs:15,18`) ve elle `CommitAsync` :920 |
| Çift commit/rollback | `await using` + elle `Commit`/`Rollback` çakışmıyor ✅; ancak `strategy.ExecuteAsync` **lambda'yı yeniden çalıştırır** ve lambda içindeki SHA-256 + `EvidenceStorageHelper.SaveJobEvidenceBytes` diske yazar → yeniden denemede **yetim dosya** ve mükerrer `ServiceJobEvidence` riski 🟠 |
| Atomik fiş no | ❌ **Gerekmiyor / yok**: `ServiceJob`'da `TicketNo` kolonu yok (`KamatekCrm.Shared/Models/ServiceJob.cs`); görünen numara `#TK-{Id:D4}` (RepairList) ve `#{Id:D6}` (WorkOrderWorkspace `ServiceJobReadService.cs:558`) → **Id'den türetilir, yarış yok**. Brief'teki "atomik fiş no" maddesi bu nedenle YAGNI; gerçek risk 9999/999999 taşması ve iki farklı biçim (`D4` vs `D6`) |
| `DateTime.UtcNow` | ✅ `nowUtc` tek değişkende (:836) tüm alanlara yazılıyor |
| `Title` | ✅ `"{marka} {model} - {kısa arıza}"`, 60 karakter kırpma (:825-833) |
| İlk `ServiceJobHistory` | ✅ `Action="Created"`, `TechnicianNote="Cihaz Kabul Edildi"`, `RepairStatus.Registered/JobStatus.Pending` (:898-910) |
| `TotalPurchaseCount` | ✅ **artırılmıyor** — yorumla gerekçeli (:896); tamir kaydı satış değil, doğru karar |
| `Customer.LastInteractionDate` | ✅ güncelleniyor (:913-916) |
| `CustomerActivity` | ✅ `ServiceJobCreated` (:918-928) |
| Fotoğraf | `PhotoPathsJson` (AppData kopyası) + `ServiceJobEvidence` SHA-256 kasası → **iki yerde** (bilinçli, kanıt amaçlı) |
| Yeni varlık | `AssetStatus.NeedsRepair` ✅, fakat **seri no tekilliği kontrol edilmiyor** → aynı cihaz için mükerrer `CustomerAsset` |
| Doğrulama | `CanSave` (:613-630): müşteri + arıza + (marka & model | varlık). `Description`'a düşen `rawIssue` yolu **ölü kod** çünkü `FaultSymptom` boşsa komut zaten çalışmaz |
| Hata yüzeyi | `catch` → yalnız toast + `IsSaving=false`; `throw` edilen iç hata kullanıcıya "Kayıt hatası: …" olarak ham SQL metniyle gidebilir |

### A4 — Kapanış / `IsDirty` / `ConfirmCloseAsync` + olay + otomatik seçim 🟠

- `IsDirty` **yok**: `ViewModelBase.cs` içinde `IsDirty` / `ConfirmCloseAsync` / `TrackDirty` tanımı bulunamadı `[VERIFIED]`; `FaultTicketViewModel` da hiçbir setter'da kirli durumu işaretlemiyor.
- `Esc` → `Cancel()` → `ClearForm()` + `RequestClose(false)`: 8 alan doldurulmuş olsa da tek tuşla veri kaybı, onay yok. `Alt+F4`/başlık çubuğu **X** yolu ise `WindowControlHelper` üzerinden kapanır ve `RequestClose` hiç çalışmaz → iki farklı kapanış sözleşmesi.
- Kayıt sonrası: `EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", faultTicket.Id))` (:930) → RepairList abonesi (:522-556) yenilenir; **ancak** `CreateNewRepair` ayrıca kendi `Publish`'ini yapıyor (:1512) → **çift yenileme**.
- Otomatik seçim: `RefreshAsync()` sonrası `AllRepairJobs.FirstOrDefault(x => x.Id == CreatedJobId)` (:1505). Aktif filtre/sayfa yeni kaydı içermiyorsa `createdItem == null` → seçim **sessizce** düşer, kullanıcı yeni kaydı göremez.
- `CreatedJobId` yalnız `FaultTicketWindow.xaml.cs:12` üzerinden okunuyor → canlı sekme dönüşümünde bu sözleşmenin taşınması gerekir.

### A5 — `AncestorType=Window` ve `ShowDialog()` kilitleri (canlı sekme fizibilitesi) 🟠

| Kilit | Yer | Dönüşüm engeli |
|---|---|---|
| `RelativeSource AncestorType=Window` ×2 | XAML:392 (hazır şikayet), 445 (foto sil) | `UserControl`'e geçince **bağ çöker**, komutlar sessizce ölür |
| `Window.InputBindings` ×3 | XAML:16-18 | `UserControl.InputBindings` çalışır **ama** odak sekme dışındayken tetiklenmez; `MainContentView.OnPreviewKeyDown` global kısayolları (Ctrl+K/B/D) sekme içinden önce yakalar |
| `DialogResult` / `RequestClose` | `.xaml.cs:19-23` | `UserControl`'te `DialogResult` yok → `RequestClose` yalnız `Action<bool>?` olarak kalır, kapanış sekme kapatmaya çevrilir |
| `PremiumWindowStyle` + `WindowChrome` | XAML:14, `Styles.xaml:14-27` | Başlık çubuğu/kapat düğmeleri ve `Margin=8` gölge çerçevesi kalkar; sekme başlığı gerekir |
| `WindowControlHelper.SetupWindowControls` | `.xaml.cs:28-32` | `OnApplyTemplate` sarmalayıcıda kalmalı, `UserControl`'te çağrılmamalı |
| `ShowDialog()` ×5 | 5 çağrı noktası | Modal → sekme; her çağrı `NavigateTo` + `EntitySelected` desenine çevrilir |
| `WindowStartupLocation="CenterOwner"` | XAML:13 | anlamsızlaşır |

**Sonuç:** dönüşüm **fizibıl** ama 6 dosyada eşgüdümlü değişiklik ister; yalnız XAML kopyalamak iki komutu ve `CreatedJobId` sözleşmesini kırar.

### A6 — `1366×768 @125%`, 3 tema kontrastı, emoji, `Ctrl+S`/`Esc`, erişilebilirlik 🔴

**DPI `[VERIFIED]` ölçüler + aritmetik:**
- 125% ölçekte 768 fiziksel piksel = **614.4 DIP** kullanılabilir yükseklik; pencere `Height=660` DIP → **45.6 DIP taşma**; taşan kısım tam olarak `Grid.Row=2` **footer** (Kaydet/İptal) → kaydet düğmesi ekran dışında.
- Genişlik: 1366/1.25 = **1092.8 DIP**; `Width=1080` + `PremiumWindowStyle` gövde `Margin=8` (×2) = **1096 DIP** → yatay kırpılma.
- `MinHeight=500` yalnız kullanıcı elle küçültürse devreye girer; ilk açılış `660`'ta gelir.

**Kontrast (WCAG 2.1 AA, normal metin 4.5:1) — hesaplanmış:**

| Öğe | PremiumLight | MidnightDark | Glassmorphism |
|---|---|---|---|
| Kaydet: `TextOnPrimaryBrush` `#FFFFFF` / `ThemePrimary` | 6.70 ✅ | **3.68 🔴** (`#3B82F6`) | 6.29 ✅ (`#4F46E5`) |
| Garanti/CTA metni: `ThemePrimary` / `ThemeSurface` | 6.70 ✅ | 5.14 ✅ | **2.66 🔴** (`#4F46E5` / `#131D36`) |
| Garanti/CTA metni: `ThemePrimary` / `ApplicationBackgroundBrush` | 6.20 ✅ | 5.14 ✅ | **2.92 🔴** (`#091428`) |
| Chip seçili: `StatusSuccessFg` / `StatusSuccessBg` | 6.49 ✅ | 8.55 ✅ | 7.95 ✅ (alfa 0.16 kompozit) |
| Uyarı paneli: `StatusWarningFg` / `StatusWarningBg` | 6.37 ✅ | 8.97 ✅ | 8.26 ✅ |
| Kategori pill: `ThemeForeground` / `StatusInfoBg` | 11.99 ✅ | 13.41 ✅ | 14.18 ✅ |
| `ThemeForegroundMuted` / yüzey | 7.58 ✅ | 6.75 ✅ | 13.56 ✅ |

→ **İki gerçek kontrast kusuru:** Midnight'ta birincil kaydet düğmesi (3.68:1) ve Glassmorphism'de `ThemePrimary`'nin **ön plan** olarak kullanıldığı 4 yer (garanti metni 238-240, foto CTA 421-423, toplam tutarı 471-474, başlık ikonu 122-125).

**Emoji (6):** `✕` (XAML:444), `🖨️` (493), `📄` (494), `🛡️` (VM:184, 203), `⚠️` (VM:186). 11.5px'te renkli emoji glifi Windows'ta düzensiz ölçeklenir; `Segoe MDL2 Assets`/`Path` ile değiştirilmeli.

**Klavye:** `Ctrl+S` ✅, `Esc` ✅ — ancak `Esc` açık `ComboBox` popup'ını kapatmak isterken pencere düzeyindeki `KeyBinding` formu kapatabilir `[LIKELY]`; kirli formda onay yok.

**Erişilebilirlik:** `AutomationProperties.Name` **0/40 kontrol** `[VERIFIED]`; 40 kontrolden 12'sinde görünür etiket `TextBlock` ile ayrı durduğu için `LabeledBy` de yok; foto bırakma alanı klavye ile erişilemez; `✕` düğmesi 20×20 (WCAG 2.5.8 min 24×24).

---

## 4. Kök neden özeti (tek cümleler)

1. **F-01 — Sunum katmanı kalıcılık yapıyor:** kaydetme mantığı ViewModel içinde; uygulama servisi (`IServiceJobCommandService`) atlandığı için tekrar-arıza/kanıt/tarihçe kuralları iki yerde yaşıyor ve sürükleniyor.
2. **F-02 — Sınırsız lookup:** `Customers` tam tablo; `ICustomerReadService` projede var ama bu ekran onu tanımıyor.
3. **F-03 — Metin araması bağlanmamış:** `IsEditable` ComboBox'ta `Text` yok → yazılan arama hiçbir yere gitmiyor, seçim sessizce zorunlu.
4. **F-04 — Kirli durum yok:** `IsDirty`/`ConfirmCloseAsync` altyapısı yok; `Esc` veri kaybettiriyor, X düğmesi ise farklı yol izliyor.
5. **F-05 — DPI'ya duyarsız sabit ölçü:** `660` DIP, 125%'te footer'ı ekran dışına atıyor.
6. **F-06 — Debounce'suz DB turu:** seri no her tuşta `ILike` taraması başlatıyor.
7. **F-07 — Çift doğruluk kaynağı:** kategori hem `JobCategory` hem 3 bool; varlık seçimi ikisini senkronlamıyor.
8. **F-08 — Stil önceliği yanlış varsayılmış:** `Button.Content` yerel değeri, `IsSaving` DataTrigger'ının `Content` setter'ını ezer; yerel `Background` hover trigger'ını ezer.
9. **F-09 — Erişilebilirlik sıfır:** 0 `AutomationProperties`, klavyesiz foto alanı, 20px hedef, 6 emoji.
10. **F-10 — Seçim sözleşmesi kırılgan:** `RefreshAsync` + filtre sonrası `FirstOrDefault` ile satır seçimi; kayıt görünmüyorsa sessizce vazgeçiyor; olay iki kez yayınlanıyor.

---

## 5. PAKET_FT1 — Temiz Yazma Yolu, 500k Lookup, Canlı Sekme & Kırık Onarımı

**Kural:** sıfır yeni V2 özelliği. Yalnız yukarıdaki F-01…F-10'un onarımı + istenen üç hedef (temiz yazma yolu, 500k lookup, canlı sekme).
**Sıra:** sözleşme → yazma yolu → lookup → sekme → görsel/erişilebilirlik. Görsel işler en sona bırakıldı ki veri yolundaki hata düzeltmeleriyle çakışmasın.

```yaml
PAKET_FT1:
  kapsam: "FaultTicket standalone intake — onarım + canlı sekme"
  disinda: ["yeni özellik", "RepairListView yeniden yazımı", "CustomersView", "V2 akışları"]

  FT1-01_sozlesme:
    baslik: "CreateRepairIntakeAsync sözleşmesi (yazma yolu Application katmanına taşınır)"
    dosyalar:
      - KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs
      - KamatekCrm.Application/DTOs/ServiceJobs/ServiceJobCommandDtos.cs
    degisiklik:
      - "record RepairIntakeRequest(CustomerId, CustomerAssetId?, NewAssetInput?, JobCategory, JobPriority, string FaultSymptom, string? Description, string? DeviceTypeName, string? PhysicalCondition, string? Accessories, string? SerialNumber, string? DeviceProfileJson, decimal LaborCost, IReadOnlyList<string> PhotoSourcePaths, string ChangedBy)"
      - "record RepairIntakeResult(int JobId, int? CustomerAssetId, bool IsRepeatRepair, int? PreviousJobId, string JobNumber)"
      - "Task<Result<RepairIntakeResult>> CreateRepairIntakeAsync(RepairIntakeRequest request, CancellationToken ct = default)"
      - "JobNumber = $\"#{jobId:D6}\" — tek biçim; #TK-{id:D4} gösterimi RepairList'te kalır (kırılmasın)"
    risk: "Yeni arayüz üyesi → tüm implementasyonlar derlenmeli (yalnız ServiceJobCommandService + test double)"
    dogrulama: ["get_diagnostics 0 hata (operatör)", "kamatek-guard exit 0", "arayüzde tek imza, DTO'da tek record"]
    bagimlilik: []

  FT1-02_yazma_yolu:
    baslik: "SaveFaultTicket gövdesini servise taşı, VM'i ince tut"
    dosyalar:
      - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
    degisiklik:
      - "Foto kopyalama + SHA-256 + ServiceJobEvidence yazımı transaction DIŞINA alınır (retry'da yetim dosya üretmemek için); kanıt satırları tek SaveChanges ile bağlanır"
      - "Transaction: Serializable korunur; Commit tek yerde (servis), VM'de ExecuteInTransactionAsync çağrısı kalmaz"
      - "Tekrar-arıza sorgusu (şu an iki kopya: :499-580 ve :730-800) tek private metotta birleşir"
      - "Yeni varlıkta seri no tekilliği: aynı müşteri + aynı seri (normalize) varsa mevcut CustomerAsset döner, yenisini açmaz"
      - "VM: Result<RepairIntakeResult> tüketir; hata mesajı Result.Message (ham SQL metni sızdırmaz)"
    risk: "Yüksek: 900 satırlık kaydetme yolunun yer değiştirmesi; tarihçe/aktivite/kanıt sırası korunmalı"
    dogrulama:
      - "Tek kayıt: ServiceJob + ServiceJobHistory(1) + CustomerActivity(1) + LastInteractionDate"
      - "Transaction iptali senaryosu: yarım kayıt yok"
      - "Aynı seri ile 2. kayıt: IsRepeatRepair=true, PreviousRelatedJobId dolu"
    bagimlilik: [FT1-01]

  FT1-03_musteri_lookup:
    baslik: "Sınırsız müşteri ComboBox → debounced top-30 keyset lookup"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketWindow.xaml
    degisiklik:
      - "Customers koleksiyonu boş başlar; LoadCustomersAsync kaldırılır"
      - "CustomerSearchText (Text= bağlanır) + 300-350ms DispatcherTimer debounce (desen: ProductPickerWindow.xaml.cs:36-50)"
      - "Sorgu: ICustomerReadService.GetKeysetPageAsync(searchText, null, null, 30) — projede mevcut, yeni servis yok"
      - "Arama sırası koruması: int _searchVersion (ProductPickerWindow deseni)"
      - "ItemTemplate: Ad Soyad + telefon (salt-okunur, SensitiveData yok — operatör ekranı) → aynı isimli müşteri ayırt edilir"
      - "Seçim temizlenirse SelectedCustomer=null; yazılıp seçilmemiş metin varsa Save CanExecute=false + görünür ipucu"
    risk: "Orta: 2 karakter altında arama yapılmaz (boş liste); mevcut 'tüm müşteriler hazır' davranışı kaybolur"
    dogrulama: ["500k satırda ilk açılış <200ms", "yazarken en fazla 1 sorgu/350ms", "hızlı yazımda eski yanıt ezmez"]
    bagimlilik: [FT1-02]

  FT1-04_varlik_ve_seri:
    baslik: "Varlık seçimi senkronu + seri debounce"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketWindow.xaml
    degisiklik:
      - "SelectedAsset setter: SelectedCategory = value.Category + üç pill bool'unu tek metotla (SetCategory) senkronla"
      - "CheckSerialHistoryAsync yalnız 350ms debounce sonrası ve en az 3 karakterde çalışır; önceki çağrı CancellationTokenSource ile iptal edilir"
      - "Brand/Model setter'ları artık DB turu tetiklemez"
    risk: "Düşük-orta: pill bool'ları 3 ayrı setter üzerinden birbirini tetikliyor → döngü koruması (_isSyncingCategory)"
    dogrulama: ["Diafon varlık seç → 'Diafon Sys' pill işaretli", "10 karakter yaz → ≤3 sorgu"]
    bagimlilik: [FT1-03]

  FT1-05_kapanis:
    baslik: "IsDirty + ConfirmCloseAsync + Esc/X tek sözleşme"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketWindow.xaml.cs
      - KamatekCRM/Views/FaultTicketWindow.xaml
    degisiklik:
      - "VM'de IsDirty; form alanlarının setter'larında (kaydetme sürerken hariç) true"
      - "Task<bool> ConfirmCloseAsync(): IsDirty ise 'Kaydedilmemiş değişiklikler var' (Kaydet / Vazgeç / Devam Et)"
      - "Cancel() → RequestClose(false) yerine ConfirmCloseAsync akışı"
      - "Window.OnClosing → e.Cancel = !await ... (senkron köprü: e.Cancel=true + sonra Close) ; X düğmesi ile Esc aynı yol"
      - "Esc InputBinding kaldırılır, PreviewKeyDown'da yalnız dropdown kapalıyken işlenir"
    risk: "Orta: OnClosing async değil; ikinci kapanış denemesi bayrakla engellenmeli"
    dogrulama: ["Dolu form + Esc → onay", "Boş form + Esc → sessiz kapanış", "X ve Esc aynı davranış"]
    bagimlilik: [FT1-02]

  FT1-06_canli_sekme:
    baslik: "FaultTicketView (UserControl) + ince FaultTicketWindow sarmalayıcı"
    dosyalar:
      - KamatekCRM/Views/FaultTicketView.xaml (yeni)
      - KamatekCRM/Views/FaultTicketView.xaml.cs (yeni)
      - KamatekCRM/Views/FaultTicketWindow.xaml (sarmalayıcıya indirgenir)
    degisiklik:
      - "XAML gövdesi UserControl'e taşınır; Window kabuğu (PremiumWindowStyle, Title, CenterOwner) sarmalayıcıda kalır"
      - "AncestorType=Window ×2 → AncestorType=UserControl (veya x:Name=Root + ElementName)"
      - "InputBindings UserControl'e taşınır; Ctrl+S/F2 korunur"
      - "RequestClose Action<bool>? → UserControl'te Completed olayı; sarmalayıcı bunu DialogResult'a çevirir (5 çağrı noktası bozulmaz)"
      - "CreatedJobId sarmalayıcıda ve VM'de erişilebilir kalır"
    risk: "Yüksek: 525 satır XAML taşıma; StaticResource ModernComboBox/ModernButton/ModernTextBox App kaynaklarında olduğu için taşınabilir (Styles.xaml:171,182,189)"
    dogrulama: ["Sarmalayıcı ile ShowDialog aynı sonucu verir", "UserControl'de 6 hazır şikayet + foto sil çalışır"]
    bagimlilik: [FT1-05]

  FT1-07_sekme_navigasyonu:
    baslik: "5 çağrı noktası → sekme navigasyonu + seçim sözleşmesi"
    dosyalar:
      - KamatekCRM/ViewModels/MainContentViewModel.cs
      - KamatekCRM/ViewModels/DashboardViewModel.cs
      - KamatekCRM/ViewModels/MainViewModel.cs
      - KamatekCRM/ViewModels/RepairListViewModel.cs
      - KamatekCRM/ViewModels/CustomerInteractionsViewModel.cs
    degisiklik:
      - "MainContent: NavigateTo<FaultTicketViewModel>() ile sekme (ShowDialog kaldırılır)"
      - "Diğer 4 nokta: modal akışı korunur (sarmalayıcı) — kapsam büyümesin; yalnız RepairList çift Publish kaldırılır"
      - "RepairList seçim: FirstOrDefault başarısızsa filtre temizlenip tek yeniden deneme; hâlâ yoksa toast 'Kayıt filtre dışında'"
    risk: "Orta: aynı VM'in tek örneği sekmede kalıcı → ikinci açılışta ClearForm çağrılmalı"
    dogrulama: ["Sekmede kaydet → RepairList yeni satırı seçer", "Filtre dışı kayıt → görünür uyarı"]
    bagimlilik: [FT1-06]

  FT1-08_dpi_tema_emoji:
    baslik: "1366×768@125% sığma + kontrast + emoji + AutomationProperties"
    dosyalar:
      - KamatekCRM/Views/FaultTicketView.xaml
      - KamatekCRM/Views/FaultTicketWindow.xaml
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
    degisiklik:
      - "Height=660 → MinHeight=520, SizeToContent=Manual; footer dışı içerik zaten ScrollViewer içinde → 614 DIP'te kaydet düğmesi görünür"
      - "Width=1080 → MaxWidth=1040 + sarmalayıcıda Margin=0 (WindowChrome gölge payı)"
      - "Kaydet düğmesi: yerel Background/Foreground kaldırılır, BtnPrimary + AccentPrimaryBrush (Midnight 3.68:1 sorunu tema katmanında çözülür; düğme başına yama yapılmaz)"
      - "Glassmorphism'de ThemePrimary ön plan kullanımı → ThemeForegroundMuted/TextPrimaryBrush (4 yer: 238-240, 421-423, 471-474, 122-125)"
      - "Emoji → ui:SymbolIcon veya Path: ✕ → Close24, 🖨️ → Print24, 📄 → DocumentPdf24; VM metinlerindeki 🛡️/⚠️ kaldırılır"
      - "AutomationProperties.Name: 12 zorunlu alan + kaydet/iptal/foto + 4 aksesuar çipi"
      - "Foto bırakma Border → Button (klavye + AT)"
      - "✕ düğmesi 20×20 → 24×24"
      - "Label 10.5px → 11.5px, 11.5px → 12px"
    risk: "Düşük: görsel; davranış değişmez. Kaydet stillendirmesi tüm temalarda yeniden bakılmalı"
    dogrulama: ["1366×768@125% tam görünür", "3 temada kaydet/CTA ≥4.5:1", "grep emoji = 0", "AutomationProperties ≥18"]
    bagimlilik: [FT1-07]

  FT1-09_kaydet_durumu:
    baslik: "Kaydet düğmesi durum makinesi + para girişi"
    dosyalar:
      - KamatekCRM/Views/FaultTicketView.xaml
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
    degisiklik:
      - "IsSaving DataTrigger'ının Content setter'ı kaldırılır; metin TextBlock üzerinden 'Kaydediliyor...' (x:Name + trigger) veya ProgressRing"
      - "LaborCost TextBox: UpdateSourceTrigger=LostFocus + tr-TR StringFormat (veya decimal? + converter) → yazarken parse hatası yok"
      - "EstimatedPartsTotal için gizli kalan alan ya UI'a bağlanır ya da TotalEstimate sadeleşir (yalnız işçilik etiketi)"
    risk: "Düşük; para alanı kültür davranışı operatörde doğrulanmalı"
    dogrulama: ["Kaydederken 'Kaydediliyor...' görünür", "'1.500,50' → 1.500,50", "'1500.50' → 1.500,50"]
    bagimlilik: [FT1-08]
```

**Bağımlılık grafiği**

```
FT1-01 ──► FT1-02 ──► FT1-03 ──► FT1-04
                 └──► FT1-05 ──► FT1-06 ──► FT1-07 ──► FT1-08 ──► FT1-09
```

**"Bitti" tanımı (PAKET_FT1)**

1. `FaultTicketViewModel` içinde `AppDbContext` referansı **yok**; tek yazma yolu `IServiceJobCommandService.CreateRepairIntakeAsync`.
2. Müşteri `ComboBox`'ı boş açılır, debounce'lu top-30 sorgu ile dolar; yazılan metin görünür şekilde filtreler.
3. Seri no yazımı tuş başına sorgu üretmez; aynı seri ikinci kez kaydedilirse `IsRepeatRepair=true` ve mükerrer `CustomerAsset` açılmaz.
4. Kirli form `Esc`/X ile kapanmaz; onay diyaloğu çıkar.
5. `FaultTicketView` sekme olarak açılır, `FaultTicketWindow` ince sarmalayıcı olarak 5 eski çağrı noktasını bozmadan çalışır.
6. 1366×768@125% ölçekte kaydet düğmesi görünür; 3 temada kaydet düğmesi ≥4.5:1; emoji 0; `AutomationProperties` ≥18.
7. `scripts/kamatek-guard.ps1` → `exit 0`; VS Rebuild 0 hata/0 uyarı artışı (operatör).

---

## 6. Operatör kapıları ve ölçülmeyenler

| Konu | Neden ajan tarafında doğrulanamaz | Operatör adımı |
|---|---|---|
| Derleme | `dotnet build/test/run` yasak | VS Rebuild |
| DPI gerçek davranışı | ekran/ölçek bu ortamda yok | 1366×768 @125% tam ekran açılış |
| `LaborCost` kültür parse'ı | çalışma zamanı bağlama hatası | tr-TR'de `1.500,50` ve `1500.50` dene |
| `Esc` + açık ComboBox popup'ı | girdi yönlendirmesi çalıştırmada belli olur | müşteri listesi açıkken Esc |
| `GetFieldKeysForSector` 4 eleman güvencesi | `DeviceProfileData` doğrulanmadı `[LIKELY]` | farklı sektör seçip 4 etiketin dolduğunu gör |
| Thermal/PDF çıktısı | yazıcı/servis ortamı | `AutoPrintReceipt` açık bir kayıt |
| Glassmorphism kontrastı | hesaplandı (2.66/2.92:1), ekran görüntüsü alınmadı | tema değiştirip CTA/garanti metnine bak |

**Doğrulanmamış varsayımlar `[LIKELY]`:** `Esc`'in popup'ı kapatırken pencereyi de kapatması · `decimal` bağlamasının kültür nedeniyle sessiz başarısız olması · `DeviceProfileData.GetFieldKeysForSector` indeks güvencesi · `strategy.ExecuteAsync` yeniden denemesinde kanıt dosyası mükerrerliği (kod okumasına dayanır, tetiklenmedi).

**Bilinçli olarak kapsam dışı bırakıldı:** `RepairListView` genel denetimi, `CustomersView`, `QuickCustomerAddWindow` iç akışı, `ServiceJobCommandService` tam gövdesi, `AppDbContext` tam yapılandırması, `ProductPickerWindow` genel denetimi (yalnız debounce deseni referans alındı).
