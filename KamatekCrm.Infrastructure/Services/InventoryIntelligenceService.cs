using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su3a-u03-inventory-intelligence-service
public sealed class InventoryIntelligenceService : IInventoryIntelligenceService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public InventoryIntelligenceService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _notifier = notifier;
    }

    public async Task<Result<IReadOnlyList<SmartCycleCountSuggestionDto>>> GetSmartCycleCountSuggestionsAsync(
        int take = 50,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var limit = Math.Clamp(take, 1, 200);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var products = await ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && p.TotalStockQuantity > 0)
            .Select(p => new
            {
                p.Id,
                p.ProductName,
                p.SKU,
                p.TotalStockQuantity,
                StockValue = p.TotalStockQuantity * (p.AverageCost > 0m ? p.AverageCost : p.SalePrice)
            })
            .OrderByDescending(p => p.StockValue)
            .Take(500)
            .ToListAsync(ct);

        if (products.Count == 0)
            return Result.Success<IReadOnlyList<SmartCycleCountSuggestionDto>>(Array.Empty<SmartCycleCountSuggestionDto>());

        var productIds = products.Select(p => p.Id).ToList();
        var lastCountMap = await ctx.StockCountSessionItems.AsNoTracking()
            .Where(i => productIds.Contains(i.ProductId))
            .Join(ctx.StockCountSessions.AsNoTracking(),
                i => i.StockCountSessionId,
                s => s.Id,
                (i, s) => new { i.ProductId, s.CountedAt })
            .GroupBy(x => x.ProductId)
            .Select(g => new { ProductId = g.Key, LastCount = g.Max(x => x.CountedAt) })
            .ToDictionaryAsync(x => x.ProductId, x => x.LastCount, ct);

        var totalValue = products.Sum(p => p.StockValue);
        decimal cumulative = 0m;
        var list = new List<SmartCycleCountSuggestionDto>();

        foreach (var p in products)
        {
            cumulative += p.StockValue;
            var ratio = totalValue > 0m ? cumulative / totalValue : 1m;
            var (abc, cadence) = ratio <= 0.70m ? ("A", 7) : ratio <= 0.90m ? ("B", 30) : ("C", 90);

            var daysSince = lastCountMap.TryGetValue(p.Id, out var lastDate)
                ? (int)(nowUtc - lastDate).TotalDays
                : 999;

            list.Add(new SmartCycleCountSuggestionDto(
                p.Id, p.ProductName, p.SKU, abc, cadence, daysSince, p.TotalStockQuantity, daysSince >= cadence));
        }

        return Result.Success<IReadOnlyList<SmartCycleCountSuggestionDto>>(
            list.OrderByDescending(x => x.IsOverdue)
                .ThenBy(x => x.TargetCadenceDays)
                .ThenByDescending(x => x.DaysSinceLastCount)
                .Take(limit)
                .ToList());
    }

    public async Task<Result<IReadOnlyList<SerialLifecycleEventDto>>> TraceSerialOrLotLifecycleAsync(
        string serialOrLot,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(serialOrLot))
            return Result.Failure<IReadOnlyList<SerialLifecycleEventDto>>("Seri numarası veya lot kodu girilmelidir.");

        var query = serialOrLot.Trim().ToUpperInvariant();
        var events = new List<SerialLifecycleEventDto>();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var serials = await ctx.ProductSerials.AsNoTracking()
            .Where(s => s.SerialNumber.ToUpper().StartsWith(query))
            .Select(s => new { s.Id, s.SerialNumber, s.ProductId, s.PurchaseOrderId, s.ServiceJobId, s.ManufactureDate, s.ExpiryDate })
            .Take(20)
            .ToListAsync(ct);
        foreach (var s in serials)
        {
            events.Add(new SerialLifecycleEventDto(
                (s.ManufactureDate ?? DateTime.UtcNow).ToLocalTime(),
                "Stok Seri",
                $"Seri Kaydı: {s.SerialNumber}",
                s.PurchaseOrderId.HasValue ? $"Satın alma PO #{s.PurchaseOrderId}" : "Depo seri kaydı",
                "Product",
                s.ProductId));
        }

        var txs = await ctx.StockTransactions.AsNoTracking()
            .Where(t => t.SerialNumber != null && t.SerialNumber.ToUpper().StartsWith(query))
            .OrderBy(t => t.Date)
            .Select(t => new { t.Id, t.Date, t.TransactionType, t.Quantity, t.Description, t.ProductId })
            .Take(40)
            .ToListAsync(ct);
        foreach (var t in txs)
        {
            events.Add(new SerialLifecycleEventDto(
                t.Date.ToLocalTime(),
                "Hareket",
                $"{t.TransactionType} ({t.Quantity} adet)",
                t.Description,
                "Product",
                t.ProductId ?? 0));
        }

        var assets = await ctx.CustomerAssets.AsNoTracking()
            .Where(a => a.SerialNumber != null && a.SerialNumber.ToUpper().StartsWith(query))
            .Select(a => new { a.Id, a.CustomerId, a.Brand, a.Model, a.InstalledDateUtc, a.WarrantyEndDateUtc })
            .Take(20)
            .ToListAsync(ct);
        foreach (var a in assets)
        {
            var war = a.WarrantyEndDateUtc.HasValue ? $" | Garanti: {a.WarrantyEndDateUtc.Value.ToLocalTime():dd.MM.yyyy}" : "";
            events.Add(new SerialLifecycleEventDto(
                (a.InstalledDateUtc ?? DateTime.UtcNow).ToLocalTime(),
                "Kurulum/Garanti",
                $"{a.Brand} {a.Model}",
                $"Müşteri cihazı{war}",
                "Customer",
                a.CustomerId ?? 0));
        }

        var jobs = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted && j.SerialNumber != null && j.SerialNumber.ToUpper().StartsWith(query))
            .Select(j => new { j.Id, j.Title, j.Status, j.CreatedDate })
            .Take(20)
            .ToListAsync(ct);
        foreach (var j in jobs)
        {
            events.Add(new SerialLifecycleEventDto(
                j.CreatedDate.ToLocalTime(),
                "Servis/Tamir",
                $"#{j.Id} {j.Title}",
                $"Durum: {j.Status}",
                "ServiceJob",
                j.Id));
        }

        var rmas = await ctx.SupplierRmas.AsNoTracking()
            .Where(r => r.SerialNumber != null && r.SerialNumber.ToUpper().StartsWith(query))
            .Select(r => new { r.Id, r.RmaNumber, r.Status, r.SupplierId })
            .Take(20)
            .ToListAsync(ct);
        foreach (var r in rmas)
        {
            events.Add(new SerialLifecycleEventDto(
                DateTime.UtcNow.ToLocalTime(),
                "RMA",
                $"RMA {r.RmaNumber}",
                $"Durum: {r.Status}",
                "Supplier",
                r.SupplierId));
        }

        return Result.Success<IReadOnlyList<SerialLifecycleEventDto>>(events.OrderBy(e => e.TimestampLocal).ToList());
    }

    public async Task<Result<IReadOnlyList<BundleItemViewDto>>> GetBundleRecipeAsync(
        int parentProductId,
        CancellationToken ct = default)
    {
        if (parentProductId <= 0)
            return Result.Success<IReadOnlyList<BundleItemViewDto>>(Array.Empty<BundleItemViewDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var items = await ctx.ProductBundleItems.AsNoTracking()
            .Where(b => b.ParentProductId == parentProductId && b.IsActive)
            .Join(ctx.Products.AsNoTracking(),
                b => b.ChildProductId,
                p => p.Id,
                (b, p) => new BundleItemViewDto(b.Id, b.ParentProductId, b.ChildProductId, p.ProductName, p.SKU, b.Quantity, b.IsActive))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<BundleItemViewDto>>(items);
    }

    public async Task<Result<int>> SaveBundleRecipeAsync(
        int parentProductId,
        IReadOnlyList<BundleItemInputDto> items,
        string actorName,
        CancellationToken ct = default)
    {
        if (parentProductId <= 0)
            return Result.Failure<int>("Geçerli bir ana ürün seçilmelidir.");

        var cleanItems = (items ?? Array.Empty<BundleItemInputDto>()).ToList();
        if (cleanItems.Any(i => i.ChildProductId <= 0 || i.Quantity <= 0m))
            return Result.Failure<int>("Bileşen ürünü ve miktar (>0) geçerli olmalıdır.");
        if (cleanItems.Any(i => i.ChildProductId == parentProductId))
            return Result.Failure<int>("Bir ürün kendi kitinin bileşeni olamaz.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        // Tek seviyeli reçete (cycle / nesting) kalkanı
        var isParentAChild = await ctx.ProductBundleItems.AsNoTracking()
            .AnyAsync(b => b.IsActive && b.ChildProductId == parentProductId, ct);
        if (isParentAChild)
            return Result.Failure<int>("Çok seviyeli kit desteklenmez: Bu ürün zaten başka bir kitin bileşenidir.");

        var childIds = cleanItems.Select(i => i.ChildProductId).Distinct().ToList();
        var anyChildIsParent = await ctx.ProductBundleItems.AsNoTracking()
            .AnyAsync(b => b.IsActive && childIds.Contains(b.ParentProductId), ct);
        if (anyChildIsParent)
            return Result.Failure<int>("Çok seviyeli kit desteklenmez: Seçilen alt bileşenlerden biri zaten başka bir kitin ana ürünüdür.");

        return await ctx.ExecuteInTransactionAsync(async _ =>
        {
            var existing = await ctx.ProductBundleItems.Where(b => b.ParentProductId == parentProductId).ToListAsync(ct);
            ctx.ProductBundleItems.RemoveRange(existing);

            foreach (var item in cleanItems.GroupBy(i => i.ChildProductId).Select(g => new BundleItemInputDto(g.Key, g.Sum(x => x.Quantity))))
            {
                ctx.ProductBundleItems.Add(new ProductBundleItem
                {
                    ParentProductId = parentProductId,
                    ChildProductId = item.ChildProductId,
                    Quantity = item.Quantity,
                    IsActive = true
                });
            }

            ctx.ActivityLogs.Add(new ActivityLog
            {
                Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
                ActionType = "BundleSave",
                Action = "Kit Reçetesi Güncellendi",
                EntityName = "Product",
                RecordId = parentProductId.ToString(),
                Description = $"Ürün #{parentProductId} için {cleanItems.Count} bileşenli kit reçetesi kaydedildi.",
                Timestamp = DateTime.UtcNow
            });

            await ctx.SaveChangesAsync(ct);
            _notifier?.NotifyChanged("Products", parentProductId);
            return Result.Success(cleanItems.Count);
        }, cancellationToken: ct);
    }
}
