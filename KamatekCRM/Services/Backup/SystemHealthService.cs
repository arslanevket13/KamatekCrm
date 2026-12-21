using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace KamatekCrm.Services.Backup
{
    /// <summary>
    /// Canlı sistem sağlığı ve PostgreSQL tanılama servisi (AY1A).
    /// Ping (ms), DB boyutu, boş disk (<5 GB uyarısı), pg_dump/pg_restore ve son doğrulanmış yedek yaşı.
    /// </summary>
    // @anchor: system-health-service-ay1a
    public sealed class SystemHealthService : ISystemHealthService
    {
        private const double LowDiskThresholdGb = 5.0;
        private const double StaleBackupThresholdHours = 24.0;

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IBackupService _backupService;

        public SystemHealthService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IBackupService backupService)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        }

        public async Task<Result<SystemHealthSnapshotDto>> GetSystemHealthSnapshotAsync(CancellationToken ct = default)
        {
            var checkedAtUtc = DateTime.UtcNow;
            bool dbReachable = false;
            long pingMs = -1;
            long dbSizeBytes = 0;
            DateTime? lastVerifiedAtUtc = null;
            string? message = null;

            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                var sw = Stopwatch.StartNew();
                dbReachable = await ctx.Database.CanConnectAsync(ct);
                sw.Stop();
                pingMs = sw.ElapsedMilliseconds;

                if (dbReachable && ctx.Database.GetDbConnection() is NpgsqlConnection npgsqlConn)
                {
                    if (npgsqlConn.State != System.Data.ConnectionState.Open)
                        await npgsqlConn.OpenAsync(ct);

                    await using var cmd = npgsqlConn.CreateCommand();
                    cmd.CommandText = "SELECT pg_database_size(current_database())";
                    var scalar = await cmd.ExecuteScalarAsync(ct);
                    if (scalar is long size) dbSizeBytes = size;
                }

                if (dbReachable)
                {
                    if (ctx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                        await KamatekCrm.Infrastructure.Services.DatabaseInitializationService.EnsureBackupAndHealthSchemaAsync(ctx, ct);

                    lastVerifiedAtUtc = await ctx.BackupHistoryRecords.AsNoTracking()
                        .Where(r => r.IntegrityVerified && r.Status == "Verified")
                        .OrderByDescending(r => r.CreatedAtUtc)
                        .Select(r => (DateTime?)r.CreatedAtUtc)
                        .FirstOrDefaultAsync(ct);
                }
            }
            catch (Exception ex)
            {
                message = ex.Message;
            }

            double freeDiskGb = 0.0;
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(_backupService.DefaultBackupDirectory));
                if (!string.IsNullOrWhiteSpace(root))
                {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady)
                        freeDiskGb = Math.Round(drive.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0), 2);
                }
            }
            catch
            {
                freeDiskGb = 0.0;
            }

            string? pgDumpPath = null;
            int pgDumpMajor = 0;
            try
            {
                var info = BackupService.TryResolvePgDumpInfo();
                pgDumpPath = info.Path;
                pgDumpMajor = info.MajorVersion;
            }
            catch
            {
                pgDumpPath = null;
            }

            var pgRestorePath = BackupService.TryResolvePgRestorePath();

            double? hoursSinceLast = lastVerifiedAtUtc.HasValue
                ? Math.Round((checkedAtUtc - lastVerifiedAtUtc.Value).TotalHours, 1)
                : null;

            bool isBackupStale = !hoursSinceLast.HasValue || hoursSinceLast.Value > StaleBackupThresholdHours;
            bool isLowDisk = freeDiskGb > 0.0 && freeDiskGb < LowDiskThresholdGb;

            return Result.Success(new SystemHealthSnapshotDto(
                dbReachable,
                pingMs,
                dbSizeBytes,
                freeDiskGb,
                isLowDisk,
                pgDumpPath,
                pgDumpMajor,
                pgRestorePath,
                lastVerifiedAtUtc,
                hoursSinceLast,
                isBackupStale,
                null,
                message,
                checkedAtUtc));
        }
    }
}
