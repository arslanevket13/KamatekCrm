using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.DTOs.ServiceJobs;

public sealed record ServiceJobSaveRequest(
    ServiceJob Job,
    IReadOnlyCollection<ServiceJobItem> Items,
    bool IsEditing,
    string ChangedBy,
    ServiceJobQuickCustomerInput? QuickCustomer = null,
    ServiceJobNewAssetInput? NewAsset = null,
    ServiceJobDiscoveryProjectInput? DiscoveryProject = null);

public sealed record ServiceJobDiscoveryProjectInput(
    int? ExistingProjectId,
    string? ProjectTitle,
    StructureType? StructureType,
    string? DiscoverySummary,
    int? BlockCount,
    int? FloorCount,
    int? UnitCount);

public sealed record ServiceJobQuickCustomerInput(
    string FullName,
    string PhoneNumber);

public sealed record ServiceJobNewAssetInput(
    JobCategory Category,
    string Brand,
    string Model,
    string? SerialNumber,
    string? Location);

public sealed record JobShortageDraftPosResult(
    IReadOnlyList<int> CreatedPoIds,
    IReadOnlyList<string> CreatedPoNumbers,
    IReadOnlyList<string> UnassignedProductNames,
    int TotalShortageItems,
    string SummaryMessage);

public sealed record JobCompletionCollectionSummaryDto(
    int ServiceJobId,
    int? CustomerId,
    string CustomerName,
    decimal TotalBilled,
    decimal AlreadyCollected,
    decimal RemainingBalance,
    bool IsStockDeducted);

public sealed record ServiceJobSaveResult(
    int JobId,
    bool IsStockReserved,
    int ReservationCount,
    int CustomerId,
    int? CustomerAssetId,
    int? LinkedProjectId = null);

public sealed record ServiceJobDeleteResult(int JobId);

public sealed record ServiceJobStatusChangeResult(
    int JobId,
    JobStatus PreviousStatus,
    JobStatus CurrentStatus,
    DateTime? CompletedDate);

public sealed record ServiceJobQuoteConversionResult(
    int JobId,
    int CustomerId,
    JobStatus PreviousStatus,
    JobStatus CurrentStatus);

public sealed record RepairIntakeRequest(
    int CustomerId,
    bool IsNewAsset,
    int? ExistingAssetId,
    JobCategory Category,
    JobPriority Priority,
    string? DeviceTypeName,
    string? DeviceBrand,
    string? DeviceModel,
    string? SerialNumber,
    string? AssetLocation,
    string FaultSymptom,
    string? Description,
    string? PhysicalCondition,
    IReadOnlyList<string> Accessories,
    string? DeviceProfileJson,
    decimal LaborCost,
    IReadOnlyList<string> SourcePhotoPaths,
    string CreatedBy,
    int? RepairDeviceCategoryId = null,
    int? RepairDeviceTypeId = null,
    string? CustomCategoryName = null,
    string? CustomDeviceTypeName = null,
    string? DynamicSpecsJson = null,
    string? ReceivedAccessoriesJson = null);

public sealed record RepairIntakeResult(
    int JobId,
    int? CustomerAssetId,
    bool IsRepeatRepair,
    int? PreviousJobId,
    string JobNumber,
    ServiceJob? CreatedJob = null);

public sealed record RepairRepeatCheckResult(
    int PreviousJobId,
    DateTime CreatedDateUtc,
    DateTime? WarrantyEndDateUtc,
    string? WarrantyScopeNote);

public sealed record RepairDetailsUpdateRequest(
    int JobId,
    string? DeviceBrand,
    string? DeviceModel,
    string? SerialNumber,
    string? Description,
    string? Accessories,
    decimal LaborCost,
    decimal DiscountAmount,
    string ChangedBy,
    int? RepairDeviceCategoryId = null,
    int? RepairDeviceTypeId = null,
    string? CustomCategoryName = null,
    string? CustomDeviceTypeName = null,
    string? DynamicSpecsJson = null,
    string? ReceivedAccessoriesJson = null);
