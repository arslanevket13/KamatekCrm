using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record DuplicateInvoiceWarningDto(
    int ExistingPurchaseOrderId,
    string InvoiceNumber,
    DateTime OrderDateUtc,
    decimal TotalAmount,
    string Message);

public sealed record ReplenishmentItemDto(
    int ProductId,
    string ProductName,
    string Sku,
    int CurrentStock,
    int MinStockLevel,
    int OpenJobRequiredQty,
    int OpenPoPendingQty,
    int SuggestedOrderQty,
    decimal? LastUnitCost,
    bool CostMasked);

public sealed record ReplenishmentSupplierGroupDto(
    int? SupplierId,
    string SupplierName,
    int TotalLineCount,
    int TotalSuggestedUnits,
    IReadOnlyList<ReplenishmentItemDto> Items);

// @anchor: su1a-u04-smart-purchasing-guard-interface
public interface ISmartPurchasingGuardService
{
    Task<Result<DuplicateInvoiceWarningDto?>> CheckDuplicateSupplierInvoiceAsync(
        int supplierId,
        string? invoiceNumber,
        int? excludePoId = null,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<ReplenishmentSupplierGroupDto>>> GetConsolidatedReplenishmentPreviewAsync(
        CancellationToken ct = default);
}
