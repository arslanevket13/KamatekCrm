using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su2a-u08-operations-radar-service
public sealed class OperationsRadarService : IOperationsRadarService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _auth;
    private readonly IPosCartParkService? _parkService;
    private readonly IFinanceReadService? _financeRead;

    public OperationsRadarService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? auth = null,
        IPosCartParkService? parkService = null,
        IFinanceReadService? financeRead = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _auth = auth;
        _parkService = parkService;
        _financeRead = financeRead;
    }

    public async Task<Result<ShiftHandoverDossierDto>> BuildShiftHandoverDossierAsync(
        DateTime? localDate = null,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var targetLocal = (localDate ?? nowUtc.Add(TurkeyOffset)).Date;
        var startUtc = DateTime.SpecifyKind(targetLocal - TurkeyOffset, DateTimeKind.Utc);
        var tomorrowEndUtc = startUtc.AddDays(2);

        int criticalJobs = 0, waitingParts = 0, dueCallbacks = 0, parkedCarts = 0;
        decimal? cashVariance = null;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        try
        {
            criticalJobs = await ctx.ServiceJobs.AsNoTracking()
                .CountAsync(j => !j.IsDeleted
                                 && (j.Priority == JobPriority.Critical || j.Priority == JobPriority.Urgent)
                                 && j.Status != JobStatus.Completed
                                 && j.Status != JobStatus.Cancelled
                                 && j.Status != JobStatus.Delivered, ct);

            waitingParts = await ctx.ServiceJobs.AsNoTracking()
                .CountAsync(j => !j.IsDeleted && j.Status == JobStatus.WaitingForParts, ct);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Handover dossier job counts failed: {ex.Message}");
        }

        try
        {
            dueCallbacks = await ctx.CustomerInteractions.AsNoTracking()
                .CountAsync(i => i.IsActive
                                 && i.Status != InteractionStatus.Completed
                                 && i.Status != InteractionStatus.Cancelled
                                 && i.FollowUpDate != null
                                 && i.FollowUpDate >= startUtc
                                 && i.FollowUpDate < tomorrowEndUtc, ct);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Handover dossier callbacks failed: {ex.Message}");
        }

        try
        {
            if (_parkService is not null)
            {
                var parked = await _parkService.GetParkedCartsAsync(null, ct);
                if (parked.IsSuccess && parked.Value is not null)
                    parkedCarts = parked.Value.Count;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Handover dossier parked carts failed: {ex.Message}");
        }

        try
        {
            if (_financeRead is not null)
            {
                var closing = await _financeRead.GetRecentDayClosingsAsync(1, ct);
                if (closing.IsSuccess && closing.Value is { Count: > 0 })
                    cashVariance = closing.Value[0].Variance;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Handover dossier cash variance failed: {ex.Message}");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"VARDİYA DEVİR ÖZETİ — {targetLocal:dd.MM.yyyy}");
        sb.AppendLine($"• Kritik açık iş: {criticalJobs}");
        sb.AppendLine($"• Parça bekleyen iş: {waitingParts}");
        sb.AppendLine($"• Bugün/yarın geri dönüş: {dueCallbacks}");
        sb.AppendLine($"• Park edilmiş POS sepeti: {parkedCarts}");
        if (cashVariance.HasValue)
            sb.AppendLine($"• Son kasa farkı: {cashVariance.Value:N2} ₺");

        return Result.Success(new ShiftHandoverDossierDto(
            targetLocal,
            nowUtc,
            cashVariance,
            criticalJobs,
            parkedCarts,
            dueCallbacks,
            waitingParts,
            sb.ToString().TrimEnd()));
    }

    public async Task<Result<IReadOnlyList<TechnicianDurationCalibrationDto>>> GetTechnicianDurationCalibrationAsync(
        int days = 90,
        CancellationToken ct = default)
    {
        var windowDays = Math.Clamp(days, 7, 180);
        var cutoffUtc = DateTime.UtcNow.AddDays(-windowDays);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var raw = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted
                        && j.StartedAt.HasValue
                        && j.CompletedDate.HasValue
                        && j.CompletedDate.Value >= cutoffUtc)
            .Select(j => new
            {
                j.AssignedUserId,
                TechName = j.AssignedUser != null ? (j.AssignedUser.Ad + " " + j.AssignedUser.Soyad).Trim() : "Atanmamış",
                j.WorkOrderType,
                j.EstimatedDuration,
                j.StartedAt,
                j.CompletedDate
            })
            .Take(2000)
            .ToListAsync(ct);

        var samples = raw
            .Select(r => new
            {
                r.AssignedUserId,
                r.TechName,
                r.WorkOrderType,
                Estimated = r.EstimatedDuration ?? DefaultDuration(r.WorkOrderType),
                ActualMinutes = (int)(r.CompletedDate!.Value - r.StartedAt!.Value).TotalMinutes
            })
            .Where(x => x.ActualMinutes >= 5 && x.ActualMinutes <= 1440)
            .ToList();

        var results = samples
            .GroupBy(x => new { x.AssignedUserId, x.TechName, x.WorkOrderType })
            .Where(g => g.Count() >= 3)
            .Select(g =>
            {
                var ordered = g.Select(x => x.ActualMinutes).OrderBy(v => v).ToList();
                var median = ordered[ordered.Count / 2];
                var estAvg = (int)Math.Round(g.Average(x => x.Estimated));
                var driftPct = estAvg > 0 ? Math.Round(((median - estAvg) * 100m) / estAvg, 1) : 0m;
                return new TechnicianDurationCalibrationDto(
                    g.Key.AssignedUserId,
                    string.IsNullOrWhiteSpace(g.Key.TechName) ? "Atanmamış" : g.Key.TechName,
                    g.Key.WorkOrderType,
                    g.Count(),
                    estAvg,
                    median,
                    driftPct,
                    Math.Abs(driftPct) >= 25m);
            })
            .OrderByDescending(r => Math.Abs(r.DriftPercent))
            .ToList();

        return Result.Success<IReadOnlyList<TechnicianDurationCalibrationDto>>(results);
    }

    public async Task<Result<IReadOnlyList<LossPreventionAlertDto>>> GetLossPreventionRadarAsync(
        int days = 14,
        CancellationToken ct = default)
    {
        var authorized = (_auth?.IsAuthorized(ApplicationPermission.ViewFinance) ?? false)
                         || (_auth?.IsAuthorized(ApplicationPermission.AccessDiagnostics) ?? false);
        if (!authorized)
            return Result.Failure<IReadOnlyList<LossPreventionAlertDto>>("Güvenlik ve kayıp radarı için yetkiniz bulunmuyor.");

        var windowDays = Math.Clamp(days, 1, 30);
        var cutoffUtc = DateTime.UtcNow.AddDays(-windowDays);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var alerts = new List<LossPreventionAlertDto>();

        var suspiciousOrders = await ctx.SalesOrders.AsNoTracking()
            .Where(s => s.Date >= cutoffUtc
                        && (s.Status == SalesOrderStatus.Cancelled
                            || s.Status == SalesOrderStatus.Refunded
                            || (s.SubTotal > 0m && (s.DiscountTotal / s.SubTotal) >= 0.20m)))
            .OrderByDescending(s => s.Date)
            .Select(s => new { s.Id, s.OrderNumber, s.Date, s.CreatedBy, s.Status, s.SubTotal, s.DiscountTotal })
            .Take(50)
            .ToListAsync(ct);

        foreach (var s in suspiciousOrders)
        {
            var local = s.Date.ToLocalTime();
            var isAfterHours = local.Hour >= 22 || local.Hour < 7;
            var discPct = s.SubTotal > 0m ? Math.Round((s.DiscountTotal / s.SubTotal) * 100m, 1) : 0m;
            var reason = s.Status is SalesOrderStatus.Cancelled or SalesOrderStatus.Refunded
                ? $"Satış {s.Status}" + (isAfterHours ? " (Mesai dışı)" : "")
                : $"Yüksek iskonto %{discPct:N1}";

            alerts.Add(new LossPreventionAlertDto(
                local,
                isAfterHours ? "AfterHours" : "DiscountOrVoid",
                s.CreatedBy ?? "Sistem",
                $"{s.OrderNumber}: {reason}",
                isAfterHours || discPct >= 30m ? "Critical" : "Warning",
                "SalesOrder",
                s.Id));
        }

        var logs = await ctx.ActivityLogs.AsNoTracking()
            .Where(l => l.Timestamp >= cutoffUtc
                        && (l.ActionType == "Delete" || l.ActionType == "PriceUpdate" || l.ActionType == "BulkPriceUpdate"))
            .OrderByDescending(l => l.Timestamp)
            .Select(l => new { l.Id, l.Timestamp, l.Username, l.ActionType, l.Description, l.EntityName })
            .Take(50)
            .ToListAsync(ct);

        foreach (var l in logs)
        {
            var local = l.Timestamp.ToLocalTime();
            var isAfterHours = local.Hour >= 22 || local.Hour < 7;
            if (!isAfterHours && l.ActionType != "BulkPriceUpdate") continue;

            alerts.Add(new LossPreventionAlertDto(
                local,
                l.ActionType,
                l.Username ?? "Sistem",
                l.Description ?? l.ActionType,
                isAfterHours ? "Critical" : "Warning",
                l.EntityName ?? "ActivityLog",
                l.Id));
        }

        return Result.Success<IReadOnlyList<LossPreventionAlertDto>>(
            alerts.OrderByDescending(a => a.TimestampLocal).Take(100).ToList());
    }

    private static int DefaultDuration(WorkOrderType type) => type switch
    {
        WorkOrderType.Discovery => 30,
        WorkOrderType.Repair => 45,
        WorkOrderType.Maintenance => 40,
        WorkOrderType.Installation => 120,
        WorkOrderType.Inspection => 30,
        WorkOrderType.Replacement => 60,
        _ => 45
    };
}
