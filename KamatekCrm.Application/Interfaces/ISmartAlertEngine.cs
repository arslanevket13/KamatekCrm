using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public enum SmartAlertCategory
{
    TechnicianConflict = 0,
    InstallationStockShortage = 1,
    SlaOrHotQuoteBreach = 2,
    SupplierDeliveryDiscrepancy = 3
}

public enum SmartAlertSeverity
{
    Info = 0,
    Warning = 1,
    Critical = 2
}

public sealed record SmartAlertDto(
    SmartAlertCategory Category,
    SmartAlertSeverity Severity,
    string EntityType,
    int EntityId,
    string Title,
    string Detail,
    DateTime? DueDateUtc,
    string? SuggestedAction);

public sealed record ScheduleSlotCheckResult(
    bool HasConflict,
    IReadOnlyList<string> ConflictingJobSummaries,
    IReadOnlyList<DateTime> SuggestedFreeSlotsUtc);

/// <summary>
/// Çakışma, stok eksikliği, SLA/sıcak teklif aşımı ve tedarikçi teslimat aksaklıklarını
/// proaktif hesaplayan çekirdek uyarı motoru.
/// </summary>
public interface ISmartAlertEngine
{
    Task<Result<ScheduleSlotCheckResult>> CheckTechnicianSlotAsync(
        int technicianId,
        DateTime proposedStartUtc,
        int durationMinutes = 120,
        int? excludeJobId = null,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SmartAlertDto>>> EvaluateProactiveAlertsAsync(
        int installationStockLookaheadDays = 3,
        int hotQuoteHours = 48,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);
}
