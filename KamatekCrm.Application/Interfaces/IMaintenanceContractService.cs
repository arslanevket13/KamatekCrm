using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record CreateMaintenanceFromJobRequest(
    int CustomerId,
    string Title,
    int FrequencyInMonths,
    decimal PricePerVisit,
    string? JobDescriptionTemplate = null,
    string CreatedBy = "Sistem");

public sealed record MaintenanceContractDto(
    int Id,
    int? CustomerId,
    string CustomerName,
    string Title,
    bool IsActive,
    DateTime NextDueDateUtc,
    int FrequencyInMonths,
    decimal PricePerVisit,
    string JobDescriptionTemplate,
    string? LastGeneratedPeriodKey);

public sealed record MaintenanceReminderRunResult(
    int ScannedCount,
    int ClaimedAndCreatedCount);

// @anchor: wf3a-w07-maintenance-service-interface
public interface IMaintenanceContractService
{
    Task<Result<MaintenanceContractDto>> CreateFromCompletedInstallationAsync(
        CreateMaintenanceFromJobRequest request,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<MaintenanceContractDto>>> GetContractsForCustomerAsync(
        int customerId,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<MaintenanceContractDto>>> GetUpcomingContractsAsync(
        int withinDays = 30,
        CancellationToken ct = default);

    Task<Result<MaintenanceContractDto>> AdvanceContractToNextCycleAsync(
        int contractId,
        string actorName,
        CancellationToken ct = default);

    Task<Result<MaintenanceReminderRunResult>> ProcessDueMaintenanceRemindersAsync(
        int leadDays = 15,
        CancellationToken ct = default);
}
