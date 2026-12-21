using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record PickListLineDto(
    int ProductId,
    string ProductName,
    string Sku,
    string Unit,
    int TotalRequiredQty,
    int AlreadyInVehicleQty,
    int NetToLoadQty,
    int SourceWarehouseAvailableQty,
    bool IsShortage,
    string ContributingJobLabels);

public sealed record TechnicianPickListResultDto(
    int? TechnicianUserId,
    string TechnicianName,
    int SourceWarehouseId,
    string SourceWarehouseName,
    int? VehicleWarehouseId,
    string VehicleWarehouseName,
    DateTime GeneratedAtUtc,
    IReadOnlyList<int> JobIds,
    IReadOnlyList<PickListLineDto> Lines,
    int TotalShortageLines);

public sealed record TransferPickListRequest(
    int? TechnicianUserId,
    IReadOnlyList<int> ServiceJobIds,
    int SourceWarehouseId,
    int VehicleWarehouseId,
    string ActorName = "Sistem");

public sealed record TransferPickListResultDto(
    int TransferredProductLines,
    int TotalUnitsTransferred,
    IReadOnlyList<string> SkippedShortageNames);

public sealed record TechnicianPickListPdfModel(
    string TechnicianName,
    DateTime RouteDateUtc,
    string SourceWarehouseName,
    string VehicleWarehouseName,
    string JobSummaryText,
    IReadOnlyList<PickListLineDto> Lines);

// @anchor: wf3a-w09-field-logistics-interface
public interface IFieldLogisticsService
{
    Task<Result<TechnicianPickListResultDto>> BuildDailyPickListAsync(
        int? technicianUserId,
        IReadOnlyList<int> serviceJobIds,
        int sourceWarehouseId,
        int? vehicleWarehouseId,
        CancellationToken ct = default);

    Task<Result<TransferPickListResultDto>> TransferPickListToVehicleAsync(
        TransferPickListRequest request,
        CancellationToken ct = default);
}
