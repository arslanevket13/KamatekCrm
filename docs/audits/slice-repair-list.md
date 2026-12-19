# Tamir Listesi (`RepairList`) — Adli Dikey Dilim Denetimi

| Alan | Değer |
|---|---|
| Modül | Cihaz Kabul & Tamir Listesi (`RepairListView` + `RepairListViewModel`) |
| Depo | `D:\Antigravity\KamatekCrm` |
| İnceleme modu | **STRICT READ-ONLY**. Hiçbir uygulama dosyası değiştirilmedi; `dotnet build/test/run` çalıştırılmadı. Yalnız bu rapor yazıldı. |
| Hedef dosyalar | `KamatekCRM\Views\RepairListView.xaml`, `RepairListView.xaml.cs`, `ViewModels\RepairListViewModel.cs`, `ViewModels\RepairStatusHelper.cs`, `Infrastructure\Services\ServiceJobCommandService.cs`, `Application\Services\ServiceJobStatusPolicy.cs`, `Shared\Models\ServiceJob.cs`, `Shared\Models\ServiceJobHistory.cs`, `Shared\Models\ERP\InventoryModels.cs`, `ViewModels\FaultTicketViewModel.cs` |
| Etiketler | `[VERIFIED]` = dosya/satır kanıtıyla doğrulandı; `[LIKELY]` = koddan güçlü çıkarım, çalıştırmayla doğrulanmadı |
| Tarih | 06.12.2026 |

> **Hüküm:** Ekran “çalışıyor” görünüyor; fakat **yazma yolu üçe bölünmüş**. Parça işlemleri güvenli `IServiceJobCommandService.SaveAsync` üzerinden giderken, 8 durum butonu ve not ekleme doğrudan `AppDbContext`’e, teslim ise `ChangeStatusAsync`’e yazıyor; `paidAmount`/imza destekli `CompleteAsync` yalnız UI’dan erişilemeyen bir dalda kalıyor. Bu yüzden durum politikası, RBAC, transaction, stok rezervasyonu ve müşteri finansı aynı ekranda birbirinden kopuyor. Görsel taraf da temiz değil: 35 XAML satırında ham emoji, bağlanmamış tarih filtreleri, UI’sız `ClearFilters`, 500 kayıt tavanı ve `Ctrl+N/S/R/Esc` yok.

**Modül puanı: 44/100** — okunabilir ve hızlı açılan bir ekran; fakat **finansal bütünlük, durum tutarlılığı ve 500k ölçek** açısından güvenilir değil.

---

## 1. Modül Röntgeni & %100 Kontrol Envanteri

### 1.1 Dosya ve çağrı haritası

| Katman | Dosya | Rol |
|---|---|---|
| View | `KamatekCRM\Views\RepairListView.xaml` (746 satır) | Liste + detay + KPI + durum/parça/fotoğraf |
| Code-behind | `KamatekCRM\Views\RepairListView.xaml.cs` (15 satır) | Yalnız `InitializeComponent`; etkileşim yok |
| ViewModel | `KamatekCRM\ViewModels\RepairListViewModel.cs` (872 satır) | Tüm komutlar, filtre, yükleme |
| Yardımcı | `KamatekCRM\ViewModels\RepairStatusHelper.cs` | `RepairStatus` geçiş kontrolü |
| Durum politikası | `KamatekCrm.Application\Services\ServiceJobStatusPolicy.cs` | `JobStatus` geçişleri |
| Yazma servisi | `KamatekCrm.Infrastructure\Services\ServiceJobCommandService.cs` (2.595 satır) | Transaction, stok, rezervasyon, müşteri finansı |
| Varlıklar | `Shared\Models\ServiceJob.cs`, `ServiceJobHistory.cs`, `ERP\InventoryModels.cs` | İş, tarihçe, kalem, ürün |
| Yeni kayıt | `KamatekCRM\ViewModels\FaultTicketViewModel.cs` + `FaultTicketWindow.xaml` | Modal kabul formu |

**Kritik mimari gözlem:** `RepairListViewModel` içinde **`EventAggregator` aboneliği/publish’i yok**; `IServiceJobCommandService` yalnız parça ekleme/çıkarma, `CompleteJob` ve UI’dan erişilemeyen `RepairStatus.Delivered` dalında kullanılıyor. `UpdateStatusAsync`’in diğer 7 durumu ve `AddNoteAsync` doğrudan `AppDbContext` kullanıyor. `[VERIFIED]` (`RepairListViewModel.cs:390-439`).

### 1.2 Otomatik envanter — yöntem ve sayılar

PowerShell ile XAML ağacındaki şu etiketler tarandı:

`Button, ToggleButton, MenuItem, ComboBox, TextBox, CheckBox, DatePicker, DataGrid, ListView, ListBox, RadioButton, ItemsControl, KeyBinding, MouseBinding, GridSplitter, ScrollViewer`

Sonuç:

| Sınıf | Çalışma zamanı adedi | Not |
|---|---:|---|
| `Button` | **15** | 3 başlık/detay + 8 durum + not + parça ekle + parça sil + fotoğraf |
| `TextBox` | **4** | Arama, not, miktar, birim fiyat |
| `ComboBox` | **1** | Parça seçimi |
| `ListBox` | **1** | Ana tamir listesi |
| `RadioButton` | **10** | Durum çipleri (tek `DataTemplate`, 10 örnek) |
| `GridSplitter` | **1** | Liste/detay ayırıcı |
| `MouseBinding` | **1** | Fotoğraf karesine tıklama |
| `KeyBinding` | **0** | `Ctrl+N/S/R/Esc` yok |
| `ToggleButton` / `CheckBox` / `MenuItem` / `DatePicker` / `DataGrid` / `ListView` | **0** | Bu modülde yok |
| `ItemsControl` (etkileşimsiz veri yüzeyi) | **4** | Durum çipleri, tarihçe, parçalar, fotoğraflar |
| `ScrollViewer` (komut değil) | **2** | Çip şeridi + detay paneli |

**Toplam etkileşimli çalışma-zamanı öğesi: 33.** Aşağıdaki tabloda 15 buton, 4 metin kutusu, 1 combo, 1 liste, 10 radyo çipi, 1 splitter ve 1 fare bağlaması **tek tek** izlenmiştir. Atlanan kontrol yoktur.

### 1.3 %100 kontrol envanteri ve uçtan uca izleme

> `Durum` sütunu: **ÇALIŞIYOR** = normal yol tam; **KIRIK** = bağlama/komut/iş kuralı kırık; **EKSİK** = çalışıyor ama kritik doğrulama/özellik yok; **SESSİZ HATA** = kullanıcıya geri bildirim olmadan yutuyor.

| # | Satır | Kontrol & Etiket | Binding / Command + Parameter | VM karşılığı & CanExecute | Servis/DB yazımı | Gerçek durum | Kesin kök neden |
|---|---|---|---|---|---|---|---|
| C01 | 51 | `Button` “📋 Yeni Kayıt” | `CreateNewRepairCommand` | `CreateNewRepair` (`VM:778-786`), CanExecute yok | `FaultTicketWindow` modal; `SaveFaultTicket` doğrudan `AppDbContext` (`FaultTicketViewModel.cs:579-733`) | **EKSİK** | Yeni kayıt sonrası yalnız `RefreshAsync()` var; yeni ID seçilmiyor, kullanıcı kaydı listede kendisi arıyor. `[VERIFIED]` |
| C02 | 56 | `Button` “🔄” (Yenile) | `RefreshCommand` | `RefreshAsync` (`VM:655-707`), CanExecute yok; içeride `IsBusy` ise sessiz `return` | `ServiceJobs` + `Customer`, `Take(500)` | **SESSİZ HATA** | Yükleme sürerken tıklama hiçbir şey yapmıyor; buton disabled görünmüyor. `[VERIFIED]` |
| C03 | 325 | `Button` “🖨️ PDF” | `PrintTicketCommand` | `PrintTicket(object?)` (`VM:746-775`), CanExecute yok | `PdfService.GenerateServiceForm` + `Process.Start` | **ÇALIŞIYOR** | Kod yolu tam; ancak PDF yalnız müşteri + açıklama basıyor, parça/seri/fotoğraf/ücret yok (`PdfService.cs:872-942`). `[VERIFIED]` |
| C04 | 520 | `Button` “🔍 Arıza Tespiti” | `UpdateStatusCommand`, `RepairStatusHelper.Diagnosing` | `UpdateStatusAsync(RepairStatus?)` (`VM:357-460`), CanExecute yok | **Doğrudan `AppDbContext`**: `ServiceJobs.FindAsync`, `SaveChangesAsync` | **KIRIK** | `IServiceJobCommandService` atlanıyor; RBAC, `ServiceJobStatusPolicy`, transaction, rezervasyon ve müşteri finansı yok. `[VERIFIED]` |
| C05 | 524 | `Button` “📦 Parça Bekliyor” | `UpdateStatusCommand`, `WaitingForParts` | aynı | Doğrudan DB; `job.Status = InProgress` | **KIRIK** | RepairStatus “Parça Bekliyor” yazılıyor ama JobStatus `WaitingForParts` değil `InProgress` oluyor; diğer modüllerin parça filtreleri bunu görmüyor. `[VERIFIED]` (`VM:402-404`) |
| C06 | 528 | `Button` “🏭 Fabrikaya Gönder” | `UpdateStatusCommand`, `SentToFactory` | aynı | Doğrudan DB | **KIRIK** | “Fabrikadan Geldi” butonu yok; `ReturnedFromFactory` filtre çiplerinde de yok. Gönderilen iş geri alınamıyor. `[VERIFIED]` |
| C07 | 532 | `Button` “🔧 Tamire Başla” | `UpdateStatusCommand`, `InRepair` | aynı | Doğrudan DB | **KIRIK** | Aynı bypass; durum geçişi serbest, iş kuralları devre dışı. `[VERIFIED]` |
| C08 | 537 | `Button` “✔️ Test” | `UpdateStatusCommand`, `Testing` | aynı | Doğrudan DB | **KIRIK** | Aynı bypass; test/teslim arasında zorunlu kontrol yok. `[VERIFIED]` |
| C09 | 541 | `Button` “✅ Teslimata Hazır” | `UpdateStatusCommand`, `ReadyForPickup` | aynı | Doğrudan DB; `CompletedDate` yazılmıyor | **KIRIK** | “Hazır” durumu JobStatus’a yansımıyor (`InProgress`), müşteriye bildirim/teslim izni yok. `[VERIFIED]` |
| C10 | 546 | `Button` “🚗 Teslim Edildi” | `CompleteJobCommand` | `CompleteJobAsync` (`VM:539-570`) | `ChangeStatusAsync(JobStatus.Completed)` | **KIRIK** | Yeni kayıt `Pending` olduğu için `ServiceJobStatusPolicy` `Pending → Completed` geçişini reddeder; ayrıca `JobDelivery`/tahsilat/teslim imzası oluşmaz. `[VERIFIED]` (`FaultTicketViewModel.cs:685`; `ServiceJobStatusPolicy.cs:21,26,29`) |
| C11 | 550 | `Button` “❌ İade/Hurda” | `UpdateStatusCommand`, `Unrepairable` | aynı | `job.Status = Cancelled`; rezervasyonlar serbest bırakılmıyor | **KIRIK** | İptalde aktif `StockReservation` kayıtları `IsActive=true` kalıyor; `IsStockReserved` temizlenmiyor, neden/onay alınmıyor. `[VERIFIED]` (`VM:403-404`) |
| C12 | 568 | `Button` “📝 Not Ekle” | `AddNoteCommand` | `AddNoteAsync` (`VM:463-468`) | `UpdateStatusAsync(SelectedJob.RepairStatus)` | **KIRIK** | Not eklemek durum değiştiriyor: aynı durumdan `UpdateStatusAsync` çağrılıp `job.Status=InProgress` yazılıyor; tarihçeye “X → X” düşüyor. Teslim edilmiş işte tamamlama dalını yeniden çalıştırıyor. `[VERIFIED]` |
| C13 | 607 | `Button` “➕” (parça ekle) | `AddItemToJobCommand` | `AddItemToJobAsync` (`VM:470-509`), CanExecute yok | `SaveAsync` → transaction, stok doğrulama, rezervasyon | **EKSİK** | Normalde çalışıyor; negatif/sıfır miktar `validItems` filtresinde sessizce düşüyor, negatif fiyat kabul ediliyor, tamamlanmış işte parça değişimi engellenmiyor. `[VERIFIED]` (`ServiceJobCommandService.cs:57-59,164-170`) |
| C14 | 645 | `Button` “🗑” (parça sil, şablon) | `RemoveItemFromJobCommand`, `CommandParameter="{Binding}"` | `RemoveItemFromJobAsync` (`VM:511-539`) | `SaveAsync` eski kalemleri fiziksel siler | **EKSİK** | Onay yok; tamamlanmış/stok düşülmüş işte de çalışıyor; silinen kalemin denetim izi yalnız “İş emri güncellendi.” `[VERIFIED]` |
| C15 | 709 | `Button` “+ Fotoğraf Ekle” | `AddPhotoCommand` | `AddPhotoAsync` (`VM:575-626`) | Dosya kopyalama + doğrudan `ServiceJobs.PhotoPathsJson` | **EKSİK** | Fotoğraf DB’ye ek tablo olarak değil, yerel mutlak yol olarak yazılıyor; hash/thumbnail/çekim zamanı/kanıt türü yok, silme temizliği yok. `[VERIFIED]` |
| I01 | 190 | `ListBox` ana liste | `ItemsSource=FilteredRepairJobs`, `SelectedItem=SelectedDisplayItem` | `SelectedDisplayItem` setter (`VM:99-112`) | `LoadFullJobAsync` (`VM:259-282`) | **EKSİK** | Hızlı seçimde eski async yükleme yeni seçimi ezebilir; iptal/nesil kontrolü yok. `[LIKELY]` |
| I02 | 726 | `Border` fotoğraf karesi | `MouseBinding LeftClick` → `OpenPhotoCommand`, `CommandParameter="{Binding}"` | `OpenPhoto(string?)` (`VM:626-636`) | `Process.Start` | **EKSİK** | Dosya yoksa sessizce hiçbir şey yapmıyor; hata toast’ı yok. `[VERIFIED]` |
| T01 | 134 | `TextBox` arama | `SearchText`, `UpdateSourceTrigger=PropertyChanged` | `SearchText` setter (`VM:43-51`); `FilterRepairJobs` (`VM:709-728`) | Yalnız `ICollectionView.Refresh` | **EKSİK** | `ToLower()` kültür duyarlı; “İ/ı” aramasında Türkçe eşleşme bozulabilir. Telefon/açıklama aranmıyor, debounce yok. `[VERIFIED]` / `[LIKELY]` kültür etkisi |
| T02 | 563 | `TextBox` not | `NewNoteText`, `UpdateSourceTrigger=PropertyChanged` | `NewNoteText` (`VM:173-174`) | `ServiceJobHistory.TechnicianNote` | **EKSİK** | `MaxLength` yok; model 500 karakter (`ServiceJobHistory.cs:23-25`), aşınca ham DB hatası toast’a düşer. `[LIKELY]` |
| T03 | 597 | `TextBox` miktar | `QuantityToAdd`, `UpdateSourceTrigger=PropertyChanged` | `int` (`VM:183-184`) | `ServiceJobItem.QuantityUsed` | **EKSİK** | Negatif/0 doğrulanmıyor; servis `>0` olmayanı sessizce atıyor. Sayı dışı girişte WPF doğrulama hatası görünür ama açıklama yok. `[VERIFIED]` |
| T04 | 602 | `TextBox` birim fiyat | `UnitPriceToAdd`, `StringFormat=N2` | `decimal` (`VM:185-186`) | `ServiceJobItem.UnitPrice` | **EKSİK** | Negatif fiyat engellenmiyor; `UpdateSourceTrigger` yok (varsayılan `LostFocus`), yazarken toplam güncellenmiyor. `[VERIFIED]` |
| CB01 | 592 | `ComboBox` parça | `ItemsSource=Products`, `SelectedItem=SelectedProductToAdd`, `DisplayMemberPath=ProductName` | `SelectedProductToAdd` (`VM:177-182`) | Seçimde `UnitPriceToAdd = SalePrice` | **EKSİK** | Tüm ürünler yükleniyor; stokta olmayan/0 stoklu ürünler de seçilebiliyor, stok rozeti yok. `[VERIFIED]` |
| R01 | 156-184 | `RadioButton` “📋 Tümü” | `SelectStatusFilterCommand`, `Parameter=null` | `SelectedStatus=null` (`VM:731-734`) | Filtre | **EKSİK** | `IsChecked` bağlı değil; ilk açılışta hiçbir çip seçili görünmüyor, “Tümü” aktif olduğu halde görsel olarak belirsiz. `[VERIFIED]` |
| R02 | 156-184 | “📝 Kayıt Açıldı” | `Registered` | aynı | Filtre | **EKSİK** | Aynı `IsChecked` sorunu; seçili çipin metni `ThemeForeground` kalıyor. `[VERIFIED]` |
| R03 | 156-184 | “🔍 Arıza Tespiti” | `Diagnosing` | aynı | Filtre | **EKSİK** | Aynı. |
| R04 | 156-184 | “📦 Parça Bekleniyor” | `WaitingForParts` | aynı | Filtre | **EKSİK** | Aynı. |
| R05 | 156-184 | “🏭 Fabrikada” | `SentToFactory` | aynı | Filtre | **EKSİK** | Aynı. |
| R06 | 156-184 | “🔧 Tamir Sürüyor” | `InRepair` | aynı | Filtre | **EKSİK** | Aynı. |
| R07 | 156-184 | “✔️ Test Aşaması” | `Testing` | aynı | Filtre | **EKSİK** | Aynı. |
| R08 | 156-184 | “✅ Teslimata Hazır” | `ReadyForPickup` | aynı | Filtre | **EKSİK** | Aynı. |
| R09 | 156-184 | “🚗 Teslim Edildi” | `Delivered` | aynı | Filtre | **EKSİK** | Aynı. |
| R10 | 156-184 | “❌ İade/Hurda” | `Unrepairable` | aynı | Filtre | **EKSİK** | Aynı. |
| G01 | 117 | `GridSplitter` | `PersistentGridSplitterBehavior.LayoutKey="RepairList.ListDetail"` | Code-behind yok, attached behavior | `UserLayoutPersistenceService` | **ÇALIŞIYOR** | Sürükleme genişliklerini kaydeder/geri yükler; ancak sağ `*` kolonu piksel genişliğine çevrildiği için pencere yeniden boyutlanınca esnekliğini kaybeder. `[VERIFIED]` (`PersistentGridSplitterBehavior.cs:80-92`) |

**Envanter sonucu:** 33/33 kontrol izlendi. **Kırık veya eksik olmayan yalnız C03 (PDF), G01 (splitter) ve kısmen C13/C14’ün mutlu yolu.** `ToggleButton`, `CheckBox`, `DatePicker`, `DataGrid`, `ListView`, `KeyBinding` bu modülde hiç yok; dolayısıyla “kontrol var ama bağlanmamış” değil, **özellik hiç yok**.

### 1.4 Envanterde görünen sessiz boşluklar

| Boşluk | Kanıt |
|---|---|
| Tarih filtreleri VM’de var, UI’da yok | `StartDate`/`EndDate` (`VM:63-81`) hiçbir XAML satırına bağlı değil. `[VERIFIED]` |
| “Temizle” komutu var, butonu yok | `ClearFilters` (`VM:737-743`) XAML’de yok; arama/filtre sıfırlama için `×` yok. `[VERIFIED]` |
| 5 durum çipte yok | `ReturnedFromFactory`, `Pending`, `InProgress`, `Completed`, `Cancelled` `StatusOptions`’ta yok (`VM:640-652`). `[VERIFIED]` |
| Sıralama UI’sı yok | Yalnız sabit `OrderByDescending(CreatedDate)` (`VM:668`); `SortDescription` yok. `[VERIFIED]` |
| Sayfalama yok | `Take(500)` (`VM:669`); `Skip`, toplam `CountAsync`, sayfa numarası yok. `[VERIFIED]` |
| Klavye kısayolu yok | XAML’de `KeyBinding` 0; `Ctrl+N/S/R/Esc` çalışmaz. `[VERIFIED]` |
| Ham emoji var | 35 XAML satırında emoji/dingbat: `RepairListView.xaml:40,51,56,71,91,100,138,278,303,325,352,360,371,380,390,415,424,434,443,454,473,516,520,524,528,532,537,541,546,550,568,580,607,645,707`. `[VERIFIED]` |
| Tabular sayı yok | `Typography.NumeralAlignment` bu dosyada 0. `[VERIFIED]` |
| Erişilebilirlik adı yok | 4 `TextBox` ve ikon butonlarında `AutomationProperties.Name` yok. `[VERIFIED]` |

---

## 2. Altı Zorunlu Akış İzleme

### 2.1 Akış 1 — İlk açılış (0 kayıt + başlangıç filtreleri)

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | VM kurulur, başlangıç filtreleri `null` | `_searchText=""`, `_selectedStatus=null`, `_startDate/_endDate=null` (`VM:34-37`) | ✅ |
| 2 | Durum çipleri hazırlanır | `InitializeStatusOptions()` (`VM:210,640-652`) | ✅ 10 seçenek |
| 3 | Ürünler yüklenir | `LoadProductsAsync` (`VM:239-257`) | ✅ |
| 4 | İlk veri yüklenir | `InitializeAsync` → `RefreshAsync` (`VM:231-235`) | ✅ |
| 5 | 0 kayıtta boş durum mesajı | Liste boşsa XAML’de `ItemsControl`/`TextBlock` boş durum yok (`XAML:190-269`) | ❌ **EKSİK** — bomboş liste; yalnız sağda “listeden iş seçin” var |
| 6 | Başlangıç filtre durumu görünür | `RadioButton.IsChecked` bağlı değil | ❌ **KIRIK** — “Tümü” aktif ama işaretsiz |
| 7 | KPI’lar doğru | `TotalCount` filtrelenmiş görünüm; `PendingCount` `Registered+WaitingForParts`; `DeliveredCount` `Delivered+ReadyForPickup` (`VM:83-86`) | ⚠️ **EKSİK** — farklı kapsamlar; “TESLİM” teslim edilmemiş “Teslimata Hazır”ı da sayıyor |

**Sonuç:** İlk açılış teknik olarak çalışır; **0 kayıt deneyimi yok**, filtre durumu görünmüyor, KPI kapsamları tutarsız. `[VERIFIED]`

### 2.2 Akış 2 — Yeni kayıt → DB → listede anında seçili görünme

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | “Yeni Kayıt” modal açar | `CreateNewRepair` → `FaultTicketWindow.ShowDialog` (`VM:778-786`) | ✅ |
| 2 | Kayıt transaction içinde yazılır | `FaultTicketViewModel.SaveFaultTicket` → `ctx.ExecuteInTransactionAsync` (`:626-733`) | ✅ |
| 3 | UTC zaman + zorunlu alanlar | `CreatedDate=DateTime.UtcNow` (`:688`), `Status=Pending`, `RepairStatus=Registered` (`:685-686`) | ⚠️ **`Title` atanmıyor** (`ServiceJob.cs:17-19`, DB `NOT NULL`); boş string kabul edilir `[VERIFIED]` / `[LIKELY]` |
| 4 | Tarihçe oluşur | `FaultTicketViewModel` içinde `ServiceJobHistories.Add` **yok** | ❌ **KIRIK** — yeni işin “İş Akışı Geçmişi” boş açılır. `[VERIFIED]` |
| 5 | Müşteri sayacı bir kez artar | `TotalPurchaseCount += 1` (`:701`) | ❌ **KIRIK** — tamamlamada `ApplyCustomerCompletionAsync` tekrar `+1` yapıyor (`ServiceJobCommandService.cs:2248`) → **çift sayım** |
| 6 | Listede anında seçili görünür | `ShowDialog()==true` → yalnız `await RefreshAsync()` (`VM:782-785`) | ❌ **KIRIK** — yeni ID seçilmiyor; `SelectedDisplayItem` eski/null kalıyor. `[VERIFIED]` |
| 7 | Listede görünür | `RefreshAsync` `WorkOrderType.Repair` + `Take(500)` | ✅ son 500 içindeyse görünür |

**Sonuç:** Kayıt DB’ye gidiyor; fakat **tarihçesiz, başlıksız, çift müşteri sayacıyla** ve **seçilmeden** listeye dönüyor. `[VERIFIED]`

### 2.3 Akış 3 — Kayıt seçme → detay → düzenleme → kapatıp yeniden açma

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | Seçim detayı yükler | `SelectedDisplayItem` setter → `LoadFullJobAsync` (`VM:99-112`) | ✅ |
| 2 | Müşteri + iş + tarihçe + parça + fotoğraf | `LoadFullJobAsync` (`VM:259-282`) | ✅ |
| 3 | Gereksiz veri yüklenmez | `.Include(Customer).ThenInclude(c => c.ServiceJobs)` (`VM:266-269`) | ❌ **EKSİK** — müşterinin **tüm işleri** yükleniyor, VM bunları kullanmıyor; müşteri başına binlerce kayıtta bellek/CPU israfı |
| 4 | Detayda düzenleme | Yalnız parça/not/fotoğraf/durum; müşteri, cihaz, arıza, işçilik, iskonto, fiyat **read-only** | ❌ **EKSİK** — “Düzenle” komutu/alanı yok |
| 5 | Değişiklik kalıcı | Parça `SaveAsync`; not/durum doğrudan DB; fotoğraf doğrudan DB | ⚠️ **KIRIK** — yazma yolları tutarsız |
| 6 | Kaydedilmemiş değişiklik uyarısı | `IsDirty` / `ConfirmClose` / `Closing` **yok** | ❌ **KIRIK** — yazılan not veya seçim değişince sessizce kaybolur (`SelectedJob` setter `NewNoteText=""`, `VM:123`) |
| 7 | Sekme kapatılıp yeniden açılınca kalıcı | Parçalar/notlar DB’de; form alanları yok | ✅ kaydedilenler kalıcı; ❌ kaydedilmeyenler kayıp |
| 8 | Hızlı seçim yarışı | Her seçimde fire-and-forget `LoadFullJobAsync` (`VM:107`) | ❌ **LIKELY** — yavaş istek sonra dönerse yanlış müşteri detayı gösterebilir; `CancellationToken`/sürüm yok |

**Sonuç:** Detay zengin; fakat **gerçek düzenleme yok**, kirli durum koruması yok, seçim yarışı açık. `[VERIFIED]` / `[LIKELY]`

### 2.4 Akış 4 — Arama + filtre + temizle (`×`) + sıralama + 500k sayfalama/sayaç

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | Arama anında filtreler | `SearchText` setter → `FilteredRepairJobs.Refresh()` (`VM:43-51`) | ✅ |
| 2 | Arama alanları | Seri, model, marka, müşteri, ticket (`VM:717-724`) | ⚠️ Telefon/açıklama yok; `ToLower()` kültür duyarlı |
| 3 | Durum filtresi | `SelectStatusFilter` (`VM:731-734`) | ✅ filtre çalışır; ❌ 5 durum eksik, ilk seçim görünmez |
| 4 | Tarih filtresi | `StartDate`/`EndDate` (`VM:63-81`) | ❌ **UI yok** — ölü kod |
| 5 | Temizle (`×`) | `ClearFilters` (`VM:737-743`) | ❌ **UI yok** — ölü komut |
| 6 | Sıralama | Sabit `OrderByDescending(CreatedDate)` (`VM:668`) | ❌ kullanıcı sıralaması yok |
| 7 | 500k sayfalama | `Take(500)` (`VM:669`), `Skip` yok | ❌ **KIRIK** — 501. ve sonrası erişilemez |
| 8 | Doğru toplam/sayaç | `TotalCount = FilteredRepairJobs.Count` (`VM:83`); DB `CountAsync` yok | ❌ **KIRIK** — “Toplam” en fazla 500 gösterir; 500k’da yanlış |
| 9 | KPI tutarlılığı | `TotalCount` filtreli; diğer KPI’lar `AllRepairJobs` global (`VM:83-86`) | ❌ filtre seçilince “TOPLAM” değişir, “BEKLEYEN/TAMİRDE/TESLİM” değişmez |
| 10 | 500k sorgu performansı | `WorkOrderType`, `CreatedDate` ayrı indeksler (`AppDbContext.cs:443-444`); bileşik indeks yok | ⚠️ **LIKELY** — `WorkOrderType + CreatedDate DESC` için ideal indeks yok; büyük tabloda sort/scan |

**Sonuç:** Arama ve durum filtresi çalışır; **tarih filtresi, temizleme, sıralama ve sayfalama yok**; sayaç yanıltıcı. `[VERIFIED]`

### 2.5 Akış 5 — Durum değişimi / silme / iptal → EventAggregator ile diğer sekmeler

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | Durum butonu servis üzerinden gider | `UpdateStatusAsync` doğrudan `AppDbContext` (`VM:390-439`) | ❌ **KIRIK** — `IServiceJobCommandService`, RBAC, transaction, stok yok |
| 2 | Durum politikası uygulanır | `RepairStatusHelper.CanTransition` yalnız 3 kural (`RepairStatusHelper.cs:24-47`); `ServiceJobStatusPolicy` atlanıyor | ❌ **KIRIK** — `Registered → ReadyForPickup` gibi atlamalar serbest |
| 3 | `JobStatus` doğru eşlenir | `Unrepairable→Cancelled`, diğerleri `InProgress` (`VM:402-404`) | ❌ **KIRIK** — `WaitingForParts`, `SentToFactory`, `ReadyForPickup` JobStatus’a yansımıyor |
| 4 | Teslimde stok/finans/tarihçe | UI `CompleteJob` → `ChangeStatusAsync(Completed)` (`VM:546-549`); `paidAmount`/`paymentMethod` destekli `CompleteAsync` yalnız `RepairStatus.Delivered` dalında (`VM:367-388`) | ❌ **KIRIK** — yeni iş `Pending→Completed` reddedilir; UI zengin tamamlama yolunu hiç çağırmıyor; `JobDelivery`/tahsilat/imza yok |
| 5 | İptalde rezervasyon serbest | `Unrepairable` doğrudan DB; rezervasyonlara dokunmuyor | ❌ **KIRIK** — 30 gün boyunca stok kilitli kalır (`StockReservation.ExpiresAt`, `SynchronizeReservationsAsync:1995`) |
| 6 | Silme | UI’da silme butonu yok; `DeleteAsync` servisi var (`ServiceJobCommandService.cs:1729-1785`) | ❌ **EKSİK** — kullanıcı silemiyor; “İade/Hurda” ile karıştırılıyor |
| 7 | Diğer sekmeler tazelenir | `RepairListViewModel` `EventAggregator` publish/subscribe etmiyor | ❌ **KIRIK** — açık diğer sekmeler bayat kalır (`WorkstationDataChangedEvent` yalnız başka VM’lerde) |
| 8 | Liste satırı anında güncellenir | `RepairJobDisplayItem` `INotifyPropertyChanged` uygulamıyor (`VM:793-856`); yalnız `FilteredRepairJobs.Refresh()` | ❌ **LIKELY** — sanal listede satır durumu eski kalabilir; tam refresh gerekir |
| 9 | Çift tıklama koruması | `UpdateStatusCommand`/`AddNoteCommand` CanExecute yok, `IsBusy` yok | ❌ **KIRIK** — hızlı çift tıklama yinelenen tarihçe/aktivite üretebilir |
| 10 | Müşteri aktivitesi doğru türde | `Type = newStatus == Delivered ? ServiceJobCompleted : ServiceJobCreated` (`VM:432`) | ❌ **KIRIK** — “Arıza Tespiti”, “Tamire Başla” gibi her adım `ServiceJobCreated` olarak yazılır |

**Sonuç:** Durum değişimi “çalışıyor” gibi görünse de **üç ayrı yazma yolu** var (doğrudan DB, `SaveAsync`, `ChangeStatusAsync`); zengin `CompleteAsync` UI’dan erişilemiyor, iptal stok kilidi bırakıyor, teslim yeni kayıtta kilitleniyor, sekmeler senkron değil. `[VERIFIED]`

### 2.6 Akış 6 — `1366×768` + 200 px sol menü + iki tema + tabular + emoji + klavye

| Adım | Beklenen | Kod kanıtı | Sonuç |
|---|---|---|---|
| 1 | 1366 genişlikte 200 px menü | `SidebarWidth = 200` (`MainContentViewModel.cs:80`), kolon `Width="{Binding SidebarWidth}"` (`MainContentView.xaml:170`) | ✅ 1366’da içerik ≈1166 px; sol liste 380 + splitter + detay ≈782 px |
| 2 | 1366×768’de dikey sığma | `MainWindow` 720 yüksek (`MainWindow.xaml:11`); içerik 684 px; detay `ScrollViewer` | ✅ 100% DPI’da sığar; ⚠️ 125% DPI’da 660 px’lik `FaultTicketWindow` dikey taşar `[LIKELY]` |
| 3 | Minimum genişlikte kullanılabilirlik | `MainWindow.MinWidth=960`; 200 menü sonrası içerik 760, sol liste 380 → detay 376; detay iç padding 24×2 → 328 | ⚠️ **LIKELY** — 3 kolonlu müşteri başlığı ve müşteri profil grid’i sıkışır; yatay kaydırma yok |
| 4 | `PremiumLight` kontrast | `ThemePrimary=#1D4ED8`, `ThemeForeground=#0F172A`; seçili çip arka planı `ThemePrimary`, yazı `ThemeForeground` (`XAML:169-176`) | ❌ **KIRIK** — koyu lacivert yazı mavi zeminde ≈**2.66:1**; 11 px için 4.5:1 gerekir |
| 5 | `MidnightDark` kontrast | `ThemeSuccess=#4ADE80`, `TextOnPrimary=#FFFFFF`; “Teslim Edildi” butonu (`XAML:546-549`); seçili çip `ThemePrimary=#3B82F6` + `ThemeForeground=#F1F5F9` (`XAML:169-176`) | ❌ **KIRIK** — açık yeşil zemin + beyaz yazı ≈**1.74:1** (“İade/Hurda” `#F87171` + beyaz ≈**2.77:1**); seçili çip yazısı ≈**3.36:1** |
| 6 | Durum rozetleri tema uyumlu | `StatusColor`/`StatusBgColor` sabit hex (`VM:827-855`) | ❌ **KIRIK** — açık temada 15% tint üzerinde: `#9E9E9E` ≈**2.37:1**, `#FF9800` ≈**1.92:1**, `#8BC34A` ≈**1.89:1**, `#4CAF50` ≈**2.42:1**; koyu temada çoğu geçer ama `#F44336` ≈**4.05:1** ile 4.5 sınırının altında |
| 7 | Tabular sayı | `Typography.NumeralAlignment` yok | ❌ **EKSİK** — fiyat/sayaç/süre rakamları titrer |
| 8 | Sıfır ham emoji | 35 satırda emoji | ❌ **KIRIK** — fonta bağlı tofu riski, tema rengi almaz |
| 9 | Klavye `Ctrl+N/S/R/Esc` | `KeyBinding` 0 | ❌ **EKSİK** — hiçbiri çalışmaz |
| 10 | Erişilebilir odak/etiket | `AutomationProperties.Name` 0; not/miktar/fiyat etiketsiz | ❌ **EKSİK** |

**Sonuç:** 1366×768’de 100% DPI’da geometri büyük ölçüde oturuyor; **kontrast, emoji, tabular ve klavye** kurumsal standartta değil. `[VERIFIED]` / `[LIKELY]`

---

## 3. Veritabanı, 500k Ölçek, Kapanış & Tema Kusurları

### 3.1 P0 — Veri ve finans bütünlüğü

| # | Dosya:Satır | Kusur | Etki | Kök neden | Cerrahi çözüm |
|---|---|---|---|---|---|
| P0-01 | `RepairListViewModel.cs:357-460` | 8 durum butonu `IServiceJobCommandService`’i atlıyor | RBAC yok; transaction yok; stok/rezervasyon/finans yok; `ModifiedBy` yok | UI doğrudan `AppDbContext` kullanıyor | Servise `ChangeRepairStatusAsync` ekle; UI yalnız onu çağırsın; doğrudan `ctx.ServiceJobs.Update` kaldırılsın |
| P0-02 | `VM:540-570`, `VM:189-190`; `ServiceJobCommandService.cs:2216-2251` | Tamir işinde `TotalAmount` hesaplanmıyor; tamamlamada 0 kalıyor | Parça+işçilik olan işte **alacak kaydı oluşmaz**, `TotalSpent`/loyalty 0 kalır | Tamamlamadaki geri dönüş yalnız kabul edilmiş teklifi veya **montaj** malzemelerini topluyor; tamir `ServiceJobItems` + `LaborCost` hesaba katılmıyor | `SaveAsync`/tamamlama içinde `TotalAmount = clamp(repairItems + labor + tax - discount)`; `FinancialCalculator` kullan; tamamlamada 0 ise tamamlamayı blokla veya açık onay al |
| P0-03 | `FaultTicketViewModel.cs:685-686`; `ServiceJobStatusPolicy.cs:21,26,29` | Yeni iş `Pending`; “Teslim Edildi” `Completed` ister | Yeni kayıtta ilk teslim denemesi **“Bekliyor → Tamamlandı geçilemez”** ile düşer | UI iş akışını atlayıp doğrudan `Completed` çağırıyor | `JobStatus.InProgress`’e geçişi servis yönetsin; `CompleteDeliveryAsync` kullan; teslim ön koşullarını UI’da göster |
| P0-04 | `VM:470-539`; `ServiceJobCommandService.cs:164-170,2015-2060` | Tamamlanmış/stok düşülmüş işte parça ekle/sil açık | `IsStockDeducted=true` iken kalemler değişir; stok yeterliyse yeniden rezervasyon oluşur, değilse yanıltıcı “yeterli stok yok” hatası verir | `SaveAsync` içinde `IsStockDeducted`/`Completed` guard’ı yok; stok doğrulaması bu durumu özel ele almıyor | `IsStockDeducted` ya da `Completed` ise parça düzenlemeyi reddet; düzeltme için iade/telafi akışı |
| P0-05 | `VM:403-404` (“İade/Hurda”) | İptalde rezervasyonlar serbest bırakılmıyor | Stok 30 gün kilitli; başka işlere rezerve edilemiyor | Doğrudan DB; `ChangeStatusCoreAsync`’in `Cancelled` dalı atlanıyor | `ChangeStatusAsync(JobStatus.Cancelled)` kullan; `IsActive=false`, `IsStockReserved=false` |
| P0-06 | `VM:655-707` | `Take(500)`, DB toplamı yok | 500k’da eski kayıtlar erişilemez; “Toplam” yanlış | Sayfalama tasarlanmamış | Keyset/offset sayfalama + `CountAsync`; sayaçları SQL’den al |
| P0-07 | `VM` geneli; `FaultTicketViewModel.cs:769` | `EventAggregator` publish/subscribe yok | Açık sekmeler ve dashboard bayat | Modül kendi başına yaşıyor | `WorkstationDataChangedEvent("ServiceJob", id)` publish; `OnWorkstationDataChanged` ile refresh |
| P0-08 | `VM:463-468` | “Not Ekle” durum değiştiriyor | Not, işi gizlice `InProgress` yapıyor; tarihçe “X→X” | `AddNoteAsync` → `UpdateStatusAsync(SelectedJob.RepairStatus)` | Ayrı `AddJobNoteAsync`; yalnız `ServiceJobHistory` ekle, durum/finans dokunma |
| P0-09 | `FaultTicketViewModel.cs:696-703` + `ServiceJobCommandService.cs:2246-2248` | `TotalPurchaseCount` iki kez artıyor | Müşteri “İŞLEM SAYISI” şişer | Kabulde +1, tamamlamada +1 | Kabulde yalnız `LastInteractionDate`; sayacı tamamlamada artır |
| P0-10 | `VM:429-437` (`Type = ... ? ServiceJobCompleted : ServiceJobCreated`) | Teslim dışındaki her durum değişikliği `ServiceJobCreated` aktivitesi yazıyor | Müşteri zaman çizelgesinde “yeni iş” gibi görünür; kampanya/segment analizi bozulur | Aktivite türü `RepairStatus`’a göre eşlenmiyor; yalnız `Delivered` özel | `RepairStatus → ActivityType` haritası; durum değişimine `ServiceJobStatusChanged` türü ekle |
| P0-11 | `VM:367-388` vs `VM:546-549` | İki ayrı tamamlama yolu; UI zengin olanı kullanmıyor | “Teslim Edildi” ödeme/imza parametresiz `ChangeStatusAsync(Completed)` çağırıyor; `paidAmount`/`paymentMethod` destekli `CompleteAsync` yalnız UI’dan erişilemeyen `RepairStatus.Delivered` dalında kalıyor | UI butonu `CompleteJobCommand`’a bağlı; `Delivered` dalı hiç tetiklenmiyor | Tek `CompleteDeliveryAsync`; ödeme, imza ve `JobDelivery` zorunlu parametre |

### 3.2 P1 — 500k, kapanış, tutarlılık

| # | Dosya:Satır | Risk | Etki | Çözüm |
|---|---|---|---|---|
| P1-01 | `VM:266-269` | `Customer.ServiceJobs` tümüyle yükleniyor, kullanılmıyor | Müşteri başına binlerce işte detay açılışı yavaşlar | `ThenInclude` kaldır; yalnız müşteri scalar alanları |
| P1-02 | `VM:99-112`, `VM:259-282` | Seçim yarışı; eski async yanıtı yeni seçimi ezer | Yanlış müşteri/iş detayı | `CancellationTokenSource` + `selectedId` sürüm kontrolü |
| P1-03 | `VM:123`; XAML geneli | `NewNoteText` seçim değişince sessizce sıfırlanıyor; `IsDirty` yok | Yazılan not kaybolur | `IsDirty` + sekme kapanışında onay |
| P1-04 | `VM:83-86` | KPI kapsamları tutarsız | Filtreli “TOPLAM” ile global “TESLİM” yan yana | Tüm KPI’ları aynı filtre kapsamından veya DB aggregate’ten üret |
| P1-05 | `VM:824`; `ServiceJob.cs` | `Pending`, `InProgress`, `Completed`, `Cancelled` için Türkçe karşılık yok | Liste “InProgress/Pending” gibi ham enum gösterir | Eksik `switch` dallarını ekle; enum’u tek display helper’a taşı |
| P1-06 | `VM:640-652` | `ReturnedFromFactory` ne çipte ne butonda | Fabrikadan dönen iş görünmez/ilerletilemez | Çip + “Fabrikadan Geldi” butonu ekle |
| P1-07 | `VM:827-855` | Her `StatusColor` çağrısında yeni `BrushConverter` + brush | 500 satırda gereksiz allocation | Statik `Frozen` brush sözlüğü; tema fırçalarına bağla |
| P1-08 | `ServiceJobHistory.cs:15`; `XAML:502,437` | UTC tarihler `ToLocalTime()` yapılmadan gösteriliyor | Türkiye’de 3 saat geri görünür | `DateTime.ToLocalTime()` converter veya VM’de dönüştür |
| P1-09 | `ServiceJobHistory` oluşturma | Yeni kayıtta tarihçe yok | Zaman çizelgesi boş; kanıt zinciri kopuk | `FaultTicketViewModel` içinde “Created” history ekle |
| P1-10 | `ServiceJob.cs:17-19`; `FaultTicketViewModel.cs:668-691` | `Title` atanmıyor | PDF/diğer listelerde boş başlık; `NOT NULL` ihlali riski | `Title = $"{marka} {model} - {kısa arıza}"` |
| P1-11 | `VM:189-190` | `GrandTotal` KDV’siz, negatife açık | Görünen tutar DB/finansla uyuşmaz | `TaxAmount` ekle, `Math.Max(0,...)`, `FinancialCalculator.RoundMoney` |
| P1-12 | `VM:486` / `ServiceJobCommandService.cs:57-59` | Negatif/sıfır miktar sessizce düşüyor | Kullanıcı “eklendi” sanır | UI doğrulaması + servis hatası; miktar/fiyat aralığı |
| P1-13 | `VM:590-615` | Fotoğraf mutlak yerel yol; hash/kanıt metadata yok | Makine değişince kırılır; aylar sonra kanıt zayıf | Evidence tablosu + göreli yol + SHA-256 + thumbnail |
| P1-14 | `VM:575-626` | Fotoğraf ekleme RBAC’siz doğrudan DB | Yetkisiz kanıt değişimi | Servis + `ManageServiceJobs`/`EditEvidence` izni |
| P1-15 | `XAML:40-707` | 35 satır ham emoji | Tofu, tutarsız görsel dil | `ui:SymbolIcon`/vektör `Path` |
| P1-16 | `XAML:169-176`; tema dosyaları | Seçili çip ve yeşil/kırmızı buton kontrastı | Okunamaz metin | `TextOnPrimary` yerine tema bazlı `OnAccent`; çip yazısını beyaz yap |
| P1-17 | `XAML:117-119`; helper | Splitter sağ `*` kolonu piksel yapıyor | Pencere yeniden boyutlanınca detay esnemiyor | Yalnız sol kolonu kaydet; sağ `*` kalsın |
| P1-18 | `XAML` geneli | `Ctrl+N/S/R/Esc`, `AutomationProperties.Name` yok | Klavye/erişilebilirlik yok | `InputBindings` + erişilebilir adlar |

### 3.3 Veritabanı şema notları

| Konu | Kanıt | Değerlendirme |
|---|---|---|
| Soft delete | Global `HasQueryFilter` (`AppDbContext.cs:146-159`) | ✅ Silinen işler listeden düşer |
| Concurrency | PostgreSQL `xmin` (`AppDbContext.cs:179-188`) | ✅ İyi; yine de UI bunu kullanıcıya anlatmıyor |
| Indeksler | `CustomerId`, `Status`, `RepairStatus`, `WorkOrderType`, `CreatedDate`, `ScheduledDate`, `NextFollowUpUtc` ayrı ayrı (`AppDbContext.cs:438-446`) | ⚠️ Liste sorgusu için `(WorkOrderType, CreatedDate DESC)` bileşik indeks yok |
| Transaction | `SaveAsync`/`ChangeStatus` `Serializable` (`DbContextTransactionExtensions.cs:12-16`) | ✅ Servis yolu sağlam; UI’nın doğrudan yolu bu garantiye sahip değil |
| Tarihçe | `ServiceJobHistory` `ServiceJobId` + `PerformedAt` indeksli (`AppDbContext.cs:491-501`) | ✅ Sorgu hızlı; ❌ UI `Date` gösteriyor, `PerformedAt`/`Action` göstermiyor |
| Kalem | `ServiceJobItem` `BaseEntity` değil; soft delete/audit yok (`InventoryModels.cs:107-119`) | ❌ Parça silme denetimsiz |
| Fotoğraf | `PhotoPathsJson` düz metin; ayrı tablo yok (`ServiceJob.cs:61`) | ❌ Kanıt arşivi değil, dosya yolu listesi |
| Başlık | `Title` `NOT NULL` (`ServiceJob.cs:17-19`), yeni kayıtta boş | ⚠️ Boş string DB’ye yazılabilir; iş kimliği zayıf |

---

## 4. Gerçek Hayat Ürün Yükseltme Blueprint’i

> İkinci şapka: yoğun, çok sektörlü bir tamir dükkânı. Amaç mevcut omurgayı **kırpmadan** genişletmek; yeni ekran icat etmek değil, mevcut alanları görünür ve otomatik kılmak.

### 4.1 (a) Saha gerçekliği & eksik kritik özellikler

| Saha ihtiyacı | Modülde bugün | Neden kritik | Öneri |
|---|---|---|---|
| **Çok sektörlü cihaz** (TV, kart, kamera/NVR, telefon) | `JobCategory`, `DeviceBrand/Model`, `CustomerAssetId` var; listede yalnız marka/model | Teknisyen cihaz tipini/parça ailesini göremiyor | Liste satırında kategori ikonu + cihaz tipi; filtre; `CustomerAsset` detayı |
| **Kaldığı yer / raf** | `CustomerAsset.Location` var, `ServiceJob`’da raf alanı yok; UI’da hiçbiri yok | “Hangi rafta?” sorusu her gün sorulur | `BenchLocation`/raf etiketi; listeye “Raf A-12 · 6 gün” |
| **Yarım iş / bekleme** | `BlockReason`, `BlockedSupplierId`, `BlockedProductId`, `SubTasksJson` var; UI yok | Parça bekleyen iş kaybolur | “Bekleme nedeni + tedarikçi + tahmini tarih” kartı; yaşlandırma |
| **Aylar sonra kanıt** | Fotoğraf yolu, seri no, `CustomerSignature` var; fotoğraf metadata/hash yok | İtibarada kanıt gerekir | Değiştirilemez evidence vault: giriş/çıkış fotoğrafı, SHA-256, zaman damgası, seri no, imza |
| **Akıllı müşteri DMS** | Müşteri notları/telefon var; belge/PDF arşivi yok | Aynı arıza tekrarında geçmiş kaybolur | Müşteri dosyası: tüm işler, PDF’ler, fotoğraflar, garantiler, iletişim izni |
| **Garanti** | `CustomerAsset.CreatedDate` + 2 yıl hesabı yalnız kabul formunda (`FaultTicketViewModel.cs:139`) | Liste/detayda görünmüyor | Rozet: “Garanti içi / dışı · bitiş tarihi” |
| **Teslim alma kanıtı** | `JobDelivery`, `CustomerSignature`, `PaidAmount` var; RepairList kullanmıyor | “Cihaz sağlam teslim edildi” ispatı yok | `CompleteDeliveryAsync`’e bağla; imza + teslim fotoğrafı zorunlu |
| **Parça hazırlığı** | `StockReservation`, `PurchaseOrders` var; UI yalnız rezervasyon sonucu | Teknisyen parçanın gelip gelmediğini bilmiyor | “Rezerve / eksik / tedarikte” göstergesi; eksikse satın alma önerisi |
| **İşçilik/iskonto** | `LaborCost`, `DiscountAmount`, `TaxAmount`, `Price`, `TotalAmount` var; UI yalnız işçilik ve iskonto toplamda | Kâr/ciro görünmez | Fiyat paneli: malzeme + işçilik + KDV − iskonto = genel toplam; kâr marjı |
| **Teknisyen/öncelik/SLA** | `AssignedTechnician`, `Priority`, `SlaDeadline`, `StartedAt`, `EstimatedDuration`, `ActualDuration` var | İş yönetimi kör | Liste filtreleri + geciken iş rozeti |
| **Müşteri onayı** | `IsCustomerApproved`, `CustomerSignature` var | Onaysız teslim riski | Teslim öncesi onay kapısı |
| **Hatırlatma** | `NextFollowUpUtc`, `FollowUpNote` var | Kimse takip etmiyor | Yarı-otonom “yarın ara” kuyruğu |

### 4.2 (b) Yarı-otonom 3 otomasyon

1. **SLA & yaşlandırma triyajı**
   - `SlaDeadline`, `CreatedDate`, `RepairStatus`, `Priority` ve son tarihçe hareketinden risk skoru hesapla.
   - “Bugün müdahale et” listesini otomatik sırala; 48 saat hareketsiz işi sarı, SLA aşımını kırmızı göster.
   - Otomatik `NextFollowUpUtc` önerisi üret; kullanıcı tek tıkla kabul etsin.

2. **Parça hazırlık & rezervasyon nöbetçisi**
   - Parça eklenince stok/rezervasyonu anlık kontrol et; eksikse “tedarikte” durumuna al ve satın alma önerisi oluştur.
   - Durum “Tamire Başla”ya çekilirken parça rezervasyonu yoksa uyar; “Parça Bekliyor”da otomatik takip tarihi koy.
   - İptalde rezervasyonu otomatik bırak; 30 gün sonra süresi dolan rezervasyonları temizle.

3. **Kanıt & teslim kapısı**
   - “Teslim Edildi”ye basıldığında şunları otomatik denetle: giriş fotoğrafı, seri no, müşteri onayı/imza, parça çıkışı, ödeme/tahsilat durumu, teslim fotoğrafı.
   - Eksikse butonu kilitle ve eksikleri maddeler hâlinde göster; tamamsa `JobDelivery` + arşiv PDF + müşteri bilgilendirmesi üret.
   - PDF’i dosya sisteminde bırakma; `ServiceJobEvidence`/attachment olarak müşteri dosyasına bağla.

### 4.3 (c) Gereksiz / silinmeli veya birleştirilmeli

| Öğe | Sorun | Karar |
|---|---|---|
| 8 ayrı durum butonu | Hepsi her durumda görünür; çoğu geçersiz; iş kuralı UI’da | **Birleştir:** “Sonraki adım” ana butonu + “Diğer” menüsü; geçerli geçişler policy’den |
| “Teslim Edildi” + “Teslimata Hazır” | İki ayrı teslim kavramı; biri `JobStatus`, diğeri `RepairStatus` | **Birleştir:** tek teslim akışı; “Hazır” → “Teslim” |
| “İade/Hurda” | Silme/iptal/teslim edilemez karışmış; onay yok | **Ayır:** “İptal (nedenli)” ve “Onarım mümkün değil”; ikisi de rezervasyon bırakır |
| Tarih filtreleri (`StartDate/EndDate`) | UI’sız ölü kod | **Ya bağla ya sil** |
| `ClearFilters` | UI’sız ölü komut | **“Temizle ×” butonuna bağla** |
| Ham emoji | Tema/font bağımlı | **Kaldır**, `ui:SymbolIcon` |
| “TOPLAM” KPI + header “Toplam kayıt” | Aynı sayı iki yerde; biri filtreli | **Tekilleştir:** header “filtre sonucu”, KPI “DB toplamı” ayrı etiketlensin |
| Fotoğraf kartı | Her işte boşken bile büyük alan | **Koşullu göster:** fotoğraf yoksa ince “Kanıt ekle” satırı |
| Ham “PDF” butonu | Yalnız temel form | **“Belge” menüsü:** kabul fişi, servis formu, teslim tutanağı, arşiv PDF |

### 4.4 (d) Mevcut veriden bedava değer

| Alan | Kaynak | Bugün | Anında değer |
|---|---|---|---|
| `Priority` | `ServiceJob.cs:45` | Görünmüyor | Liste öncelik rozeti / acil filtresi |
| `SlaDeadline` | `:97` | Görünmüyor | “Geciken” KPI + kırmızı satır |
| `StartedAt`, `ActualDuration`, `EstimatedDuration` | `:102-112` | Görünmüyor | Gerçek/ tahmini süre, verimlilik |
| `AssignedTechnician` / `AssignedUserId` | `:41-44` | Görünmüyor | Teknisyen filtresi, iş yükü |
| `CustomerAssetId` + `CustomerAsset.Location/Status` | `:15`; `MiscModels.cs:8-22` | Görünmüyor | Cihaz geçmişi, raf, garanti |
| `Accessories`, `PhysicalCondition` | `:58-59` | Görünmüyor | Teslim alma tartışmasını bitirir |
| `BlockReason`, `BlockedSupplier/Product` | `:251-259` | Görünmüyor | “Neden bekliyor?” |
| `NextFollowUpUtc`, `FollowUpNote` | `:170-175` | Görünmüyor | Otomatik takip kuyruğu |
| `SubTasksJson`, `DiscoveryChecklistJson` | `:165,180` | Görünmüyor | Teknisyen kontrol listesi |
| `IsCustomerApproved`, `CustomerSignature` | `:138-143` | Görünmüyor | Teslim güvenliği |
| `Price`, `TaxAmount`, `TotalAmount`, `DiscountAmount` | `:63-67` | Yalnız malzeme+işçilik | Doğru ciro/KDV |
| `IsStockReserved`, `IsStockDeducted` | `:49-50` | Görünmüyor | Stok durumu rozeti |
| `ServiceJobItem.UnitCost` | `InventoryModels.cs:114` | Görünmüyor | Parça kâr marjı |
| `ServiceJobHistory.Action/Notes/PerformedAt/UserId` | `ServiceJobHistory.cs:17-37` | Yalnız not/tarih | Kim, ne zaman, hangi eylem |
| `Customer.PhoneNumber` (display item) | `VM:682` | Yükleniyor, gösterilmiyor | Listede tıkla-ara |
| `PhotoPathsJson` (display item) | `VM:690` | Yükleniyor, gösterilmiyor | Satırda kamera ikonu / kanıt sayısı |
| `Customer.BirthDate`, `Tags`, `LastPurchaseDate` | `Customer.cs:57,77,83` | Görünmüyor | Kampanya/segment |

---

## 5. Asıl Ajan İçin 2 Hazır Cerrahi Paket (YAML)

> **Ortak guardrail:** Yeni ekran yok; mevcut `RepairListView` düzeni korunur. Uygulama dosyaları yalnız bu paketler onaylandıktan sonra değiştirilir. Her adımda `dotnet build/test` ayrı onayla çalıştırılır; bu denetimde çalıştırılmadı.

```yaml
meta:
  module: RepairList
  source_audit: docs/audits/slice-repair-list.md
  mode: read-only-audit
  target_framework: net9.0-windows
  db: PostgreSQL
  guardrails:
    - "Mevcut XAML düzeni ve tema anahtarları korunur."
    - "Yeni özellik yalnız Paket B'de; Paket A sıfır yeni özellik."
    - "Tüm iş yazımları IServiceJobCommandService üzerinden; UI'da doğrudan AppDbContext yazımı yok."
    - "Her migration idempotent; IF NOT EXISTS kullanılır."
    - "Her adımda test; dotnet build/test yalnız açık onayla."

packages:
  - id: PAKET_A
    name: "Hata & Kırık Onarımı"
    goal: "Sıfır yeni özellik; durum/finans/stok tutarlılığı, ölçek ve UI kırıklarını temizle."
    steps:
      - id: A-01
        priority: P0
        title: "Durum yazımını tek servise bağla"
        files:
          - KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs
          - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          IServiceJobCommandService'e ChangeRepairStatusAsync(int jobId, RepairStatus requested, string changedBy, string? note) ekle.
          Servis içinde: RBAC (ManageServiceJobs), transaction, RepairStatus→JobStatus eşlemesi, ServiceJobStatusPolicy,
          rezervasyon senkronizasyonu, iptalde rezervasyon serbest bırakma, ServiceJobHistory ve ModifiedBy.
          UpdateStatusAsync içindeki doğrudan AppDbContext bloğunu tamamen kaldır.
        acceptance:
          - "8 durum butonu da servis üzerinden yazar."
          - "İptal sonrası aktif StockReservation kalmaz."
          - "Her durum değişimi tek ServiceJobHistory kaydı üretir."
          - "Yetkisiz kullanıcıda Result.Failure ve toast."

      - id: A-02
        priority: P0
        title: "Toplamı DB'ye yaz ve tamamlamayı kilitle"
        files:
          - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          SaveAsync ve ChangeStatusCoreAsync içinde TotalAmount'u hesapla:
          RoundMoney(max(0, ServiceJobItems + LaborCost + TaxAmount - DiscountAmount)).
          Mevcut ApplyCustomerCompletionAsync geri dönüşü yalnız teklif/montaj malzemesini kapsıyor; tamir kalemlerini ekle.
          GrandTotal UI hesabını aynı formülle hizala.
          Completed/IsStockDeducted işte parça ekleme-silmeyi reddet.
          Tamamlamada TotalAmount <= 0 ise Result.Failure("Tutar sıfır; işçilik/parça girin").
        acceptance:
          - "Parçalı işte tamamlamada Transaction(Debt) oluşur."
          - "GrandTotal ile DB TotalAmount aynı."
          - "Tamamlanmış işte parça ekleme butonu disabled."

      - id: A-03
        priority: P0
        title: "Yeni kayıt akışını onar"
        files:
          - KamatekCRM/ViewModels/FaultTicketViewModel.cs
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          FaultTicketViewModel'de Title ata, ServiceJobHistory "Created" ekle, TotalPurchaseCount'u artırma.
          Kayıt sonrası RepairListViewModel'e yeni ID'yi döndür; RefreshAsync sonrası SelectedDisplayItem = ilgili item.
        acceptance:
          - "Yeni işte Title boş değil."
          - "Yeni işin tarihçesinde Created kaydı var."
          - "Müşteri işlem sayısı yalnız tamamlamada +1."
          - "Kayıt sonrası satır seçili ve detay açık."

      - id: A-04
        priority: P0
        title: "Not ekleme ve teslim akışını ayır"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCRM/Views/RepairListView.xaml
        change: |
          AddNoteAsync yalnız ServiceJobHistory eklesin; durum/finans değiştirmesin.
          "Teslim Edildi" CompleteDeliveryAsync veya Completed'e güvenli geçiş kullansın; Pending/WaitingForParts'ta
          kullanıcıya "önce tamire başla" mesajı göstersin. Teslimde JobDelivery + ödeme/İmza alanları opsiyonel değil.
        acceptance:
          - "Not eklemek JobStatus'u değiştirmez."
          - "Yeni kayıtta Teslim Edildi anlamlı hata verir, çökmez."
          - "Teslimde JobDelivery kaydı oluşur."

      - id: A-05
        priority: P0
        title: "500k sayfalama + doğru sayaç"
        files:
          - KamatekCrm.Infrastructure/Services/ServiceJobReadService.cs (varsa)
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCRM/Views/RepairListView.xaml
        change: |
          Take(500) kaldır. Skip/Take veya keyset (CreatedDate, Id) ile sayfalama ekle.
          Ayrı CountAsync ile DB toplamını al. Başlık "Toplam" DB toplamı, filtre sonucu ayrı gösterilsin.
          KPI'ları aynı filtre kapsamından veya ayrı aggregate'ten üret.
        acceptance:
          - "501. kayda erişilir."
          - "Toplam sayaç DB ile aynı."
          - "Filtre değişince KPI kapsamı tutarlı."

      - id: A-06
        priority: P1
        title: "Ölü filtreleri bağla / ölü kodu sil"
        files:
          - KamatekCRM/Views/RepairListView.xaml
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          Tarih filtreleri için DatePicker + "Temizle ×" ekle veya StartDate/EndDate/ClearFilters'ı sil.
          Eksik durumları (ReturnedFromFactory, Pending, Completed, Cancelled) filtreye ekle.
          RadioButton IsChecked'ı SelectedStatus'a bağla; ilk "Tümü" seçili görünsün.
        acceptance:
          - "Tarih filtresi çalışır veya kodda ölü üye kalmaz."
          - "Temizle tüm filtreleri sıfırlar."
          - "Fabrikadan dönen iş filtrelenebilir."

      - id: A-07
        priority: P1
        title: "Seçim yarışı + kirli durum"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          LoadFullJobAsync'e CancellationTokenSource ve seçim sürümü ekle; eski yanıtı at.
          NewNoteText için IsDirty; sekme kapanışında onay. Refresh sonrası seçimi ID ile koru.
        acceptance:
          - "Hızlı A→B seçiminde B detayı kalır."
          - "Kaydedilmemiş not kapanışta uyarır."

      - id: A-08
        priority: P1
        title: "Olay senkronizasyonu"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          WorkstationDataChangedEvent("ServiceJob") publish et; abone ol.
          Scope ServiceJob veya entityId eşleşince RefreshAsync çağır.
        acceptance:
          - "Başka sekmede durum değişince liste tazelenir."
          - "Sekme kapanınca abonelik bırakılır."

      - id: A-09
        priority: P1
        title: "Girdi doğrulama ve finans"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCRM/Views/RepairListView.xaml
        change: |
          QuantityToAdd > 0, UnitPriceToAdd >= 0, NewNoteText <= 500.
          TaxAmount'u GrandTotal'a ekle; negatif toplamı clamp et.
          Hataları alan altında göster; sadece toast'a bırakma.
        acceptance:
          - "Negatif miktar/fiyat kaydedilemez."
          - "Not 500 karakterde kesilir/uyarır."
          - "KDV dahil toplam doğru."

      - id: A-10
        priority: P2
        title: "Tema, erişilebilirlik, klavye"
        files:
          - KamatekCRM/Views/RepairListView.xaml
          - KamatekCRM/Resources/Themes/Theme.PremiumLight.xaml
          - KamatekCRM/Resources/Themes/Theme.MidnightDark.xaml
        change: |
          Emojiyi ui:SymbolIcon/Path ile değiştir. Seçili çip yazısını beyaz/OnAccent yap.
          Teslim/İptal butonlarında metin rengini tema kontrastına göre seç.
          Sayılara Typography.NumeralAlignment="Tabular" ekle.
          Ctrl+N, Ctrl+S, Ctrl+R, Esc InputBindings ekle; TextBox'lara AutomationProperties.Name.
        acceptance:
          - "PremiumLight ve MidnightDark'ta 4.5:1 metin kontrastı."
          - "Ham emoji 0."
          - "Klavye kısayolları çalışır."

  - id: PAKET_B
    name: "Akıllı Özellik Zenginleştirme"
    goal: "Mevcut düzeni koruyarak onaylanacak yeni yetenekler; her özellik ayrı onay kapısı."
    approval_required: true
    steps:
      - id: B-01
        priority: P1
        title: "Raf / kaldığı yer görünürlüğü"
        files:
          - KamatekCRM/Views/RepairListView.xaml
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          ServiceJobs.BenchLocation (opsiyonel) veya CustomerAsset.Location'ı liste/detayda göster.
          "Raf A-12 · 6 gün" rozeti; raf filtresi; taşıma komutu.
        acceptance:
          - "Teknisyen raftan işi bulur."
          - "Raf değişikliği tarihçeye yazılır."

      - id: B-02
        priority: P1
        title: "Kanıt kasası (evidence vault)"
        files:
          - KamatekCrm.Shared/Models/ServiceJobEvidence.cs (yeni)
          - KamatekCrm.Infrastructure/Data/AppDbContext.cs
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          Fotoğrafı dosya yolu yerine ServiceJobEvidence kaydına bağla: Kind, RelativePath, Sha256, CapturedAtUtc,
          CapturedBy, Width, Height, Notes. Giriş/çıkış/teslim türleri. Thumbnail üret.
        acceptance:
          - "Aynı fotoğraf iki kez eklenmez (job+sha unique)."
          - "Makine taşınsa da göreli yol çalışır."
          - "Fotoğraf silme soft-delete/audit'li."

      - id: B-03
        priority: P1
        title: "SLA & yaşlandırma triyajı"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCRM/Views/RepairListView.xaml
        change: |
          SlaDeadline/CreatedDate/RepairStatus/priority'den risk skoru; "Bugün müdahale" sıralaması.
          48 saat hareketsiz / SLA aşımı renkleri. NextFollowUpUtc önerisi.
        acceptance:
          - "Geciken işler üstte."
          - "SLA aşımı yanlış pozitif üretmez (Completed/Cancelled hariç)."

      - id: B-04
        priority: P1
        title: "Parça hazırlık & rezervasyon nöbetçisi"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        change: |
          Parça eklerken stok/rezervasyon durumunu göster; eksikse "tedarikte" ve satın alma önerisi.
          Durum geçişinde rezervasyon kontrolü. İptalde otomatik bırak; süresi dolan rezervasyonları temizle.
        acceptance:
          - "Parça yoksa 'Tamire Başla' uyarır."
          - "İptal sonrası stok serbest."

      - id: B-05
        priority: P1
        title: "Teslim kapısı + arşiv PDF"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCRM/Services/PdfService.cs
          - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        change: |
          Teslim öncesi zorunluluk: giriş/çıkış fotoğrafı, seri no, müşteri onayı/imza, parça çıkışı, ödeme.
          Eksikse butonu kilitle, eksik listesi göster. Tamamsa JobDelivery + PDF'i evidence olarak bağla.
        acceptance:
          - "Kanıtsız teslim edilemez."
          - "Teslim PDF'i müşteri dosyasında."

      - id: B-06
        priority: P2
        title: "Müşteri DMS özeti"
        files:
          - KamatekCRM/Views/RepairListView.xaml
          - KamatekCRM/ViewModels/RepairListViewModel.cs
        change: |
          Müşteri kartında son 5 iş, garanti, ödeme riski, iletişim izni, belge sayısı.
          Tıkla → müşteri detayı; mevcut CustomerDetailView'e git.
        acceptance:
          - "Teknik servis geçmişi tek bakışta."
          - "Yeni sorgu sayfalı ve indeksli."

      - id: B-07
        priority: P2
        title: "Yarı-otonom hatırlatıcı"
        files:
          - KamatekCRM/ViewModels/RepairListViewModel.cs
          - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        change: |
          NextFollowUpUtc/FollowUpNote'tan "yarın ara" kuyruğu; tamamlanmayan işlerde otomatik öneri.
          Kullanıcı onayı olmadan SMS/e-posta gönderme.
        acceptance:
          - "Hatırlatıcı kuyruğu görünür."
          - "Otomatik mesaj yalnız onayla."

schema_impact_optional:
  notes: "Paket B onaylanırsa; mevcut tablolar korunur, yalnız additive."
  idempotent_postgresql: |
    ALTER TABLE "ServiceJobs"
      ADD COLUMN IF NOT EXISTS "BenchLocation" varchar(80);

    CREATE TABLE IF NOT EXISTS "ServiceJobEvidence" (
      "Id" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
      "ServiceJobId" integer NOT NULL REFERENCES "ServiceJobs"("Id") ON DELETE CASCADE,
      "Kind" varchar(32) NOT NULL,
      "RelativePath" varchar(500) NOT NULL,
      "Sha256" char(64) NOT NULL,
      "CapturedAtUtc" timestamptz NOT NULL DEFAULT now(),
      "CapturedBy" varchar(100) NOT NULL DEFAULT '',
      "Width" integer NULL,
      "Height" integer NULL,
      "Notes" varchar(500) NULL,
      "IsDeleted" boolean NOT NULL DEFAULT false
    );

    CREATE UNIQUE INDEX IF NOT EXISTS "UX_ServiceJobEvidence_Job_Sha256"
      ON "ServiceJobEvidence" ("ServiceJobId", "Sha256");

    CREATE INDEX IF NOT EXISTS "IX_ServiceJobEvidence_Job_CapturedAt"
      ON "ServiceJobEvidence" ("ServiceJobId", "CapturedAtUtc" DESC);

    CREATE INDEX IF NOT EXISTS "IX_ServiceJobs_WorkOrderType_CreatedDate"
      ON "ServiceJobs" ("WorkOrderType", "CreatedDate" DESC);
```

---

## 6. Nihai Karar

| Soru | Cevap |
|---|---|
| Ekran günlük kullanımda çalışır mı? | **Kısmen.** Liste, arama, PDF, parça ekleme çalışır. Durum/teslim/iptal güvenilir değil. |
| En büyük tek risk | **Finansal sessizlik:** tamir işinde `TotalAmount` parça+işçilikten hesaplanmıyor; tamamlamadaki geri dönüş yalnız teklif/montaj malzemesini kapsıyor. Parçalı tamirde teslim, alacak doğurmayabilir. |
| En büyük ikinci risk | **Durum yazımının üçe bölünmesi:** 8 buton + not doğrudan DB; parça `SaveAsync`; teslim `ChangeStatusAsync`; zengin `CompleteAsync` erişilemez. Servis/policy/RBAC/rezervasyon tek yerde uygulanmıyor. |
| 500k’ya hazır mı? | **Hayır.** `Take(500)`, DB toplamı yok, sayfalama yok, bileşik indeks yok. |
| Tema/1366’ya hazır mı? | **Kısmen.** 100% DPI’da oturuyor; kontrast, emoji, tabular, klavye ve 125% DPI’da modal yüksekliği sorunlu. |
| Önce ne yapılmalı? | **Paket A / A-01 → A-02 → A-03 → A-04.** Yeni özellik eklemeden önce yazma yolu tekilleştirilmeli ve tutar DB’ye yazılmalı. |

> **Son söz:** Bu modül “tamir listesi” değil, aynı zamanda **kasa ve stok kapısı**. Bugünkü hâliyle ekran doğru görünse bile, arka planda iki farklı doğruluk tanımı var. Paket A tamamlanmadan Paket B’ye geçmek, akıllı özellikleri yanlış finansal tabana bağlamak olur.
