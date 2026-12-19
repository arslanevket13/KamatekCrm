using System;
using System.Windows;
using KamatekCrm.Services;
using KamatekCrm.Shared.Diagnostics;

namespace KamatekCrm.Diagnostics
{
    // @anchor: live-diagnostics-sensor-host
    /// <summary>
    /// Canlı tanılama sensörlerinin (Exception, Binding, UI Watchdog, Event-Storm) yaşam döngüsünü
    /// tek noktadan başlatır ve uygulama kapanışında temiz şekilde sonlandırır.
    /// </summary>
    public sealed class LiveDiagnosticsSensorHost : IDisposable
    {
        private readonly ILiveDiagnosticsHub _hub;
        private readonly GlobalExceptionMonitor _exceptionMonitor;
        private readonly WpfBindingTraceMonitor _bindingMonitor;
        private UiThreadWatchdog? _uiWatchdog;
        private IDisposable? _workstationEventSubscription;
        private bool _started;
        private bool _disposed;

        public LiveDiagnosticsSensorHost(ILiveDiagnosticsHub? hub = null)
        {
            _hub = hub ?? LiveDiagnosticsHub.Instance;
            _exceptionMonitor = new GlobalExceptionMonitor(_hub);
            _bindingMonitor = new WpfBindingTraceMonitor(_hub);
        }

        public void Start(Application application)
        {
            if (_started || _disposed) return;
            _started = true;

            _exceptionMonitor.Attach(application);
            _bindingMonitor.Attach();

            _workstationEventSubscription = EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(ev =>
            {
                _hub.RecordWorkstationEvent(ev.Scope, ev.EntityId);
            });

            if (application.Dispatcher != null)
            {
                _uiWatchdog = new UiThreadWatchdog(application.Dispatcher, _hub);
                _uiWatchdog.Start();
            }

            _hub.Publish(
                DiagnosticSeverity.Info,
                DiagnosticCategory.System,
                "LiveDiagnostics",
                "Canlı Tanılama Sensörleri Aktif",
                "Exception, WPF Binding, EF Core SQL/N+1, UI Watchdog ve Event-Storm sensörleri başlatıldı.");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            SafeDispose(_uiWatchdog, nameof(UiThreadWatchdog));
            SafeDispose(_workstationEventSubscription, "WorkstationEventSubscription");
            SafeDispose(_bindingMonitor, nameof(WpfBindingTraceMonitor));
            SafeDispose(_exceptionMonitor, nameof(GlobalExceptionMonitor));
        }

        private static void SafeDispose(IDisposable? disposable, string name)
        {
            if (disposable == null) return;
            try
            {
                disposable.Dispose();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LiveDiagnosticsSensorHost dispose warning ({name}): {ex.Message}");
            }
        }
    }
}
