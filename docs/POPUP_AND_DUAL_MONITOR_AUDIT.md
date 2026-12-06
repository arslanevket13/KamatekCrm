# KamatekCRM — Popup, Ayrılmış Pencere ve Çift Monitör Mimarisi Teknik Denetim Raporu

**Tarih:** 2026-12-03  
**Kapsam:** Salt-okunur mimari inceleme (pencere yaşam döngüsü, `Show()` / `ShowDialog()`, çift monitör konumlandırma, sidebar/odak etkileşimi ve senkronizasyon riskleri).

---

## 1. İlgili Dosya Haritası

| Dosya Yolu | Görevi |
| :--- | :--- |
| `KamatekCRM/MainWindow.xaml` & `.xaml.cs` | 36px `WindowChrome` ana kabuk, canlı sekme şeridi (`WorkspaceTabStrip`), `Ctrl+K` komut paleti, bildirim `Popup`'ı, kapanışta `WorkstationWindowRegistry.CloseAll()`. |
| `KamatekCRM/Views/MainContentView.xaml` & `ViewModels/MainContentViewModel.cs` | Sol sidebar navigasyonu, sağ tıkla 2. ekranda modül açma (`OpenModuleInSecondMonitor`), `WorkspaceTabs` canlı `ItemsControl` barındırıcısı ve modal hızlı ekleme çağrıları. |
| `KamatekCRM/Views/DetachedModuleWindow.xaml` & `.xaml.cs` | Sekmeden koparılan (`TearOff`) veya 2. ekrana gönderilen (`PopOutModule`) modülleri barındıran 36px `WindowChrome` bağımsız pencere kabuğu. |
| `KamatekCRM/Services/WorkspaceTabEngine.cs` & `WorkspaceTabService.cs` | Zero-Loss canlı sekme deposu, sabitlenmiş sekmeler, `TearOff` (2. monitöre ayırma) ve kapatılınca ana pencereye geri bağlama (reattach) motoru. |
| `KamatekCRM/Services/WorkstationWindowRegistry.cs` | Non-modal pencereler için anahtar bazlı tekil örnek (single-instance) kaydı, `ConfigureIndependent`, `PopOutModule` ve `CloseAll`. |
| `KamatekCRM/Helpers/MonitorHelper.cs` | Win32 `EnumDisplayMonitors` / `GetMonitorInfo` ile monitör tespiti, görünür alan güvenliği (`EnsureVisibleOnAnyMonitor`) ve `SendToNextMonitor`. |
| `KamatekCRM/Services/WindowPlacementService.cs` | Pencere konum/boyut/durumunu `%LocalAppData%\KamatekCrm\window-placements.json` içinde saklama ve geri yükleme. |
| `KamatekCRM/Helpers/WindowChromeFixHelper.cs` | `WindowStyle="None"` + `WindowChrome` pencerelerde Maximized görev çubuğu taşmasını önleyen Win32 `WM_GETMINMAXINFO` kancası. |
| `KamatekCRM/Services/NavigationService.cs` | Modül geçişlerini `WorkspaceTabEngine.RegisterExistingInstance` üzerinden sekme motoruna yönlendiren servis. |
| `KamatekCRM/Services/ProjectQuoteEditorLauncher.cs` & `QuotationLauncher.cs` | Proje teklifi ve standart teklif pencerelerini non-modal başlatan adaptörler. |
| `KamatekCRM/Services/WpfDialogService.cs` | `MessageBox.Show`, `OpenFileDialog` ve `Interaction.InputBox` çağrılarını aktif pencereye (`GetActiveOwnerWindow`) bağlayan modal diyalog servisi. |

---

## 2. Açılır Pencere Envanteri

| Pencere | Açılış Yöntemi | Owner / Topmost / Taskbar | ResizeMode / Stil |
| :--- | :--- | :--- | :--- |
| `MainWindow` | `Show()` (`App.xaml.cs:380`) | `null` / `False` / `True` | `CanResize` / `WindowStyle="None"` + `WindowChrome(36px)` |
| `DetachedModuleWindow` | `Show()` (`WorkspaceTabEngine.cs:304`, `WorkstationWindowRegistry.cs:92`) | `null` / `False` / `True` (`ConfigureIndependent`) | `CanResize` / `WindowStyle="None"` + `WindowChrome(36px)` |
| `WorkOrderWorkspaceWindow` | `Show()` (`ServiceJobViewModel.cs:1559,1652,1682,1713`) | `null` / `False` / `True` (`WorkstationWindowRegistry.Register`) | `CanResize` / Native (`CenterOwner` XAML) |
| `ProjectQuoteEditorWindow` | `Show()` (`ProjectQuoteEditorLauncher.cs:30,45`) | `ShowEdit`: `null` (`Register`), `ShowNew`: atanmıyor (`null`) / `False` / `True` | `CanResize` / Native (`CenterScreen`) |
| `QuotationWindow` | `Show()` (`QuotationLauncher.cs:31`) | `null` / `False` / `True` (`Register`) | `CanResize` / Native (`CenterOwner` XAML) |
| `NewServiceJobWindow` | `ShowDialog()` (`ServiceJobViewModel.cs:1918`) | `Application.Current.MainWindow` / `False` / `True` | `CanResize` / Native (`CenterOwner`) |
| `SchedulePlanningWindow` | `ShowDialog()` (`ServiceJobViewModel.cs:1829`) | `MainWindow` / `False` / `True` | `CanResize` / Native (`CenterOwner`) |
| `WorkOrderQuotationWindow` | `ShowDialog()` (`ServiceJobViewModel.cs:2170`) | `MainWindow` / `False` / `True` | `CanResize` / Native (`CenterOwner`) |
| `StaffHandoverWindow` | `ShowDialog()` (`MainWindow.xaml.cs:438`) | `this` (`MainWindow`) / `False` / `True` | `CanResize` / Native (`CenterOwner`) |
| `QuickAddModal` | `ShowDialog()` (`MainContentViewModel.cs:991`) | `MainWindow` / `False` / **`False`** | `CanResizeWithGrip` / `WindowStyle="None"` |
| `QuickInteractionAddWindow` | `ShowDialog()` (`MainContentViewModel.cs:723,827`) | `MainWindow` / `False` / `True` | `CanResizeWithGrip` / Native (`CenterOwner`) |
| `CustomerAddWindow` | `ShowDialog()` (`CustomersViewModel.cs:823`) | `MainWindow` / `False` / `True` | `CanResizeWithGrip` / Native (`CenterOwner`) |
| `AddProductWindow` | `ShowDialog()` (`ProductViewModel.cs:380,400`) | `MainWindow` / `False` / `True` | `CanResize` / Native (`CenterOwner`) |
| `Discovery/Installation/Delivery/Fault/ProductPicker` | `ShowDialog()` (`ServiceJobViewModel.cs`, `Workspace*ViewModel.cs`) | `MainWindow` / `False` / `True` | `CanResize` / Native (`CenterOwner`) |

---

## 3. Çalışma Akışı (Tek Ekran, Çift Ekran ve Kapatma)

```mermaid
flowchart TD
    A["Kullanıcı Aksiyonu (Sekme TearOff / Sağ Tık PopOut / İş Emri Aç)"] --> B{"WorkstationWindowRegistry.TryActivate(key)"}
    B -- "Açık pencere var" --> C["Mevcut pencereyi öne getir (Normal + Activate)"]
    B -- "Yok" --> D["Yeni pencere oluştur & Register (Owner=null, Topmost=false, Taskbar=true)"]
    D --> E["WindowPlacementService.Attach (SourceInitialized -> Restore)"]
    E --> F["window.Show()"]
    F --> G{"MonitorHelper.HasMultipleMonitors?"}
    G -- "Evet" --> H["MonitorHelper.SendToNextMonitor (Sonraki monitöre taşı)"]
    G -- "Hayır" --> I["EnsureVisibleOnAnyMonitor (Birincil ekranda ortala)"]
    H --> J["Kapatma: DetachedWindow.Closed -> Tab Reattach / Registry Remove"]
    I --> J
    J --> K["MainWindow.Closed -> WorkstationWindowRegistry.CloseAll()"]
```

1. **Monitör Tespiti:** `MonitorHelper.GetMonitors()` (`MonitorHelper.cs:49-86`) Win32 `EnumDisplayMonitors` + `GetMonitorInfo` ile her ekranın fiziksel piksel `WorkAreaPx` / `MonitorAreaPx` ve `IsPrimary` bilgisini toplar. `HasMultipleMonitors` (`MonitorHelper.cs:90`) her çağrıda monitör sayısını yeniden sorgular.
2. **Tek Ekran vs Çift Ekran Yerleştirme:**
   - Bağımsız pencereler `WorkstationWindowRegistry.Register` ile `Owner=null`, `Topmost=false`, `ShowInTaskbar=true` yapılandırılır (`WorkstationWindowRegistry.cs:42-54`).
   - `PopOutModule` (`WorkstationWindowRegistry.cs:92-96`), `TearOff` (`WorkspaceTabEngine.cs:314-318`) ve `QuotationLauncher` (`QuotationLauncher.cs:32-35`), `HasMultipleMonitors == true` ise `MonitorHelper.SendToNextMonitor` ile pencereyi bir sonraki monitörün çalışma alanına taşır.
3. **Konum Kalıcılığı ve Sınır Koruması:** `WindowPlacementService.Attach` (`WindowPlacementService.cs:33-39`) `SourceInitialized` anında `window-placements.json`'dan konum/boyut yükler, `MonitorHelper.EnsureVisibleOnAnyMonitor` (`MonitorHelper.cs:92-123`) ile sökülmüş monitör varsa birincil ekrana çeker ve `Closing` anında `RestoreBounds`'u kaydeder.
4. **Kapatma ve Geri Bağlama (Reattach):**
   - `DetachedModuleWindow` kapatıldığında (`WorkspaceTabEngine.cs:305-312`), `hostContent.Content = null` yapılır, `tab.IsDetached = false` işaretlenir ve sekme ana pencereye veri kaybı olmadan geri döner.
   - `MainWindow.Closed` (`MainWindow.xaml.cs:76`) `WorkstationWindowRegistry.CloseAll()` çağırarak kayıtlı tüm bağımsız pencereleri topluca kapatır.

---

## 4. Sidebar, Odak ve Üst Çubuk Etkileşimi

- **Modal Kilitleme (Asıl Donma Sebebi):** `NewServiceJobWindow`, `AddProductWindow`, `CustomerAddWindow`, `QuickAddModal`, `QuickInteractionAddWindow`, `StaffHandoverWindow`, `SchedulePlanningWindow` ve `WpfDialogService` mesaj kutuları `Owner = MainWindow` ile **`ShowDialog()`** çağırır. Bu pencereler açıkken Win32 modal döngüsü `MainWindow`'u devre dışı bırakır; sol sidebar, 36px üst çubuk ve sekme şeridi tıklanamaz.
- **Bağımsız Pencere Açıkken Sidebar Tıklaması:** Non-modal (`WorkstationWindowRegistry`) pencerelerde `Owner = null` olduğu için Z-order kilidi oluşmaz; kullanıcı `MainWindow`'a serbestçe dönebilir. Ancak `TearOff` ile 2. ekrana ayrılmış bir modüle sol sidebar'dan tekrar tıklandığında `NavigationService.NavigateTo` (`NavigationService.cs:76-77`) -> `WorkspaceTabEngine.RegisterExistingInstance` (`WorkspaceTabEngine.cs:192-194`) 2. ekrandaki pencereyi öne getirip odağı çalar; buna rağmen `mainContentVm.CurrentView = tab.ViewModel` satırı çalışır.
- **36px `WindowChrome` Hit-Test ve Overlay'ler:** `MainWindow.xaml:58,130` ve `DetachedModuleWindow.xaml:97` etkileşimli kontrolleri `WindowChrome.IsHitTestVisibleInChrome="True"` ile işaretler; sürükleme alanları (`IsHitTestVisible="False"`) başlık çubuğu taşımasını korur. Bildirim `Popup`'ı `StaysOpen="False"` (`MainWindow.xaml:202`) ile dış tıklamada kapanır, ancak `CommandPaletteOverlay` (`MainWindow.xaml:299`) `MainWindow.Deactivated` olayına bağlı değildir; başka pencereye geçildiğinde açık kalabilir.

---

## 5. Tespit Edilen Mimari Sorunlar ve Riskler

| Öncelik | Sorun | Konum (`Dosya:Satır`) | Etki |
| :--- | :--- | :--- | :--- |
| **P0** | Yetim Pencere Riski (`ShowNew()` kayıt dışı) | `ProjectQuoteEditorLauncher.cs:25-31` | `MainWindow` kapandığında açık "Yeni Proje Teklifi" pencereleri kapanmaz, uygulama süreci arka planda asılı kalır. |
| **P1** | Karma DPI (Per-Monitor DPI) Koordinat Kayması | `MonitorHelper.cs:131-156` | Mevcut ekranın DPI ölçeği hedef ekranın `WorkAreaPx` piksellerine bölünür; farklı ölçekli monitörlerde pencere yanlış konuma/boyuta oturur. |
| **P1** | Konum Kalıcılığı Yarış Durumu | `WorkstationWindowRegistry.cs:92-96`, `WorkspaceTabEngine.cs:303-319` | `WindowPlacementService.Restore` ile yüklenen kullanıcı konumu, hemen ardından gelen koşulsuz `SendToNextMonitor(..., maximize: true)` ile ezilir. |
| **P1** | Ayrık State ve Bellek Sızıntısı Riski | `MainContentViewModel.cs:555-578`, `WorkstationWindowRegistry.cs:84-97` | Sağ tıkla 2. ekranda açılan modül yeni bir `ViewModel` oluşturur; `EventAggregator` olmayan ekranlarda bayat veri oluşur ve kapanışta `Dispose()` çağrılmaz. |
| **P1** | Ayrılmış Sekme + Sidebar Senkron Bozulması | `NavigationService.cs:76-77`, `WorkspaceTabEngine.cs:192-195` | `IsDetached == true` modüle sidebar'dan tıklandığında odak 2. monitöre giderken `mainContentVm.CurrentView` yine de ayrılmış `tab.ViewModel`'e atanır. |
| **P2** | Overlay Asılı Kalma & Gölge Bulanıklığı | `MainWindow.xaml:204-209,299` | `CommandPaletteOverlay` pencere odak kaybında (`Deactivated`) kapanmaz; bildirim `Popup`'ındaki `Border` doğrudan `DropShadowEffect` taşıdığı için metin bulanıklaşabilir. |
| **P2** | Ölü / Çelişkili Arayüz Parametresi | `QuotationLauncher.cs:9,21` | `IQuotationLauncher.ShowAsync(..., bool modal = true)` ile implementasyondaki `modal = false` çelişir ve parametre gövdede hiç kullanılmaz. |
| **P2** | Yaygın ViewModel → Window Bağımlılığı | `ServiceJobViewModel.cs:1829-3020`, `MainContentViewModel.cs:722-991`, `CustomersViewModel.cs:823`, `ProductViewModel.cs:380-400` | ViewModel'lerin doğrudan `new ...Window().ShowDialog()` çağırması Clean Architecture kuralını ihlal eder ve merkezi pencere/monitör politikasını baypas eder. |
