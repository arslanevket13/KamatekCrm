# KamatekCRM — İletişim & Talepler Modülü Uçtan Uca Denetim ve Geliştirme Planı (v1)

> **Tarih:** 2026-12-21 | **Git HEAD:** `c41344c` (kirli çalışma ağacı: `245` satır) | **Mod:** Salt-okunur (Gate 1 — `0` kaynak değişikliği, `0` DDL, `0` NuGet, `0` `dotnet build/test/run`)
> **Guard Özeti (`kamatek-guard.ps1 -ShowAll`):** `CRIT=0 | WARN=67 | IGNORED=3` — İletişim / QuickMessage / CallerCard / SlaMonitor dosyalarında **0** guard ihlali.

---

## 1. Önceki Paket Durumu (`IA1` / `SU4-U09`) & Tam Dosya Haritası

### 1.1 Önceki Paketlerin Gerçek Disk Durumu

| Paket / Madde | Durum | Kanıt (`file:line [VERIFIED]`) | Not / Kalan Risk |
|---|---|---|---|
| **IA1:** `CustomerInteractionsViewModel` `IDisposable` + `Unsubscribe` | **UYGULANMIŞ (EKSİK)** | `KamatekCRM/ViewModels/CustomerInteractionsViewModel.cs:949-959` | `_interactionChangedSubscription` ve `_eventReloadDebounceCts` temizleniyor; ancak `CommandCenter.cs:26-27` içindeki `_composerLookupCts` ve `_smartQueueSearchCts` **`Dispose()` içinde serbest bırakılmıyor**. |
| **IA1:** `OnInteractionChanged` debounce + CTS + `try/catch` | **UYGULANMIŞ (RİSKLİ)** | `CustomerInteractionsViewModel.cs:972-1024` | `lock` olmadan `_eventReloadDebounceCts?.Cancel(); Dispose();` yapılıyor (LAN sync fırtınasında `ObjectDisposedException` riski). `await dispatcher.InvokeAsync(async () => ...)` `.Task.Unwrap()` olmadan iç görevi beklemiyor. |
| **IA1:** `WorkspaceTabLauncher.OpenInteractionComposerForCustomer` | **UYGULANMIŞ** | `KamatekCRM/Services/WorkspaceTabLauncher.cs:345-355` | `PrefillForCustomerAsync(customerId, presetSubject)` ile çağrılıyor. |
| **IA1:** `WorkspaceTabEngine` sekme kapatırken `Dispose()` | **UYGULANMIŞ** | `KamatekCRM/Services/WorkspaceTabEngine.cs:366` | Sekme kapanışında `Dispose()` çağrısı mevcut. |
| **IA1:** Takvim `UTC+3` sınır dönüşümü | **UYGULANMIŞ (FARKLI ADLA)** | `CustomerInteractionReadService.cs:660-700` | `GetCalendarDaySummariesAsync` metodu **`[YOK / 0]`**; gerçek metot adı `GetCalendarDayCountsAsync`. Yerel ay sınırını UTC'ye çeviriyor, ardından `.ToListAsync()` + bellek içi `GroupBy` yapıyor. |
| **SU4 / U09:** `Customer.DoNotContact` | **UYGULANMIŞ** | `Customer.cs:48`, `DatabaseInitializationService.cs:1823-1825`, `CallerCardLookupService.cs:47-222`, `CustomerInteractionsViewModel.CallerAndSegments.cs:71-146` | Model, başlangıç DDL ve `CallerCardLookupService` içinde mevcut; ancak `QuickMessageTemplateService` bu bayrağı kontrol etmiyor. |
| **SU4 / U09:** 48 saat yanıtsız eskalasyon | **KIRIK (ÜRETİMDE ÖLÜ KOD)** | `InteractionSlaMonitorService.cs:77` vs `:169-174` | Aday sorgusu `SlaDueAtUtc == null` olanları alıyor; ancak ilişkisel DB'de (`PostgreSQL`) `TryClaimAsync` **`SlaDueAtUtc != null`** şartı arıyor → her zaman `0` döner! |

### 1.2 Tam Dosya ve Katman Haritası (`49` dosya, `bin/obj/Migrations` dışı ana kod)

- **WPF Views (`KamatekCRM/Views/`):** `CustomerInteractionsView.xaml` (2058), `CustomerInteractionsView.xaml.cs` (123), `QuickInteractionAddView.xaml` (127), `.cs` (17), `QuickInteractionAddWindow.xaml` (133), `.cs` (26).
- **WPF ViewModel Partials (`KamatekCRM/ViewModels/`):**
  - `CustomerInteractionsViewModel.cs` (2342) — ana liste, takvim, çekmece, zaman çizelgesi, checklist, durum/atama/erteleme, `Dispose`, `OnInteractionChanged`.
  - `CustomerInteractionsViewModel.CommandCenter.cs` (452) — çift modlu stüdyo + akıllı öncelik kuyruğu.
  - `CustomerInteractionsViewModel.Conversions.cs` (406) — iş emri / arıza / teklif dönüşümleri.
  - `CustomerInteractionsViewModel.ExportAndShortcuts.cs` (216) — CSV/PDF dışa aktarım ve kısayollar.
  - `CustomerInteractionsViewModel.Omnichannel.cs` (197) — WA/SMS/E-posta şablon aksiyonları.
  - `CustomerInteractionsViewModel.SavedViews.cs` (169) — kayıtlı filtre görünümleri.
  - `CustomerInteractionsViewModel.CallerAndSegments.cs` (135) — `CallerCard` ve segment kuyrukları (`DoNotContact`).
  - `CustomerInteractionsViewModel.QuickSla.cs` (30) — hızlı SLA çipleri.
  - `QuickInteractionAddViewModel.cs` (453) — bağımsız hızlı talep ekleme sekmesi/penceresi.
- **WPF Services / Events / Converters:** `InteractionConverters.cs` (99), `CustomerInteractionEvents.cs` (35), `InteractionCsvExporter.cs` (61), `InteractionEventNotifier.cs` (25), `InteractionSlaMonitorHostedService.cs` (82), `Messaging/QuickMessageTemplateService.cs` (194), `PdfService.InteractionSummary.cs` (139).
- **Application / Shared:** `CustomerInteractionDtos.cs` (303), `InteractionSlaMonitorDtos.cs` (5), `ICallerCardLookupService.cs` (48), `ICustomerInteractionCommandService.cs` (91), `ICustomerInteractionReadService.cs` (54), `IInteractionDraftStore.cs` (12), `IInteractionEventNotifier.cs` (7), `IInteractionSlaMonitorService.cs` (14), `IInteractionSummaryPdfService.cs` (9), `CustomerInteractionEnums.cs` (88), `CustomerInteraction.cs` (122), `CustomerInteractionAttachment.cs` (31), `CustomerInteractionHistory.cs` (33).
- **Infrastructure:** `CustomerInteractionCommandService.cs` (1150), `CustomerInteractionReadService.cs` (1071), `CallerCardLookupService.cs` (218), `InteractionSlaMonitorService.cs` (212), `LocalFileInteractionDraftStore.cs` (55).
- **API & Hosted Service:** `KamatekCrm.API/Controllers/InteractionsController.cs` (285), `KamatekCrm.API/Services/InteractionSlaMonitorHostedService.cs` (72).
- **Web & MCP:** `KamatekCrm.Web` ve `KamatekCrm.McpServer` içinde `CustomerInteraction` / `CallerCard` / `SupplierReminder` referansı **`[YOK / 0]`**.
- **Supplier Interactions / Reminders:** `CustomerInteractions` dışında **`Supplier360Service.cs:1045-1052`**, `ISupplier360Service.cs:108-136`, `AppDbContext.cs:112-113`, `DatabaseInitializationService.cs:1462-1498` altında yaşıyor.
- **Tests (`KamatekCrm.Tests/Services/`):** `CustomerInteractionTests.cs` (107 — 3 test), `InteractionsAndAgendaTests.cs` (615 — 10 test), `InteractionSlaMonitorTests.cs` (160 — 2 test).

---

## 2. Çalışma Zamanı Arıza & Teknik Borç Tablosu (`P0 Kırık | P1 Hatalı | P2 Risk`)

| Öncelik | Konum (`file:line [VERIFIED]`) | Belirti / Kök Neden | Etkilenen Akış |
|---|---|---|---|
| **P0** | `InteractionSlaMonitorService.cs:77` vs `:169-174` | `48h` yanıtsız aday sorgusu `SlaDueAtUtc == null` döndürür; ilişkisel DB'de (`PostgreSQL`) `TryClaimAsync` **`i.SlaDueAtUtc != null && i.SlaDueAtUtc <= nowUtc`** şartı yüzünden `0` satır günceller. InMemory testte `isRelational == false` olduğu için yakalanamamış. | 48 saat yanıtsız eskalasyon üretimde **asla tetiklenmez** |
| **P1** | `InteractionSlaMonitorService.cs:96-143` | `ExecuteUpdateAsync` ile `SlaEscalatedAtUtc` anında commit edilir; sonraki `SaveChangesAsync()` hata verirse `RequiresManagerAttention`, `EntriesJson` ve `ActivityLog` yazılmadan talep sonsuza kadar eskalasyonlu gibi kilitlenir. | SLA uyarı / yönetici dikkat eskalasyonu |
| **P1** | `InteractionsController.cs:44,58,70,88,123` & `CustomerInteractionCommandService.cs:930` | Salt okuma yetkisi olan `ApplicationPermission.ViewCustomerContactData`, **HTTP `POST` oluşturma, not ekleme ve dosya yükleme (`AddAttachmentAsync`)** işlemlerine izin veriyor. | RBAC / yazma güvenliği |
| **P1** | `CustomerInteractionCommandService.cs:966-969` | Ekler `EvidenceStorageHelper.GetPortableRoot()` yerine yerel `%ProgramData%\KamatekCRM\Media\Interactions\{id}` altına yazılıyor. | Çoklu PC (LAN) ortamında başka bilgisayardan ek açılamaz |
| **P1** | `CustomerInteractionCommandService.cs:244,672,710,748,781` | Bazı mutasyonlar `_eventNotifier?.NotifyInteractionChanged(...)` çağırıyor ama `_workstationNotifier?.NotifyChanged("Interactions", ...)` **çağırmıyor** (`:343,411,493,546,860` ikisini de çağırıyor). | LAN eş zamanlı güncelleme eksikliği |
| **P1** | `CustomerInteractionsViewModel.cs:949-959` & `:972-978` | `Dispose()` `_composerLookupCts` ve `_smartQueueSearchCts` temizlemiyor; `OnInteractionChanged` kilit olmadan CTS `Cancel/Dispose` yapıyor ve `InvokeAsync(async () => ...)` `.Task.Unwrap()` kullanmıyor. | Bellek sızıntısı / sync fırtınasında `ObjectDisposedException` |
| **P1** | `QuickMessageTemplateService.cs:119-125` & `:127-180` | `BuildWhatsAppUrl` içinde **`<= 2000`** kodlanmış URL uzunluk kontrolü yok. Ayrıca `SendSmsAsync`, `SendEmailAsync`, `BuildWhatsAppUrl` `Customer.DoNotContact` bayrağını kontrol etmiyor. | Uzun Türkçe WA şablonları / KVKK iletişim tercihi |
| **P2** | `CustomerInteractionReadService.cs:255,284` | `GetSummaryMetricsAsync` ve `GetManagerAgendaAsync` `DateTime.UtcNow.Date` kullanıyor → Türkiye'de `00:00-02:59` arası kayıtlar önceki güne düşebilir. | Özet sayaçları & yönetici gündemi gün sınırı |
| **P2** | `CustomerInteractionReadService.cs:674-699` | `GetCalendarDayCountsAsync` UTC sınır dönüşümü yapıyor ama tüm ayın satırlarını belleğe çekip `GroupBy` yapıyor (500k ölçekte yoğun aylarda yüksek bellek). | Takvim performansı |

---

## 3. Veritabanı, Servis, SLA İşçisi, API/Web, RBAC/KVKK & Concurrency Bulguları

- **Veritabanı / DDL:** `AppDbContext` içinde `CustomerInteractions`, `CustomerInteractionAttachments`, `CustomerInteractionHistories`, `SupplierInteractions`, `SupplierReminders` ve `Customers.DoNotContact` (`DatabaseInitializationService.cs:1823-1825`) doğrulandı. `CustomerInteractionReadService.cs` içinde `EF.Functions.ILike(...)` + `AsNoTracking()` kullanımı iyi.
- **CSV / Dışa Aktarım:** `InteractionCsvExporter.cs:1-70` UTF-8 BOM, RFC-4180 tırnaklama ve Excel formül enjeksiyonu koruması (`=`, `+`, `-`, `@`, `\t`, `\r`) içeriyor — **`[VERIFIED OK]`**.
- **Ek Güvenliği:** `CustomerInteractionCommandService.cs:918-950` uzantı allowlist (`.png/.jpg/.jpeg/.webp/.pdf/.docx/.xlsx/.txt`), `15 MB` boyut sınırı, SHA-256 tekilleştirme ve güvenli dosya adı temizliği mevcut — **`[VERIFIED OK]`** (yalnızca ortak depolama yolu ve yazma izni ayrımı eksik).
- **SLA İşçisi Çift Çalışma:** WPF (`KamatekCRM/Services/InteractionSlaMonitorHostedService.cs:64-65`, `IsConnected` korumalı) ve API (`KamatekCrm.API/Services/InteractionSlaMonitorHostedService.cs`) ikisi de 60 sn aralıkla çalışıyor; PostgreSQL'de atomik claim nedeniyle normal koşullarda çakışmaz ancak `SlaDueAtUtc == null` (48h) kolu kırık.
- **Sessiz `catch` Envanteri:** Etkileşim dosyalarında `0` boş `catch {}` (`G05=0`). Çoğu `catch` bloğu `ReportInteractionException(...)` veya `Serilog.Log.Error/Warning` ile düzgün raporlanıyor.

```mermaid
flowchart LR
  UI["CustomerInteractionsView / QuickAdd"] --> VM["CustomerInteractionsViewModel (8 partials)"]
  VM --> CMD["CustomerInteractionCommandService"]
  VM --> READ["CustomerInteractionReadService"]
  CMD --> DB[("PostgreSQL")]
  SLA_WPF["WPF SLA HostedService (60s)"] --> MON["InteractionSlaMonitorService"]
  SLA_API["API SLA HostedService (60s)"] --> MON
  MON --> DB
  CMD --> EVT["IInteractionEventNotifier"]
  CMD -. "5 metotta EKSİK" .-> LAN["IWorkstationDataChangeNotifier"]
  EVT -->|"lock'suz CTS debounce!"| VM
```

---

## 4. Uçtan Uca Kullanıcı Akışı Durum Matrisi

| Akış | Durum | Not / Kırık Adım |
|---|---|---|
| İlk yükleme, boş durum, arama, takvim | **ÇALIŞIYOR (P2)** | `GetCalendarDayCountsAsync` UTC+3 doğru; özet sayaçlar (`:255,284`) UTC gününde kalıyor. |
| Yeni talep oluşturma & deep-link (`OpenInteractionComposerForCustomer`) | **ÇALIŞIYOR** | `WorkspaceTabLauncher.cs:345` prefill aktif. |
| Durum güncelleme, erteleme, devir, not/checklist | **YARIM (P1)** | 5 mutasyonda LAN `WorkstationDataChangeNotifier` bildirimi eksik. |
| Ek yükleme / açma | **YARIM (P1)** | Yerel `%ProgramData%` nedeniyle LAN'daki diğer PC açamaz; yazma izni salt-okuma iznine bağlı. |
| 48 saat yanıtsız SLA eskalasyonu | **KIRIK (P0)** | `TryClaimAsync` `SlaDueAtUtc != null` filtresi nedeniyle PostgreSQL'de ölü kod. |
| WA / SMS / E-posta şablon gönderimi | **YARIM (P1)** | `wa.me` `<= 2000` URL sınırı ve `DoNotContact` kontrolü eksik. |
| CSV dışa aktarım | **ÇALIŞIYOR** | UTF-8 BOM + formül enjeksiyonu koruması aktif. |
| `SupplierInteractions` / `SupplierReminders` | **AYRI MODÜL** | `Supplier360Service` içinde ayrı yaşıyor; İletişim gelen kutusunda birleşik değil. |
| API (`InteractionsController`) | **YARIM (P1)** | `POST` uçları salt okuma yetkisiyle açık. |
| Web / MCP erişimi | **EKSİK** | `KamatekCrm.Web` ve `KamatekCrm.McpServer` içinde `0` referans. |

---

## 5. XAML / Binding / 3-Tema / DPI / Unified Workspace & Test Boşlukları

- **XAML Hijyeni:** `CustomerInteractionsView.xaml`, `QuickInteractionAddView.xaml`, `QuickInteractionAddWindow.xaml` → `HEX=0`, `AutomationProperties.Name=48`, `Tabular=38`, `G01=0`, `G04=0`, `G11=0`.
- **Test Boşlukları:** 15 test metodu mevcut (`CustomerInteractionTests`: 3, `InteractionsAndAgendaTests`: 10, `InteractionSlaMonitorTests`: 2). **En kritik kör nokta:** `InteractionSlaMonitorTests` InMemory üzerinde çalıştığı için PostgreSQL'deki `TryClaimAsync` 48h `SlaDueAtUtc != null` P0 hatasını yakalayamadı. `QuickMessageTemplateService` (`DoNotContact` + `wa.me` 2000 sınırı) ve LAN ek depolama testleri eksik.

---

## 6. Akıllı Geliştirme & Ürün Evrimi Önerileri (0-LLM)

1. **Hızlı Kazanım — Birleşik Gelen Kutusu (Müşteri + Tedarikçi):** Mevcut `SupplierReminders` ve `CustomerInteractions` açık kayıtlarını tek sekme görünümünde filtre çipleriyle (`Bana Atanan | Atanmamış | Eskale | Tedarikçi Hatırlatma`) sunmak.
2. **Hızlı Kazanım — Slash Şablon Yazıcı (`/hazir`, `/adres`, `/iban`, `/randevu`):** Mevcut `IQuickMessageTemplateService` ile doğrudan not/mesaj kutusunda sıfır-LLM otomatik doldurma.
3. **Derin İyileştirme — Deterministik Öncelik & Mükerrer Uyarısı:** Türkçe anahtar kelime kuralı (`"acil, görüntü yok, yangın, kesinti, su"` → öncelik/kategori önerisi, kullanıcı onaylı) ve aynı müşteri + 24 saat açık benzer konu uyarısı.
4. **Pre-Mortem (Risk):** `TryClaimAsync` ve `SaveChangesAsync` tek transaction veya tek atomik `UPDATE ... RETURNING` altında toplanmazsa ağ kopmalarında "sessizce eskalasyonlu ama bildirimsiz" hayalet talepler oluşur.

---

## 7. Cerrahi 4 Fazlı Düzeltme & Geliştirme Yol Haritası (`CI1`..`CI4`)

```yaml
CI1_p0_sla_concurrency_and_sync:
  A_backend_vm:
    - Fix InteractionSlaMonitorService.TryClaimAsync for SlaDueAtUtc == null (48h unanswered) + wrap claim/update atomically
    - Add lock around _eventReloadDebounceCts + dispose _composerLookupCts/_smartQueueSearchCts in CustomerInteractionsViewModel
    - Unwrap dispatcher.InvokeAsync(...).Task.Unwrap() in OnInteractionChanged
    - Add missing _workstationNotifier.NotifyChanged("Interactions", ...) on all 5 mutation paths
  B_verify:
    - Add relational/SQLite test for 48h unanswered SLA claim + VS compile + kamatek-guard

CI2_rbac_lan_attachments_and_omnichannel_safety:
  A_backend_security:
    - Separate write permission from ViewCustomerContactData in InteractionsController & AddAttachmentAsync
    - Move interaction attachments to EvidenceStorageHelper.GetPortableRoot() (LAN-safe)
    - Enforce Customer.DoNotContact & encoded wa.me <= 2000 limit in QuickMessageTemplateService
    - Convert SummaryMetrics/ManagerAgenda day boundaries to local UTC+3 start/end
  B_ui_and_tests:
    - Show clear DoNotContact badge & clipboard fallback for oversized WA messages + add unit tests

CI3_unified_workspace_ux_and_keyboard_speed:
  A_vm:
    - Safe keyboard shortcuts (N, /, J/K, E, S, R, Ctrl+Enter) respecting TextBox focus
    - Optional unified SupplierReminders read-only feed in CustomerInteractions queue
  B_xaml:
    - Compact 1366x768 @ 125% DPI header rhythm + actionable empty state (no fake rows) + 3-theme parity check

CI4_smart_deterministic_inbox:
  A_engine:
    - 0-LLM Turkish urgency/intent tagger (human-confirmed) + 24h duplicate-thread detector
    - Slash template expander (/hazir, /adres, /iban, /randevu) + promised callback deadline tracker
  B_ui:
    - Inline suggestion chips & collision warning banner on concurrent edit
```
