# KamatekCRM — `CustomerInteractions` & `ManagerAgenda` Derin Adli Denetim Raporu (`v1`)

> **Kapsam:** Gate 1 Salt-Okunur Uçtan Uca Teşhis (`STRICT READ-ONLY`, kod değişikliği ve `dotnet build/test/run` yok).  
> **Kanıt Standardı:** Her bulgu `<=60` satır dar `read_file` / `Select-String` (`file:line [VERIFIED]`) ile doğrulanmıştır.  
> **Statik Kapı:** `kamatek-guard.ps1 -ShowAll` → `CRIT=0 | WARN=67` — **her iki modülde 0 guard ihlali** (`G01–G16` içinde `Interaction`/`ManagerAgenda`/`QuickInteraction` eşleşmesi: `0`).  
> **Tarih:** 2026-12-21

---

## 1. Kök Neden & Çalışma Zamanı Arıza Tablosu (`P0 Kırık / P1 Hatalı / P2 Risk`)

### A. `CustomerInteractions` (`İletişim & Talepler`)

| Öncelik | Dosya:Satır (`[VERIFIED]`) | Bulgu & Tekrarlama Mekanizması | Kök Neden |
|---|---|---|---|
| **`P0`** | `KamatekCRM\Services\WorkspaceTabLauncher.cs:25` | `OpenInteractionComposerForCustomer(int customerId, string presetSubject)` çağrıldığında müşteri ve konu **sessizce düşürülüp** boş `QuickInteractionAddTab` açılıyor. | `IWorkspaceTabLauncher` default metodu `=> OpenQuickInteractionTab();` ve `WorkspaceTabLauncher` sınıfı metodu override etmiyor (`0` override hit). |
| **`P0`** | `KamatekCRM\ViewModels\CustomerInteractionsViewModel.cs:939` | `AddTransient<CustomerInteractionsViewModel>` her yeniden açılışta zombi abone biriktiriyor; tek bir olayda N kat `LoadInteractionsAsync` + `LoadCalendarCountsAsync` + `LoadSmartPriorityQueueAsync` + `GetByIdAsync` tetikleniyor. | `EventAggregator.Instance.Subscribe<CustomerInteractionChangedEvent>(OnInteractionChanged)` çağrısı **hiçbir partial dosyada `Unsubscribe` / `IDisposable.Dispose` edilmiyor** (`Select-String`: `0` hit). |
| **`P0`** | `KamatekCRM\ViewModels\CustomerInteractionsViewModel.cs:954-972` | `InteractionSlaMonitorHostedService` veya Paket 3 LAN senkronu arka arkaya olay yayınladığında üst üste DB sorgusu ve eşzamanlı `ObservableCollection` mutasyonu / yakalanmayan async istisna oluşuyor. | `OnInteractionChanged` içinde `Dispatcher.InvokeAsync(async () => ...)` debounce, `try/catch` ve `CancellationToken` olmadan çalışıyor. |
| **`P1`** | `KamatekCRM\ViewModels\CustomerInteractionsViewModel.cs:1492,1500,1506,1533` | Arka plan iş parçacığından senkron `Dispatcher.Invoke(...)` çağrısı yapılıyor. | UI thread bekleyen bir akışla çakışmasında klasik WPF deadlock riski (`InvokeAsync` olmalı). |
| **`P1`** | `KamatekCrm.Infrastructure\Services\CustomerInteractionReadService.cs:665-695` | `GetCalendarDaySummariesAsync` yerel saat `00:00–02:59` (`UTC+3`) arasında açılan/takip edilen kayıtları **bir önceki güne** yazıyor. | `startUtc`/`endUtc` yerel gün yerine doğrudan `new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc)` olarak hesaplanıyor; `.GroupBy(x => (i.FollowUpDate ?? i.InteractionDate).Date)` UTC gününe göre grupluyor. |
| **`P2`** | `KamatekCRM\ViewModels\CustomerInteractionsViewModel.cs` | 6 partial dosyada çok sayıda dağınık `catch (Exception ex)` bloğu bulunuyor; bazı ikincil yüklemelerde kullanıcıya görünür durum/toast yerine yalnız log düşülüyor. | Merkezi hata sınıflandırması ve tek tip `SafeReloadAsync` katmanı eksik. |

### B. `ManagerAgenda` (`Yönetici Gündemi`)

| Öncelik | Dosya:Satır (`[VERIFIED]`) | Bulgu & Tekrarlama Mekanizması | Kök Neden |
|---|---|---|---|
| **`P0`** | `KamatekCRM\ViewModels\ManagerAgendaViewModel.cs:397-419` | `LoadAgendaAsync()` `_loadingService.Show()` global engelleyici overlay'ini **5 ardışık ağ/DB çağrısı** boyunca açık tutuyor; ilk kaynak (`GetManagerAgendaAsync`) hata fırlatırsa `LoadCustomerRemindersAsync`, `LoadUpcomingSupplierDuesAsync`, `LoadMaterialQuoteAlertsAsync`, `LoadUrgentPulseRequestsAsync` **hiç çalışmıyor**. | Kaynak bazlı hata izolasyonu (`try/catch` per source) ve paralel yükleme yok. |
| **`P1`** | `KamatekCRM\ViewModels\ManagerAgendaViewModel.cs:1058-1081` | `NavigateToSource()` Zero-Loss Workspace Shell yerine eski `_navigationService.NavigateTo<...>()` çağrısını kullanıyor; aynı ViewModel'in diğer metotları (`L493–567`, `L1404`, `L1468`) `IWorkspaceTabLauncher` kullanıyor. | İki farklı navigasyon yolu karışmış durumda; sekme odaklama/tear-off davranışı tutarsız. |
| **`P1`** | `KamatekCRM\ViewModels\ManagerAgendaViewModel.cs:323-324` & `L1471-1479` | `ManagerAgendaViewModel` `IDisposable` ile aboneliklerini temizliyor **ancak** `WorkspaceTabEngine` kapatmada VM `Dispose()`'unu düzenli çağırıp çağırmadığı her yolda garanti değil; `OnInteractionChanged` tetiklendiğinde debounce olmadan tüm liste yeniden yüklenebilir. | `OnWorkstationDataChanged` debounce kullanırken `OnInteractionChanged` (`L323`) doğrudan `Dispatcher.InvokeAsync` çağırıyor. |
| **`P2`** | `KamatekCRM\ViewModels\ManagerAgendaViewModel.cs:154,167` & `ManagerAgendaView.xaml:632` | `CanViewCost` maskelemesi tedarikçi vade tutarlarında uygulanmış, ancak `CanViewFinance` kontrolü her finansal kartta tek tip değil. | RBAC denetiminin okuma servisi tarafında merkezileştirilmesi gerekir. |

---

## 2. Veri Akışı, Event & Concurrency Haritası

```mermaid
flowchart LR
    SLA["InteractionSlaMonitorHostedService (60s poll, atomik DB claim)"] --> DB[(PostgreSQL)]
    DB --> LAN["Paket 3 LISTEN/NOTIFY -> WorkstationDataChangedEvent"]
    LAN --> CI["CustomerInteractionsViewModel (Zombi Subscribe! No Dispose!)"]
    LAN --> MA["ManagerAgendaViewModel (Debounced Workstation / Un-debounced Interaction)"]
    LAN --> LR["MainContentViewModel.LiveRiskCount (500ms debounce, 60s timer)"]
    CI -->|"CustomerInteractionChangedEvent (Unthrottled)"| MA
```

- **En Kritik Concurrency Riski:** `CustomerInteractionsViewModel` (`AddTransient`) `Dispose` etmediği için birden çok zombi örnek canlı kalıyor; `InteractionSlaMonitorHostedService` tek bir uyarı ürettiğinde bile tüm zombi örnekler eşzamanlı DB yükleme başlatıyor.
- **Doğrulanan Güvenli Katmanlar:** `InteractionSlaMonitorHostedService` (WPF & API) `IDatabaseConnectionProvider.IsConnected` + atomik DB sahiplenmesi kullanıyor; `AppDbContext` `CustomerInteractions`, `CustomerInteractionHistories`, `CustomerInteractionAttachments`, `SupplierInteractions`, `SupplierReminders` DbSet'leri ve indeksleri sağlam.

---

## 3. XAML / Binding / Tema / DPI & `ShowDialog` Bulguları

- **`ShowDialog` (`G08`) & `#hex` (`G01`):** Her iki modülde **`0` yeni `#hex`** ve **`0` `ShowDialog`** (drawer ve "Dönüştür ▾" menüleri inline / `0 ShowDialog` olarak kurulmuş).
- **Drawer Overlay (`CustomerInteractionsView.xaml:1823-1831`):** `Panel.ZIndex="100"`, `Visibility="{Binding IsDrawerOpen}"`, `IsHitTestVisible="{Binding IsDrawerOpen}"` — kapalıyken tıklamaları engellemez.
- **Tema & Tabular:** `ManagerAgendaView.xaml` tüm sayısal KPI'larda `Typography.NumeralAlignment="Tabular"` ve tema brush'larını (`StatusErrorFg`, `StatusWarningFg`, `StatusInfoFg`, `AccentBrush`) kullanıyor.
- **Eksik/Riskli:** `ManagerAgendaView.xaml` içinde `ColumnHeaderHeight` ve tek tip `DataGrid` stili yerine karma kart düzeni var; `1366x768 @ 125% DPI` görünümünde 5 kaynağı tek ekranda göstermek için dikey kaydırma yoğun.

---

## 4. Eksik Yetenek & Akıllandırma Fırsatları (Zero-Friction UX)

1. **`CustomerInteractions` Omnichannel Gelen Kutusu:**
   - `OpenInteractionComposerForCustomer(customerId, presetSubject)` gerçekten müşteri telefonu/adı/konusunu doldurarak açılmalı (tek tık CRM'den talep).
   - Liste üstünde tek tık SLA filtresi (`Geciken | Bugün | Bana Atanan | Yöneticiye Eskale`) ve `SafeReloadAsync` ile sıfır donma.
2. **`ManagerAgenda` Tek Tık Yönetici Kokpiti:**
   - **"Bugün En Kritik 5 İş"** öncelik şeridi (geciken SLA + yüksek tutarlı vade + yedekleme eskimesi birleşik skor).
   - Kart satırlarında tek tık **`Ertele (+1g/+3g)`**, **`Tamamla`**, **`WA Hatırlat`** (doğrudan `IQuickMessageTemplateService`) ve **`İş Emrini/Cariyi Aç`** (`IWorkspaceTabLauncher`).
   - Arka plan kaynak yüklemesinin `Task.WhenAll` + kaynak bazlı `try/catch` ile **kısmi başarı (fault-isolation)** desteklemesi (bir modül yavaş/hatalıysa diğer 4 kart anında görünür!).

---

## 5. Cerrahi Onarım & Yükseltme Planı (`IA1` & `IA2`)

```yaml
IA1_P0_Stabilite_ve_Kilit_Onarimi:
  goal: "Zombi abone, refresh storm, global overlay kilidi, UTC+3 takvim kayması ve düşen deep-link parametrelerini kapatmak"
  A_Backend_VM:
    - "WorkspaceTabLauncher.cs: OpenInteractionComposerForCustomer(int customerId, string presetSubject) override -> müşteri & konu prefill"
    - "CustomerInteractionsViewModel.cs: IDisposable + Unsubscribe, OnInteractionChanged için 400ms debounce + try/catch + CTS, Dispatcher.Invoke -> InvokeAsync"
    - "ManagerAgendaViewModel.cs: LoadAgendaAsync per-source fault isolation (Task.WhenAll + her kaynak için bağımsız try/catch, global LoadingOverlay yerine lokal IsBusy), NavigateToSource() -> IWorkspaceTabLauncher, OnInteractionChanged debounce"
    - "CustomerInteractionReadService.cs: GetCalendarDaySummariesAsync yerel gün (UTC+3) -> UTC sınır düzeltmesi"
  VS_Build: "Visual Studio derleme onayı"
  B_UI_Verification: "Çift sekme aç/kapa, SLA olay fırtınası ve 00:00-02:59 kayıtlarının doğru güne düşmesi smoke testi"

IA2_Akilli_Iletisim_ve_Tek_Tik_Yonetici_Kokpiti:
  goal: "Zero-Friction omnichannel gelen kutusu ve tek tık aksiyonlu yönetici kokpiti"
  A_Backend_VM:
    - "ManagerAgendaViewModel: 'Bugün En Kritik 5 İş' birleşik öncelik puanlaması + tek tık Ertele (+1g/+3g) / Tamamla / WA Hatırlat (IQuickMessageTemplateService)"
    - "CustomerInteractionsViewModel: tek tık hızlı SLA chip'leri ve merkezi RBAC tutarlılığı"
  VS_Build: "Visual Studio derleme onayı"
  B_XAML_UI:
    - "ManagerAgendaView.xaml: kompakt kritik-5 şeridi, 1366x768 @ 125% DPI dengeli yoğunluk, Tabular, 3-tema Y/Y/Y doğrulama"
    - "CustomerInteractionsView.xaml: hızlı SLA filtre çubuğu (0 ShowDialog, 0 #hex)"
```
