using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su1a-u11-boss-digest-service
public sealed class BossDigestService : IBossDigestService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;
    private readonly IQuoteCostDriftService? _costDriftService;
    private readonly IDataHygieneService? _hygieneService;
    private readonly IFinanceReadService? _financeReadService;

    public BossDigestService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null,
        IQuoteCostDriftService? costDriftService = null,
        IDataHygieneService? hygieneService = null,
        IFinanceReadService? financeReadService = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
        _costDriftService = costDriftService;
        _hygieneService = hygieneService;
        _financeReadService = financeReadService;
    }

    public async Task<Result<BossDigestDto>> BuildTodayDigestAsync(
        DateTime? localDate = null,
        CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        var nowUtc = DateTime.UtcNow;
        var targetLocalDate = (localDate ?? nowUtc.Add(TurkeyOffset)).Date;
        var startUtc = DateTime.SpecifyKind(targetLocalDate - TurkeyOffset, DateTimeKind.Utc);
        var endUtc = startUtc.AddDays(1);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var salesGross = await ctx.SalesOrders.AsNoTracking()
            .Where(s => s.Date >= startUtc && s.Date < endUtc)
            .SumAsync(s => (decimal?)s.TotalAmount, ct) ?? 0m;

        var salesCount = await ctx.SalesOrders.AsNoTracking()
            .CountAsync(s => s.Date >= startUtc && s.Date < endUtc, ct);

        var returnsTotal = await ctx.SalesReturns.AsNoTracking()
            .Where(r => r.Date >= startUtc && r.Date < endUtc && r.Status == ReturnStatus.Completed)
            .SumAsync(r => (decimal?)r.TotalAmount, ct) ?? 0m;

        var netRevenue = Math.Max(0m, salesGross - returnsTotal);

        decimal? grossProfit = null;
        decimal? grossMarginPct = null;
        if (canViewCost && salesCount > 0)
        {
            var cogs = await ctx.SalesOrderItems.AsNoTracking()
                .Where(i => i.SalesOrder.Date >= startUtc && i.SalesOrder.Date < endUtc)
                .Join(ctx.Products.AsNoTracking(),
                    i => i.ProductId,
                    p => p.Id,
                    (i, p) => (decimal)i.Quantity * (p.AverageCost > 0m ? p.AverageCost : p.PurchasePrice))
                .SumAsync(ct);

            grossProfit = Math.Round(netRevenue - cogs, 2);
            grossMarginPct = netRevenue > 0m ? Math.Round((grossProfit.Value / netRevenue) * 100m, 1) : 0m;
        }

        var dayCashIn = await ctx.CashTransactions.AsNoTracking()
            .Where(c => c.Date >= startUtc && c.Date < endUtc
                        && (c.TransactionType == CashTransactionType.Income
                            || c.TransactionType == CashTransactionType.CashIncome
                            || c.TransactionType == CashTransactionType.CardIncome
                            || c.TransactionType == CashTransactionType.TransferIncome))
            .SumAsync(c => (decimal?)c.Amount, ct) ?? 0m;

        var dayCashOut = await ctx.CashTransactions.AsNoTracking()
            .Where(c => c.Date >= startUtc && c.Date < endUtc
                        && (c.TransactionType == CashTransactionType.Expense
                            || c.TransactionType == CashTransactionType.CashExpense
                            || c.TransactionType == CashTransactionType.CardExpense
                            || c.TransactionType == CashTransactionType.TransferExpense))
            .SumAsync(c => (decimal?)c.Amount, ct) ?? 0m;

        decimal liquidBalance = dayCashIn - dayCashOut;
        if (_financeReadService is not null)
        {
            var pulseRes = await _financeReadService.GetFinancePulseForDashboardAndAgendaAsync(7, ct);
            if (pulseRes.IsSuccess && pulseRes.Value is not null)
                liquidBalance = pulseRes.Value.TotalLiquidBalance;
        }

        var completedJobsToday = await ctx.ServiceJobs.AsNoTracking()
            .CountAsync(j => !j.IsDeleted && j.CompletedDate >= startUtc && j.CompletedDate < endUtc, ct);

        var overdueOpenJobs = await ctx.ServiceJobs.AsNoTracking()
            .CountAsync(j => !j.IsDeleted
                             && j.SlaDeadline.HasValue && j.SlaDeadline.Value < nowUtc
                             && j.Status != JobStatus.Completed
                             && j.Status != JobStatus.Cancelled
                             && j.Status != JobStatus.Delivered
                             && j.Status != JobStatus.Rejected, ct);

        var waitingForPartsJobs = await ctx.ServiceJobs.AsNoTracking()
            .CountAsync(j => !j.IsDeleted && j.Status == JobStatus.WaitingForParts, ct);

        var criticalStockCount = await ctx.Products.AsNoTracking()
            .CountAsync(p => !p.IsDeleted && p.TotalStockQuantity <= p.MinStockLevel, ct);

        int driftCount = 0;
        if (_costDriftService is not null)
        {
            var drift = await _costDriftService.GetOpenQuoteCostDriftAsync(null, ct);
            if (drift.IsSuccess && drift.Value is not null)
                driftCount = drift.Value.AffectedQuotesCount;
        }

        int hygieneCriticalCount = 0;
        if (_hygieneService is not null)
        {
            var hygiene = await _hygieneService.RunDiagnosticScanAsync(ct);
            if (hygiene.IsSuccess && hygiene.Value is not null)
                hygieneCriticalCount = hygiene.Value.CriticalCount;
        }

        return Result.Success(new BossDigestDto(
            targetLocalDate,
            nowUtc,
            salesGross,
            returnsTotal,
            netRevenue,
            salesCount,
            grossProfit,
            grossMarginPct,
            !canViewCost,
            liquidBalance,
            dayCashIn,
            dayCashOut,
            completedJobsToday,
            overdueOpenJobs,
            waitingForPartsJobs,
            criticalStockCount,
            driftCount,
            hygieneCriticalCount));
    }
}
