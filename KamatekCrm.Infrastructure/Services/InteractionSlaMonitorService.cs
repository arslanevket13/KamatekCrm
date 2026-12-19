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

        public async Task<InteractionSlaMonitorResult> ProcessDueAsync(
            DateTime utcNow,
            CancellationToken cancellationToken = default)
        {
            var nowUtc = WorkingHoursHelper.NormalizeToUtc(utcNow);
            var warnThresholdUtc = nowUtc.Add(WarningWindow);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var isRelational = context.Database.IsRelational();

            var candidates = await context.CustomerInteractions
                .Where(i => i.IsActive
                    && !i.IsArchived
                    && i.Status != InteractionStatus.Completed
                    && i.Status != InteractionStatus.Cancelled
                    && i.SlaDueAtUtc != null
                    && i.SlaEscalatedAtUtc == null
                    && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc)
                    && (i.SlaDueAtUtc <= nowUtc
                        || (i.SlaWarnedAtUtc == null && i.SlaDueAtUtc > nowUtc && i.SlaDueAtUtc <= warnThresholdUtc)))
                .OrderBy(i => i.SlaDueAtUtc)
                .Take(MaxItemsPerCycle)
                .ToListAsync(cancellationToken);

            int warnedCount = 0;
            int escalatedCount = 0;
            var changed = new List<CustomerInteraction>();

            foreach (var interaction in candidates)
            {
                var dueUtc = WorkingHoursHelper.NormalizeToUtc(interaction.SlaDueAtUtc!.Value);
                var isBreached = dueUtc <= nowUtc;

                if (isRelational)
                {
                    // @anchor: interaction-sla-atomic-claim
                    var claimed = await TryClaimAsync(context, interaction.Id, isBreached, nowUtc, warnThresholdUtc, cancellationToken);
                    if (claimed == 0)
                        continue;
                }

                if (isBreached)
                {
                    if (interaction.SlaEscalatedAtUtc.HasValue)
                        continue;

                    interaction.SlaEscalatedAtUtc = nowUtc;
                    interaction.RequiresManagerAttention = true;
                    interaction.ModifiedDate = nowUtc;

                    var dueText = FormatTurkeyLocal(dueUtc);
                    AppendSystemEntry(interaction, nowUtc,
                        $"[SLA] Hedef {dueText} itibarıyla aşıldı; talep yönetici dikkatine alındı.");
                    context.ActivityLogs.Add(BuildLog(interaction, nowUtc, "SlaEscalated",
                        $"Talep #{interaction.InteractionNumber} SLA hedefini aştı ({dueText}). Yönetici dikkatine alındı."));
                    escalatedCount++;
                }
                else
                {
                    if (interaction.SlaWarnedAtUtc.HasValue)
                        continue;

                    interaction.SlaWarnedAtUtc = nowUtc;
                    interaction.ModifiedDate = nowUtc;

                    var dueText = FormatTurkeyLocal(dueUtc);
                    AppendSystemEntry(interaction, nowUtc,
                        $"[SLA] Hedef {dueText} tarihine 30 dakikadan az kaldı.");
                    context.ActivityLogs.Add(BuildLog(interaction, nowUtc, "SlaWarning",
                        $"Talep #{interaction.InteractionNumber} SLA hedefine 30 dakikadan az kaldı ({dueText})."));
                    warnedCount++;
                }

                changed.Add(interaction);
            }

            if (changed.Count == 0)
                return new InteractionSlaMonitorResult(0, 0);

            await context.SaveChangesAsync(cancellationToken);

            foreach (var interaction in changed)
            {
                _eventNotifier?.NotifyInteractionChanged(interaction.Id, interaction.InteractionNumber, interaction.CustomerId, "Updated");
                _workstationNotifier?.NotifyChanged("Interactions", interaction.Id);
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

        private static Task<int> TryClaimAsync(
            AppDbContext context,
            int interactionId,
            bool isBreached,
            DateTime nowUtc,
            DateTime warnThresholdUtc,
            CancellationToken cancellationToken)
        {
            DateTime? stampUtc = nowUtc;

            if (isBreached)
            {
                return context.CustomerInteractions
                    .Where(i => i.Id == interactionId
                        && i.IsActive
                        && !i.IsArchived
                        && i.Status != InteractionStatus.Completed
                        && i.Status != InteractionStatus.Cancelled
                        && i.SlaEscalatedAtUtc == null
                        && i.SlaDueAtUtc != null
                        && i.SlaDueAtUtc <= nowUtc
                        && (i.SnoozedUntilUtc == null || i.SnoozedUntilUtc <= nowUtc))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.SlaEscalatedAtUtc, stampUtc), cancellationToken);
            }

            return context.CustomerInteractions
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
                .ExecuteUpdateAsync(setters => setters.SetProperty(i => i.SlaWarnedAtUtc, stampUtc), cancellationToken);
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
