using System;
using System.Collections.Generic;
using System.Linq;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.DTOs.CustomerInteractions
{
    public class CustomerInteractionDto
    {
        public int Id { get; set; }
        public string InteractionNumber { get; set; } = string.Empty;
        public int? CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string CallerName { get; set; } = string.Empty;
        public string CallerPhone { get; set; } = string.Empty;
        public string NormalizedPhone { get; set; } = string.Empty;
        public InteractionChannel Channel { get; set; }
        public InteractionRequestType RequestType { get; set; }
        public string Subject { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? DetailedNotes { get; set; }
        public InteractionPriority Priority { get; set; }
        public InteractionStatus Status { get; set; }
        public DateTime InteractionDate { get; set; }
        public DateTime Date => InteractionDate;
        public string CreatedByUserId { get; set; } = string.Empty;
        public string CreatedByUsername { get; set; } = string.Empty;
        public int? AssignedToUserId { get; set; }
        public string? AssignedToUsername { get; set; }
        public int? AssignedUserId { get => AssignedToUserId; set => AssignedToUserId = value; }
        public bool RequiresFollowUp { get; set; }
        public DateTime? FollowUpDate { get; set; }
        public bool RequiresManagerAttention { get; set; }
        public string? ManagerNotes { get; set; }
        public DateTime? CompletedDate { get; set; }
        public string? ResolutionNotes { get; set; }
        public string? RelatedEntityType { get; set; }
        public int? RelatedEntityId { get; set; }
        public string? RelatedEntityNumber { get; set; }
        public bool IsDraft { get; set; }
        public DateTime CreatedDate { get; set; }
        public bool IsOverdue { get; set; }
        public string? OverdueText { get; set; }
        public int PriorityScore { get; set; }
        public string PriorityLevel { get; set; } = "Normal";
        public string? SourceType { get; set; } = "Interaction";
        public int? SourceEntityId { get; set; }

        // Faz 5 Çok Katmanlı Defter Alanları
        public InteractionDirection Direction { get; set; } = InteractionDirection.InboundRequest;
        public BallInCourtStatus BallInCourt { get; set; } = BallInCourtStatus.Us;
        public DateTime? SnoozedUntilUtc { get; set; }
        public DateTime? SlaDueAtUtc { get; set; }
        public DateTime? SlaWarnedAtUtc { get; set; }
        public DateTime? SlaEscalatedAtUtc { get; set; }
        /// <summary>Takip tarihi varsa o, yoksa SLA hedefi; geri sayım ve gecikme için tek etkin tarih.</summary>
        public DateTime? EffectiveDueUtc => FollowUpDate ?? SlaDueAtUtc;
        public string? LinkedEntityType { get; set; }
        public int? LinkedEntityId { get; set; }
        public string EntriesJson { get; set; } = "[]";
        public string ChecklistJson { get; set; } = "[]";
        public List<InteractionThreadEntry> ThreadEntries { get; set; } = new();
        public List<InteractionChecklistItem> ChecklistItems { get; set; } = new();

        public bool IsSnoozed => SnoozedUntilUtc.HasValue && SnoozedUntilUtc.Value > DateTime.UtcNow;
        public int OverdueDays
        {
            get
            {
                if (!EffectiveDueUtc.HasValue || EffectiveDueUtc.Value >= DateTime.UtcNow ||
                    Status == InteractionStatus.Completed || Status == InteractionStatus.Cancelled)
                    return 0;
                return (int)Math.Max(1, (DateTime.UtcNow - EffectiveDueUtc.Value).TotalDays);
            }
        }

        public string DirectionText => Direction switch
        {
            InteractionDirection.InboundRequest => "Müşteri Talebi",
            InteractionDirection.OutboundInfoRequest => "Bilgi/Onay İstendi",
            InteractionDirection.InternalNote => "İç Not",
            _ => "Talebi"
        };

        public string BallInCourtText => BallInCourt switch
        {
            BallInCourtStatus.Us => "Ekip İşleminde",
            BallInCourtStatus.Customer => "Müşteri Dönüşü",
            BallInCourtStatus.Manager => "Yönetici Onayında",
            _ => "Ekip İşleminde"
        };

        public bool IsBlocked =>
            Status != InteractionStatus.Completed &&
            Status != InteractionStatus.Cancelled &&
            ((Summary?.Contains("[BLOKAJ", StringComparison.OrdinalIgnoreCase) == true) ||
             (DetailedNotes?.Contains("[BLOKAJ", StringComparison.OrdinalIgnoreCase) == true) ||
             (ThreadEntries?.Any(e => e.Content?.Contains("[BLOKAJ", StringComparison.OrdinalIgnoreCase) == true) == true));

        public int CallAttemptCount => ThreadEntries?.Count(e => e.EntryType == ThreadEntryType.CallAttempt) ?? 0;
        public bool HasCallAttempts => CallAttemptCount > 0;
        public string CallAttemptBadgeText => CallAttemptCount > 0 ? $"{CallAttemptCount}. Arama" : string.Empty;

        /// <summary>Canlı SLA geri sayım etiketi ("2s 15dk kaldı" / "Gecikti").</summary>
        public string SlaCountdownLabel
        {
            get
            {
                if (Status == InteractionStatus.Completed || Status == InteractionStatus.Cancelled)
                    return string.Empty;
                if (!EffectiveDueUtc.HasValue)
                    return string.Empty;

                var targetUtc = EffectiveDueUtc.Value.Kind == DateTimeKind.Utc
                    ? EffectiveDueUtc.Value
                    : EffectiveDueUtc.Value.ToUniversalTime();
                var delta = targetUtc - DateTime.UtcNow;
                if (delta.TotalMinutes < 0)
                    return "Gecikti";
                if (delta.TotalDays >= 1)
                    return $"{(int)delta.TotalDays}g {delta.Hours}s kaldı";
                if (delta.TotalHours >= 1)
                    return $"{(int)delta.TotalHours}s {delta.Minutes}dk kaldı";
                return $"{Math.Max(1, (int)delta.TotalMinutes)}dk kaldı";
            }
        }

        public bool HasSlaCountdown => !string.IsNullOrEmpty(SlaCountdownLabel);

        /// <summary>Kompakt 6 segmentli satır içi ilerleme çubuğu (███░░░).</summary>
        public string ProgressSegments
        {
            get
            {
                if (Status == InteractionStatus.Completed) return "██████";
                if (Status == InteractionStatus.Cancelled) return "░░░░░░";

                int filled = Status switch
                {
                    InteractionStatus.New => 1,
                    InteractionStatus.Seen or InteractionStatus.Assigned => 2,
                    InteractionStatus.InProgress => 3,
                    InteractionStatus.WaitingCustomer or InteractionStatus.WaitingManager or InteractionStatus.Scheduled => 4,
                    _ => 2
                };

                if (ChecklistItems.Count > 0)
                {
                    var doneRatio = ChecklistItems.Count(c => c.IsCompleted) / (double)ChecklistItems.Count;
                    filled = Math.Clamp((int)Math.Round(doneRatio * 6.0), 1, 5);
                }

                return new string('█', filled) + new string('░', 6 - filled);
            }
        }

        public string LinkedEntityTag
        {
            get
            {
                if (!LinkedEntityId.HasValue || LinkedEntityId.Value <= 0)
                    return string.Empty;
                var prefix = string.IsNullOrWhiteSpace(LinkedEntityType) ? "Kayıt" : LinkedEntityType.Trim();
                return $"{prefix} #{LinkedEntityId.Value}";
            }
        }

        public bool HasLinkedEntityTag => !string.IsNullOrEmpty(LinkedEntityTag);

        public int CompletedChecklistCount => ChecklistItems?.Count(x => x.IsCompleted) ?? 0;
        public int TotalChecklistCount => ChecklistItems?.Count ?? 0;
        public string ChecklistProgressText => TotalChecklistCount > 0 ? $"{CompletedChecklistCount}/{TotalChecklistCount}" : string.Empty;
        public string LastThreadEntryPreview => ThreadEntries?.LastOrDefault()?.Content ?? Summary;
        public string? LastThreadEntryOutcome => ThreadEntries?.LastOrDefault()?.CallOutcome;
    }

    public class CreateCustomerInteractionDto
    {
        public Guid IdempotencyKey { get; set; } = Guid.NewGuid();
        public int? CustomerId { get; set; }
        public string CustomerName { get; set; } = string.Empty;
        public string CallerName { get; set; } = string.Empty;
        public string CallerPhone { get; set; } = string.Empty;
        public InteractionChannel Channel { get; set; } = InteractionChannel.Phone;
        public InteractionRequestType RequestType { get; set; } = InteractionRequestType.PriceQuote;
        public string Subject { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public string? DetailedNotes { get; set; }
        public InteractionPriority Priority { get; set; } = InteractionPriority.Normal;
        public int? AssignedToUserId { get; set; }
        public string? AssignedToUsername { get; set; }
        public int? AssignedUserId { get => AssignedToUserId; set => AssignedToUserId = value; }
        public bool RequiresFollowUp { get; set; }
        public DateTime? FollowUpDate { get; set; }
        public bool RequiresManagerAttention { get; set; }
        public string? ManagerNotes { get; set; }
        public string? RelatedEntityType { get; set; }
        public int? RelatedEntityId { get; set; }
        public string? RelatedEntityNumber { get; set; }

        // Faz 5 Yeni Alanlar
        public InteractionDirection Direction { get; set; } = InteractionDirection.InboundRequest;
        public BallInCourtStatus BallInCourt { get; set; } = BallInCourtStatus.Us;
        public DateTime? SnoozedUntilUtc { get; set; }
        public string? LinkedEntityType { get; set; }
        public int? LinkedEntityId { get; set; }
        public List<string>? InitialChecklist { get; set; }
        public string? InitialThreadNote { get; set; }
    }

    public class UpdateCustomerInteractionStatusDto
    {
        public int InteractionId { get; set; }
        public InteractionStatus NewStatus { get; set; }
        public int? NewAssignedToUserId { get; set; }
        public string? NewAssignedToUsername { get; set; }
        public string? Reason { get; set; }
        public string? ResolutionNotes { get; set; }
    }

    public class CustomerInteractionFilterDto
    {
        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public InteractionRequestType? RequestType { get; set; }
        public InteractionStatus? Status { get; set; }
        public InteractionPriority? Priority { get; set; }
        public int? AssignedToUserId { get; set; }
        public int? AssignedUserId { get => AssignedToUserId; set => AssignedToUserId = value; }
        public int? CustomerId { get; set; }
        public bool? RequiresManagerAttention { get; set; }
        public bool? RequiresFollowUp { get; set; }
        public bool OnlyOverdue { get; set; }
        public bool IsOverdueOnly { get => OnlyOverdue; set => OnlyOverdue = value; }
        public DateTime? FollowUpStartDate { get; set; }
        public DateTime? FollowUpEndDate { get; set; }
        public BallInCourtStatus? BallInCourt { get; set; }
        public string? SearchText { get; set; }
        public int PageNumber { get; set; } = 1;
        public int PageSize { get; set; } = 50;
    }

    public class CustomerInteractionSummaryDto
    {
        public int TotalInteractionsCount { get; set; }
        public int FollowUpRequiredCount { get; set; }
        public int OverdueCount { get; set; }
        public int ManagerAgendaCount { get; set; }
        public int PriceQuoteRequestsCount { get; set; }
        public int DiscoveryRequestsCount { get; set; }
        public int ServiceStatusRequestsCount { get; set; }
    }

    public class CustomerPhoneMatchResultDto
    {
        public int? CustomerId { get; set; }
        public string FullName { get; set; } = string.Empty;
        public string PhoneNumber { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? FullAddress { get; set; }
        public int ActiveServiceJobsCount { get; set; }
        public int ActiveQuotesCount { get; set; }
        public int PendingInteractionsCount { get; set; }
    }

    public class AddThreadEntryDto
    {
        public ThreadEntryType EntryType { get; set; } = ThreadEntryType.Note;
        public string Content { get; set; } = string.Empty;
        public string? CallOutcome { get; set; }
        public BallInCourtStatus? UpdateBallInCourt { get; set; }
        public DateTime? UpdateSnoozedUntilUtc { get; set; }
        public int? UpdateAssignedToUserId { get; set; }
        public string? UpdateAssignedToUsername { get; set; }
        public BallInCourtStatus? NewBallInCourt { get => UpdateBallInCourt; set => UpdateBallInCourt = value; }
        public int? NewAssignedUserId { get => UpdateAssignedToUserId; set => UpdateAssignedToUserId = value; }
    }

    public class CallerContextDto
    {
        public int? CustomerId { get; set; }
        public string? FullName { get; set; }
        public string? CustomerName => FullName;
        public int OpenJobsCount => OpenServiceJobsCount;
        public decimal Balance => CurrentBalance;
        private string? _matchedPhone;
        public string PhoneNumber { get; set; } = string.Empty;
        public string MatchedPhone
        {
            get => string.IsNullOrWhiteSpace(_matchedPhone) ? PhoneNumber : _matchedPhone;
            set => _matchedPhone = value;
        }
        public string? Email { get; set; }
        public string? FullAddress { get; set; }
        public bool IsRegisteredCustomer => CustomerId.HasValue && CustomerId.Value > 0;
        public decimal CurrentBalance { get; set; }
        public int OpenServiceJobsCount { get; set; }
        public int PendingQuotesCount { get; set; }
        public int PendingInteractionsCount { get; set; }
        public bool HasPendingInteractions => PendingInteractionsCount > 0;
        public bool HasOpenBalance => CurrentBalance != 0;
        public int? LatestOpenInteractionId => RecentInteractions?.FirstOrDefault(r =>
            r.Status != InteractionStatus.Completed && r.Status != InteractionStatus.Cancelled)?.Id
            ?? RecentInteractions?.FirstOrDefault()?.Id;
        public List<CallerRecentInteractionDto> RecentInteractions { get; set; } = new();
    }

    public class CallerRecentInteractionDto
    {
        public int Id { get; set; }
        public string InteractionNumber { get; set; } = string.Empty;
        public DateTime InteractionDate { get; set; }
        public DateTime Date => InteractionDate;
        public string Subject { get; set; } = string.Empty;
        public string Summary { get; set; } = string.Empty;
        public InteractionStatus Status { get; set; }
        public InteractionRequestType RequestType { get; set; }
        public string? CreatedByUsername { get; set; }
    }

    public class CalendarDaySummaryDto
    {
        public int Day { get; set; }
        public DateTime Date { get; set; }
        public int TotalCount { get; set; }
        public int OverdueCount { get; set; }
        public bool HasManagerAgenda { get; set; }
    }
}
