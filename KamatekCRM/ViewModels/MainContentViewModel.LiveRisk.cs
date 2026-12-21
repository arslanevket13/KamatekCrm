using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Services.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Canlı Risk Rozeti &amp; Proaktif Uyarı Toplayıcı (P1A).
    /// 60 sn periyodik kontrol + 500 ms event debounce ile WorkspaceTabEngine.LiveRiskCount günceller.
    /// </summary>
    // @anchor: main-content-live-risk-monitor
    public partial class MainContentViewModel : IDisposable
    {
        private DispatcherTimer? _liveRiskTimer;
        private CancellationTokenSource? _liveRiskDebounceCts;
        private bool _liveRiskDisposed;
        private int _isRefreshingLiveRisk;

        private void InitializeLiveRiskMonitor()
        {
            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationChangedForLiveRisk);

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is not null)
            {
                _liveRiskTimer = new DispatcherTimer(TimeSpan.FromSeconds(60), DispatcherPriority.Background, (_, _) =>
                {
                    RefreshLiveRiskCountAsync().SafeFireAndForget("MainContentViewModel.LiveRiskTimer");
                }, dispatcher);
                _liveRiskTimer.Start();
            }

            RefreshLiveRiskCountAsync().SafeFireAndForget("MainContentViewModel.InitialLiveRisk");
        }

        private void OnWorkstationChangedForLiveRisk(WorkstationDataChangedEvent evt)
        {
            if (_liveRiskDisposed) return;

            _liveRiskDebounceCts?.Cancel();
            _liveRiskDebounceCts?.Dispose();
            _liveRiskDebounceCts = new CancellationTokenSource();
            var ct = _liveRiskDebounceCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(500, ct);
                    if (_liveRiskDisposed || ct.IsCancellationRequested) return;
                    await RefreshLiveRiskCountAsync();
                }
                catch (OperationCanceledException)
                {
                    // Beklenen debounce iptali.
                }
            }, ct);
        }

        private async Task RefreshLiveRiskCountAsync()
        {
            if (_liveRiskDisposed) return;
            if (Interlocked.Exchange(ref _isRefreshingLiveRisk, 1) == 1) return;

            try
            {
                int totalRisk = 0;

                // 1. Bildirim servisi
                try
                {
                    if (_notificationService is not null)
                    {
                        var notifications = await _notificationService.GetNotificationsAsync();
                        if (notifications is not null)
                            totalRisk += notifications.Count;
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "LiveRisk notification count skipped.");
                }

                // 2. Proaktif akıllı uyarı motoru
                try
                {
                    var alertEngine = _serviceProvider?.GetService<ISmartAlertEngine>();
                    if (alertEngine is not null)
                    {
                        var alertRes = await alertEngine.EvaluateProactiveAlertsAsync();
                        if (alertRes.IsSuccess && alertRes.Value is not null)
                            totalRisk += alertRes.Value.Count;
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "LiveRisk smart alert count skipped.");
                }

                // 3. Tedarikçi geciken hatırlatıcı / bekleyen RMA nabzı
                try
                {
                    var supplier360 = _serviceProvider?.GetService<ISupplier360Service>();
                    if (supplier360 is not null)
                    {
                        var pulseRes = await supplier360.GetSupplierPulseForAgendaAsync(upcomingDays: 3, topTake: 5);
                        if (pulseRes.IsSuccess && pulseRes.Value is not null)
                            totalRisk += pulseRes.Value.OverdueRemindersCount + pulseRes.Value.StaleRmaCount;
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "LiveRisk supplier pulse skipped.");
                }

                // 4. Yedekleme eskimesi (>24s) ve düşük disk (<5 GB)
                try
                {
                    var healthSvc = _serviceProvider?.GetService<ISystemHealthService>();
                    if (healthSvc is not null)
                    {
                        var snap = await healthSvc.GetSystemHealthSnapshotAsync();
                        if (snap.IsSuccess && snap.Value is not null)
                        {
                            if (snap.Value.IsBackupStale) totalRisk++;
                            if (snap.Value.IsLowDiskSpace) totalRisk++;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "LiveRisk health check skipped.");
                }

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is not null && !dispatcher.CheckAccess())
                {
                    await dispatcher.InvokeAsync(() => WorkspaceTabEngine.Instance.LiveRiskCount = totalRisk);
                }
                else
                {
                    WorkspaceTabEngine.Instance.LiveRiskCount = totalRisk;
                }
            }
            finally
            {
                Interlocked.Exchange(ref _isRefreshingLiveRisk, 0);
            }
        }

        public void Dispose()
        {
            if (_liveRiskDisposed) return;
            _liveRiskDisposed = true;
            _liveRiskTimer?.Stop();
            _liveRiskTimer = null;
            _liveRiskDebounceCts?.Cancel();
            _liveRiskDebounceCts?.Dispose();
            EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationChangedForLiveRisk);
        }
    }
}
