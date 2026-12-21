using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services.LanSync;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Ağ &amp; Sunucu Yönetimi — Canlı LAN Senkron (PostgreSQL LISTEN/NOTIFY) tanılama paneli (P3B).
    /// </summary>
    // @anchor: network-settings-lan-sync-p3b
    public partial class NetworkSettingsViewModel
    {
        private string _lanSyncStatusText = "Bekleniyor";
        private string _lanSyncInstanceIdText = "-";
        private string _lanSyncCountersText = "0 / 0";
        private string _lanSyncLastSignalText = "-";
        private string _lanSyncFeedback = string.Empty;

        public string LanSyncStatusText { get => _lanSyncStatusText; private set => SetProperty(ref _lanSyncStatusText, value); }
        public string LanSyncInstanceIdText { get => _lanSyncInstanceIdText; private set => SetProperty(ref _lanSyncInstanceIdText, value); }
        public string LanSyncCountersText { get => _lanSyncCountersText; private set => SetProperty(ref _lanSyncCountersText, value); }
        public string LanSyncLastSignalText { get => _lanSyncLastSignalText; private set => SetProperty(ref _lanSyncLastSignalText, value); }
        public string LanSyncFeedback { get => _lanSyncFeedback; private set => SetProperty(ref _lanSyncFeedback, value); }

        private IPostgresLanSyncService? ResolveLanSyncService() =>
            App.ServiceProvider?.GetService<IPostgresLanSyncService>();

        private void InitializeLanSyncDiagnostics()
        {
            var svc = ResolveLanSyncService();
            if (svc is null) return;
            ApplyLanSyncSnapshot(svc.CurrentStatus);
            svc.StatusChanged += OnLanSyncStatusChanged;
        }

        private void OnLanSyncStatusChanged(LanSyncStatusSnapshot snapshot)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is not null && !dispatcher.CheckAccess())
                dispatcher.BeginInvoke(() => ApplyLanSyncSnapshot(snapshot));
            else
                ApplyLanSyncSnapshot(snapshot);
        }

        private void ApplyLanSyncSnapshot(LanSyncStatusSnapshot s)
        {
            LanSyncStatusText = s.State switch
            {
                LanSyncState.Connected => "Bağlı (Canlı)",
                LanSyncState.Reconnecting => "Yeniden bağlanıyor",
                LanSyncState.LocalOnly => "Yalnızca Yerel",
                _ => "Kapalı"
            };
            LanSyncInstanceIdText = s.InstanceId;
            LanSyncCountersText = $"{s.SentCount} gönderilen / {s.ReceivedCount} alınan";
            LanSyncLastSignalText = s.LastSignalAtUtc.HasValue
                ? s.LastSignalAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss")
                : "-";
        }

        [RelayCommand(CanExecute = nameof(CanExecuteSettingsAction))]
        private async Task SendLanSyncTestPingAsync()
        {
            var svc = ResolveLanSyncService();
            if (svc is null)
            {
                LanSyncFeedback = "LAN senkron servisi kullanılamıyor.";
                return;
            }

            var ok = await svc.SendTestPingAsync();
            ApplyLanSyncSnapshot(svc.CurrentStatus);
            LanSyncFeedback = ok
                ? "Test sinyali gönderildi — LAN'daki diğer PC'ler anlık alır."
                : "Test sinyali gönderilemedi (PostgreSQL bağlantısını kontrol edin).";
        }

        [RelayCommand(CanExecute = nameof(CanExecuteSettingsAction))]
        private async Task ReconnectLanSyncAsync()
        {
            var svc = ResolveLanSyncService();
            if (svc is null)
            {
                LanSyncFeedback = "LAN senkron servisi kullanılamıyor.";
                return;
            }

            await svc.ReconnectAsync();
            ApplyLanSyncSnapshot(svc.CurrentStatus);
            LanSyncFeedback = "LAN canlı senkron dinleyicisi yeniden başlatıldı.";
        }
    }
}
