# KamatekCRM — N3ON Pointer & Execution Contract

1. **Açılış / Kapanış:** Oturum başında `python D:\Kasa\Kasa\scripts\n3on_brain.py context --repo D:\Antigravity\KamatekCrm` çalıştır (`--mode eco` düşük bütçe için); oturumu `/kapat` ile kapat.
2. **Tek Kaynak Kurallar:** Global kurallar `D:\Kasa\Kasa\N3ON\Kurallar.md` + proje kuralları `D:\Kasa\Kasa\N3ON\Projects\KamatekCrm-Kurallar.md` + statik kapı `scripts\kamatek-guard.ps1`.
3. **4-Adım Protokolü:**
   - Pre-flight doğrulama (`[VERIFIED]` / `[LIKELY]` / `[GUESS]` — tahmini binding/key/kolon yasak).
   - Edge-case first (`null`, boş liste, `0` sayıda kırmızı yok, `CanExecute`, dirty-close, DPI, retry).
   - Cerrahi okuma (`Select-String` ±25 satır; dokunulmayan kodu yeniden biçimlendirme).
   - Kapanış kapısı: `powershell -NoProfile -ExecutionPolicy Bypass -File D:\Antigravity\KamatekCrm\scripts\kamatek-guard.ps1` -> `exit 0`.
4. **Derleme & Kanıt:** `dotnet build` / `dotnet test` / `dotnet run` **YASAK** (derleme Visual Studio'da yapılır). Kanıt = `kamatek-guard.ps1` `exit 0` veya `KamatekCrm.McpServer get_diagnostics`.
5. **Yaratıcılık & Masaüstü ERP Yasası:** Tasarım skill'leri (`frontend-design`, `ui-ux-pro-max`) kalite tabanıdır, yaratıcılık tavanı değil. Varsayılan = **Yerinde Evrim** (3 kova: *Korunan Omurga*, *Görsel/Ergonomi*, *Zenginleştirme*); sıfırdan yeniden yazım yok. Web/mobil stack ve breakpoint önerileri WPF masaüstü iş istasyonuna uygulanmaz.
6. **Araçlar & Dil:** `code-review-graph` MCP yalnızca aktifse önce kullanılır (yoksa `Select-String`); `graphify-out\GRAPH_REPORT.md` asla okunmaz. Yanıtlar ve UI metinleri temiz **Türkçe**, teknik notlar yoğun İngilizce; kimlik `[N3ON]` / kullanıcı `Operator`.
