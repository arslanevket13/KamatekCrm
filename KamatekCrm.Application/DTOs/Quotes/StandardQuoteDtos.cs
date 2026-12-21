using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.DTOs.Quotes;

public sealed record StandardQuoteCustomerDto(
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

public sealed record StandardQuoteWarehouseDto(
    int Id,
    string Name,
    bool IsQuarantine);

public sealed record StandardQuoteProductDto(
    int Id,
    string ProductName,
    string Sku,
    string Unit,
    decimal SalePrice,
    decimal PurchasePrice,
    decimal TaxPercent,
    int StockQuantity,
    string? ImagePath,
    string? Barcode = null,
    int PhysicalStock = 0,
    int ReservedOrCustodyStock = 0,
    int AvailableStock = 0);

public sealed record StandardQuoteWorkspaceDto(
    IReadOnlyList<StandardQuoteCustomerDto> Customers,
    IReadOnlyList<StandardQuoteWarehouseDto> Warehouses,
    bool CanViewCost);

public sealed record StandardQuoteListItemDto(
    int Id,
    string QuoteNumber,
    int? CustomerId,
    string CustomerName,
    string CustomerPhone,
    DateTime Date,
    DateTime ValidUntil,
    QuoteStatus Status,
    QuoteFulfillmentStatus FulfillmentStatus,
    DateTime? ReservationExpiresAtUtc,
    bool IsReservationExpired,
    int? WarehouseId,
    string? WarehouseName,
    string Currency,
    decimal GrandTotal,
    decimal TotalCost,
    decimal TotalProfit,
    int LineCount,
    int RevisionNumber,
    int? ParentQuoteId,
    int? ConvertedSalesOrderId);

public sealed record StandardQuotePagedResultDto(
    IReadOnlyList<StandardQuoteListItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    int ActiveReservationCount,
    int CustodyPendingCount,
    bool CanViewCost);

public sealed record StandardQuoteLineInput(
    int ProductId,
    int Quantity,
    decimal UnitPrice,
    decimal DiscountPercent);

public sealed record StandardQuoteLinePricing(
    int ProductId,
    int Quantity,
    decimal GrossAmount,
    decimal DiscountAmount,
    decimal NetAmount,
    decimal TaxAmount,
    decimal LineTotal,
    decimal CostAmount);

public sealed record StandardQuotePricingResult(
    decimal SubTotal,
    decimal TotalDiscount,
    decimal NetTotal,
    decimal TotalTax,
    decimal GrandTotal,
    decimal TotalCost,
    decimal TotalProfit,
    decimal ProfitMarginPercent,
    IReadOnlyList<StandardQuoteLinePricing> Lines);

public sealed record SaveStandardQuoteCommand(
    Guid IdempotencyKey,
    int CustomerId,
    DateTime QuoteDate,
    DateTime ValidUntil,
    string Currency,
    string? TermsAndConditions,
    QuoteStatus Status,
    IReadOnlyList<StandardQuoteLineInput> Lines,
    int? SourceServiceJobId = null,
    int? WarehouseId = null,
    string? QuoteTitle = null,
    decimal GlobalDiscountPercent = 0m,
    decimal ExchangeRate = 1m,
    DateTime? ExchangeRateDateUtc = null);

public sealed record UpdateStandardQuoteCommand(
    Guid IdempotencyKey,
    int QuoteId,
    int CustomerId,
    DateTime QuoteDate,
    DateTime ValidUntil,
    string Currency,
    string? TermsAndConditions,
    QuoteStatus Status,
    IReadOnlyList<StandardQuoteLineInput> Lines,
    int? WarehouseId = null,
    string? QuoteTitle = null,
    decimal GlobalDiscountPercent = 0m,
    decimal ExchangeRate = 1m,
    DateTime? ExchangeRateDateUtc = null);

public sealed record DuplicateStandardQuoteCommand(
    Guid IdempotencyKey,
    int SourceQuoteId,
    bool CreateAsRevision = true,
    DateTime? NewValidUntilUtc = null);

public sealed record ReserveStandardQuoteCommand(
    Guid IdempotencyKey,
    int QuoteId,
    int WarehouseId,
    int ExpireDays = 7);

public sealed record ReleaseStandardQuoteReservationCommand(
    Guid IdempotencyKey,
    int QuoteId,
    string? Reason = null);

public sealed record StandardQuoteReservationResult(
    int QuoteId,
    string QuoteNumber,
    QuoteFulfillmentStatus FulfillmentStatus,
    int WarehouseId,
    DateTime? ReservationExpiresAtUtc,
    int ReservedLineCount,
    int ReservedTotalQuantity,
    bool WasAlreadyApplied);

public sealed record StandardQuoteSaveResult(
    int QuoteId,
    string QuoteNumber,
    QuoteStatus Status,
    StandardQuotePricingResult Pricing,
    bool WasAlreadyApplied);

public sealed record StandardQuoteDocumentDto(
    Quote Quote,
    IReadOnlyList<QuoteLine> Lines);

public sealed record TargetTotalRoundingLineResult(
    int ProductId,
    decimal AdjustedUnitPrice,
    decimal AdjustedDiscountPercent,
    decimal LineTotal);

public sealed record TargetTotalRoundingResult(
    decimal TargetGrandTotal,
    decimal CalculatedGrandTotal,
    decimal GlobalDiscountPercent,
    IReadOnlyList<TargetTotalRoundingLineResult> Lines);

public sealed record StandardQuotePaymentInput(
    PaymentMethod PaymentMethod,
    decimal Amount,
    string? Reference = null);

public sealed record InitialCustodyDeliveryLineInput(
    int ProductId,
    int Quantity);

public sealed record ConvertStandardQuoteToSaleCommand(
    Guid IdempotencyKey,
    int QuoteId,
    int WarehouseId,
    IReadOnlyList<StandardQuotePaymentInput> Payments,
    bool HoldInStoreAsCustody = false,
    decimal? ConversionExchangeRate = null,
    DateTime? DueDateUtc = null,
    string? Notes = null,
    IReadOnlyList<InitialCustodyDeliveryLineInput>? InitialDeliveredQuantities = null,
    string? ReceiverName = null);

public sealed record StandardQuoteConversionResult(
    int QuoteId,
    string QuoteNumber,
    int SalesOrderId,
    string SalesOrderNumber,
    QuoteFulfillmentStatus FulfillmentStatus,
    decimal ConvertedTryGrandTotal,
    decimal AppliedExchangeRate,
    int InitialDeliveredQuantity,
    int CustodyRemainingQuantity,
    bool WasAlreadyApplied);

public sealed record CustodyDeliveryLineInput(
    int QuoteLineId,
    int Quantity);

public sealed record RecordQuoteCustodyDeliveryCommand(
    Guid IdempotencyKey,
    int QuoteId,
    IReadOnlyList<CustodyDeliveryLineInput> Lines,
    string? ReceiverName = null,
    string? Notes = null);

public sealed record QuoteDeliveryRecordDto(
    int Id,
    int QuoteLineId,
    int ProductId,
    string ProductName,
    int QuantityDelivered,
    string DeliveredBy,
    string? ReceiverName,
    string? Notes,
    DateTime DeliveredAtUtc);

public sealed record RecordQuoteCustodyDeliveryResult(
    int QuoteId,
    string QuoteNumber,
    QuoteFulfillmentStatus FulfillmentStatus,
    int DeliveredNowQuantity,
    int RemainingCustodyQuantity,
    IReadOnlyList<QuoteDeliveryRecordDto> CreatedDeliveries,
    bool WasAlreadyApplied);

public sealed record CustomerLastProductPriceDto(
    int ProductId,
    decimal LastUnitPrice,
    DateTime LastSaleDateUtc,
    string SourceReference);

public sealed record CustomerCreditRiskSummaryDto(
    int CustomerId,
    decimal OpenReceivableBalance,
    decimal OverdueAmount,
    decimal PortfolioInstrumentTotal,
    decimal TotalRiskExposure,
    int OverdueDebtCount,
    DateTime? LastPaymentDateUtc,
    bool HasRiskWarning,
    string RiskSummaryText);

public sealed record CustodyQueueLineDto(
    int QuoteLineId,
    int ProductId,
    string ProductName,
    string ProductCode,
    string Unit,
    int OrderedQuantity,
    int DeliveredQuantity,
    int RemainingQuantity);

public sealed record CustodyQueueItemDto(
    int QuoteId,
    string QuoteNumber,
    int? SalesOrderId,
    string? SalesOrderNumber,
    int? CustomerId,
    string CustomerName,
    string CustomerPhone,
    int? WarehouseId,
    string WarehouseName,
    QuoteFulfillmentStatus FulfillmentStatus,
    DateTime ConvertedAtUtc,
    int DaysWaiting,
    int TotalOrderedQuantity,
    int TotalDeliveredQuantity,
    int TotalRemainingQuantity,
    decimal GrandTotal,
    string Currency,
    IReadOnlyList<CustodyQueueLineDto> Lines,
    IReadOnlyList<QuoteDeliveryRecordDto> Deliveries);

public sealed record CustodyQueuePagedResultDto(
    IReadOnlyList<CustodyQueueItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize);

public sealed record CreateShortageDraftPosResult(
    IReadOnlyList<string> CreatedPoNumbers,
    IReadOnlyList<int> CreatedPoIds,
    IReadOnlyList<string> UnassignedShortageNames,
    int TotalShortageItemCount,
    string SummaryMessage);

public sealed record MaterialReservationAlertDto(
    int QuoteId,
    string QuoteNumber,
    string CustomerName,
    string WarehouseName,
    DateTime ReservationExpiresAtUtc,
    bool IsExpired,
    int HoursRemaining,
    int LineCount,
    decimal GrandTotal,
    string Currency);

public sealed record MaterialCustodyAlertDto(
    int QuoteId,
    string QuoteNumber,
    string? SalesOrderNumber,
    string CustomerName,
    string WarehouseName,
    DateTime ConvertedAtUtc,
    int DaysWaiting,
    int RemainingQuantity,
    decimal GrandTotal,
    string Currency);

public sealed record MaterialQuoteAlertsSummaryDto(
    IReadOnlyList<MaterialReservationAlertDto> ExpiringOrExpiredReservations,
    IReadOnlyList<MaterialCustodyAlertDto> LongWaitingCustodies,
    int ExpiredReservationCount,
    int ExpiringSoonReservationCount,
    int TotalActiveCustodyCount,
    int LongWaitingCustodyCount);

public sealed record MaterialSaleReceiptLinePdfModel(
    string ProductName,
    string ProductCode,
    int Quantity,
    string Unit,
    decimal UnitPrice,
    decimal DiscountPercent,
    decimal LineTotal);

public sealed record MaterialSaleReceiptPaymentPdfModel(
    string PaymentMethodDisplay,
    decimal Amount,
    string? Reference);

public sealed record MaterialSaleReceiptPdfModel(
    string QuoteNumber,
    string SalesOrderNumber,
    DateTime SaleDateUtc,
    string CustomerName,
    string? CustomerPhone,
    string? CustomerAddress,
    string WarehouseName,
    string OriginalCurrency,
    decimal AppliedExchangeRate,
    decimal OriginalGrandTotal,
    decimal TryGrandTotal,
    string DeliveryStatusDisplay,
    IReadOnlyList<MaterialSaleReceiptLinePdfModel> Lines,
    IReadOnlyList<MaterialSaleReceiptPaymentPdfModel> Payments,
    string? Notes);

public sealed record CustodyDeliveryNoteLinePdfModel(
    string ProductName,
    string ProductCode,
    string? Barcode,
    string Unit,
    int OrderedQuantity,
    int PreviouslyDeliveredQuantity,
    int DeliveredNowQuantity,
    int RemainingCustodyQuantity);

public sealed record CustodyDeliveryNotePdfModel(
    string DocumentNumber,
    string QuoteNumber,
    string? SalesOrderNumber,
    DateTime DeliveryDateUtc,
    string CustomerName,
    string? CustomerPhone,
    string? CustomerAddress,
    string WarehouseName,
    string DeliveredBy,
    string? ReceiverName,
    string? Notes,
    IReadOnlyList<CustodyDeliveryNoteLinePdfModel> Lines);

// @anchor: wf1a-w05-quote-to-pos-dto
public sealed record ApprovedQuoteCartLineDto(
    int ProductId,
    string ProductName,
    string ProductCode,
    string Unit,
    int Quantity,
    decimal UnitPriceTry,
    decimal DiscountPercent,
    int TaxRate);

public sealed record ApprovedQuoteCartPayloadDto(
    int QuoteId,
    string QuoteNumber,
    int? CustomerId,
    string CustomerName,
    int? WarehouseId,
    string OriginalCurrency,
    decimal AppliedExchangeRate,
    decimal GlobalDiscountPercent,
    Guid ConversionIdempotencyKey,
    IReadOnlyList<ApprovedQuoteCartLineDto> Lines);
