---
trigger: always_on
---
# Yerel İşçi + Hindsight Hafıza + Ürün Ustalığı

## Zorunlu Hindsight Hafıza Döngüsü (Her Görevde)
1. **GÖREV BAŞI (`Hindsight Recall`):** Kod okumadan/yazmadan ÖNCE `kamatek-crm` (ve `coding-agent::KamatekCrm`) bankasında ilgili modül/sembol/geçmiş hatalar için `recall` (mimari sorularda `reflect`) çalıştır + `local_preflight_check` yap.
2. **AYNI HATA YASAĞI:** Hindsight veya `.agents/memory/lessons-learned.md` içinde kayıtlı hiçbir anti-pattern'i tekrarlama; çelişki varsa diskte `codemap_peek` ile doğrula.
3. **GÖREV SONU (`Hindsight Retain`):** Çözülen her gerçek bug, `CS*` derleme hatası, çalışma zamanı çökmesi, şema/port/UI tuzağı ve tamamlanan modül kararını görev sonunda Hindsight'a `retain` et (şifre/token/connection string ASLA kaydetme) ve kritik dersleri 1 satır olarak `.agents/memory/lessons-learned.md`'ye ekle.
4. **GPU SIRALAMA:** `retain` çağrılarını yoğun `local_batch_map` ile eşzamanlı değil, iş bitiminde sıralı çalıştır.

## Görev Bölümü & Derin Röntgen (sıfır bulut israfı)
- `kamatek-local-worker` göz ve ön-kontroldür; ürün tasarımı, yaratıcılık ve mimari karar Gemini 4 Neon'a aittir.
- 150+ satır dosyayı doğrudan okuma. İlgili View + VM + Servis + Model dosyalarını `local_batch_map(..., mode="deep")` ile tarat; yalnız değiştireceğin dar aralıkları `codemap_peek(target, max_lines<=120)` ile doğrula.
- Tek dosya için `local_batch_map([path], goal, mode="fast")` yeterli; 8 dosyaya kadar tek çağrıda cross-module analiz yap.

## Basit Yama Yasağı — 4 Boyutlu Ürün Standardı
1. **Gerçek Saha & Akıllı Kullanım:** Tek tık şablon, `Ctrl+V`/barkod/kısayol, sıfır-LLM otomasyon, unutmayı önleyen uyarı.
2. **Çift Ölçek:** 2 kişilik esnafta 30 saniyede yormadan; 500k kayıt, çoklu PC (LAN), RBAC ve tam denetimde çökmeden.
3. **Çapraz Modül Bütünlüğü:** Cari, Kasa, Stok, DMS (`CustomerDocuments`), 360° Timeline, Dashboard/Ajanda canlı bağlı.
4. **Hata Koruması:** Kod yazmadan önce `local_preflight_check` çalıştır; her yeni hata/ders `.agents/memory/lessons-learned.md` + Hindsight'a işlenir.

## Araç Disiplini
- Tam 5 araç: `codemap_locate`, `codemap_peek`, `local_batch_map`, `local_preflight_check`, `local_triage_log`.
- **Zorunlu Ön-Başlatma Kapısı:** Her denetim, çoklu dosya taraması veya kod görevine başlamadan ÖNCE `kamatek-local-worker` (`127.0.0.1:9931`) kullanılır. Sunucu kapalıysa veya zaman aşımı verirse göreve devam ETME; ÖNCE `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/ensure-local-worker.ps1` çalıştırıp sunucunun `hazir (9931)` olmasını bekle, sonra yerel işçiyi kullanarak göreve başla. Yalnızca script `exit 1` ile başarısız olursa kullanıcıya net bildirip yedek akışa geç.
- `llama-server` `-np 1` (MTP) çalıştığı için paralel çoklu `local_batch_map` çağrısı atma; grupları sırayla tekil gönder.
- Build/test/run gerekiyorsa kullanıcıdan onay al (`dotnet build/test/run` yasak); C#/XAML'de kaynak gerçeği olmadan değişiklik yapma.
