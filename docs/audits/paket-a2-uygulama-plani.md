# PAKET_A2 — Dosya-Dosya Uygulama İş Planı

| Alan | Değer |
|---|---|
| Kaynak | `docs/audits/slice-customers-dms.md` (Bölüm 5, `PAKET_A2`) |
| Kapsam | A2-01 … A2-07 — 500k ölçek, arama doğruluğu, kontrast ve klavye; **sıfır yeni özellik** |
| Mod | Plan / read-only analiz. Bu dosya dışında hiçbir dosya değiştirilmedi |
| Tarih | 06.12.2026 |
| Hedef | `net9.0-windows`, WPF, EF Core 9 + Npgsql 9 |

> **Kanıt etiketi:** Satır numaraları plan yazılırken yeniden doğrulandı — `CRS:25-112/117-190`, `ICRS:1-26`, `CVM:81-97/585-591`, `DBX:242-252`, `GLASS:151-160/297`, `CDV:33/50/97/222/226/294/422/620`, `CV:301/315-322`, `MCV:12-27`.
> `dotnet build/test/run` proje kuralı gereği yasaktır; derleme ve çalışma zamanı kanıtı yalnız Visual Studio'da üretilir.

---

## Planın üç kritik ön kabulü

1. **Keyset sayfalama zaten yazılmıştır.** `CustomerReadService.GetKeysetPageAsync` (`CustomerReadService.cs:117-190`) ve `KeysetPaginationExtensions.ToKeysetPageByDateAndIdAsync` mevcut; eksik olan yalnız `ICustomerReadService` sözleşmesindeki imza (`ICustomerReadService.cs` yalnız `GetPagedAsync` içeriyor) ve `CustomersViewModel.RefreshDataAsync` (`:585`, çağrı `:591`) hâlâ `GetPagedAsync` kullanmasıdır. A2-01 "yeni metot yaz" değil, **var olanı sözleşmeye al ve UI'ya bağla** işidir.
2. **Kontrast hedefi üç temada birden kırık değildir.** `TextOnStatusBrush × Status*Bg` kompozit ölçümü: PremiumLight **16,26 / 16,03:1**, Midnight **13,61 / 13,67:1**, Glassmorphism **1,26–1,67:1**. Yalnız Glassmorphism 4,5:1 eşiğinin altındadır; diğer iki tema değiştirilmemelidir (gereksiz regresyon).
3. **Mevcut sıralama iki yolda farklıdır.** `GetPagedAsync` `OrderByDescending(c => c.Id)` (`:79`), keyset yolu `CreatedDate DESC, Id DESC` kullanır. İlk sayfa `GetPagedAsync`, sonrası keyset olursa 1→2 geçişinde **kayıt tekrarı veya atlaması** oluşur. A2-01'de tek sıralama sözleşmesi (`CreatedDate DESC, Id DESC`) zorunludur.

---

## A2-01 — Keyset sayfalamayı sözleşmeye al ve UI'ya bağla

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCrm.Application/Interfaces/ICustomerReadService.cs` | `GetPagedAsync` yanına `GetKeysetPageAsync` imzası; sonuç kaydına `FilteredCount` + tip sayıları |
| `KamatekCrm.Infrastructure/Services/CustomerReadService.cs` | `GetPagedAsync` 25-112 (sıralama `:79`), `GetKeysetPageAsync` 117-190 |
| `KamatekCRM/ViewModels/CustomersViewModel.cs` | `RefreshDataAsync` :585; `SearchText` 81-97; `SelectedTypeFilter` 99-108 |
| `KamatekCRM/ViewModels/Common/PaginationViewModel.cs` | `CurrentPage` setter (çift tetikleme), `ResetPageWithoutRefresh`, `TotalPages` |
| `KamatekCrm.Infrastructure/Data/AppDbContext.cs` | `Customer` yapılandırması 242-252 (yalnız tek kolon indeksleri var) |
| `KamatekCrm.Infrastructure/Migrations/` | Yeni migration: bileşik indeksler |

### Değişiklik özeti
`GetKeysetPageAsync` sözleşmeye eklenir; sonuç kaydı ilk sayfada KPI/sayaçları da taşıyacak şekilde genişletilir (aksi hâlde her sayfa geçişinde ikinci bir `GetPagedAsync` çağrısı gerekir). `CustomersViewModel` imleç (`afterCursor`) tutar; arama, tip filtresi ve sayfa boyu değişiminde imleci sıfırlar. `GetPagedAsync` sıralaması keyset ile aynı anahtara çekilir. DBX'e `(Type, Id DESC)`, `(Segment, Id DESC)`, `(CreatedDate DESC, Id DESC)` bileşik indeksleri eklenir.

### Risk
- **Yüksek / veri tekrarı:** iki yolun sıralaması farklıyken sayfa 1→2 geçişi aynı kaydı iki kez gösterebilir veya bir kaydı atlar. Tek sıralama anahtarı + entegrasyon testi zorunlu.
- **Yüksek / migration:** 500k satırlık tabloda üç indeks kilit ve disk maliyeti üretir; EF migration `CREATE INDEX CONCURRENTLY` üretmez. Bakım penceresi veya `CONCURRENTLY` için elle SQL gerekir.
- **Orta / imleç:** `CreatedDate` yerel/`Unspecified` saat ise imleç serileştirmede saat dilimi kayması sayfa atlatır. `DateTimeKind` sözleşmesi sabitlenmeli.
- **Orta / sayaç:** keyset sonucu sayaç taşımazsa KPI'lar ilk sayfada kalır veya her geçişte fazladan `COUNT` çalışır.
- **Düşük / UX:** sayfa boyu değişince imleç sıfırlanmazsa liste baştan başlamaz.

### Doğrulama
- Statik: `ICustomerReadService` içinde `GetKeysetPageAsync` **1** imza; `CustomersViewModel` içinde `GetPagedAsync` yalnız ilk sayfa/reset yolunda.
- 501. kayda erişim: 25 sayfa × 20 kayıt ilerle; 1–25 sayfa birleşimi = DB'deki benzersiz kayıt kümesi (tekrar/atlama 0).
- `EXPLAIN (ANALYZE, BUFFERS)`: derin sayfada `Sort` + büyük `Offset` yok; `Index Scan`/`Index Only Scan`.
- Sayaç: `TotalCount` = `SELECT count(*) FROM "Customers" WHERE "IsDeleted" = false`.
- `scripts/kamatek-guard.ps1` → CRIT=0, exit 0; VS Rebuild 0 error.

---

## A2-02 — Türkçe katlamalı birleşik arama

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCrm.Shared/Helpers/CustomerValidationHelper.cs` | Yeni `FoldForSearch(string?)`; mevcut `NormalizePhoneNumber` 18-52 |
| `KamatekCrm.Shared/Models/Customer.cs` | `SearchText`, `PhoneDigits` kolonları |
| `KamatekCrm.Infrastructure/Data/AppDbContext.cs` | Kolon eşlemesi + `pg_trgm` GIN indeksi; yazma kancası (`SaveChanges` override veya interceptor) |
| `KamatekCrm.Infrastructure/Services/CustomerReadService.cs` | `GetPagedAsync` 25-112 ve `GetKeysetPageAsync` 117-190 arama blokları |
| `KamatekCrm.Infrastructure/Services/DatabaseInitializationService.cs` | `CREATE EXTENSION IF NOT EXISTS pg_trgm` (idempotent) |
| `KamatekCrm.Infrastructure/Migrations/` | Kolon + GIN indeksi + geri doldurma |

### Değişiklik özeti
Yazma anında `FullName + CompanyName + PhoneDigits + City + District + Neighborhood + Street + etiketler` tek `SearchText` kolonuna Türkçe katlamayla yazılır; `PhoneDigits` yalnız rakam tutar. İki sorgu da `SearchText ILIKE '%' || fold(term) || '%'` ve `PhoneDigits.Contains(digits)` koşuluna iner. `pg_trgm` GIN indeksi eklenir. Mevcut `GetKeysetPageAsync` araması 4 alan (ad, telefon, şirket, kod) iken `GetPagedAsync` 6+ alan arıyor; iki yol tek kolona bağlanarak eşitlenir.

### Risk
- **Yüksek / bağımlılık:** Katlama yazma anında hesaplanırsa **tek yazma yolu** gerekir. A1-01/A1-02 uygulanmadan doğrudan `AppDbContext` yazan yollar `SearchText`'i güncellemez → eski veri gibi aranır. A1 öncesi uygulanacaksa `SaveChanges` override/interceptor zorunlu.
- **Yüksek / Türkçe:** `ToLowerInvariant()` yanlıştır: `"I"`→`i` ama `"İ"`→`i̇` (birleşik nokta). `İ/I/ı→i, Ş/ş→s, Ğ/ğ→g, Ü/ü→u, Ö/ö→o, Ç/ç→c` açık eşleme ile yapılmalı; kültürden bağımsız olmalı.
- **Yüksek / yetki:** `CREATE EXTENSION pg_trgm` süper kullanıcı ister; kısıtlı sunucuda başarısız olur. Yedek plan: eklenti yoksa `%...%` araması indekssiz tarar (kabul edilebilir ama 500k'da yavaş) veya yalnız önek aramasına düşülür. Sessizce yutulmamalı, loglanmalı.
- **Orta / geri doldurma:** 500k satırın toplu güncellenmesi kilit/uzun transaction üretir; parçalı (batch) ve tekrar çalıştırılabilir olmalı.
- **Orta / etiket:** Etiket ayrı tabloda ise `SearchText`'e yazmak için join/aggregate gerekir; karmaşıklık artmasın diye etiketler yazma anında müşteri kaydına denormalize edilmeli.
- **Düşük / disk:** İki ek kolon + GIN indeksi 500k'da kayda değer yer kaplar.

### Doğrulama
- Arama çiftleri: `İSTANBUL`/`istanbul`, `IŞIK`/`ışık`, `ŞİŞLİ`/`sisli`, `GÜMÜŞ`/`gumus` → aynı sonuç kümesi.
- Kapsam: ilçe, sokak, etiket ve telefon (boşluklu/`+90`/10 hane) ile arama sonuç verir.
- `EXPLAIN`: `Bitmap Index Scan on ix_customers_searchtext_trgm`.
- Geri doldurma: `SELECT count(*) FROM "Customers" WHERE "SearchText" = '' OR "SearchText" IS NULL` → 0.
- Eşitlik: ASCII bir terimde eski sorgu ile yeni sorgu aynı ID kümesini döndürür.
- `kamatek-guard` CRIT=0; VS Rebuild.

---

## A2-03 — KPI semantiğini düzelt + boş sayfalama

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCrm.Infrastructure/Services/CustomerReadService.cs` | `GetPagedAsync` 25-112 (`typeCounts` arama filtresine bağlı; `allMatchesCount` `TotalCustomers` olarak dönüyor) |
| `KamatekCRM/ViewModels/CustomersViewModel.cs` | `RefreshDataAsync` :585 (çağrı :591, sayaç atamaları :601-605); `TotalCustomers` 110-114 |
| `KamatekCRM/Views/CustomersView.xaml` | KPI kartları 55-73; alt bilgi `:315`; sayfalayıcı 316-324 |

### Değişiklik özeti
`Toplam Müşteri` **filtresiz** toplam olur (ayrı `COUNT`, arama ve tip filtresinden bağımsız). `Filtreli` sayı arama + tip filtresi sonucudur. `Bireysel/Kurumsal/Perakende` sayıları arama filtresine bağlı kalır (rapordaki karar), tip filtresinden bağımsızdır. `TotalPages <= 1` iken sayfalayıcı gizlenir veya `1 / 0` yerine tek sayfa/0 gösterilir.

### Risk
- **Orta / performans:** Filtresiz `COUNT` her yenilemede ek sorgu demektir. 500k'da index-only count ucuzdur; yine de arama debounce'u (220 ms) korunmalı.
- **Orta / yanlış bağlama:** `CustomersView.xaml:315` alt bilgi `TotalCount` (filtreli), `:56` KPI `TotalCustomers` (filtresiz). İkisi karıştırılırsa "Toplam" etiketi yine yanlış sayı gösterir.
- **Orta / döngü:** `TotalCount` setter'ı `TotalPages`'i günceller; `TotalPages` değişimi komut `CanExecute` tetikler. Sayfalayıcıyı `TotalPages` görünürlüğüne bağlamak yeniden çizim döngüsü yaratmamalı.
- **Düşük / UX:** Toplam sayı arama sırasında sabit kalınca kullanıcı "arama çalışmadı" sanabilir; etiketler (`Toplam Müşteri` / `Bulunan`) net olmalı.

### Doğrulama
- Arama `Ali` → `Toplam Müşteri` değişmez, `Bulunan` düşer, tip kartları aramaya göre düşer.
- Tip filtresi `Kurumsal` → yalnız liste ve `Bulunan` değişir; `Toplam Müşteri` ve tip kartları sabit.
- Sonuçsuz arama → sayfalayıcı gizli veya `0`; `1 / 0` görünmüyor.
- SQL: KPI değeri = `SELECT count(*) FROM "Customers" WHERE "IsDeleted" = false`.
- `kamatek-guard` CRIT=0; VS Rebuild.

---

## A2-04 — Glassmorphism rozet kontrastı

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCRM/Resources/Themes/Theme.Glassmorphism.xaml` | `TextOnStatusBrush` **:297** (`#0B1220`); `Status*Bg` :151-160 (alfa 0.16) |
| `KamatekCRM/Resources/Themes/Theme.PremiumLight.xaml` | **değişmez** — 16,26/16,03:1 |
| `KamatekCRM/Resources/Themes/Theme.MidnightDark.xaml` | **değişmez** — 13,61/13,67:1 |

### Değişiklik özeti
Glassmorphism'de tek token değişir: `TextOnStatusBrush` `#0B1220` → `#F1F5F9`. Ölçülen sonuç 10,88–12,20:1 (kompozit zeminler `#131D36`, `#16223F`, `#091428`, alfa 0.16). `Status*Bg` pastel zeminleri koyulaştırmak gerekmez; maliyeti daha yüksek ve diğer token'lara yan etkisi daha geniştir.

### Risk
- **Orta / yan etki:** `TextOnStatusBrush` yalnız rozetlerde değil, uyarı metinlerinde de kullanılıyor (`CustomerDetailView.xaml:97` doğum günü uyarısı). Yeni değer açık zeminde okunmuyorsa o kullanım kırılır; kullanım yerleri tek tek sayılmalı.
- **Düşük / kapsam:** PremiumLight ve Midnight'a dokunmak ölçülen geçen değerleri bozabilir; rapordaki "üç tema" ifadesi hedef olarak doğru, **eylem** olarak yalnız Glass.
- **Ölçülmemiş iddia:** Rapordaki "PrimaryButton Midnight/Glass'ta koyu metin veya daha koyu zemin" maddesi bu planda **ölçülmedi**. Körlemesine değiştirilmemeli; ayrı ölçüm (buton zemini × metin) yapılmadan uygulanmamalı.
- **Düşük / tema mirası:** `TextOnStatusBrush` türetilen bir anahtarsa (DynamicResource zinciri) başka temalarda da ezilebilir; tanımın tek yerde olduğu doğrulanmalı.

### Doğrulama
- Hesaplama betiği: dört `Status*Bg` kompoziti × yeni `TextOnStatusBrush` → hepsi ≥ 4,5:1 (normal metin), ≥ 3,0:1 (büyük metin).
- F5 üç tema: başarı/uyarı/hata/bilgi rozetleri okunur; PremiumLight ve Midnight **değişmemiş** görünür.
- `grep -rn "TextOnStatusBrush" KamatekCRM` → tüm kullanım yerleri gözden geçirildi (rozet + uyarı metni).
- Ölçüm tablosu rapora eklenir; `kamatek-guard` CRIT=0.

---

## A2-05 — Ham emojiyi ikona çevir

### Dosyalar

| Dosya | Satır | İçerik |
|---|---|---|
| `KamatekCRM/Views/CustomerDetailView.xaml` | 33 | `← Geri` (ok glifi; emoji değil) |
| | 50 | `👤` avatar yer tutucusu (`FontSize=22`) |
| | 97 | `🎂 Doğum Günü Yaklaşıyor!` |
| | 222 / 226 | `⬇️ Tahsilat` / `⬆️ Borç` — **DataTrigger Setter içinde** |
| | 294 | `🛠️ Yeni Servis Kaydı Aç` |
| | 422 | `➕ Not Ekle` |
| | 620 | `💾 Değişiklikleri Kaydet` |

### Değişiklik özeti
Buton içeriklerindeki emoji `ui:SymbolIcon` + metin desenine çevrilir (`AddProductView.xaml:126/163/178/189` referans). Avatar için `Border` içine `SymbolIcon Person24`. Uyarı satırındaki `🎂` yerine `SymbolIcon` veya `Path`. **222/226 bir `Setter` içinde olduğu için `SymbolIcon` konamaz**; `Path` geometrisi veya `Segoe MDL2 Assets` glifi kullanılır. Satır 33'teki `←` işlevsel bir oktur, emoji sayılmaz; istenirse `SymbolIcon ArrowLeft24` ile değiştirilir.

### Risk
- **Orta / XAML:** `Button.Content` içine `SymbolIcon` koymak metin hizasını ve dolguyu bozar; doğru desen `Icon` özelliği + `Content` metnidir. Emoji `FontSize`'ı (22) ikona taşınırsa avatar ölçüsü kayar.
- **Orta / DataTrigger:** `Setter Property="Text"` yalnız string alır; ikon için `Setter Property="Content"` + `DataTemplate` veya `TextBlock.FontFamily` glifi gerekir. Yanlış seçim 222/226 satırlarını boş bırakır.
- **Düşük / ikon adı:** Fluent ikon adları sürüme bağlı; `BirthdayCake24` garanti değil. Var olan kümeden seçilmeli, olmayan ad derleme/runtime hatası verir.
- **Düşük / erişilebilirlik:** İkon tek başına anlam taşımaz; `AutomationProperties.Name` buton metninden geliyorsa korunmalı.

### Doğrulama
- `grep -Pn "[\x{1F300}-\x{1FAFF}\x{2600}-\x{27BF}\x{2B00}-\x{2BFF}]" KamatekCRM/Views/CustomerDetailView.xaml` → 0 (ok glifi hariç tutulabilir).
- F5: avatar, doğum günü uyarısı, tahsilat/borç etiketleri, üç buton ikonlu ve hizalı.
- Ekran okuyucu (Narrator) butonları adlarıyla okur.
- `kamatek-guard` G12 (eşleşmeyen DataContext) sayısı artmaz; VS Rebuild.

---

## A2-06 — Klavye ve erişilebilirlik

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCRM/Views/CustomersView.xaml` | `UserControl.InputBindings` (yok — eklenecek); arama kutusu 86-90; sayfalayıcı 316-324 |
| `KamatekCRM/Views/MainContentView.xaml` | `Ctrl+K/B/D` 12-17; `Ctrl+F` yorumu 14-15; `SearchHost` 657-678 |
| `KamatekCRM/Views/MainContentView.xaml.cs` | `OnPreviewKeyDown` 21-27 — `Ctrl+F` global aramaya gidiyor |
| `KamatekCRM/Views/CustomerDetailView.xaml` | Tüm `TextBox`/`ComboBox`/`DataGrid`; kaydet butonu 620 |
| `KamatekCRM/Views/CustomerAddView.xaml` | Mevcut 9 `AutomationProperties.Name` referans deseni |

### Değişiklik özeti
`CustomersView`'a `Ctrl+N` (yeni müşteri), `Ctrl+F` (arama kutusuna odak), `Ctrl+R` (yenile), `Esc` (aramayı temizle) eklenir. `Ctrl+S` zaten `MainWindow` global kısayolu (`MainWindow.xaml.cs:112/238`) — CDV'de yeniden tanımlanmaz. CDV'deki tüm giriş kontrollerine `AutomationProperties.Name` eklenir (bugün **0**).

### Risk
- **Yüksek / çakışma:** `Ctrl+F` şu anda `MainContentView.OnPreviewKeyDown` içinde global arama kutusuna gidiyor. `CustomersView` içindeki `KeyBinding` window seviyesindeki `PreviewKeyDown` tarafından yenilir → CV'ye özel `Ctrl+F` **hiç çalışmayabilir**. Karar gerekli: global `Ctrl+F` korunur ve CV kendi aramasına odaklanmaz, ya da global kısayol `Ctrl+Shift+F`'ye taşınır (tüm modülleri etkiler).
- **Orta / Esc çakışması:** `Esc` hem aramayı temizler hem `InspectorDrawer`'ı kapatır (`CustomersView.xaml:329`). İki davranış aynı tuşta birleşirse kullanıcı aramayı temizlerken çekmeceyi de kapatır.
- **Orta / kapsam:** "CDV'de Esc için sekme kapanış onayı" kirli-durum takibi (`IsDirty`) gerektirir; CDV'de böyle bir altyapı yok. Onay eklemek **yeni davranış** olur; A2 kapsamında yalnız odak/iptal ile sınırlı tutulmalı, kirli-durum işi ayrı pakete bırakılmalı.
- **Düşük / `Ctrl+R`:** `RefreshDataAsync` zaten `PaginationViewModel` üzerinden çağrılıyor; komut yoksa `IRelayCommand` eklenmeli, doğrudan `KeyBinding` metot bağlayamaz.
- **Düşük / erişilebilirlik:** `AutomationProperties.Name` eklemek görsel değişiklik yapmaz; ancak DataGrid hücrelerine değil, denetimin kendisine eklenmeli.

### Doğrulama
- Yalnız klavye: `Ctrl+N` yeni müşteri sekmesi; `Ctrl+F` (kararlaştırılan davranış) odak; `Ctrl+R` liste tazelenir; `Esc` arama temizlenir.
- Global arama diğer modüllerde bozulmadı (`Ctrl+F` MainContentView senaryosu).
- `grep -c "AutomationProperties.Name" KamatekCRM/Views/CustomerDetailView.xaml` → **0'dan büyük**.
- `kamatek-guard` G11 (kırık komut) artmaz; VS Rebuild.

---

## A2-07 — 1366×768 ve tabular rakamlar

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCRM/Views/CustomersView.xaml` | Tutar kolonu **:301** (`DataGridTextColumn`) |
| `KamatekCRM/Views/CustomerDetailView.xaml` | Toplam harcama :115, işlem tutarı :395; sekme içerikleri (kaydırma) |

### Değişiklik özeti
Tutar kolonlarına `Typography.NumeralAlignment="Tabular"` eklenir. `DataGridTextColumn` doğrudan tipografi özelliği almadığı için `ElementStyle` içinde `TextBlock` setter'ı kullanılır. CDV'nin sekme içerikleri `ScrollViewer` içine alınır; 1366×768 + %125 DPI'da yatay taşma olmaz.

### Risk
- **Orta / sanallaştırma:** CDV sekme içeriğini `ScrollViewer`'a almak `DataGrid` sanallaştırmasını bozabilir (sınırsız yükseklik → tüm satırlar üretilir). `CanContentScroll` ve sabit yükseklik ile sınırlanmalı.
- **Orta / çift kaydırma:** İç `DataGrid` zaten kaydırılabilir; dış `ScrollViewer` fare tekerleğini yutarsa kullanıcı tabloyu kaydıramaz. Yalnız üst bilgi/form bölümü kaydırılmalı.
- **Düşük / kolon:** `ElementStyle` tanımlanmazsa `Typography` özelliği sessizce yok sayılır; hizalama değişmez.
- **Düşük / para biçimi:** `StringFormat=C2` kültüre bağlı; tabular hizalama yalnız rakam genişliğini eşitler, ondalık ayırıcı farkını çözmez.

### Doğrulama
- 1366×768, %125 DPI: CV'de yatay kaydırma yok; tutarlar sağa hizalı ve ondalıklar alt alta.
- CDV sekmeleri: dikey kaydırma çalışır, `DataGrid` kendi içinde kaydırılır, fare tekerleği yutar değil.
- F5 görsel; `kamatek-guard` CRIT=0; VS Rebuild.

---

## Sıra, bağımlılık ve biter tanımı

| Sıra | Adım | Ön koşul | Neden bu sıra |
|---|---|---|---|
| 1 | A2-03 | — | Şema gerektirmez; A2-01'in sonuç kaydındaki sayaç sözleşmesini belirler |
| 2 | A2-01 | A2-03 sayaç sözleşmesi | Keyset sonucu KPI'ları taşıyacak; tek sıralama anahtarı burada sabitlenir |
| 3 | A2-02 | A2-01 sorgu yolu + **A1-01/A1-02 veya SaveChanges kancası** | Katlama yazma anında; tek yazma yolu olmadan eski veri aranmaz |
| 4 | A2-04 | — | İzole tek token; en düşük risk, bağımsız |
| 5 | A2-05 | — | İzole XAML; kontrast değişikliğinden sonra görsel doğrulama daha anlamlı |
| 6 | A2-06 | A2-05 ikon/buton düzeni | Buton içerikleri değiştikten sonra kısayol ve odak testi |
| 7 | A2-07 | A2-06 yerleşim değişiklikleri | Son yerleşim ayarı; önceki adımların taşmasını da düzeltir |

**Bir adım "bitti" sayılır, eğer:**

1. `scripts/kamatek-guard.ps1` → CRIT=0 ve exit 0,
2. Visual Studio Rebuild → 0 error / 0 warning,
3. ilgili F5 senaryosu geçti,
4. `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` boş,
5. adımın kabul kriterleri tek tek işaretlendi.

**Doğrulama sınırı:** Proje kuralı `dotnet build/test/run` yasakladığı için derleme ve çalışma zamanı kanıtı yalnız Visual Studio'da üretilebilir. Ajan tarafından üretilebilecek kanıt: statik grep sayaçları, `kamatek-guard` çıktısı, `EXPLAIN`/`COUNT` SQL doğrulamaları ve kontrast hesapları. Plandaki "VS Rebuild", "F5 senaryosu" ve 1366×768 görsel kontrolü operatör oturumunda çalıştırılacak kapılardır.
