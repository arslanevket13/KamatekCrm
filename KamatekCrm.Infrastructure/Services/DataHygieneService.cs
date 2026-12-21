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

/// <summary>
/// SU1A U12: Salt-okunur Veri Hijyeni Doktoru (500k ölçekli, SQL Count + Take(25)).
/// Hiçbir kaydı otomatik değiştirmez veya silmez.
/// </summary>
// @anchor: su1a-u12-data-hygiene-service
public sealed class DataHygieneService : IDataHygieneService
{
    private const int SampleLimitPerCategory = 25;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;

    public DataHygieneService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
    }

    public async Task<Result<DataHygieneReportDto>> RunDiagnosticScanAsync(CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        var nowUtc = DateTime.UtcNow;
        var staleCutoffUtc = nowUtc.AddDays(-30);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var categories = new List<DataHygieneCategorySummaryDto>();
        var findings = new List<DataHygieneFindingDto>();

        // 1. Zararına satış (SalePrice < etkin maliyet)
        var lossQuery = ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && p.SalePrice > 0m
                        && ((p.AverageCost > 0m && p.SalePrice < p.AverageCost)
                            || (p.AverageCost <= 0m && p.PurchasePrice > 0m && p.SalePrice < p.PurchasePrice)));
        var lossCount = await lossQuery.CountAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("LossPricing", "Zararına Satış", lossCount, lossCount > 0 ? "Critical" : "Ok"));
        var lossSamples = await lossQuery
            .Select(p => new { p.Id, p.ProductName, p.SalePrice, p.PurchasePrice, p.AverageCost })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        foreach (var p in lossSamples)
        {
            var detail = canViewCost
                ? $"Satış: {p.SalePrice:N2} ₺ | Maliyet: {(p.AverageCost > 0 ? p.AverageCost : p.PurchasePrice):N2} ₺"
                : "Maliyet yetkisi nedeniyle tutar gizlendi";
            findings.Add(new DataHygieneFindingDto("LossPricing", "Zararına Satış", "Product", p.Id, p.ProductName, detail, "Critical"));
        }

        // 2. Mükerrer SKU / Barkod
        var dupSkuGroups = await ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && p.SKU != null && p.SKU != "")
            .GroupBy(p => p.SKU.Trim().ToUpper())
            .Where(g => g.Count() > 1)
            .Select(g => new { Key = g.Key, Count = g.Count(), FirstId = g.Min(x => x.Id) })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("DuplicateSku", "Mükerrer SKU", dupSkuGroups.Count, dupSkuGroups.Count > 0 ? "Warning" : "Ok"));
        foreach (var g in dupSkuGroups)
            findings.Add(new DataHygieneFindingDto("DuplicateSku", "Mükerrer SKU", "Product", g.FirstId, $"SKU: {g.Key}", $"{g.Count} farklı üründe aynı SKU kayıtlı.", "Warning"));

        // 3. Negatif stok
        var negStockQuery = ctx.Inventories.AsNoTracking()
            .Where(i => i.Quantity < 0);
        var negCount = await negStockQuery.CountAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("NegativeStock", "Negatif Stok", negCount, negCount > 0 ? "Critical" : "Ok"));
        var negSamples = await negStockQuery
            .Select(i => new { i.ProductId, ProductName = i.Product != null ? i.Product.ProductName : "(Ürün Yok)", WarehouseName = i.Warehouse.Name, i.Quantity })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        foreach (var n in negSamples)
            findings.Add(new DataHygieneFindingDto("NegativeStock", "Negatif Stok", "Product", n.ProductId ?? 0, n.ProductName, $"{n.WarehouseName}: {n.Quantity} adet", "Critical"));

        // 4. Eksik telefon veya koordinatlı aktif müşteriler
        var missingContactQuery = ctx.Customers.AsNoTracking()
            .Where(c => !c.IsDeleted && (c.PhoneNumber == null || c.PhoneNumber == "" || c.Latitude == null));
        var missingContactCount = await missingContactQuery.CountAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("MissingContact", "Eksik Tel / Konum", missingContactCount, missingContactCount > 0 ? "Info" : "Ok"));
        var missingSamples = await missingContactQuery
            .Select(c => new { c.Id, c.FullName, HasPhone = !string.IsNullOrEmpty(c.PhoneNumber), HasCoords = c.Latitude != null })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        foreach (var c in missingSamples)
        {
            var reason = (!c.HasPhone ? "Telefon eksik" : "") + (!c.HasPhone && !c.HasCoords ? ", " : "") + (!c.HasCoords ? "Konum eksik" : "");
            findings.Add(new DataHygieneFindingDto("MissingContact", "Eksik Tel / Konum", "Customer", c.Id, c.FullName, reason, "Info"));
        }

        // 5. Bayat açık iş emirleri (>30 gün)
        var staleJobsQuery = ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted
                        && j.CreatedDate < staleCutoffUtc
                        && j.Status != JobStatus.Completed
                        && j.Status != JobStatus.Cancelled
                        && j.Status != JobStatus.Delivered
                        && j.Status != JobStatus.Rejected);
        var staleCount = await staleJobsQuery.CountAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("StaleJobs", "Bayat İş (>30g)", staleCount, staleCount > 0 ? "Warning" : "Ok"));
        var staleSamples = await staleJobsQuery
            .OrderBy(j => j.CreatedDate)
            .Select(j => new { j.Id, j.Title, j.CreatedDate })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        foreach (var j in staleSamples)
            findings.Add(new DataHygieneFindingDto("StaleJobs", "Bayat İş (>30g)", "ServiceJob", j.Id, $"#{j.Id} {j.Title}", $"{(int)(nowUtc - j.CreatedDate).TotalDays} gündür açık.", "Warning"));

        // 6. Eksik kategorili / fiyatsız aktif ürünler
        var orphanQuery = ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && (p.CategoryId == null || p.SalePrice <= 0m));
        var orphanCount = await orphanQuery.CountAsync(ct);
        categories.Add(new DataHygieneCategorySummaryDto("IncompleteProduct", "Eksik Ürün Kartı", orphanCount, orphanCount > 0 ? "Info" : "Ok"));
        var orphanSamples = await orphanQuery
            .Select(p => new { p.Id, p.ProductName, NoCat = p.CategoryId == null, NoPrice = p.SalePrice <= 0m })
            .Take(SampleLimitPerCategory)
            .ToListAsync(ct);
        foreach (var o in orphanSamples)
        {
            var reason = (o.NoCat ? "Kategori yok" : "") + (o.NoCat && o.NoPrice ? ", " : "") + (o.NoPrice ? "Satış fiyatı 0" : "");
            findings.Add(new DataHygieneFindingDto("IncompleteProduct", "Eksik Ürün Kartı", "Product", o.Id, o.ProductName, reason, "Info"));
        }

        var totalIssues = categories.Sum(c => c.TotalCount);
        var criticalCount = categories.Where(c => c.Severity == "Critical").Sum(c => c.TotalCount);

        return Result.Success(new DataHygieneReportDto(
            nowUtc,
            totalIssues,
            criticalCount,
            !canViewCost,
            categories,
            findings));
    }
}
