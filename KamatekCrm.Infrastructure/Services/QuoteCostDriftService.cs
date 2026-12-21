using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su1a-u02-quote-cost-drift-service
public sealed class QuoteCostDriftService : IQuoteCostDriftService
{
    private const decimal DriftThresholdPercent = 3.0m;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;

    public QuoteCostDriftService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
    }

    public async Task<Result<QuoteCostDriftSummaryDto>> GetOpenQuoteCostDriftAsync(
        int? quoteId = null,
        CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        var cutoffUtc = DateTime.UtcNow.AddDays(-366);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var query = ctx.QuoteLines.AsNoTracking()
            .Where(l => !l.Quote.IsDeleted
                        && l.Quote.Date >= cutoffUtc
                        && l.Quote.ConvertedSalesOrderId == null
                        && (l.Quote.Status == QuoteStatus.Draft || l.Quote.Status == QuoteStatus.Sent));

        if (quoteId is > 0)
            query = query.Where(l => l.QuoteId == quoteId.Value);

        var lines = await query
            .Select(l => new
            {
                l.QuoteId,
                l.Quote.QuoteNumber,
                l.ProductId,
                l.ProductName,
                QuotedCost = l.PurchasePrice,
                l.UnitPrice,
                LiveAvgCost = l.Product.AverageCost,
                LivePurchasePrice = l.Product.PurchasePrice
            })
            .Take(1000)
            .ToListAsync(ct);

        var flagged = new List<QuoteCostDriftItemDto>();
        decimal maxPct = 0m;
        int negMarginCount = 0;

        foreach (var line in lines)
        {
            var liveCost = line.LiveAvgCost > 0m ? line.LiveAvgCost : line.LivePurchasePrice;
            if (liveCost <= 0m) continue;

            decimal increasePct = 0m;
            if (line.QuotedCost > 0m)
                increasePct = Math.Round(((liveCost - line.QuotedCost) / line.QuotedCost) * 100m, 1);

            var isNegMargin = line.UnitPrice > 0m && line.UnitPrice < liveCost;
            if (increasePct < DriftThresholdPercent && !isNegMargin)
                continue;

            if (increasePct > maxPct) maxPct = increasePct;
            if (isNegMargin) negMarginCount++;

            flagged.Add(new QuoteCostDriftItemDto(
                line.QuoteId,
                line.QuoteNumber,
                line.ProductId,
                line.ProductName,
                canViewCost ? line.QuotedCost : null,
                canViewCost ? liveCost : null,
                canViewCost ? line.UnitPrice : null,
                canViewCost ? increasePct : null,
                isNegMargin,
                !canViewCost));
        }

        var affectedQuotes = flagged.Select(f => f.QuoteId).Distinct().Count();
        var summary = new QuoteCostDriftSummaryDto(
            affectedQuotes,
            flagged.Count,
            negMarginCount,
            canViewCost && flagged.Count > 0 ? maxPct : null,
            flagged.Count > 0,
            !canViewCost,
            flagged.OrderByDescending(f => f.IsNegativeMarginRisk)
                   .ThenByDescending(f => f.CostIncreasePct ?? 0m)
                   .Take(50)
                   .ToList());

        return Result.Success(summary);
    }
}
