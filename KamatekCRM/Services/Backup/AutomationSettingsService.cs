using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.Backup
{
    public sealed record SystemAutomationRulesDto(
        bool AutoBackupEnabled = true,
        string AutoBackupDailyTime = "23:00",
        bool BackupOnAppExit = false,
        string BackupMirrorFolder = "",
        int BackupRetentionCount = 14,
        int LowStockAlertThreshold = 5,
        bool ZReportReminderEnabled = true,
        int SlaWarningMinutes = 120,
        int DueAlertDaysAhead = 3);

    public interface IAutomationSettingsService
    {
        Task<Result<SystemAutomationRulesDto>> GetRulesAsync(CancellationToken ct = default);
        Task<Result<SystemAutomationRulesDto>> SaveRulesAsync(SystemAutomationRulesDto rules, string actorName, CancellationToken ct = default);
    }

    /// <summary>
    /// SystemAutomationSettings tablosu üzerinden çalışan otomasyon kural servisi (P2-2A / AY3).
    /// </summary>
    // @anchor: system-automation-settings-service-ay3a
    public sealed class AutomationSettingsService : IAutomationSettingsService
    {
        public const string RulesKey = "system.automation.rules.v1";

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IApplicationAuthorizationService? _authorization;

        public AutomationSettingsService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IApplicationAuthorizationService? authorization = null)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _authorization = authorization;
        }

        public async Task<Result<SystemAutomationRulesDto>> GetRulesAsync(CancellationToken ct = default)
        {
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                if (ctx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                    await KamatekCrm.Infrastructure.Services.DatabaseInitializationService.EnsureBackupAndHealthSchemaAsync(ctx, ct);

                var row = await ctx.SystemAutomationSettings.AsNoTracking()
                    .FirstOrDefaultAsync(x => x.Key == RulesKey, ct);

                if (row is null || string.IsNullOrWhiteSpace(row.ValueJson))
                    return Result.Success(new SystemAutomationRulesDto());

                var parsed = JsonSerializer.Deserialize<SystemAutomationRulesDto>(row.ValueJson);
                return Result.Success(parsed ?? new SystemAutomationRulesDto());
            }
            catch (Exception ex)
            {
                return Result.Failure<SystemAutomationRulesDto>($"Otomasyon kuralları okunamadı: {ex.Message}");
            }
        }

        public async Task<Result<SystemAutomationRulesDto>> SaveRulesAsync(
            SystemAutomationRulesDto rules,
            string actorName,
            CancellationToken ct = default)
        {
            if (_authorization is not null)
            {
                var auth = _authorization.Authorize(ApplicationPermission.AccessSettings);
                if (auth.IsFailure)
                    return Result.Failure<SystemAutomationRulesDto>(auth.Error);
            }

            var safe = rules with
            {
                AutoBackupDailyTime = string.IsNullOrWhiteSpace(rules.AutoBackupDailyTime) ? "23:00" : rules.AutoBackupDailyTime.Trim(),
                BackupMirrorFolder = rules.BackupMirrorFolder?.Trim() ?? string.Empty,
                BackupRetentionCount = Math.Clamp(rules.BackupRetentionCount, 1, 365),
                LowStockAlertThreshold = Math.Clamp(rules.LowStockAlertThreshold, 0, 10_000),
                SlaWarningMinutes = Math.Clamp(rules.SlaWarningMinutes, 15, 10_080),
                DueAlertDaysAhead = Math.Clamp(rules.DueAlertDaysAhead, 0, 90)
            };

            var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
            var nowUtc = DateTime.UtcNow;

            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                if (ctx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                    await KamatekCrm.Infrastructure.Services.DatabaseInitializationService.EnsureBackupAndHealthSchemaAsync(ctx, ct);

                var entity = await ctx.SystemAutomationSettings.SingleOrDefaultAsync(x => x.Key == RulesKey, ct);
                if (entity is null)
                {
                    entity = new SystemAutomationSetting { Key = RulesKey };
                    ctx.SystemAutomationSettings.Add(entity);
                }

                entity.ValueJson = JsonSerializer.Serialize(safe);
                entity.UpdatedBy = actor;
                entity.UpdatedAtUtc = nowUtc;

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Update",
                    ActionType = "Update",
                    EntityName = "SystemAutomationSetting",
                    RecordId = RulesKey,
                    ReferenceId = safe.AutoBackupDailyTime,
                    Description = $"Otomasyon kuralları güncellendi (AutoBackup={safe.AutoBackupEnabled}, Retention={safe.BackupRetentionCount}).",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(ct);
                return Result.Success(safe);
            }
            catch (Exception ex)
            {
                return Result.Failure<SystemAutomationRulesDto>($"Otomasyon kuralları kaydedilemedi: {ex.Message}");
            }
        }
    }
}
