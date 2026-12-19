using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace KamatekCrm.Shared.Diagnostics
{
    // @anchor: live-diagnostics-hub
    /// <summary>
    /// Thread-safe, sabit kapasiteli (2000 olay) canlı tanılama merkezi.
    /// Reentrancy koruması, gizli bilgi maskeleme, breadcrumb halkası,
    /// event-storm dedektörü ve AI uyumlu Markdown kopyalama formatlayıcısı içerir.
    /// </summary>
    public sealed class LiveDiagnosticsHub : ILiveDiagnosticsHub
    {
        public const int DefaultCapacity = 2000;
        public const int BreadcrumbCapacity = 25;
        private const int EventStormThreshold = 25;
        private static readonly TimeSpan EventStormWindow = TimeSpan.FromSeconds(2);
        private static readonly TimeSpan EventStormCooldown = TimeSpan.FromSeconds(2);

        private static readonly AsyncLocal<bool> IsInsideHub = new();

        // Gizli bilgi maskeleme desenleri (Password=, Pwd=, Token, Bearer, --dbpass, URI şifresi)
        private static readonly Regex KeyValueSecretRegex = new(
            @"(?i)\b(Password|Pwd|Pass|Token|AccessToken|RefreshToken|ApiKey|Secret)\s*([=:])\s*([^;\s,\r\n""']+)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex BearerTokenRegex = new(
            @"(?i)\b(Bearer)\s+([A-Za-z0-9\-._~+/]+=*)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex CliDbPassRegex = new(
            @"(?i)(--dbpass(?:\s*=|\s+))([^\s""']+|""[^""]*""|'[^']*')",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex PostgresUriPasswordRegex = new(
            @"(?i)(postgres(?:ql)?://[^:/\s@]+:)([^@\s]+)(@)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static LiveDiagnosticsHub Instance { get; } = new(DefaultCapacity);

        private readonly object _sync = new();
        private readonly DiagnosticEvent[] _ring;
        private readonly DiagnosticBreadcrumb[] _breadcrumbs;
        private readonly Queue<(DateTime TimestampUtc, string Scope)> _workstationEventWindow = new();

        private int _ringHead;
        private int _ringCount;
        private int _breadcrumbHead;
        private int _breadcrumbCount;
        private long _nextId;

        private string _activeScreen = "Startup";
        private double _lastUiLagMs;
        private double _maxUiLagMs;
        private volatile bool _isPaused;
        private DateTime _lastEventStormAlertUtc = DateTime.MinValue;

        public LiveDiagnosticsHub(int capacity = DefaultCapacity)
        {
            if (capacity < 64) capacity = 64;
            _ring = new DiagnosticEvent[capacity];
            _breadcrumbs = new DiagnosticBreadcrumb[BreadcrumbCapacity];
        }

        public bool IsPaused
        {
            get => _isPaused;
            set => _isPaused = value;
        }

        public string ActiveScreen
        {
            get
            {
                lock (_sync)
                {
                    return _activeScreen;
                }
            }
        }

        public double LastUiLagMs
        {
            get
            {
                lock (_sync)
                {
                    return _lastUiLagMs;
                }
            }
        }

        public event Action<DiagnosticEvent>? EventRecorded;

        public IDisposable SuppressScope()
        {
            var previous = IsInsideHub.Value;
            IsInsideHub.Value = true;
            return new RestoreScope(previous);
        }

        public void SetActiveScreen(string screenName, string? displayTitle = null)
        {
            if (string.IsNullOrWhiteSpace(screenName)) return;

            var cleanName = screenName.Trim();
            var label = string.IsNullOrWhiteSpace(displayTitle)
                ? cleanName
                : $"{cleanName} ({displayTitle.Trim()})";

            bool changed;
            lock (_sync)
            {
                changed = !string.Equals(_activeScreen, label, StringComparison.Ordinal);
                _activeScreen = label;
            }

            if (changed)
            {
                RecordBreadcrumb("ScreenChanged", $"Aktif ekran: {label}", "Navigation");
            }
        }

        public void RecordBreadcrumb(string action, string? detail = null, string? sourceModule = null)
        {
            if (IsInsideHub.Value) return;

            var nowUtc = DateTime.UtcNow;
            var safeAction = ScrubSecrets(action) ?? "Action";
            var safeDetail = ScrubSecrets(detail) ?? string.Empty;

            lock (_sync)
            {
                var crumb = new DiagnosticBreadcrumb(nowUtc, _activeScreen, safeAction, safeDetail);
                _breadcrumbs[_breadcrumbHead] = crumb;
                _breadcrumbHead = (_breadcrumbHead + 1) % _breadcrumbs.Length;
                if (_breadcrumbCount < _breadcrumbs.Length)
                {
                    _breadcrumbCount++;
                }
            }

            if (!_isPaused)
            {
                Publish(
                    DiagnosticSeverity.Info,
                    DiagnosticCategory.Breadcrumb,
                    string.IsNullOrWhiteSpace(sourceModule) ? "Shell" : sourceModule,
                    safeAction,
                    string.IsNullOrWhiteSpace(safeDetail) ? safeAction : safeDetail);
            }
        }

        public void RecordWorkstationEvent(string scope, int? entityId = null)
        {
            if (IsInsideHub.Value) return;

            var nowUtc = DateTime.UtcNow;
            var safeScope = string.IsNullOrWhiteSpace(scope) ? "Unknown" : scope.Trim();

            bool triggerStorm = false;
            int stormCount = 0;
            string topScopes = string.Empty;

            lock (_sync)
            {
                _workstationEventWindow.Enqueue((nowUtc, safeScope));
                var cutoff = nowUtc - EventStormWindow;
                while (_workstationEventWindow.Count > 0 && _workstationEventWindow.Peek().TimestampUtc < cutoff)
                {
                    _workstationEventWindow.Dequeue();
                }

                if (_workstationEventWindow.Count > EventStormThreshold &&
                    (nowUtc - _lastEventStormAlertUtc) >= EventStormCooldown)
                {
                    _lastEventStormAlertUtc = nowUtc;
                    triggerStorm = true;
                    stormCount = _workstationEventWindow.Count;
                    topScopes = string.Join(
                        ", ",
                        _workstationEventWindow
                            .GroupBy(x => x.Scope, StringComparer.OrdinalIgnoreCase)
                            .OrderByDescending(g => g.Count())
                            .Take(4)
                            .Select(g => $"{g.Key}×{g.Count()}"));
                }
            }

            if (triggerStorm)
            {
                Publish(
                    DiagnosticSeverity.Warn,
                    DiagnosticCategory.EventStorm,
                    "EventAggregator",
                    $"Olay Fırtınası ({stormCount} olay / 2 sn)",
                    $"Son 2 saniyede {stormCount} adet WorkstationDataChangedEvent yayınlandı ({topScopes}).",
                    $"Eşik: >{EventStormThreshold} olay / 2s\nDağılım: {topScopes}\nSon kapsam: {safeScope} (EntityId={entityId?.ToString(CultureInfo.InvariantCulture) ?? "—"})",
                    $"WorkstationDataChangedEvent:{safeScope}");
            }
        }

        public void UpdateUiLag(double lagMs)
        {
            if (double.IsNaN(lagMs) || double.IsInfinity(lagMs) || lagMs < 0) return;

            lock (_sync)
            {
                _lastUiLagMs = lagMs;
                if (lagMs > _maxUiLagMs)
                {
                    _maxUiLagMs = lagMs;
                }
            }
        }

        public DiagnosticEvent? Publish(
            DiagnosticSeverity severity,
            DiagnosticCategory category,
            string sourceModule,
            string title,
            string summary,
            string? detailText = null,
            string? sqlOrBindingPath = null,
            double? durationMs = null,
            string? correlationId = null)
        {
            if (IsInsideHub.Value) return null;
            if (_isPaused && severity < DiagnosticSeverity.Critical) return null;

            IsInsideHub.Value = true;
            try
            {
                string currentScreen;
                long id;
                DiagnosticEvent ev;

                lock (_sync)
                {
                    currentScreen = _activeScreen;
                    id = ++_nextId;
                    ev = new DiagnosticEvent
                    {
                        Id = id,
                        TimestampUtc = DateTime.UtcNow,
                        Severity = severity,
                        Category = category,
                        SourceModule = string.IsNullOrWhiteSpace(sourceModule) ? "App" : sourceModule.Trim(),
                        ActiveScreen = currentScreen,
                        Title = Truncate(ScrubSecrets(title) ?? string.Empty, 240),
                        Summary = Truncate(ScrubSecrets(summary) ?? string.Empty, 600),
                        DetailText = Truncate(ScrubSecrets(detailText) ?? string.Empty, 12000),
                        SqlOrBindingPath = Truncate(ScrubSecrets(sqlOrBindingPath) ?? string.Empty, 2000),
                        DurationMs = durationMs,
                        CorrelationId = string.IsNullOrWhiteSpace(correlationId)
                            ? id.ToString("X6", CultureInfo.InvariantCulture)
                            : correlationId.Trim()
                    };

                    _ring[_ringHead] = ev;
                    _ringHead = (_ringHead + 1) % _ring.Length;
                    if (_ringCount < _ring.Length)
                    {
                        _ringCount++;
                    }
                }

                var handlers = EventRecorded;
                if (handlers != null)
                {
                    try
                    {
                        handlers.Invoke(ev);
                    }
                    catch
                    {
                        // Tanılama abonesi asla uygulamayı çökertmemeli
                    }
                }

                return ev;
            }
            finally
            {
                IsInsideHub.Value = false;
            }
        }

        public IReadOnlyList<DiagnosticEvent> GetEventsSnapshot()
        {
            lock (_sync)
            {
                if (_ringCount == 0) return Array.Empty<DiagnosticEvent>();

                var result = new DiagnosticEvent[_ringCount];
                int start = _ringCount < _ring.Length ? 0 : _ringHead;
                for (int i = 0; i < _ringCount; i++)
                {
                    result[i] = _ring[(start + i) % _ring.Length];
                }

                return result;
            }
        }

        public IReadOnlyList<DiagnosticBreadcrumb> GetBreadcrumbsSnapshot()
        {
            lock (_sync)
            {
                if (_breadcrumbCount == 0) return Array.Empty<DiagnosticBreadcrumb>();

                var result = new DiagnosticBreadcrumb[_breadcrumbCount];
                int start = _breadcrumbCount < _breadcrumbs.Length ? 0 : _breadcrumbHead;
                for (int i = 0; i < _breadcrumbCount; i++)
                {
                    result[i] = _breadcrumbs[(start + i) % _breadcrumbs.Length];
                }

                return result;
            }
        }

        public LiveHealthSnapshot GetHealthSnapshot()
        {
            double memoryMb = 0;
            int threadCount = 0;
            try
            {
                using var process = Process.GetCurrentProcess();
                memoryMb = Math.Round(process.WorkingSet64 / (1024d * 1024d), 1);
                threadCount = process.Threads.Count;
            }
            catch
            {
                // Erişim kısıtı varsa 0 bırak
            }

            lock (_sync)
            {
                int critical = 0, error = 0, warn = 0, slowSql = 0, binding = 0, freeze = 0, storm = 0;
                int start = _ringCount < _ring.Length ? 0 : _ringHead;
                for (int i = 0; i < _ringCount; i++)
                {
                    var item = _ring[(start + i) % _ring.Length];
                    switch (item.Severity)
                    {
                        case DiagnosticSeverity.Critical: critical++; break;
                        case DiagnosticSeverity.Error: error++; break;
                        case DiagnosticSeverity.Warn: warn++; break;
                    }

                    switch (item.Category)
                    {
                        case DiagnosticCategory.SlowSql:
                        case DiagnosticCategory.NPlusOne:
                            slowSql++;
                            break;
                        case DiagnosticCategory.Binding:
                            binding++;
                            break;
                        case DiagnosticCategory.UiFreeze:
                            freeze++;
                            break;
                        case DiagnosticCategory.EventStorm:
                            storm++;
                            break;
                    }
                }

                return new LiveHealthSnapshot(
                    Math.Round(_lastUiLagMs, 1),
                    Math.Round(_maxUiLagMs, 1),
                    memoryMb,
                    threadCount,
                    _activeScreen,
                    _ringCount,
                    critical,
                    error,
                    warn,
                    slowSql,
                    binding,
                    freeze,
                    storm,
                    _isPaused);
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                Array.Clear(_ring, 0, _ring.Length);
                _ringHead = 0;
                _ringCount = 0;
                _maxUiLagMs = _lastUiLagMs;
            }
        }

        public string FormatForAiBugReport(DiagnosticEvent ev)
        {
            ArgumentNullException.ThrowIfNull(ev);

            var health = GetHealthSnapshot();
            var breadcrumbs = GetBreadcrumbsSnapshot();
            var events = GetEventsSnapshot();

            var lastBreadcrumbs = breadcrumbs
                .Skip(Math.Max(0, breadcrumbs.Count - 5))
                .ToList();

            var relatedSqlOrBinding = events
                .Where(e => e.Id != ev.Id &&
                            (e.Category == DiagnosticCategory.Sql ||
                             e.Category == DiagnosticCategory.SlowSql ||
                             e.Category == DiagnosticCategory.NPlusOne ||
                             e.Category == DiagnosticCategory.Binding))
                .TakeLast(3)
                .ToList();

            var sb = new StringBuilder(2048);
            sb.AppendLine("# KamatekCRM Canlı Teşhis Raporu (AI Bug Context)");
            sb.AppendLine();
            sb.AppendLine("## Olay Özeti");
            sb.AppendLine($"- **Zaman (Yerel):** {ev.TimestampUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss.fff}");
            sb.AppendLine($"- **Seviye / Kategori:** `{ev.Severity}` / `{ev.Category}`");
            sb.AppendLine($"- **Modül:** `{ev.SourceModule}`");
            sb.AppendLine($"- **Aktif Ekran:** `{ev.ActiveScreen}`");
            sb.AppendLine($"- **Korelasyon ID:** `{ev.CorrelationId}`");
            if (ev.DurationMs.HasValue)
            {
                sb.AppendLine($"- **Süre:** `{ev.DurationMs.Value:0.##} ms`");
            }
            sb.AppendLine($"- **Sistem Anlık:** RAM `{health.MemoryMb:0.0} MB` | Thread `{health.ThreadCount}` | UI Gecikme `{health.LastUiLagMs:0.#} ms` (Maks `{health.MaxUiLagMs:0.#} ms`)");
            sb.AppendLine();
            sb.AppendLine($"**Başlık:** {ev.Title}");
            sb.AppendLine($"**Özet:** {ev.Summary}");

            if (!string.IsNullOrWhiteSpace(ev.SqlOrBindingPath))
            {
                sb.AppendLine();
                sb.AppendLine("## SQL / Binding Yolu");
                sb.AppendLine("```text");
                sb.AppendLine(ev.SqlOrBindingPath);
                sb.AppendLine("```");
            }

            if (!string.IsNullOrWhiteSpace(ev.DetailText))
            {
                sb.AppendLine();
                sb.AppendLine("## Detay / Stack Trace");
                sb.AppendLine("```text");
                sb.AppendLine(ev.DetailText);
                sb.AppendLine("```");
            }

            sb.AppendLine();
            sb.AppendLine("## Son 5 Breadcrumb");
            if (lastBreadcrumbs.Count == 0)
            {
                sb.AppendLine("- (Kayıt yok)");
            }
            else
            {
                foreach (var b in lastBreadcrumbs)
                {
                    sb.AppendLine($"- `{b.TimestampUtc.ToLocalTime():HH:mm:ss.fff}` [{b.Screen}] **{b.Action}** — {b.Detail}");
                }
            }

            sb.AppendLine();
            sb.AppendLine("## Son 3 SQL / Binding Olayı");
            if (relatedSqlOrBinding.Count == 0)
            {
                sb.AppendLine("- (Kayıt yok)");
            }
            else
            {
                foreach (var r in relatedSqlOrBinding)
                {
                    var dur = r.DurationMs.HasValue ? $" ({r.DurationMs.Value:0} ms)" : string.Empty;
                    sb.AppendLine($"- `{r.TimestampUtc.ToLocalTime():HH:mm:ss.fff}` [{r.Severity}/{r.Category}]{dur} `{r.ActiveScreen}` — {r.Summary}");
                    if (!string.IsNullOrWhiteSpace(r.SqlOrBindingPath))
                    {
                        sb.AppendLine($"  - Yol/SQL: `{Truncate(r.SqlOrBindingPath.Replace('\r', ' ').Replace('\n', ' '), 240)}`");
                    }
                }
            }

            return ScrubSecrets(sb.ToString()) ?? string.Empty;
        }

        public string FormatBatchForClipboard(IEnumerable<DiagnosticEvent> events, string? filterDescription = null)
        {
            ArgumentNullException.ThrowIfNull(events);

            var list = events.ToList();
            var health = GetHealthSnapshot();

            var sb = new StringBuilder(4096);
            sb.AppendLine("# KamatekCRM Tanılama Log Paketi");
            sb.AppendLine($"- **Dışa Aktarım (Yerel):** {DateTime.UtcNow.ToLocalTime():yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($"- **Filtre:** {(string.IsNullOrWhiteSpace(filterDescription) ? "Tümü" : filterDescription)}");
            sb.AppendLine($"- **Kayıt Sayısı:** {list.Count}");
            sb.AppendLine($"- **Sistem:** Aktif Ekran `{health.ActiveScreen}` | RAM `{health.MemoryMb:0.0} MB` | UI Gecikme `{health.LastUiLagMs:0.#} ms`");
            sb.AppendLine();

            if (list.Count == 0)
            {
                sb.AppendLine("_Seçili filtre için kayıt bulunamadı._");
                return sb.ToString();
            }

            sb.AppendLine("| Saat | Seviye | Kategori | Ekran | Süre | Özet |");
            sb.AppendLine("| --- | --- | --- | --- | --- | --- |");
            foreach (var ev in list)
            {
                var summary = ev.Summary.Replace("|", "\\|").Replace('\r', ' ').Replace('\n', ' ');
                sb.AppendLine($"| {ev.TimestampUtc.ToLocalTime():HH:mm:ss.fff} | {ev.Severity} | {ev.Category} | {ev.ActiveScreen} | {ev.DurationDisplay} | {Truncate(summary, 180)} |");
            }

            var detailed = list.Where(e =>
                e.Severity >= DiagnosticSeverity.Warn ||
                !string.IsNullOrWhiteSpace(e.DetailText) ||
                !string.IsNullOrWhiteSpace(e.SqlOrBindingPath)).ToList();

            if (detailed.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("## Ayrıntılar");
                foreach (var ev in detailed)
                {
                    sb.AppendLine($"### [{ev.TimestampUtc.ToLocalTime():HH:mm:ss.fff}] {ev.Severity}/{ev.Category} — {ev.Title}");
                    sb.AppendLine($"- Modül: `{ev.SourceModule}` | Ekran: `{ev.ActiveScreen}` | Süre: `{ev.DurationDisplay}`");
                    if (!string.IsNullOrWhiteSpace(ev.SqlOrBindingPath))
                    {
                        sb.AppendLine("```text");
                        sb.AppendLine(ev.SqlOrBindingPath);
                        sb.AppendLine("```");
                    }
                    if (!string.IsNullOrWhiteSpace(ev.DetailText))
                    {
                        sb.AppendLine("```text");
                        sb.AppendLine(ev.DetailText);
                        sb.AppendLine("```");
                    }
                }
            }

            return ScrubSecrets(sb.ToString()) ?? string.Empty;
        }

        public static string? ScrubSecrets(string? input)
        {
            if (string.IsNullOrEmpty(input)) return input;

            var result = KeyValueSecretRegex.Replace(input, "$1$2***");
            result = BearerTokenRegex.Replace(result, "$1 ***");
            result = CliDbPassRegex.Replace(result, "$1***");
            result = PostgresUriPasswordRegex.Replace(result, "$1***$3");
            return result;
        }

        public static string FormatExceptionChain(Exception? ex)
        {
            if (ex == null) return string.Empty;

            var sb = new StringBuilder(1024);
            var current = ex;
            int depth = 0;
            while (current != null && depth < 8)
            {
                if (depth > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine($"--- InnerException #{depth} ---");
                }

                sb.AppendLine($"{current.GetType().FullName}: {current.Message}");
                if (!string.IsNullOrWhiteSpace(current.StackTrace))
                {
                    sb.AppendLine(current.StackTrace);
                }

                current = current.InnerException;
                depth++;
            }

            return ScrubSecrets(sb.ToString()) ?? string.Empty;
        }

        private static string Truncate(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxLength) return value;
            return value[..maxLength] + "…";
        }

        private sealed class RestoreScope : IDisposable
        {
            private readonly bool _previous;
            private bool _disposed;

            public RestoreScope(bool previous)
            {
                _previous = previous;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                IsInsideHub.Value = _previous;
            }
        }
    }
}
