using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Suppliers;

public sealed record SupplierContactDto(
    int Id,
    int SupplierId,
    string FullName,
    string RoleTitle,
    string Phone,
    string Email,
    bool IsPrimary,
    string? Notes,
    DateTime CreatedAtUtc);

public sealed record SupplierContactRequest(
    int Id,
    int SupplierId,
    string FullName,
    string RoleTitle,
    string Phone,
    string Email,
    bool IsPrimary,
    string? Notes);

public sealed record SupplierDocumentDto(
    long Id,
    int SupplierId,
    long? SupplierTransactionId,
    string Category,
    string FileName,
    string RelativePath,
    string MimeType,
    long SizeBytes,
    string Sha256,
    DateTime UploadedAtUtc,
    string UploadedBy);

public sealed record SupplierCatalogComparisonDto(
    int Id,
    int SupplierId,
    int ProductId,
    string ProductSku,
    string ProductName,
    string SupplierSku,
    decimal? LastUnitCost,
    string Currency,
    int LeadTimeDays,
    int MinOrderQty,
    DateTime? LastPurchasedAtUtc,
    bool IsPreferred,
    string? CheapestSupplierName,
    decimal? CheapestUnitCost,
    decimal? CostDiffPercent,
    string? FastestSupplierName,
    int? FastestLeadTimeDays);

public sealed record SupplierProductUpsertRequest(
    int SupplierId,
    int ProductId,
    string SupplierSku,
    decimal LastUnitCost,
    string Currency,
    int LeadTimeDays,
    int MinOrderQty,
    bool IsPreferred);

public sealed record SupplierPerformanceScorecardDto(
    int TotalOrderCount,
    decimal? OnTimeDeliveryRatePercent,
    decimal? AverageDeliveryDays,
    decimal? ReturnDefectRatePercent,
    decimal? Last12MonthsVolume,
    DateTime? LastOrderDateUtc);

public sealed record SupplierRmaDto(
    int Id,
    string RmaNumber,
    int SupplierId,
    string SupplierName,
    int ProductId,
    string ProductSku,
    string ProductName,
    int? PurchaseOrderId,
    int? ServiceJobId,
    int? WarehouseId,
    bool StockDeductedOnSend,
    string? SerialNumber,
    int Quantity,
    decimal? UnitCost,
    KamatekCrm.Shared.Enums.SupplierRmaStatus Status,
    string Reason,
    string? ResolutionNote,
    decimal? CreditNoteAmount,
    long? SupplierTransactionId,
    DateTime SentAtUtc,
    DateTime? ResolvedAtUtc,
    string CreatedBy)
{
    public bool IsOpen => Status is KamatekCrm.Shared.Enums.SupplierRmaStatus.Sent or KamatekCrm.Shared.Enums.SupplierRmaStatus.Inspecting;
    public string StatusDisplay => Status switch
    {
        KamatekCrm.Shared.Enums.SupplierRmaStatus.Sent => "Gönderildi",
        KamatekCrm.Shared.Enums.SupplierRmaStatus.Inspecting => "İncelemede",
        KamatekCrm.Shared.Enums.SupplierRmaStatus.Replaced => "Değişim",
        KamatekCrm.Shared.Enums.SupplierRmaStatus.CreditNote => "Alacak Dekontu",
        KamatekCrm.Shared.Enums.SupplierRmaStatus.Rejected => "Red",
        _ => Status.ToString()
    };
}

public sealed record CreateSupplierRmaRequest(
    int SupplierId,
    int ProductId,
    int Quantity,
    string? SerialNumber,
    int? PurchaseOrderId,
    int? ServiceJobId,
    bool DeductFromWarehouse,
    int? WarehouseId,
    string Reason,
    string CreatedBy);

public sealed record SupplierRmaResolveRequest(
    KamatekCrm.Shared.Enums.SupplierRmaStatus NewStatus,
    decimal CreditNoteAmount,
    int? TargetWarehouseId,
    string? ReplacementSerialNumber,
    string? ResolutionNote,
    string Actor);

public sealed record CriticalPoDraftResult(
    int? PurchaseOrderId,
    string? InvoiceNumber,
    int LineCount,
    decimal TotalAmount,
    string Message);

public sealed record SupplierCategoryCardDto(
    int SupplierId,
    string Name,
    string CompanyName,
    string Phone,
    string Email,
    string? LogoPath,
    decimal OpenBalance,
    int OpenRmaCount,
    DateTime? NextReminderDueAtUtc,
    DateTime? LastInteractionAtUtc,
    IReadOnlyList<string> Categories,
    bool IsActive);

public sealed record SupplierCategoryGroupDto(
    string CategoryName,
    int SupplierCount,
    IReadOnlyList<SupplierCategoryCardDto> Suppliers);

// @anchor: wf2a-w06-w08-dtos
public sealed record CreateRmaFromJobRequest(
    int ServiceJobId,
    int SupplierId,
    int ProductId,
    string DefectReason,
    string? SerialNumber = null,
    int? WarehouseId = null,
    bool DeductFromWarehouse = false,
    string CreatedBy = "Sistem");

public sealed record ServiceJobLoanerDto(
    int Id,
    int ServiceJobId,
    int? CustomerId,
    int? ProductId,
    int? WarehouseId,
    string DeviceDescription,
    string? SerialNumber,
    DateTime IssuedAtUtc,
    DateTime? ReturnedAtUtc,
    string IssuedBy,
    string? Notes);

public sealed record IssueLoanerDeviceRequest(
    int ServiceJobId,
    string DeviceDescription,
    string? SerialNumber = null,
    int? ProductId = null,
    int? WarehouseId = null,
    string? Notes = null,
    string IssuedBy = "Sistem");

public sealed record QuarantineHandoffResultDto(
    int SalesReturnItemId,
    string ActionType,
    int CreatedEntityId,
    string CreatedEntityCode);
