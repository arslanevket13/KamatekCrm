using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Suppliers;

public sealed record SupplierTimelineItemDto(
    string EventType,
    DateTime OccurredAtUtc,
    string Title,
    string Subtitle,
    decimal? Amount,
    string StatusBadge,
    string Actor,
    string RelatedEntityType,
    long RelatedEntityId);

public sealed record SupplierScorecard360Dto(
    int SupplierId,
    int TotalOrdersCount,
    decimal? OnTimeDeliveryPercent,
    int OpenRmaCount,
    int TotalRmaCount,
    decimal OpenBalance,
    decimal OverdueBalance,
    DateTime? LastInteractionAtUtc,
    int UpcomingRemindersCount,
    int ScoreOutOf100);

public sealed record SupplierInteractionDto(
    int Id,
    int SupplierId,
    int? ContactId,
    string? ContactName,
    string Channel,
    string Direction,
    string Outcome,
    string Subject,
    string Summary,
    DateTime? PromisedDateUtc,
    string? RelatedEntityType,
    int? RelatedEntityId,
    string CreatedBy,
    DateTime CreatedAtUtc);

public sealed record CreateSupplierInteractionRequest(
    int SupplierId,
    int? ContactId,
    string Channel,
    string Direction,
    string Outcome,
    string Subject,
    string Summary,
    DateTime? PromisedDateUtc,
    bool AutoCreateReminder = true,
    string? RelatedEntityType = null,
    int? RelatedEntityId = null,
    string ActorName = "Sistem");

public sealed record SupplierReminderDto(
    int Id,
    int SupplierId,
    string SupplierName,
    int? ContactId,
    string? ContactName,
    string Title,
    string ReminderType,
    DateTime DueAtUtc,
    string Priority,
    string? Notes,
    bool IsCompleted,
    DateTime? CompletedAtUtc,
    string? CompletedBy,
    string CreatedBy,
    DateTime CreatedAtUtc,
    bool IsOverdue);

public sealed record SaveSupplierReminderRequest(
    int Id,
    int SupplierId,
    int? ContactId,
    string Title,
    string ReminderType,
    DateTime DueAtUtc,
    string Priority = "Normal",
    string? Notes = null,
    string ActorName = "Sistem");

public sealed record SupplierCategorizedDocumentDto(
    long Id,
    int SupplierId,
    long? SupplierTransactionId,
    string Category,
    string FileName,
    string RelativePath,
    string MimeType,
    long SizeBytes,
    string Sha256,
    string? DocumentNumber,
    DateTime? DocumentDateUtc,
    string? RelatedEntityType,
    int? RelatedEntityId,
    DateTime UploadedAtUtc,
    string UploadedBy);

public sealed record SupplierPulseAlertDto(
    int SupplierId,
    string SupplierName,
    string AlertType,
    string Title,
    DateTime DueAtUtc,
    bool IsOverdue,
    string TargetTab);

public sealed record SupplierAgendaPulseDto(
    int OverdueRemindersCount,
    int UpcomingRemindersCount,
    int StaleRmaCount,
    int OverdueInvoicesCount,
    IReadOnlyList<SupplierPulseAlertDto> TopAlerts);

public sealed record Supplier360PdfModel(
    int SupplierId,
    string SupplierName,
    string? TaxInfo,
    string? Phone,
    string? Email,
    string? Address,
    SupplierScorecard360Dto Scorecard,
    IReadOnlyList<SupplierReminderDto> UpcomingReminders,
    IReadOnlyList<SupplierTimelineItemDto> RecentTimeline,
    DateTime GeneratedAtUtc,
    string GeneratedBy);
