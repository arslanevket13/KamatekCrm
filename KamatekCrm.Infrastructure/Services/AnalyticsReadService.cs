using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// 500k ölçekli sunucu-taraflı Analitik & BI okuma motoru (AN1A).
/// Tüm agregasyonlar SQL'de anonim tip projeksiyonuyla çalıştırılır; ViewCosts sunucuda maskelenir.
/// </summary>
// @anchor: analytics-500k-read-service
public sealed partial class AnalyticsReadService : IAnalyticsReadService
{
    private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public AnalyticsReadService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<Result<AnalyticsWorkspaceDto>> GetAnalyticsWorkspaceAsync(
        DateTime localStart,
        DateTime localEnd,
        string moduleKey = "Summary",
        bool canViewCost = false,
        CancellationToken ct = default)
    {
        try
        {
            var startLocalDate = localStart.Date;
            var endLocalExclusive = localEnd.Date >= startLocalDate
                ? localEnd.Date.AddDays(1)
                : startLocalDate.AddDays(1);

            // Yerel gün -> UTC [startUtc, endUtc) (FinanceReadService.cs:370-372 altın standardı)
            var startUtc = DateTime.SpecifyKind(startLocalDate, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(endLocalExclusive, DateTimeKind.Local).ToUniversalTime();

            var span = endUtc - startUtc;
            if (span.TotalDays > 366)
                return Result.Failure<AnalyticsWorkspaceDto>("Analitik sorgu aralığı en fazla 366 gün olabilir.");

            var prevEndUtc = startUtc;
            var prevStartUtc = startUtc - span;
            var safeModule = string.IsNullOrWhiteSpace(moduleKey) ? "Summary" : moduleKey.Trim();

            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

            // ═══ 1. Net Satışlar (Completed - SalesReturns) ═══
            var grossSales = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.Date >= startUtc && s.Date < endUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .SumAsync(s => (decimal?)s.TotalAmount, ct) ?? 0m;

            var salesReturns = await ctx.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= startUtc && r.Date < endUtc)
                .SumAsync(r => (decimal?)r.TotalAmount, ct) ?? 0m;

            var prevGrossSales = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.Date >= prevStartUtc && s.Date < prevEndUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .SumAsync(s => (decimal?)s.TotalAmount, ct) ?? 0m;

            var prevSalesReturns = await ctx.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= prevStartUtc && r.Date < prevEndUtc)
                .SumAsync(r => (decimal?)r.TotalAmount, ct) ?? 0m;

            var netSales = FinancialCalculator.RoundMoney(grossSales - salesReturns);
            var prevNetSales = FinancialCalculator.RoundMoney(prevGrossSales - prevSalesReturns);
            var netSalesDelta = ComputeDeltaPercent(netSales, prevNetSales);

            // ═══ 2. Operasyonel Gelir / Gider (Transfer hariç) ═══
            var cashGroupedRaw = await ctx.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= startUtc && t.Date < endUtc && t.SourceModule != "Transfer")
                .GroupBy(t => t.TransactionType)
                .Select(g => new
                {
                    Type = g.Key,
                    Total = g.Sum(x => x.Amount)
                })
                .ToListAsync(ct);

            decimal operatingIncome = 0m;
            decimal operatingExpense = 0m;
            foreach (var row in cashGroupedRaw)
            {
                if (FinancialTransactionPolicy.IsCashIncome(row.Type))
                    operatingIncome += row.Total;
                else if (FinancialTransactionPolicy.IsCashExpense(row.Type))
                    operatingExpense += row.Total;
            }
            operatingIncome = FinancialCalculator.RoundMoney(operatingIncome);
            operatingExpense = FinancialCalculator.RoundMoney(operatingExpense);
            var netOperatingProfit = FinancialCalculator.RoundMoney(operatingIncome - operatingExpense);

            // ═══ 3. Stok Değerleme (Server-Side ViewCosts Maskeleme) ═══
            var stockRetail = await ctx.Products.AsNoTracking()
                .Where(p => p.TotalStockQuantity > 0)
                .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.SalePrice), ct) ?? 0m;

            decimal? stockCost = null;
            decimal? grossCogs = null;
            decimal? grossProfit = null;
            decimal? grossMarginPct = null;

            if (canViewCost)
            {
                stockCost = FinancialCalculator.RoundMoney(
                    await ctx.Products.AsNoTracking()
                        .Where(p => p.TotalStockQuantity > 0)
                        .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.AverageCost), ct) ?? 0m);

                grossCogs = FinancialCalculator.RoundMoney(
                    await (from i in ctx.SalesOrderItems.AsNoTracking()
                           join p in ctx.Products.AsNoTracking() on i.ProductId equals p.Id
                           where i.SalesOrder.Date >= startUtc && i.SalesOrder.Date < endUtc &&
                                 i.SalesOrder.Status != SalesOrderStatus.Draft &&
                                 i.SalesOrder.Status != SalesOrderStatus.Cancelled
                           select (decimal?)(i.Quantity * p.AverageCost))
                        .SumAsync(ct) ?? 0m);

                grossProfit = FinancialCalculator.RoundMoney(netSales - grossCogs.Value);
                grossMarginPct = netSales > 0m
                    ? Math.Round(grossProfit.Value / netSales * 100m, 1)
                    : 0m;
            }

            // ═══ 4. Servis İşleri KPI & SQL-Safe Dağılımlar ═══
            var totalJobs = await ctx.ServiceJobs.AsNoTracking()
                .CountAsync(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc, ct);

            var completedJobs = await ctx.ServiceJobs.AsNoTracking()
                .CountAsync(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc &&
                                 j.Status == JobStatus.Completed, ct);

            var prevTotalJobs = await ctx.ServiceJobs.AsNoTracking()
                .CountAsync(j => j.CreatedDate >= prevStartUtc && j.CreatedDate < prevEndUtc, ct);

            var successRate = totalJobs > 0 ? Math.Round((double)completedJobs / totalJobs * 100.0, 1) : 0.0;

            var categoryRows = await ctx.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc)
                .GroupBy(j => j.JobCategory)
                .Select(g => new { Category = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .Take(8)
                .ToListAsync(ct);

            var jobCategoryBreakdown = categoryRows
                .Select(x => new AnalyticsBreakdownItemDto(
                    x.Category.ToString(),
                    x.Category.ToString(),
                    x.Count,
                    x.Count))
                .ToList();

            var techRows = await ctx.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc &&
                            j.Status == JobStatus.Completed &&
                            j.AssignedTechnician != null && j.AssignedTechnician != "")
                .GroupBy(j => j.AssignedTechnician!)
                .Select(g => new { Tech = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .Take(5)
                .ToListAsync(ct);

            var topTechnicians = techRows
                .Select(x => new AnalyticsBreakdownItemDto(x.Tech, x.Tech, x.Count, x.Count))
                .ToList();

            // ═══ 5. Son 6 Ay Tamamlanan İş Trendi (UI Etiketi ile %100 Uyumlu!) ═══
            var currentMonthLocal = new DateTime(DateTime.UtcNow.ToLocalTime().Year, DateTime.UtcNow.ToLocalTime().Month, 1);
            var trendStartLocal = currentMonthLocal.AddMonths(-5);
            var trendStartUtc = DateTime.SpecifyKind(trendStartLocal, DateTimeKind.Local).ToUniversalTime();

            var completedDates = await ctx.ServiceJobs.AsNoTracking()
                .Where(j => j.Status == JobStatus.Completed &&
                            j.CompletedDate.HasValue && j.CompletedDate.Value >= trendStartUtc)
                .GroupBy(j => new { j.CompletedDate!.Value.Year, j.CompletedDate!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Count = g.Count() })
                .ToListAsync(ct);

            var completedMap = completedDates.ToDictionary(x => (x.Year, x.Month), x => x.Count);
            var completedTrend = new List<AnalyticsTrendPointDto>(6);
            for (int i = 0; i < 6; i++)
            {
                var m = trendStartLocal.AddMonths(i);
                completedMap.TryGetValue((m.Year, m.Month), out var cnt);
                completedTrend.Add(new AnalyticsTrendPointDto(m, m.ToString("MMM yy", TrCulture), cnt));
            }

            // ═══ 6. Son 6 Ay Net Satış Trendi ═══
            var salesMonthlyRaw = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.Date >= trendStartUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .GroupBy(s => new { s.Date.Year, s.Date.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(x => x.TotalAmount) })
                .ToListAsync(ct);

            var returnsMonthlyRaw = await ctx.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= trendStartUtc)
                .GroupBy(r => new { r.Date.Year, r.Date.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Total = g.Sum(x => x.TotalAmount) })
                .ToListAsync(ct);

            var salesMap = salesMonthlyRaw.ToDictionary(x => (x.Year, x.Month), x => x.Total);
            var returnsMap = returnsMonthlyRaw.ToDictionary(x => (x.Year, x.Month), x => x.Total);
            var netSalesTrend = new List<AnalyticsTrendPointDto>(6);
            for (int i = 0; i < 6; i++)
            {
                var m = trendStartLocal.AddMonths(i);
                salesMap.TryGetValue((m.Year, m.Month), out var sAmt);
                returnsMap.TryGetValue((m.Year, m.Month), out var rAmt);
                netSalesTrend.Add(new AnalyticsTrendPointDto(
                    m,
                    m.ToString("MMM yy", TrCulture),
                    FinancialCalculator.RoundMoney(sAmt - rAmt),
                    FinancialCalculator.RoundMoney(rAmt)));
            }

            var kpis = new List<AnalyticsKpiDto>
            {
                new("NetSales", "Net Satış", netSales, prevNetSales, netSalesDelta, "₺"),
                new("OperatingProfit", "Operasyonel Net", netOperatingProfit, 0m, null, "₺"),
                new("TotalJobs", "Toplam İş Hacmi", totalJobs, prevTotalJobs, ComputeDeltaPercent(totalJobs, prevTotalJobs), "iş"),
                new("SuccessRate", "Servis Başarı", (decimal)successRate, 0m, null, "%")
            };

            if (canViewCost && grossProfit.HasValue)
            {
                kpis.Add(new AnalyticsKpiDto("GrossProfit", "Brüt Kâr", grossProfit.Value, 0m, grossMarginPct, "₺"));
            }
            else
            {
                kpis.Add(new AnalyticsKpiDto("GrossProfit", "Brüt Kâr", 0m, 0m, null, "₺", IsMasked: true));
            }

            return Result.Success(new AnalyticsWorkspaceDto(
                startUtc,
                endUtc,
                prevStartUtc,
                prevEndUtc,
                safeModule,
                !canViewCost,
                netSales,
                prevNetSales,
                netSalesDelta,
                FinancialCalculator.RoundMoney(salesReturns),
                operatingIncome,
                operatingExpense,
                netOperatingProfit,
                grossCogs,
                grossProfit,
                grossMarginPct,
                stockCost,
                FinancialCalculator.RoundMoney(stockRetail),
                totalJobs,
                completedJobs,
                successRate,
                kpis,
                completedTrend,
                netSalesTrend,
                jobCategoryBreakdown,
                topTechnicians));
        }
        catch (Exception ex)
        {
            return Result.Failure<AnalyticsWorkspaceDto>($"Analitik veriler yüklenemedi: {ex.Message}");
        }
    }

    private static decimal? ComputeDeltaPercent(decimal current, decimal previous)
    {
        if (previous == 0m) return current > 0m ? 100m : 0m;
        return Math.Round((current - previous) / Math.Abs(previous) * 100m, 1);
    }
}
