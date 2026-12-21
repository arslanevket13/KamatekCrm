using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;

public sealed record ProjectQuoteCustomerDto(
    int Id,
    string CustomerCode,
    string FullName,
    string PhoneNumber,
    string? Email,
    string City,
    string? District,
    string? Neighborhood,
    string? Street,
    string? BuildingNo,
    string? ApartmentNo);

public sealed record ProjectQuoteProductDto(
    int Id,
    string ProductName,
    string? Sku,
    ProductCategoryType Category,
    decimal PurchasePrice,
    decimal SalePrice,
    string? ImagePath);

public sealed record ProjectQuoteWorkspaceDto(
    IReadOnlyList<ProjectQuoteCustomerDto> Customers,
    IReadOnlyList<ProjectQuoteProductDto> Products);

public sealed record ProjectQuoteListItemDto(
    int Id,
    string Title,
    int? CustomerId,
    string CustomerName,
    string ProjectCode,
    string? QuoteNumber,
    decimal TotalBudget,
    decimal TotalCost,
    decimal TotalProfit,
    decimal DiscountPercent,
    decimal KdvRate,
    QuoteStatus QuoteStatus,
    int RevisionNumber,
    DateTime CreatedDate,
    DateTime? SentDate,
    DateTime? ValidUntil,
    int? DiscoveryJobId = null,
    string? DiscoveryJobStatus = null);

public sealed record ProjectQuoteListKpiDto(
    int TotalCount,
    int PendingCount,
    int ApprovedCount,
    int RejectedCount,
    decimal WinRatePercent,
    decimal PendingVolume,
    decimal ApprovedVolume);

public sealed record ProjectQuotePagedListDto(
    IReadOnlyList<ProjectQuoteListItemDto> Items,
    int TotalFilteredCount,
    int Page,
    int PageSize,
    ProjectQuoteListKpiDto Kpi);

public sealed record ProjectQuoteExportDto(
    ProjectQuoteDetailDto Quote,
    ProjectQuoteCustomerDto? Customer);

public sealed record ProjectQuoteDetailDto(
    int Id,
    string Title,
    int? CustomerId,
    string ProjectCode,
    string ProjectScopeJson,
    decimal TotalBudget,
    decimal TotalCost,
    decimal TotalProfit,
    decimal DiscountPercent,
    DateTime CreatedDate,
    PipelineStage PipelineStage,
    ProjectStatus Status,
    int TotalUnitCount,
    string SurveyNotes,
    string QuoteItemsJson,
    string? QuoteNumber,
    QuoteStatus QuoteStatus,
    int RevisionNumber,
    DateTime? SentDate,
    DateTime? ValidUntil,
    DateTime? ApprovedDate,
    DateTime? RejectedDate,
    string? RejectionReason,
    decimal KdvRate,
    string? Notes,
    string? PaymentTerms,
    string? RevisionsJson,
    string CurrencyCode = "TRY",
    decimal ExchangeRate = 1m,
    DateTime? ExchangeRateDateUtc = null,
    int? ConvertedJobId = null,
    DateTime? ConvertedAtUtc = null,
    decimal DepositAmount = 0m,
    int? DiscoveryJobId = null,
    string? DiscoveryJobStatus = null,
    string? DiscoveryTechnicianName = null,
    StructureType? StructureType = null,
    string? DiscoverySummary = null,
    string? DiscoveryFieldNotes = null,
    int? EstimatedBlockCount = null,
    int? EstimatedFloorCount = null,
    int? EstimatedUnitCount = null);

public sealed record ProjectQuotePricingResult(
    decimal GrossRevenue,
    decimal TotalCost,
    decimal DiscountAmount,
    decimal NetRevenue,
    decimal VatAmount,
    decimal GrandTotal,
    decimal TotalProfit,
    decimal MarginPercent,
    int IncludedLineCount,
    int TotalQuantity)
{
    public string CurrencyCode { get; init; } = "TRY";
    public decimal ExchangeRate { get; init; } = 1m;
    public decimal GrandTotalTryEquivalent =>
        string.Equals(CurrencyCode, "TRY", StringComparison.OrdinalIgnoreCase) || ExchangeRate <= 0m
            ? GrandTotal
            : Math.Round(GrandTotal * ExchangeRate, 2, MidpointRounding.AwayFromZero);
    public bool IsNegativeMargin => TotalProfit < 0m;
    public bool IsLowMargin => !IsNegativeMargin && NetRevenue > 0m && MarginPercent < 15m;
}

public sealed record SaveProjectQuoteCommand(
    Guid IdempotencyKey,
    int? ProjectId,
    int ExpectedRevisionNumber,
    int CustomerId,
    string Title,
    string ProjectScopeJson,
    decimal DiscountPercent,
    decimal KdvRate,
    string CurrencyCode = "TRY",
    decimal ExchangeRate = 1m,
    DateTime? ExchangeRateDateUtc = null);

public sealed record QuotePackageTemplateDto(
    int Id,
    string Name,
    string Category,
    string? Description,
    string ScopeNodesJson,
    decimal DefaultDiscountPercent,
    decimal DefaultKdvRate,
    DateTime CreatedAtUtc,
    string CreatedBy);

public sealed record SaveQuotePackageTemplateRequest(
    int Id,
    string Name,
    string Category,
    string? Description,
    string ScopeNodesJson,
    decimal DefaultDiscountPercent,
    decimal DefaultKdvRate,
    string Actor);

public sealed record QuoteRevisionSummaryDto(
    int RevisionNumber,
    DateTime SavedAtUtc,
    string ChangeDescription,
    decimal TotalBudget,
    decimal DeltaFromCurrent,
    decimal DiscountPercent,
    int ItemCount,
    string ScopeSnapshotJson);

public sealed record ConversionReservableItemDto(
    int ProductId,
    string ProductName,
    int RequiredQty,
    int AvailableQty,
    int ToReserveQty);

public sealed record ConversionShortageItemDto(
    int ProductId,
    string ProductName,
    int ShortageQty,
    int? SupplierId,
    string? SupplierName,
    decimal EstimatedUnitCost,
    int VatRate = 20);

public sealed record ApprovedQuoteConversionPreviewDto(
    int ProjectId,
    string QuoteNumber,
    bool IsAlreadyConverted,
    int? ExistingJobId,
    int TotalDistinctProducts,
    IReadOnlyList<ConversionReservableItemDto> ReservableItems,
    IReadOnlyList<ConversionShortageItemDto> ShortageItems,
    int UnassignedShortageCount,
    decimal GrandTotal,
    string CurrencyCode,
    decimal ExchangeRate,
    decimal GrandTotalTryEquivalent);

public sealed record ApprovedQuoteConversionRequest(
    Guid IdempotencyKey,
    int ProjectId,
    int ExpectedRevisionNumber,
    bool ReserveAvailableStock = true,
    int ReservationDays = 14,
    bool CreateShortageDraftPos = true,
    bool PostToCustomerLedger = false,
    decimal DepositAmount = 0m,
    string DepositPaymentMethodCode = "Cash");

public sealed record ApprovedQuoteConversionResult(
    int ProjectId,
    int JobId,
    string JobCode,
    int ReservedLineCount,
    IReadOnlyList<string> CreatedPoNumbers,
    IReadOnlyList<string> UnassignedShortageNames,
    string? LedgerSummary,
    IReadOnlyList<string> Warnings);

public sealed record ExpiringQuoteSummaryDto(
    int ProjectId,
    string QuoteNumber,
    string Title,
    string CustomerName,
    DateTime ValidUntilUtc,
    int DaysRemaining,
    bool IsExpired,
    string CurrencyCode,
    decimal GrandTotal);

public sealed record QuoteFunnelKpiDto(
    int OpenQuotesCount,
    int ExpiringSoonCount,
    int ExpiredOpenCount,
    int ApprovedCount,
    int RejectedCount,
    decimal WinRatePercent,
    decimal OpenPipelineTryVolume);

public sealed record ProjectQuoteSaveResult(
    int ProjectId,
    string ProjectCode,
    string QuoteNumber,
    int RevisionNumber,
    QuoteStatus Status,
    ProjectQuotePricingResult Pricing,
    bool WasAlreadyApplied,
    bool WasNoOp);

public sealed record ChangeProjectQuoteStatusCommand(
    Guid IdempotencyKey,
    int ProjectId,
    int ExpectedRevisionNumber,
    QuoteStatus ExpectedStatus,
    QuoteStatus TargetStatus,
    string? Reason = null,
    int ValidityDays = 30);

public sealed record DuplicateProjectQuoteCommand(
    Guid IdempotencyKey,
    int SourceProjectId,
    int ExpectedRevisionNumber);

public sealed record DeleteProjectQuoteCommand(
    Guid IdempotencyKey,
    int ProjectId,
    int ExpectedRevisionNumber,
    QuoteStatus ExpectedStatus);

public sealed record ConvertApprovedQuoteToWorkOrderCommand(
    Guid IdempotencyKey,
    int ProjectId,
    int ExpectedRevisionNumber,
    QuoteStatus ExpectedStatus);

public sealed record ProjectQuoteOperationResult(
    int ProjectId,
    QuoteStatus Status,
    int RevisionNumber,
    bool WasAlreadyApplied);

public sealed record ProjectQuoteDuplicateResult(
    int ProjectId,
    string ProjectCode,
    string QuoteNumber,
    bool WasAlreadyApplied);

public sealed record ProjectQuoteWorkOrderResult(
    int ProjectId,
    int WorkOrderId,
    bool WasAlreadyApplied);

public sealed record ExpireProjectQuotesResult(int ExpiredCount);
