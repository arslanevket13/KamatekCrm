using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record VehicleKitTemplateDto(
    int Id,
    string Name,
    int ProductId,
    string ProductName,
    string Sku,
    int MinQuantity,
    bool IsActive);

public sealed record VehicleKitShortageDto(
    int ProductId,
    string ProductName,
    string Sku,
    int MinQuantity,
    int CurrentVehicleQty,
    int ShortageQty,
    int SourceAvailableQty);

public sealed record CompletionPhotoGateResultDto(
    int ServiceJobId,
    bool IsInstallation,
    int PhotoCount,
    bool IsGatePassed,
    string Message);

public sealed record RouteFuelAnomalyRowDto(
    int UserId,
    string TechnicianName,
    DateTime LocalDate,
    double PlannedKm,
    decimal FuelExpense,
    decimal CostPerKm,
    decimal FleetMedianCostPerKm,
    bool IsAnomaly);

// @anchor: su4a-u10-van-kit-fuel-interface
public interface IVanKitAndFuelService
{
    Task<Result<IReadOnlyList<VehicleKitTemplateDto>>> GetKitTemplatesAsync(CancellationToken ct = default);

    Task<Result<int>> SaveKitTemplateItemAsync(
        string name,
        int productId,
        int minQuantity,
        string actorName,
        CancellationToken ct = default);

    Task<Result<bool>> DeleteKitTemplateItemAsync(
        int templateId,
        string actorName,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<VehicleKitShortageDto>>> EvaluateVehicleKitShortagesAsync(
        int sourceWarehouseId,
        int vehicleWarehouseId,
        CancellationToken ct = default);

    Task<Result<int>> ReplenishVehicleKitAsync(
        int sourceWarehouseId,
        int vehicleWarehouseId,
        string actorName,
        CancellationToken ct = default);

    Task<Result<CompletionPhotoGateResultDto>> CheckCompletionPhotoGateAsync(
        int serviceJobId,
        CancellationToken ct = default);

    Task<Result<bool>> RecordPhotoGateOverrideAsync(
        int serviceJobId,
        string overrideReason,
        string actorName,
        CancellationToken ct = default);

    Task<Result<bool>> RecordJobFuelExpenseAsync(
        int serviceJobId,
        decimal amount,
        string actorName,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<RouteFuelAnomalyRowDto>>> GetRouteFuelAnomalyReportAsync(
        int days = 30,
        CancellationToken ct = default);
}
