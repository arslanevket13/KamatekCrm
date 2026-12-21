using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: wf3a-w09-field-logistics-service
public sealed class FieldLogisticsService : IFieldLogisticsService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public FieldLogisticsService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _notifier = notifier;
    }

    public async Task<Result<TechnicianPickListResultDto>> BuildDailyPickListAsync(
        int? technicianUserId,
        IReadOnlyList<int> serviceJobIds,
        int sourceWarehouseId,
        int? vehicleWarehouseId,
        CancellationToken ct = default)
    {
        if (sourceWarehouseId <= 0)
            return Result.Failure<TechnicianPickListResultDto>("Kaynak depo seçilmelidir.");

        var validJobIds = (serviceJobIds ?? Array.Empty<int>()).Where(id => id > 0).Distinct().ToList();
        var nowUtc = DateTime.UtcNow;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var sourceWh = await ctx.Warehouses.AsNoTracking()
            .Where(w => w.Id == sourceWarehouseId)
            .Select(w => new { w.Id, w.Name })
            .SingleOrDefaultAsync(ct);
        if (sourceWh is null)
            return Result.Failure<TechnicianPickListResultDto>("Kaynak depo bulunamadı.");

        string vehicleWhName = "Seçilmedi";
        if (vehicleWarehouseId is > 0)
        {
            vehicleWhName = await ctx.Warehouses.AsNoTracking()
                .Where(w => w.Id == vehicleWarehouseId.Value)
                .Select(w => w.Name)
                .SingleOrDefaultAsync(ct) ?? $"Depo #{vehicleWarehouseId.Value}";
        }

        string techName = "Teknisyen";
        if (technicianUserId is > 0)
        {
            techName = await ctx.Users.AsNoTracking()
                .Where(u => u.Id == technicianUserId.Value)
                .Select(u => u.Ad + " " + u.Soyad)
                .SingleOrDefaultAsync(ct) ?? $"Teknisyen #{technicianUserId.Value}";
        }

        if (validJobIds.Count == 0)
        {
            return Result.Success(new TechnicianPickListResultDto(
                technicianUserId, techName.Trim(), sourceWh.Id, sourceWh.Name,
                vehicleWarehouseId, vehicleWhName, nowUtc, validJobIds, Array.Empty<PickListLineDto>(), 0));
        }

        var jobItems = await ctx.ServiceJobItems.AsNoTracking()
            .Where(i => i.ServiceJobId.HasValue && validJobIds.Contains(i.ServiceJobId.Value) && i.ProductId.HasValue && i.QuantityUsed > 0)
            .Select(i => new { JobId = i.ServiceJobId!.Value, ProductId = i.ProductId!.Value, Quantity = i.QuantityUsed })
            .ToListAsync(ct);

        if (jobItems.Count == 0)
        {
            return Result.Success(new TechnicianPickListResultDto(
                technicianUserId, techName.Trim(), sourceWh.Id, sourceWh.Name,
                vehicleWarehouseId, vehicleWhName, nowUtc, validJobIds, Array.Empty<PickListLineDto>(), 0));
        }

        var productIds = jobItems.Select(x => x.ProductId).Distinct().ToList();
        var products = await ctx.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .Select(p => new { p.Id, p.ProductName, p.SKU, p.Unit })
            .ToDictionaryAsync(p => p.Id, ct);

        var sourceStock = await ctx.Inventories.AsNoTracking()
            .Where(i => i.WarehouseId == sourceWarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct);

        var vehicleStock = vehicleWarehouseId is > 0
            ? await ctx.Inventories.AsNoTracking()
                .Where(i => i.WarehouseId == vehicleWarehouseId.Value && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Qty, ct)
            : new Dictionary<int, int>();

        var lines = jobItems
            .GroupBy(x => x.ProductId)
            .Select(g =>
            {
                products.TryGetValue(g.Key, out var prod);
                var totalReq = g.Sum(x => x.Quantity);
                var inVehicle = vehicleStock.GetValueOrDefault(g.Key, 0);
                var netToLoad = Math.Max(0, totalReq - inVehicle);
                var srcAvail = sourceStock.GetValueOrDefault(g.Key, 0);
                var jobsLabel = string.Join(", ", g.Select(x => $"#{x.JobId}").Distinct().OrderBy(s => s));
                return new PickListLineDto(
                    g.Key,
                    prod?.ProductName ?? $"Ürün #{g.Key}",
                    prod?.SKU ?? string.Empty,
                    prod?.Unit ?? "Adet",
                    totalReq,
                    inVehicle,
                    netToLoad,
                    srcAvail,
                    netToLoad > srcAvail,
                    jobsLabel);
            })
            .OrderByDescending(l => l.IsShortage)
            .ThenByDescending(l => l.NetToLoadQty)
            .ThenBy(l => l.ProductName)
            .ToList();

        return Result.Success(new TechnicianPickListResultDto(
            technicianUserId, techName.Trim(), sourceWh.Id, sourceWh.Name,
            vehicleWarehouseId, vehicleWhName, nowUtc, validJobIds, lines, lines.Count(l => l.IsShortage)));
    }

    public async Task<Result<TransferPickListResultDto>> TransferPickListToVehicleAsync(
        TransferPickListRequest request,
        CancellationToken ct = default)
    {
        if (request.SourceWarehouseId <= 0 || request.VehicleWarehouseId <= 0)
            return Result.Failure<TransferPickListResultDto>("Kaynak ve araç deposu seçilmelidir.");
        if (request.SourceWarehouseId == request.VehicleWarehouseId)
            return Result.Failure<TransferPickListResultDto>("Kaynak ve hedef araç deposu aynı olamaz.");

        var pickRes = await BuildDailyPickListAsync(
            request.TechnicianUserId, request.ServiceJobIds, request.SourceWarehouseId, request.VehicleWarehouseId, ct);
        if (pickRes.IsFailure || pickRes.Value is null)
            return Result.Failure<TransferPickListResultDto>(pickRes.Error);

        var toTransfer = pickRes.Value.Lines.Where(l => l.NetToLoadQty > 0).ToList();
        if (toTransfer.Count == 0)
            return Result.Success(new TransferPickListResultDto(0, 0, Array.Empty<string>()));

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim();
        var skippedShortages = new List<string>();
        var transferredLines = 0;
        var totalUnits = 0;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            try
            {
                foreach (var line in toTransfer)
                {
                    var srcInv = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == line.ProductId && i.WarehouseId == request.SourceWarehouseId, ct);
                    var available = srcInv?.Quantity ?? 0;
                    var moveQty = Math.Min(line.NetToLoadQty, Math.Max(0, available));
                    if (moveQty <= 0)
                    {
                        skippedShortages.Add(line.ProductName);
                        continue;
                    }
                    if (moveQty < line.NetToLoadQty)
                        skippedShortages.Add($"{line.ProductName} (kısmi: {moveQty}/{line.NetToLoadQty})");

                    srcInv!.Quantity -= moveQty;
                    var dstInv = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == line.ProductId && i.WarehouseId == request.VehicleWarehouseId, ct);
                    if (dstInv is null)
                    {
                        dstInv = new Inventory { ProductId = line.ProductId, WarehouseId = request.VehicleWarehouseId, Quantity = 0, AverageCost = srcInv.AverageCost };
                        ctx.Inventories.Add(dstInv);
                    }
                    dstInv.Quantity += moveQty;

                    ctx.StockTransactions.Add(new StockTransaction
                    {
                        Date = nowUtc,
                        ProductId = line.ProductId,
                        SourceWarehouseId = request.SourceWarehouseId,
                        TargetWarehouseId = request.VehicleWarehouseId,
                        Quantity = moveQty,
                        UnitCost = srcInv.AverageCost,
                        TransactionType = StockTransactionType.Transfer,
                        Description = $"Sabah Çıkış Transferi ({line.ContributingJobLabels})",
                        ReferenceId = $"PICKLIST-{nowUtc:yyyyMMddHHmm}",
                        UserId = actor
                    });

                    transferredLines++;
                    totalUnits += moveQty;
                }

                if (transferredLines > 0)
                {
                    ctx.ActivityLogs.Add(new ActivityLog
                    {
                        Action = "Transfer",
                        ActionType = "Update",
                        EntityName = "StockTransfer",
                        RecordId = request.VehicleWarehouseId.ToString(),
                        Description = $"Araç deposuna sabah çıkış transferi: {transferredLines} kalem, {totalUnits} adet.",
                        Username = actor,
                        Timestamp = nowUtc,
                        UserAgent = "WPF Client"
                    });
                }

                await ctx.SaveChangesAsync(ct);
                if (tx is not null) await tx.CommitAsync(ct);

                if (transferredLines > 0)
                {
                    _notifier?.NotifyChanged("Products", null);
                    _notifier?.NotifyChanged("ServiceJobs", null);
                }

                return Result.Success(new TransferPickListResultDto(transferredLines, totalUnits, skippedShortages));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(ct);
                return Result.Failure<TransferPickListResultDto>($"Araç transferi tamamlanamadı: {ex.Message}");
            }
        }, IsolationLevel.Serializable, ct);
    }
}
