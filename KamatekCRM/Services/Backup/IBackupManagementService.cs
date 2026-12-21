using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.Services.Backup
{
    public sealed record BackupHistoryItemDto(
        long Id,
        string FilePath,
        string Sha256,
        long SizeBytes,
        string BackupType,
        string? MirrorPath,
        bool IntegrityVerified,
        string Status,
        string? ErrorMessage,
        string CreatedBy,
        DateTime CreatedAtUtc);

    public interface IBackupManagementService
    {
        Task<Result<BackupHistoryItemDto>> CreateVerifiedBackupAsync(
            string backupType = "Manual",
            string? mirrorFolder = null,
            int retentionKeepCount = 14,
            string actorName = "Sistem",
            CancellationToken ct = default);

        Task<Result<string>> RestoreBackupSafelyAsync(
            string backupPath,
            string actorName = "Sistem",
            CancellationToken ct = default);

        Task<Result<IReadOnlyList<BackupHistoryItemDto>>> GetBackupHistoryAsync(
            int take = 30,
            CancellationToken ct = default);
    }
}
