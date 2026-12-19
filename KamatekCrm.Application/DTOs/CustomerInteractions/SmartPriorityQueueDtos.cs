using System;
using System.Collections.Generic;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

public sealed record SmartQueueBadgesDto(
    int TotalOpen,
    int OverdueCount,
    int DueTodayCount,
    int UnassignedCount,
    int MineCount,
    int ClosedCount);

public sealed record SmartQueueItemDto(
    int Id,
    string InteractionNumber,
    int? CustomerId,
    string CustomerName,
    string CallerName,
    string CallerPhone,
    InteractionChannel Channel,
    InteractionRequestType RequestType,
    string Subject,
    string Summary,
    InteractionPriority Priority,
    InteractionStatus Status,
    int? AssignedToUserId,
    string? AssignedToUsername,
    DateTime? SlaDueAtUtc,
    DateTime? FollowUpDateUtc,
    DateTime CreatedDateUtc,
    bool IsOverdue,
    string RemainingLabel,
    bool IsUnassigned,
    bool HasConversion,
    string? ConvertedEntityType,
    string? ConvertedEntityNumber)
{
    public string OwnerLabel => IsUnassigned ? "Atanmadı!" : (AssignedToUsername ?? "Atandı");
    public string ConversionLabel => HasConversion
        ? $"{ConvertedEntityType}: {ConvertedEntityNumber ?? "#"}"
        : string.Empty;
}

public sealed record SmartPriorityQueuePageDto(
    IReadOnlyList<SmartQueueItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    SmartQueueBadgesDto Badges);

public sealed record InteractionAttachmentDto(
    long Id,
    int InteractionId,
    string FileName,
    string RelativePath,
    string MimeType,
    long SizeBytes,
    string Sha256,
    string UploadedBy,
    DateTime UploadedAtUtc)
{
    public string SizeDisplay => SizeBytes >= 1024 * 1024
        ? $"{SizeBytes / (1024d * 1024d):0.##} MB"
        : $"{Math.Max(1, SizeBytes / 1024)} KB";

    public string UploadedLocalDisplay => UploadedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

public sealed record LeadConversionResultDto(
    int CustomerId,
    string CustomerCode,
    string CustomerName,
    bool WasExistingCustomer);

public sealed record UrgentInteractionPulseItemDto(
    int Id,
    string InteractionNumber,
    string Title,
    string CallerName,
    InteractionPriority Priority,
    DateTime? SlaDueAtUtc,
    bool IsOverdue,
    bool IsUnassigned,
    InteractionChannel Channel)
{
    public string SlaLabel => SlaDueAtUtc.HasValue
        ? (IsOverdue ? $"Gecikti ({SlaDueAtUtc.Value.ToLocalTime():dd.MM HH:mm})" : SlaDueAtUtc.Value.ToLocalTime().ToString("dd.MM HH:mm"))
        : "-";
}

public sealed record InteractionAgendaPulseDto(
    int OverdueCount,
    int DueTodayCount,
    int UnassignedCount,
    int MineOpenCount,
    IReadOnlyList<UrgentInteractionPulseItemDto> UrgentItems)
{
    public bool HasAnyAlert => OverdueCount > 0 || DueTodayCount > 0 || UnassignedCount > 0;
}

public sealed record InteractionExportFilter(
    string? QueueFilter = "All",
    string? Search = null,
    DateTime? StartUtc = null,
    DateTime? EndUtc = null,
    int? CurrentUserId = null);

public sealed record InteractionExportResultDto(
    IReadOnlyList<SmartQueueItemDto> Items,
    bool Truncated,
    int TotalMatched);

public sealed record InteractionSummaryPdfModel(
    CustomerInteractionDto Interaction,
    IReadOnlyList<InteractionAttachmentDto> Attachments,
    string GeneratedBy,
    DateTime GeneratedAtUtc);
