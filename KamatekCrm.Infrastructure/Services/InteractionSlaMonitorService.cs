using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services
{
    /// <summary>
    /// Açık iletişim/talep kayıtlarında SLA hedefine yaklaşanları uyarır, aşanları yönetici
    /// dikkatine alır. Çoklu istasyon/API yarışında yalnızca tek sürecin işaretleyebilmesi için
    /// ilişkisel veritabanında koşullu UPDATE (ExecuteUpdate) ile atomik sahiplenme yapılır.
    /// </summary>
    // @anchor: interaction-sla-escalation
    public class InteractionSlaMonitorService : IInteractionSlaMonitorService
    {
        public static readonly TimeSpan WarningWindow = TimeSpan.FromMinutes(30);
        private const int MaxItemsPerCycle = 200;
        private const string AuditEntity = "CustomerInteraction";
        private const string SystemActor = "Sistem";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IInteractionEventNotifier? _eventNotifier;
        private readonly IWorkstationDataChangeNotifier? _workstationNotifier;
        private readonly ILogger<InteractionSlaMonitorService>? _logger;

        public InteractionSlaMonitorService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IInteractionEventNotifier? eventNotifier = null,
            IWorkstationDataChangeNotifier? workstationNotifier = null,
            ILogger<InteractionSlaMonitorService>? logger = null)
        {
            _dbContextFactory = dbContextFactory;
            _eventNotifier = eventNotifier;
            _workstationNotifier = workstationNotifier;
            _logger = logger;
        }

        private enum SlaEscalationKind
        {
            Warning,
            SlaDueBreached,
            Unanswered48h
        }

        public async Task<InteractionSlaMonitorResult> ProcessDueAsync(
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            var nowUtc = WorkingHoursHelper.NormalizeToUtc(utcNow);
            var warnThresholdUtc = nowUtc.Add(WarningWindow);
            var unansweredCutoffUtc = nowUtc.AddHours(-48);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var isRelational = context.Database.IsRelational();

            var candidateIds = await context.CustomerInteractions
                .AsNoTracking()
                .Where(i => i.IsActive
                    && !i.IsArchived
                    && i.Status != InteractionStatus.Completed
                    && i.Status != InteractionStatus.Cancelled
                    && i.SlaEscalatedAtUtc == null
                    && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc)
                    && ((i.SlaDueAtUtc != null
                            && (i.SlaDueAtUtc <= nowUtc
                                || (i.SlaWarnedAtUtc == null && i.SlaDueAtUtc > nowUtc && i.SlaDueAtUtc <= warnThresholdUtc)))
                        || (i.SlaDueAtUtc == null && i.CreatedDate <= unansweredCutoffUtc)))
                .OrderBy(i => i.SlaDueAtUtc ?? i.CreatedDate)
                .Take(MaxItemsPerCycle)
                .Select(i => new
                {
                    i.Id,
                    i.SlaDueAtUtc,
                    i.CreatedDate
                })
                .ToListAsync(cancellationToken);

            int warnedCount = 0;
            int escalatedCount = 0;
            var changed = new List<(int Id, string Number, int? CustomerId)>();

            foreach (var candidate in candidateIds)
            {
                var dueUtc = WorkingHoursHelper.NormalizeToUtc(candidate.SlaDueAtUtc ?? candidate.CreatedDate.AddHours(48));
                var kind = !candidate.SlaDueAtUtc.HasValue
                    ? SlaEscalationKind.Unanswered48h
                    : (dueUtc <= nowUtc ? SlaEscalationKind.SlaDueBreached : SlaEscalationKind.Warning);

                var outcome = await ProcessSingleCandidateAsync(
                    candidate.Id,
                    kind,
                    nowUtc,
                    warnThresholdUtc,
                    unansweredCutoffUtc,
                    isRelational,
                    cancellationToken);

                if (outcome is null)
                    continue;

                if (kind == SlaEscalationKind.Warning)
                    warnedCount++;
                else
                    escalatedCount++;

                changed.Add(outcome.Value);
            }

            if (changed.Count == 0)
                return new InteractionSlaMonitorResult(0, 0);

            foreach (var item in changed)
            {
                _eventNotifier?.NotifyInteractionChanged(item.Id, item.Number, item.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", item.Id);
            }

            if (_logger is not null)
            {
                _logger.LogDebug(
                    "İletişim SLA taraması tamamlandı: {Warned} uyarı, {Escalated} eskalasyon.",
                    warnedCount,
                    escalatedCount);
            }

            return new InteractionSlaMonitorResult(warnedCount, escalatedCount);
        }

        private async Task<(int Id, string Number, int? CustomerId)?> ProcessSingleCandidateAsync(
            int interactionId,
            SlaEscalationKind kind,
            DateTime nowUtc,
            DateTime warnThresholdUtc,
            DateTime unansweredCutoffUtc,
            bool isRelational,
            CancellationToken cancellationToken)
        {
            await using var txContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            return await txContext.ExecuteInTransactionAsync(async _ =>
            {
                if (isRelational)
                {
                    // @anchor: interaction-sla-atomic-claim
                    var claimed = await TryClaimAsync(
                        txContext,
                        interactionId,
                        kind,
                        nowUtc,
                        warnThresholdUtc,
                        unansweredCutoffUtc,
                        cancellationToken);

                    if (claimed == 0)
                        return ((int Id, string Number, int? CustomerId)?)null;
                }

                var interaction = await txContext.CustomerInteractions
                    .FirstOrDefaultAsync(i => i.Id == interactionId, cancellationToken);

                if (interaction is null)
                    return null;

                var dueUtc = WorkingHoursHelper.NormalizeToUtc(interaction.SlaDueAtUtc ?? interaction.CreatedDate.AddHours(48));
                var dueText = FormatTurkeyLocal(dueUtc);

                if (kind == SlaEscalationKind.Warning)
                {
                    if (!isRelational && interaction.SlaWarnedAtUtc.HasValue)
                        return null;

                    interaction.SlaWarnedAtUtc = nowUtc;
                    interaction.ModifiedDate = nowUtc;

                    AppendSystemEntry(interaction, nowUtc,
                        $"[SLA] Hedef {dueText} tarihine 30 dakikadan az kaldı.");
                    txContext.ActivityLogs.Add(BuildLog(interaction, nowUtc, "SlaWarning",
                        $"Talep #{interaction.InteractionNumber} SLA hedefine 30 dakikadan az kaldı ({dueText})."));
                }
                else
                {
                    if (!isRelational && interaction.SlaEscalatedAtUtc.HasValue)
                        return null;

                    interaction.SlaEscalatedAtUtc = nowUtc;
                    interaction.RequiresManagerAttention = true;
                    interaction.ModifiedDate = nowUtc;

                    var note = kind == SlaEscalationKind.Unanswered48h
                        ? $"[SLA] Talep 48 saati aşkın süredir yanıtsız ({dueText}); yönetici dikkatine alındı."
                        : $"[SLA] Hedef {dueText} itibarıyla aşıldı; talep yönetici dikkatine alındı.";

                    var logDesc = kind == SlaEscalationKind.Unanswered48h
                        ? $"Talep #{interaction.InteractionNumber} 48 saati aşkın süredir yanıtsız ({dueText}). Yönetici dikkatine alındı."
                        : $"Talep #{interaction.InteractionNumber} SLA hedefini aştı ({dueText}). Yönetici dikkatine alındı.";

                    AppendSystemEntry(interaction, nowUtc, note);
                    txContext.ActivityLogs.Add(BuildLog(interaction, nowUtc, "SlaEscalated", logDesc));
                }

                await txContext.SaveChangesAsync(cancellationToken);
                return (interaction.Id, interaction.InteractionNumber, interaction.CustomerId);
            }, cancellationToken: cancellationToken);
        }

        private static Task<int> TryClaimAsync(
            AppDbContext context,
            int interactionId,
            SlaEscalationKind kind,
            DateTime nowUtc,
            DateTime warnThresholdUtc,
            DateTime unansweredCutoffUtc,
            CancellationToken cancellationToken)
        {
            DateTime? stampUtc = nowUtc;

            return kind switch
            {
                SlaEscalationKind.SlaDueBreached => context.CustomerInteractions
                    .Where(i => i.Id == interactionId
                        && i.IsActive
                        && !i.IsArchived
                        && i.Status != InteractionStatus.Completed
                        && i.Status != InteractionStatus.Cancelled
                        && i.SlaEscalatedAtUtc == null
                        && i.SlaDueAtUtc != null
                        && i.SlaDueAtUtc <= nowUtc
                        && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.SlaEscalatedAtUtc, stampUtc), cancellationToken),

                SlaEscalationKind.Unanswered48h => context.CustomerInteractions
                    .Where(i => i.Id == interactionId
                        && i.IsActive
                        && !i.IsArchived
                        && i.Status != InteractionStatus.Completed
                        && i.Status != InteractionStatus.Cancelled
                        && i.SlaEscalatedAtUtc == null
                        && i.SlaDueAtUtc == null
                        && i.CreatedDate <= unansweredCutoffUtc
                        && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.SlaEscalatedAtUtc, stampUtc), cancellationToken),

                _ => context.CustomerInteractions
                    .Where(i => i.Id == interactionId
                        && i.IsActive
                        && !i.IsArchived
                        && i.Status != InteractionStatus.Completed
                        && i.Status != InteractionStatus.Cancelled
                        && i.SlaWarnedAtUtc == null
                        && i.SlaEscalatedAtUtc == null
                        && i.SlaDueAtUtc != null
                        && i.SlaDueAtUtc > nowUtc
                        && i.SlaDueAtUtc <= warnThresholdUtc
                        && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.SlaWarnedAtUtc, stampUtc), cancellationToken)
            };
        }

        private static void AppendSystemEntry(CustomerInteraction interaction, DateTime nowUtc, string content)
        {
            List<InteractionThreadEntry> entries;
            try
            {
                entries = string.IsNullOrWhiteSpace(interaction.EntriesJson)
                    ? new List<InteractionThreadEntry>()
                    : JsonSerializer.Deserialize<List<InteractionThreadEntry>>(interaction.EntriesJson, JsonOptions) ?? new List<InteractionThreadEntry>();
            }
            catch (JsonException)
            {
                entries = new List<InteractionThreadEntry>();
            }

            entries.Add(new InteractionThreadEntry
            {
                Id = Guid.NewGuid(),
                CreatedAtUtc = nowUtc,
                AuthorName = "SLA İzleyici",
                AuthorRole = SystemActor,
                EntryType = ThreadEntryType.Note,
                Content = content
            });

            interaction.EntriesJson = JsonSerializer.Serialize(entries, JsonOptions);
        }

        private static ActivityLog BuildLog(CustomerInteraction interaction, DateTime nowUtc, string action, string description) => new()
        {
            Username = SystemActor,
            Action = action,
            ActionType = "Update",
            EntityName = AuditEntity,
            RecordId = interaction.Id.ToString(CultureInfo.InvariantCulture),
            ReferenceId = interaction.InteractionNumber,
            Description = description,
            Timestamp = nowUtc,
            UserAgent = "SLA Monitor"
        };

        private static string FormatTurkeyLocal(DateTime utc) =>
            WorkingHoursHelper.NormalizeToUtc(utc)
                .Add(WorkingHoursHelper.TurkeyUtcOffset)
                .ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }
}
