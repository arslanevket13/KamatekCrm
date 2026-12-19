# Müşteriler & DMS (`Customers` + `CustomerDetail` + `CustomerAdd`) — Adli Dikey Dilim Denetimi

| Alan | Değer |
|---|---|
| Modül | Müşteri Yönetimi + Müşteri 360 + (olmayan) DMS |
| Depo | `D:\Antigravity\KamatekCrm` |
| İnceleme modu | **STRICT READ-ONLY**. Hiçbir C#/XAML/config dosyası değiştirilmedi; `dotnet build/test/run` çalıştırılmadı. Yalnız bu rapor yazıldı. |
| Hedef dosyalar | `KamatekCRM\Views\CustomersView.xaml`, `CustomerDetailView.xaml`, `CustomerAddView.xaml`, `CustomerAddWindow.xaml` ve code-behind'ları; `ViewModels\CustomersViewModel.cs`, `CustomerDetailViewModel.cs`, `CustomerAddViewModel.cs`; `KamatekCrm.Application\Services\CustomerAppService.cs`; `KamatekCrm.Infrastructure\Services\CustomerReadService.cs`; `KamatekCRM\Services\AttachmentService.cs`, `WorkspaceTabLauncher.cs`; `Shared\Models\Customer.cs`, `ERP\MiscModels.cs`, `ServiceJobEvidence.cs`, `CustomerActivity.cs`, `ERP\SalesModels.cs` |
| Etiketler | `[VERIFIED]` = dosya/satır kanıtıyla doğrulandı; `[LIKELY]` = koddan güçlü çıkarım, çalıştırmayla doğrulanmadı |
| Tarih | 06.12.2026 |

**Kısaltmalar:** `CV` = `KamatekCRM\Views\CustomersView.xaml` · `CDV` = `CustomerDetailView.xaml` · `CAV` = `CustomerAddView.xaml` · `CAW` = `CustomerAddWindow.xaml` · `CVM` = `CustomersViewModel.cs` · `CDVM` = `CustomerDetailViewModel.cs` · `CAVM` = `CustomerAddViewModel.cs` · `CRS` = `CustomerReadService.cs` · `CAS` = `CustomerAppService.cs` · `ATS` = `AttachmentService.cs` · `WTL` = `WorkspaceTabLauncher.cs` · `DBX` = `AppDbContext.cs`

> **Hüküm:** Liste ekranı 500k'ya *kısmen* hazırlanmış (SQL `ILike`, `CountAsync`, `Skip/Take`) ama yazma yolu parçalı: yeni müşteri `CustomerAddViewModel` içinden **doğrudan `AppDbContext`'e** yazıyor, detay düzenleme `CustomerDetailViewModel` içinden **ikinci bir doğrudan yazma** yapıyor, uygulama servisi (`CustomerAppService`) yalnızca liste tarafından çağrılıyor. **DMS yok**: `AttachmentService` hiçbir müşteri ekranından çağrılmıyor, `CustomerDetailView` içinde belge sekmesi/`CustomerAssets` sekmesi yok. Arama/filtre/Segment/Etiket düzenlemesi UI'da eksik, canlı senkronizasyon müşteri kapsamında kopuk, üç temada da rozet kontrastı 4.5:1'in altında.

**Modül puanı: 38/100** — "çalışıyor gibi görünen" liste + cari + servis özeti; fakat **tek yazma doğrusu, DMS, varlık envanteri, segment/etiket yönetimi ve tema erişilebilirliği** açısından üretim güvenilirliği yok.

---

## 1. Modül Röntgeni & %100 Kontrol Envanteri

### 1.1 Dosya ve çağrı haritası

| Katman | Dosya | Satır | Rol |
|---|---|---:|---|
| View (liste) | `KamatekCRM\Views\CustomersView.xaml` | 387 | Arama, tip pill'leri, kayıtlı görünümler, DataGrid, sayfalama, sağ inspector |
| Code-behind | `CustomersView.xaml.cs` | 17 | Yalnız `InitializeComponent`; kısayol yok |
| View (detay) | `KamatekCRM\Views\CustomerDetailView.xaml` | 632 | 5 sekme: Finans, Servis, Satın Almalar, 360° Zaman Çizelgesi, Genel Bilgiler |
| Code-behind | `CustomerDetailView.xaml.cs` | 14 | Yalnız `InitializeComponent` |
| View (ekle, sekme) | `KamatekCRM\Views\CustomerAddView.xaml` | 261 | Gerçek "Yeni Müşteri" sekmesi (`App.xaml:161-163`) |
| View (ekle, modal) | `KamatekCRM\Views\CustomerAddWindow.xaml` | 265 | **Yetim** kopya; hiçbir canlı kod `new CustomerAddWindow` çağırmıyor |
| ViewModel (liste) | `KamatekCRM\ViewModels\CustomersViewModel.cs` | 918 | Sayfalama, arama debounce, filtre, silme, teklif, birleştirme |
| ViewModel (detay) | `KamatekCRM\ViewModels\CustomerDetailViewModel.cs` | 1.638 | Cari, servis, satış, timeline, profil düzenleme, PDF |
| ViewModel (ekle) | `KamatekCRM\ViewModels\CustomerAddViewModel.cs` | 560 | Doğrulama, mükerrer kalkanı, **doğrudan INSERT** |
| Uygulama servisi | `KamatekCrm.Application\Services\CustomerAppService.cs` | 275 | `GetAll/Search/GetById/Create/Update/Delete/Merge` |
| Okuma servisi | `KamatekCrm.Infrastructure\Services\CustomerReadService.cs` | 174 | SQL `ILike` + `GroupBy` + `CountAsync` + `Skip/Take`; kullanılmayan keyset |
| DMS servisi | `KamatekCRM\Services\AttachmentService.cs` | 219 | `%AppData%\KamatekArchive`; SHA-256 yok, müşteri yolu yok, UI çağrısı yok |
| Sekme başlatıcı | `KamatekCRM\Services\WorkspaceTabLauncher.cs` | 190+ | `OpenAddCustomerTab` (149-190): `CustomerAddView` + `ConfirmCloseAsync` |
| Varlıklar | `Shared\Models\Customer.cs`, `ERP\MiscModels.cs`, `ServiceJobEvidence.cs`, `CustomerActivity.cs`, `ERP\SalesModels.cs` | — | Müşteri, `CustomerAsset`, `Attachment`, kanıt, timeline, `Transaction` |
| DB eşleme | `KamatekCrm.Infrastructure\Data\AppDbContext.cs` | — | Müşteri indeksleri 242-252; `ServiceJobEvidence` 471-492; soft-delete filtresi 147-161 |

**Kritik mimari gözlem:** Müşteri yazma yolu **üç ayrı yerden** geçiyor:
1. `CAS.CreateAsync/UpdateAsync/DeleteAsync` — `IUnitOfWork` üzerinden **tek `SaveChanges`** ve müşteri kodu benzersizlik kontrolü sunan "doğru" yatay kesim; **yalnız** `CustomersViewModel.SaveCustomer` (satır 601-657) ve `DeleteCustomer` (659-708) çağırıyor. (Not: CAS de mükerrer telefon/TC kontrolü, audit ve `CustomerActivity` yazmıyor; bunlar A1'de eklenmeli.)
2. `CAVM.SaveAsync` (415-511) — `IDbContextFactory` ile **doğrudan** `context.Customers.Add` + `SaveChangesAsync`; transaction yok, uygulama servisi atlanıyor. `[VERIFIED]`
3. `CDVM.SaveCustomerAsync` (1325-1417) — `IDbContextFactory` ile **doğrudan** `FindAsync` + alan atama + `SaveChangesAsync`; transaction ve iyimser eşzamanlılık yok. `[VERIFIED]`

Ayrıca `CustomersViewModel.SaveCustomer` komutunun bağlandığı **hiçbir form alanı yok**: `CV` içinde `FullName/PhoneNumber/City` için `TextBox` bulunmuyor. Komut ve `ClearForm` (710-735) **ölü kod**. `[VERIFIED]`

### 1.2 Otomatik envanter — yöntem ve sayılar

PowerShell ile dört XAML ağacında şu etiketler tarandı: `Button, ui:Button, TextBox, ui:TextBox, ComboBox, RadioButton, CheckBox, DatePicker, MenuItem, DataGrid, TabItem, KeyBinding, MouseBinding`. Sonuç:

| Sınıf | `CV` | `CDV` | `CAV` | `CAW` | Not |
|---|---:|---:|---:|---:|---|
| `ui:Button` | **7** | 0 | 4 | 4 | `CV`: ekle, 4 tip pill, 2 sayfalama |
| `Button` | **4** | **10** | 0 | 0 | `CV`: görünüm kaydet + 3 inspector; `CDV`: geri, 4 finans, 2 satır şablonu, servis, not, kaydet |
| `ui:TextBox` | **1** | 0 | **10** | **10** | Arama; adres/iletişim |
| `TextBox` | 0 | **11** | 0 | 0 | Profil + timeline notu |
| `ComboBox` | **1** | **3** | **3** | **3** | Kayıtlı görünüm; il/ilçe/mahalle |
| `RadioButton` | 0 | **3** | **3** | **3** | Müşteri tipi |
| `DatePicker` | 0 | 0 | **1** | **1** | Doğum tarihi |
| `MenuItem` | **3** | 0 | 0 | 0 | Sağ tık |
| `DataGrid` | **1** | **4** | 0 | 0 | Cari, servis, satış, timeline |
| `TabItem` | 0 | **5** | 0 | 0 | 5 sekme |
| `MouseBinding` | **1** | 0 | 0 | 0 | Çift tık |
| `KeyBinding` | **0** | **0** | **0** | **0** | `Ctrl+N/S/F/R/Esc` yok |
| `AutomationProperties.Name` | **3** | **0** | **9** | **9** | Detay ekranı erişilebilirlik açısından kör |
| Ham emoji/sembol satırı | **0** | **8** (1 ok + 7 emoji) | 0 | 0 | `CDV:33,50,97,222,226,294,422,620` |

**Toplam etkileşimli çalışma-zamanı öğesi: 77** (19 liste + 37 detay + 21 ekleme). Aşağıdaki üç tabloda **her biri tek tek** izlenmiştir; atlanan kontrol yoktur.

> `Durum` sütunu: **ÇALIŞIYOR** = normal yol tam; **KIRIK** = bağlama/komut/iş kuralı kırık; **EKSİK** = çalışıyor ama kritik doğrulama/özellik yok; **SESSİZ HATA** = kullanıcıya geri bildirim olmadan yutuyor; **ÖLÜ** = bağlı olduğu UI/komut erişilemez.

### 1.3 `CustomersView` — %100 kontrol envanteri (19/19)

| # | Satır | Kontrol & Etiket | Binding / Command + Parameter | VM & CanExecute | Servis/DB yazımı | Durum | Kök neden |
|---:|---|---|---|---|---|---|---|
| C01 | 45-50 | `ui:Button` "Yeni Müşteri Ekle" | `OpenAddCustomerWindowCommand` | `CVM:811-816`; CanExecute yok | `WTL:149-190` → `CustomerAddViewModel` + `CustomerAddView`; kayıtta `WorkstationDataChangedEvent("Customer")` + `onSaved` → `RefreshDataAsync` | **EKSİK** | Kayıt sonrası yeni müşteri **seçilmiyor**; yalnız liste yenileniyor, kullanıcı kaydı kendisi arıyor. `[VERIFIED]` |
| C02 | 86-92 | `ui:TextBox` "Müşteri ara" | `Text="{Binding SearchText, UpdateSourceTrigger=PropertyChanged}"`; `AutomationProperties.Name="Müşteri ara"` | `CVM:79-94`; 220 ms debounce → `CurrentPage=1; RefreshDataAsync()` | `CRS:25-112` SQL `ILike` + `CountAsync` + `Skip/Take` | **EKSİK** | `CurrentPage=1` setter'ı `SafeRefresh` başlatırken satır 90 **ikinci** `RefreshDataAsync` çağırıyor → aynı anda iki sorgu. `[VERIFIED]` (`PaginationViewModel.cs:18-33`, `CVM:86-91`) |
| C03 | 96-108 | `ui:Button` "Tümü" | `ClearTypeFilterCommand` | `CVM:373-377` | `SelectedTypeFilter=null` → `RefreshDataAsync` (`CVM:96-106`) | **ÇALIŞIYOR** | — |
| C04 | 110-123 | `ui:Button` "Bireysel" | `SetTypeFilterCommand`, `CommandParameter=CustomerType.Individual` | `CVM:379-387` | aynı | **ÇALIŞIYOR** | — |
| C05 | 125-138 | `ui:Button` "Kurumsal" | `SetTypeFilterCommand`, `Corporate` | aynı | aynı | **ÇALIŞIYOR** | — |
| C06 | 140-153 | `ui:Button` "Perakende" | `SetTypeFilterCommand`, `WalkIn` | aynı | aynı | **ÇALIŞIYOR** | — |
| C07 | 156-161 | `ComboBox` "Kayıtlı görünümler" | `ItemsSource=SavedViews`, `SelectedItem=SelectedSavedView` | `CVM:399-409` → `ApplySavedView` (470-489) | `_savedViewService.GetByModuleAsync("Customers", ...)` (459-468) | **EKSİK** | `SavedViews` yüklenirken `SelectedSavedView` null; kullanıcı aynı görünümü tekrar seçemez (setter `value is not null` ve referans eşitliği). `[LIKELY]` |
| C08 | 162-165 | `Button` "Görünümü Kaydet" | `SaveCurrentViewCommand` | `CVM:491-516`; CanExecute yok | `_savedViewService.SaveAsync` (504-506) | **ÇALIŞIYOR** | Ad doğrulaması yalnız boşluk; aynı adla çoklu kayıt serbest. `[VERIFIED]` |
| C09 | 187-203 | `DataGrid` satır seçimi | `SelectedItem="{Binding SelectedCustomer}"` | `CVM:133-169` setter | Form alanlarına yazar (`FullName/PhoneNumber/...`), senkron `SetAddress` (`CVM:192-250`), `UpdateMapUrl` | **SESSİZ HATA** | `CV` içinde bu alanlara bağlı **hiçbir form yok**; setter her seçimde boşuna 40+ il/ilçe/mahalle koleksiyonu yeniden kuruyor. `[VERIFIED]` |
| C10 | 215-219 | `MouseBinding` `LeftDoubleClick` | `OpenCustomerProfileCommand` + `SelectedCustomer` | `CVM:818-845`; CanExecute yok | `WorkspaceTabEngine` ile `CustomerDetailViewModel` açar | **ÇALIŞIYOR** | Çift tık tek tıkla birlikte seçim yarışına girebilir; `[LIKELY]` |
| C11 | 222-225 | `MenuItem` "Detaylı Müşteri Profilini Aç" | `OpenCustomerProfileCommand` + `SelectedCustomer` | aynı | aynı | **ÇALIŞIYOR** | — |
| C12 | 226-229 | `MenuItem` "Yeni Fiyat Teklifi Hazırla" | `CreateQuoteForCustomerCommand` + `SelectedCustomer` | `CVM:846-871` | `WorkspaceTabLauncher` teklif sekmesi | **ÇALIŞIYOR** | Müşteri yoksa `toast` uyarısı var. `[VERIFIED]` |
| C13 | 231-234 | `MenuItem` "Müşteriyi Sil / Arşive Al" | `DeleteCustomerCommand` + `SelectedCustomer` | `CVM:659-708`; CanExecute `IsCustomerSelected` | `CAS.DeleteAsync` → `IsDeleted=true` (149-166) | **KIRIK** | Onay var ama **etki önizlemesi yok**; cari/servis/teklif bağları görünmüyor; açık detay sekmesi bayat kalıyor. `[VERIFIED]` |
| C14 | 319 | `ui:Button` "<" | `PreviousPageCommand` | `PaginationViewModel:97-101`, CanExecute `HasPreviousPage` | `RefreshDataAsync` | **ÇALIŞIYOR** | Boş listede `1 / 0` gösterir (C15 notu). `[VERIFIED]` |
| C15 | 323 | `ui:Button` ">" | `NextPageCommand` | `PaginationViewModel:91-95`, CanExecute `HasNextPage` | aynı | **ÇALIŞIYOR** | `TotalPages=0` iken `CurrentPage=1` → "1 / 0". `[VERIFIED]` (`PaginationViewModel:64`, `CV:320-322`) |
| C16 | 331-336 | `components:InspectorDrawer` | `IsOpen`, `Title`, `Subtitle`, `ExpandToTabCommand`, `CloseCommand` | `CVM:411-421`, `518-530` | Yok (salt UI) | **ÇALIŞIYOR** | Esc, `InspectorDrawer` içinde `CloseCommand` varsa çalışır. `[VERIFIED]` |
| C17 | 366-369 | `Button` "Tam Sekmeye Aç (Müşteri Profili)" | `ExpandSelectedCustomerToTabCommand` | `CVM:524-530`; CanExecute `IsCustomerSelected` | `OpenCustomerProfile` | **ÇALIŞIYOR** | Inspector'ı kapatıp yeni sekme açar. `[VERIFIED]` |
| C18 | 371-375 | `Button` "Yeni Fiyat Teklifi Hazırla" | `CreateQuoteForCustomerCommand` + `SelectedCustomer` | `CVM:846-871` | Teklif sekmesi | **ÇALIŞIYOR** | C12 ile aynı. |
| C19 | 377-381 | `Button` "Müşteriyi Sil / Arşive Al" | `DeleteCustomerCommand` + `SelectedCustomer` | `CVM:659-708` | `CAS.DeleteAsync` | **KIRIK** | C13 ile aynı. |

**`CV` erişilebilirlik:** 3 `AutomationProperties.Name` (arama 91, boş durum 308, DataGrid satırı 212). `KeyBinding` 0; `Ctrl+F` global arama kutusuna gider (`MainContentView.xaml.cs:21-29`), müşteri aramasına **değil**. `[VERIFIED]`

### 1.4 `CustomerDetailView` — %100 kontrol envanteri (37/37)

| # | Satır | Kontrol & Etiket | Binding / Command + Parameter | VM & CanExecute | Servis/DB yazımı | Durum | Kök neden |
|---:|---|---|---|---|---|---|---|
| D01 | 33-34 | `Button` "← Geri" | `NavigateBackCommand` | `CDVM:1419-1425`; alias `BackCommand` (587) | `_navigationService.NavigateTo<CustomersViewModel>()` | **EKSİK** | Sabit `Module:CustomersViewModel` anahtarı mevcut listeyi aktive eder ama **yeni VM atılır** (eski liste durumu kalır); detay sekmesi kapanmaz. Detay anahtarı `Detail:...:{GetHashCode()}` olduğu için aynı müşteri her açılışta **yeni sekme** üretir. `[VERIFIED]` (`NavigationService:71-80`, `WTL:453-471`) |
| T01 | 126 | `TabItem` "Finans (Cari)" | - | `CDVM:829-871` | `Transactions` (Include) | **ÇALIŞIYOR** | Vade kovaları yalnız 3 tane (P1-08). |
| T02 | 287 | `TabItem` "Servis & Montaj Geçmişi" | - | `CDVM:700-719` | `_customer.ServiceJobs` | **EKSİK** | `ServiceJobHistory` kayıtları hiç sorgulanmıyor; `ServiceJobItems` (parça) ve kanıt navigation'ları yüklenmiyor; `RepairStatus`/garanti alanları yükleniyor ama UI'da gösterilmiyor. `[VERIFIED]` |
| T03 | 371 | `TabItem` "Satın Almalar" | — | `CDVM:641-643, 733-738` | `SalesOrders` (tümü, `Take` yok) | **EKSİK** | Müşteri başına binlerce satış varsa tümü çekilir; sayfalama yok. `[VERIFIED]` |
| T04 | 407 | `TabItem` "360° Zaman Çizelgesi" | — | `CDVM:740-807` | 5 kaynak birleşimi, `Take(100)` | **EKSİK** | Kaynaklar: manuel aktivite, iletişim, servis, satış, teklif. **Belge/DMS, ödeme, WhatsApp, e-posta yok.** `[VERIFIED]` |
| T05 | 451 | `TabItem` "Genel Bilgiler" | - | `CDVM:1325-1417` | Doğrudan `AppDbContext` | **KIRIK** | Uygulama servisi/`IUnitOfWork` yok; iyimser eşzamanlılık ve alan bazlı birleştirme yok (P0-02). |
| D02 | 172-174 | `Button` "WhatsApp Ekstre Gönder" | `SendWhatsAppStatementCommand` | `CDVM:1013-1052` | `Transactions` + `SalesOrders` okur, `WhatsApp` URL'i üretir | **EKSİK** | Gönderim **kullanıcı onayı** ve şablon denetimi olmadan dış URL açıyor; KVKK izni kontrol edilmiyor. `[LIKELY]` |
| D03 | 175-177 | `Button` "Cari Ekstre (PDF)" | `ExportAccountStatementPdfCommand` | `CDVM:1586-1634` | `SaveFileDialog.ShowDialog()` + `PdfService` + `Process.Start` | **EKSİK** | `ShowDialog()` UI thread'i bloklar; otomatik test edilemez; dosya DMS'e **arşivlenmiyor**. `[VERIFIED]` |
| D04 | 178-180 | `Button` "Tahsilat Al" | `AddPaymentCommand` | `CDVM:1216-1217` → `AddTransactionAsync(Payment)` (1222-1316) | Doğrudan `AppDbContext` (`1284`, `1297`) | **KIRIK** | Cari hareket yazımı uygulama servisini atlıyor; yalnız `Transaction` yazılıyor, kasa (`CashTransaction`) ve denetim izi **hiç oluşmuyor**. `[VERIFIED]` |
| D05 | 181-183 | `Button` "Borç Ekle" | `AddDebtCommand` | `CDVM:1219-1220` → aynı | Doğrudan `AppDbContext` | **KIRIK** | D04 ile aynı; vade tarihi sorulmuyor, `DueDateUtc` boş kalıyor → yaşlandırma `Date+15` varsayımına düşüyor. `[VERIFIED]` (`CDVM:854`) |
| D06 | 187-197 | `DataGrid` "Cari Hareketler" | `ItemsSource=Transactions` | `CDVM:723-731` | `Include(c => c.Transactions)` | **EKSİK** | `Transaction.RemainingAmount` dolu olsa da satır bazlı kalan/yaşlandırma DB'de hesaplanmıyor; tümü bellekte. `[VERIFIED]` |
| D07 | 267-271 | `Button` "İşe Git" (satır şablonu) | `DataContext.OpenTransactionWorkOrderCommand`, `RelativeSource AncestorType=UserControl`, `CommandParameter={Binding}` | `CDVM:886-951` | Servis işi sekmesi açar | **ÇALIŞIYOR** | `AncestorType=UserControl` **doğru**; `Window` hatası yok. `[VERIFIED]` |
| D08 | 272-276 | `Button` "Tahsilat" (satır şablonu) | `DataContext.RecordPartialPaymentCommand`, `AncestorType=UserControl`, `{Binding}` | `CDVM:952-1011`; CanExecute yok | Doğrudan `AppDbContext` (`972-999`) | **KIRIK** | Kısmi tahsilat da uygulama servisini atlıyor; fazla ödeme/negatif kalan kontrolü VM'e bırakılmış. `[VERIFIED]` |
| D09 | 294-296 | `Button` "🛠 Yeni Servis Kaydı Aç" | `CreateNewServiceJobCommand` | `CDVM:1426-1456`; alias `NewServiceJobCommand` (588) | `WorkspaceTabLauncher` servis sekmesi | **EKSİK** | Buton ham emoji içeriyor; müşteri/cihaz bağlamı yalnız `CustomerId` ile taşınıyor. `[VERIFIED]` |
| D10 | 298-306 | `DataGrid` "Servis Geçmişi" | `ItemsSource=ServiceJobs` | `CDVM:700-719` | `Include(c => c.ServiceJobs)` | **EKSİK** | Yalnız Id/tarih/durum/kategori/açıklama/tutar gösterilir; `RepairStatus`, `WarrantyEndDateUtc`, `IsRepeatRepair` yükleniyor ama kolon yok; `ServiceJobHistory` hiç sorgulanmıyor, `ServiceJobItems`/kanıt yüklenmiyor. `[VERIFIED]` (`CDV:307-365`) |
| D11 | 377-397 | `DataGrid` "Satın Almalar" | `ItemsSource=SalesOrders` | `CDVM:733-738` | `SalesOrders` tümü | **EKSİK** | D03/T03 ile aynı ölçek sorunu. |
| D12 | 420-421 | `TextBox` "Yeni timeline notu" | `NewTimelineNote`, `UpdateSourceTrigger=PropertyChanged` | `CDVM:1457-1506` | `CustomerActivities` doğrudan insert (`1469-1489`) | **KIRIK** | Not yazımı uygulama servisini atlıyor; `CreatedBy` oturumdan geliyor (`1476`) ama audit/aktivite kaydı tek `SaveChanges` dışında servis kuralı tanımlamıyor. `[VERIFIED]` |
| D13 | 422-423 | `Button` "+ Not Ekle" | `AddNoteCommand` | `CDVM:1457-1506` | aynı | **EKSİK** | Ham emoji; boş not `CanExecute` ile engellenmiyor; VM uyarı gösterip dönüyor (`1461-1465`). `[VERIFIED]` |
| D14 | 427-435 | `DataGrid` "Aktiviteler" | `ItemsSource=Activities` | `CDVM:803-807` | 5 kaynak, `Take(100)` | **EKSİK** | Timeline tek sorguda değil; 5 ayrı `Take(50)` + bellek birleşimi. `[VERIFIED]` |
| D15 | 468-471 | `RadioButton` "Bireysel" | `CustomerType` + `EnumToBooleanConverter`, `Individual` | `CDVM` setter 283/291; `CanSaveCustomer` 1318-1323 | `SaveCustomerAsync` | **ÇALIŞIYOR** | Kaydetmeden tip değişirse alanlar gizlenir ama değerler kalır; `[LIKELY]` |
| D16 | 472-475 | `RadioButton` "Kurumsal" | `Corporate` | aynı | aynı | **ÇALIŞIYOR** | — |
| D17 | 476-478 | `RadioButton` "Perakende / Gel-Al" | `WalkIn` | aynı | aynı | **ÇALIŞIYOR** | — |
| D18 | 489-491 | `TextBox` "TC Kimlik No" | `TcKimlikNo`; `IsReadOnly` = `!CanViewIdentityData` | `CDVM:453-491`; `PersonalDataProtectionService` | `SaveCustomerAsync` | **EKSİK** | Maskeleme var; **11 hane/checksum doğrulaması UI'da yok**, yalnız ortak helper. `[VERIFIED]` |
| D19 | 511 | `TextBox` "Şirket Ünvanı" | `CompanyName` | `CDVM:1325-1417` | aynı | **ÇALIŞIYOR** | — |
| D20 | 516-517 | `TextBox` "Vergi Numarası" | `TaxNumber`; `IsReadOnly` = `!CanViewIdentityData` | `CDVM:477-491` | aynı | **EKSİK** | 10 hane doğrulaması yalnız helper'da; alan altı hata yok. `[VERIFIED]` |
| D21 | 522 | `TextBox` "Vergi Dairesi" | `TaxOffice` | aynı | aynı | **ÇALIŞIYOR** | — |
| D22 | 543 | `TextBox` "Ad Soyad *" | `FullName` | `CDVM:172-180` | aynı | **ÇALIŞIYOR** | `CanSaveCustomer` boşluk kontrolü. |
| D23 | 548-549 | `TextBox` "Telefon *" | `PhoneNumber`; `IsReadOnly` = `!CanViewContactData` | `CDVM:186-201` | aynı; `NormalizePhoneNumber` | **EKSİK** | Normalize yalnız kayıtta; kullanıcı `0532` / `532` yazınca anlık maske/format yok. `[VERIFIED]` |
| D24 | 554-555 | `TextBox` "E-posta" | `Email`; `IsReadOnly` = `!CanViewContactData` | `CDVM:198-210` | aynı | **EKSİK** | Tekil e-posta/format doğrulaması kayıt anında; alan altı hata yok. `[VERIFIED]` |
| D25 | 583 | `ComboBox` "Şehir" | `ItemsSource=Cities`, `SelectedItem=SelectedCity`, `Text=City` | `CDVM:210-227`, `SetAddress` (341-...) | `SaveCustomerAsync` | **EKSİK** | `Text` + `SelectedItem` çift yönlü; kullanıcı yazarken `SetAddress` tetiklenmez, yalnız `SelectedCity` değişince. `[LIKELY]` |
| D26 | 587 | `ComboBox` "İlçe" | `Districts`/`SelectedDistrict`/`District` | aynı | aynı | **EKSİK** | İl seçilmeden liste boş; hata mesajı yok. |
| D27 | 591 | `ComboBox` "Mahalle" | `Neighborhoods`/`SelectedNeighborhood` | aynı | aynı | **EKSİK** | Aynı. |
| D28 | 596 | `TextBox` "Sokak/Cadde" | `Street` | `CDVM:240-252` | aynı | **ÇALIŞIYOR** | — |
| D29 | 600 | `TextBox` "Bina No" | `BuildingNo` | `CDVM:249-261` | aynı | **ÇALIŞIYOR** | — |
| D30 | 604 | `TextBox` "Daire No" | `ApartmentNo` | `CDVM:258-262` | aynı | **ÇALIŞIYOR** | — |
| D31 | 614-615 | `SmartNoteEditor` "Notlar" | `Text=CustomerNotes` | `CDVM:682` | aynı | **ÇALIŞIYOR** | Uzunluk sınırı UI'da yok (`MaxLength=2000` modelde). `[LIKELY]` |
| D32 | 620-624 | `Button` "💾 Değişiklikleri Kaydet" | `SaveCommand` (alias `SaveCustomerCommand`) | `CDVM:589`, `1325-1417`; CanExecute 1318-1323 | **Doğrudan `AppDbContext`** | **KIRIK** | Uygulama servisi/iyimser eşzamanlılık yok; ham emoji; `IsDirty` yok. `[VERIFIED]` |

**`CDV` erişilebilirlik:** `AutomationProperties.Name` **0**; `KeyBinding` **0**; `TabIndex` yok; 3 alanda `IsReadOnly` ile KVKK maskesi var (iyi). Tabular rakam yalnız 3 yerde (`141,149,157`).

### 1.5 `CustomerAddView` / `CustomerAddWindow` — %100 kontrol envanteri (21/21)

> `CAV` ve `CAW` içerik olarak **birebir aynı formdur** (aynı 4/3/3/1/10 sayıları, aynı 9 `AutomationProperties.Name`). `CAW` 4 satır daha uzundur (Window kabuğu: `Title`, `Height/Width`, `WindowStartupLocation`, `ResizeMode`). Aşağıdaki satırlar `CAV` içindir; `CAW` eşdeğeri parantez içinde verilmiştir.

| # | Satır (`CAV` / `CAW`) | Kontrol & Etiket | Binding / Command + Parameter | VM & CanExecute | Servis/DB yazımı | Durum | Kök neden |
|---:|---|---|---|---|---|---|---|
| A01 | 49 / 54 | `RadioButton` "Bireysel" | `NewCustomerType` + `EnumToBooleanConverter`, `Individual` | `CAVM:406-414` CanSave | `SaveAsync` | **ÇALIŞIYOR** | — |
| A02 | 52 / 57 | `RadioButton` "Kurumsal Şirket" | `Corporate` | aynı | aynı | **ÇALIŞIYOR** | — |
| A03 | 55 / 60 | `RadioButton` "Perakende / WalkIn" | `WalkIn` | aynı | aynı | **ÇALIŞIYOR** | — |
| A04 | 68 / 73 | `ui:TextBox` "T.C. Kimlik No" | `NewTcKimlikNo`; `ValidatesOnNotifyDataErrors=True`; `AutomationProperties.Name` | `CAVM:449-451` | `SaveAsync` | **ÇALIŞIYOR** | 11 hane/checksum `CustomerValidationHelper` içinde. |
| A05 | 87 / 92 | `ui:TextBox` "Şirket Ünvanı" | `NewCompanyName` | `CAVM:410` zorunlu (Kurumsal) | aynı | **ÇALIŞIYOR** | — |
| A06 | 101 / 106 | `ui:TextBox` "Vergi Numarası" | `NewTaxNumber` | `CAVM:452-454` | aynı | **ÇALIŞIYOR** | — |
| A07 | 109 / 114 | `ui:TextBox` "Vergi Dairesi" | `NewTaxOffice` | `CAVM:495` | aynı | **ÇALIŞIYOR** | — |
| A08 | 133 / 138 | `ui:TextBox` "Ad Soyad" | `FullName` | `CAVM:408` | aynı | **ÇALIŞIYOR** | — |
| A09 | 141 / 146 | `ui:TextBox` "Telefon" | `PhoneNumber` | `CAVM:409` | `NormalizePhoneNumber` (433) | **ÇALIŞIYOR** | — |
| A10 | 157 / 162 | `ui:TextBox` "E-posta" | `Email` | `CAVM` doğrulama | aynı | **ÇALIŞIYOR** | — |
| A11 | 165 / 170 | `DatePicker` "Doğum Tarihi" | `BirthDate` | `CAVM:489` | aynı | **ÇALIŞIYOR** | Gelecek tarih engeli yok. `[LIKELY]` |
| A12 | 188 / 193 | `ComboBox` "İl" | `Cities`/`SelectedCity` | `LoadCities` (538-544) | aynı | **ÇALIŞIYOR** | — |
| A13 | 193 / 198 | `ComboBox` "İlçe" | `Districts`/`SelectedDistrict` | `SetAddress` (200-...) | aynı | **ÇALIŞIYOR** | — |
| A14 | 205 / 210 | `ComboBox` "Mahalle" | `Neighborhoods`/`SelectedNeighborhood` | aynı | aynı | **ÇALIŞIYOR** | — |
| A15 | 210 / 215 | `ui:TextBox` "Sokak/Cadde" | `Street` | `CAVM:486` | aynı | **ÇALIŞIYOR** | — |
| A16 | 222 / 227 | `ui:TextBox` "Bina No" | `BuildingNo` | `CAVM:487` | aynı | **ÇALIŞIYOR** | — |
| A17 | 227 / 232 | `ui:TextBox` "Daire No" | `ApartmentNo` | `CAVM:488` | aynı | **ÇALIŞIYOR** | — |
| A18 | 239-242 / 244-247 | `ui:Button` "Mevcut Müşteri Kaydını Kullan" | `SelectExistingCustomerCommand`; `Visibility=HasDuplicateCustomer` | `CAVM:379-389` | `RequestClose(true)` — **kayıt oluşturmaz** | **SESSİZ HATA** | Buton "mevcut kaydı kullan" diyor ama yalnız formu kapatıyor; hangi müşterinin seçildiği çağırana **dönmüyor**. `[VERIFIED]` |
| A19 | 250-251 / 255-256 | `ui:Button` "Temizle" | `ClearFormCommand` | `CAVM:513-537` | Yok | **ÇALIŞIYOR** | `ExistingCustomer`, `ErrorMessage` ve tüm form alanları temizleniyor (`CAVM:533-535`). `[VERIFIED]` |
| A20 | 254 / 259 | `ui:Button` "İptal" | `CancelCommand`, `IsCancel=True` | `CAVM:554-558` | `RequestClose(false)` | **ÇALIŞIYOR** | — |
| A21 | 255-256 / 260-261 | `ui:Button` "Müşteriyi Kaydet" | `SaveCommand`, `IsDefault=True` | `CAVM:406-511`; CanExecute 406-414 | **Doğrudan `context.Customers.Add` + `SaveChangesAsync`** (430, 498-499) | **KIRIK** | Uygulama servisi, transaction, kod üretim kilidi yok (P0-01). |

**`CAV`/`CAW` erişilebilirlik:** 9 `AutomationProperties.Name` (form + 8 alan), 6 `HelpText`, 1 `LiveSetting=Assertive` (hata özeti) — **modülün en iyi erişilebilir ekranı**. Buna karşın `CAW` **ölü** olduğu için bu emeğin bir kısmı boşa gidiyor.

### 1.6 Envanter dışı ama kritik: çift XAML sorunu

| Kanıt | Bulgu |
|---|---|
| `CAV` 261 satır, `CAW` 265 satır; aynı 4 `ui:Button`, 3 `RadioButton`, 3 `ComboBox`, 1 `DatePicker`, 10 `ui:TextBox`, 9 `AutomationProperties.Name` | İçerik **birebir kopya**. `CAW` yalnız Window kabuğu + `CloseWindow_Click` ekliyor. `[VERIFIED]` |
| `App.xaml:161-163` | `CustomerAddViewModel` → `CustomerAddView` (sekme yolu). `[VERIFIED]` |
| `WTL:149-190` | `OpenAddCustomerTab` `CustomerAddViewModel` + `CustomerAddView` barındırıyor; `ConfirmCloseAsync` var. `[VERIFIED]` |
| `select-string new CustomerAddWindow` (obj hariç) | **Hiçbir canlı kod `new CustomerAddWindow` çağırmıyor.** Yalnız `DirectSalesViewModel:478` `QuickCustomerAddWindow` kullanıyor. `[VERIFIED]` |
| `CAW:1-12` | `Title="Yeni Müşteri Ekle" Height="640" Width="640"` — modal kopya. | 

**Sonuç:** `CustomerAddWindow.xaml` + `.xaml.cs` **yetim**. İki kopya zamanla ayrışacak; düzeltmelerin yarısı ölü dosyaya gidecek. Paket A1'de silinmeli (veya tek kaynak `CAV`'e indirgenmeli). `[VERIFIED]`

---

## 2. Altı Zorunlu Akış İzleme

### F1 — İlk açılış / 0 müşteri / 500k sorgu

**Akış:** `MainContentViewModel` → `NavigateTo<CustomersViewModel>` → ctor `CVM:423-457` → `RefreshDataAsync()` → `CRS.GetPagedAsync(null, null, 1, 20)`.

| Adım | Kanıt | Bulgu |
|---|---|---|
| DI + ctor | `CVM:423-457` | `NavigationService`, `ILogger<CustomersViewModel>`, `IToastService`, `ILoadingService`, `ICustomerAppService`, `ICustomerReadService`, `IQuotationLauncher`, `IDialogService`, `ISavedViewService?`, `IWorkspaceTabLauncher?` enjekte; ctor sonunda `LoadSavedViewsAsync` + `RefreshDataAsync().SafeFireAndForget(...)`. `[VERIFIED]` |
| Sorgu | `CRS:36` | `context.Customers.AsNoTracking().Where(c => !c.IsDeleted)` — global filtre zaten `DBX:147-161`'de var, burada **tekrar** ediliyor (zararsız, gereksiz). `[VERIFIED]` |
| Arama yok | `CRS:38-56` | `searchText` boş → filtre yok. `[VERIFIED]` |
| Tip kırılımı | `CRS:58-67` | `GroupBy(c => c.Type)` → **tam tablo taraması**; 500k'da her sayfa yüklemesinde. `[VERIFIED]` |
| Filtre sayısı | `CRS:73` | `filteredQuery.CountAsync()` — ikinci tam tarama. `[VERIFIED]` |
| Sayfa | `CRS:75-97` | `Math.Clamp(pageSize,1,200)`, `OrderByDescending(c => c.Id)`, `Skip((page-1)*size)`, `Take(size)`. Boş aramada PK index'i kullanılabilir. `[VERIFIED]` |
| 500k maliyeti | 3 sorgu | `GroupBy` + `Count` + `Page` = **3 tam/yarı tarama**. `Skip` derin sayfada O(n). Keyset (`CRS:117-...`) var ama **çağrılmıyor** (`ICustomerReadService` yalnız `GetPagedAsync`). `[VERIFIED]` |
| 0 müşteri | `CV:305-309` | `KmEmptyState` `HasItems=false` ile görünür; doğru. Ancak `TotalPages=0`, `CurrentPage=1` → **"1 / 0"** (`CV:320-322`). `[VERIFIED]` |
| İlk boyama | `CV:193-203` | `RowHeight=54`, satır/kolon sanallaştırma + `Recycling` açık — iyi. `[VERIFIED]` |

**Hüküm:** 0 müşteri doğru; 500k'da sorgu sayısı ve `GroupBy` maliyeti kabul edilemez. `GetKeysetPageAsync` yazılmış ama bağlanmamış → **ölü optimize kod**.

### F2 — Yeni müşteri (zorunlu alanlar, mükerrer telefon/VKN/isim, `SearchAsync`, UTC, transaction, kayıt sonrası seçim)

**Akış:** `CV:45` → `CVM:811-816` → `WTL:149-190` → `CAVM` → `SaveAsync` (415-511).

| Adım | Kanıt | Bulgu |
|---|---|---|
| Zorunlu alan | `CAVM:406-414` | `FullName`, `PhoneNumber`, `Corporate ⇒ CompanyName`, `!HasErrors`, `!IsBusy`. `[VERIFIED]` |
| Ortak doğrulama | `CAVM:433-447` | `CustomerValidationHelper.ValidateCustomerInput(..., requirePhone:true)`; TC/VKN/telefon/e-posta kuralları tek yerde. `[VERIFIED]` |
| Mükerrer kalkanı | `CAVM:456-473` | Telefon (son 10 hane normalize), TC, VKN; `AsNoTracking` sorgu. **İsim benzerliği yok.** `[VERIFIED]` |
| Aynı isim | — | `FullName` mükerrer kontrolü **yok**; "Ayşe Yılmaz" iki kez açılabilir. `[VERIFIED]` |
| `SearchAsync` | `CAS:61-87` | `ToLower().Contains` — PostgreSQL `ILIKE` değil, indeks kullanamaz; **hiçbir müşteri VM'i çağırmıyor** (yalnız servis testleri). Ölü + 500k bombası. `[VERIFIED]` |
| UTC | `CAVM:490` | `CreatedDate = DateTime.UtcNow`; `BaseEntity` varsayılanı da UTC. `[VERIFIED]` |
| Kod üretimi | `CAVM:474`, `545-551` | `"MŞ-{year}-{count+1:D4}"`, `Count(...StartsWith)` — **yarış koşulu**: eşzamanlı iki kayıt aynı kodu üretir; unique index/sequence yok. `[VERIFIED]` |
| Transaction | `CAVM:430-499` | **Yok.** Tek `SaveChangesAsync` yalnız müşteri satırını yazar; `CustomerActivity`/audit hiç oluşmaz. `IUnitOfWork` ve CAS atlanır. `[VERIFIED]` |
| Uygulama servisi | - | `CAS.CreateAsync` **atlanıyor**; `IUnitOfWork`'in tek `SaveChanges` sınırı ve kod benzersizlik kontrolü devre dışı. (CAS de audit/aktivite yazmıyor; bu boşluk A1-01'de kapatılmalı.) `[VERIFIED]` |
| Kayıt sonrası | `CAVM:501` → `WTL:169-178` | `RequestClose(true)` → `WorkstationDataChangedEvent("Customer")` + `onSaved` → `RefreshDataAsync`. **Yeni ID seçilmiyor/açılmıyor.** `[VERIFIED]` |
| Mükerrer UI | `CAV:239-242` | "Mevcut Müşteri Kaydını Kullan" yalnız kapatıyor; çağırana ID dönmüyor. `[VERIFIED]` |

**Hüküm:** Form doğrulaması iyi; **yazma yolu üretim için yetersiz** (transaction yok, kod yarışı var, `SearchAsync` ölü, kayıt sonrası seçim yok).

### F3 — Seçim / detay / düzenleme (A→B yarışı, gereksiz `.Include`, `IsDirty`/`ConfirmCloseAsync`, kapat-aç kalıcılığı)

**Akış:** `CV:187` seçim → `CVM:133-169` → `OpenCustomerProfile` (818-845) → `CDVM.InitializeAsync` (163-167) → `LoadCustomerDataAsync` (598-827).

| Adım | Kanıt | Bulgu |
|---|---|---|
| A→B yarışı | `CDVM:163-167`, `598-827` | `_customerId = customerId; await Load...` — **nesil/iptal jetonu yok**. Hızlı A→B seçiminde A'nın `await`'i B'nin `_customerId`'sini ezer; son yazan kazanır → **yanlış müşteri detayı**. `[VERIFIED]` (`P0-03`) |
| Gereksiz `.Include` | `CDVM:614-619` | `Include(ServiceJobs).Include(Transactions).ThenInclude(ServiceJob).AsSplitQuery()`. `AsSplitQuery` iyi; ancak `ThenInclude(ServiceJob)` **hiç kullanılmıyor** (timeline yalnız `ServiceJobId` okuyor) → gereksiz join. **`CustomerAssets`, `Attachments`, `MaintenanceContracts` yok** — DMS/360 imkânsız. `[VERIFIED]` |
| Ek sorgular | `CDVM:641-661` | `SalesOrders` (tümü), `CustomerActivities` `Take(50)`, `Interactions` `Take(50)`, `Quotes` `Take(50)` — **4 ayrı sorgu**, paralel değil. `[VERIFIED]` |
| UI doldurma | `CDVM:665-811` | `Dispatcher.InvokeAsync` içinde tüm koleksiyonlar; büyük müşteride UI thread uzun bloke. `[LIKELY]` |
| `IsDirty` | **yok** | `CDVM` içinde `IsDirty`/`ConfirmCloseAsync` yok; `WTL:180-186` yalnız **`CustomerAddViewModel`** için `ConfirmCloseAsync` kuruyor. `[VERIFIED]` |
| Kapat-aç | `CV`→`CDVM` | Sekme kapanınca `CDVM` atılır; kaydedilmemiş değişiklik **sorulmadan** kaybolur. `[VERIFIED]` |
| Kalıcılık | `CDVM:1325-1417` | Kaydet → `SaveChangesAsync` → `_customer` alanları güncellenir (1396-1416). Kapat-aç → DB'den taze. `[VERIFIED]` |
| Segment/Etiket | `CDV:68-103` | Segment **rozet**, Etiketler **salt metin**. `SaveTagsCommand` (1508-1552) ve `SaveSegmentCommand` (1553-1585) VM'de var, **XAML'de bağlı değil**. `[VERIFIED]` (`P1-06`) |
| Doğum tarihi | `CDV` | `BirthDate` VM'de yükleniyor (697) ama **DatePicker yok** → düzenlenemez. `[VERIFIED]` |

**Hüküm:** Detay ekranı "okuma" olarak zengin, "yazma" olarak **kontrolsüz**: tek kaydet butonu, kirli durum yok, sekme kapanışında veri kaybı, A→B yarışı.

### F4 — Arama / filtre / temizle / sırala / 500k sayfalama (telefon `0532`/`532`, adres, etiket, bakiye/segment, Türkçe `İ/ı`, `ILike`, `Skip/Take`/keyset + `CountAsync`)

| Alt akış | Kanıt | Bulgu |
|---|---|---|
| Metin arama | `CRS:38-56` | 6 alanda `EF.Functions.ILike` + rakam normalizasyonu (`0532`/`532` yakalanır). **İyi.** `[VERIFIED]` |
| Telefon `0532` / `532` | `CRS:42-55` | `NormalizePhoneNumber` + `digitsOnly` + `Replace` zinciri → `Contains`. `0532...` ve `532...` eşleşir. `[VERIFIED]` |
| Adres | `CRS:50` | Yalnız `City` `ILike`. **İlçe/mahalle/sokak araması yok.** `[VERIFIED]` |
| Etiket | — | `Tags` aramaya **dahil değil**; `Customers` tablosunda indeks de yok. `[VERIFIED]` |
| Bakiye/segment | — | `GetPagedAsync` parametrelerinde **yok**; UI'da filtre yok. `[VERIFIED]` |
| Türkçe `İ/ı` | `CRS:46-55` | PostgreSQL `ILIKE` + veritabanı collation'ına bağlı. `İ`/`i` ve `I`/`ı` davranışı **garanti değil**; test yok. `[LIKELY]` |
| `ILike` | `CRS:46-51` | Doğru operatör; ancak `%term%` **leading wildcard** → B-tree kullanamaz; `pg_trgm` GIN indeksi yok. `[VERIFIED]` |
| Sıralama | `CV:238-302` | Kolon başlıklarına `SortMemberPath`/`CanUserSort` yok; yalnız `OrderByDescending(Id)` sabit. **Kullanıcı sıralayamaz.** `[VERIFIED]` |
| Sayfalama | `CRS:75-97` | `Skip/Take` + `CountAsync` var; keyset (`117+`) **kullanılmıyor**. `[VERIFIED]` |
| KPI tutarlılığı | `CRS:59-67`, `CVM:548-552` | Tip sayıları **arama filtresine** göre; "Toplam Müşteri" etiketi aramada değişir. Tip filtresi aktifken KPI'lar tüm tipleri gösterir. **Etiket/veri uyumsuz.** `[VERIFIED]` |
| Çift refresh | `CVM:86-91`, `PaginationViewModel:29-32` | `CurrentPage=1` + doğrudan `RefreshDataAsync` → 2 eşzamanlı sorgu. `[VERIFIED]` |
| Boş sonuç | `CV:305-309` | `KmEmptyState` doğru; sayfalama "1 / 0". `[VERIFIED]` |

**Hüküm:** Arama SQL'e taşınmış (iyi), fakat **etiket/adres/segment/bakiye yok**, sıralama yok, trigram indeksi yok, KPI semantiği yanlış, çift sorgu var.

### F5 — Silme / pasife alma / cari ekstre / canlı senkron (`WorkstationDataChangedEvent` — İletişim, Tamir, İş Emri, Teklif, Cari)

| Alt akış | Kanıt | Bulgu |
|---|---|---|
| Silme | `CVM:659-708` | Onay → `CAS.DeleteAsync` → `IsDeleted=true` (`CAS:149-166`). **Soft delete.** `[VERIFIED]` |
| Etki | `CAS:161` | Yalnız `Customer.IsDeleted`; `Transactions`, `ServiceJobs`, `Quotes`, `SalesOrders`, `Attachments` **dokunulmuyor**. Global filtre yalnız `Customer`'ı gizler; cari/servis kayıtları "sahipsiz" kalır. `[VERIFIED]` |
| Pasife alma | `CustomerSegment.Passive` | Silme ile karışık; ayrı "pasife al" komutu yok. Segment düzenlenemediği için **pasife alma pratikte imkânsız**. `[VERIFIED]` |
| Cari ekstre | `CDVM:1586-1634` | PDF üretir, `Process.Start`; **DMS'e arşivlemez**, müşteriye göndermez (WhatsApp ayrı). `[VERIFIED]` |
| Yayıncılar | `WTL:174` "Customer", `WTL:216/224` "Interaction", `WTL:77/366/444` "ServiceJob/Quote/Handover" | Müşteri kaydı `"Customer"` yayınlıyor. `[VERIFIED]` |
| Dinleyiciler | `CDVM:132-156`; `CVM` **hiç** | `CDVM` `CustomerInteractionChangedEvent`'i (müşteri eşleşirse) ve `WorkstationDataChangedEvent` içinde yalnız `"ServiceJob"`/`"CustomerLedger"` kapsamlarını dinliyor; `"Customer"`, `"Quote"`, `"Handover"` kapsamları **yok sayılıyor**. `CVM` hiçbir olaya abone değil. `[VERIFIED]` |
| Sonuç | - | İletişim değişimi açık detayı `CustomerInteractionChangedEvent` ile tazeler; ancak `"Customer"` kapsamı yok sayıldığı için **müşteri alanı güncellemeleri** detaya yansımaz ve başka modülden yeni/güncel müşteri gelince **liste tazelenmez**. `[VERIFIED]` (`P0-06`) |
| Sekme kapanışı | `WTL:180-186` | `ConfirmCloseAsync` yalnız ekleme formunda; detayda yok. `[VERIFIED]` |

**Hüküm:** Silme "arşiv" gibi davranmıyor (bağlı kayıtlar duruyor), pasife alma UI'sı yok, canlı senkron müşteri kapsamında **kopuk**.

### F6 — `1366×768` + 200 px sidebar + 3 tema (`PremiumLight`, `MidnightDark`, `Glassmorphism`), 4.5:1, sıfır emoji, tabular rakam, `Ctrl+N/S/F/R/Esc`, `AutomationProperties.Name`

| Kriter | Kanıt | Sonuç |
|---|---|---|
| Pencere | `MainWindow.xaml:11-12` | `1360×720`, `MinWidth=960`, `MinHeight=620`. 1366×768'de 100% DPI'da **sığar**. 125% DPI'da 1088×614 → min yükseklik altına düşer; dikey kaydırma yok. `[LIKELY]` |
| Sidebar | `MainContentViewModel.cs:80` | `52/200 px`. 1360-200=1160 px içerik; `CV` 3 kolon (liste + 420 px inspector) → 740 px liste, yeterli. `[VERIFIED]` |
| `CDV` yüksekliği | `CDV:25-30` | Header + TabControl; `Genel Bilgiler` `ScrollViewer` (452) var, diğer sekmeler `DataGrid` `*` — 768'de dikey taşma riski düşük. `[LIKELY]` |
| Emoji | `CDV:33,50,97,222,226,294,422,620` | **8 satır**. `CV/CAV/CAW`: 0. `[VERIFIED]` |
| Tabular rakam | `CDV:141,149,157`; `CV:301` | `CDV`'de 3, `CV`'de 0 (tutar kolonu `StringFormat` ama `Typography` yok). Para hizası bozuk. `[VERIFIED]` |
| Tema kaynakları | 3 tema | `SurfacePageBrush`, `Ds*`, `Status*` tüm anahtarlar üç temada tanımlı. `[VERIFIED]` |
| Kontrast | hesaplandı | Aşağıdaki tablo. **Üç temada da ihlal var.** `[VERIFIED]` |
| `Ctrl+S` | `MainWindow.xaml.cs:287-294, 324-340` | `TrySaveActiveTab` yansımayla `SaveCommand`/`SaveCustomerCommand` arar → `CDVM` ve `CAVM` için **çalışır**. `[VERIFIED]` |
| `Ctrl+F` | `MainContentView.xaml.cs:21-29` | Global arama kutusuna odaklanır; **müşteri aramasına değil**. `[VERIFIED]` |
| `Ctrl+N` | — | Müşteri modülünde **yok**; yalnız `CustomerInteractionsView.xaml.cs:40` ve `ManagerAgendaView.xaml.cs` var. `[VERIFIED]` |
| `Ctrl+R` | — | Müşteri modülünde **yok**. `[VERIFIED]` |
| `Esc` | `MainWindow.xaml.cs:271-285` | Komut paleti / sekme çekmecesi kapatır; inspector `InspectorDrawer` kendi `CloseCommand`'ını çalıştırır (C16). **Liste aramasını temizlemez.** `[VERIFIED]` |
| `AutomationProperties` | `CV:3`, `CDV:0`, `CAV:9`, `CAW:9` | Detay ekranı ekran okuyucu için **isimsiz**; en iyi kapsama ekleme formunda. `[VERIFIED]` |
| Odak sırası | — | `TabIndex` yok; DataGrid + 11 TextBox + 3 ComboBox doğal sırayla. `[LIKELY]` |

**Kontrast tablosu (WCAG 2.1, gerçek XAML anahtarlarıyla hesaplanmış):**

| Öğe (gerçek ön plan / arka plan) | PremiumLight | MidnightDark | Glassmorphism |
|---|---:|---:|---:|
| Segment **VIP** — `TextOnStatusBrush` / `WarningBrush` | 5,60 ✅ | **1,52 ❌** | 11,22 ✅ |
| Segment **Potential** — `TextOnStatusBrush` / `SuccessBrush` | **2,50 ❌** | **1,59 ❌** | 9,74 ✅ |
| Segment **AtRisk** — `TextOnStatusBrush` / `DangerBrush` | **3,70 ❌** | **2,52 ❌** | 6,77 ✅ |
| Segment **Passive** — `DsTextPrimaryBrush` / `StatusNeutralBg` | 15,92 ✅ | 15,06 ✅ | 13,18 ✅ |
| Segment **New** — `TextOnStatusBrush` / `InfoBrush` | **2,66 ❌** | **2,32 ❌** | 7,36 ✅ |
| Sadakat rozeti — `TextOnStatusBrush` / `ThemeWarning` | 5,60 ✅ | **1,52 ❌** | 11,22 ✅ |
| Doğum günü rozeti — `TextOnStatusBrush` / `ThemeError` | **3,70 ❌** | **2,52 ❌** | 6,77 ✅ |
| Tip rozeti Bireysel — `StatusSuccessFg` / `StatusSuccessBg` | 6,49 ✅ | 8,55 ✅ | **1,26 ❌** |
| Tip rozeti Kurumsal — `StatusWarningFg` / `StatusWarningBg` | 6,37 ✅ | 8,97 ✅ | **1,16 ❌** |
| Tip rozeti Perakende — `StatusInfoFg` / `StatusInfoBg` | 7,15 ✅ | 5,78 ✅ | **1,41 ❌** |
| Cari Tahsilat — `ThemeSuccess` / `StatusSuccessBg` | 6,49 ✅ | 8,55 ✅ | **1,00 ❌** |
| Cari Borç — `ThemeError` / `StatusErrorBg` | **3,95 ❌** | 5,84 ✅ | **1,00 ❌** |
| Servis Bekliyor — `StatusWarningFgDark` / `StatusWarningBg` | 6,37 ✅ | 8,97 ✅ | **1,16 ❌** |
| Servis İşlemde — `StatusInfoFgDark` / `StatusInfoBg` | 7,15 ✅ | 5,78 ✅ | **1,41 ❌** |
| Servis Tamamlandı — `ThemeSuccess` / `StatusSuccessBg` | 6,49 ✅ | 8,55 ✅ | **1,00 ❌** |
| Servis İptal — `ThemeError` / `StatusErrorBg` | **3,95 ❌** | 5,84 ✅ | **1,00 ❌** |
| Birincil buton — `TextOnAccentBrush` / `AccentPrimaryBrush` | 6,70 ✅ | **3,68 ❌** | **4,47 ❌** |

**Kök neden:** `Theme.Glassmorphism.xaml` içinde `StatusSuccessBg = StatusSuccessFg = #34D399`, `StatusWarningBg = ThemeWarning = #FBBF24`, `StatusInfoBg = #60A5FA`, `StatusErrorBg = ThemeError = #F87171`. Rozet metni çoğu yerde aynı ailenin açık tonu (`Status*Fg`, `ThemeSuccess/ThemeError`) olduğu için oran **1,00–1,41:1**. PremiumLight'ta `DangerBrush #DC2626` üzerine koyu `TextOnStatusBrush #0F172A` 3,70 ❌; `ThemeError #DC2626` metni `StatusErrorBg #FEE2E2` üzerinde 3,95 ❌. Midnight'da açık `Status*` zeminler üzerine **açık** `TextOnStatusBrush` 1,52–2,52. `Passive` segmenti `DsTextPrimaryBrush` kullandığı için üç temada da geçer; `Cari Borç`/`Servis İptal` ise PremiumLight'ta `StatusErrorFg` yerine `ThemeError` kullandığı için 3,95'e düşer. `[VERIFIED]`

---

## 3. Veritabanı, 500k Ölçek, Kapanış & Tema Kusurları

### 3.1 P0 — Üretimde veri bozan / engelleyen

| ID | Bulgu | Kanıt | Etki |
|---|---|---|---|
| **P0-01** | Yeni müşteri doğrudan `AppDbContext`'e yazıyor; `ICustomerAppService`, `IUnitOfWork`, transaction yok | `CAVM:430, 498-499`; `CAS:89-113` atlanıyor | `CustomerActivity`/audit oluşmaz; kod benzersizlik kontrolü ve işlem sınırı atlanır |
| **P0-02** | Detay kaydı ikinci doğrudan yazma; iyimser eşzamanlılık yok | `CDVM:1332, 1394` | İki kullanıcı aynı müşteriyi düzenlerse **son yazan kazanır**, uyarı yok |
| **P0-03** | A→B seçim yarışı: `LoadCustomerDataAsync` nesil/iptal jetonu taşımıyor | `CDVM:163-167, 598-827` | Hızlı seçimde **yanlış müşterinin** cari/servis verisi görünür |
| **P0-04** | DMS erişilemez: detayda belge sekmesi yok, `AttachmentService` çağrılmıyor | `CDV` (5 sekme), `ATS:41,139` | Belge yükleme/arama/arşiv **yok**; `Attachment` tablosu boş kalır |
| **P0-05** | Silme yalnız `Customer.IsDeleted`; bağlı kayıtlar duruyor | `CAS:161` | "Arşivlenen" müşterinin cari/servis/teklifleri sahipsiz; raporlar şişer |
| **P0-06** | Canlı senkron kopuk: `CVM` hiçbir olaya abone değil; `CDVM` `WorkstationDataChangedEvent` içinde yalnız `"ServiceJob"`/`"CustomerLedger"` dinliyor | `CVM` (hiç `Subscribe` yok); `CDVM:132-156` | Başka modülden müşteri ekleme/güncelleme listeye; `"Customer"`/`"Quote"`/`"Handover"` kapsamları açık detaya yansımaz |
| **P0-07** | `CustomerAsset` var, UI yok, yükleme yok | `MiscModels.cs:8-22`; `CDVM:614-619` | Cihaz envanteri/garanti/servis geçmişi bağı kurulamaz → Customer 360 imkânsız |
| **P0-08** | `CustomerAddWindow` yetim kopya | `CAW` (265 satır); canlı `new` yok | Bakım ikiye bölünür; düzeltme ölü dosyaya gider |

### 3.2 P1 — 500k, arama, kapanış, UX

| ID | Bulgu | Kanıt |
|---|---|---|
| **P1-01** | Her aramada 2 eşzamanlı `RefreshDataAsync` | `CVM:86-91` + `PaginationViewModel:29-32` |
| **P1-02** | `GetPagedAsync` 3 tarama: `GroupBy` + `Count` + `Skip/Take`; keyset ölü | `CRS:58-97, 117+` |
| **P1-03** | `%term%` leading wildcard; `pg_trgm` indeksi yok | `CRS:41-55`; `DBX:248-251` yalnız B-tree |
| **P1-04** | KPI etiketi/verisi uyumsuz ("Toplam" = arama sonucu; alt bilgi `TotalCount=FilteredCount`, kart `TotalCustomers`) | `CRS:67, 99-105`; `CVM:548-552`; `CV:315` |
| **P1-05** | Boş listede "1 / 0" | `CV:320-322`; `PaginationViewModel:64` |
| **P1-06** | Segment/Etiket/Doğum tarihi düzenlenemiyor; `SaveTags/SaveSegment` ölü | `CDV:68-103`; `CDVM:1508-1585` |
| **P1-07** | Inspector adresi eksik: DTO'da `Neighborhood/Street/BuildingNo/ApartmentNo` yok | `CustomerListItemDto.cs:11-24`; `CVM:557-571` |
| **P1-08** | Yaşlandırma 3 kova (vadesi ≤7 gün yaklaşan, 1-30 gecikme, 30+ gecikme); istenen 0-30/31-60/61-90/90+ | `CDVM:848-863`; `CDV:135-167` (4 kutulu şerit: 3 yaşlandırma + son tahsilat) |
| **P1-09** | `MergeWithTargetCustomerAsync` UI'da bağlı değil | `CVM:872-916`; hiçbir XAML'de `MergeWithTargetCustomer` yok |
| **P1-10** | `SearchAsync` `ToLower().Contains` (indekssiz, ölü) | `CAS:61-87` |
| **P1-11** | `ExportAccountStatementPdf` `ShowDialog()` + `Process.Start`; DMS arşivi yok | `CDVM:1604-1625` |
| **P1-12** | `NavigateBack` yeni `CustomersViewModel` üretir; sabit anahtar nedeniyle yeni VM atılır, detay sekmesi açık kalır | `CDVM:1423`; `NavigationService:45-80` |
| **P1-13** | `CustomerAddView` "Mevcut kaydı kullan" ID döndürmüyor | `CAV:239-242`; `CAVM:379-389` |
| **P1-14** | `CV` DataGrid sıralanamıyor | `CV:187-302`; `SortMemberPath` yok |
| **P1-15** | 3 temada rozet kontrastı < 3:1 (Glass'ta 1,00–1,41) | Bölüm 2/F6 tablosu |
| **P1-16** | `CVM.SaveCustomer` DTO'su `CustomerCode`, `Segment`, `Tags`, `BirthDate` alanlarını doldurmuyor; komut bağlanırsa güncellemede bu alanları **boşaltır**, oluşturmada kodsuz müşteri yazar | `CVM:608-625`; `CustomerCreateUpdateDto.cs:13,31-33`; `MappingExtensions.cs:78,96-98` |
| **P1-17** | `CVM.SaveCustomer` yolu `CustomerValidationHelper`'ı ve mükerrer kalkanını atlıyor; kurallar yalnız CAVM/CDVM'de | `CVM:601-657`; `CAVM:433-473`; `CDVM:1337-1372` |
| **P1-18** | Aynı müşteri detayı her açılışta yeni sekme üretir (`GetHashCode()` tabanlı anahtar); stabil `customer-{id}` anahtarlı `OpenCustomerDetailTab` kullanılmıyor | `CVM:818-845`; `NavigationService:72-76`; `WTL:453-471` |

### 3.3 Kapanış ve kalıcılık

| Senaryo | Davranış | Kanıt |
|---|---|---|
| `CDVM` sekmesi kapat | Kaydedilmemiş değişiklik **sorulmadan** kaybolur | `WTL` yalnız `CustomerAddViewModel` için `ConfirmCloseAsync` (180-186) |
| `CAVM` sekmesi kapat | `FullName` doluysa onay sorar | `WTL:180-186` |
| `CAVM` kaydet | `RequestClose(true)` → sekme kapanır, liste yenilenir, **yeni kayıt seçilmez** | `CAVM:501`; `WTL:169-178` |
| `CDVM` kaydet | `SaveChangesAsync`, `_customer` alanları güncellenir; sekme açık kalır | `CDVM:1394-1416` |
| `CDVM` kapat-aç | DB'den taze yüklenir; `Tags/Segment/BirthDate` yüklenir ama **düzenlenemez** | `CDVM:694-698` |
| Uygulama çökerse | `CAVM` yarım formu kaybolur; `CDVM` değişiklikleri kaybolur | Taslak/otomatik kayıt yok |

### 3.4 Çift XAML ve `AncestorType=Window` denetimi

| Kontrol | Sonuç |
|---|---|
| `AncestorType=Window` — dört müşteri XAML'i | **0**. Hiç yok. `[VERIFIED]` |
| `AncestorType=UserControl` — `CDV` | **2** (satır 270, 275) — doğru kullanım. `[VERIFIED]` |
| `AncestorType=Window` — diğer modüller | WorkOrder/PdfImport/MaterialKit/QuickInteraction/StockTransfer/FaultTicket/DirectSales/SalesReturn/Installation pencerelerinde var; bu dilimde **hata yok**. `[VERIFIED]` |
| `ShowDialog()` — müşteri modülü | `CDVM:1611` (SaveFileDialog). `CAW.xaml.cs` `DialogResult`/`Close` kullanıyor ama ölü. `[VERIFIED]` |
| `CAV` vs `CAW` | İçerik kopya; `CAW` 4 satır Window kabuğu fazla. `[VERIFIED]` |
| `CAV` gerçek host | `App.xaml:161-163` + `WTL:149-190`. `[VERIFIED]` |
| `CAW` canlı referans | **0** (obj hariç). `[VERIFIED]` |

### 3.5 Veritabanı nesne durumu

| Nesne | Durum | Kanıt |
|---|---|---|
| `Customers` indeksleri | `FullName`, `PhoneNumber`, `CustomerCode`, `CreatedDate` — **trigram yok, `Segment`/`Tags`/`Type` bileşik indeksi yok** | `DBX:242-252` |
| `Attachments` | Tablo var (`InitialCreate:43-62`), **eski şema**: `FilePath` + `Path` çift alan, FK yok, indeks yok, SHA-256 yok | `MiscModels.cs:38-51`; `InitialCreate:48-57` |
| `ServiceJobEvidence` | **Doğru örnek**: `RelativePath`, `Sha256`, `Kind`, `CapturedAtUtc`, `(ServiceJobId,Sha256)` unique partial index | `ServiceJobEvidence.cs:30-66`; `DBX:471-492` |
| `CustomerAssets` | Tablo var, UI yok; garanti alanı yok | `MiscModels.cs:8-22`; `InitialCreate:376` |
| `MaintenanceContracts` | Tablo var, UI yok | `MiscModels.cs:24-36` |
| `CustomerActivities` | Timeline manuel notları burada; 5 kaynak ayrı ayrı birleştiriliyor | `CustomerActivity.cs:10-43`; `CDVM:740-807` |
| Soft-delete filtresi | Global `HasQueryFilter` var; `Transaction`/`ServiceJob` için ayrı filtre yok | `DBX:147-161` |
| UTC | `Customer.CreatedDate`, `Transaction.Date` UTC varsayılan; `DueDateUtc` UTC | `BaseEntity.cs:17`; `SalesModels.cs:78,88` |

---

## 4. Gerçek Hayat Ürün Yükseltme Blueprint'i (Akıllı DMS + Customer 360)

### 4.1 Hedef mimari (tek doğru, tek yazma yolu)

```
UI (CV / CDV / CAV)
   │  yalnız komut
   ▼
ICustomerAppService (CreateAsync / UpdateAsync / DeleteAsync / MergeAsync)
   │  transaction + RBAC + audit + domain kuralları
   ▼
ICustomerDocumentService (DMS)        ICustomerHealthService (360)
   │  SHA-256 + relative path            │  snapshot + 4 kova + 90 gün
   ▼                                     ▼
AppDbContext  ──►  PostgreSQL (pg_trgm, GIN, partial unique)
```

**Altın kural:** Hiçbir ViewModel `IDbContextFactory` ile doğrudan yazmayacak. Okuma için `ICustomerReadService` + `ICustomerDocumentReadService`; yazma için yalnız uygulama servisleri.

### 4.2 `CustomerDocuments` — birleşik DMS (mevcut `Attachment` + `ServiceJobEvidence` yerine)

**Karar:** Tek kanonik tablo. `Attachment` ve `ServiceJobEvidence` **iki aşamada** emekliye ayrılır:
1. **Faz 1 (bu paket):** `CustomerDocuments` oluşturulur; `Attachments` (EntityType=Customer/ServiceJob/Quote/Invoice) ve `ServiceJobEvidence` kayıtları **idempotent** olarak içe aktarılır (Quote/Invoice için `Quote.Id` / `SalesOrders.Id` eşlemesi varsayımı — `[LIKELY]`). Eski tablolar salt-okunur kalır; yeni yazma yalnız `CustomerDocuments`'a gider.
2. **Faz 2 (sonraki sürüm):** `ServiceJobEvidence` tablosu düşürülür; `vServiceJobEvidence` view'i `CustomerDocuments` üzerinden yeniden tanımlanır; `AttachmentService` `CustomerDocumentService`'e delege eder.

**Kategoriler (Türkçe görünen ad → kod):**

| Görünen ad | Kod | Kaynak |
|---|---|---|
| Cihaz & Tezgâh Kanıtı | `DeviceProof` | `ServiceJobEvidence.Kind` (Intake/Bench/Repair/Delivery) |
| Proje / Şema / IP Tablosu | `ProjectSchema` | Manuel yükleme + teklif eki |
| Teklif & Sözleşme | `QuoteContract` | `Quote` PDF otomatik arşiv |
| Servis & Teslim Fişi | `ServiceDelivery` | `ServiceJob` teslim PDF'i |
| Fatura & Dekont | `InvoiceReceipt` | `SalesOrder`/`Transaction` PDF |
| Müşteri Onayı / WhatsApp | `CustomerApproval` | WhatsApp ekran görüntüsü, imza |
| Diğer | `Other` | — |

**Depolama:** `Storage/Customers/{CustomerId}/{yyyy}/{MM}/{sha256[0..2]}/{sha256}.{ext}` — **göreli** yol, makine taşınınca çalışır. `%AppData%` mutlak yol **terk edilir**.

**Tekilleştirme:** `Sha256` + `(CustomerId, Sha256)` partial unique. Aynı dosya ikinci kez yüklenirse yeni kayıt açılmaz; mevcut kayda "tekrar yüklendi" damgası + kullanıcıya toast.

**Yükleme yolları:**
- `Ctrl+V` — panodaki resim/PDF doğrudan yakalanır (`Clipboard.ContainsImage/ContainsFileDropList`).
- Sürükle-bırak — `AllowDrop`, `DragOver` önizleme, çoklu dosya.
- Otomatik arşiv — PDF üreten her komut (`ExportAccountStatementPdf`, teklif PDF, teslim fişi) dosyayı kaydettikten sonra `CustomerDocuments`'a `SourceModule` + `SourceEntityType/Id` ile ekler.
- Opsiyonel QR — telefonla `POST /api/customers/{id}/documents` (yerel ağ), masaüstünde "QR ile telefondan yükle" düğmesi. **Varsayılan kapalı**, ayarla açılır.

**Arama:** `SearchText` (uygulama tarafında Türkçe katlama: `İ→i`, `I→i`, `ı→i`, `ş→s`, `ğ→g`, `ü→u`, `ö→o`, `ç→c`) + `pg_trgm` GIN + `to_tsvector('simple', Title || ' ' || OcrText)` GIN. `EF.Functions.ILike` çok alanda `OR` ile çalışır ama her alan ayrı taranır; trigram indeksi tek birleşik `SearchText` kolonunda etkili olur.

**UI:** `CustomerDetailView`'a yeni **"Belgeler" sekmesi**. Sol kategori ağacı, sağ önizleme (PDF/Image), üstte arama + "Klasörü Aç" + "Paylaş". Satır sağ tık: Aç, Klasörde Göster, Kopyala, Sil (soft), Etiketle.

### 4.3 `CustomerTechnicalVault` — RBAC korumalı teknik kasa

Cihaz şifreleri, panel kodları, VPN anahtarları, lisans anahtarları **asla** `Customer.Notes` veya `CustomerAssets.Location` içine yazılmaz.

| Alan | Tip | Not |
|---|---|---|
| `CipherText` | `bytea` | AES-256-GCM; anahtar DPAPI/KeyVault'ta |
| `Nonce` | `bytea` | 12 byte |
| `KeyVersion` | `smallint` | Rotasyon |
| `SecretKind` | `varchar(30)` | `DevicePassword`, `PanelCode`, `Vpn`, `ApiKey`, `LicenseKey` |
| `LastRevealedAtUtc/By` | `timestamptz/varchar` | Her açılış `AuditTrail`'e yazılır |

RBAC: `PersonalDataKind.TechnicalSecret` + `ApplicationPermission.ViewCustomerTechnicalVault`. UI'da "Göster" 5 saniye sonra otomatik maskelenir.

### 4.4 `CustomerHealthSnapshot` — 360 skoru ve rozetler

Tek müşteri için anlık hesaplanabilir; liste/rozet için **gecelik snapshot** (500k'da sayfa başına aggregate yapmamak için).

| Metrik | Kaynak | Kural |
|---|---|---|
| `HealthScore` (0-100) | ödeme + servis + etkileşim | Başlangıç 50; ödeme +, gecikme −, tekrar arıza −, son 90 gün etkileşim + |
| `RiskScore` (0-100) | gecikmiş bakiye / yaş | 90+ gecikme varsa ≥ 70 |
| `Overdue0To30/31To60/61To90/90Plus` | `Transactions` (`Debt`, `RemainingAmount`, `DueDateUtc`) | 4 kova, **P1-08'deki 3 kova düzeltilir** |
| `RepeatRepairRate90d` | `ServiceJobs` (`IsRepeatRepair`, son 90 gün) | `repeat / total * 100` |
| `Badges` | türetilmiş | `VIP`, `Gecikmeli`, `Sözleşmeli`, `Dikkat` |
| `WarrantyDueAtUtc` | `ServiceJob.WarrantyEndDateUtc` max | 30 gün kala rozet |
| `MaintenanceDueAtUtc` | `MaintenanceContracts.NextDueDate` | 30 gün kala rozet |

**Rozet kuralları (zero-LLM):**
- `VIP` → `Segment == VIP` veya `LoyaltyPoints >= 500` veya `LifetimeSpend >= eşik`.
- `Gecikmeli` → `Overdue31To60 + Overdue61To90 + Overdue90Plus > 0`.
- `Sözleşmeli` → aktif `MaintenanceContract` var.
- `Dikkat` → `RiskScore >= 70` veya `RepeatRepairRate90d >= 25` veya son 180 gün etkileşim yok.

### 4.5 Customer 360 — birleşik zaman çizelgesi

Tek sorgu (veya materialized view) ile şu kaynaklar `UNION ALL`:
`CustomerActivity` (manuel), `CustomerInteraction`, `ServiceJob`, `SalesOrder`, `Transaction`, `Quote`, `CustomerDocument` (yükleme/arşiv), `CustomerTechnicalVault` (gösterim audit'i **hariç** — yalnız "kasa açıldı" olayı).

Her satır: `OccurredAtUtc`, `Kind`, `Title`, `Amount?`, `Actor`, `DeepLink`. UI'da tek `DataGrid` + tür filtresi + tarih aralığı; `Take(100)` yerine **keyset** (`OccurredAtUtc DESC, Id DESC`).

### 4.6 `CustomerAssets` envanteri

`CustomerDetailView`'a **"Cihazlar"** sekmesi (veya 360 içinde katlanır panel):
- `Brand`, `Model`, `SerialNumber`, `Location`, `Status`, `Category`.
- Türetilmiş: son servis tarihi, garanti bitişi, toplam servis sayısı, açık arıza.
- Ekleme/düzenleme `CustomerAsset` üzerinden; servis işi açarken `CustomerAssetId` zorunlu seçenek.

### 4.7 Dört sıfır-LLM otomasyon

| # | Otomasyon | Tetik | Kural (LLM yok) | UI |
|---|---|---|---|---|
| **O1** | Telefon brifing şeridi | `InitializeAsync(customerId)` | `CustomerHealthSnapshot` + son 3 aktivite + açık bakiye + son servis özeti → tek satır | `CDV` header altında ince şerit |
| **O2** | Garanti/bakım radarı | Günlük job + detay açılışı | `WarrantyEndDateUtc <= now+30g` veya `MaintenanceContract.NextDueDate <= now+30g` | Liste satırında `⚠` yerine `ui:SymbolIcon`; "Randevu oluştur" komutu |
| **O3** | Gecikmiş ödeme uyarı bandı | Detay açılışı + kayıt sonrası | `Overdue31To60+ > 0` → kırmızı bant; `Overdue0To30 > 0` → sarı | `CDV` en üstte; "Tahsilat Al" ve "WhatsApp hatırlat" kısayolu |
| **O4** | Kayıp/pasif + mükerrer radarı | Günlük job | `Passive` segment veya 180 gün etkileşimsiz; `pg_trgm similarity(SearchText, ...) > 0.55` + telefon son 10 hane eşleşmesi | "Birleştirme Önerileri" ekranı; `MergeAsync` tek tık |

### 4.8 Budanacak alan/ekranlar (redundant)

| Nesne | Neden | Karar |
|---|---|---|
| `CustomerAddWindow.xaml` + `.xaml.cs` | Yetim kopya | **Sil** |
| `CustomersViewModel.SaveCustomer` + `ClearForm` + `FullName/PhoneNumber/City/...` form alanları | `CV`'de form yok; ölü | **Sil** (veya gerçek forma bağla) |
| `CustomersViewModel.MergeWithTargetCustomerAsync` | UI bağlantısı yok | **Bağla** (O4) veya sil |
| `CDVM.SaveTags` / `SaveSegment` | UI bağlantısı yok | **Bağla** (Segment ComboBox + Tags editor) veya sil |
| `CDVM.BirthDate` | Yükleniyor, düzenlenemiyor | `DatePicker` ekle |
| `Attachment.Path` | `FilePath` ile çift | Kolonu düşür (migration) |
| `Attachment.UploadDate` / `UploadedBy` | `ServiceJobEvidence.CapturedAtUtc/CapturedBy` ile çift | `CustomerDocuments`'a taşı |
| `CustomerListItemDto.LoyaltyLevel`, `IsActive` | `CVM` map etmiyor | Kullan veya kaldır |
| `CustomerAssets` UI'sızlığı | Tablo var, ekran yok | **Ekle** |
| `MaintenanceContracts` UI'sızlığı | Tablo var, ekran yok | O2 ile **ekle** |
| `CV` inspector'daki 3 buton + sağ tık menüsü + DataGrid çift tık | Aynı 3 komut 3 kez | Tek "⋯" menüsünde birleştir |
| `CDV` 5 sekme + `Genel Bilgiler` içinde 7 kart | Dikey taşma | 2 sütunlu `Grid` + `ScrollViewer` |
| `CAS.SearchAsync` | `ToLower().Contains`, ölü | Sil veya `ILike`'a çevir |

### 4.9 Idempotent PostgreSQL şeması

```sql
-- 0) Eklentiler
CREATE EXTENSION IF NOT EXISTS pg_trgm;
CREATE EXTENSION IF NOT EXISTS pgcrypto;   -- eski Attachment yol hash'i için sha256()

-- 1) Müşteri arama/telefon kolonları (500k)
ALTER TABLE "Customers"
  ADD COLUMN IF NOT EXISTS "SearchText"  text,
  ADD COLUMN IF NOT EXISTS "PhoneDigits" char(10);

-- Uygulama tarafında Türkçe katlama ile doldurulur; boşsa geri doldur (kaba)
UPDATE "Customers"
SET "SearchText" = lower(coalesce("FullName",'') || ' ' || coalesce("CompanyName",'') || ' ' ||
                        coalesce("CustomerCode",'') || ' ' || coalesce("Email",'') || ' ' || coalesce("City",'')),
    "PhoneDigits" = right(regexp_replace(coalesce("PhoneNumber",''), '\D', '', 'g'), 10)
WHERE "SearchText" IS NULL OR "PhoneDigits" IS NULL;

CREATE INDEX IF NOT EXISTS "IX_Customers_SearchText_Trgm"
  ON "Customers" USING gin ("SearchText" gin_trgm_ops);
CREATE INDEX IF NOT EXISTS "IX_Customers_PhoneDigits"
  ON "Customers" ("PhoneDigits");
CREATE INDEX IF NOT EXISTS "IX_Customers_Type_Id"
  ON "Customers" ("Type", "Id" DESC);
CREATE INDEX IF NOT EXISTS "IX_Customers_Segment_Id"
  ON "Customers" ("Segment", "Id" DESC);
CREATE INDEX IF NOT EXISTS "IX_Customers_Created_Id"
  ON "Customers" ("CreatedDate" DESC, "Id" DESC);

-- 2) Birleşik DMS
CREATE TABLE IF NOT EXISTS "CustomerDocuments" (
  "Id"                bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
  "CustomerId"        integer NOT NULL REFERENCES "Customers"("Id") ON DELETE CASCADE,
  "Category"          varchar(40) NOT NULL,
  "Title"             varchar(200) NOT NULL DEFAULT '',
  "OriginalFileName"  varchar(260) NOT NULL,
  "RelativePath"      varchar(500) NOT NULL,
  "Sha256"            char(64) NOT NULL,
  "MimeType"          varchar(120) NOT NULL DEFAULT 'application/octet-stream',
  "ByteSize"          bigint NOT NULL DEFAULT 0,
  "PageCount"         integer NULL,
  "CapturedAtUtc"     timestamptz NOT NULL DEFAULT now(),
  "CapturedBy"        varchar(100) NOT NULL DEFAULT '',
  "SourceModule"      varchar(40) NOT NULL DEFAULT 'Manual',
  "SourceEntityType"  varchar(40) NULL,
  "SourceEntityId"    integer NULL,
  "OcrText"           text NULL,
  "SearchVector"      tsvector GENERATED ALWAYS AS (
                        to_tsvector('simple',
                          coalesce("Title",'') || ' ' || coalesce("OcrText",''))
                      ) STORED,
  "IsDeleted"         boolean NOT NULL DEFAULT false,
  "DeletedAt"         timestamptz NULL,
  "DeletedBy"         varchar(100) NULL
);

CREATE UNIQUE INDEX IF NOT EXISTS "UX_CustomerDocuments_Customer_Sha"
  ON "CustomerDocuments" ("CustomerId", "Sha256")
  WHERE "IsDeleted" = false;

CREATE INDEX IF NOT EXISTS "IX_CustomerDocuments_Customer_Captured"
  ON "CustomerDocuments" ("CustomerId", "CapturedAtUtc" DESC);
CREATE INDEX IF NOT EXISTS "IX_CustomerDocuments_Category"
  ON "CustomerDocuments" ("CustomerId", "Category", "CapturedAtUtc" DESC);
CREATE INDEX IF NOT EXISTS "IX_CustomerDocuments_SearchVector"
  ON "CustomerDocuments" USING gin ("SearchVector");
CREATE INDEX IF NOT EXISTS "IX_CustomerDocuments_FileName_Trgm"
  ON "CustomerDocuments" USING gin ("OriginalFileName" gin_trgm_ops);

-- 3) Teknik kasa
CREATE TABLE IF NOT EXISTS "CustomerTechnicalVault" (
  "Id"                 integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
  "CustomerId"         integer NOT NULL REFERENCES "Customers"("Id") ON DELETE CASCADE,
  "CustomerAssetId"    integer NULL REFERENCES "CustomerAssets"("Id") ON DELETE SET NULL,
  "Label"              varchar(120) NOT NULL,
  "SecretKind"         varchar(30) NOT NULL,
  "CipherText"         bytea NOT NULL,
  "Nonce"              bytea NOT NULL,
  "KeyVersion"         smallint NOT NULL DEFAULT 1,
  "CreatedAtUtc"       timestamptz NOT NULL DEFAULT now(),
  "CreatedBy"          varchar(100) NOT NULL DEFAULT '',
  "LastRevealedAtUtc"  timestamptz NULL,
  "LastRevealedBy"     varchar(100) NULL,
  "IsDeleted"          boolean NOT NULL DEFAULT false
);
CREATE INDEX IF NOT EXISTS "IX_CustomerTechnicalVault_Customer"
  ON "CustomerTechnicalVault" ("CustomerId", "IsDeleted");

-- 4) 360 sağlık anlık görüntüsü
CREATE TABLE IF NOT EXISTS "CustomerHealthSnapshot" (
  "CustomerId"            integer PRIMARY KEY REFERENCES "Customers"("Id") ON DELETE CASCADE,
  "HealthScore"           smallint NOT NULL DEFAULT 50,
  "RiskScore"             smallint NOT NULL DEFAULT 0,
  "LifetimeSpend"         numeric(14,2) NOT NULL DEFAULT 0,
  "OpenDebt"              numeric(14,2) NOT NULL DEFAULT 0,
  "Overdue0To30"          numeric(14,2) NOT NULL DEFAULT 0,
  "Overdue31To60"         numeric(14,2) NOT NULL DEFAULT 0,
  "Overdue61To90"         numeric(14,2) NOT NULL DEFAULT 0,
  "Overdue90Plus"         numeric(14,2) NOT NULL DEFAULT 0,
  "LastServiceAtUtc"      timestamptz NULL,
  "LastPaymentAtUtc"      timestamptz NULL,
  "ServiceCount90d"       integer NOT NULL DEFAULT 0,
  "RepeatRepairRate90d"   numeric(5,2) NOT NULL DEFAULT 0,
  "DocumentCount"         integer NOT NULL DEFAULT 0,
  "AssetCount"            integer NOT NULL DEFAULT 0,
  "WarrantyDueAtUtc"      timestamptz NULL,
  "MaintenanceDueAtUtc"   timestamptz NULL,
  "Badges"                text[] NOT NULL DEFAULT '{}',
  "RefreshedAtUtc"        timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX IF NOT EXISTS "IX_CustomerHealthSnapshot_Risk"
  ON "CustomerHealthSnapshot" ("RiskScore" DESC, "Overdue90Plus" DESC);

-- 5) Varlık garanti alanları
ALTER TABLE "CustomerAssets"
  ADD COLUMN IF NOT EXISTS "WarrantyEndUtc" timestamptz,
  ADD COLUMN IF NOT EXISTS "PurchaseDateUtc" timestamptz,
  ADD COLUMN IF NOT EXISTS "InstalledAtUtc"  timestamptz;

-- 6) Eski DMS'ten idempotent içe aktarma (Attachment -> CustomerDocuments)
-- Not: Sha256 burada dosya yolundan türetilir; gerçek içerik hash'i Faz 1 sonrası
-- C# arka plan job'u ile yeniden hesaplanır. Amaç ilk taşımayı bloklamamak.

-- 6a) Customer ekleri
INSERT INTO "CustomerDocuments"
  ("CustomerId","Category","Title","OriginalFileName","RelativePath","Sha256",
   "MimeType","ByteSize","CapturedAtUtc","CapturedBy","SourceModule",
   "SourceEntityType","SourceEntityId")
SELECT
  a."EntityId", 'Other',
  coalesce(nullif(a."Description",''), a."FileName"),
  a."FileName",
  coalesce(nullif(a."FilePath",''), a."Path"),
  encode(sha256(convert_to(coalesce(a."FilePath", a."Path"), 'UTF8')), 'hex'),
  coalesce(nullif(a."ContentType",''), 'application/octet-stream'),
  a."FileSize", a."UploadDate",
  coalesce(nullif(a."UploadedBy",''), 'Sistem'),
  'Attachment', 'Customer', a."Id"
FROM "Attachments" a
WHERE a."EntityType" = 1            -- AttachmentEntityType.Customer
  AND NOT EXISTS (
    SELECT 1 FROM "CustomerDocuments" d
    WHERE d."SourceModule" = 'Attachment'
      AND d."SourceEntityType" = 'Customer'
      AND d."SourceEntityId" = a."Id"
  )
ON CONFLICT ("CustomerId","Sha256") WHERE "IsDeleted" = false DO NOTHING;

-- 6b) ServiceJob ekleri (EntityId -> ServiceJobs.Id -> CustomerId)
INSERT INTO "CustomerDocuments"
  ("CustomerId","Category","Title","OriginalFileName","RelativePath","Sha256",
   "MimeType","ByteSize","CapturedAtUtc","CapturedBy","SourceModule",
   "SourceEntityType","SourceEntityId")
SELECT
  j."CustomerId", 'ServiceDelivery',
  coalesce(nullif(a."Description",''), a."FileName"),
  a."FileName",
  coalesce(nullif(a."FilePath",''), a."Path"),
  encode(sha256(convert_to(coalesce(a."FilePath", a."Path"), 'UTF8')), 'hex'),
  coalesce(nullif(a."ContentType",''), 'application/octet-stream'),
  a."FileSize", a."UploadDate",
  coalesce(nullif(a."UploadedBy",''), 'Sistem'),
  'Attachment', 'ServiceJob', a."Id"
FROM "Attachments" a
JOIN "ServiceJobs" j ON j."Id" = a."EntityId"
WHERE a."EntityType" = 0            -- AttachmentEntityType.ServiceJob
  AND NOT EXISTS (
    SELECT 1 FROM "CustomerDocuments" d
    WHERE d."SourceModule" = 'Attachment'
      AND d."SourceEntityType" = 'ServiceJob'
      AND d."SourceEntityId" = a."Id"
  )
ON CONFLICT ("CustomerId","Sha256") WHERE "IsDeleted" = false DO NOTHING;

-- 6c) Quote ekleri
INSERT INTO "CustomerDocuments"
  ("CustomerId","Category","Title","OriginalFileName","RelativePath","Sha256",
   "MimeType","ByteSize","CapturedAtUtc","CapturedBy","SourceModule",
   "SourceEntityType","SourceEntityId")
SELECT
  q."CustomerId", 'QuoteContract',
  coalesce(nullif(a."Description",''), a."FileName"),
  a."FileName",
  coalesce(nullif(a."FilePath",''), a."Path"),
  encode(sha256(convert_to(coalesce(a."FilePath", a."Path"), 'UTF8')), 'hex'),
  coalesce(nullif(a."ContentType",''), 'application/octet-stream'),
  a."FileSize", a."UploadDate",
  coalesce(nullif(a."UploadedBy",''), 'Sistem'),
  'Attachment', 'Quote', a."Id"
FROM "Attachments" a
JOIN "Quotes" q ON q."Id" = a."EntityId"
WHERE a."EntityType" = 3            -- AttachmentEntityType.Quote
  AND q."CustomerId" IS NOT NULL
  AND NOT EXISTS (
    SELECT 1 FROM "CustomerDocuments" d
    WHERE d."SourceModule" = 'Attachment'
      AND d."SourceEntityType" = 'Quote'
      AND d."SourceEntityId" = a."Id"
  )
ON CONFLICT ("CustomerId","Sha256") WHERE "IsDeleted" = false DO NOTHING;

-- 6d) Invoice ekleri (Invoice.Id = SalesOrders.Id varsayımı; [LIKELY])
INSERT INTO "CustomerDocuments"
  ("CustomerId","Category","Title","OriginalFileName","RelativePath","Sha256",
   "MimeType","ByteSize","CapturedAtUtc","CapturedBy","SourceModule",
   "SourceEntityType","SourceEntityId")
SELECT
  s."CustomerId", 'InvoiceReceipt',
  coalesce(nullif(a."Description",''), a."FileName"),
  a."FileName",
  coalesce(nullif(a."FilePath",''), a."Path"),
  encode(sha256(convert_to(coalesce(a."FilePath", a."Path"), 'UTF8')), 'hex'),
  coalesce(nullif(a."ContentType",''), 'application/octet-stream'),
  a."FileSize", a."UploadDate",
  coalesce(nullif(a."UploadedBy",''), 'Sistem'),
  'Attachment', 'SalesOrder', a."Id"
FROM "Attachments" a
JOIN "SalesOrders" s ON s."Id" = a."EntityId"
WHERE a."EntityType" = 4            -- AttachmentEntityType.Invoice
  AND s."CustomerId" IS NOT NULL
  AND NOT EXISTS (
    SELECT 1 FROM "CustomerDocuments" d
    WHERE d."SourceModule" = 'Attachment'
      AND d."SourceEntityType" = 'SalesOrder'
      AND d."SourceEntityId" = a."Id"
  )
ON CONFLICT ("CustomerId","Sha256") WHERE "IsDeleted" = false DO NOTHING;

-- 7) ServiceJobEvidence -> CustomerDocuments (gerçek içerik SHA-256'sı hazır)
INSERT INTO "CustomerDocuments"
  ("CustomerId","Category","Title","OriginalFileName","RelativePath","Sha256",
   "MimeType","ByteSize","CapturedAtUtc","CapturedBy","SourceModule",
   "SourceEntityType","SourceEntityId")
SELECT
  j."CustomerId",
  CASE e."Kind"
    WHEN 'CustomerApproval' THEN 'CustomerApproval'
    WHEN 'ArchivedPdf'      THEN 'ServiceDelivery'
    ELSE 'DeviceProof'
  END,
  CASE e."Kind"
    WHEN 'IntakePhoto'      THEN 'Giriş Kanıtı'
    WHEN 'BenchDiagnostic'  THEN 'Tezgâh / Arıza'
    WHEN 'RepairProof'      THEN 'Onarım Sonrası'
    WHEN 'DeliveryPhoto'    THEN 'Teslim Kanıtı'
    WHEN 'ArchivedPdf'      THEN 'Arşiv PDF'
    WHEN 'CustomerApproval' THEN 'Müşteri Onayı'
    ELSE 'Kanıt'
  END,
  regexp_replace(e."RelativePath", '^.*/', ''),
  e."RelativePath",
  e."Sha256",
  CASE lower(regexp_replace(e."RelativePath", '^.*\.', ''))
    WHEN 'pdf'  THEN 'application/pdf'
    WHEN 'png'  THEN 'image/png'
    WHEN 'jpg'  THEN 'image/jpeg'
    WHEN 'jpeg' THEN 'image/jpeg'
    WHEN 'webp' THEN 'image/webp'
    ELSE 'application/octet-stream'
  END,
  0, e."CapturedAtUtc", e."CapturedBy",
  'ServiceJobEvidence', 'ServiceJobEvidence', e."Id"
FROM "ServiceJobEvidence" e
JOIN "ServiceJobs" j ON j."Id" = e."ServiceJobId"
WHERE e."IsDeleted" = false
  AND NOT EXISTS (
    SELECT 1 FROM "CustomerDocuments" d
    WHERE d."SourceModule" = 'ServiceJobEvidence'
      AND d."SourceEntityType" = 'ServiceJobEvidence'
      AND d."SourceEntityId" = e."Id"
  )
ON CONFLICT ("CustomerId","Sha256") WHERE "IsDeleted" = false DO NOTHING;

-- 7b) ServiceJobEvidence köprüsü (Faz 1: salt-okuma view)
CREATE OR REPLACE VIEW "vServiceJobEvidence" AS
SELECT e."Id", e."ServiceJobId", e."Kind", e."RelativePath", e."Sha256",
       e."CapturedAtUtc", e."CapturedBy", e."Width", e."Height", e."Notes",
       e."IsDeleted"
FROM "ServiceJobEvidence" e;

-- 8) 90 günlük tekrar arıza oranı (tek müşteri, indeksli)
CREATE OR REPLACE VIEW "vCustomerRepeatRepair90d" AS
SELECT j."CustomerId",
       count(*) FILTER (WHERE j."IsRepeatRepair")::numeric
         / nullif(count(*), 0) * 100 AS "RepeatRepairRate90d",
       count(*) AS "ServiceCount90d"
FROM "ServiceJobs" j
WHERE j."IsDeleted" = false
  AND coalesce(j."CompletedDate", j."CreatedDate") >= now() - interval '90 days'
GROUP BY j."CustomerId";
```

> Not: `sha256(bytea)` PostgreSQL'de `pgcrypto` eklentisi ister; şema `CREATE EXTENSION IF NOT EXISTS pgcrypto;` içerir. Kısıtlı sunucuda eklenti açılamazsa SHA-256 uygulama tarafında (`SHA256.HashData`) hesaplanıp yazılmalı. **Önerilen:** eski `Attachment` kayıtlarının yol hash'i yalnız geçiş içindir; Faz 1 sonrası arka plan job'u **dosya içeriğinin** hash'ini yeniden hesaplar. `[LIKELY]`

---

## 5. Asıl Ajan İçin 4 Hazır Cerrahi Paket (YAML)

```yaml
meta:
  module: CustomersAndDMS
  source_audit: docs/audits/slice-customers-dms.md
  mode: read-only-audit
  target_framework: net9.0-windows
  db: PostgreSQL
  guardrails:
    - "Mevcut XAML düzeni ve tema anahtarları korunur."
    - "PAKET_A1 ve PAKET_A2 sıfır yeni özellik; yalnız yazma yolu, ölçek ve erişilebilirlik."
    - "PAKET_B1 ve PAKET_B2 yeni yetenek; her adım ayrı onay kapısı."
    - "Tüm müşteri yazımları ICustomerAppService üzerinden; UI'da doğrudan AppDbContext yazımı yok."
    - "Her migration idempotent; IF NOT EXISTS kullanılır."
    - "dotnet build/test yalnız açık onayla çalıştırılır."

packages:
  - id: PAKET_A1
    name: "Müşteri Yazma Yolunun Tekilleştirilmesi"
    goal: "Üç ayrı yazma yolunu tek uygulama servisine indir; eşzamanlılık, kod üretimi ve seçim yarışını kapat."
    approval_required: true
    steps:
      - id: A1-01
        priority: P0
        title: "CustomerAddViewModel'ı uygulama servisine bağla"
        files:
          - KamatekCRM/ViewModels/CustomerAddViewModel.cs
          - KamatekCrm.Application/Services/CustomerAppService.cs
          - KamatekCrm.Application/Interfaces/ICustomerAppService.cs
        change: |
          SaveAsync içindeki doğrudan AppDbContext bloğunu kaldır.
          CustomerCreateUpdateDto üret ve ICustomerAppService.CreateAsync çağır.
          Kod üretimini count+1 yerine PostgreSQL sequence veya
          (yıl, sıra) tablosundan atomik al. CreateAsync içinde transaction,
          CustomerActivity(Created) ve audit tek birim olsun.
        acceptance:
          - "Yeni müşteri yalnız CreateAsync üzerinden yazılır."
          - "Eşzamanlı iki kayıt aynı CustomerCode'u üretmez."
          - "Müşteri + CustomerActivity(Created) + audit tek transaction."
          - "Hata Result.Failure olarak formda gösterilir."

      - id: A1-02
        priority: P0
        title: "CustomerDetailViewModel kaydını servise bağla + iyimser eşzamanlılık"
        files:
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
          - KamatekCrm.Shared/Models/Common/BaseEntity.cs
          - KamatekCrm.Infrastructure/Data/AppDbContext.cs
        change: |
          SaveCustomerAsync içindeki doğrudan AppDbContext bloğunu kaldır;
          ICustomerAppService.UpdateAsync kullan. BaseEntity'ye RowVersion/xmin
          ekle; çakışmada kullanıcıya "başka kullanıcı değiştirdi" göster.
          Segment, Tags, BirthDate alanlarını kaydet.
        acceptance:
          - "Detay kaydı UpdateAsync üzerinden gider."
          - "İki kullanıcı aynı kaydı düzenlerse ikincisi uyarı alır."
          - "Segment/etiket/doğum tarihi kalıcı."

      - id: A1-03
        priority: P0
        title: "Mükerrer kalkanını tek kurala indir + isim benzerliği"
        files:
          - KamatekCrm.Shared/Helpers/CustomerValidationHelper.cs
          - KamatekCRM/ViewModels/CustomerAddViewModel.cs
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
        change: |
          Telefon (son 10 hane), TC, VKN, e-posta kurallarını tek helper'da topla.
          FullName için pg_trgm similarity > 0.55 uyarısı ekle (engel değil, onay).
          "Mevcut kaydı kullan" akışı CustomerId döndürsün ve çağıran onu açsın.
        acceptance:
          - "Üç ekran aynı mükerrer kuralını kullanır."
          - "Benzer isimde 'mevcut kartı aç' önerisi çıkar."
          - "Mevcut kaydı kullan seçilirse doğru müşteri açılır."

      - id: A1-04
        priority: P0
        title: "A→B seçim yarışını kapat"
        files:
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
        change: |
          InitializeAsync içinde CancellationTokenSource + nesil sayacı tut.
          LoadCustomerDataAsync başında ve her await sonrası nesli kontrol et;
          eskiyse yazma. Dispatcher bloğunu nesil kontrolünden sonra çalıştır.
        acceptance:
          - "Hızlı A→B seçiminde B detayı kalır."
          - "Eski yanıt UI'ı ezmez."

      - id: A1-05
        priority: P0
        title: "Müşteri canlı senkronizasyonu"
        files:
          - KamatekCRM/ViewModels/CustomersViewModel.cs
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
        change: |
          CVM WorkstationDataChangedEvent abonesi olsun; Scope "Customer"
          veya "Interaction" gelince RefreshDataAsync çağırsın.
          CDVM dinlediği kapsamlara "Customer", "Interaction", "Quote",
          "Handover" ekle. Sekme kapanışında abonelik bırakılsın.
        acceptance:
          - "Başka modülden yeni müşteri listede anında görünür."
          - "İletişim güncellemesi açık detayı tazeler."
          - "Kapanan sekme abone kalmaz."

      - id: A1-06
        priority: P1
        title: "Ölü kodu ve yetim kopyayı kaldır"
        files:
          - KamatekCRM/Views/CustomerAddWindow.xaml
          - KamatekCRM/Views/CustomerAddWindow.xaml.cs
          - KamatekCRM/ViewModels/CustomersViewModel.cs
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
        change: |
          CustomerAddWindow dosyalarını sil (canlı referans yok).
          CVM.SaveCustomer + ClearForm + kullanılmayan form alanlarını sil.
          CDVM.SaveTags/SaveSegment'i ya UI'ya bağla ya sil.
          MergeWithTargetCustomerAsync'i O4 ekranına bağla veya sil.
        acceptance:
          - "CustomerAddWindow referansı 0."
          - "Bağlı olmayan komut kalmaz."
          - "Derleme uyarısı artmaz."

  - id: PAKET_A2
    name: "500k Ölçek, Arama Doğruluğu ve Erişilebilirlik"
    goal: "Sorgu sayısını ve taramayı azalt; Türkçe aramayı indeksle; üç temada 4.5:1 ve klavye."
    approval_required: true
    steps:
      - id: A2-01
        priority: P0
        title: "Keyset sayfalama + bileşik indeksler"
        files:
          - KamatekCrm.Application/Interfaces/ICustomerReadService.cs
          - KamatekCrm.Infrastructure/Services/CustomerReadService.cs
          - KamatekCRM/ViewModels/CustomersViewModel.cs
        change: |
          ICustomerReadService'e GetKeysetPageAsync imzasını ekle; VM onu kullansın.
          İlk sayfa GetPagedAsync, sonrası (CreatedDate, Id) keyset.
          DBX'e (Type, Id DESC), (Segment, Id DESC), (CreatedDate DESC, Id DESC) ekle.
        acceptance:
          - "501. kayda erişilir."
          - "Derin sayfada Skip maliyeti yok."
          - "Toplam sayaç DB ile aynı."

      - id: A2-02
        priority: P0
        title: "Türkçe katlamalı birleşik arama"
        files:
          - KamatekCrm.Shared/Helpers/CustomerValidationHelper.cs
          - KamatekCrm.Infrastructure/Services/CustomerReadService.cs
          - KamatekCrm.Infrastructure/Data/AppDbContext.cs
        change: |
          Customers.SearchText ve PhoneDigits kolonlarını ekle; yazma anında
          Türkçe katlama (İ/I/ı→i, ş→s, ğ→g, ü→u, ö→o, ç→c) ile doldur.
          Sorguyu SearchText ILIKE '%' || fold(term) || '%' ve PhoneDigits
          Contains'a indir. pg_trgm GIN indeksi ekle.
        acceptance:
          - "İ/ı ve I/i aynı sonucu verir."
          - "Etiket, ilçe, sokak da aranır."
          - "Arama indeks kullanır (EXPLAIN)."

      - id: A2-03
        priority: P1
        title: "KPI semantiğini düzelt + boş sayfalama"
        files:
          - KamatekCrm.Infrastructure/Services/CustomerReadService.cs
          - KamatekCRM/ViewModels/CustomersViewModel.cs
          - KamatekCRM/Views/CustomersView.xaml
        change: |
          Toplam = tüm müşteri (filtresiz), Filtreli = arama sonucu.
          Tip sayıları tip filtresinden bağımsız, arama filtresine bağlı gösterilsin.
          TotalPages 0 iken "1 / 0" yerine "0" veya sayfalamayı gizle.
        acceptance:
          - "Arama 'Toplam' sayısını değiştirmez."
          - "Boş listede anlamsız sayfa numarası yok."

      - id: A2-04
        priority: P1
        title: "Üç temada rozet kontrastı"
        files:
          - KamatekCRM/Resources/Themes/Theme.PremiumLight.xaml
          - KamatekCRM/Resources/Themes/Theme.MidnightDark.xaml
          - KamatekCRM/Resources/Themes/Theme.Glassmorphism.xaml
        change: |
          Glassmorphism'de Status*Bg'yi koyu/pastel zemine çevir; Fg'yi koyu yap.
          Midnight'da Status*Bg üzerine koyu metin kullan veya zeminleri aç.
          PremiumLight'ta Success/Danger/Info rozet metnini beyaz yap.
          PrimaryButton'ı Midnight/Glass'ta koyu metinle veya daha koyu zeminle düzelt.
        acceptance:
          - "Tüm rozet çiftleri >= 4.5:1."
          - "Üç temada da okunur."
          - "Ölçüm rapora eklenir."

      - id: A2-05
        priority: P1
        title: "Emojiyi ikona çevir"
        files:
          - KamatekCRM/Views/CustomerDetailView.xaml
        change: |
          Satır 33,50,97,222,226,294,422,620'deki ham emojiyi ui:SymbolIcon/Path ile değiştir.
          Emoji sayısı 0 olsun.
        acceptance:
          - "Ham emoji 0."
          - "Ekran okuyucu ikonu adlandırır."

      - id: A2-06
        priority: P1
        title: "Klavye ve erişilebilirlik"
        files:
          - KamatekCRM/Views/CustomersView.xaml
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/Views/CustomerAddView.xaml
        change: |
          CV'ye Ctrl+N (yeni), Ctrl+F (aramaya odak), Ctrl+R (yenile), Esc (aramayı temizle) ekle.
          CDV'ye Ctrl+S zaten global; Esc için sekme kapanış onayı ekle.
          CDV'de tüm TextBox/ComboBox/DataGrid'lere AutomationProperties.Name ekle.
        acceptance:
          - "Ctrl+N/F/R/Esc çalışır."
          - "CDV'de AutomationProperties.Name 0 değil."
          - "Klavye ile tüm alanlara erişilir."

      - id: A2-07
        priority: P2
        title: "1366×768 ve tabular rakam"
        files:
          - KamatekCRM/Views/CustomersView.xaml
          - KamatekCRM/Views/CustomerDetailView.xaml
        change: |
          CV tutar kolonuna Typography.NumeralAlignment="Tabular" ekle.
          CDV'de tüm para alanlarına Tabular ekle.
          125% DPI için CDV sekmelerini ScrollViewer'a al; min yükseklikte taşma.
        acceptance:
          - "Tutarlar hizalı."
          - "1366×768 ve 125% DPI'da yatay kaydırma yok."

  - id: PAKET_B1
    name: "Akıllı DMS"
    goal: "Müşteri belgelerini tek kasada topla; Ctrl+V, sürükle-bırak, SHA-256, göreli yol, arama."
    approval_required: true
    steps:
      - id: B1-01
        priority: P0
        title: "CustomerDocuments tablosu ve migration"
        files:
          - KamatekCrm.Shared/Models/CustomerDocument.cs
          - KamatekCrm.Infrastructure/Data/AppDbContext.cs
          - KamatekCrm.Infrastructure/Migrations/
        change: |
          CustomerDocuments + indeksler + partial unique ekle.
          Category enum: DeviceProof, ProjectSchema, QuoteContract, ServiceDelivery,
          InvoiceReceipt, CustomerApproval, Other.
        acceptance:
          - "Migration idempotent."
          - "Aynı müşteri + aynı SHA-256 ikinci kez eklenmez."

      - id: B1-02
        priority: P0
        title: "CustomerDocumentService"
        files:
          - KamatekCrm.Application/Interfaces/ICustomerDocumentService.cs
          - KamatekCrm.Infrastructure/Services/CustomerDocumentService.cs
        change: |
          Upload: SHA-256 hesapla, Storage/Customers/{CustomerId}/{yyyy}/{MM}/{sha[0..2]}/{sha}.{ext}
          yoluna yaz, DB'ye RelativePath. Dedupe varsa mevcut kaydı döndür.
          Delete: soft-delete + dosyayı çöp kutusuna taşı (fiziksel silme yok).
        acceptance:
          - "Aynı dosya iki kez yüklenince tek kayıt."
          - "Makine taşınsa da yol çalışır."
          - "Silme audit'li."

      - id: B1-03
        priority: P0
        title: "Ctrl+V + sürükle-bırak + otomatik arşiv"
        files:
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
        change: |
          Belgeler sekmesine AllowDrop + Clipboard.Paste yakala.
          PDF üreten komutlar (ekstre, teklif, teslim) dosyayı kaydettikten sonra
          CustomerDocuments'a SourceModule/SourceEntityType/Id ile ekle.
        acceptance:
          - "Panodan görsel/PDF yüklenir."
          - "Çoklu dosya bırakılır."
          - "Üretilen PDF otomatik arşivlenir."

      - id: B1-04
        priority: P1
        title: "Belgeler sekmesi UI"
        files:
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
          - KamatekCRM/ViewModels/CustomerDocumentsViewModel.cs
        change: |
          6. sekme: kategori ağacı + önizleme + arama.
          Satır sağ tık: Aç, Klasörde Göster, Paylaş, Sil.
          Türkçe kategori adları ve sayaçlar.
        acceptance:
          - "Belge yükleme/listeleme/önizleme çalışır."
          - "Kategori filtresi çalışır."
          - "Klasörü Aç doğru klasörü açar."

      - id: B1-05
        priority: P1
        title: "Çok alanlı arama"
        files:
          - KamatekCrm.Infrastructure/Services/CustomerDocumentService.cs
        change: |
          SearchText + tsvector + pg_trgm. Başlık, dosya adı, OCR, kategori ara.
          Sonuçları canlı önizle (debounce 250 ms).
        acceptance:
          - "Türkçe karakterli arama doğru."
          - "Sonuç 300 ms altında (500k belge)."

      - id: B1-06
        priority: P1
        title: "Eski DMS'i köprüle ve emekliye ayır"
        files:
          - KamatekCRM/Services/AttachmentService.cs
          - KamatekCrm.Infrastructure/Data/AppDbContext.cs
        change: |
          AttachmentService'i CustomerDocumentService'e delege et.
          Attachment.Path kolonunu düşür; FilePath'i RelativePath'e taşı.
          ServiceJobEvidence'ı vServiceJobEvidence view'i ile oku.
        acceptance:
          - "Yeni yazma yalnız CustomerDocuments."
          - "Eski belgeler görünür."
          - "Attachment.Path referansı 0."

      - id: B1-07
        priority: P2
        title: "QR ile telefondan yükleme (opsiyonel)"
        files:
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/Services/LocalDocumentUploadServer.cs
        change: |
          Yerel ağda tek kullanımlık token + QR. Telefon POST /api/customers/{id}/documents.
          Varsayılan kapalı; ayardan açılır, 10 dk TTL.
        acceptance:
          - "QR okutulunca telefon yükleme sayfası açar."
          - "Token tek kullanımlık ve süreli."
          - "Kapalıyken port dinlenmez."

  - id: PAKET_B2
    name: "Customer 360 ve Sıfır-LLM Otomasyonlar"
    goal: "Sağlık/risk skoru, 4 kova yaşlandırma, rozetler, varlık envanteri, kasa, birleşik timeline."
    approval_required: true
    steps:
      - id: B2-01
        priority: P0
        title: "CustomerHealthSnapshot + yenileme"
        files:
          - KamatekCrm.Shared/Models/CustomerHealthSnapshot.cs
          - KamatekCrm.Infrastructure/Services/CustomerHealthService.cs
          - KamatekCRM/Services/BackgroundHealthRefreshJob.cs
        change: |
          Gecelik job + WorkstationDataChangedEvent("Customer"/"ServiceJob"/"CustomerLedger")
          sonrası tek müşteri yenile. 4 kova, 90 gün tekrar oranı, rozetler.
        acceptance:
          - "Liste rozetleri snapshot'tan gelir."
          - "500k'da sayfa başına aggregate yok."
          - "Job idempotent."

      - id: B2-02
        priority: P0
        title: "4 kova yaşlandırma"
        files:
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
          - KamatekCRM/Views/CustomerDetailView.xaml
        change: |
          CDVM:848-863'teki 3 kovayı 0-30/31-60/61-90/90+ yap.
          DueDateUtc yoksa Date+15 yerine açıkça "vade yok" say.
        acceptance:
          - "Dört kova ayrı gösterilir."
          - "Toplam açık bakiye = kovalar toplamı."

      - id: B2-03
        priority: P1
        title: "Rozetler: VIP / Gecikmeli / Sözleşmeli / Dikkat"
        files:
          - KamatekCRM/Views/CustomersView.xaml
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCrm.Infrastructure/Services/CustomerHealthService.cs
        change: |
          Liste ve detayda tek rozet şeridi. Renk + metin + ikon birlikte.
          Kurallar: VIP, Gecikmeli, Sözleşmeli, Dikkat.
        acceptance:
          - "Rozetler tema kontrastına uygun."
          - "Yanlış pozitif yok (ör. kapalı iş sayılmaz)."

      - id: B2-04
        priority: P1
        title: "CustomerAssets envanteri"
        files:
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/ViewModels/CustomerAssetsViewModel.cs
          - KamatekCrm.Infrastructure/Services/CustomerAssetService.cs
        change: |
          Cihazlar sekmesi: marka, model, seri, konum, durum, garanti.
          Son servis/garanti/açık arıza türet. Servis işi açarken asset seç.
        acceptance:
          - "Cihaz ekleme/düzenleme çalışır."
          - "Garanti bitişi radarı besler."
          - "Asset'e bağlı servis geçmişi görünür."

      - id: B2-05
        priority: P1
        title: "CustomerTechnicalVault"
        files:
          - KamatekCrm.Shared/Models/CustomerTechnicalVault.cs
          - KamatekCrm.Application/Services/PersonalDataProtectionService.cs
          - KamatekCRM/Views/CustomerDetailView.xaml
        change: |
          AES-256-GCM + KeyVersion. RBAC ViewCustomerTechnicalVault.
          Göster 5 sn sonra maskelenir; her açılış AuditTrail'e yazılır.
        acceptance:
          - "Yetkisiz kullanıcı göremez."
          - "Her gösterim audit'te."
          - "Düz metin DB'de yok."

      - id: B2-06
        priority: P1
        title: "Birleşik kronolojik timeline"
        files:
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
          - KamatekCrm.Infrastructure/Services/CustomerTimelineService.cs
        change: |
          5 ayrı kaynak yerine tek UNION ALL + keyset (OccurredAtUtc, Id).
          Belge, ödeme, kasa-açıldı olaylarını ekle.
        acceptance:
          - "Tek sorgu, keyset sayfalama."
          - "Tür filtresi çalışır."
          - "100 kayıt tavanı yok."

      - id: B2-07
        priority: P1
        title: "O1-O4 sıfır-LLM otomasyonlar"
        files:
          - KamatekCRM/ViewModels/CustomerDetailViewModel.cs
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/ViewModels/CustomerDuplicateRadarViewModel.cs
        change: |
          O1 telefon brifing şeridi, O2 garanti/bakım radarı,
          O3 gecikmiş ödeme bandı, O4 kayıp/pasif + mükerrer radarı.
          Tümü deterministik kural; LLM yok.
        acceptance:
          - "Her otomasyon kapalı/açık ayarlanabilir."
          - "Yanlış pozitif oranı ölçülür."
          - "O4 birleştirme mevcut MergeCustomersAsync'i kullanır."

      - id: B2-08
        priority: P2
        title: "Budama ve sadeleştirme"
        files:
          - KamatekCRM/Views/CustomersView.xaml
          - KamatekCRM/Views/CustomerDetailView.xaml
          - KamatekCRM/ViewModels/CustomersViewModel.cs
        change: |
          Aynı 3 komutu tek "⋯" menüsünde birleştir.
          CDV Genel Bilgiler'i 2 sütuna al.
          CustomerListItemDto.LoyaltyLevel/IsActive'i kullan veya kaldır.
        acceptance:
          - "Tekrarlanan buton yok."
          - "1366×768'de dikey taşma yok."
          - "Kullanılmayan DTO alanı yok."
```

---

## 6. Nihai Karar

| Soru | Cevap |
|---|---|
| Ekran günlük kullanımda çalışır mı? | **Kısmen.** Liste, arama, cari özet, servis/satış görüntüleme, PDF çalışır. Yazma yolu (ekle/detay kaydet) ve DMS güvenilir değil. |
| En büyük tek risk | **Üç ayrı yazma yolu.** `CAVM` ve `CDVM` doğrudan `AppDbContext`'e yazıyor; `CAS` atlanıyor. Transaction, RBAC, denetim ve iş kuralları tek yerde uygulanmıyor. |
| En büyük ikinci risk | **DMS yok.** `AttachmentService` var ama hiçbir müşteri ekranından çağrılmıyor; `CustomerAssets` tablosu var, UI yok. "Müşteri 360" bugünkü haliyle yalnız cari + servis + satış özeti. |
| 500k'ya hazır mı? | **Kısmen.** SQL `ILike` + `CountAsync` + `Skip/Take` var; fakat `GroupBy` + `Count` + `Page` üç tarama, trigram indeksi yok, keyset ölü, arama çift tetikleniyor. |
| Tema/1366'ya hazır mı? | **Hayır.** Üç temada da rozet kontrastı 4.5:1 altında; Glassmorphism'de 1,00–1,41:1. 8 ham sembol (1 ok + 7 emoji), detayda 0 `AutomationProperties.Name`, `Ctrl+N/R` yok, tabular rakam eksik. |
| Çift XAML sorunu | **Var.** `CustomerAddWindow` yetim kopya; canlı `new` referansı yok. `CustomerAddView` gerçek sekme host'u. |
| Önce ne yapılmalı? | **PAKET_A1 / A1-01 → A1-02 → A1-04 → A1-05.** Yeni özellik eklemeden önce yazma yolu tekilleştirilmeli, seçim yarışı ve canlı senkron kapatılmalı. Sonra **A2** (500k + kontrast), sonra **B1** (DMS), en son **B2** (360). |

> **Son söz:** Bu modül "müşteri listesi" değil, aynı zamanda **cari, servis, teklif ve belge kapısı**. Bugünkü haliyle ekran doğru gibi görünse bile arka planda üç farklı doğruluk tanımı var: uygulama servisi, ekleme VM'i ve detay VM'i. PAKET_A1 tamamlanmadan DMS veya 360'a geçmek, akıllı özellikleri **tutarsız bir veri tabanına** bağlamak olur.
