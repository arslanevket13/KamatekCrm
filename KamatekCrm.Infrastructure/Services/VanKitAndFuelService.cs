using System;
using System.Collections.Generic;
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

// @anchor: su4a-u10-van-kit-fuel-service
public sealed class VanKitAndFuelService : IVanKitAndFuelService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public VanKitAndFuelService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _notifier = notifier;
    }

    public async Task<Result<IReadOnlyList<VehicleKitTemplateDto>>> GetKitTemplatesAsync(CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var list = await ctx.VehicleKitTemplates.AsNoTracking()
            .Where(t => t.IsActive)
            .Join(ctx.Products.AsNoTracking(),
                t => t.ProductId,
                p => p.Id,
                (t, p) => new VehicleKitTemplateDto(t.Id, t.Name, t.ProductId, p.ProductName, p.SKU, t.MinQuantity, t.IsActive))
            .OrderBy(x => x.Name)
            .ThenBy(x => x.ProductName)
            .ToListAsync(ct);
        return Result.Success<IReadOnlyList<VehicleKitTemplateDto>>(list);
    }

    public async Task<Result<int>> SaveKitTemplateItemAsync(string name, int productId, int minQuantity, string actorName, CancellationToken ct = default)
    {
        if (productId <= 0 || minQuantity <= 0)
            return Result.Failure<int>("Ürün ve minimum miktar (>0) geçerli olmalıdır.");

        var cleanName = string.IsNullOrWhiteSpace(name) ? "Standart Çanta" : name.Trim();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var existing = await ctx.VehicleKitTemplates
            .FirstOrDefaultAsync(t => t.Name == cleanName && t.ProductId == productId, ct);

        if (existing is not null)
        {
            existing.MinQuantity = minQuantity;
            existing.IsActive = true;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }
        else
        {
            existing = new VehicleKitTemplate
            {
                Name = cleanName,
                ProductId = productId,
                MinQuantity = minQuantity,
                IsActive = true,
                UpdatedAtUtc = DateTime.UtcNow
            };
            ctx.VehicleKitTemplates.Add(existing);
        }

        await ctx.SaveChangesAsync(ct);
        return Result.Success(existing.Id);
    }

    public async Task<Result<bool>> DeleteKitTemplateItemAsync(int templateId, string actorName, CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var item = await ctx.VehicleKitTemplates.FirstOrDefaultAsync(t => t.Id == templateId, ct);
        if (item is null) return Result.Failure<bool>("Şablon kalemi bulunamadı.");

        ctx.VehicleKitTemplates.Remove(item);
        await ctx.SaveChangesAsync(ct);
        return Result.Success(true);
    }

    public async Task<Result<IReadOnlyList<VehicleKitShortageDto>>> EvaluateVehicleKitShortagesAsync(
        int sourceWarehouseId,
        int vehicleWarehouseId,
        CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var templates = await ctx.VehicleKitTemplates.AsNoTracking()
            .Where(t => t.IsActive)
            .Join(ctx.Products.AsNoTracking(),
                t => t.ProductId,
                p => p.Id,
                (t, p) => new { t.ProductId, p.ProductName, p.SKU, t.MinQuantity })
            .ToListAsync(ct);

        if (templates.Count == 0)
            return Result.Success<IReadOnlyList<VehicleKitShortageDto>>(Array.Empty<VehicleKitShortageDto>());

        var productIds = templates.Select(t => t.ProductId).Distinct().ToList();
        var vehicleQty = await ctx.Inventories.AsNoTracking()
            .Where(i => i.WarehouseId == vehicleWarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
            .ToDictionaryAsync(i => i.ProductId!.Value, i => i.Quantity, ct);

        var sourceQty = await ctx.Inventories.AsNoTracking()
            .Where(i => i.WarehouseId == sourceWarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
            .ToDictionaryAsync(i => i.ProductId!.Value, i => i.Quantity, ct);

        var list = templates
            .GroupBy(t => new { t.ProductId, t.ProductName, t.SKU })
            .Select(g =>
            {
                var minQty = g.Max(x => x.MinQuantity);
                vehicleQty.TryGetValue(g.Key.ProductId, out var cur);
                sourceQty.TryGetValue(g.Key.ProductId, out var avail);
                var shortage = Math.Max(0, minQty - cur);
                return new VehicleKitShortageDto(g.Key.ProductId, g.Key.ProductName, g.Key.SKU, minQty, cur, shortage, avail);
            })
            .OrderByDescending(x => x.ShortageQty)
            .ToList();

        return Result.Success<IReadOnlyList<VehicleKitShortageDto>>(list);
    }

    public async Task<Result<int>> ReplenishVehicleKitAsync(
        int sourceWarehouseId,
        int vehicleWarehouseId,
        string actorName,
        CancellationToken ct = default)
    {
        if (sourceWarehouseId <= 0 || vehicleWarehouseId <= 0 || sourceWarehouseId == vehicleWarehouseId)
            return Result.Failure<int>("Farklı kaynak ve araç deposu seçilmelidir.");

        var shortageRes = await EvaluateVehicleKitShortagesAsync(sourceWarehouseId, vehicleWarehouseId, ct);
        if (!shortageRes.IsSuccess || shortageRes.Value is null)
            return Result.Failure<int>(shortageRes.Error ?? "Eksikler hesaplanamadı.");

        var toMove = shortageRes.Value.Where(s => s.ShortageQty > 0 && s.SourceAvailableQty > 0).ToList();
        if (toMove.Count == 0)
            return Result.Success(0);

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        return await ctx.ExecuteInTransactionAsync(async _ =>
        {
            int totalUnits = 0;
            foreach (var item in toMove)
            {
                var srcInv = await ctx.Inventories.SingleOrDefaultAsync(i => i.ProductId == item.ProductId && i.WarehouseId == sourceWarehouseId, ct);
                if (srcInv is null || srcInv.Quantity <= 0) continue;

                var qty = Math.Min(item.ShortageQty, srcInv.Quantity);
                srcInv.Quantity -= qty;

                var dstInv = await ctx.Inventories.SingleOrDefaultAsync(i => i.ProductId == item.ProductId && i.WarehouseId == vehicleWarehouseId, ct);
                if (dstInv is null)
                {
                    dstInv = new Inventory { ProductId = item.ProductId, WarehouseId = vehicleWarehouseId, Quantity = 0, AverageCost = srcInv.AverageCost };
                    ctx.Inventories.Add(dstInv);
                }
                dstInv.Quantity += qty;

                ctx.StockTransactions.Add(new StockTransaction
                {
                    Date = nowUtc,
                    ProductId = item.ProductId,
                    SourceWarehouseId = sourceWarehouseId,
                    TargetWarehouseId = vehicleWarehouseId,
                    Quantity = qty,
                    UnitCost = srcInv.AverageCost,
                    TransactionType = StockTransactionType.Transfer,
                    Description = $"Araç Min-Stok Çanta Tamamlama ({item.ProductName})",
                    ReferenceId = $"VANKIT-{vehicleWarehouseId}",
                    UserId = actor
                });
                totalUnits += qty;
            }

            ctx.ActivityLogs.Add(new ActivityLog
            {
                Username = actor,
                ActionType = "VanKitReplenish",
                Action = "Araç Çantası Tamamlandı",
                EntityName = "Warehouse",
                RecordId = vehicleWarehouseId.ToString(),
                Description = $"Araç deposu #{vehicleWarehouseId} için toplam {totalUnits} adet min-stok transfer edildi.",
                Timestamp = nowUtc
            });

            await ctx.SaveChangesAsync(ct);
            _notifier?.NotifyChanged("Products", null);
            _notifier?.NotifyChanged("ServiceJobs", null);
            return Result.Success(totalUnits);
        }, cancellationToken: ct);
    }

    public async Task<Result<CompletionPhotoGateResultDto>> CheckCompletionPhotoGateAsync(int serviceJobId, CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var job = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => j.Id == serviceJobId && !j.IsDeleted)
            .Select(j => new { j.Id, j.WorkOrderType, j.PhotoPathsJson })
            .FirstOrDefaultAsync(ct);

        if (job is null)
            return Result.Failure<CompletionPhotoGateResultDto>("İş emri bulunamadı.");

        if (job.WorkOrderType != WorkOrderType.Installation)
            return Result.Success(new CompletionPhotoGateResultDto(serviceJobId, false, 0, true, "Montaj dışı iş — fotoğraf kapısı uygulanmaz."));

        var evidenceCount = await ctx.ServiceJobEvidence.AsNoTracking()
            .CountAsync(e => e.ServiceJobId == serviceJobId, ct);

        var jsonCount = 0;
        if (!string.IsNullOrWhiteSpace(job.PhotoPathsJson) && job.PhotoPathsJson.Trim().Length > 2)
        {
            try
            {
                var list = System.Text.Json.JsonSerializer.Deserialize<List<string>>(job.PhotoPathsJson);
                jsonCount = list?.Count ?? 0;
            }
            catch (System.Text.Json.JsonException)
            {
                jsonCount = 0;
            }
        }

        var total = evidenceCount + jsonCount;
        var passed = total > 0;
        return Result.Success(new CompletionPhotoGateResultDto(
            serviceJobId,
            true,
            total,
            passed,
            passed ? $"{total} tamamlama fotoğrafı mevcut." : "Montaj işi için en az 1 tamamlama fotoğrafı gereklidir."));
    }

    public async Task<Result<bool>> RecordPhotoGateOverrideAsync(int serviceJobId, string overrideReason, string actorName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(overrideReason) || overrideReason.Trim().Length < 5)
            return Result.Failure<bool>("İstisna gerekçesi en az 5 karakter olmalıdır.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        ctx.ActivityLogs.Add(new ActivityLog
        {
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
            ActionType = "PHOTO_GATE_OVERRIDE",
            Action = "Fotoğraf Kapısı İstisnası",
            EntityName = "ServiceJob",
            RecordId = serviceJobId.ToString(),
            Description = overrideReason.Trim(),
            Timestamp = DateTime.UtcNow
        });

        await ctx.SaveChangesAsync(ct);
        return Result.Success(true);
    }

    public async Task<Result<bool>> RecordJobFuelExpenseAsync(int serviceJobId, decimal amount, string actorName, CancellationToken ct = default)
    {
        if (amount < 0m)
            return Result.Failure<bool>("Yakıt tutarı negatif olamaz.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var job = await ctx.ServiceJobs.FirstOrDefaultAsync(j => j.Id == serviceJobId && !j.IsDeleted, ct);
        if (job is null) return Result.Failure<bool>("İş emri bulunamadı.");

        job.FuelExpense = Math.Round(amount, 2);
        ctx.ActivityLogs.Add(new ActivityLog
        {
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
            ActionType = "FuelExpense",
            Action = "Yakıt Gideri Girildi",
            EntityName = "ServiceJob",
            RecordId = serviceJobId.ToString(),
            Description = $"#{serviceJobId} yakıt tutarı: {job.FuelExpense:N2} ₺",
            Timestamp = DateTime.UtcNow
        });

        await ctx.SaveChangesAsync(ct);
        _notifier?.NotifyChanged("ServiceJobs", serviceJobId);
        _notifier?.NotifyChanged("Routes", job.AssignedUserId);
        return Result.Success(true);
    }

    public async Task<Result<IReadOnlyList<RouteFuelAnomalyRowDto>>> GetRouteFuelAnomalyReportAsync(int days = 30, CancellationToken ct = default)
    {
        var windowDays = Math.Clamp(days, 7, 90);
        var cutoffUtc = DateTime.SpecifyKind(DateTime.UtcNow.Add(TurkeyOffset).Date.AddDays(-windowDays) - TurkeyOffset, DateTimeKind.Utc);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var kmByDay = await ctx.RoutePoints.AsNoTracking()
            .Where(r => r.UserId.HasValue && r.Date >= cutoffUtc && r.EstimatedTravelKm > 0)
            .GroupBy(r => new { UserId = r.UserId!.Value, Day = r.Date.Date })
            .Select(g => new { g.Key.UserId, g.Key.Day, Km = g.Sum(x => x.EstimatedTravelKm) })
            .ToListAsync(ct);

        var fuelByDay = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted && j.AssignedUserId.HasValue && j.FuelExpense.HasValue && j.FuelExpense.Value > 0m && j.ScheduledDate.HasValue && j.ScheduledDate.Value >= cutoffUtc)
            .GroupBy(j => new { UserId = j.AssignedUserId!.Value, Day = j.ScheduledDate!.Value.Date })
            .Select(g => new { g.Key.UserId, g.Key.Day, Fuel = g.Sum(x => x.FuelExpense!.Value) })
            .ToListAsync(ct);

        var userIds = kmByDay.Select(x => x.UserId).Concat(fuelByDay.Select(x => x.UserId)).Distinct().ToList();
        var names = await ctx.Users.AsNoTracking()
            .Where(u => userIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => (u.Ad + " " + u.Soyad).Trim(), ct);

        var joined = new List<(int UserId, string Name, DateTime Day, double Km, decimal Fuel, decimal CostPerKm)>();
        foreach (var k in kmByDay)
        {
            var f = fuelByDay.FirstOrDefault(x => x.UserId == k.UserId && x.Day == k.Day);
            if (f is null || k.Km <= 0 || f.Fuel <= 0m) continue;
            var cpk = Math.Round(f.Fuel / (decimal)k.Km, 2);
            joined.Add((k.UserId, names.TryGetValue(k.UserId, out var n) && !string.IsNullOrWhiteSpace(n) ? n : $"Teknisyen #{k.UserId}", k.Day, Math.Round(k.Km, 1), f.Fuel, cpk));
        }

        if (joined.Count == 0)
            return Result.Success<IReadOnlyList<RouteFuelAnomalyRowDto>>(Array.Empty<RouteFuelAnomalyRowDto>());

        var orderedCpk = joined.Select(x => x.CostPerKm).OrderBy(v => v).ToList();
        var median = orderedCpk[orderedCpk.Count / 2];

        var rows = joined
            .Select(x => new RouteFuelAnomalyRowDto(
                x.UserId, x.Name, x.Day, x.Km, x.Fuel, x.CostPerKm, median,
                joined.Count >= 3 && median > 0m && x.CostPerKm >= median * 1.25m))
            .OrderByDescending(r => r.IsAnomaly)
            .ThenByDescending(r => r.CostPerKm)
            .ToList();

        return Result.Success<IReadOnlyList<RouteFuelAnomalyRowDto>>(rows);
    }
}
