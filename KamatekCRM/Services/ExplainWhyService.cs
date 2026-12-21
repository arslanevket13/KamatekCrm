using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services
{
    public sealed record ExplainWhyFormulaStep(string Label, string Expression, string Result);

    public sealed record ExplainWhyChangeRow(
        string FieldName,
        string OldValue,
        string NewValue,
        string ChangedBy,
        DateTime ChangedAtLocal,
        string ActionType,
        bool IsMasked);

    public sealed record ExplainWhyResult(
        string EntityName,
        string EntityId,
        IReadOnlyList<ExplainWhyFormulaStep> FormulaSteps,
        IReadOnlyList<ExplainWhyChangeRow> ChangeHistory,
        bool CostsMasked);

    public interface IExplainWhyService
    {
        Task<ExplainWhyResult> ExplainAsync(
            string entityName,
            string entityId,
            IReadOnlyList<ExplainWhyFormulaStep>? formulaSteps = null,
            CancellationToken ct = default);
    }

    /// <summary>
    /// Hesaplama adımlarını ve AppDbContext.CaptureAuditLogs() (ActivityLogs tablosu)
    /// üzerinden son 20 değişiklik kaydını birleştiren açıklama servisi.
    /// ViewCosts izni olmayan kullanıcılara maliyet/alış/kâr/marj alanları kesin olarak maskelenir.
    /// </summary>
    // @anchor: explain-why-service-h1a
    public sealed class ExplainWhyService : IExplainWhyService
    {
        private static readonly string[] SensitiveCostTokens =
        {
            "cost", "purchaseprice", "averagecost", "margin", "profit", "maliyet", "alis", "kar"
        };

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly ICurrentUserContext? _currentUser;

        public ExplainWhyService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            ICurrentUserContext? currentUser = null)
        {
            _dbContextFactory = dbContextFactory;
            _currentUser = currentUser;
        }

        public async Task<ExplainWhyResult> ExplainAsync(
            string entityName,
            string entityId,
            IReadOnlyList<ExplainWhyFormulaStep>? formulaSteps = null,
            CancellationToken ct = default)
        {
            var canViewCosts = _currentUser?.HasPermission(ApplicationPermission.ViewCosts) ?? false;
            var safeSteps = formulaSteps ?? Array.Empty<ExplainWhyFormulaStep>();
            var rows = new List<ExplainWhyChangeRow>();

            if (string.IsNullOrWhiteSpace(entityName) || string.IsNullOrWhiteSpace(entityId))
            {
                return new ExplainWhyResult(entityName ?? string.Empty, entityId ?? string.Empty, safeSteps, rows, !canViewCosts);
            }

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
            var logs = await context.ActivityLogs
                .AsNoTracking()
                .Where(a => a.EntityName == entityName && (a.RecordId == entityId || a.ReferenceId == entityId))
                .OrderByDescending(a => a.Timestamp)
                .Take(20)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            foreach (var log in logs)
            {
                var changedAtLocal = DateTime.SpecifyKind(log.Timestamp, DateTimeKind.Utc).ToLocalTime();
                var user = string.IsNullOrWhiteSpace(log.Username) ? "Bilinmiyor" : log.Username;
                var action = string.IsNullOrWhiteSpace(log.ActionType) ? log.Action : log.ActionType;

                if (string.IsNullOrWhiteSpace(log.AdditionalData))
                {
                    rows.Add(new ExplainWhyChangeRow(
                        action,
                        "-",
                        log.Description ?? string.Empty,
                        user,
                        changedAtLocal,
                        action,
                        false));
                    continue;
                }

                var parsedAny = false;
                try
                {
                    using var doc = JsonDocument.Parse(log.AdditionalData);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in doc.RootElement.EnumerateObject())
                        {
                            parsedAny = true;
                            bool isSensitive = !canViewCosts && IsSensitiveCostField(prop.Name);

                            string oldVal = string.Empty;
                            string newVal = string.Empty;
                            if (prop.Value.ValueKind == JsonValueKind.Object)
                            {
                                if (prop.Value.TryGetProperty("Old", out var oldProp))
                                    oldVal = oldProp.ToString();
                                if (prop.Value.TryGetProperty("New", out var newProp))
                                    newVal = newProp.ToString();
                            }
                            else
                            {
                                newVal = prop.Value.ToString();
                            }

                            rows.Add(new ExplainWhyChangeRow(
                                prop.Name,
                                isSensitive ? "***" : oldVal,
                                isSensitive ? "***" : newVal,
                                user,
                                changedAtLocal,
                                action,
                                isSensitive));
                        }
                    }
                }
                catch
                {
                    // Bozuk JSON kaydı kullanıcı ekranını çökertmez.
                }

                if (!parsedAny)
                {
                    rows.Add(new ExplainWhyChangeRow(
                        action,
                        "-",
                        log.Description ?? string.Empty,
                        user,
                        changedAtLocal,
                        action,
                        false));
                }
            }

            return new ExplainWhyResult(entityName, entityId, safeSteps, rows, !canViewCosts);
        }

        private static bool IsSensitiveCostField(string fieldName)
        {
            if (string.IsNullOrWhiteSpace(fieldName)) return false;
            var lower = fieldName.ToLowerInvariant();
            foreach (var token in SensitiveCostTokens)
            {
                if (lower.Contains(token, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }
    }
}
