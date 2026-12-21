using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record ShiftHandoverDossierDto(
    DateTime LocalDate,
    DateTime GeneratedAtUtc,
    decimal? DayCashVariance,
    int UnfinishedCriticalJobsCount,
    int ParkedPosCartsCount,
    int DueCallbacksCount,
    int WaitingForPartsJobsCount,
    string SummaryText);

public sealed record TechnicianDurationCalibrationDto(
    int? TechnicianUserId,
    string TechnicianName,
    WorkOrderType WorkOrderType,
    int SampleCount,
    int EstimatedMinutes,
    int MedianActualMinutes,
    decimal DriftPercent,
    bool IsDriftWarning);

public sealed record LossPreventionAlertDto(
    DateTime TimestampLocal,
    string AlertType,
    string ActorName,
    string Description,
    string Severity,
    string EntityType,
    int EntityId);

// @anchor: su2a-u08-operations-radar-interface
public interface IOperationsRadarService
{
    Task<Result<ShiftHandoverDossierDto>> BuildShiftHandoverDossierAsync(
        DateTime? localDate = null,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<TechnicianDurationCalibrationDto>>> GetTechnicianDurationCalibrationAsync(
        int days = 90,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<LossPreventionAlertDto>>> GetLossPreventionRadarAsync(
        int days = 14,
        CancellationToken ct = default);
}
