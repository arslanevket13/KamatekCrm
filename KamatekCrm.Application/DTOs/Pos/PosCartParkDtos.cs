using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Pos;

public sealed record ParkPosCartItemInput(
    int ProductId,
    int Quantity,
    decimal UnitPrice,
    decimal DiscountPercent,
    int TaxRate = 20,
    string? ProductName = null);

public sealed record ParkPosCartRequest(
    int WarehouseId,
    int? CustomerId,
    string Label,
    string CashierName,
    decimal GlobalDiscountPercent,
    IReadOnlyList<ParkPosCartItemInput> Items,
    int ExpiresInHours = 48);

public sealed record ParkedPosCartSummaryDto(
    int Id,
    int WarehouseId,
    string WarehouseName,
    int? CustomerId,
    string CustomerName,
    string Label,
    string CashierName,
    decimal GlobalDiscountPercent,
    int ItemCount,
    decimal EstimatedTotal,
    DateTime ParkedAtUtc,
    DateTime? ExpiresAtUtc)
{
    public DateTime ParkedAtLocal => ParkedAtUtc.ToLocalTime();
}

public sealed record RestoredPosCartItemDto(
    int ProductId,
    string ProductName,
    string Sku,
    string Barcode,
    string Unit,
    int RequestedQuantity,
    int AdjustedQuantity,
    decimal UnitPrice,
    decimal CurrentSalePrice,
    decimal PurchasePrice,
    decimal DiscountPercent,
    int TaxRate,
    int PhysicalStock,
    int ReservedOrCustodyStock,
    int AvailableStock);

public sealed record RestoredPosCartDto(
    int ParkedCartId,
    int WarehouseId,
    PosCustomerDto? Customer,
    string Label,
    string CashierName,
    decimal GlobalDiscountPercent,
    DateTime ParkedAtUtc,
    IReadOnlyList<RestoredPosCartItemDto> Items,
    IReadOnlyList<string> Warnings);
