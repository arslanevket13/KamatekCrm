# PAKET_A1 — Dosya-Dosya Uygulama İş Planı

| Alan | Değer |
|---|---|
| Kaynak | `docs/audits/slice-customers-dms.md` (Bölüm 5, `PAKET_A1`) |
| Kapsam | A1-01 … A1-06 — yazma yolunun tekilleştirilmesi; **sıfır yeni özellik** |
| Mod | Plan / read-only analiz. Bu dosya dışında hiçbir dosya değiştirilmedi |
| Tarih | 06.12.2026 |
| Hedef | `net9.0-windows`, WPF, EF Core 9 + Npgsql 9 |

> **Kanıt etiketi:** Satır numaraları plan yazılırken yeniden doğrulandı — `CAVM:474/498/499/545`, `CDVM:133/138/1326/1509/1554`, `CVM:602/711/873`, `DBX:178-190/250`.
> `dotnet build/test/run` proje kuralı gereği yasaktır; derleme ve çalışma zamanı kanıtı yalnız Visual Studio'da üretilir.

---

## Planın iki kritik ön kabulü

1. **`xmin` zaten global concurrency token'ıdır** (`AppDbContext.cs:178-190`, yalnız Npgsql). A1-02 için `BaseEntity`'ye `RowVersion` eklemek **gereksiz ve risklidir** (tüm tablolara kolon → migration). Mevcut `xmin` kullanılmalı; rapordaki bu kalem uygulanmamalıdır.
2. **`CustomerCode` indeksi unique değildir** (`AppDbContext.cs:250`). A1-01'in "eşzamanlı iki kayıt aynı kodu üretmez" kabul kriteri yalnız uygulama kontrolüyle garanti edilemez; atomik üretici **+ filtrelenmiş unique index** gerekir.

---

## A1-01 — Yeni müşteri yazımını uygulama servisine indir

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCRM/ViewModels/CustomerAddViewModel.cs` | ctor 392-395; `SaveAsync` 415-511 (`context.Customers.Add` 498, `SaveChangesAsync` 499); `GenerateCustomerCode` 545-551 |
| `KamatekCrm.Application/Services/CustomerAppService.cs` | `CreateAsync`: kod üretimi + transaction + `CustomerActivity(Created)` |
| `KamatekCrm.Application/Interfaces/ICustomerAppService.cs` | İmza sabit; kod üretimi içeri taşınır |
| **yeni** `KamatekCrm.Application/Interfaces/ICustomerCodeGenerator.cs` | `Task<string> NextAsync(ct)` |
| **yeni** `KamatekCrm.Infrastructure/Services/CustomerCodeGenerator.cs` | PostgreSQL `nextval`; diğer sağlayıcılarda max+1 |
| `KamatekCrm.Infrastructure/DependencyInjection.cs` | `ICustomerCodeGenerator` kaydı |
| `KamatekCrm.Infrastructure/Services/DatabaseInitializationService.cs` | `CREATE SEQUENCE IF NOT EXISTS` + mevcut koddan `setval` (idempotent) |
| `KamatekCrm.Infrastructure/Data/AppDbContext.cs` | `:250` → filtrelenmiş unique index |

### Değişiklik özeti
`CustomerAddViewModel` artık `AppDbContext` ile yazmaz; DTO üretip `ICustomerAppService.CreateAsync` çağırır. Kod üretimi `count+1` yerine sequence'dan atomik alınır. Müşteri + `CustomerActivity(Created)` tek transaction'da yazılır.

### Risk
- **Yüksek / veri:** index unique değilken iki eşzamanlı kayıt aynı kodu alabilir. Önce mükerrer kod taraması, sonra `CREATE UNIQUE INDEX … WHERE "IsDeleted" = false`. Mevcut veride çakışma varsa index oluşmaz.
- **Orta / DI:** ctor imzası değişir. `WorkspaceTabLauncher.cs:160` DI ile çözüyor (sorun yok); `CustomerAddWindow.xaml.cs` elle `GetRequiredService<CustomerAddViewModel>` çağırıyor → A1-06 ile birlikte ele alınmalı.
- **Orta / transaction:** `ExecuteInTransactionAsync` change tracker'ı temizler; `CustomerActivity.CustomerId` için ilk `SaveChanges` şarttır (iki save, tek transaction).
- **Düşük / yan etki:** timeline'a yeni "Created" kayıtları düşer.

### Doğrulama
- Statik: `CustomerAddViewModel` içinde `GenerateCustomerCode`, `context.Customers.Add`, `SaveChangesAsync` → **0**.
- `scripts/kamatek-guard.ps1` → **CRIT=0, exit 0**.
- VS Rebuild → 0 error; F5.
- SQL: `SELECT "CustomerCode" FROM "Customers" GROUP BY 1 HAVING count(*) > 1;` → 0 satır.
- Yarış testi: iki istemci aynı saniyede kayıt → kodlar `MŞ-2026-0001` / `MŞ-2026-0002`.
- `RequestClose(true)` → `WorkstationDataChangedEvent("Customer")` yayınlanır, liste tazelenir.
- `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` boş.

---

## A1-02 — Detay kaydını servise bağla + iyimser eşzamanlılık

### Dosyalar

| Dosya | Dokunulacak yer |
|---|---|
| `KamatekCRM/ViewModels/CustomerDetailViewModel.cs` | `SaveCustomerAsync` 1326-1417 (`SaveChanges` 1394); yükleme bloğu 600-690 (token okuma); ctor 96-125 |
| `KamatekCrm.Application/DTOs/Customers/CustomerCreateUpdateDto.cs` | `uint ExpectedRowVersion` |
| `KamatekCrm.Application/Services/CustomerAppService.cs` | `UpdateAsync`: token set → `TrySaveChangesAsync` → çakışma mesajı |
| `KamatekCrm.Shared/Repositories/IUnitOfWork.cs` + `KamatekCrm.Infrastructure/Repositories/UnitOfWork.cs` | `SetOriginalConcurrencyToken`, `TrySaveChangesAsync` (EF tipi sızdırmadan) |
| `KamatekCrm.Shared/Models/Common/BaseEntity.cs` | **değişmez** — `xmin` yeterli |

### Değişiklik özeti
`SaveCustomerAsync` doğrudan `FindAsync` + alan atama + `SaveChanges` yapmaz; `UpdateAsync` çağırır. Form açılışında okunan `xmin` DTO ile taşınır; çakışmada kullanıcıya "başka kullanıcı değiştirdi" gösterilir. Segment/etiket/doğum tarihi artık kalıcıdır.

### Risk
- **Yüksek / yanlış pozitif:** token kayıttan sonra tazelenmezse ikinci kayıt her zaman çakışma hatası verir. Kaydet sonrası yenileme zorunlu.
- **Yüksek / test:** `EF.Property<uint>("xmin")` SQLite'ta yok → sağlayıcı guard'ı veya `try/catch` + 0.
- **Orta / kapsam:** Segment/Tags/BirthDate DTO'da taşınmazsa sessizce kaybolur (`ApplyToEntity` bu alanları kapsıyor).
- **Orta / UX:** çakışmada form verisi korunmalı; kullanıcı alanları yeniden yazmamalı.

### Doğrulama
- Statik: `SaveCustomerAsync` içinde `SaveChangesAsync` → 0. CDVM'de kalan 999 / 1297 / 1489 / 1535 / 1568 (tahsilat, not, etiket, segment) **A1 kapsamı dışı**; sayı değişmemeli.
- İki pencere testi: aynı müşteri iki detay sekmesinde; A kaydeder, B kaydeder → B uyarı alır; B yeniler + kaydeder → başarılı.
- Kalıcılık: segment / etiket / doğum tarihi değiştir → sekmeyi kapat-aç → değerler duruyor.
- `kamatek-guard` CRIT=0 + VS Rebuild.

---

## A1-03 — Mükerrer kalkanını tek kurala indir

### Dosyalar
- `KamatekCrm.Application/Interfaces/ICustomerAppService.cs` + `KamatekCrm.Application/Services/CustomerAppService.cs` → `FindDuplicateAsync(excludeId, phone, tc, tax)`
- `KamatekCRM/ViewModels/CustomerAddViewModel.cs` 445-473 (kopya blok kalkar)
- `KamatekCRM/ViewModels/CustomerDetailViewModel.cs` 1345-1370 (kopya blok kalkar)
- `KamatekCrm.Shared/Helpers/CustomerValidationHelper.cs` → yalnız normalizasyon/doğrulama kalır (DB erişimi girmez)

### Değişiklik özeti
Telefon (son 10 hane), TC, VKN, e-posta kuralları tek metotta toplanır; iki VM de aynı sonucu kullanır.

### Risk
- **Orta / davranış:** iki kopya birebir aynı değil (`Id != 0` vs `Id != _customerId`). Yanlış birleştirme mükerrer kayda **izin verir** — en tehlikeli regresyon.
- **Orta / sağlayıcı:** rapordaki `pg_trgm similarity > 0.55` isim benzerliği SQLite testlerinde çalışmaz; ayrı adıma ayrılmalı, A1'e sokulmamalı.
- **Düşük:** "Mevcut kaydı kullan" akışı `ExistingCustomer` üzerinden yürür; dönüş tipi değişirse kapanış davranışı bozulur.

### Doğrulama
- Senaryo matrisi (elle): `0532…`, `532…`, `+90 532…`, boşluklu; TC; VKN; kurumsal VKN → her biri mükerrer uyarısı vermeli.
- Ters test: farklı müşteri, aynı il/ilçe → uyarı **çıkmamalı**.
- Statik: `Replace(" ", "")` normalizasyon zinciri tek dosyada (CAS) kalmalı.
- `kamatek-guard` CRIT=0.

---

## A1-04 — A→B seçim yarışını kapat

### Dosyalar
- `KamatekCRM/ViewModels/CustomerDetailViewModel.cs`: `InitializeAsync` (~168-180), `LoadCustomerDataAsync` (~595-720), `Dispatcher.InvokeAsync` (~696)

### Değişiklik özeti
`InitializeAsync`/yükleme başında nesil sayacı (`Interlocked`) tutulur; her `await` sonrası ve Dispatcher bloğu içinde nesil kontrol edilir; eski yanıt UI'yı yazmaz.

### Risk
- **Orta:** nesil sayacı yanlış yerde artarsa ilk yükleme de düşer → detay boş açılır.
- **Orta:** kontrol yalnız `await` sonrası yapılırsa Dispatcher kuyruğundaki eski blok UI'yı ezmeye devam eder; kontrol **hem** await sonrası **hem** dispatcher içinde olmalı.
- **Düşük:** sayaç UI dışı thread'den artırılırsa `Interlocked`/`Volatile` gerekir.

### Doğrulama
- Hızlı A→B: listede iki müşteriye art arda çift tık (10 tekrar) → detay her zaman son seçilen; eski ad/telefon görünmüyor.
- Gecikme simülasyonu ile aynı senaryo → B detayı korunuyor.
- `kamatek-guard` + VS Rebuild.

---

## A1-05 — Müşteri canlı senkronizasyonu

### Dosyalar
- `KamatekCRM/ViewModels/CustomersViewModel.cs` ctor 423-457 (abonelik yok — eklenecek)
- `KamatekCRM/ViewModels/CustomerDetailViewModel.cs` 133 (abonelik var), 138 (`Scope is "ServiceJob" or "CustomerLedger"` → genişletilecek)
- `KamatekCRM/Services/WorkspaceTabLauncher.cs:174` (`"Customer"` publish kaynağı)
- `KamatekCRM/Services/EventAggregator.cs:277-290` (olay sözleşmesi)

### Değişiklik özeti
`CustomersViewModel` `WorkstationDataChangedEvent` abonesi olur (`Customer`, `Interaction`); CDVM'nin kapsam listesine `Customer`, `Quote`, `Handover` eklenir; sekme kapanışında abonelik bırakılır.

### Risk
- **Yüksek / döngü:** CDVM kaydettikten sonra `"Customer"` publish eder → kendi handler'ı reload eder → form alanları sıfırlanır (`IsDirty`/`ConfirmClose` yok). Publish sonrası reload atlanmalı veya snapshot güncellemesiyle sınırlanmalı.
- **Orta / sızıntı:** CVM transient ve `IDisposable` değil; her yeni örnek abone olursa ölü handler birikir (EventAggregator zayıf referans kullanmıyorsa).
- **Orta / yük:** her olayda `RefreshDataAsync` üç sorgu çalıştırır → olay fırtınasında 500k'da maliyet; debounce/coalesce gerekir.

### Doğrulama
- İletişim modülünde müşteri telefonu güncelle → açık müşteri listesi ve detay sekmesi tazelenir.
- Sekme kapat → yeniden aç → abonelik sayısı artmıyor (debug log / `EventAggregator` sayacı).
- `kamatek-guard` + VS Rebuild; `wpf-binding-errors.log` boş.

---

## A1-06 — Ölü kodu ve yetim kopyayı kaldır

### Dosyalar ve kararlar

| Dosya / satır | Karar |
|---|---|
| `KamatekCRM/Views/CustomerAddWindow.xaml` (265 satır) + `.xaml.cs` | **sil** — canlı `new CustomerAddWindow` yok (grep: yalnız `QuickCustomerAddWindow` çağrıları var) |
| `CustomersViewModel.cs` `SaveCustomer` 602-657, `CanSaveCustomer` ~594 | **sil** — `CustomersView.xaml` içinde `SaveCustomerCommand` bağlantısı yok |
| `CustomersViewModel.cs` `ClearForm` 711-735 | **koru** — `DeleteCustomer` (~686) kullanıyor |
| `CustomerDetailViewModel.cs` `SaveTags` 1509-1552, `SaveSegment` 1554-1585 | **silme; UI'ya bağla** (P1) — rapor "bağla veya sil" diyor, bağlamak ürün değeri üretir |
| `CustomersViewModel.cs` `MergeWithTargetCustomerAsync` 873 | bağla (O4 radarlı birleştirme) veya A1'de bırak |

### Risk
- **Yüksek / kayıp:** `SaveTags` / `SaveSegment` silinirse etiket/segment düzenleme özelliği sıfırdan yazılır; bağlamak tercih edilmeli.
- **Orta:** `CustomerAddWindow.xaml.cs` içinde service-locator (`GetRequiredService`) var; VM ctor imzası A1-01'de değişirse dosya silinmeden derleme kırılır → **sıra: önce A1-01, sonra A1-06**.
- **Düşük:** `.csproj` SDK glob kullanıyor (açık `Page Include` yok) → dosya silmek ek düzenleme gerektirmez.

### Doğrulama
- `grep -rn "CustomerAddWindow" --include=*.cs --include=*.xaml` → 0 sonuç.
- `kamatek-guard` G11 (kırık komut) ve G12 (eşleşmeyen DataContext) sayıları **artmamalı** (bugün 0 / 53).
- VS Rebuild 0 uyarı; F5 → "Yeni Müşteri Ekle" sekmesi uçtan uca çalışır.

---

## Sıra, bağımlılık ve biter tanımı

| Sıra | Adım | Ön koşul | Neden bu sıra |
|---|---|---|---|
| 1 | A1-01 | mükerrer kod taraması | Tek yazma yolu + atomik kod; diğer adımların zemini |
| 2 | A1-02 | A1-01'in `IUnitOfWork` genişletmesi | Aynı UoW API'si iki yerde kullanılıyor |
| 3 | A1-03 | A1-01/02 servis metotları | Kural tek yerde toplanınca iki VM sadeleşir |
| 4 | A1-04 | — | Bağımsız; küçük ve izole |
| 5 | A1-05 | A1-01/02 publish noktaları | Döngü riski ancak servis kaydı oturunca ölçülür |
| 6 | A1-06 | A1-01 | VM ctor imzası değişmeden dosya silinemez |

**Bir adım "bitti" sayılır, eğer:**

1. `scripts/kamatek-guard.ps1` → CRIT=0 ve exit 0,
2. Visual Studio Rebuild → 0 error / 0 warning,
3. ilgili F5 senaryosu geçti,
4. `%LocalAppData%\KamatekCrm\logs\wpf-binding-errors.log` boş,
5. adımın kabul kriterleri tek tek işaretlendi.

**Doğrulama sınırı:** Proje kuralı `dotnet build/test/run` yasakladığı için derleme ve çalışma zamanı kanıtı yalnız Visual Studio'da üretilebilir. Ajan tarafından üretilebilecek kanıt: statik grep sayaçları, `kamatek-guard` çıktısı ve SQL doğrulamaları. Plandaki "VS Rebuild" ve "F5 senaryosu" satırları operatör oturumunda çalıştırılacak kapılardır.
