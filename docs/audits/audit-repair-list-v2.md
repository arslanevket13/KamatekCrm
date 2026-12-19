# Tamir Listesi (`RepairList`) Post-B2 Denetim & Atölye V2 Geliştirme Planı

- **Tarih:** 2026-12-08
- **Kapsam:** `RepairListView.xaml`, `RepairListView.xaml.cs`, `RepairListViewModel.cs`, `RepairListViewModel.PhaseB1.cs`, `RepairListViewModel.PhaseB2.cs`, `ServiceJobCommandService.cs`, 3 Tema dosyası (`PremiumLight`, `MidnightDark`, `Glassmorphism`).
- **Yöntem Notu:** `kamatek-local-worker` `llama-server` (`127.0.0.1:9931`) çevrimdışı (`WinError 10061`) olduğu için 150+ satır dosya tam okunmadan `codemap_locate` + hedef `Select-String` + dar aralıklı `codemap_peek` (≤60 satır) ile doğrulandı.
- **Statik Kapı (`kamatek-guard.ps1`):** `CRIT=0 | WARN=121 | G11=0`. `RepairList` eşleşmeleri yalnızca 2 uyarı:
  - `G08 WARN`: `RepairListViewModel.cs:1503` (`regWindow.ShowDialog()`)
  - `G16 WARN`: `RepairListViewModel.cs:1206` (`.ToListAsync()` — sunucu taraflı `GroupBy(RepairStatus)` sonrası ≤11 satırlık KPI özeti; **false positive**, gerçek ölçek sorunu yok).
- **Çalışma Zamanı Logu (`%LocalAppData%\KamatekCrm\logs\wpf-binding-errors-*.log`):** `20261206` ve `20261207` loglarında **`RepairList` kaynaklı 0 binding hatası**.

---

## Bölüm 1: Güncel Durum & Yalnız Kırık/Eksik Kontrol Envanteri

| Dosya:Satır | Kontrol / Komut | Öncelik | Sorun | Kanıt (`[VERIFIED]`) |
|---|---|---|---|---|
| `RepairListViewModel.PhaseB1.cs:328,387` & `ServiceJobCommandService.cs:586-676` | `+ Dosya Ekle` (`AddPhotoCommand`) & `Ctrl+V` (`PasteClipboardEvidenceAsync`) | **P0** | Yüklenen kanıt fotoğrafları/PDF'ler yalnızca `ServiceJobEvidence` tablosuna yazılıyor; `ICustomerDocumentService` (`CustomerDocuments`) sistemine **hiç düşmüyor**. Yalnız `ArchiveDeliveryPdfAsync` (`PhaseB2.cs:633`) DMS'e yazıyor → kopuk iki ada oluşmuş. | `AddJobEvidenceAsync` yalnızca `context.ServiceJobEvidence.Add(...)` yapar; `PhaseB1.cs`'te `ICustomerDocumentService` çağrısı 0. |
| `RepairListViewModel.PhaseB2.cs:704-708` | Müşteri DMS Özet Kartı (`CustomerArchivedDocsCount`) | **P0** | "Arşiv Belge/Kanıt" sayacı `ctx.CustomerDocuments` tablosunu **hiç sorgulamıyor**; yalnızca son 5 iş emrinin `ServiceJobEvidence` sayısını döndürüyor. Müşterinin sözleşme/kimlik/teklif belgeleri ve 6.+ iş kanıtları 0 görünür. | `var customerJobIds = recentJobs.Select(j => j.Id).ToList(); ctx.ServiceJobEvidence.CountAsync(...)` |
| `RepairListView.xaml:1080-1083` & `Theme.MidnightDark.xaml` / `Theme.Glassmorphism.xaml` | `Teslim Et` butonu (`DsFilterActiveSuccessBgBrush` + `DsFilterActiveFgBrush`) | **P1** | `MidnightDark` ve `Glassmorphism` temalarında `#FFFFFF` üzerinde `#16A34A` kontrastı **3.17:1** (< 4.5:1 WCAG AA). `PremiumLight` (`#15803D`, 4.58:1) ile uyumsuz. | `Theme.MidnightDark.xaml` & `Theme.Glassmorphism.xaml`: `Color="#16A34A"`; `Theme.PremiumLight.xaml`: `Color="#15803D"`. |
| `RepairListView.xaml:255-262` | `Triyaj` ve `Aranacak` `ToggleButton` kontrolleri | **P1** | `Style` atanmamış ham WPF `ToggleButton`. `MidnightDark` ve `Glassmorphism` temalarında sistem gri/mavi varsayılan rengiyle tema ve kontrastı bozar. | `RepairListView.xaml:255-262`: `Style` özelliği yok. |
| `RepairListViewModel.cs:1142` & `RepairListViewModel.PhaseB1.cs:362,421` | `AddPhotoCommand`, `PasteClipboardEvidenceAsync`, `DeleteEvidenceCommand` | **P1** | `CanExecute` ve eşzamanlılık/çift tıklama kilidi (`_isEvidenceBusy`) yok. Hızlı `Ctrl+V` veya çift tıklama paralel yükleme/silme yarışı üretir; `DeleteEvidenceAsync` onay istemeden siler ve DMS aynasını temizlemez. | `[RelayCommand]` parametresiz; `OnPreviewKeyDown` doğrudan `SafeFireAndForget` çağırır. |
| `RepairListViewModel.PhaseB2.cs:467,474` | `ForceStartRepairCommand`, `SwitchToWaitingForPartsCommand` | **P1** | `CanExecute = nameof(CanRunStatusAction)` eksik. `IsBusy` iken çift tıklama ile mükerrer durum geçişi tetiklenebilir. | `[RelayCommand]` (diğer durum komutlarında `CanExecute = nameof(CanRunStatusAction)` var). |
| `RepairListViewModel.cs:1463-1493` | `PrintTicketCommand` | **P2** | B2'de `GenerateDocumentCommand` (`Belgeler ▾`) ile değiştirilmiş, XAML'de hiçbir yere bağlı olmayan ölü komut. | `RepairListView.xaml` taramasında 0 eşleşme. |
| `RepairListViewModel.cs:1503` | `CreateNewRepairCommand` (`Ctrl+N`) | **P2** | `regWindow.ShowDialog()` doğrudan VM içinde çağrılıyor (`G08 WARN`) ve `!IsBusy` koruması yok. | `kamatek-guard.ps1`: `G08 WARN`. |

---

## Bölüm 2: DMS Köprüsü, DB/Ölçek, 3-Tema & `1366×768` Bulguları

### 1. Akıllı DMS Senkron Köprüsü (Kopuk Ada Analizi)
- **Teslim PDF (`PhaseB2.cs:614-659`):** `ServiceJobEvidence` + `ICustomerDocumentService.UploadBytesAsync` çift yazım yapıyor (doğru yönde).
- **Fotoğraf / `Ctrl+V` Kanıt (`PhaseB1.cs:303-412`):** Yalnız `ServiceJobEvidence` tablosuna yazıyor → Müşteri Kartı → Belgeler (DMS) sekmesinde görünmüyor.
- **Müşteri DMS Özet Kartı (`PhaseB2.cs:678-729`):** Yalnız son 5 işin `ServiceJobEvidence` sayısını okuyor → gerçek `CustomerDocuments` sayısını gizliyor.
- **Doğru Mimari (R1):** Tek bir `MirrorEvidenceToCustomerDmsAsync(...)` yardımcısı (veya `ServiceJobCommandService` içi opsiyonel `ICustomerDocumentService` köprüsü) ile `IntakePhoto`, `BenchDiagnostic`, `RepairProof`, `CustomerApproval`, `DeliveryPhoto` kayıtları otomatik `CustomerDocumentCategory.ServiceEvidence` (veya `ServiceDelivery`) olarak `SourceEntityType="ServiceJob"`, `SourceEntityId=jobId`, `#tamir,#is-{jobId}` etiketleriyle DMS'e senkronlanmalı; silmede de ilgili `CustomerDocument` soft-delete edilmelidir.

### 2. DB & Ölçek & Güvenlik
- **Kaçak `AppDbContext` Yazımı:** **0 adet** (`[VERIFIED]`). `RepairListViewModel*.cs` içindeki 10 `AppDbContext` kapsamının tamamı `AsNoTracking()` okuma sorgusu; tüm yazımlar `IServiceJobCommandService` üzerinden gidiyor.
- **Seçim Yarışı:** `LoadFullJobAsync` (`_selectionCts`) iptal mekanizması doğru kurulmuş; ancak `UploadEvidenceFilesInternalAsync` ve `DeleteEvidenceAsync` bitiminde `SelectedJob?.Id == jobId` kontrolü eklenmeli (yükleme sürerken başka kayda geçilirse eski işin kanıt listesi yeni kaydın ekranına basılmasın).

### 3. 3-Tema, Tipografi & `1366×768 @ 125% DPI` Yoğunluk Analizi
- **Sıfır Ham Emoji & Sıfır Sabit `#hex`:** `RepairListView.xaml` temiz (`G01=0`, 0 emoji).
- **Tabular Sayılar:** KPI, tarih, tutar ve sayaçların tamamında `Typography.NumeralAlignment="Tabular"` mevcut.
- **Kısayollar:** `Ctrl+N`, `Ctrl+S`, `Ctrl+R`, `Escape` tanımlı (`RepairListView.xaml:15-18`).
- **`1366×768 @ 125% DPI` (Etkin alan: `1093 × 614 DIP`, sekme/başlık hariç ~`544 DIP`):**
  - Üst başlık + 5 KPI kartı (~`136 DIP`) + sol filtre yığını (4 satır = ~`162 DIP`) + durum çipleri (`42 DIP`) + sayfalama (`42 DIP`) = **~382 DIP sabit krom**, sol listede yalnızca **~162 DIP (~2 satır)** görünür alan bırakıyor!
  - Sağ detayda üst müşteri/cihaz kartı + 6 satır müşteri profili + DMS şeridi + Atölye Hafızası + Expander, ana aksiyon olan **"Durum Değiştir"** kartını ekran dışına itiyor.
  - **Sadeleştirme Önerisi (R1):**
    1. Sol panelde `Tarih + Sıralama + Raf + Teknisyen` satırlarını tek kompakt açılır **"Gelişmiş Filtre ▾"** şeridine topla (varsayılan kapalı → sol liste alanı **+100 DIP** kazanır; arama + `Triyaj` + `Aranacak` + durum çipleri her zaman görünür kalır).
    2. Üst KPI şeridini tek satır kompakt sayaç şeridine indir (`Padding` ve `Margin` küçült → **+34 DIP** kazanım).
    3. Sağ panelde **6 satırlık Müşteri Profil Detaylarını** (Adres/Sadakat/Harcama/Şirket) varsayılan kapalı tek satır özet + açılır şeride al; **"Durum Değiştir"** aksiyonu fold üstünde kalsın.

### 4. Gerçek Atölye V2 İhtiyaç Değerlendirmesi (0 Yeni `ShowDialog()`)
1. **Satır İçi Düzenleme (In-Place Edit):** Şu an `DeviceBrand`, `DeviceModel`, `SerialNumber`, `Description`, `LaborCost`, `DiscountAmount` detay panelinde salt okunur; düzeltmek için kayıt yeniden açılamıyor. Detay kartında tek tık **"Düzenle"** modu (`IsEditingJobDetails`, `IsDirty` bayrağı, kayıt değişiminde kirli-kapanış uyarısı, `IServiceJobCommandService.UpdateRepairDetailsAsync`) ile sıfır modal çözülür.
2. **2 Aşamalı Arıza Tespiti → Müşteri Fiyat Onayı İz Kaydı:** Şu an yalnızca boolean `IsCustomerApproved` toggle'ı var; teşhis notu, teklif tutarı ve onay zamanı/kanalı kaydı yok. `DiagnosisSummary`, `QuotedPrice`, `QuoteApprovedAtUtc`, `QuoteApprovedAmount`, `QuoteApprovalChannel` alanlarıyla tek tık operatör onaylı WhatsApp teklif metni + onaysız `InRepair` geçişinde satır içi uyarı bandı eklenir.
3. **Tezgâh Süre & Burn-in Test Sayacı:** `ServiceJob.StartedAt` ve `ActualDuration` kolonları zaten DB'de var ama RepairList'te kullanılmıyor! Mevcut `Beklet / Raf` şeridine **"Tezgâha Al / Duraklat"** (otomatik `ActualDuration` dakika biriktirme) ve `Testing` durumunda **"Burn-in Başlat (4s / 12s / 24s)"** (`BurnInTargetEndUtc`) + süre dolunca listede/detayda uyarı rozeti eklenir.
4. **Barkod/QR Okut-Aç & Tamamlanmış İşte Güvenli Parça İade/Telafi:**
   - Arama kutusunda `Enter` tuşu (`KeyBinding Key="Return"`): barkod okuyucu fiş no (`#00124`, `124`) veya seri no gönderdiğinde doğrudan DB'den eşleşen kaydı bulup **<1 sn** içinde seçip açar.
   - `CanModifyParts` şu an `Status == Completed || IsStockDeducted` ise tüm parça düzenlemesini kilitliyor (`RepairListViewModel.cs:248-252`). Stok düşülmüş/tamamlanmış işlerde **"Parça İade / Telafi"** satır içi aksiyonu (`IServiceJobCommandService.ReturnOrAdjustJobPartAsync` — stok iadesi + ters finansal hareket + zorunlu gerekçe + `ServiceJobHistory` denetim izi) eklenir.

---

## Bölüm 3: Hazır Cerrahi Uygulama Paketleri

```yaml
PAKET_R1:
  ad: "Kırık Onarımı + DMS Tam Birleşimi + Kontrast/Yoğunluk Temizliği"
  yeni_ozellik: false
  ddl_gerekli: false
  hedefler:
    - id: R1-01
      baslik: "Kanıt Kasası <-> CustomerDocuments (DMS) Tam Senkronizasyonu"
      dosyalar:
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB1.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB2.cs
      degisiklik:
        - "UploadEvidenceFilesInternalAsync ve PasteClipboardEvidenceAsync sonrasında ICustomerDocumentService.UploadBytesAsync ile CustomerDocuments kaydı oluştur (SourceModule='RepairList', SourceEntityType='ServiceJob', SourceEntityId=jobId, SHA-256 duplike güvenli)."
        - "LoadCustomerDmsSummaryAsync içinde CustomerArchivedDocsCount değerini ctx.CustomerDocuments.CountAsync(d => d.CustomerId == customerId && !d.IsDeleted) üzerinden oku (ServiceJobEvidence fallback yalnızca DMS'te olmayan eski kayıtlar için)."
        - "DeleteEvidenceAsync sonrası varsa eşleşen CustomerDocument kaydını da soft-delete et; işlem öncesi SelectedJob?.Id == jobId seçim koruması ekle."
    - id: R1-02
      baslik: "CanExecute, Çift Tıklama Koruması & Ölü Kod Temizliği"
      dosyalar:
        - KamatekCRM/ViewModels/RepairListViewModel.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB1.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB2.cs
      degisiklik:
        - "AddPhotoAsync, DeleteEvidenceAsync, ForceStartRepairAsync, SwitchToWaitingForPartsAsync komutlarına CanExecute = nameof(CanRunStatusAction) + _isEvidenceBusy kilidi ekle."
        - "PasteClipboardEvidenceAsync içine _isEvidenceBusy kilidi ekle (hızlı Ctrl+V yarışını kes)."
        - "DeleteEvidenceAsync öncesi IWpfDialogService onay sorusu ekle."
        - "Bağlı olmayan ölü PrintTicketCommand metodunu kaldır."
    - id: R1-03
      baslik: "3-Tema 4.5:1 Kontrast & ToggleButton Tema Uyumu"
      dosyalar:
        - KamatekCRM/Themes/Theme.MidnightDark.xaml
        - KamatekCRM/Themes/Theme.Glassmorphism.xaml
        - KamatekCRM/Views/RepairListView.xaml
      degisiklik:
        - "MidnightDark ve Glassmorphism temalarında DsFilterActiveSuccessBgBrush rengini #16A34A -> #15803D (4.58:1 kontrast) olarak güncelle."
        - "RepairListView.xaml:255-262 Triyaj ve Aranacak ToggleButton kontrollerine tema uyumlu stil (DynamicResource arka plan/kenarlık/seçili durum) uygula."
    - id: R1-04
      baslik: "1366x768 @ 125% DPI Dikey Yoğunluk & Sadeleştirme"
      dosyalar:
        - KamatekCRM/Views/RepairListView.xaml
        - KamatekCRM/ViewModels/RepairListViewModel.cs
      degisiklik:
        - "Sol panelde Tarih/Sıralama/Raf/Teknisyen alanlarını açılır 'Filtreler ▾' şeridine (IsAdvancedFiltersOpen, varsayılan false) al -> sol listede +100 DIP alan."
        - "Üst KPI kartları yüksekliğini kompakt tek satıra indir (+34 DIP)."
        - "Sağ panelde 6 satırlık Müşteri Profil detaylarını tek satır özet + açılır şeride al; Durum Değiştir kartını fold üstüne taşı."
  dogrulama:
    - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1 -> exit 0, CRIT=0, G04=0"
```

```yaml
PAKET_R2:
  ad: "Atölye V2 (Satır İçi Düzenleme, Fiyat Onay İz Kaydı, Tezgâh/Burn-in Sayacı, Barkod Okut-Aç & Parça İade)"
  yeni_modal_showdialog: 0
  ddl_gerekli: true
  idempotent_ddl: |
    ALTER TABLE "ServiceJobs"
      ADD COLUMN IF NOT EXISTS "DiagnosisSummary" VARCHAR(1000) NULL,
      ADD COLUMN IF NOT EXISTS "QuotedPrice" NUMERIC(18,2) NULL,
      ADD COLUMN IF NOT EXISTS "QuoteApprovedAtUtc" TIMESTAMPTZ NULL,
      ADD COLUMN IF NOT EXISTS "QuoteApprovedAmount" NUMERIC(18,2) NULL,
      ADD COLUMN IF NOT EXISTS "QuoteApprovalChannel" VARCHAR(40) NULL,
      ADD COLUMN IF NOT EXISTS "BurnInStartedAtUtc" TIMESTAMPTZ NULL,
      ADD COLUMN IF NOT EXISTS "BurnInTargetEndUtc" TIMESTAMPTZ NULL;
  hedefler:
    - id: R2-01
      baslik: "Satır İçi Düzenleme (In-Place Edit + IsDirty)"
      dosyalar:
        - KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs
        - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB2.cs
        - KamatekCRM/Views/RepairListView.xaml
        - KamatekCrm.Tests (mock/stub güncellemesi)
      degisiklik:
        - "IServiceJobCommandService.UpdateRepairDetailsAsync(jobId, brand, model, serial, description, laborCost, discountAmount, accessories, actor) ekle (tüm implementasyon & test mockları eşzamanlı)."
        - "Detay başlığında satır içi Düzenle/Kaydet/Vazgeç modu + HasUnsavedJobEdits (IsDirty) koruması (kayıt değişiminde uyarı)."
    - id: R2-02
      baslik: "2 Aşamalı Arıza Tespiti -> Müşteri Fiyat Onayı İz Kaydı"
      dosyalar:
        - KamatekCrm.Shared/Models/ServiceJob.cs
        - KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs
        - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB2.cs
        - KamatekCRM/Views/RepairListView.xaml
      degisiklik:
        - "Teşhis özeti + Tahmini Teklif Tutarı kaydı; tek tık operatör onaylı WhatsApp teklif taslağı; 'Müşteri Onayını Kaydet' ile tarih/saat/tutar/kanal (WhatsApp/Telefon/Yüz Yüze) iz kaydı."
        - "Onaysız InRepair geçişinde satır içi onay uyarısı (override gerekçesiyle geçilebilir)."
    - id: R2-03
      baslik: "Tezgâh Süre & Burn-in Test Sayacı"
      dosyalar:
        - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        - KamatekCRM/ViewModels/RepairListViewModel.PhaseB1.cs
        - KamatekCRM/Views/RepairListView.xaml
      degisiklik:
        - "Mevcut 'Beklet / Raf' şeridine 'Tezgâha Al / Duraklat' aksiyonu ekle (StartedAt + ActualDuration dakika otomatik birikim)."
        - "Testing durumunda 'Burn-in Başlat (4s/12s/24s)' aksiyonu; hedef süre dolduğunda liste satırında ve detayda 'Test Süresi Doldu' rozeti."
    - id: R2-04
      baslik: "Barkod/QR Okut-Aç (Enter) & Tamamlanmış İşte Güvenli Parça İade/Telafi"
      dosyalar:
        - KamatekCrm.Application/Interfaces/IServiceJobCommandService.cs
        - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
        - KamatekCRM/ViewModels/RepairListViewModel.cs
        - KamatekCRM/Views/RepairListView.xaml
      degisiklik:
        - "Arama kutusunda Return KeyBinding -> ExactCodeOrSerialJumpAsync: fiş no / seri no tam eşleşmesinde 1 sn'de kaydı seçip aç."
        - "Stok düşülmüş/tamamlanmış işte satır içi 'Parça İade/Telafi' (zorunlu gerekçe + stok iadesi + ServiceJobHistory izi) ekle."
  dogrulama:
    - "Tüm yeni tema anahtarları 3 tema dosyasına eşzamanlı eklenir (G04=0)."
    - "powershell -NoProfile -ExecutionPolicy Bypass -File scripts/kamatek-guard.ps1 -> exit 0, CRIT=0"
```
