using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Pos;

public sealed record PosWarehouseDto(
    int Id,
    string Name,
    bool IsQuarantine);

public sealed record PosProductDto(
    int ProductId,
    string ProductName,
    string Sku,
    string Barcode,
    string Unit,
    decimal SalePrice,
    decimal PurchasePrice,
    int VatRate,
    string? ImagePath,
    int PhysicalStock,
    int ReservedOrCustodyStock,
    int AvailableStock,
    string CategoryName);

public sealed record PosWorkspaceDto(
    IReadOnlyList<PosWarehouseDto> Warehouses,
    int? DefaultWarehouseId,
    IReadOnlyList<PosProductDto> QuickAccessProducts,
    bool CanViewCost);

public sealed record PosCustomerDto(
    int Id,
    string CustomerCode,
    string FullName,
    string CompanyName,
    string PhoneNumber,
    string City,
    string District);

public sealed record PosCustomerCreditRiskDto(
    int CustomerId,
    decimal OpenReceivableBalance,
    decimal OverdueAmount,
    decimal TotalRiskExposure,
    decimal AdvanceCreditBalance,
    int OpenDebtCount,
    DateTime? LastPaymentDateUtc);

public sealed record PosDailyCashSummaryDto(
    DateTime LocalDate,
    int SalesCount,
    decimal GrossSalesTotal,
    decimal CashTotal,
    decimal CardTotal,
    decimal BankTransferTotal,
    decimal OnAccountTotal,
    int ReturnCount,
    decimal ReturnsTotal,
    decimal CashReturnsTotal,
    decimal NetCashDrawerTotal,
    decimal NetDailyTurnover,
    int CustodySalesCount);
