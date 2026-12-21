using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Helpers;
using KamatekCrm.Services.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Ayarlar — Doğrulanmış Yedekleme Geçmişi, Canlı Sistem Sağlığı &amp;
    /// Yazılı Onaylı Güvenli Geri Yükleme partial ViewModel (AY1B).
    /// </summary>
    // @anchor: settings-vm-backup-and-health-ay1b
    public partial class SettingsViewModel : IDisposable
    {
        public const string RequiredRestoreConfirmationPhrase = "GERİ YÜKLE";

        private CancellationTokenSource? _backupHealthCts;
        private bool _disposed;
        private SystemHealthSnapshotDto? _healthSnapshot;
        private string _restoreConfirmationInput = string.Empty;
        private string? _pendingRestoreFilePath;
        private string _backupMirrorFolder = string.Empty;
        private int _backupRetentionKeepCount = 14;

        public ObservableCollection<BackupHistoryItemDto> BackupHistory { get; } = new();

        public SystemHealthSnapshotDto? HealthSnapshot
        {
            get => _healthSnapshot;
            private set
            {
                if (SetProperty(ref _healthSnapshot, value))
                {
                    OnPropertyChanged(nameof(HealthSummaryText));
                    OnPropertyChanged(nameof(IsBackupStaleWarning));
                    OnPropertyChanged(nameof(IsLowDiskSpaceWarning));
                }
            }
        }

        public string HealthSummaryText
        {
            get
            {
                if (HealthSnapshot is null) return "Sağlık kontrolü henüz çalıştırılmadı.";
                var db = HealthSnapshot.DatabaseReachable ? $"DB {HealthSnapshot.DatabasePingMs} ms" : "DB erişilemiyor";
                var disk = $"Boş disk: {HealthSnapshot.FreeDiskSpaceGb:N1} GB";
                var backup = HealthSnapshot.HoursSinceLastVerifiedBackup.HasValue
                    ? $"Son yedek: {HealthSnapshot.HoursSinceLastVerifiedBackup:N1} saat önce"
                    : "Doğrulanmış yedek yok";
                return $"{db} · {disk} · {backup}";
            }
        }

        public bool IsBackupStaleWarning => HealthSnapshot?.IsBackupStale == true;
        public bool IsLowDiskSpaceWarning => HealthSnapshot?.IsLowDiskSpace == true;

        public string BackupMirrorFolder
        {
            get => _backupMirrorFolder;
            set => SetProperty(ref _backupMirrorFolder, value);
        }

        public int BackupRetentionKeepCount
        {
            get => _backupRetentionKeepCount;
            set => SetProperty(ref _backupRetentionKeepCount, Math.Clamp(value, 1, 365));
        }

        public string? PendingRestoreFilePath
        {
            get => _pendingRestoreFilePath;
            set
            {
                if (SetProperty(ref _pendingRestoreFilePath, value))
                    ConfirmTypedRestoreCommand.NotifyCanExecuteChanged();
            }
        }

        public string RestoreConfirmationInput
        {
            get => _restoreConfirmationInput;
            set
            {
                if (SetProperty(ref _restoreConfirmationInput, value))
                {
                    OnPropertyChanged(nameof(IsRestoreConfirmationMatched));
                    ConfirmTypedRestoreCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsRestoreConfirmationMatched =>
            string.Equals(RestoreConfirmationInput?.Trim(), RequiredRestoreConfirmationPhrase, StringComparison.OrdinalIgnoreCase);

        private bool CanExecuteTypedRestore() =>
            IsNotBusy() && IsRestoreConfirmationMatched && !string.IsNullOrWhiteSpace(PendingRestoreFilePath);

        private IBackupManagementService? ResolveBackupManagementService() =>
            (_serviceProvider ?? App.ServiceProvider)?.GetService<IBackupManagementService>();

        private ISystemHealthService? ResolveSystemHealthService() =>
            (_serviceProvider ?? App.ServiceProvider)?.GetService<ISystemHealthService>();

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task RefreshHealthAndBackupHistoryAsync()
        {
            if (_disposed || !EnsureSettingsAuthorized()) return;

            _backupHealthCts?.Cancel();
            _backupHealthCts?.Dispose();
            _backupHealthCts = new CancellationTokenSource();
            var ct = _backupHealthCts.Token;

            IsBusy = true;
            try
            {
                var healthSvc = ResolveSystemHealthService();
                if (healthSvc is not null)
                {
                    var snap = await healthSvc.GetSystemHealthSnapshotAsync(ct);
                    if (!ct.IsCancellationRequested && snap.IsSuccess && snap.Value is not null)
                        HealthSnapshot = snap.Value;
                }

                var backupMgmt = ResolveBackupManagementService();
                if (backupMgmt is not null)
                {
                    var hist = await backupMgmt.GetBackupHistoryAsync(30, ct);
                    if (!ct.IsCancellationRequested && hist.IsSuccess && hist.Value is not null)
                    {
                        BackupHistory.Clear();
                        foreach (var item in hist.Value)
                            BackupHistory.Add(item);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // Yeni yenileme isteği önceki çağrıyı iptal etti.
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Sistem Sağlığı Hatası", ex.Message);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task RunVerifiedBackupAsync()
        {
            if (_disposed || !EnsureSettingsAuthorized()) return;

            var backupMgmt = ResolveBackupManagementService();
            if (backupMgmt is null)
            {
                _toastService?.ShowError("Yedekleme Hatası", "Yedekleme yönetim servisi kullanılamıyor.");
                return;
            }

            _backupHealthCts?.Cancel();
            _backupHealthCts?.Dispose();
            _backupHealthCts = new CancellationTokenSource();
            var ct = _backupHealthCts.Token;

            IsBusy = true;
            try
            {
                var actor = Environment.UserName;
                var result = await backupMgmt.CreateVerifiedBackupAsync(
                    "Manual",
                    string.IsNullOrWhiteSpace(BackupMirrorFolder) ? null : BackupMirrorFolder.Trim(),
                    BackupRetentionKeepCount,
                    actor,
                    ct);

                if (result.IsSuccess && result.Value is not null)
                {
                    BackupHistory.Insert(0, result.Value);
                    _toastService?.ShowSuccess("Yedek Doğrulandı", $"SHA-256 ve pg_restore --list başarılı: {System.IO.Path.GetFileName(result.Value.FilePath)}");
                }
                else
                {
                    _toastService?.ShowError("Yedekleme Hatası", result.Error ?? "Bilinmeyen hata.");
                }
            }
            catch (OperationCanceledException)
            {
                // İptal edildi.
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Yedekleme Hatası", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanExecuteTypedRestore))]
        private async Task ConfirmTypedRestoreAsync()
        {
            if (_disposed || !EnsureSettingsAuthorized()) return;
            if (string.IsNullOrWhiteSpace(PendingRestoreFilePath)) return;

            var backupMgmt = ResolveBackupManagementService();
            if (backupMgmt is null)
            {
                _toastService?.ShowError("Geri Yükleme Hatası", "Yedekleme yönetim servisi kullanılamıyor.");
                return;
            }

            IsBusy = true;
            try
            {
                var result = await backupMgmt.RestoreBackupSafelyAsync(PendingRestoreFilePath, Environment.UserName);
                if (result.IsSuccess)
                {
                    RestoreConfirmationInput = string.Empty;
                    PendingRestoreFilePath = null;
                    _toastService?.ShowSuccess("Geri Yükleme Başarılı", $"Kurtarma yedeği: {result.Value}");
                    RestartApplication();
                }
                else
                {
                    _toastService?.ShowError("Geri Yükleme Hatası", result.Error ?? "Bilinmeyen hata.");
                    IsBusy = false;
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Geri Yükleme Hatası", ex.Message);
                IsBusy = false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _backupHealthCts?.Cancel();
            _backupHealthCts?.Dispose();
        }
    }
}
