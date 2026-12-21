using System;
using System.Threading;
using System.Threading.Tasks;

namespace KamatekCrm.Services.Backup
{
    public interface IAutomatedBackupScheduler : IDisposable
    {
        bool IsBackupStaleOver24h { get; }
        DateTime? LastVerifiedBackupUtc { get; }
        void Start();
        Task RunExitBackupIfEnabledAsync();
    }

    /// <summary>
    /// Arka plan günlük/çıkışta otomatik doğrulanmış yedekleyici (P2-2A / AY3).
    /// UI iş parçacığını asla bloklamaz; 60 saniyelik hafif zamanlayıcı kullanır.
    /// </summary>
    // @anchor: automated-backup-scheduler-ay3a
    public sealed class AutomatedBackupScheduler : IAutomatedBackupScheduler
    {
        private readonly IAutomationSettingsService _rulesService;
        private readonly IBackupManagementService _backupManagement;
        private readonly ISystemHealthService _healthService;

        private Timer? _timer;
        private DateTime? _lastDailyRunLocalDate;
        private int _running;
        private bool _disposed;

        public bool IsBackupStaleOver24h { get; private set; } = true;
        public DateTime? LastVerifiedBackupUtc { get; private set; }

        public AutomatedBackupScheduler(
            IAutomationSettingsService rulesService,
            IBackupManagementService backupManagement,
            ISystemHealthService healthService)
        {
            _rulesService = rulesService ?? throw new ArgumentNullException(nameof(rulesService));
            _backupManagement = backupManagement ?? throw new ArgumentNullException(nameof(backupManagement));
            _healthService = healthService ?? throw new ArgumentNullException(nameof(healthService));
        }

        public void Start()
        {
            if (_disposed || _timer is not null) return;
            _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
        }

        private async Task TickAsync()
        {
            if (_disposed) return;
            if (Interlocked.Exchange(ref _running, 1) == 1) return;

            try
            {
                var health = await _healthService.GetSystemHealthSnapshotAsync();
                if (health.IsSuccess && health.Value is not null)
                {
                    LastVerifiedBackupUtc = health.Value.LastVerifiedBackupAtUtc;
                    IsBackupStaleOver24h = health.Value.IsBackupStale;
                }

                var rulesRes = await _rulesService.GetRulesAsync();
                if (rulesRes.IsFailure || rulesRes.Value is not { AutoBackupEnabled: true } rules)
                    return;

                var nowLocal = DateTime.UtcNow.ToLocalTime();
                if (_lastDailyRunLocalDate == nowLocal.Date)
                    return;

                if (!TimeSpan.TryParse(rules.AutoBackupDailyTime, out var targetTime))
                    targetTime = new TimeSpan(23, 0, 0);

                if (nowLocal.TimeOfDay < targetTime)
                    return;

                if (LastVerifiedBackupUtc.HasValue && LastVerifiedBackupUtc.Value.ToLocalTime().Date == nowLocal.Date)
                {
                    _lastDailyRunLocalDate = nowLocal.Date;
                    return;
                }

                var result = await _backupManagement.CreateVerifiedBackupAsync(
                    "Scheduled",
                    string.IsNullOrWhiteSpace(rules.BackupMirrorFolder) ? null : rules.BackupMirrorFolder,
                    rules.BackupRetentionCount,
                    "AutomatedBackupScheduler");

                if (result.IsSuccess)
                {
                    _lastDailyRunLocalDate = nowLocal.Date;
                    LastVerifiedBackupUtc = result.Value?.CreatedAtUtc ?? DateTime.UtcNow;
                    IsBackupStaleOver24h = false;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "AutomatedBackupScheduler tick failed.");
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        }

        public async Task RunExitBackupIfEnabledAsync()
        {
            if (_disposed) return;
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var rulesRes = await _rulesService.GetRulesAsync(cts.Token);
                if (rulesRes.IsFailure || rulesRes.Value is not { BackupOnAppExit: true } rules)
                    return;

                await _backupManagement.CreateVerifiedBackupAsync(
                    "Scheduled",
                    string.IsNullOrWhiteSpace(rules.BackupMirrorFolder) ? null : rules.BackupMirrorFolder,
                    rules.BackupRetentionCount,
                    "AppExitScheduler",
                    cts.Token);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Exit backup skipped or timed out.");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
        }
    }
}
