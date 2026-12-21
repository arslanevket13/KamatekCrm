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

// @anchor: su1a-u04-smart-purchasing-guard-service
public sealed class SmartPurchasingGuardService : ISmartPurchasingGuardService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;

    public SmartPurchasingGuardService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
    }

    public async Task<Result<DuplicateInvoiceWarningDto?>> CheckDuplicateSupplierInvoiceAsync(
        int supplierId,
        string? invoiceNumber,
        int? excludePoId = null,
        CancellationToken ct = default)
    {
        if (supplierId <= 0 || string.IsNullOrWhiteSpace(invoiceNumber))
            return Result.Success<DuplicateInvoiceWarningDto?>(null);

        var normalized = invoiceNumber.Trim().ToUpperInvariant();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var query = ctx.PurchaseOrders.AsNoTracking()
            .Where(po => !po.IsDeleted
                         && po.SupplierId == supplierId
                         && po.Status != PurchaseStatus.Cancelled
                         && po.InvoiceNumber != null
                         && po.InvoiceNumber.Trim().ToUpper() == normalized);

        if (excludePoId is > 0)
            query = query.Where(po => po.Id != excludePoId.Value);

        var existing = await query
            .OrderByDescending(po => po.OrderDate)
            .Select(po => new { po.Id, po.InvoiceNumber, po.OrderDate, po.TotalAmount })
            .FirstOrDefaultAsync(ct);

        if (existing is null)
            return Result.Success<DuplicateInvoiceWarningDto?>(null);

        var localDate = existing.OrderDate.ToLocalTime().ToString("dd.MM.yyyy");
        var warning = new DuplicateInvoiceWarningDto(
            existing.Id,
            existing.InvoiceNumber,
            existing.OrderDate,
            existing.TotalAmount,
            $"Bu tedarikçide '{existing.InvoiceNumber}' fatura numarası zaten kayıtlı (PO #{existing.Id}, {localDate}).");

        return Result.Success<DuplicateInvoiceWarningDto?>(warning);
    }

    public async Task<Result<IReadOnlyList<ReplenishmentSupplierGroupDto>>> GetConsolidatedReplenishmentPreviewAsync(
        CancellationToken ct = default)
    {
        var canViewCost = _auth?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        // 1. Açık aktif işlerdeki parça ihtiyaçları (SQL GroupBy)
        var openJobNeeds = await ctx.ServiceJobItems.AsNoTracking()
            .Where(i => i.ProductId.HasValue
                        && i.ServiceJob != null
                        && !i.ServiceJob.IsDeleted
                        && i.ServiceJob.Status != JobStatus.Completed
                        && i.ServiceJob.Status != JobStatus.Cancelled
                        && i.ServiceJob.Status != JobStatus.Delivered
                        && i.ServiceJob.Status != JobStatus.Rejected)
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.QuantityUsed) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct);

        // 2. Bekleyen açık satın alma siparişlerindeki miktarlar (mükerrer PO önleme)
        var openPoPending = await ctx.PurchaseOrderItems.AsNoTracking()
            .Where(i => i.ProductId.HasValue
                        && i.PurchaseOrder != null
                        && !i.PurchaseOrder.IsDeleted
                        && (i.PurchaseOrder.Status == PurchaseStatus.Pending
                            || i.PurchaseOrder.Status == PurchaseStatus.Ordered
                            || i.PurchaseOrder.Status == PurchaseStatus.Shipped
                            || i.PurchaseOrder.Status == PurchaseStatus.PartiallyReceived))
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct);

        // 3. Kritik stok veya açık iş ihtiyacı olan ürünler
        var neededProductIds = openJobNeeds.Keys.ToList();
        var products = await ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted
                        && (p.TotalStockQuantity <= p.MinStockLevel || neededProductIds.Contains(p.Id)))
            .Select(p => new
            {
                p.Id,
                p.ProductName,
                p.SKU,
                p.TotalStockQuantity,
                p.MinStockLevel,
                p.SupplierId,
                p.PurchasePrice,
                p.AverageCost
            })
            .Take(400)
            .ToListAsync(ct);

        if (products.Count == 0)
            return Result.Success<IReadOnlyList<ReplenishmentSupplierGroupDto>>(Array.Empty<ReplenishmentSupplierGroupDto>());

        var productIds = products.Select(p => p.Id).ToList();
        var preferredLinks = await ctx.SupplierProducts.AsNoTracking()
            .Where(sp => productIds.Contains(sp.ProductId) && sp.IsPreferred)
            .Select(sp => new { sp.ProductId, sp.SupplierId, sp.LastUnitCost })
            .ToListAsync(ct);
        var preferredMap = preferredLinks
            .GroupBy(x => x.ProductId)
            .ToDictionary(g => g.Key, g => g.First());

        var supplierIds = products.Select(p => p.SupplierId)
            .Concat(preferredLinks.Select(l => (int?)l.SupplierId))
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var supplierNames = await ctx.Suppliers.AsNoTracking()
            .Where(s => supplierIds.Contains(s.Id))
            .Select(s => new { s.Id, s.CompanyName })
            .ToDictionaryAsync(s => s.Id, s => s.CompanyName, ct);

        var rows = new List<(int? SupplierId, ReplenishmentItemDto Item)>();
        foreach (var p in products)
        {
            openJobNeeds.TryGetValue(p.Id, out var jobQty);
            openPoPending.TryGetValue(p.Id, out var poQty);

            var targetStock = Math.Max(p.MinStockLevel, 0) + jobQty;
            var suggested = targetStock - p.TotalStockQuantity - poQty;
            if (suggested <= 0) continue;

            preferredMap.TryGetValue(p.Id, out var pref);
            var supId = pref?.SupplierId ?? p.SupplierId;
            var unitCost = pref?.LastUnitCost > 0
                ? pref.LastUnitCost
                : (p.AverageCost > 0 ? p.AverageCost : p.PurchasePrice);

            rows.Add((supId, new ReplenishmentItemDto(
                p.Id,
                p.ProductName,
                p.SKU,
                p.TotalStockQuantity,
                p.MinStockLevel,
                jobQty,
                poQty,
                suggested,
                canViewCost ? unitCost : null,
                !canViewCost)));
        }

        var groups = rows
            .GroupBy(r => r.SupplierId)
            .Select(g => new ReplenishmentSupplierGroupDto(
                g.Key,
                g.Key.HasValue && supplierNames.TryGetValue(g.Key.Value, out var name) ? name : "Tedarikçi Atanmamış",
                g.Count(),
                g.Sum(x => x.Item.SuggestedOrderQty),
                g.Select(x => x.Item).OrderByDescending(i => i.SuggestedOrderQty).ToList()))
            .OrderByDescending(g => g.TotalSuggestedUnits)
            .ToList();

        return Result.Success<IReadOnlyList<ReplenishmentSupplierGroupDto>>(groups);
    }
}
