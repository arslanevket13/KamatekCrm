using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed class CustomerDocumentUploadRequest
{
    public int CustomerId { get; set; }
    public CustomerDocumentCategory Category { get; set; } = CustomerDocumentCategory.Other;
    public string? Title { get; set; }
    public string? Tags { get; set; }
    public string? OcrText { get; set; }
    public int? PageCount { get; set; }
    public string SourceModule { get; set; } = "Manual";
    public string? SourceEntityType { get; set; }
    public int? SourceEntityId { get; set; }
    public string? CapturedByOverride { get; set; }
}

public sealed record CustomerDocumentDto(
    long Id,
    int CustomerId,
    string CustomerName,
    string CustomerCode,
    string CustomerPhone,
    CustomerDocumentCategory Category,
    string CategoryDisplayName,
    string Title,
    string OriginalFileName,
    string RelativePath,
    string Sha256,
    string MimeType,
    long ByteSize,
    int? PageCount,
    string Tags,
    string? OcrText,
    DateTime CapturedAtUtc,
    string CapturedBy,
    string SourceModule,
    string? SourceEntityType,
    int? SourceEntityId);

public sealed record CustomerDocumentUploadResult(
    CustomerDocumentDto Document,
    bool IsDuplicate);

public sealed class CustomerDocumentSearchQuery
{
    /// <summary>Null ise tüm müşteriler arasında global dosya araması yapılır.</summary>
    public int? CustomerId { get; set; }
    public string? QueryText { get; set; }
    public CustomerDocumentCategory? Category { get; set; }
    public string? Tag { get; set; }
    public DateTime? FromUtc { get; set; }
    public DateTime? ToUtc { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}

public sealed record CustomerDocumentSearchResult(
    IReadOnlyList<CustomerDocumentDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    IReadOnlyDictionary<CustomerDocumentCategory, int> CategoryCounts);

public sealed record LegacyDocumentSyncSummary(
    int ImportedAttachments,
    int ImportedEvidence,
    int SkippedExistingOrUnresolved);

public interface ICustomerDocumentService
{
    Task<Result<CustomerDocumentUploadResult>> UploadFromFileAsync(
        CustomerDocumentUploadRequest request,
        string sourceFilePath,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentUploadResult>> UploadBytesAsync(
        CustomerDocumentUploadRequest request,
        byte[] content,
        string originalFileName,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentUploadResult>> UploadStreamAsync(
        CustomerDocumentUploadRequest request,
        Stream stream,
        string originalFileName,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentDto>> UpdateMetadataAsync(
        long documentId,
        string title,
        CustomerDocumentCategory category,
        string? tags,
        string? ocrText = null,
        CancellationToken cancellationToken = default);

    Task<Result> SoftDeleteAsync(
        long documentId,
        string? reason = null,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentDto?>> GetByIdAsync(
        long documentId,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerDocumentSearchResult>> SearchAsync(
        CustomerDocumentSearchQuery query,
        CancellationToken cancellationToken = default);

    Task<Result<LegacyDocumentSyncSummary>> SyncLegacyAsync(
        CancellationToken cancellationToken = default);

    string ResolveFullPath(string? relativePath);

    string GetCustomerStorageDirectory(int customerId, bool ensureCreated = false);
}
