using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Helpers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.Backup
{
    /// <summary>
    /// Doğrulanmış yedekleme, ikincil/NAS ayna kopyalama, retention temizliği ve
    /// ActivityLog izli güvenli geri yükleme orkestratörü (AY1A).
    /// Mevcut BackupService ArgumentList + PGPASSWORD + pre_restore rollback mekanizmasını korur.
    /// </summary>
    // @anchor: backup-management-service-ay1a
    public sealed class BackupManagementService : IBackupManagementService
    {
        private readonly IBackupService _backupService;
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

        public BackupManagementService(
            IBackupService backupService,
            IDbContextFactory<AppDbContext> dbContextFactory)
        {
            _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        }

        public async Task<Result<BackupHistoryItemDto>> CreateVerifiedBackupAsync(
            string backupType = "Manual",
            string? mirrorFolder = null,
            int retentionKeepCount = 14,
            string actorName = "Sistem",
            CancellationToken ct = default)
        {
            var safeType = string.IsNullOrWhiteSpace(backupType) ? "Manual" : backupType.Trim();
            var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
            var nowUtc = DateTime.UtcNow;

            string? backupPath = null;
            string? mirrorPath = null;

            try
            {
                backupPath = await Task.Run(() => _backupService.BackupDatabase(label: safeType.ToLowerInvariant()), ct);
                var validation = await Task.Run(() => _backupService.ValidateBackup(backupPath), ct);
                if (!validation.IsValid)
                {
                    await PersistHistoryAsync(backupPath, string.Empty, 0, safeType, null, false, "Failed", validation.Message, actor, nowUtc, ct);
                    return Result.Failure<BackupHistoryItemDto>(validation.Message);
                }

                var fileInfo = new FileInfo(backupPath);
                var sha = validation.Manifest?.Sha256 ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(mirrorFolder))
                {
                    Directory.CreateDirectory(mirrorFolder);
                    mirrorPath = Path.Combine(mirrorFolder, fileInfo.Name);
                    File.Copy(backupPath, mirrorPath, overwrite: true);

                    var manifestPath = BackupIntegrityService.GetManifestPath(backupPath);
                    if (File.Exists(manifestPath))
                        File.Copy(manifestPath, BackupIntegrityService.GetManifestPath(mirrorPath), overwrite: true);
                }

                if (retentionKeepCount > 0)
                    ApplyRetentionCleanup(_backupService.DefaultBackupDirectory, retentionKeepCount);

                var record = await PersistHistoryAsync(
                    backupPath, sha, fileInfo.Length, safeType, mirrorPath, true, "Verified", null, actor, nowUtc, ct);

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Backup"));
                return Result.Success(record);
            }
            catch (Exception ex)
            {
                await PersistHistoryAsync(
                    backupPath ?? string.Empty, string.Empty, 0, safeType, mirrorPath, false, "Failed", ex.Message, actor, nowUtc, ct);
                return Result.Failure<BackupHistoryItemDto>($"Yedekleme başarısız: {ex.Message}");
            }
        }

        public async Task<Result<string>> RestoreBackupSafelyAsync(
            string backupPath,
            string actorName = "Sistem",
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(backupPath))
                return Result.Failure<string>("Yedek dosya yolu boş olamaz.");

            var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
            var nowUtc = DateTime.UtcNow;

            var validation = await Task.Run(() => _backupService.ValidateBackup(backupPath), ct);
            if (!validation.IsValid)
                return Result.Failure<string>($"Yedek doğrulanamadı: {validation.Message}");

            try
            {
                var recoveryPath = await Task.Run(() => _backupService.RestoreDatabase(backupPath), ct);
                var fileInfo = new FileInfo(backupPath);

                await PersistHistoryAsync(
                    backupPath,
                    validation.Manifest?.Sha256 ?? string.Empty,
                    fileInfo.Exists ? fileInfo.Length : 0,
                    "PreRestore",
                    recoveryPath,
                    true,
                    "Restored",
                    null,
                    actor,
                    nowUtc,
                    ct);

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Backup"));
                return Result.Success(recoveryPath);
            }
            catch (Exception ex)
            {
                await PersistHistoryAsync(
                    backupPath, string.Empty, 0, "PreRestore", null, false, "Failed", ex.Message, actor, nowUtc, ct);
                return Result.Failure<string>($"Geri yükleme başarısız: {ex.Message}");
            }
        }

        public async Task<Result<IReadOnlyList<BackupHistoryItemDto>>> GetBackupHistoryAsync(
            int take = 30,
            CancellationToken ct = default)
        {
            try
            {
                var safeTake = Math.Clamp(take, 1, 200);
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                await EnsureSchemaIfNpgsqlAsync(ctx, ct);

                var rows = await ctx.BackupHistoryRecords.AsNoTracking()
                    .OrderByDescending(r => r.CreatedAtUtc)
                    .Take(safeTake)
                    .Select(r => new BackupHistoryItemDto(
                        r.Id, r.FilePath, r.Sha256, r.SizeBytes, r.BackupType,
                        r.MirrorPath, r.IntegrityVerified, r.Status, r.ErrorMessage,
                        r.CreatedBy, r.CreatedAtUtc))
                    .ToListAsync(ct);

                return Result.Success<IReadOnlyList<BackupHistoryItemDto>>(rows);
            }
            catch (Exception ex)
            {
                return Result.Failure<IReadOnlyList<BackupHistoryItemDto>>($"Yedek geçmişi okunamadı: {ex.Message}");
            }
        }

        private async Task<BackupHistoryItemDto> PersistHistoryAsync(
            string filePath,
            string sha256,
            long sizeBytes,
            string backupType,
            string? mirrorPath,
            bool integrityVerified,
            string status,
            string? errorMessage,
            string actor,
            DateTime nowUtc,
            CancellationToken ct)
        {
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            await EnsureSchemaIfNpgsqlAsync(ctx, ct);
            var entity = new BackupHistoryRecord
            {
                FilePath = filePath,
                Sha256 = sha256,
                SizeBytes = sizeBytes,
                BackupType = backupType,
                MirrorPath = mirrorPath,
                IntegrityVerified = integrityVerified,
                Status = status,
                ErrorMessage = errorMessage,
                CreatedBy = actor,
                CreatedAtUtc = nowUtc
            };

            ctx.BackupHistoryRecords.Add(entity);
            ctx.ActivityLogs.Add(new ActivityLog
            {
                Action = status == "Restored" ? "Update" : "Create",
                ActionType = status == "Restored" ? "Update" : "Create",
                EntityName = "BackupHistoryRecord",
                RecordId = backupType,
                ReferenceId = status,
                Description = $"Yedekleme işlemi ({backupType}/{status}): {Path.GetFileName(filePath)}",
                Username = actor,
                Timestamp = nowUtc,
                UserAgent = "WPF Client"
            });

            await ctx.SaveChangesAsync(ct);

            return new BackupHistoryItemDto(
                entity.Id, entity.FilePath, entity.Sha256, entity.SizeBytes,
                entity.BackupType, entity.MirrorPath, entity.IntegrityVerified,
                entity.Status, entity.ErrorMessage, entity.CreatedBy, entity.CreatedAtUtc);
        }

        private static bool _schemaEnsured;

        private static async Task EnsureSchemaIfNpgsqlAsync(AppDbContext ctx, CancellationToken ct)
        {
            if (_schemaEnsured) return;
            if (ctx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
            {
                await KamatekCrm.Infrastructure.Services.DatabaseInitializationService.EnsureBackupAndHealthSchemaAsync(ctx, ct);
            }
            _schemaEnsured = true;
        }

        private static void ApplyRetentionCleanup(string directory, int keepCount)
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                return;

            var backups = new DirectoryInfo(directory)
                .GetFiles("*.backup", SearchOption.TopDirectoryOnly)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Skip(keepCount)
                .ToList();

            foreach (var file in backups)
            {
                try
                {
                    var manifest = BackupIntegrityService.GetManifestPath(file.FullName);
                    file.Delete();
                    if (File.Exists(manifest))
                        File.Delete(manifest);
                }
                catch
                {
                    // Kilitli veya izin hatası alan eski dosya sonraki çalıştırmada tekrar denenir.
                }
            }
        }
    }
}
