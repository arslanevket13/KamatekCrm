using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using KamatekCrm.Shared.Diagnostics;

namespace KamatekCrm.Diagnostics
{
    // @anchor: ui-thread-watchdog
    /// <summary>
    /// Arka plan iş parçacığından her 250ms'de bir UI Dispatcher'a nabız göndererek
    /// UI donmalarını (>=500ms Warn, >=2000ms Critical) tespit eder.
    /// </summary>
    public sealed class UiThreadWatchdog : IDisposable
    {
        private const int ProbeIntervalMs = 250;
        private const double WarnLagThresholdMs = 500.0;
        private const double CriticalLagThresholdMs = 2000.0;
        private const int CriticalWaitTimeoutMs = 2050;
        private static readonly TimeSpan AlertCooldown = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan StartupGracePeriod = TimeSpan.FromSeconds(6);

        private readonly Dispatcher _dispatcher;
        private readonly ILiveDiagnosticsHub _hub;
        private readonly CancellationTokenSource _cts = new();
        private readonly Thread _workerThread;
        private DateTime _startedAtUtc = DateTime.UtcNow;
        private DateTime _lastAlertUtc = DateTime.MinValue;
        private bool _disposed;

        public UiThreadWatchdog(Dispatcher dispatcher, ILiveDiagnosticsHub? hub = null)
        {
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _hub = hub ?? LiveDiagnosticsHub.Instance;

            _workerThread = new Thread(RunLoop)
            {
                IsBackground = true,
                Name = "KamatekCrm.UiThreadWatchdog",
                Priority = ThreadPriority.BelowNormal
            };
        }

        public void Start()
        {
            if (_disposed || _workerThread.IsAlive) return;
            _startedAtUtc = DateTime.UtcNow;
            _workerThread.Start();
        }

        private void RunLoop()
        {
            var token = _cts.Token;
            using var pingDone = new ManualResetEventSlim(false);
            var sw = new Stopwatch();

            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
                    {
                        break;
                    }

                    pingDone.Reset();
                    sw.Restart();

                    _dispatcher.BeginInvoke(
                        DispatcherPriority.Normal,
                        new Action(() =>
                        {
                            try
                            {
                                pingDone.Set();
                            }
                            catch (ObjectDisposedException)
                            {
                                // Kapanış sırasında yoksay
                            }
                        }));

                    bool signaled = pingDone.Wait(CriticalWaitTimeoutMs, token);
                    sw.Stop();

                    double elapsedMs = sw.Elapsed.TotalMilliseconds;
                    _hub.UpdateUiLag(elapsedMs);

                    // Soğuk başlangıç (JIT / XAML sözlükleri / EF Core ilk yükleme) sırasında sahte Critical/UiFreeze alarmını bastır.
                    bool inStartupGrace = (DateTime.UtcNow - _startedAtUtc) < StartupGracePeriod;
                    if (!inStartupGrace)
                    {
                        if (!signaled || elapsedMs >= CriticalLagThresholdMs)
                        {
                            EmitFreezeEvent(DiagnosticSeverity.Critical, elapsedMs, !signaled);
                        }
                        else if (elapsedMs >= WarnLagThresholdMs)
                        {
                            EmitFreezeEvent(DiagnosticSeverity.Warn, elapsedMs, timedOut: false);
                        }
                    }

                    if (!token.IsCancellationRequested)
                    {
                        token.WaitHandle.WaitOne(ProbeIntervalMs);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"UiThreadWatchdog probe error: {ex.Message}");
                    if (token.WaitHandle.WaitOne(1000))
                    {
                        break;
                    }
                }
            }
        }

        private void EmitFreezeEvent(DiagnosticSeverity severity, double elapsedMs, bool timedOut)
        {
            var nowUtc = DateTime.UtcNow;
            if ((nowUtc - _lastAlertUtc) < AlertCooldown && severity < DiagnosticSeverity.Critical)
            {
                return;
            }

            if ((nowUtc - _lastAlertUtc) < TimeSpan.FromSeconds(5) && severity == DiagnosticSeverity.Critical)
            {
                return;
            }

            _lastAlertUtc = nowUtc;

            var health = _hub.GetHealthSnapshot();
            var lastBreadcrumb = _hub.GetBreadcrumbsSnapshot().LastOrDefault();
            var crumbText = lastBreadcrumb != null
                ? $"{lastBreadcrumb.TimestampUtc.ToLocalTime():HH:mm:ss.fff} [{lastBreadcrumb.Screen}] {lastBreadcrumb.Action} — {lastBreadcrumb.Detail}"
                : "(Breadcrumb yok)";

            var title = severity == DiagnosticSeverity.Critical
                ? $"Olası Deadlock / Algoritma Kilidi ({elapsedMs:0} ms)"
                : $"UI Donması Algılandı ({elapsedMs:0} ms)";

            var summary = timedOut
                ? $"UI iş parçacığı {elapsedMs:0} ms boyunca yanıt vermedi. Aktif ekran: {health.ActiveScreen}"
                : $"UI Dispatcher yanıt süresi {elapsedMs:0} ms. Aktif ekran: {health.ActiveScreen}";

            var detail =
                $"Gecikme: {elapsedMs:0.#} ms (Zaman aşımı: {(timedOut ? "Evet" : "Hayır")})\n" +
                $"Aktif Ekran: {health.ActiveScreen}\n" +
                $"Son Breadcrumb: {crumbText}\n" +
                $"Bellek (WorkingSet): {health.MemoryMb:0.0} MB\n" +
                $"İş Parçacığı Sayısı: {health.ThreadCount}";

            _hub.Publish(
                severity,
                DiagnosticCategory.UiFreeze,
                "UiThreadWatchdog",
                title,
                summary,
                detailText: detail,
                durationMs: elapsedMs);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                _cts.Cancel();
            }
            catch
            {
                // Yoksay
            }

            try
            {
                if (_workerThread.IsAlive)
                {
                    _workerThread.Join(500);
                }
            }
            catch
            {
                // Yoksay
            }

            _cts.Dispose();
        }
    }
}
