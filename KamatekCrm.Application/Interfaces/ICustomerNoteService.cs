using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record CustomerNoteAttachmentPreview(
    long DocumentId,
    string Title,
    string OriginalFileName,
    string RelativePath,
    string MimeType);

public sealed record CustomerNoteReminderDto(
    long NoteId,
    int CustomerId,
    string CustomerName,
    string CustomerPhone,
    CustomerNoteCategory Category,
    string CategoryDisplay,
    string? Title,
    string ContentPreview,
    DateTime FollowUpAtUtc,
    bool IsOverdue,
    bool IsPrivate,
    int? LinkedServiceJobId);

public sealed record CustomerNoteDto(
    long Id,
    int CustomerId,
    CustomerNoteCategory Category,
    string CategoryDisplay,
    string? Title,
    string Content,
    string Tags,
    bool IsPinned,
    bool IsPrivate,
    DateTime? FollowUpAtUtc,
    bool IsFollowUpCompleted,
    DateTime? FollowUpCompletedAtUtc,
    int? LinkedServiceJobId,
    string? LinkedServiceJobLabel,
    int? LinkedQuoteId,
    IReadOnlyList<long> AttachedDocumentIds,
    IReadOnlyList<CustomerNoteAttachmentPreview> Attachments,
    DateTime CreatedAtUtc,
    string CreatedBy,
    DateTime? UpdatedAtUtc,
    string? UpdatedBy);

public sealed class CustomerNoteFilter
{
    public CustomerNoteCategory? Category { get; init; }
    public bool PinnedOnly { get; init; }
    public bool OpenFollowUpsOnly { get; init; }
    public string? SearchText { get; init; }
}

public sealed class CustomerNoteCreateRequest
{
    public int CustomerId { get; init; }
    public CustomerNoteCategory Category { get; init; } = CustomerNoteCategory.General;
    public string? Title { get; init; }
    public string Content { get; init; } = string.Empty;
    public string? Tags { get; init; }
    public bool IsPinned { get; init; }
    public bool IsPrivate { get; init; }
    public DateTime? FollowUpAtUtc { get; init; }
    public int? LinkedServiceJobId { get; init; }
    public int? LinkedQuoteId { get; init; }
    public IReadOnlyList<long>? AttachedDocumentIds { get; init; }
    public string CreatedBy { get; init; } = string.Empty;
}

public sealed class CustomerNoteUpdateRequest
{
    public long NoteId { get; init; }
    public CustomerNoteCategory Category { get; init; } = CustomerNoteCategory.General;
    public string? Title { get; init; }
    public string Content { get; init; } = string.Empty;
    public string? Tags { get; init; }
    public bool IsPinned { get; init; }
    public bool IsPrivate { get; init; }
    public DateTime? FollowUpAtUtc { get; init; }
    public int? LinkedServiceJobId { get; init; }
    public int? LinkedQuoteId { get; init; }
    public IReadOnlyList<long>? AttachedDocumentIds { get; init; }
    public string UpdatedBy { get; init; } = string.Empty;
}

public interface ICustomerNoteService
{
    Task<Result<IReadOnlyList<CustomerNoteDto>>> GetNotesAsync(
        int customerId,
        CustomerNoteFilter? filter,
        bool canViewPrivate,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerNoteDto>> CreateNoteAsync(
        CustomerNoteCreateRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerNoteDto>> UpdateNoteAsync(
        CustomerNoteUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerNoteDto>> TogglePinAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerNoteDto>> ToggleFollowUpCompletedAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result> SoftDeleteNoteAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentUploadResult>> UploadNoteAttachmentAsync(
        int customerId,
        long? noteId,
        byte[] content,
        string originalFileName,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<CustomerNoteReminderDto>>> GetUpcomingFollowUpsAsync(
        DateTime? upToUtc,
        bool includeOverdue,
        bool canViewPrivate,
        int maxResults = 50,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerNoteDto>> SnoozeFollowUpAsync(
        long noteId,
        DateTime newFollowUpUtc,
        string actor,
        CancellationToken cancellationToken = default);
}
