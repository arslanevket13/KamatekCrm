using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Akıllı rota optimizasyon (Stop 0, Nearest-Neighbor + 2-Opt), çoklu-teknisyen dengeleme
/// ve "Kim En Yakın?" acil iş öneri motoru.
/// </summary>
// @anchor: rp1a-smart-route-dispatch-service
public sealed class SmartRouteDispatchService : ISmartRouteDispatchService
{
    private static readonly TimeSpan TurkeyOffset = TimeSpan.FromHours(3);
    private const int ShiftStartHourLocal = 9;

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public SmartRouteDispatchService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _notifier = notifier;
    }

    public int GetDefaultServiceDurationMinutes(WorkOrderType workOrderType) => workOrderType switch
    {
        WorkOrderType.Discovery => 30,
        WorkOrderType.Repair => 45,
        WorkOrderType.Maintenance => 40,
        WorkOrderType.Installation => 120,
        WorkOrderType.Inspection => 30,
        WorkOrderType.Replacement => 60,
        _ => 45
    };

    public Task<Result<RouteOptimizationResultDto>> OptimizeRouteAsync(
        IReadOnlyList<RouteStopInputDto> stops,
        double? officeLatitude = null,
        double? officeLongitude = null,
        int shiftMinutesCap = 480,
        DateTime? localRouteDate = null,
        CancellationToken ct = default)
    {
        var startLat = officeLatitude.HasValue && GeoDistanceCalculator.IsValidCoordinate(officeLatitude.Value, officeLongitude ?? 0)
            ? officeLatitude.Value
            : GeoDistanceCalculator.DefaultOfficeLatitude;
        var startLng = officeLongitude.HasValue && GeoDistanceCalculator.IsValidCoordinate(startLat, officeLongitude.Value)
            ? officeLongitude.Value
            : GeoDistanceCalculator.DefaultOfficeLongitude;

        if (stops is null || stops.Count == 0)
        {
            return Task.FromResult(Result.Success(new RouteOptimizationResultDto(
                Array.Empty<RouteStopOptimizedDto>(), 0, 0, 0, shiftMinutesCap, false, 0)));
        }

        // Kilitli ve ziyaret edilmiş durakların sırasını koru
        var fixedStops = stops
            .Where(s => s.IsVisited || s.IsLocked)
            .OrderBy(s => s.OrderIndex)
            .ToList();

        var flexibleStops = stops
            .Where(s => !s.IsVisited && !s.IsLocked)
            .ToList();

        // Öncelik & sabit randevu bloklarına böl, her blokta Nearest-Neighbor + 2-Opt çalıştır
        var orderedFlexible = new List<RouteStopInputDto>();
        double anchorLat = fixedStops.LastOrDefault() is { } lastFixed
            && GeoDistanceCalculator.IsValidCoordinate(lastFixed.Latitude, lastFixed.Longitude)
            ? lastFixed.Latitude : startLat;
        double anchorLng = fixedStops.LastOrDefault() is { } lastFixedLng
            && GeoDistanceCalculator.IsValidCoordinate(lastFixedLng.Latitude, lastFixedLng.Longitude)
            ? lastFixedLng.Longitude : startLng;

        var priorityGroups = new[]
        {
            flexibleStops.Where(s => s.Priority is JobPriority.Critical or JobPriority.Urgent).ToList(),
            flexibleStops.Where(s => s.Priority is not (JobPriority.Critical or JobPriority.Urgent) && s.ScheduledDate.HasValue && s.ScheduledDate.Value.TimeOfDay != TimeSpan.Zero).ToList(),
            flexibleStops.Where(s => s.Priority is not (JobPriority.Critical or JobPriority.Urgent) && (!s.ScheduledDate.HasValue || s.ScheduledDate.Value.TimeOfDay == TimeSpan.Zero)).ToList()
        };

        foreach (var group in priorityGroups)
        {
            if (group.Count == 0) continue;
            var nnTour = BuildNearestNeighborTour(group, anchorLat, anchorLng);
            var improved = ApplyTwoOpt(nnTour, anchorLat, anchorLng);
            orderedFlexible.AddRange(improved);

            var last = improved.LastOrDefault(s => GeoDistanceCalculator.IsValidCoordinate(s.Latitude, s.Longitude));
            if (last is not null)
            {
                anchorLat = last.Latitude;
                anchorLng = last.Longitude;
            }
        }

        var combined = fixedStops.Concat(orderedFlexible).ToList();
        var cap = shiftMinutesCap > 0 ? shiftMinutesCap : 480;
        var result = ComputeMetricsAndEtas(combined, startLat, startLng, cap, localRouteDate ?? DateTime.UtcNow.Add(TurkeyOffset).Date);
        return Task.FromResult(Result.Success(result));
    }

    public async Task<Result<int>> SaveRouteAsync(
        int technicianUserId,
        DateTime localRouteDate,
        IReadOnlyList<RouteStopOptimizedDto> stops,
        string actorName,
        CancellationToken ct = default)
    {
        if (technicianUserId <= 0)
            return Result.Failure<int>("Geçerli bir teknisyen seçilmelidir.");

        var (utcStart, utcEnd) = GetTurkeyDayUtcBounds(localRouteDate);
        var routeDateUtc = DateTime.SpecifyKind(localRouteDate.Date, DateTimeKind.Utc);
        var nowUtc = DateTime.UtcNow;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        return await ctx.ExecuteInTransactionAsync(async _ =>
        {
            try
            {
                var existing = await ctx.RoutePoints
                    .Where(r => r.UserId == technicianUserId && ((r.Date >= utcStart && r.Date < utcEnd) || r.Date.Date == routeDateUtc.Date))
                    .ToListAsync(ct);

                ctx.RoutePoints.RemoveRange(existing);

                var order = 1;
                foreach (var stop in stops)
                {
                    ctx.RoutePoints.Add(new RoutePoint
                    {
                        UserId = technicianUserId,
                        ServiceJobId = stop.ServiceJobId,
                        CustomerId = stop.CustomerId,
                        Latitude = stop.Latitude,
                        Longitude = stop.Longitude,
                        Address = stop.Address ?? string.Empty,
                        OrderIndex = order++,
                        EstimatedArrival = stop.EstimatedArrivalUtc,
                        ActualArrival = stop.ActualArrivalUtc,
                        IsVisited = stop.IsVisited,
                        IsLocked = stop.IsLocked,
                        EstimatedTravelKm = stop.EstimatedTravelKm,
                        EstimatedTravelMinutes = stop.EstimatedTravelMinutes,
                        Date = routeDateUtc
                    });

                    if (stop.ServiceJobId is > 0)
                    {
                        var job = await ctx.ServiceJobs.FirstOrDefaultAsync(j => j.Id == stop.ServiceJobId.Value && !j.IsDeleted, ct);
                        if (job is not null)
                        {
                            job.AssignedUserId = technicianUserId;
                            job.IsRouteLocked = stop.IsLocked;
                        }
                    }
                }

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    UserId = technicianUserId,
                    Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName,
                    ActionType = "RouteSave",
                    Action = "Rota Kaydedildi",
                    EntityName = "RoutePoint",
                    RecordId = $"{technicianUserId}:{localRouteDate:yyyy-MM-dd}",
                    Description = $"Teknisyen #{technicianUserId} için {localRouteDate:dd.MM.yyyy} tarihli rota kaydedildi ({stops.Count} durak).",
                    Timestamp = nowUtc
                });

                await ctx.SaveChangesAsync(ct);

                _notifier?.NotifyChanged("Routes", technicianUserId);
                _notifier?.NotifyChanged("ServiceJobs", null);

                return Result.Success(stops.Count);
            }
            catch (Exception ex)
            {
                return Result.Failure<int>($"Rota kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: ct);
    }

    public async Task<Result<bool>> ToggleStopLockAsync(
        int routePointId,
        int? serviceJobId,
        bool isLocked,
        string actorName,
        CancellationToken ct = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var changed = false;

        if (routePointId > 0)
        {
            var pt = await ctx.RoutePoints.FirstOrDefaultAsync(r => r.Id == routePointId, ct);
            if (pt is not null)
            {
                pt.IsLocked = isLocked;
                changed = true;
            }
        }

        if (serviceJobId is > 0)
        {
            var job = await ctx.ServiceJobs.FirstOrDefaultAsync(j => j.Id == serviceJobId.Value && !j.IsDeleted, ct);
            if (job is not null)
            {
                job.IsRouteLocked = isLocked;
                changed = true;
            }
        }

        if (!changed)
            return Result.Failure<bool>("Kilit durumu güncellenecek durak bulunamadı.");

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName,
            ActionType = "RouteLock",
            Action = isLocked ? "Durak Kilitlendi" : "Durak Kilidi Açıldı",
            EntityName = "RoutePoint",
            RecordId = routePointId > 0 ? routePointId.ToString() : serviceJobId?.ToString(),
            Description = isLocked ? "Rota durağı sabitlendi." : "Rota durağı kilidi kaldırıldı.",
            Timestamp = DateTime.UtcNow
        });

        await ctx.SaveChangesAsync(ct);
        _notifier?.NotifyChanged("Routes", null);
        return Result.Success(isLocked);
    }

    public async Task<Result<MultiTechDispatchResultDto>> AutoDispatchMultiTechAsync(
        DateTime localRouteDate,
        double? officeLatitude = null,
        double? officeLongitude = null,
        string actorName = "Sistem",
        CancellationToken ct = default)
    {
        var startLat = officeLatitude.HasValue && GeoDistanceCalculator.IsValidCoordinate(officeLatitude.Value, officeLongitude ?? 0)
            ? officeLatitude.Value : GeoDistanceCalculator.DefaultOfficeLatitude;
        var startLng = officeLongitude.HasValue && GeoDistanceCalculator.IsValidCoordinate(startLat, officeLongitude.Value)
            ? officeLongitude.Value : GeoDistanceCalculator.DefaultOfficeLongitude;

        var (utcStart, utcEnd) = GetTurkeyDayUtcBounds(localRouteDate);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var technicians = await ctx.Users.AsNoTracking()
            .Where(u => u.IsTechnician && u.IsActive && !u.IsDeleted)
            .OrderByDescending(u => u.IsOnDuty)
            .ThenBy(u => u.Ad)
            .ToListAsync(ct);

        if (technicians.Count == 0)
            return Result.Failure<MultiTechDispatchResultDto>("Aktif teknisyen bulunamadı.");

        var jobs = await ctx.ServiceJobs.AsNoTracking()
            .Include(j => j.Customer)
            .Where(j => !j.IsDeleted
                        && j.ScheduledDate.HasValue
                        && j.ScheduledDate.Value >= utcStart
                        && j.ScheduledDate.Value < utcEnd
                        && j.Status != JobStatus.Completed
                        && j.Status != JobStatus.Cancelled
                        && j.Status != JobStatus.Delivered)
            .OrderByDescending(j => j.Priority == JobPriority.Critical)
            .ThenByDescending(j => j.Priority == JobPriority.Urgent)
            .ThenBy(j => j.ScheduledDate)
            .ToListAsync(ct);

        var buckets = technicians.ToDictionary(t => t.Id, _ => new List<RouteStopInputDto>());
        var loads = technicians.ToDictionary(t => t.Id, _ => 0);
        var districts = technicians.ToDictionary(t => t.Id, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var warnings = new List<string>();

        // 1. Önce kilitli/önceden atanmış işleri yerleştir
        var freeJobs = new List<ServiceJob>();
        foreach (var job in jobs)
        {
            var input = MapJobToStopInput(job, buckets.Values.Count + 1);
            if (job.IsRouteLocked && job.AssignedUserId.HasValue && buckets.ContainsKey(job.AssignedUserId.Value))
            {
                var techId = job.AssignedUserId.Value;
                buckets[techId].Add(input);
                loads[techId] += input.EstimatedDurationMinutes ?? GetDefaultServiceDurationMinutes(input.WorkOrderType);
                if (!string.IsNullOrWhiteSpace(job.Customer?.District))
                    districts[techId].Add(job.Customer.District.Trim());
            }
            else
            {
                freeJobs.Add(job);
            }
        }

        // 2. Kalan işleri bölge/yakınlık, uzmanlık ve vardiya yüküne göre dağıt
        foreach (var job in freeJobs)
        {
            var input = MapJobToStopInput(job, 0);
            var district = job.Customer?.District?.Trim() ?? string.Empty;
            var duration = input.EstimatedDurationMinutes ?? GetDefaultServiceDurationMinutes(input.WorkOrderType);

            var chosen = technicians
                .OrderBy(t =>
                {
                    var score = loads[t.Id];
                    var cap = t.ShiftMinutesCap > 0 ? t.ShiftMinutesCap : 480;
                    if (loads[t.Id] + duration > cap) score += 1000;

                    // Aynı mahalle/ilçe kümeleme bonusu
                    if (!string.IsNullOrEmpty(district) && districts[t.Id].Contains(district))
                        score -= 120;

                    // Uzmanlık eşleşme bonusu
                    if (!string.IsNullOrWhiteSpace(t.ExpertiseAreas)
                        && t.ExpertiseAreas.Contains(job.JobCategory.ToString(), StringComparison.OrdinalIgnoreCase))
                        score -= 60;

                    // Koordinat yakınlık bonusu
                    if (GeoDistanceCalculator.IsValidCoordinate(input.Latitude, input.Longitude) && buckets[t.Id].Count > 0)
                    {
                        var minKm = buckets[t.Id]
                            .Where(b => GeoDistanceCalculator.IsValidCoordinate(b.Latitude, b.Longitude))
                            .Select(b => GeoDistanceCalculator.HaversineKm(input.Latitude, input.Longitude, b.Latitude, b.Longitude))
                            .DefaultIfEmpty(50)
                            .Min();
                        score += (int)(minKm * 8);
                    }

                    return score;
                })
                .First();

            buckets[chosen.Id].Add(input);
            loads[chosen.Id] += duration;
            if (!string.IsNullOrEmpty(district))
                districts[chosen.Id].Add(district);
        }

        var summaries = new List<MultiTechTechnicianSummaryDto>();
        foreach (var tech in technicians)
        {
            var cap = tech.ShiftMinutesCap > 0 ? tech.ShiftMinutesCap : 480;
            var opt = (await OptimizeRouteAsync(buckets[tech.Id], startLat, startLng, cap, localRouteDate, ct)).Value!;
            if (opt.IsOverShiftCap)
                warnings.Add($"{tech.FullName}: Vardiya limiti {opt.OverflowMinutes} dk aşıldı ({opt.TotalTravelMinutes + opt.TotalServiceMinutes}/{cap} dk).");

            summaries.Add(new MultiTechTechnicianSummaryDto(
                tech.Id,
                tech.FullName,
                tech.Phone,
                tech.VehiclePlate,
                tech.VehicleWarehouseId,
                opt.Stops.Count,
                opt.TotalRoadKm,
                opt.TotalTravelMinutes + opt.TotalServiceMinutes,
                cap,
                opt.IsOverShiftCap,
                opt.Stops));
        }

        return Result.Success(new MultiTechDispatchResultDto(localRouteDate.Date, summaries, 0, warnings));
    }

    public async Task<Result<IReadOnlyList<NearestTechnicianSuggestionDto>>> SuggestNearestTechnicianAsync(
        double latitude,
        double longitude,
        DateTime localRouteDate,
        int top = 5,
        CancellationToken ct = default)
    {
        if (!GeoDistanceCalculator.IsValidCoordinate(latitude, longitude))
            return Result.Failure<IReadOnlyList<NearestTechnicianSuggestionDto>>("Geçerli hedef koordinat gereklidir.");

        var (utcStart, utcEnd) = GetTurkeyDayUtcBounds(localRouteDate);
        var gpsCutoff = DateTime.UtcNow.AddMinutes(-30);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var technicians = await ctx.Users.AsNoTracking()
            .Where(u => u.IsTechnician && u.IsActive && !u.IsDeleted)
            .ToListAsync(ct);

        var recentGps = await ctx.TechnicianLocations.AsNoTracking()
            .Where(l => l.UserId.HasValue && l.Timestamp >= gpsCutoff)
            .OrderByDescending(l => l.Timestamp)
            .ToListAsync(ct);

        var todayPoints = await ctx.RoutePoints.AsNoTracking()
            .Where(r => r.UserId.HasValue && !r.IsVisited && r.Date >= utcStart && r.Date < utcEnd)
            .ToListAsync(ct);

        var suggestions = new List<NearestTechnicianSuggestionDto>();
        foreach (var tech in technicians)
        {
            double refLat = GeoDistanceCalculator.DefaultOfficeLatitude;
            double refLng = GeoDistanceCalculator.DefaultOfficeLongitude;
            var source = "Merkez";

            var gps = recentGps.FirstOrDefault(g => g.UserId == tech.Id);
            var activePts = todayPoints.Where(p => p.UserId == tech.Id).ToList();

            if (gps is not null && GeoDistanceCalculator.IsValidCoordinate(gps.Latitude, gps.Longitude))
            {
                refLat = gps.Latitude;
                refLng = gps.Longitude;
                source = "Canlı GPS (≤30 dk)";
            }
            else if (activePts.Any(p => GeoDistanceCalculator.IsValidCoordinate(p.Latitude, p.Longitude)))
            {
                var closest = activePts
                    .Where(p => GeoDistanceCalculator.IsValidCoordinate(p.Latitude, p.Longitude))
                    .OrderBy(p => GeoDistanceCalculator.HaversineKm(latitude, longitude, p.Latitude, p.Longitude))
                    .First();
                refLat = closest.Latitude;
                refLng = closest.Longitude;
                source = $"Aktif Durak #{closest.OrderIndex}";
            }

            var straightKm = GeoDistanceCalculator.HaversineKm(latitude, longitude, refLat, refLng);
            var roadKm = GeoDistanceCalculator.EstimateRoadKm(straightKm);
            var travelMins = GeoDistanceCalculator.EstimateTravelMinutes(roadKm);
            var loadMins = activePts.Sum(p => p.EstimatedTravelMinutes + 45);
            var cap = tech.ShiftMinutesCap > 0 ? tech.ShiftMinutesCap : 480;

            suggestions.Add(new NearestTechnicianSuggestionDto(
                tech.Id,
                tech.FullName,
                tech.Phone,
                roadKm,
                travelMins,
                loadMins,
                Math.Max(0, cap - loadMins),
                source));
        }

        var ranked = suggestions
            .OrderBy(s => s.DistanceKm)
            .ThenByDescending(s => s.FreeShiftMinutes)
            .Take(Math.Max(1, top))
            .ToList();

        return Result.Success<IReadOnlyList<NearestTechnicianSuggestionDto>>(ranked);
    }

    private List<RouteStopInputDto> BuildNearestNeighborTour(List<RouteStopInputDto> group, double startLat, double startLng)
    {
        var remaining = new List<RouteStopInputDto>(group);
        var tour = new List<RouteStopInputDto>(group.Count);
        double curLat = startLat, curLng = startLng;

        while (remaining.Count > 0)
        {
            var next = remaining
                .OrderBy(s => GeoDistanceCalculator.IsValidCoordinate(s.Latitude, s.Longitude)
                    ? GeoDistanceCalculator.HaversineKm(curLat, curLng, s.Latitude, s.Longitude)
                    : 9999.0)
                .ThenByDescending(s => s.Priority)
                .First();

            tour.Add(next);
            remaining.Remove(next);

            if (GeoDistanceCalculator.IsValidCoordinate(next.Latitude, next.Longitude))
            {
                curLat = next.Latitude;
                curLng = next.Longitude;
            }
        }

        return tour;
    }

    private static List<RouteStopInputDto> ApplyTwoOpt(List<RouteStopInputDto> tour, double startLat, double startLng)
    {
        if (tour.Count < 4) return tour;

        var best = new List<RouteStopInputDto>(tour);
        var bestDist = CalculateTourDistance(best, startLat, startLng);
        var improved = true;

        for (var iter = 0; iter < 50 && improved; iter++)
        {
            improved = false;
            for (var i = 0; i < best.Count - 1; i++)
            {
                for (var k = i + 1; k < best.Count; k++)
                {
                    var candidate = new List<RouteStopInputDto>(best);
                    candidate.Reverse(i, k - i + 1);
                    var candDist = CalculateTourDistance(candidate, startLat, startLng);
                    if (candDist + 0.05 < bestDist)
                    {
                        best = candidate;
                        bestDist = candDist;
                        improved = true;
                    }
                }
            }
        }

        return best;
    }

    private static double CalculateTourDistance(IReadOnlyList<RouteStopInputDto> tour, double startLat, double startLng)
    {
        double total = 0, curLat = startLat, curLng = startLng;
        foreach (var stop in tour)
        {
            if (!GeoDistanceCalculator.IsValidCoordinate(stop.Latitude, stop.Longitude))
                continue;
            total += GeoDistanceCalculator.HaversineKm(curLat, curLng, stop.Latitude, stop.Longitude);
            curLat = stop.Latitude;
            curLng = stop.Longitude;
        }
        return total;
    }

    private RouteOptimizationResultDto ComputeMetricsAndEtas(
        IReadOnlyList<RouteStopInputDto> ordered,
        double startLat,
        double startLng,
        int shiftMinutesCap,
        DateTime localRouteDate)
    {
        var result = new List<RouteStopOptimizedDto>(ordered.Count);
        double curLat = startLat, curLng = startLng, totalKm = 0;
        int totalTravelMin = 0, totalServiceMin = 0;

        // Türkiye 09:00 yerel başlangıç -> UTC
        var cursorUtc = DateTime.SpecifyKind(localRouteDate.Date.AddHours(ShiftStartHourLocal) - TurkeyOffset, DateTimeKind.Utc);
        var order = 1;

        foreach (var s in ordered)
        {
            double roadKm = 0;
            int travelMin = 0;
            if (GeoDistanceCalculator.IsValidCoordinate(s.Latitude, s.Longitude))
            {
                roadKm = GeoDistanceCalculator.EstimateRoadKm(GeoDistanceCalculator.HaversineKm(curLat, curLng, s.Latitude, s.Longitude));
                travelMin = GeoDistanceCalculator.EstimateTravelMinutes(roadKm);
                curLat = s.Latitude;
                curLng = s.Longitude;
            }

            var serviceMin = s.EstimatedDurationMinutes is > 0
                ? s.EstimatedDurationMinutes.Value
                : GetDefaultServiceDurationMinutes(s.WorkOrderType);

            cursorUtc = cursorUtc.AddMinutes(travelMin);
            var etaUtc = cursorUtc;
            cursorUtc = cursorUtc.AddMinutes(serviceMin);

            totalKm += roadKm;
            totalTravelMin += travelMin;
            totalServiceMin += serviceMin;

            result.Add(new RouteStopOptimizedDto(
                s.Id,
                s.ServiceJobId,
                s.CustomerId,
                s.Latitude,
                s.Longitude,
                s.Address,
                s.Title,
                s.CustomerName,
                s.CustomerPhone,
                s.Description,
                s.Priority,
                s.WorkOrderType,
                s.ScheduledDate,
                order++,
                s.IsVisited,
                s.IsLocked,
                roadKm,
                travelMin,
                serviceMin,
                etaUtc,
                s.ActualArrivalUtc));
        }

        var totalShift = totalTravelMin + totalServiceMin;
        var overflow = Math.Max(0, totalShift - shiftMinutesCap);
        return new RouteOptimizationResultDto(
            result,
            Math.Round(totalKm, 1),
            totalTravelMin,
            totalServiceMin,
            shiftMinutesCap,
            overflow > 0,
            overflow);
    }

    private RouteStopInputDto MapJobToStopInput(ServiceJob job, int orderIndex)
    {
        var lat = job.Latitude ?? job.Customer?.Latitude ?? 0;
        var lng = job.Longitude ?? job.Customer?.Longitude ?? 0;
        var addr = $"{job.Customer?.Street}, {job.Customer?.District}/{job.Customer?.City}".Trim(' ', ',', '/');

        return new RouteStopInputDto(
            0,
            job.Id,
            job.CustomerId,
            lat,
            lng,
            addr,
            job.Title,
            job.Customer?.FullName ?? $"Müşteri #{job.CustomerId}",
            job.Customer?.PhoneNumber ?? string.Empty,
            job.Description ?? string.Empty,
            job.Priority,
            job.WorkOrderType,
            job.ScheduledDate,
            job.EstimatedDuration ?? GetDefaultServiceDurationMinutes(job.WorkOrderType),
            orderIndex,
            false,
            job.IsRouteLocked);
    }

    private static (DateTime UtcStart, DateTime UtcEnd) GetTurkeyDayUtcBounds(DateTime localDate)
    {
        var startUtc = DateTime.SpecifyKind(localDate.Date - TurkeyOffset, DateTimeKind.Utc);
        return (startUtc, startUtc.AddDays(1));
    }
}
