# Slice Denetim — Akıllı Cihaz Kabul (PART 2/2): 30 Saniyelik Çok Sektörlü Tamir Girişi

> **Kapsam:** Part 1'de denetlenen `FaultTicket` standalone kabul ekranının **gerçek saha** (TV / PCB / Kamera-NVR / Telefon-Tablet) kabul akışına dönüşümü.
> **Mod:** salt-okunur. Hiçbir `.cs` / `.xaml` dosyası değiştirilmedi; `dotnet build/test/run` çalıştırılmadı.
> **Okunan dosyalar:** `slice-fault-ticket-part1-audit.md` (bölüm haritası), `ServiceJob.cs` (property listesi), `CustomerDocument.cs`, `ServiceJobEvidence.cs` (property + `DeviceProfileData`), `ERP/MiscModels.cs` (`CustomerAsset`), `PdfService.cs` (yalnız imzalar ±20 satır). Şema doğrulaması için üç dar grep (enum / `Customer.SearchText` / QR bağımlılığı).
> **İşaretler:** `[VERIFIED]` dosyada okundu · `[LIKELY]` kod okumasından çıkarım · `[GUESS]` **kullanılmadı**.

| Alan | Değer |
|---|---|
| Önceki paket | `PAKET_FT1` (Part 1 §5) — bu paket **onun üstüne** kurulur |
| Hedef süre | 30 saniye: ~4 tık + 3 kısa yazım + 1 yapıştırma |
| Yeni kolon | **1** (`AdvancePaymentAmount`); başka tablo/kolon **yok** |
| Yeni ekran | **0** (satır içi müşteri, kalkan bandı, profil alanları, WhatsApp taslağı aynı yüzeyde) |
| Yeni NuGet | **0 zorunlu**; QR için 1 opsiyonel (operatör onayı) |

---

## 1. Mevcut altyapı — ne var, ne yok

| İhtiyaç | Mevcut karşılık | Durum |
|---|---|---|
| Telefon/isim ile katlanmış arama | `Customer.SearchText`, `Customer.PhoneDigits` (`Customer.cs:98,104`) | ✅ Var — indekslenmiş mi, doğrulanmalı |
| Sayfalı müşteri arama | `ICustomerReadService.GetKeysetPageAsync(searchText, type, afterCursor, pageSize)` | ✅ Var, kabul ekranı kullanmıyor (FT1-03) |
| Müşteri kayıtlı cihazları | `CustomerAsset` (Brand, Model, SerialNumber, Location, Category, Status) + `LoadCustomerAssetsAsync` | ✅ Var |
| Raf | `ServiceJob.BenchLocation` (`:264`) | ✅ Var |
| SLA / teslim tarihi | `ServiceJob.SlaDeadline` (`:97`), `ScheduledDate` (`:39`) | ✅ Var |
| Öncelik | `ServiceJob.Priority` (`:45`) | ✅ Var |
| Tahmini ücret | `LaborCost` (`:64`), `Price` (`:63`), `TotalAmount` (`:67`) | ✅ Var |
| **Alınan kapora / avans** | — | ❌ **YOK** → §3 DDL |
| Çok sektörlü profil | `ServiceJob.DeviceProfileJson` (`:271`) + `DeviceProfileData` (5 sektör × 4 alan) | ✅ Var (birebir eşleşiyor) |
| Aksesuar / kozmetik | `Accessories` (`:58`) + `PhysicalCondition` (`:59`) — serbest metin | ✅ Var (çip → metin) |
| Tekrar arıza | `IsRepeatRepair` (`:280`), `PreviousRelatedJobId` (`:282`) | ✅ Var |
| Parça garantisi | `PartWarrantyMonths` (`:273`), `WarrantyEndDateUtc` (`:278`), `WarrantyScopeNote` (`:276`) | ✅ Var |
| "Değişen parça" adı | `ServiceJobItem` koleksiyonu (`ServiceJobItems`) | ✅ Var |
| Giriş fotoğrafı | `PhotoPathsJson` (`:61`) + `ServiceJobEvidence` (Kind, RelativePath, Sha256, CapturedAtUtc, CapturedBy, Width/Height) | ✅ Var |
| DMS belgesi | `CustomerDocument` (Category, Title, RelativePath, Sha256, MimeType, ByteSize, SourceModule/EntityType/EntityId) + `MapFromEvidenceKind` | ✅ Var |
| `DeviceProof` kategorisi | `CustomerDocumentCategory.DeviceProof = 0` (`CustomerDocument.cs:14`) | ✅ Var |
| Kabul fişi PDF | `PdfService.GenerateServiceFormBytes(job, items, documentTitle)` (`:885`) + `GenerateServiceForm(job, filePath, items, title)` (`:875`) | ✅ Var — yeni PDF metodu gerekmez |
| QR / barkod | Projede `QRCoder`/`ZXing`/`Barcode` referansı **bulunamadı** (csproj + .cs taraması) | ⚠️ `Directory.Packages.props` doğrulanmalı; yoksa §4 kararı |

**`DeviceProfileData` eşlemesi `[VERIFIED]`** (`ServiceJobEvidence.cs:78-94`)

| İstenen sektör | Mevcut anahtar | Alanlar (tam 4) |
|---|---|---|
| TV / Monitör | `"TV / Monitör"` | Panel/Ekran Boyutu · LED Bar/Besleme · Kumanda/Ayak/Kablo · Görüntü/Ses Belirtisi |
| Elektronik Kart / PCB | `"Elektronik Kart / PCB"` | Kart Kodu/Revizyon · Besleme Voltajı · Yanık/Oksit/Müdahale · Test Aparatı/Şema Notu |
| Kamera / NVR | `"Güvenlik Kamerası / NVR"` | Kanal/Çözünürlük · HDD Kapasite/Sağlık · Adaptör/PoE · Yönetici Şifresi/IP |
| Telefon / Tablet | `"Telefon / Tablet"` | **IMEI** · Ekran Kilidi/PIN · SIM/Hafıza Kartı · Sıvı Teması/Kasa |
| Diğer | `"Genel Cihaz"` | Teknik Özellik · Güç/Adaptör · Arıza Belirtisi · Ek Not |

> Part 1'de `[LIKELY]` bırakılan "`GetFieldKeysForSector` 4 eleman güvencesi" **kapanmıştır**: tüm dallar tam 4 elemanlı dizi döner, indeks riski yok. Tek uyarı: varsayılan `SelectedSector` (`"Güvenlik Kamerası / NVR"`) ile UI'daki "Diğer" çipi eşlenir (anahtar `"Genel Cihaz"`, etiket "Diğer") — sektör adları **yeniden adlandırılmamalı**, yalnız UI etiketi eşlenmeli.

---

## 2. Altı gerçek saha süper gücü

Her güç için: **bugün ne var → hedef davranış → 30 sn bütçesindeki payı → kabul kriteri**.

### G1 — Anlık Müşteri + Varlık Brifingi & Satır İçi Hızlı Müşteri

**Bugün:** `Customers` tam tablo (`ToListAsync`), `ComboBox` `IsEditable` ama `Text` bağlanmamış → yazan filtrelemiyor, seçmeyen sessizce kilitleniyor (Part 1 F-02/F-03).

**Hedef:**
```
┌ Müşteri ─────────────────────────────────────────────┐
│ [0532 41…            ]  ← tek alan, 250ms debounce   │
│  ├ 0532 412 88 77  Ahmet Yılmaz · 4 cihaz · 2 açık   │  ← top-30
│  └ 0532 419 02 11  A. Yılmaz (Kurye) · 0 cihaz       │
│ Seçilince brifing şeridi (tek satır, 3 rozet):       │
│  ⬤ Açık bakiye: 1.450 ₺   ⬤ Bekleyen tamir: 2        │
│  ⬤ Cihazlar: [Samsung UE43 ▸][NVR 8ch ▸][…]          │
│ Yoksa: [+ "0532 41…" ile yeni müşteri oluştur]        │
└──────────────────────────────────────────────────────┘
```
- Arama `GetKeysetPageAsync(searchText, null, null, 30)`; `PhoneDigits` üzerinden rakam normalizasyonu (boşluk/tire yazımı serbest).
- Brifing üç sorgu **tek turda**: (a) bekleyen tamir sayısı `ServiceJobs` (`WorkOrderType=Repair`, `RepairStatus ∉ {Delivered, Cancelled}`), (b) cihazlar `CustomerAssets`, (c) bakiye.
- **Bakiye kaynağı `[VERIFY]`:** `Customer` üzerinde `Balance` kolonu **yok** (grep: yalnız `SearchText`/`PhoneDigits`). Açık bakiye = ödenmemiş satış/servis toplamı olarak türetilmeli; ajan önce `grep -n "Balance\|RemainingAmount\|PaidAmount" KamatekCrm.Shared/Models/Customer.cs KamatekCrm.Shared/Models/SalesOrder.cs` ile gerçek alanı doğrulasın. Alan yoksa bakiye rozeti **gösterilmez** (uydurma alan eklenmez).
- Yeni müşteri: aynı yüzeyde açılan 3 alanlık satır (Ad Soyad, Telefon, Tip: Bireysel/Kurumsal) → `CustomerAppService` mevcut oluşturma yolu; modal **yok**. `F2` kısayolu bu satırı odaklar (eski `QuickCustomerAddWindow` çağrısı kalkar).
- Seçim sonrası `SelectedCustomer` + `CustomerAssets` + kalkan (G2) aynı anda tetiklenir.

**Bütçe:** 3 hane yazım + 1 tık (veya Enter) ≈ **3 sn**.
**Kabul:** 500k müşteride ilk tuştan öneriye <150ms; arama başına ≤1 sorgu; aynı isimli iki müşteri telefonla ayırt edilir.

### G2 — Seri No / IMEI Anlık Tekrar Arıza & Garanti Kalkanı

**Bugün:** `CheckSerialHistoryAsync` her tuşta çalışır (debounce yok), 90 gün + garanti penceresini `ILike` ile tarar; uyarı metni tek satır ve "değişen parça" içermez.

**Hedef bant (aynı ekranın üstünde, kapatılamaz):**
```
┌ ⚠ BU CİHAZ 23 GÜN ÖNCE GELDİ ────────────────────────────┐
│ #TK-0842 · 12.11.2026 · Değişen parça: LED Bar (LB-43)   │
│ Parça garantisi: 14.02.2027'e kadar · Kapsam: panel hariç │
│ → Tekrar arıza olarak işaretlenecek (Prev: #TK-0842)      │
└───────────────────────────────────────────────────────────┘
```
- Kırmızı varyant: parça garantisi **aktif** ve arıza aynı cihazda → "garanti kapsamında, ücretsiz bakım adayı".
- Sarı varyant: 90 gün içinde, garanti yok → "tekrar arıza".
- Veri: `PartWarrantyMonths`, `WarrantyEndDateUtc`, `WarrantyScopeNote`, `IsRepeatRepair`, `PreviousRelatedJobId`, parça adı `ServiceJobItems` (en yüksek tutarlı kalem).
- `IsRepeatRepair` + `PreviousRelatedJobId` **kayıt anında otomatik** dolar (Part 1'de hesaplanıyordu ama parça adı yoktu → tek metotta birleşir, FT1-02).
- Tetik: seri no **350ms debounce** + en az 3 hane; cihaz seçiminde anında (debounce'suz, tek kayıt).

**Bütçe:** yazarken arka planda; **0 tık**.
**Kabul:** 500k iş içinde kalkan <120ms; yanlış pozitif yok (müşteri + marka + model eşleşmesi şart); `PreviousRelatedJobId` gerçekten dolu.

### G3 — Çok Sektörlü Dinamik Profil & Kozmetik/Aksesuar Kanıt Şeridi

**Bugün:** sektör `Expander` içinde gizli, 4 alan etiketi sektöre göre değişiyor; aksesuar 4 çip sabit, fiziksel durum **serbest metin kutusu**.

**Hedef:** sektör seçimi tek satır çip grubu (5 çip) → altında yalnız o sektörün 4 alanı; aksesuar ve kozmetik tek `WrapPanel`'de iki grup:
```
Sektör: [TV/Monitör][PCB][Kamera/NVR][Telefon/Tablet][Diğer]
Gelen:  [Kumanda][Adaptör][Çanta][Kablo][Kutu]      → Accessories
Durum:  [Ekran Çizik][Kasa Kırık][Sıvı Teması][Daha Önce Açılmış] → PhysicalCondition
```
- Yazma kuralı **tek ve sabit**: `Accessories = string.Join(", ", seçili gelen çipleri)`, `PhysicalCondition = string.Join(", ", seçili durum çipleri)`. Mevcut serbest metin kutusu **korunur** (çiplerin yanında, "Ek not" olarak) → çipler metni ezmez, sonuna ekler.
- Telefon/Tablet seçilirse **IMEI alanı** aynı zamanda seri no alanını besler (`SerialNumber`) → tekrar giriş yok; `IMEI` profilde de saklanır.
- `DeviceProfileJson` yalnız dolu alanlarla yazılır (`Fields.Count > 0`), boş profil **yazılmaz** (Part 1'deki `"Genel Cihaz"` karşılaştırması düzeltilir: koşul `SelectedSector != "Genel Cihaz"` yerine `profile.Fields.Count > 0`).

**Bütçe:** 1 sektör tık + 1–2 çip tık ≈ **3 sn**.
**Kabul:** sektör değişince 4 etiket anında değişir, önceki sektörün değerleri taşınmaz (uyarı ile temizlenir); çip metinleri `Accessories`/`PhysicalCondition` içinde virgülle ayrık okunur.

### G4 — Kabul Anı Giriş Kanıtı (`Ctrl+V` + sürükle-bırak → birleşik DMS)

**Bugün:** yalnız "dosyadan seç" (`OpenFileDialog`), `Border`+`MouseBinding` (klavye/AT erişimi yok), kanıt `ServiceJobEvidence`'a yazılıyor ama `CustomerDocuments`'a **hiç** işlenmiyor.

**Hedef:**
- Yapıştırma alanı: `Ctrl+V` (pano görüntüsü → bellekteki `BitmapSource` → geçici PNG) + `DragOver/Drop` (dosya yolu listesi). İkisi de aynı `TempPhotoPaths` kuyruğuna düşer.
- Kayıt anında (servis içinde, FT1-02):
  1. `ServiceJobEvidence` (`Kind=IntakePhoto`, `Sha256`, `CapturedAtUtc`, `CapturedBy`, `Width/Height`) — **tek kaynak**,
  2. `CustomerDocument` (`Category=DeviceProof`, `SourceModule="RepairIntake"`, `SourceEntityType="ServiceJob"`, `SourceEntityId=jobId`, aynı `Sha256` + `RelativePath`, `Title="Kabul fotoğrafı {n}"`) — mevcut `CustomerDocument.MapFromEvidenceKind` köprüsü kullanılır.
- Aynı SHA-256 iki kez eklenmez (mevcut `seenHashes` deseni korunur).
- Küçük resim şeridi 80×80 → **56×56** + 24×24 sil; her küçük resimde "kanıt" rozeti (DMS'e işlendi bilgisi kayıt sonrası).

**Bütçe:** 1 yapıştırma = **2 sn**.
**Kabul:** 3 foto yapıştır → 3 `ServiceJobEvidence` + 3 `CustomerDocument(DeviceProof)` + aynı SHA tekrarında 1; dosya diskte tek kopya.

### G5 — İlk Raf, Öncelik, Tahmini Fiyat / Avans & Teslim Tarihi

**Bugün:** öncelik var; raf/SLA/avans/tahmini ücret alanları kabul ekranında **yok** (raf sonradan tezgâh modülünde).

**Hedef tek şerit (footer üstü):**
```
Raf: [A1][A2][B1][B2][C1][+ ]   Öncelik: [Normal][Acil][Kritik]
Tahmini: [1.500,00 ₺]  Avans: [500,00 ₺]   Teslim: [14.06.2026 ▾]
```
- Raf: son kullanılan 5 raf + serbest metin (tek tık). `BenchLocation` doğrudan yazılır.
- Öncelik: mevcut `JobPriority` enum'una 3 kısayol (Normal/Acil/Kritik → Normal/High/Urgent) — yeni enum değeri **yok**.
- Tahmini ücret: `LaborCost` (mevcut) — ekran etiketi "Tahmini ücret" olur; `Price` alanı kullanılmaz (çift anlam yaratmamak için).
- Avans: **yeni kolon** `AdvancePaymentAmount` (§3); kayıtta `TotalAmount = LaborCost`, avans ayrı tutulur; kabul fişinde "Alınan avans / Kalan" satırı çıkar.
- Teslim tarihi: `SlaDeadline` (yerel saat → UTC). Hızlı seçim: "Bugün 17:00 / Yarın 17:00 / 3 gün / 1 hafta" + tarih seçici.

**Bütçe:** 1 raf tık + 1 öncelik tık + 2 sayı ≈ **5 sn**.
**Kabul:** raf/avans/SLA kayıtta dolu; avans > tahmini ücret ise uyarı (kayıt engellenmez, onay istenir).

### G6 — Tek Tıkla "Kaydet & Kabul Fişi + QR Etiket + WhatsApp Taslağı"

**Bugün:** kaydet sonrası termal fiş + PDF açma var; DMS arşivi, etiket ve WhatsApp **yok**; kaydet düğmesi "Kaydediliyor..." göstermiyor (Part 1 F-08).

**Hedef: kaydet sonrası 0 modal, aynı ekranın altında 3 hazır çıktı:**
```
✓ Kayıt #TK-00842 oluşturuldu
[ Kabul Fişi (PDF) ]  [ QR Etiket Yazdır ]  [ WhatsApp Taslağı → ]
```
1. **Kabul Fişi:** `PdfService.GenerateServiceFormBytes(job, items, "CİHAZ KABUL FİŞİ")` — mevcut metot, yeni PDF altyapısı yok. Dosya `CustomerDocuments`'a `Category=CustomerApproval`, `SourceModule="RepairIntake"` olarak arşivlenir; ekrandaki düğme arşivdeki dosyayı açar.
2. **QR Etiket (40×60 mm):** Fiş No · Müşteri · Cihaz (marka/model) · Raf · Teslim tarihi + QR. QR içeriği: `kamatek://job/{id}` (derin bağlantı) — okutulduğunda iş emri açılır.
3. **WhatsApp taslağı:** `wa.me/{E164}?text=...`; telefon `CustomerValidationHelper.NormalizePhoneNumber` ile normalize edilir; metin şablonu:
   `"Sayın {Ad}, {Cihaz} cihazınız {tarih} tarihinde {fişNo} numarasıyla kabul edildi. Tahmini teslim: {SLA}. Takip: kamatek://job/{id}"`
   **Kullanıcı onaylı**: taslak önce düzenlenebilir metin kutusunda gösterilir, "Gönder" ile `wa.me` açılır. Otomatik mesaj **yok**, backend/API **yok**.

**Bütçe:** 1 tık (kaydet) + isteğe bağlı 1 tık (çıktı) ≈ **2 sn**.
**Kabul:** kayıttan sonra 3 çıktı da hazır; fiş DMS'te görünür; etiket tek sayfa taşmaz; WhatsApp metni düzenlenebilir.

### 30 saniye bütçesi (toplam)

| Adım | Süre | Tık | Yazım |
|---|---|---|---|
| Telefon 3 hane + seçim | 3 sn | 1 | 3 hane |
| Cihaz (kayıtlı seç veya marka/model) | 5 sn | 1 | 2 kelime |
| Seri/IMEI + kalkan (arka planda) | 4 sn | 0 | ~12 hane |
| Sektör + 2 çip | 3 sn | 3 | — |
| Arıza cümlesi (veya hazır şipşak) | 5 sn | 0–1 | 4 kelime |
| Foto yapıştır | 2 sn | 0 | — |
| Raf + öncelik + avans | 5 sn | 2 | 1 sayı |
| Kaydet (Ctrl+S) | 1 sn | 1 | — |
| **Toplam** | **~28 sn** | **8–9** | **~25 karakter** |

---

## 3. Şema Etkisi Kontrolü

**Sonuç: ihtiyaç duyulan kolon sayısı = 1.** Diğer altı güç mevcut alanlarla karşılanıyor.

| İstenen | Mevcut alan | Karar |
|---|---|---|
| Raf | `ServiceJob.BenchLocation` | ✅ Yeterli |
| Çok sektörlü profil | `ServiceJob.DeviceProfileJson` + `DeviceProfileData` | ✅ Yeterli |
| Aksesuar | `ServiceJob.Accessories` | ✅ Yeterli (çip → metin) |
| Kozmetik | `ServiceJob.PhysicalCondition` | ✅ Yeterli |
| Tekrar arıza | `IsRepeatRepair` + `PreviousRelatedJobId` | ✅ Yeterli |
| Teslim tarihi | `ServiceJob.SlaDeadline` | ✅ Yeterli |
| Tahmini ücret | `ServiceJob.LaborCost` | ✅ Yeterli |
| Foto kanıtı | `ServiceJobEvidence` + `PhotoPathsJson` | ✅ Yeterli |
| DMS belgesi | `CustomerDocument` + `Category=DeviceProof(0)` | ✅ Yeterli |
| **Avans / kapora** | — | ❌ **Ekle** |
| Atomik fiş no | — (`Id`'den türetiliyor) | ⛔ **Ekleme** (gerekçe aşağıda) |

### 3.1 Zorunlu DDL — avans (idempotent)

EF Core Npgsql bu projede PascalCase kolon adı kullanıyor (`"TotalPurchaseCount"` migration'da görüldü). Tablo adı `"ServiceJobs"`; DDL kendini doğrular, tablo yoksa sessizce çıkar:

```sql
-- KamatekCRM · FAULT-INTAKE · 2026-12-06
-- Amaç: kabul anında alınan kapora/avans. ServiceJob'da karşılığı yok.
BEGIN;

DO $$
BEGIN
    IF to_regclass('public."ServiceJobs"') IS NULL THEN
        RAISE NOTICE 'ServiceJobs bulunamadi, atlandi';
        RETURN;
    END IF;

    ALTER TABLE public."ServiceJobs"
        ADD COLUMN IF NOT EXISTS "AdvancePaymentAmount" numeric(12,2) NOT NULL DEFAULT 0;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conname = 'CK_ServiceJobs_AdvancePaymentAmount_NonNegative'
    ) THEN
        ALTER TABLE public."ServiceJobs"
            ADD CONSTRAINT "CK_ServiceJobs_AdvancePaymentAmount_NonNegative"
            CHECK ("AdvancePaymentAmount" >= 0);
    END IF;
END $$;

COMMIT;
```

- `ADD COLUMN IF NOT EXISTS` + sabit constraint adı → tekrar çalıştırılabilir.
- `NOT NULL DEFAULT 0` → mevcut 500k satır yeniden yazılmaz (PG 11+ metadata-only default).
- Uygulama tarafı: `ServiceJob.AdvancePaymentAmount` (`decimal`), `RepairIntakeRequest.AdvancePaymentAmount = 0` varsayılanı → eski çağrılar bozulmaz.
- Migration sırası: EF migration değil **elle DDL** önerilir (kolon + constraint tek blokta, kilit süresi kısa). EF ile üretilecekse `defaultValue: 0m` verilmelidir.

### 3.2 Neden atomik `repair_ticket_seq` **eklenmiyor**

- Görünen fiş no `Id`'den türetiliyor (`#TK-{Id:D4}` / `#{Id:D6}`) → **yarış yok**, sıra tablosu gereksiz.
- Günlük sıra (`TK-261206-0007`) istenirse: kolon + `UNIQUE` + üretim yeri tek transaction; ancak bu **yeni bir özellik**, FT2 kapsamı değil ve mevcut iki gösterim biçimiyle çelişir. Bu yüzden **FT2'de yalnız biçim birleştirilir** (`JobNumber = $"#{Id:D6}"`, etiket ve fişte aynı).
- Operatör ısrar ederse minimal alternatif (FT2 dışı):
```sql
ALTER TABLE public."ServiceJobs"
    ADD COLUMN IF NOT EXISTS "TicketNo" varchar(24);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_ServiceJobs_TicketNo"
    ON public."ServiceJobs" ("TicketNo") WHERE "TicketNo" IS NOT NULL;
```

### 3.3 Seri no araması için indeks (koşullu, ölçümle)

Kalkan sorgusu **normalize edilmiş tam eşleşme** (`=`, `ILike` değil) kullanacaksa btree yeterli:

```sql
CREATE INDEX IF NOT EXISTS "IX_ServiceJobs_SerialNumber"
    ON public."ServiceJobs" ("SerialNumber")
    WHERE "SerialNumber" IS NOT NULL;
```
- Önce varlığı kontrol edilmeli: `\d "ServiceJobs"` veya `pg_indexes` sorgusu. Varsa **tekrar eklenmez**.
- `ILIKE '%…%'` kalmaya devam ederse btree işe yaramaz; o durumda `pg_trgm` GIN gerekir — kısıtlı sunucuda yetki riski (Part 1 A1-01 notu). **Karar: FT2A'da `ILike` → normalize tam eşleşme**, böylece ek uzantı gerekmez.

**Yapılmayacaklar (bilinçli):** yeni tablo yok · `Customer`'a bakiye kolonu yok · fotoğraf için ikinci yol yok (tek `ServiceJobEvidence` + DMS köprüsü) · `PhysicalCondition`/`Accessories` için JSON kolonu yok (mevcut metin yeterli).

---

## 4. QR etiketi — bağımlılık kararı

| Seçenek | Maliyet | Karar |
|---|---|---|
| A. Mevcut kütüphane varsa kullan | 0 | **Önce doğrula:** `grep -rn "QRCoder\|ZXing" Directory.Packages.props **/*.csproj` → taramada bulunamadı |
| B. `QRCoder` (NuGet, BSD, bağımlılıksız) → PNG → `QuestPDF.Image` | +1 paket | **Önerilen** (operatör onayı ile) |
| C. QR'sız etiket: büyük punto fiş no + `kamatek://job/{id}` metni | 0 | Yedek plan; etiket yine basılır, okutma yok |

Etiket üretimi `PdfService`'e **tek yeni metot** olarak eklenir: `byte[] GenerateDeviceLabelBytes(ServiceJob job, string? qrPngPath)` — 40×60 mm, 1 sayfa, mevcut `ComposeProfessionalHeader` yeniden kullanılmaz (etiket minimal).

---

## 5. PAKET_FT2A — Anlık Brifing, Satır İçi Müşteri, Kalkan, Sektör Profili

```yaml
PAKET_FT2A:
  on_kosul: "PAKET_FT1 tamamlanmış olmalı (FT1-02 CreateRepairIntakeAsync, FT1-03 lookup)"
  kapsam: "G1 + G2 + G3 — yazma yolu DEĞİŞMEZ, request alanları genişler"
  disinda: ["foto/DMS (FT2B)", "raf/SLA/avans (FT2B)", "fiş/etiket/WhatsApp (FT2B)", "yeni tablo"]

  FT2A-01_musteri_brifingi:
    baslik: "Telefon/isim → 250ms top-30 öneri + seçimde brifing şeridi"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
    degisiklik:
      - "CustomerSearchText tek alan; 250ms DispatcherTimer + _searchVersion (ProductPicker deseni)"
      - "GetKeysetPageAsync(text, null, null, 30); PhoneDigits normalizasyonu (rakam dışı at)"
      - "Öneri satırı: Ad Soyad · telefon · cihaz sayısı · bekleyen tamir sayısı (tek projeksiyon)"
      - "Seçimde brifing: bekleyen tamir = ServiceJobs.Count(WorkOrderType=Repair && RepairStatus !∈ {Delivered,Cancelled})"
      - "Bakiye rozeti YALNIZ gerçek alan doğrulanırsa; yoksa gizlenir (uydurma kolon yok)"
      - "Boş sonuçta '[+ yeni müşteri]' satırı; F2 bu satırı odaklar"
    risk: "Orta — 30 satırlık öneri listesi sanallaştırılmalı (VirtualizingStackPanel, düşük item sayısı için gerekmeyebilir)"
    dogrulama:
      - "500k müşteri: ilk tuş → ilk öneri <150ms"
      - "Hızlı yazımda eski yanıt yeni listeyi ezmez"
      - "Bekleyen tamir sayısı RepairList ile aynı sonucu verir"
    bagimlilik: [FT1-03]

  FT2A-02_satir_ici_musteri:
    baslik: "3 alanlı satır içi yeni müşteri (modal kaldırılır)"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
    degisiklik:
      - "Ad Soyad + Telefon + Tip (Bireysel/Kurumsal) + [Oluştur] satırı; aynı yüzey, 0 pencere"
      - "Mevcut müşteri oluşturma yolu (CustomerAppService/command) çağrılır — yeni yazma yolu yok"
      - "Telefon normalize edilir; aynı PhoneDigits varsa 'mevcut müşteriye bağla' önerisi"
      - "Oluşturma sonrası SelectedCustomer + brifing + kalkan zinciri aynı metotla tetiklenir"
      - "F2 InputBinding → satırı açar/odaklar (eski QuickCustomerAddWindow çağrısı kaldırılır)"
    risk: "Orta — Customer zorunlu alan seti (adres vb.) doğrulanmalı; eksikse kayıt reddi kullanıcıya açık mesajla"
    dogrulama:
      - "Aynı telefonla ikinci kez oluşturma engellenir/uyarılır"
      - "Oluşturulan müşteri anında seçili ve brifing dolu"
      - "Pencere açılmıyor (ShowDialog sayısı azaldı)"
    bagimlilik: [FT2A-01]

  FT2A-03_tekrar_ariza_kalkani:
    baslik: "Seri/IMEI kalkanı: 90 gün + parça garantisi + değişen parça adı"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
      - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
    degisiklik:
      - "350ms debounce + min 3 karakter; önceki sorgu iptal (CancellationTokenSource)"
      - "ILike → normalize tam eşleşme (=); müşteri+marka+model ikincil kontrol"
      - "Bant 3 satır: gün farkı · #TK-{id:D4} · parça adı (ServiceJobItems en yüksek tutar) · garanti bitişi/kapsam"
      - "Kırmızı = garanti aktif, sarı = 90 gün içinde; bant kapatılamaz"
      - "IsRepeatRepair/PreviousRelatedJobId kalkan sonucundan okunur (tek hesaplama, FT1-02 ile birleşir)"
    risk: "Yüksek — kayıt anındaki hesap ile banttaki hesap ayrışırsa kullanıcı yanıltılır; ikisi aynı metodu çağırmalı"
    dogrulama:
      - "90 gün içi kayıt → sarı bant + IsRepeatRepair=true + Prev dolu"
      - "Aktif parça garantisi → kırmızı bant + kapsam notu görünür"
      - "500k iş: kalkan <120ms (EXPLAIN ile indeks doğrulanır)"
    bagimlilik: [FT2A-01]

  FT2A-04_sektor_profili:
    baslik: "5 sektör çipi + 4 dinamik alan; aksesuar/kozmetik çip şeridi"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
    degisiklik:
      - "Sektör Expander'dan çıkar, 5 çip (TV/Monitör, PCB, Kamera/NVR, Telefon/Tablet, Genel Cihaz->UI 'Diğer')"
      - "DeviceProfileData anahtarları DEĞİŞMEZ; yalnız UI etiketi eşlenir"
      - "Sektör değişince 4 alan etiketi tazelenir; dolu değerler varsa 'temizlensin mi' onayı"
      - "Telefon/Tablet: IMEI alanı SerialNumber'ı besler (tek giriş)"
      - "Gelen çipleri → Accessories; Durum çipleri → PhysicalCondition; serbest metin 'Ek not' korunur"
      - "DeviceProfileJson koşulu: SelectedSector != 'Genel Cihaz' yerine Fields.Count > 0"
      - "GetFieldKeysForSector her zaman 4 döner → indeks güvencesi doğrulandı"
    risk: "Orta — çip metinleri mevcut serbest metni ezmemeli (append semantiği); sektör değişiminde veri kaybı uyarısı şart"
    dogrulama:
      - "Her sektörde 4 etiket dolu, IndexOutOfRange yok"
      - "2 çip + ek not → Accessories/PhysicalCondition beklenen metin"
      - "IMEI yazılınca SerialNumber aynı değeri taşır"
    bagimlilik: [FT2A-03]
```

---

## 6. PAKET_FT2B — Giriş Kanıtı (DMS), Raf/SLA/Avans, Fiş + Etiket + WhatsApp

```yaml
PAKET_FT2B:
  on_kosul: "PAKET_FT2A tamamlanmış olmalı"
  kapsam: "G4 + G5 + G6"
  disinda: ["otomatik WhatsApp gönderimi (API yok)", "yeni PDF altyapısı", "ayrı etiket uygulaması"]

  FT2B-00_sema:
    baslik: "AdvancePaymentAmount kolonu (tek zorunlu DDL)"
    dosyalar:
      - KamatekCrm.Shared/Models/ServiceJob.cs
      - docs/audits/slice-fault-ticket-part2-intake.md  # §3.1 DDL
    degisiklik:
      - "decimal AdvancePaymentAmount { get; set; } = 0;"
      - "§3.1 DDL operatör tarafından uygulanır (EF migration yerine elle blok)"
    risk: "Düşük — NOT NULL DEFAULT 0 metadata-only"
    dogrulama: ["kolon var + constraint var", "tekrar çalıştırma hata vermez", "eski kayıtlar 0"]
    bagimlilik: [FT2A-04]

  FT2B-01_giris_kaniti:
    baslik: "Ctrl+V + sürükle-bırak → ServiceJobEvidence + CustomerDocument(DeviceProof)"
    dosyalar:
      - KamatekCRM/Views/FaultTicketView.xaml(.cs)
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
    degisiklik:
      - "Yapıştırma: Clipboard.GetImage() → geçici PNG; Drop: DragEventArgs dosya yolları; ikisi TempPhotoPaths'e"
      - "Border+MouseBinding → Button tabanlı bırakma alanı (AllowDrop, AutomationProperties.Name)"
      - "Kayıt içinde: SHA-256 tek kez; ServiceJobEvidence(IntakePhoto) + CustomerDocument(DeviceProof, SourceModule='RepairIntake', SourceEntityType='ServiceJob', SourceEntityId=jobId)"
      - "MapFromEvidenceKind köprüsü kullanılır; aynı SHA tekrarı atlanır"
      - "Küçük resim 56×56, sil 24×24; foto yoksa kayıt engellenmez (kanıt opsiyonel)"
    risk: "Orta — pano görüntüsü DPI/alfa; geçici dosyalar %TEMP'te silinmeli; retry'da yetim dosya olmaması için SHA+diske yazma transaction dışında"
    dogrulama:
      - "3 foto → 3 evidence + 3 document, aynı SHA ikinci kez eklenmez"
      - "DMS müşteri kartında 'Cihaz Kanıtı' olarak görünür"
      - "Yapıştırılan görüntü 0 bayt değil, doğru en-boy"
    bagimlilik: [FT2B-00]

  FT2B-02_raf_sla_avans:
    baslik: "Raf çipleri + öncelik kısayolu + tahmini ücret/avans + teslim tarihi"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
      - KamatekCrm.Application/DTOs/ServiceJobs/ServiceJobCommandDtos.cs
    degisiklik:
      - "RepairIntakeRequest += BenchLocation, SlaDeadlineUtc, AdvancePaymentAmount, EstimatedLaborCost(=LaborCost)"
      - "Raf: son 5 raf (Settings/local) + serbest metin; BenchLocation'a yazılır"
      - "Öncelik: Normal/High/Urgent kısayolları (yeni enum değeri yok)"
      - "Teslim: Bugün 17:00 / Yarın 17:00 / 3 gün / 1 hafta + DatePicker → SlaDeadline (UTC)"
      - "Avans > tahmini ücret ise onay diyaloğu (kayıt engellenmez)"
      - "Kabul fişinde 'Alınan avans / Kalan' satırı (PDF job.AdvancePaymentAmount okur)"
    risk: "Orta — saat dilimi: yerel → UTC dönüşümü tek yerde; SLA geçmiş tarih seçilirse uyarı"
    dogrulama:
      - "Raf/avans/SLA kayıtta dolu; SLA UTC ve yerel gösterim tutarlı"
      - "Avans 500 + işçilik 1500 → fişte kalan 1000"
    bagimlilik: [FT2B-01]

  FT2B-03_fis_etiket_whatsapp:
    baslik: "Kaydet sonrası 3 çıktı: PDF arşiv + QR etiket + onaylı WhatsApp taslağı"
    dosyalar:
      - KamatekCRM/ViewModels/FaultTicketViewModel.cs
      - KamatekCRM/Views/FaultTicketView.xaml
      - KamatekCRM/Services/PdfService.cs
      - KamatekCrm.Infrastructure/Services/ServiceJobCommandService.cs
    degisiklik:
      - "Fiş: GenerateServiceFormBytes(job, items, 'CİHAZ KABUL FİŞİ') → CustomerDocuments(CustomerApproval, SourceModule='RepairIntake')"
      - "Etiket: PdfService.GenerateDeviceLabelBytes(job, qrPngPath) — 40×60mm, Fiş No/Müşteri/Cihaz/Raf/Teslim + QR"
      - "QR: kütüphane varsa kullan, yoksa §4-B (QRCoder, operatör onayı) veya §4-C (QR'sız metin)"
      - "WhatsApp: NormalizePhoneNumber → E164; wa.me/{tel}?text=... ; taslak düzenlenebilir kutuda, 'Gönder' ile Process.Start"
      - "Otomatik gönderim YOK; arka plan servisi YOK"
      - "Kaydet düğmesi durumu: 'Kaydediliyor...' + 3 çıktı düğmesi (0 modal)"
    risk: "Yüksek — etiket sayfa taşması ve QR kütüphanesi kararı; WhatsApp taslağı yanlış numaraya giderse itibar riski (bu yüzden onay zorunlu)"
    dogrulama:
      - "Kayıt sonrası 3 düğme görünür, hiçbiri modal açmaz"
      - "Fiş PDF DMS'te CustomerApproval olarak listelenir"
      - "Etiket 40×60mm tek sayfa; QR okutulunca kamatek://job/{id} çözülür"
      - "WhatsApp metni düzenlenebilir, numara +90 ile doğru"
    bagimlilik: [FT2B-02]
```

**Sıra ve bağımlılık**

```
FT1-02/03 ──► FT2A-01 ──► FT2A-02 ──► FT2A-03 ──► FT2A-04 ──► FT2B-00 ──► FT2B-01 ──► FT2B-02 ──► FT2B-03
```

**"Bitti" tanımı (FT2)**

1. Telefonun ilk 3 hanesinden öneri gelir; seçimde bakiye/bekleyen tamir/cihazlar tek turda görünür.
2. Yeni müşteri **hiçbir pencere açılmadan** 3 alanla oluşturulur ve seçili gelir.
3. 90 gün içi veya garanti aktif cihazda kalkan bandı, parça adı ve garanti bitişiyle çıkar; `IsRepeatRepair`/`PreviousRelatedJobId` kayıtta dolu.
4. 5 sektörden biri seçilince yalnız o sektörün 4 alanı açılır; Telefon/Tablet'te IMEI seri no'yu besler.
5. `Ctrl+V` ile 3 foto → 3 `ServiceJobEvidence` + 3 `CustomerDocument(DeviceProof)`, aynı SHA tekrarında tek kayıt.
6. Raf, öncelik, tahmini ücret, avans ve teslim tarihi aynı ekranda; avans DB'de tek yeni kolonda.
7. Kaydet sonrası: fiş PDF DMS'te, QR etiket tek sayfa, WhatsApp taslağı onay bekliyor.
8. `scripts/kamatek-guard.ps1` → `exit 0`; VS Rebuild 0 hata; 1366×768@125% ve 3 tema kontrolleri operatörde.

---

## 7. Riskler ve operatör kapıları

| Risk | Etki | Azaltım |
|---|---|---|
| Avans kolonu migration sırası | Kayıt `AdvancePaymentAmount` yazarken kolon yoksa hata | FT2B-00 DDL **kod dağıtımından önce** uygulanır; model alanı `default 0` |
| QR kütüphanesi yok | Etiket QR'sız kalır | §4-C yedeği: büyük punto fiş no + `kamatek://job/{id}` metni |
| Bakiye alanı belirsiz | Yanlış tutar gösterimi | Rozet yalnız doğrulanmış alandan; yoksa gizli |
| `ILike` → tam eşleşme geçişi | Eski kayıtlarda seri formatı farklıysa kalkan kaçar | Normalizasyon (boşluk/tire/Büyük harf) + müşteri+marka+model ikinci kontrol |
| WhatsApp yanlış numara | Müşteriye hatalı mesaj | Taslak onayı zorunlu; `NormalizePhoneNumber` + E164 ön izleme |
| Etiket 40×60 taşma | Kesilen QR | Tek sayfa sabit çerçeve; uzun müşteri adı kısaltma (18 karakter + ellipsis) |
| Pano görüntüsü %TEMP | Disk şişmesi | Kayıt sonrası geçici dosya silinir; hata halinde `finally` |
| 500k'da brifing sorguları | Gecikme | Tek tur 3 sorgu, `AsNoTracking`, indeks doğrulaması (`EXPLAIN`) |

**Ajan tarafında doğrulanamayanlar:** derleme (VS), gerçek 500k EXPLAIN (veritabanı), QR kütüphanesi varlığı (`Directory.Packages.props`), `Customer` bakiye alanı, termal/A4 yazıcı çıktısı, WhatsApp istemcisi, DPI/tema görsel kontrolü (3 tema).

**Kapsam dışı (bilinçli):** `RepairListView` / `CustomersView` denetimi, tezgâh (bench) modülü, otomatik WhatsApp API entegrasyonu, yeni PDF şablon motoru, günlük fiş sırası (ticket seq).
