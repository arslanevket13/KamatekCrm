using System;
using System.Collections.Generic;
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

// @anchor: su2a-u01-smart-pos-intelligence-service
public sealed class SmartPosIntelligenceService : ISmartPosIntelligenceService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);
    private const decimal HighDiscountThreshold = 15m;

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IStandardQuoteReadService _standardQuoteRead;
    private readonly IApplicationAuthorizationService? _auth;

    public SmartPosIntelligenceService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IStandardQuoteReadService standardQuoteRead,
        IApplicationAuthorizationService? auth = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _standardQuoteRead = standardQuoteRead ?? throw new ArgumentNullException(nameof(standardQuoteRead));
        _auth = auth;
    }

    public async Task<Result<LastSalePriceHintDto?>> GetLastSalePriceHintAsync(
        int customerId,
        int productId,
        CancellationToken ct = default)
    {
        if (customerId <= 0 || productId <= 0)
            return Result.Success<LastSalePriceHintDto?>(null);

        // Mevcut GetLastCustomerProductPricesAsync yeniden kullanılır (mükerrer SQL yok, maliyet/marj sızdırılmaz)
        var res = await _standardQuoteRead.GetLastCustomerProductPricesAsync(customerId, new[] { productId }, ct);
        if (!res.IsSuccess || res.Value is null || res.Value.Count == 0)
            return Result.Success<LastSalePriceHintDto?>(null);

        var match = res.Value.FirstOrDefault(x => x.ProductId == productId);
        if (match is null)
            return Result.Success<LastSalePriceHintDto?>(null);

        return Result.Success<LastSalePriceHintDto?>(new LastSalePriceHintDto(
            match.ProductId,
            match.LastUnitPrice,
            match.LastSaleDateUtc.ToLocalTime(),
            match.SourceReference));
    }

    public async Task<Result<IReadOnlyList<CrossSellSuggestionDto>>> GetCrossSellSuggestionsAsync(
        IReadOnlyList<int> cartProductIds,
        int take = 5,
        CancellationToken ct = default)
    {
        if (cartProductIds is null || cartProductIds.Count == 0)
            return Result.Success<IReadOnlyList<CrossSellSuggestionDto>>(Array.Empty<CrossSellSuggestionDto>());

        var distinctCart = cartProductIds.Where(id => id > 0).Distinct().ToList();
        if (distinctCart.Count == 0)
            return Result.Success<IReadOnlyList<CrossSellSuggestionDto>>(Array.Empty<CrossSellSuggestionDto>());

        var cutoffUtc = DateTime.UtcNow.AddDays(-180);
        var limit = Math.Clamp(take, 1, 10);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var matchingOrderIds = ctx.SalesOrderItems.AsNoTracking()
            .Where(i => distinctCart.Contains(i.ProductId) && i.SalesOrder.Date >= cutoffUtc)
            .Select(i => i.SalesOrderId)
            .Distinct();

        var pairs = await ctx.SalesOrderItems.AsNoTracking()
            .Where(i => matchingOrderIds.Contains(i.SalesOrderId) && !distinctCart.Contains(i.ProductId))
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, CoCount = g.Count() })
            .OrderByDescending(x => x.CoCount)
            .Take(limit * 3)
            .ToListAsync(ct);

        if (pairs.Count == 0)
            return Result.Success<IReadOnlyList<CrossSellSuggestionDto>>(Array.Empty<CrossSellSuggestionDto>());

        var candIds = pairs.Select(p => p.ProductId).ToList();
        var products = await ctx.Products.AsNoTracking()
            .Where(p => candIds.Contains(p.Id) && !p.IsDeleted && p.TotalStockQuantity > 0)
            .Select(p => new { p.Id, p.ProductName, p.SKU, p.SalePrice })
            .ToDictionaryAsync(p => p.Id, ct);

        var suggestions = pairs
            .Where(p => products.ContainsKey(p.ProductId))
            .Select(p =>
            {
                var prod = products[p.ProductId];
                return new CrossSellSuggestionDto(prod.Id, prod.ProductName, prod.SKU, prod.SalePrice, p.CoCount);
            })
            .Take(limit)
            .ToList();

        return Result.Success<IReadOnlyList<CrossSellSuggestionDto>>(suggestions);
    }

    public async Task<Result<IReadOnlyList<CashierAnomalyRowDto>>> GetCashierAnomalySummaryAsync(
        DateTime? localStart = null,
        DateTime? localEnd = null,
        CancellationToken ct = default)
    {
        var authorized = (_auth?.IsAuthorized(ApplicationPermission.ViewFinance) ?? false)
                         || (_auth?.IsAuthorized(ApplicationPermission.AccessDiagnostics) ?? false);
        if (!authorized)
            return Result.Failure<IReadOnlyList<CashierAnomalyRowDto>>("Kasiyer anomali raporu için yetkiniz bulunmuyor.");

        var nowLocal = DateTime.UtcNow.Add(TurkeyOffset).Date;
        var endLocal = (localEnd ?? nowLocal).Date;
        var startLocal = (localStart ?? endLocal.AddDays(-14)).Date;
        if ((endLocal - startLocal).TotalDays > 90)
            startLocal = endLocal.AddDays(-90);

        var startUtc = DateTime.SpecifyKind(startLocal - TurkeyOffset, DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(endLocal.AddDays(1) - TurkeyOffset, DateTimeKind.Utc);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var orderStats = await ctx.SalesOrders.AsNoTracking()
            .Where(s => s.Date >= startUtc && s.Date < endUtc)
            .GroupBy(s => s.CreatedBy ?? "Sistem")
            .Select(g => new
            {
                Cashier = g.Key,
                SalesCount = g.Count(),
                VoidCount = g.Count(x => x.Status == SalesOrderStatus.Cancelled || x.Status == SalesOrderStatus.Refunded),
                ReprintCount = g.Count(x => x.IsReprinted || x.PrintCount > 1),
                HighDiscOrderCount = g.Count(x => x.SubTotal > 0m && (x.DiscountTotal / x.SubTotal) * 100m >= HighDiscountThreshold)
            })
            .ToListAsync(ct);

        var rows = orderStats
            .Select(x => new CashierAnomalyRowDto(x.Cashier, x.SalesCount, x.HighDiscOrderCount, x.VoidCount, x.ReprintCount))
            .OrderByDescending(r => r.VoidOrCancelCount + r.HighDiscountCount + r.ReprintCount)
            .ToList();

        return Result.Success<IReadOnlyList<CashierAnomalyRowDto>>(rows);
    }
}
