using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.Services.Backup
{
    public sealed record SystemHealthSnapshotDto(
        bool DatabaseReachable,
        long DatabasePingMs,
        long DatabaseSizeBytes,
        double FreeDiskSpaceGb,
        bool IsLowDiskSpace,
        string? PgDumpPath,
        int PgDumpMajorVersion,
        string? PgRestorePath,
        DateTime? LastVerifiedBackupAtUtc,
        double? HoursSinceLastVerifiedBackup,
        bool IsBackupStale,
        bool? ApiReachable,
        string? StatusMessage,
        DateTime CheckedAtUtc);

    public interface ISystemHealthService
    {
        Task<Result<SystemHealthSnapshotDto>> GetSystemHealthSnapshotAsync(CancellationToken ct = default);
    }
}
