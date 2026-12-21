using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record BossDigestDto(
    DateTime LocalDate,
    DateTime GeneratedAtUtc,
    decimal SalesGrossRevenue,
    decimal SalesReturnsTotal,
    decimal NetSalesRevenue,
    int SalesCount,
    decimal? GrossProfit,
    decimal? GrossMarginPct,
    bool CostMasked,
    decimal LiquidBalance,
    decimal DayCashIn,
    decimal DayCashOut,
    int CompletedJobsToday,
    int OverdueOpenJobs,
    int WaitingForPartsJobs,
    int CriticalStockCount,
    int OpenQuoteCostDriftCount,
    int DataHygieneCriticalCount);

// @anchor: su1a-u11-boss-digest-interface
public interface IBossDigestService
{
    Task<Result<BossDigestDto>> BuildTodayDigestAsync(
        DateTime? localDate = null,
        CancellationToken ct = default);
}
