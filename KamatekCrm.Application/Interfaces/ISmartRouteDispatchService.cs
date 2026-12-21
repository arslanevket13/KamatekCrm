using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record RouteStopInputDto(
    int Id,
    int? ServiceJobId,
    int? CustomerId,
    double Latitude,
    double Longitude,
    string Address,
    string Title,
    string CustomerName,
    string CustomerPhone,
    string Description,
    JobPriority Priority,
    WorkOrderType WorkOrderType,
    DateTime? ScheduledDate,
    int? EstimatedDurationMinutes,
    int OrderIndex,
    bool IsVisited,
    bool IsLocked,
    DateTime? ActualArrivalUtc = null);

public sealed record RouteStopOptimizedDto(
    int Id,
    int? ServiceJobId,
    int? CustomerId,
    double Latitude,
    double Longitude,
    string Address,
    string Title,
    string CustomerName,
    string CustomerPhone,
    string Description,
    JobPriority Priority,
    WorkOrderType WorkOrderType,
    DateTime? ScheduledDate,
    int OrderIndex,
    bool IsVisited,
    bool IsLocked,
    double EstimatedTravelKm,
    int EstimatedTravelMinutes,
    int ServiceDurationMinutes,
    DateTime? EstimatedArrivalUtc,
    DateTime? ActualArrivalUtc);

public sealed record RouteOptimizationResultDto(
    IReadOnlyList<RouteStopOptimizedDto> Stops,
    double TotalRoadKm,
    int TotalTravelMinutes,
    int TotalServiceMinutes,
    int ShiftMinutesCap,
    bool IsOverShiftCap,
    int OverflowMinutes);

public sealed record MultiTechTechnicianSummaryDto(
    int UserId,
    string TechnicianName,
    string? Phone,
    string? VehiclePlate,
    int? VehicleWarehouseId,
    int StopCount,
    double TotalRoadKm,
    int TotalShiftMinutes,
    int ShiftMinutesCap,
    bool IsOverShiftCap,
    IReadOnlyList<RouteStopOptimizedDto> Stops);

public sealed record MultiTechDispatchResultDto(
    DateTime LocalDate,
    IReadOnlyList<MultiTechTechnicianSummaryDto> TechnicianRoutes,
    int UnassignedJobCount,
    IReadOnlyList<string> Warnings);

public sealed record NearestTechnicianSuggestionDto(
    int UserId,
    string TechnicianName,
    string? Phone,
    double DistanceKm,
    int EstimatedTravelMinutes,
    int CurrentLoadMinutes,
    int FreeShiftMinutes,
    string LocationSource);

// @anchor: rp1a-smart-route-dispatch-interface
public interface ISmartRouteDispatchService
{
    int GetDefaultServiceDurationMinutes(WorkOrderType workOrderType);

    Task<Result<RouteOptimizationResultDto>> OptimizeRouteAsync(
        IReadOnlyList<RouteStopInputDto> stops,
        double? officeLatitude = null,
        double? officeLongitude = null,
        int shiftMinutesCap = 480,
        DateTime? localRouteDate = null,
        CancellationToken ct = default);

    Task<Result<int>> SaveRouteAsync(
        int technicianUserId,
        DateTime localRouteDate,
        IReadOnlyList<RouteStopOptimizedDto> stops,
        string actorName,
        CancellationToken ct = default);

    Task<Result<bool>> ToggleStopLockAsync(
        int routePointId,
        int? serviceJobId,
        bool isLocked,
        string actorName,
        CancellationToken ct = default);

    Task<Result<MultiTechDispatchResultDto>> AutoDispatchMultiTechAsync(
        DateTime localRouteDate,
        double? officeLatitude = null,
        double? officeLongitude = null,
        string actorName = "Sistem",
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<NearestTechnicianSuggestionDto>>> SuggestNearestTechnicianAsync(
        double latitude,
        double longitude,
        DateTime localRouteDate,
        int top = 5,
        CancellationToken ct = default);
}
