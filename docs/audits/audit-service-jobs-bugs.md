> **UYARI (Yerel İşçi Durumu):** Tarama sırasında yerel `llama-server` (`127.0.0.1:9931`) kapalıydı (`scripts/start-local-worker.ps1`). Kurala uygun olarak 150+ satır hiçbir dosya tam okunmadan; tüm bulgular `codemap_locate`, `Select-String`, dar `codemap_peek` (`<= 60` satır) ve `scripts/kamatek-guard.ps1` ile `%100 [VERIFIED]` doğrulandı.

# İş Emirleri (ServiceJobs) — Bug & Hatalı Kod Taraması

**Tarih:** 2026-12-10 | **Kapsam:** Yalnızca gerçek bug'lar, yarış durumları, stok/cari tutarsızlıkları, bellek/500k ölçek ve RBAC/API açıkları (**yeni özellik yok**).  
**Taranan Çekirdek Dosyalar:** `16` dosya (`ServiceJobViewModel*.cs`, `WorkOrderWorkspaceViewModel*.cs`, `InstallationEditorViewModel.cs`, `ServiceJobCommandService.cs`, `ServiceJobReadService.cs`, `ServiceJobsView.xaml*`, `NewServiceJobView.xaml*`, `ServiceJobsController.cs`, `PdfService.cs`).  
**Elenen False-Positive:** `2` adet (`ServiceJobViewModel.CanSaveServiceJob` zaten `!IsSaving` korumalı; `ServiceJobCommandService.DeleteAsync` zaten `DeleteRecords` + `IsStockDeducted` + `StockReservations` temizliği yapıyor — asıl açık API `ServiceJobsController`'da!).  
**`kamatek-guard.ps1` (`ServiceJob*`/`WorkOrder*`/`Installation*`):** `CRIT=0` | `G08=4` (`InstallationEditorViewModel:263`, `WorkOrderQuotationViewModel:487`, `WorkspaceInstallationViewModel:140,191`) | `G12=46` (`NewServiceJobView*`, `ServiceJobsView`) | `G14=7` (`PdfService.cs` iş emri/servis formu `DateTime.Now`).  
**`wpf-binding-errors.log`:** `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` diskte bulunamadı (`0` kayıtlı çalışma zamanı hatası).

---

## Bölüm 1 — P0 Kritik Buglar (Veri Kaybı, Stok/Cari Bozulması, RBAC, 500k Donma)

| ID | Dosya:Satır | Bug Sınıfı | Kök Neden & Tekrar Üretme Senaryosu | Kanıt (`[VERIFIED]`) |
|---|---|---|---|---|
| **P0-1** | `KamatekCrm.API/Controllers/ServiceJobsController.cs:282-336` | Stok Bozulması / Çift Düşüm | `PATCH /api/servicejobs/{id}/status` transaction açmadan doğrudan `product.TotalStockQuantity -= item.QuantityUsed` yapıyor. `IsStockDeducted` kontrol/güncellemesi, `Inventory` depo düşümü, `StockTransaction` defteri ve `StockReservations` serbest bırakma YOK. API ile `Completed` yapılan iş WPF'te tekrar işlenirse **stok çift düşer**; depo stoğu ile `TotalStockQuantity` kalıcı olarak kopar. | `ServiceJobsController.cs:292-320` (`product.TotalStockQuantity -= item.QuantityUsed`, `IsStockDeducted` yok). |
| **P0-2** | `KamatekCrm.API/Controllers/ServiceJobsController.cs:341-352` | Veri Kaybı & RBAC Açığı | `DELETE /api/servicejobs/{id}` yalnızca `[Authorize]` ile korunuyor (`DeleteRecords`/Admin kontrolü yok). `Completed` veya `IsStockDeducted == true` kontrolü yapmadan, `StockReservations` temizlemeden `_context.ServiceJobs.Remove(job)` ile **HARD DELETE** yapıyor! Herhangi bir Teknisyen/Kasiyer tamamlanmış iş emrini kalıcı silebilir. | `ServiceJobsController.cs:342-352` (`_context.ServiceJobs.Remove(job);`). |
| **P0-3** | `KamatekCrm.Infrastructure/Services/ServiceJobReadService.cs:39-55, 251-257` | 500k Ölçek / OOM Donma | `GetWorkspaceAsync()` tüm `Customers` ve tüm `Products` tablolarını **sınırsız `ToListAsync()`** ile RAM'e yüklüyor. `GetDashboardAsync()` (`251-257`) tüm tamamlanmış iş emirlerini sınırsız `ToListAsync()` çekip bellekte `Average` hesaplıyor. 500k müşteri/ürün/iş emrinde WPF donar/OOM olur. | `ServiceJobReadService.cs:39-46, 52-55, 251-254`. |
| **P0-4** | `KamatekCrm.API/Controllers/ServiceJobsController.cs:394-429` | 500k Ölçek / API OOM | `GET /api/servicejobs/stats` tüm `ServiceJobs` tablosunu `ToListAsync()` ile RAM'e çekip bellekte 9 ayrı `Count(...)` ve `Average(...)` yapıyor. | `ServiceJobsController.cs:402-429` (`var allJobs = await _context.ServiceJobs...ToListAsync()`). |
| **P0-5** | `KamatekCrm.Infrastructure/Services/ServiceJobReadService.cs:54, 205` + `ServiceJobViewModel.Phase17.cs:435-450` + `NewServiceJobView.xaml:636, 663` | RBAC `ViewCosts` Sızıntısı | Sunucu `GetWorkspaceAsync` (`PurchasePrice`) ve `GetMaterialsAsync` (`UnitCost`) `ApplicationPermission.ViewCosts` maskelemesi yapmıyor; `NewServiceJobView.xaml` üzerinde `MaterialCostTotal` ve `ProfitMarginDisplay` (brüt kâr + marj %) yetkisiz rollere (Teknisyen/Danışma) açıkça gösteriliyor. | `ServiceJobReadService.cs:54,205`; `NewServiceJobView.xaml:636,663`. |
| **P0-6** | `KamatekCrm.API/Controllers/ServiceJobsController.cs:357-388` | Stok / Tutar Tutarsızlığı | `POST {id}/items` ve `DELETE {id}/items/{itemId}` uçları `job.Status == Completed || job.IsStockDeducted` kontrolü yapmıyor; tamamlanmış/stok düşülmüş iş emrine sonradan parça ekleyip çıkarabiliyor ve stok/rezervasyon/toplam tutarı bozuyor. | `ServiceJobsController.cs:358-387`. |

---

## Bölüm 2 — P1 Yüksek Öncelikli Hatalar (Yarış, Bellek Sızıntısı, UTC, Sessiz Catch)

| ID | Dosya:Satır | Bug Sınıfı | Kök Neden & Tekrar Üretme Senaryosu | Kanıt (`[VERIFIED]`) |
|---|---|---|---|---|
| **P1-1** | `KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs` (tüm yazım metotları) | Concurrency (`xmin`) | Dosyada **0 adet** `DbUpdateConcurrencyException` yakalaması var (`Select-String = 0`). LAN çoklu PC'de aynı iş emri eşzamanlı güncellenirse ham EF hata mesajı döner. | `Select-String "DbUpdateConcurrencyException"` -> 0 eşleşme. |
| **P1-2** | `KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs:3597-3610` | Mali Kayıt Ezme (Append-Only İhlali) | `SyncDeliveryFinancialsAsync` içinde `existingPayment != null` iken mevcut `Transaction.Amount` ve `CashTransaction.Amount` yerinde değiştiriliyor (ters kayıt/storno yerine mutasyon) ve `CashTransaction` yalnız `ReferenceNumber == $"JOB-{job.Id}"` ile aranıyor. | `ServiceJobCommandService.cs:3599-3609`. |
| **P1-3** | `KamatekCRM/ViewModels/ServiceJobViewModel.cs:31, 42` & `Phase17.cs:312-313` | Bellek & CTS Sızıntısı | `ServiceJobViewModel` `IDisposable` implemente etmiyor; 3 adet `CancellationTokenSource` (`_searchCts`, `_customerSearchCts`, `_productSearchCts`) sekme kapandığında iptal/dispose edilmiyor. | `ServiceJobViewModel.cs:31,42`; `Phase17.cs:312-313`. |
| **P1-4** | `KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs:3875, 3900` | Sessiz Catch (Logsuz Hata) | `CheckRepeatRepairAsync` ve `GetCustomerAssetsAsync` içindeki `catch (Exception)` blokları istisnayı hiçbir `ILogger`'a yazmadan yutuyor (üretimde kök neden izlenemiyor). | `ServiceJobCommandService.cs:3875, 3900`. |
| **P1-5** | `KamatekCRM/Services/PdfService.cs:818, 837, 1432, 2392, 2537, 2654, 2788` | UTC Standardı (`G14`) | İş emri / servis formu / kurulum PDF çıktılarında `DateTime.Now` kullanılıyor (`DateTime.UtcNow.ToLocalTime()` olmalı). | `kamatek-guard.ps1` `G14` + `PdfService.cs:818,837,1432`. |

---

## Bölüm 3 — P2 Kod Kalitesi & Guard Uyarıları

- **`G08` (`ShowDialog()` dış çağrılar — 4 adet):** `KamatekCRM/ViewModels/InstallationEditorViewModel.cs:263`, `WorkOrderQuotationViewModel.cs:487`, `Workspace/WorkspaceInstallationViewModel.cs:140, 191`.
- **`G12` (`Unmatched DataContext VM` — 46 adet):** `NewServiceJobView.xaml` (12), `NewServiceJobWindow.xaml` (2), `ServiceJobsView.xaml` (32) — `ServiceJobsView` / `NewServiceJobView` -> `ServiceJobViewModel` isim eşleşmesi nedeniyle guard raporu kirleniyor (`scripts/kamatek-guard.ps1` haritası veya `d:DataContext` hizalaması ile 0'a indirilebilir).

---

## Bölüm 4 — 2 Hazır Cerrahi Onarım Paketi (YAML — Yeni Özellik YOK, Sadece Bug Fix)

```yaml
PAKET_J1:
  ad: "P0 Kritik Bug Onarımı (API Stok/Hard-Delete, 500k Ölçek, RBAC ViewCosts)"
  oncelik: P0
  kapsam:
    - id: J1.1
      baslik: "API ServiceJobsController Stok Bozulması, Hard-Delete ve Kilitli Kalem Onarımı"
      dosyalar:
        - KamatekCrm.API/Controllers/ServiceJobsController.cs
      degisiklik:
        - "PATCH {id}/status: Ham product.TotalStockQuantity -= kaldır; durum geçişini ve stok/rezervasyon yönetimini doğrudan IServiceJobCommandService (veya atomik Serializable + IsStockDeducted + Inventory + StockTransaction + StockReservations) üzerinden yürüt."
        - "DELETE {id}: [Authorize(Roles = \"Admin,Manager\")] ekle; hard Remove(job) yerine IServiceJobCommandService.DeleteAsync / soft-delete (Completed & IsStockDeducted engeli + StockReservations temizliği) kullan."
        - "POST {id}/items & DELETE {id}/items/{itemId}: Completed veya IsStockDeducted == true iş emirlerinde 409 Conflict dön."
        - "GET stats: Tüm tabloyu ToListAsync() çekmeyi kaldır; tek SQL GroupBy agregasyonu + ortalama tamamlanma süresi için SQL/sınırlı sorgu kullan."
    - id: J1.2
      baslik: "ServiceJobReadService 500k Ölçek + Sunucu Tarafı ViewCosts Maskeleme"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ServiceJobReadService.cs
      degisiklik:
        - "GetWorkspaceAsync: Customers ve Products için güvenli üst sınır (Take(100)/Take(200)) + mevcut SearchCustomersAsync/SearchProductsAsync akışını koru; allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts) yoksa PurchasePrice = 0m maskele."
        - "GetMaterialsAsync: allowCost yoksa UnitCost = 0m maskele."
        - "GetDashboardAsync: Sınırsız completionRows ToListAsync() kaldır; son 1000 tamamlanan iş veya SQL agregasyonu ile hesapla."
    - id: J1.3
      baslik: "NewServiceJobView & ServiceJobViewModel RBAC ViewCosts Kalkanı"
      dosyalar:
        - KamatekCRM/ViewModels/ServiceJobViewModel.cs
        - KamatekCRM/ViewModels/ServiceJobViewModel.Phase17.cs
        - KamatekCRM/Views/NewServiceJobView.xaml
      degisiklik:
        - "ServiceJobViewModel'e IApplicationAuthorizationService? enjekte et -> bool CanViewCost."
        - "NewServiceJobView.xaml:636 (MaterialCostTotal) ve 663 (ProfitMarginDisplay) satırlarını CanViewCost ile gizle."

PAKET_J2:
  ad: "P1 + P2 Onarımı (Concurrency, Dispose/CTS, Sessiz Catch, Append-Only Kasa, PDF UTC)"
  oncelik: P1
  kapsam:
    - id: J2.1
      baslik: "ServiceJobCommandService Concurrency, Sessiz Catch & Append-Only Ödeme Düzeltmesi"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
      degisiklik:
        - "Kritik yazım/güncelleme catch zincirlerine DbUpdateConcurrencyException (temiz Türkçe mesaj) ekle."
        - "Satır 3875 ve 3900 catch (Exception ex) bloklarına _logger?.LogWarning(ex, ...) ekle."
        - "Satır 3597-3610 SyncDeliveryFinancialsAsync: Mevcut Transaction/CashTransaction tutarını yerinde ezmek yerine fark/storno güvenlik kontrolü ve yalnız aktif kayıt eşleştirmesi uygula."
    - id: J2.2
      baslik: "ServiceJobViewModel IDisposable & CTS Temizliği"
      dosyalar:
        - KamatekCRM/ViewModels/ServiceJobViewModel.cs
      degisiklik:
        - "ServiceJobViewModel : ViewModelBase, IDisposable yap; Dispose() içinde _searchCts, _customerSearchCts, _productSearchCts iptal + dispose et."
    - id: J2.3
      baslik: "PdfService İş Emri UTC (G14) Temizliği"
      dosyalar:
        - KamatekCRM/Services/PdfService.cs
      degisiklik:
        - "Satır 818, 837, 1432, 2392, 2537, 2654, 2788 DateTime.Now kullanımlarını DateTime.UtcNow.ToLocalTime() yap (G14: 14 -> 7)."
```
