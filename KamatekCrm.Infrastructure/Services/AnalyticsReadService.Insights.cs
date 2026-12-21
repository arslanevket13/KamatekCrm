using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Analitik &amp; Raporlar AN2A — 0-LLM Anomali/Fırsat Dedektörü, Ürün ABC,
/// Müşteri RFM Segmentasyonu ve Teknisyen/Satış Kanalı Karneleri.
/// </summary>
// @anchor: analytics-insights-abc-rfm-scorecards
public sealed partial class AnalyticsReadService
{
    public async Task<Result<IReadOnlyList<AnalyticsInsightItemDto>>> GetAnomaliesAndOpportunitiesAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default)
    {
        try
        {
            var (startUtc, endUtc) = ToUtcRange(localStart, localEnd);
            var span = endUtc - startUtc;
            var prevStartUtc = startUtc - span;
            var prevEndUtc = startUtc;
            var nowUtc = DateTime.UtcNow;

            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            var insights = new List<AnalyticsInsightItemDto>(32);

            // 1. Marj Erozyonu (< %10) — YALNIZCA canViewCost == true ise!
            if (canViewCost)
            {
                var marginRows = await (from i in ctx.SalesOrderItems.AsNoTracking()
                                        join p in ctx.Products.AsNoTracking() on i.ProductId equals p.Id
                                        where i.SalesOrder.Date >= startUtc && i.SalesOrder.Date < endUtc &&
                                              i.SalesOrder.Status != SalesOrderStatus.Draft &&
                                              i.SalesOrder.Status != SalesOrderStatus.Cancelled &&
                                              i.LineTotal > 0m && p.AverageCost > 0m
                                        group new { i.LineTotal, Cost = i.Quantity * p.AverageCost } by new { p.Id, p.ProductName } into g
                                        select new
                                        {
                                            g.Key.Id,
                                            g.Key.ProductName,
                                            Revenue = g.Sum(x => x.LineTotal),
                                            Cost = g.Sum(x => x.Cost)
                                        })
                    .ToListAsync(ct);

                var lowMargin = marginRows
                    .Select(x => new
                    {
                        x.Id,
                        x.ProductName,
                        x.Revenue,
                        MarginPct = x.Revenue > 0m ? Math.Round((x.Revenue - x.Cost) / x.Revenue * 100m, 1) : 0m
                    })
                    .Where(x => x.MarginPct < 10m)
                    .OrderBy(x => x.MarginPct)
                    .Take(8)
                    .ToList();

                foreach (var lm in lowMargin)
                {
                    insights.Add(new AnalyticsInsightItemDto(
                        lm.MarginPct < 0m ? "Critical" : "Warn",
                        "Marj Erozyonu",
                        $"Düşük marjlı ürün: {lm.ProductName}",
                        $"%{lm.MarginPct:N1} marj",
                        "Satış fiyatını veya alış maliyetini gözden geçirin.",
                        "Product",
                        lm.Id,
                        lm.ProductName));
                }
            }

            // 2. Ölü Stok (90+ gündür satışı olmayan aktif ürünler)
            var deadCutoffUtc = nowUtc.AddDays(-90);
            var soldProductIds = await ctx.SalesOrderItems.AsNoTracking()
                .Where(i => i.SalesOrder.Date >= deadCutoffUtc &&
                            i.SalesOrder.Status != SalesOrderStatus.Draft &&
                            i.SalesOrder.Status != SalesOrderStatus.Cancelled)
                .Select(i => i.ProductId)
                .Distinct()
                .ToListAsync(ct);

            var deadSet = soldProductIds.ToHashSet();
            var candidateDead = await ctx.Products.AsNoTracking()
                .Where(p => p.TotalStockQuantity > 0)
                .OrderByDescending(p => p.TotalStockQuantity * p.SalePrice)
                .Take(80)
                .Select(p => new { p.Id, p.ProductName, p.TotalStockQuantity, p.SalePrice })
                .ToListAsync(ct);

            var deadTop = candidateDead
                .Where(p => !deadSet.Contains(p.Id))
                .Take(10)
                .ToList();

            foreach (var d in deadTop)
            {
                insights.Add(new AnalyticsInsightItemDto(
                    "Opportunity",
                    "Ölü Stok (90g+)",
                    $"90+ gündür hareketsiz: {d.ProductName}",
                    $"{d.TotalStockQuantity} adet",
                    "Kampanya, paket satış veya iskonto ile nakde çevirin.",
                    "Product",
                    d.Id,
                    d.ProductName));
            }

            // 3. Kayıp Riskli VIP Müşteriler (> %40 düşüş)
            var prevSpend = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.CustomerId.HasValue &&
                            s.Date >= prevStartUtc && s.Date < prevEndUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .GroupBy(s => new { CustomerId = s.CustomerId!.Value, s.CustomerName })
                .Select(g => new { g.Key.CustomerId, g.Key.CustomerName, Total = g.Sum(x => x.TotalAmount) })
                .OrderByDescending(x => x.Total)
                .Take(40)
                .ToListAsync(ct);

            var currSpendRaw = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.CustomerId.HasValue &&
                            s.Date >= startUtc && s.Date < endUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .GroupBy(s => s.CustomerId!.Value)
                .Select(g => new { CustomerId = g.Key, Total = g.Sum(x => x.TotalAmount) })
                .ToListAsync(ct);

            var currMap = currSpendRaw.ToDictionary(x => x.CustomerId, x => x.Total);
            foreach (var vip in prevSpend.Where(v => v.Total >= 1000m))
            {
                currMap.TryGetValue(vip.CustomerId, out var nowAmt);
                var dropPct = vip.Total > 0m ? Math.Round((vip.Total - nowAmt) / vip.Total * 100m, 0) : 0m;
                if (dropPct > 40m)
                {
                    var name = string.IsNullOrWhiteSpace(vip.CustomerName) ? $"Müşteri #{vip.CustomerId}" : vip.CustomerName;
                    insights.Add(new AnalyticsInsightItemDto(
                        dropPct >= 75m ? "Critical" : "Warn",
                        "VIP Kayıp Riski",
                        $"Harcama düşüşü: {name}",
                        $"-%{dropPct:N0}",
                        $"Önceki dönem {vip.Total:N0} ₺ → bu dönem {nowAmt:N0} ₺. Takip araması planlayın.",
                        "Interactions",
                        vip.CustomerId,
                        name));
                }
            }

            // 4. Anormal İade Sıçraması (> 2x ortalama oran)
            var soldQtyRaw = await ctx.SalesOrderItems.AsNoTracking()
                .Where(i => i.SalesOrder.Date >= startUtc && i.SalesOrder.Date < endUtc &&
                            i.SalesOrder.Status != SalesOrderStatus.Draft &&
                            i.SalesOrder.Status != SalesOrderStatus.Cancelled)
                .GroupBy(i => new { i.ProductId, i.ProductName })
                .Select(g => new { g.Key.ProductId, g.Key.ProductName, Qty = g.Sum(x => x.Quantity) })
                .ToListAsync(ct);

            var retQtyRaw = await ctx.SalesReturnItems.AsNoTracking()
                .Where(r => r.SalesReturn.Date >= startUtc && r.SalesReturn.Date < endUtc)
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToListAsync(ct);

            var totalSold = soldQtyRaw.Sum(x => x.Qty);
            var totalRet = retQtyRaw.Sum(x => x.Qty);
            var avgRetRate = totalSold > 0 ? (decimal)totalRet / totalSold : 0m;
            var retMap = retQtyRaw.ToDictionary(x => x.ProductId, x => x.Qty);

            if (avgRetRate > 0m)
            {
                foreach (var item in soldQtyRaw.Where(x => x.Qty >= 5))
                {
                    if (!retMap.TryGetValue(item.ProductId, out var rQty) || rQty < 2) continue;
                    var rate = (decimal)rQty / item.Qty;
                    if (rate > avgRetRate * 2m)
                    {
                        insights.Add(new AnalyticsInsightItemDto(
                            "Warn",
                            "İade Sıçraması",
                            $"Yüksek iade oranı: {item.ProductName}",
                            $"%{rate * 100m:N1} ({rQty}/{item.Qty})",
                            "Ürün kalitesi veya tedarikçi RMA sürecini kontrol edin.",
                            "Product",
                            item.ProductId,
                            item.ProductName));
                    }
                }
            }

            // 5. SLA İhlalli Servis Kategorileri (< %85)
            var slaRows = await ctx.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc &&
                            j.Status == JobStatus.Completed &&
                            j.SlaDeadline.HasValue && j.CompletedDate.HasValue)
                .GroupBy(j => j.JobCategory)
                .Select(g => new
                {
                    Category = g.Key,
                    Total = g.Count(),
                    OnTime = g.Count(x => x.CompletedDate!.Value <= x.SlaDeadline!.Value)
                })
                .ToListAsync(ct);

            foreach (var sr in slaRows.Where(x => x.Total >= 3))
            {
                var pct = Math.Round((decimal)sr.OnTime / sr.Total * 100m, 1);
                if (pct < 85m)
                {
                    insights.Add(new AnalyticsInsightItemDto(
                        pct < 65m ? "Critical" : "Warn",
                        "SLA İhlali",
                        $"Düşük SLA uyumu: {sr.Category}",
                        $"%{pct:N1}",
                        $"{sr.OnTime}/{sr.Total} iş zamanında tamamlandı. Teknisyen planlamasını gözden geçirin.",
                        "Repair",
                        0,
                        sr.Category.ToString()));
                }
            }

            var ordered = insights
                .OrderBy(i => i.Severity switch { "Critical" => 0, "Warn" => 1, _ => 2 })
                .Take(40)
                .ToList();

            return Result.Success<IReadOnlyList<AnalyticsInsightItemDto>>(ordered);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<AnalyticsInsightItemDto>>($"Anomali analizi çalıştırılamadı: {ex.Message}");
        }
    }

    public async Task<Result<AbcRfmResultDto>> GetAbcAndRfmAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default)
    {
        try
        {
            var (startUtc, endUtc) = ToUtcRange(localStart, localEnd);
            var nowUtc = DateTime.UtcNow;

            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

            // ═══ Ürün ABC ═══
            var prodRaw = await (from i in ctx.SalesOrderItems.AsNoTracking()
                                 join p in ctx.Products.AsNoTracking() on i.ProductId equals p.Id
                                 where i.SalesOrder.Date >= startUtc && i.SalesOrder.Date < endUtc &&
                                       i.SalesOrder.Status != SalesOrderStatus.Draft &&
                                       i.SalesOrder.Status != SalesOrderStatus.Cancelled
                                 group new { i.LineTotal, i.Quantity, Cost = i.Quantity * p.AverageCost } by new { p.Id, p.SKU, p.ProductName } into g
                                 select new
                                 {
                                     g.Key.Id,
                                     g.Key.SKU,
                                     g.Key.ProductName,
                                     Revenue = g.Sum(x => x.LineTotal),
                                     Cost = g.Sum(x => x.Cost),
                                     Qty = g.Sum(x => x.Quantity)
                                 })
                .OrderByDescending(x => x.Revenue)
                .Take(120)
                .ToListAsync(ct);

            var totalRev = prodRaw.Sum(x => x.Revenue);
            decimal cumulative = 0m;
            var abcRows = new List<AbcProductRowDto>(prodRaw.Count);
            foreach (var p in prodRaw)
            {
                var share = totalRev > 0m ? Math.Round(p.Revenue / totalRev * 100m, 2) : 0m;
                cumulative += share;
                var cls = cumulative <= 80m ? "A" : (cumulative <= 95m ? "B" : "C");
                decimal? profit = canViewCost ? FinancialCalculator.RoundMoney(p.Revenue - p.Cost) : null;
                abcRows.Add(new AbcProductRowDto(
                    p.Id, p.SKU, p.ProductName, cls,
                    FinancialCalculator.RoundMoney(p.Revenue), profit,
                    share, Math.Min(100m, Math.Round(cumulative, 2)), p.Qty));
            }

            var abcSummaries = new[] { "A", "B", "C" }
                .Select(cls =>
                {
                    var subset = abcRows.Where(r => r.AbcClass == cls).ToList();
                    var rev = subset.Sum(r => r.Revenue);
                    return new AbcClassSummaryDto(
                        cls, subset.Count, FinancialCalculator.RoundMoney(rev),
                        totalRev > 0m ? Math.Round(rev / totalRev * 100m, 1) : 0m);
                })
                .ToList();

            // ═══ Müşteri RFM ═══
            var rfmRaw = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.CustomerId.HasValue &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .GroupBy(s => new { CustomerId = s.CustomerId!.Value, s.CustomerName })
                .Select(g => new
                {
                    g.Key.CustomerId,
                    g.Key.CustomerName,
                    LastOrder = g.Max(x => x.Date),
                    Freq = g.Count(),
                    Monetary = g.Sum(x => x.TotalAmount)
                })
                .OrderByDescending(x => x.Monetary)
                .Take(150)
                .ToListAsync(ct);

            var rfmRows = rfmRaw
                .Select(r =>
                {
                    var recencyDays = Math.Max(0, (int)Math.Floor((nowUtc - r.LastOrder).TotalDays));
                    var segment = (recencyDays, r.Freq, r.Monetary) switch
                    {
                        (<= 30, >= 3, _) => "Şampiyon",
                        (<= 60, >= 2, _) => "Sadık",
                        (<= 120, _, _) => "Riskli",
                        _ => "Kayıp Adayı"
                    };
                    var name = string.IsNullOrWhiteSpace(r.CustomerName) ? $"Müşteri #{r.CustomerId}" : r.CustomerName;
                    return new RfmCustomerRowDto(
                        r.CustomerId, name, segment, recencyDays, r.Freq,
                        FinancialCalculator.RoundMoney(r.Monetary), r.LastOrder);
                })
                .ToList();

            var rfmSummaries = new[] { "Şampiyon", "Sadık", "Riskli", "Kayıp Adayı" }
                .Select(seg =>
                {
                    var subset = rfmRows.Where(x => x.Segment == seg).ToList();
                    return new RfmSegmentSummaryDto(seg, subset.Count, FinancialCalculator.RoundMoney(subset.Sum(x => x.Monetary)));
                })
                .ToList();

            var actionable = rfmRows
                .OrderBy(r => r.Segment switch { "Kayıp Adayı" => 0, "Riskli" => 1, "Sadık" => 2, _ => 3 })
                .ThenByDescending(r => r.Monetary)
                .Take(50)
                .ToList();

            return Result.Success(new AbcRfmResultDto(
                !canViewCost, abcSummaries, abcRows.Take(50).ToList(), rfmSummaries, actionable));
        }
        catch (Exception ex)
        {
            return Result.Failure<AbcRfmResultDto>($"ABC/RFM analizi çalıştırılamadı: {ex.Message}");
        }
    }

    public async Task<Result<StaffScorecardsResultDto>> GetStaffScorecardsAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default)
    {
        try
        {
            var (startUtc, endUtc) = ToUtcRange(localStart, localEnd);
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

            // Teknisyen Karnesi
            var jobsRaw = await ctx.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= startUtc && j.CreatedDate < endUtc &&
                            j.Status == JobStatus.Completed &&
                            j.AssignedTechnician != null && j.AssignedTechnician != "")
                .Select(j => new
                {
                    Tech = j.AssignedTechnician!,
                    j.CustomerId,
                    j.CreatedDate,
                    j.CompletedDate,
                    j.SlaDeadline
                })
                .ToListAsync(ct);

            var techRows = jobsRaw
                .GroupBy(j => j.Tech)
                .Select(g =>
                {
                    var completed = g.Count();
                    var slaSet = g.Where(x => x.SlaDeadline.HasValue && x.CompletedDate.HasValue).ToList();
                    var onTime = slaSet.Count(x => x.CompletedDate!.Value <= x.SlaDeadline!.Value);
                    decimal? slaPct = slaSet.Count > 0 ? Math.Round((decimal)onTime / slaSet.Count * 100m, 1) : null;

                    var resHoursList = g
                        .Where(x => x.CompletedDate.HasValue && x.CompletedDate.Value >= x.CreatedDate)
                        .Select(x => (decimal)(x.CompletedDate!.Value - x.CreatedDate).TotalHours)
                        .ToList();
                    decimal? avgHours = resHoursList.Count > 0 ? Math.Round(resHoursList.Average(), 1) : null;

                    var repeatFaults = g
                        .GroupBy(x => x.CustomerId)
                        .Sum(cg => cg.Count() > 1 ? cg.Count() - 1 : 0);
                    var repeatPct = completed > 0 ? Math.Round((decimal)repeatFaults / completed * 100m, 1) : 0m;

                    return new TechnicianScorecardRowDto(g.Key, completed, slaSet.Count, slaPct, avgHours, repeatFaults, repeatPct);
                })
                .OrderByDescending(x => x.CompletedJobs)
                .ToList();

            // Kasiyer / Kullanıcı Karnesi (SalesOrder.CreatedBy)
            var salesRaw = await ctx.SalesOrders.AsNoTracking()
                .Where(s => s.Date >= startUtc && s.Date < endUtc &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .GroupBy(s => s.CreatedBy ?? "Belirtilmemiş")
                .Select(g => new
                {
                    Channel = g.Key,
                    Orders = g.Count(),
                    Gross = g.Sum(x => x.SubTotal),
                    Discount = g.Sum(x => x.DiscountTotal),
                    Net = g.Sum(x => x.TotalAmount)
                })
                .OrderByDescending(x => x.Net)
                .Take(30)
                .ToListAsync(ct);

            var channels = salesRaw
                .Select(s =>
                {
                    var label = string.IsNullOrWhiteSpace(s.Channel) ? "Diğer" : s.Channel;
                    var avgBasket = s.Orders > 0 ? FinancialCalculator.RoundMoney(s.Net / s.Orders) : 0m;
                    var discPct = s.Gross > 0m ? Math.Round(s.Discount / s.Gross * 100m, 1) : 0m;
                    return new SalesChannelScorecardRowDto(
                        label, s.Orders, FinancialCalculator.RoundMoney(s.Net),
                        avgBasket, discPct, 0, 0m, null);
                })
                .ToList();

            return Result.Success(new StaffScorecardsResultDto(!canViewCost, techRows, channels));
        }
        catch (Exception ex)
        {
            return Result.Failure<StaffScorecardsResultDto>($"Personel karneleri yüklenemedi: {ex.Message}");
        }
    }

    private static (DateTime StartUtc, DateTime EndUtc) ToUtcRange(DateTime localStart, DateTime localEnd)
    {
        var s = localStart.Date;
        var e = localEnd.Date >= s ? localEnd.Date.AddDays(1) : s.AddDays(1);
        return (
            DateTime.SpecifyKind(s, DateTimeKind.Local).ToUniversalTime(),
            DateTime.SpecifyKind(e, DateTimeKind.Local).ToUniversalTime());
    }
}
