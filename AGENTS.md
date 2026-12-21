# KamatekCRM — N3ON Pointer & Execution Contract

1. **Açılış / Kapanış:** Oturum başında `python D:\Kasa\Kasa\scripts\n3on_brain.py context --repo D:\Antigravity\KamatekCrm` çalıştır (`--mode eco` düşük bütçe için); oturumu `/kapat` ile kapat.
1b. **Hindsight Hafıza (zorunlu):** Sunucu `http://localhost:8888` (MCP: `.agents/mcp.json` → `hindsight` = bank `kamatek-crm`, `hindsight-archive` = bank `coding-agent::KamatekCrm`). Kapalıysa `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/start-hindsight.ps1` çalıştır. **Web UI (Control Plane):** `http://localhost:9999` her zaman açık — `start-hindsight.ps1` varsayılan başlatır (`-NoWebUi` ile kapanır); oturum açılış kısayolu + `HindsightAlwaysOn-Watchdog` görevi (10 dk) ayakta tutar (`scripts/register-hindsight-autostart.ps1`).
   - **Görev başı:** kod okumadan/yazmadan önce ilgili modül/sembol/geçmiş hata için `recall` (mimari sorularda `reflect`) — önce `hindsight`, sonra `hindsight-archive`.
   - **Kayıtlı anti-pattern'i tekrarlama;** çelişki varsa diskteki kaynak doğrudur, hafıza notu düzeltilir.
   - **Görev sonu:** çözülen bug, `CS*` hatası, şema/port/UI tuzağı ve modül kararını `retain` ile yaz (şifre/token/connection string ASLA). Dersleri 1 satır `.agents/memory/lessons-learned.md` dosyasına da ekle.
2. **Tek Kaynak Kurallar:** Global kurallar `D:\Kasa\Kasa\N3ON\Kurallar.md` + proje kuralları `D:\Kasa\Kasa\N3ON\Projects\KamatekCrm-Kurallar.md` + statik kapı `scripts\kamatek-guard.ps1`.
3. **4-Adım Protokolü:**
   - Pre-flight doğrulama (`[VERIFIED]` / `[LIKELY]` / `[GUESS]` — tahmini binding/key/kolon yasak).
   - Edge-case first (`null`, boş liste, `0` sayıda kırmızı yok, `CanExecute`, dirty-close, DPI, retry).
   - Cerrahi okuma (`Select-String` ±25 satır; dokunulmayan kodu yeniden biçimlendirme).
   - Kapanış kapısı: `powershell -NoProfile -ExecutionPolicy Bypass -File D:\Antigravity\KamatekCrm\scripts\kamatek-guard.ps1` -> `exit 0`.
4. **Derleme & Kanıt:** `dotnet build` / `dotnet test` / `dotnet run` **YASAK** (derleme Visual Studio'da yapılır). Kanıt = `kamatek-guard.ps1` `exit 0` veya `KamatekCrm.McpServer get_diagnostics`.
5. **Yaratıcılık & Masaüstü ERP Yasası:** Tasarım skill'leri (`frontend-design`, `ui-ux-pro-max`) kalite tabanıdır, yaratıcılık tavanı değil. Varsayılan = **Yerinde Evrim** (3 kova: *Korunan Omurga*, *Görsel/Ergonomi*, *Zenginleştirme*); sıfırdan yeniden yazım yok. Web/mobil stack ve breakpoint önerileri WPF masaüstü iş istasyonuna uygulanmaz.
6. **Araçlar & Dil:** `code-review-graph` MCP yalnızca aktifse önce kullanılır (yoksa `Select-String`); `graphify-out\GRAPH_REPORT.md` asla okunmaz. Yanıtlar ve UI metinleri temiz **Türkçe**, teknik notlar yoğun İngilizce; kimlik `[N3ON]` / kullanıcı `Operator`.
7. **Kod Keşfi:** Tam dosya OKUMA. Önce `python scripts/codemap.py module <slug>` veya `find <kelime>` çalıştır; yalnız dönen aralığı `peek` ile oku.
   - Asla `.codemap/symbols.json` veya `GRAPH_REPORT.md` dosyasını doğrudan okuma.
   - Yeni kritik iş kuralı/akışa `// @anchor: <etiket>` koy.
