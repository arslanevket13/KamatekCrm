using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.DTOs.Transactions;

public sealed record PurchaseLineInput(
    int? ProductId,
    string ProductName,
    int Quantity,
    decimal UnitPrice,
    decimal DiscountAmount,
    decimal TaxRate,
    decimal LineTotal,
    string? Sku = null,
    string? Barcode = null,
    string? Unit = null);

public sealed record CreatePurchaseCommand(
    int SupplierId,
    string InvoiceNumber,
    DateTime OrderDate,
    IReadOnlyCollection<PurchaseLineInput> Lines,
    string? Notes,
    string CreatedBy,
    string IdempotencyKey,
    bool ReceiveImmediately = false,
    int? WarehouseId = null,
    IReadOnlyCollection<PaymentAllocationInput>? Settlements = null);

public sealed record WaitingRepairMatchDto(
    int JobId,
    string JobCode,
    string CustomerName,
    string DeviceSummary,
    IReadOnlyList<string> MatchedProductNames,
    bool AllRequiredPartsAvailable = false);

public sealed record PriceSpikeWarningDto(
    int ProductId,
    string ProductName,
    decimal OldCost,
    decimal NewCost,
    decimal SpikePercent);

public sealed record PriceProtectionSuggestionDto(
    int ProductId,
    string ProductName,
    decimal OldCost,
    decimal NewCost,
    decimal CurrentSalePrice,
    decimal CurrentMarginPercent,
    decimal TargetMarginPercent,
    decimal SuggestedSalePrice,
    bool CostMasked = false);

public sealed record SalePriceUpdateItem(
    int ProductId,
    decimal NewSalePrice,
    decimal? NewMinMarginPercent = null);

public sealed record PurchaseCommandResult(
    int PurchaseOrderId,
    decimal TotalAmount,
    bool WasAlreadyProcessed,
    int? ReceiptId = null,
    PurchaseStatus? NewStatus = null,
    IReadOnlyList<PriceSpikeWarningDto>? PriceSpikeWarnings = null,
    IReadOnlyList<WaitingRepairMatchDto>? WaitingRepairs = null,
    IReadOnlyList<PriceProtectionSuggestionDto>? PriceProtectionSuggestions = null);

public sealed record ReceivePurchaseCommand(
    int PurchaseOrderId,
    int WarehouseId,
    IReadOnlyCollection<PaymentAllocationInput> Settlements,
    string CreatedBy,
    string IdempotencyKey);

public sealed record CancelPurchaseCommand(int PurchaseOrderId, string Reason, string CancelledBy);

public sealed record ReturnablePurchaseLineDto(
    int PurchaseOrderItemId,
    int ProductId,
    string ProductName,
    int ReceivedQuantity,
    int ReturnedQuantity,
    int RemainingQuantity,
    decimal RemainingAmount);

public sealed record ReturnablePurchaseDto(
    int PurchaseOrderId,
    string InvoiceNumber,
    int? OriginalWarehouseId,
    decimal ExternalSettlementRemaining,
    bool RequiresLegacySettlementOverride,
    IReadOnlyCollection<ReturnablePurchaseLineDto> Lines);

public sealed record PurchaseReturnLineInput(int PurchaseOrderItemId, int Quantity, int SourceWarehouseId);

public sealed record ReturnPurchaseCommand(
    int PurchaseOrderId,
    IReadOnlyCollection<PurchaseReturnLineInput> Lines,
    PaymentMethod SettlementMethod,
    string? SettlementReference,
    string Reason,
    string? Notes,
    string CreatedBy,
    string IdempotencyKey,
    bool LegacySettlementOverride = false);

public sealed record PartialReceiptLineInput(
    int PurchaseOrderItemId,
    int QuantityReceived,
    decimal? UnitCost = null,
    decimal? VatRate = null);

public sealed record PartialReceiptRequest(
    int PurchaseOrderId,
    int WarehouseId,
    IReadOnlyCollection<PartialReceiptLineInput> Lines,
    IReadOnlyCollection<PaymentAllocationInput>? Settlements,
    string? WaybillNumber,
    string? InvoiceNumber,
    DateTime? PaymentDueDateUtc,
    string? Notes,
    string CreatedBy,
    string IdempotencyKey);

public sealed record RecordSupplierPaymentCommand(
    int SupplierId,
    decimal Amount,
    PaymentMethod PaymentMethod,
    string? ReferenceNo,
    string? Description,
    int? PurchaseOrderId,
    string CreatedBy,
    DateTime? DueDateUtc = null);

public sealed record SupplierLedgerEntryDto(
    long Id,
    int SupplierId,
    int? PurchaseOrderId,
    int? PurchaseOrderReceiptId,
    SupplierTransactionType Type,
    PaymentMethod PaymentMethod,
    decimal Amount,
    DateTime? DueDateUtc,
    string ReferenceNo,
    string Description,
    DateTime CreatedAtUtc,
    string CreatedBy,
    bool IsReversed = false,
    long? ReversedTransactionId = null,
    string? ReversalReason = null);

public sealed record SupplierAgingSummaryDto(
    decimal CurrentNotDue,
    decimal Overdue1To30,
    decimal Overdue31To60,
    decimal Overdue61Plus,
    decimal TotalBalance,
    decimal OverdueTotal);

public sealed record UpcomingSupplierDueDto(
    int SupplierId,
    string SupplierName,
    int? PurchaseOrderId,
    string ReferenceNo,
    decimal Amount,
    decimal SupplierBalance,
    DateTime DueDateUtc,
    bool IsOverdue);

public sealed record SavePurchaseOrderDocumentCommand(
    int PurchaseOrderId,
    int? PurchaseOrderReceiptId,
    string FileName,
    string RelativePath,
    string MimeType,
    long SizeBytes,
    string Sha256,
    string UploadedBy);

public sealed record PurchaseOrderDocumentDto(
    long Id,
    int PurchaseOrderId,
    int? PurchaseOrderReceiptId,
    string FileName,
    string RelativePath,
    string MimeType,
    long SizeBytes,
    string Sha256,
    DateTime UploadedAtUtc,
    string UploadedBy);
