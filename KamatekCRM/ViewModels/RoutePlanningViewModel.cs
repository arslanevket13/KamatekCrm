using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Services.Messaging;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Diagnostics;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Profesyonel Rota Planlama ViewModel (RP1A: Async IDbContextFactory + Akıllı Optimizasyon + Konum + WhatsApp)
    /// </summary>
    // @anchor: rp1a-route-planning-vm-async
    public partial class RoutePlanningViewModel : ViewModelBase
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly ISmartRouteDispatchService? _dispatchService;
        private readonly ILocationResolverService? _locationResolver;
        private readonly IRouteBriefingBuilder? _briefingBuilder;
        private readonly IToastService? _toastService;
        private CancellationTokenSource? _loadCts;

        #region Constructor

        public RoutePlanningViewModel(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IToastService? toastService = null,
            ISmartRouteDispatchService? dispatchService = null,
            ILocationResolverService? locationResolver = null,
            IRouteBriefingBuilder? briefingBuilder = null)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _toastService = toastService;
            _dispatchService = dispatchService;
            _locationResolver = locationResolver;
            _briefingBuilder = briefingBuilder;

            _mapHtmlContent = string.Empty;
            Technicians = new ObservableCollection<User>();
            AvailableJobs = new ObservableCollection<RouteJobItem>();
            RoutePoints = new ObservableCollection<RoutePointItem>();

            _ = LoadTechniciansAsync();
        }

        #endregion

        #region Properties

        private string _mapHtmlContent;
        public string MapHtmlContent
        {
            get => _mapHtmlContent;
            set => SetProperty(ref _mapHtmlContent, value);
        }

        private DateTime _selectedDate = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
        public DateTime SelectedDate
        {
            get => _selectedDate;
            set
            {
                if (SetProperty(ref _selectedDate, value))
                    _ = RefreshAsync();
            }
        }

        private User? _selectedTechnician;
        public User? SelectedTechnician
        {
            get => _selectedTechnician;
            set
            {
                if (SetProperty(ref _selectedTechnician, value))
                {
                    OnPropertyChanged(nameof(IsTechnicianSelected));
                    if (value?.VehicleWarehouseId is > 0 && PickListVehicleWarehouses.Count > 0)
                    {
                        SelectedVehicleWarehouse = PickListVehicleWarehouses.FirstOrDefault(w => w.Id == value.VehicleWarehouseId.Value)
                            ?? SelectedVehicleWarehouse;
                    }
                    _ = RefreshAsync();
                }
            }
        }

        public bool IsTechnicianSelected => SelectedTechnician != null;

        public ObservableCollection<User> Technicians { get; }
        public ObservableCollection<RouteJobItem> AvailableJobs { get; }
        public ObservableCollection<RoutePointItem> RoutePoints { get; }

        public int TotalPoints => RoutePoints.Count;
        public int CompletedPoints => RoutePoints.Count(r => r.IsVisited);
        public string TotalDistanceDisplay => $"{TotalDistance:N1} km";
        public string EstimatedDurationDisplay => $"~{EstimatedDurationMinutes} dk";

        private double _totalDistance;
        public double TotalDistance
        {
            get => _totalDistance;
            private set => SetProperty(ref _totalDistance, value);
        }

        private int _estimatedDurationMinutes;
        public int EstimatedDurationMinutes
        {
            get => _estimatedDurationMinutes;
            private set => SetProperty(ref _estimatedDurationMinutes, value);
        }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set => SetProperty(ref _isBusy, value);
        }

        #endregion

        #region Data Loading

        private async Task LoadTechniciansAsync()
        {
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var techs = await ctx.Users.AsNoTracking()
                    .Where(u => u.IsTechnician && u.IsActive && !u.IsDeleted)
                    .OrderBy(u => u.Ad)
                    .ToListAsync();

                Technicians.Clear();
                foreach (var t in techs)
                    Technicians.Add(t);

                if (Technicians.Count > 0)
                    SelectedTechnician = Technicians[0];
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Teknisyen listesi yüklenemedi");
                LiveDiagnosticsHub.Instance.RecordBreadcrumb("RoutePlanning", $"Teknisyen yükleme hatası: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task RefreshAsync()
        {
            if (SelectedTechnician == null) return;

            _loadCts?.Cancel();
            _loadCts?.Dispose();
            _loadCts = new CancellationTokenSource();
            var ct = _loadCts.Token;

            try
            {
                IsBusy = true;
                await LoadExistingRouteAsync(ct);
                await LoadAvailableJobsAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Yeni yenileme isteği geldi
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadAvailableJobsAsync(CancellationToken ct = default)
        {
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                var targetDate = SelectedDate.Date;

                var jobs = await ctx.ServiceJobs.AsNoTracking()
                    .Include(j => j.Customer)
                    .Where(j => !j.IsDeleted
                        && j.ScheduledDate.HasValue
                        && j.ScheduledDate.Value.Date == targetDate
                        && j.Status != JobStatus.Completed
                        && j.Status != JobStatus.Cancelled)
                    .OrderBy(j => j.Priority)
                    .ThenBy(j => j.ScheduledDate)
                    .ToListAsync(ct);

                AvailableJobs.Clear();

                var routeJobIds = RoutePoints
                    .Where(r => r.ServiceJobId.HasValue)
                    .Select(r => r.ServiceJobId!.Value)
                    .ToHashSet();

                foreach (var job in jobs)
                {
                    if (routeJobIds.Contains(job.Id)) continue;

                    double lat = job.Latitude ?? job.Customer?.Latitude ?? 0;
                    double lng = job.Longitude ?? job.Customer?.Longitude ?? 0;

                    AvailableJobs.Add(new RouteJobItem
                    {
                        ServiceJobId = job.Id,
                        Title = job.Title,
                        CustomerName = job.Customer?.FullName ?? "Bilinmiyor",
                        CustomerPhone = job.Customer?.PhoneNumber ?? "",
                        Address = $"{job.Customer?.Street}, {job.Customer?.District}/{job.Customer?.City}".Trim(' ', ',', '/'),
                        Description = job.Description ?? "",
                        Priority = job.Priority,
                        JobCategory = job.JobCategory,
                        WorkOrderType = job.WorkOrderType,
                        EstimatedDurationMinutes = job.EstimatedDuration,
                        IsRouteLocked = job.IsRouteLocked,
                        ScheduledDate = job.ScheduledDate,
                        Latitude = lat,
                        Longitude = lng,
                        HasCoordinates = GeoDistanceCalculator.IsValidCoordinate(lat, lng),
                        PriorityDisplay = job.Priority switch
                        {
                            JobPriority.Critical => "🔴 KRİTİK",
                            JobPriority.Urgent => "🔴 ACİL",
                            JobPriority.High => "🟠 Yüksek",
                            JobPriority.Medium => "🟡 Orta",
                            JobPriority.Normal => "🟢 Normal",
                            JobPriority.Low => "⚪ Düşük",
                            _ => "⚪ Normal"
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Planlanmış işler yüklenemedi");
            }
        }

        private async Task LoadExistingRouteAsync(CancellationToken ct = default)
        {
            if (SelectedTechnician == null) return;

            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                var techId = SelectedTechnician.Id;
                var targetDate = SelectedDate.Date;

                var points = await ctx.RoutePoints.AsNoTracking()
                    .Include(r => r.ServiceJob)
                        .ThenInclude(j => j!.Customer)
                    .Where(r => r.UserId == techId && r.Date.Date == targetDate)
                    .OrderBy(r => r.OrderIndex)
                    .ToListAsync(ct);

                RoutePoints.Clear();
                int order = 1;
                foreach (var pt in points)
                {
                    RoutePoints.Add(new RoutePointItem
                    {
                        Id = pt.Id,
                        OrderIndex = order++,
                        ServiceJobId = pt.ServiceJobId,
                        CustomerId = pt.CustomerId,
                        Latitude = pt.Latitude,
                        Longitude = pt.Longitude,
                        Address = pt.Address,
                        IsVisited = pt.IsVisited,
                        IsLocked = pt.IsLocked || (pt.ServiceJob?.IsRouteLocked ?? false),
                        EstimatedTravelKm = pt.EstimatedTravelKm,
                        EstimatedTravelMinutes = pt.EstimatedTravelMinutes,
                        EstimatedArrival = pt.EstimatedArrival,
                        ActualArrival = pt.ActualArrival,
                        Title = pt.ServiceJob?.Title ?? pt.Address,
                        CustomerName = pt.ServiceJob?.Customer?.FullName ?? "",
                        CustomerPhone = pt.ServiceJob?.Customer?.PhoneNumber ?? "",
                        Description = pt.ServiceJob?.Description ?? "",
                        Priority = pt.ServiceJob?.Priority ?? JobPriority.Normal,
                        WorkOrderType = pt.ServiceJob?.WorkOrderType ?? WorkOrderType.Repair,
                        EstimatedDurationMinutes = pt.ServiceJob?.EstimatedDuration,
                        ScheduledDate = pt.ServiceJob?.ScheduledDate
                    });
                }

                RecalculateStats();
                GenerateMapHtml();
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Mevcut rota yüklenemedi");
            }
        }

        #endregion

        #region Route Operations

        [RelayCommand]
        private void AddToRoute(RouteJobItem? job)
        {
            if (job == null) return;

            var newPoint = new RoutePointItem
            {
                OrderIndex = RoutePoints.Count + 1,
                ServiceJobId = job.ServiceJobId,
                Title = job.Title,
                CustomerName = job.CustomerName,
                CustomerPhone = job.CustomerPhone,
                Address = job.Address,
                Description = job.Description,
                Priority = job.Priority,
                WorkOrderType = job.WorkOrderType,
                EstimatedDurationMinutes = job.EstimatedDurationMinutes,
                IsLocked = job.IsRouteLocked,
                ScheduledDate = job.ScheduledDate,
                Latitude = job.Latitude,
                Longitude = job.Longitude
            };

            RoutePoints.Add(newPoint);
            AvailableJobs.Remove(job);

            RecalculateStats();
            GenerateMapHtml();
        }

        [RelayCommand]
        private void RemoveFromRoute(RoutePointItem? point)
        {
            if (point == null) return;

            RoutePoints.Remove(point);
            ReindexRoutePoints();
            RecalculateStats();
            GenerateMapHtml();
            _ = LoadAvailableJobsAsync();
        }

        private bool CanMoveUp(RoutePointItem? point) => point != null && RoutePoints.IndexOf(point) > 0;
        private bool CanMoveDown(RoutePointItem? point) => point != null && RoutePoints.IndexOf(point) < RoutePoints.Count - 1;

        [RelayCommand(CanExecute = nameof(CanMoveUp))]
        private void MoveUp(RoutePointItem? point)
        {
            if (point == null) return;
            int idx = RoutePoints.IndexOf(point);
            if (idx <= 0) return;
            RoutePoints.Move(idx, idx - 1);
            ReindexRoutePoints();
            RecalculateStats();
            GenerateMapHtml();
        }

        [RelayCommand(CanExecute = nameof(CanMoveDown))]
        private void MoveDown(RoutePointItem? point)
        {
            if (point == null) return;
            int idx = RoutePoints.IndexOf(point);
            if (idx >= RoutePoints.Count - 1) return;
            RoutePoints.Move(idx, idx + 1);
            ReindexRoutePoints();
            RecalculateStats();
            GenerateMapHtml();
        }

        [RelayCommand]
        private async Task OptimizeRouteAsync()
        {
            if (IsBusy || RoutePoints.Count < 2) return;

            var brand = AppSettings.GetBrandProfile();
            var officeLat = brand.OfficeLatitude ?? GeoDistanceCalculator.DefaultOfficeLatitude;
            var officeLng = brand.OfficeLongitude ?? GeoDistanceCalculator.DefaultOfficeLongitude;

            if (_dispatchService is not null)
            {
                try
                {
                    IsBusy = true;
                    var inputs = RoutePoints.Select(p => new RouteStopInputDto(
                        p.Id,
                        p.ServiceJobId,
                        p.CustomerId,
                        p.Latitude,
                        p.Longitude,
                        p.Address,
                        p.Title,
                        p.CustomerName,
                        p.CustomerPhone,
                        p.Description,
                        p.Priority,
                        p.WorkOrderType,
                        p.ScheduledDate,
                        p.EstimatedDurationMinutes,
                        p.OrderIndex,
                        p.IsVisited,
                        p.IsLocked,
                        p.ActualArrival)).ToList();

                    var cap = SelectedTechnician?.ShiftMinutesCap > 0 ? SelectedTechnician.ShiftMinutesCap : 480;
                    var res = await _dispatchService.OptimizeRouteAsync(inputs, officeLat, officeLng, cap, SelectedDate);
                    if (res.IsSuccess && res.Value is not null)
                    {
                        RoutePoints.Clear();
                        foreach (var s in res.Value.Stops)
                        {
                            RoutePoints.Add(new RoutePointItem
                            {
                                Id = s.Id,
                                ServiceJobId = s.ServiceJobId,
                                CustomerId = s.CustomerId,
                                Latitude = s.Latitude,
                                Longitude = s.Longitude,
                                Address = s.Address,
                                Title = s.Title,
                                CustomerName = s.CustomerName,
                                CustomerPhone = s.CustomerPhone,
                                Description = s.Description,
                                Priority = s.Priority,
                                WorkOrderType = s.WorkOrderType,
                                EstimatedDurationMinutes = s.ServiceDurationMinutes,
                                ScheduledDate = s.ScheduledDate,
                                OrderIndex = s.OrderIndex,
                                IsVisited = s.IsVisited,
                                IsLocked = s.IsLocked,
                                EstimatedTravelKm = s.EstimatedTravelKm,
                                EstimatedTravelMinutes = s.EstimatedTravelMinutes,
                                EstimatedArrival = s.EstimatedArrivalUtc,
                                ActualArrival = s.ActualArrivalUtc
                            });
                        }

                        TotalDistance = res.Value.TotalRoadKm;
                        EstimatedDurationMinutes = res.Value.TotalTravelMinutes + res.Value.TotalServiceMinutes;
                        NotifyStatsChanged();
                        GenerateMapHtml();

                        if (res.Value.IsOverShiftCap)
                            _toastService?.ShowWarning($"Vardiya limiti {res.Value.OverflowMinutes} dk aşıldı!");
                        else
                            _toastService?.ShowSuccess($"Rota optimize edildi: {TotalDistanceDisplay}, {EstimatedDurationDisplay}");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Rota optimize edilirken hata oluştu");
                    _toastService?.ShowError($"Optimizasyon hatası: {ex.Message}");
                }
                finally
                {
                    IsBusy = false;
                }
                return;
            }

            // Servis enjekte edilmemişse deterministik yerel sıralama
            var visited = RoutePoints.Where(p => p.IsVisited || p.IsLocked).OrderBy(p => p.OrderIndex).ToList();
            var unvisited = RoutePoints.Where(p => !p.IsVisited && !p.IsLocked).ToList();
            if (unvisited.Count == 0) return;

            var ordered = new List<RoutePointItem>(visited);
            double curLat = visited.LastOrDefault()?.Latitude ?? officeLat;
            double curLng = visited.LastOrDefault()?.Longitude ?? officeLng;
            var remaining = new List<RoutePointItem>(unvisited);

            while (remaining.Count > 0)
            {
                var next = remaining
                    .OrderByDescending(p => p.Priority is JobPriority.Critical or JobPriority.Urgent)
                    .ThenBy(p => GeoDistanceCalculator.HaversineKm(curLat, curLng, p.Latitude, p.Longitude))
                    .First();
                ordered.Add(next);
                remaining.Remove(next);
                if (next.HasValidCoordinates)
                {
                    curLat = next.Latitude;
                    curLng = next.Longitude;
                }
            }

            RoutePoints.Clear();
            int order = 1;
            foreach (var pt in ordered)
            {
                pt.OrderIndex = order++;
                RoutePoints.Add(pt);
            }

            RecalculateStats();
            GenerateMapHtml();
        }

        [RelayCommand]
        private void ClearRoute()
        {
            RoutePoints.Clear();
            RecalculateStats();
            GenerateMapHtml();
            _ = LoadAvailableJobsAsync();
        }

        [RelayCommand]
        private void MarkVisited(RoutePointItem? point)
        {
            if (point == null) return;
            point.IsVisited = !point.IsVisited;
            point.ActualArrival = point.IsVisited ? DateTime.UtcNow : null;
            NotifyStatsChanged();
            GenerateMapHtml();
        }

        [RelayCommand]
        private async Task SaveRouteAsync()
        {
            if (IsBusy || SelectedTechnician == null) return;

            try
            {
                IsBusy = true;

                if (_dispatchService is not null)
                {
                    var dtos = RoutePoints.Select(p => new RouteStopOptimizedDto(
                        p.Id,
                        p.ServiceJobId,
                        p.CustomerId,
                        p.Latitude,
                        p.Longitude,
                        p.Address,
                        p.Title,
                        p.CustomerName,
                        p.CustomerPhone,
                        p.Description,
                        p.Priority,
                        p.WorkOrderType,
                        p.ScheduledDate,
                        p.OrderIndex,
                        p.IsVisited,
                        p.IsLocked,
                        p.EstimatedTravelKm,
                        p.EstimatedTravelMinutes,
                        p.EstimatedDurationMinutes ?? _dispatchService.GetDefaultServiceDurationMinutes(p.WorkOrderType),
                        p.EstimatedArrival,
                        p.ActualArrival)).ToList();

                    var res = await _dispatchService.SaveRouteAsync(
                        SelectedTechnician.Id,
                        SelectedDate,
                        dtos,
                        Environment.UserName);

                    if (res.IsSuccess)
                    {
                        _toastService?.ShowSuccess($"Rota kaydedildi: {SelectedTechnician.FullName} ({SelectedDate:dd.MM.yyyy}) — {RoutePoints.Count} nokta, {TotalDistanceDisplay}");
                        await LoadExistingRouteAsync();
                        await LoadAvailableJobsAsync();
                    }
                    else
                    {
                        _toastService?.ShowError(res.Error ?? "Rota kaydedilemedi.");
                    }
                    return;
                }

                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var techId = SelectedTechnician.Id;
                var targetDate = SelectedDate.Date;
                var existing = await ctx.RoutePoints
                    .Where(r => r.UserId == techId && r.Date.Date == targetDate)
                    .ToListAsync();
                ctx.RoutePoints.RemoveRange(existing);

                foreach (var pt in RoutePoints)
                {
                    ctx.RoutePoints.Add(new RoutePoint
                    {
                        UserId = techId,
                        ServiceJobId = pt.ServiceJobId,
                        CustomerId = pt.CustomerId,
                        Latitude = pt.Latitude,
                        Longitude = pt.Longitude,
                        Address = pt.Address,
                        OrderIndex = pt.OrderIndex,
                        EstimatedArrival = pt.EstimatedArrival,
                        ActualArrival = pt.ActualArrival,
                        IsVisited = pt.IsVisited,
                        IsLocked = pt.IsLocked,
                        EstimatedTravelKm = pt.EstimatedTravelKm,
                        EstimatedTravelMinutes = pt.EstimatedTravelMinutes,
                        Date = DateTime.SpecifyKind(targetDate, DateTimeKind.Utc)
                    });
                }

                await ctx.SaveChangesAsync();
                _toastService?.ShowSuccess($"Rota kaydedildi: {SelectedTechnician.FullName} ({SelectedDate:dd.MM.yyyy}) — {RoutePoints.Count} nokta, {TotalDistanceDisplay}");
                await LoadExistingRouteAsync();
                await LoadAvailableJobsAsync();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Rota kaydedilemedi");
                _toastService?.ShowError($"Rota kaydedilemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        public int UnmappedPointsCount => RoutePoints.Count(p => !p.HasValidCoordinates);
        public bool HasUnmappedPoints => UnmappedPointsCount > 0;
        public string UnmappedPointsWarning => HasUnmappedPoints
            ? $"{UnmappedPointsCount} durak için koordinat eksik (Google Maps arama yedeği kullanılır)."
            : string.Empty;

        private void ReindexRoutePoints()
        {
            int order = 1;
            foreach (var pt in RoutePoints)
                pt.OrderIndex = order++;
        }

        private void RecalculateStats()
        {
            var validPoints = RoutePoints.Where(p => p.HasValidCoordinates).ToList();
            double dist = 0;
            for (int i = 1; i < validPoints.Count; i++)
            {
                dist += GeoDistanceCalculator.EstimateRoadKm(
                    GeoDistanceCalculator.HaversineKm(
                        validPoints[i - 1].Latitude, validPoints[i - 1].Longitude,
                        validPoints[i].Latitude, validPoints[i].Longitude));
            }
            TotalDistance = Math.Round(dist, 1);

            EstimatedDurationMinutes = RoutePoints.Count > 0
                ? GeoDistanceCalculator.EstimateTravelMinutes(dist) + (RoutePoints.Count * 15)
                : 0;

            NotifyStatsChanged();
        }

        private void NotifyStatsChanged()
        {
            OnPropertyChanged(nameof(TotalPoints));
            OnPropertyChanged(nameof(CompletedPoints));
            OnPropertyChanged(nameof(TotalDistanceDisplay));
            OnPropertyChanged(nameof(EstimatedDurationDisplay));
            OnPropertyChanged(nameof(UnmappedPointsCount));
            OnPropertyChanged(nameof(HasUnmappedPoints));
            OnPropertyChanged(nameof(UnmappedPointsWarning));
        }

        #endregion

        #region Map Generation

        private void GenerateMapHtml()
        {
            if (RoutePoints.Count == 0)
            {
                MapHtmlContent = GenerateEmptyMapHtml();
                return;
            }

            var brand = AppSettings.GetBrandProfile();
            var defaultLat = brand.OfficeLatitude ?? GeoDistanceCalculator.DefaultOfficeLatitude;
            var defaultLng = brand.OfficeLongitude ?? GeoDistanceCalculator.DefaultOfficeLongitude;

            var validPoints = RoutePoints.Where(p => p.HasValidCoordinates).ToList();
            int unmappedCount = RoutePoints.Count - validPoints.Count;

            var allStopsJs = string.Join(",\n", RoutePoints.Select((p, i) =>
                $"{{lat:{p.Latitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
                $"lng:{p.Longitude.ToString(System.Globalization.CultureInfo.InvariantCulture)}," +
                $"hasCoords:{(p.HasValidCoordinates ? "true" : "false")}," +
                $"title:{EscapeJs(p.Title)}," +
                $"customer:{EscapeJs(p.CustomerName)}," +
                $"address:{EscapeJs(p.Address)}," +
                $"desc:{EscapeJs(p.Description)}," +
                $"order:{(p.OrderIndex > 0 ? p.OrderIndex : i + 1)}," +
                $"visited:{(p.IsVisited ? "true" : "false")}}}"
            ));

            double avgLat = validPoints.Count > 0 ? validPoints.Average(p => p.Latitude) : defaultLat;
            double avgLng = validPoints.Count > 0 ? validPoints.Average(p => p.Longitude) : defaultLng;
            var centerLat = avgLat.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var centerLng = avgLng.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var warnHtml = unmappedCount > 0
                ? $"<div class='warn-banner'>{unmappedCount} durak için koordinat eksik</div>"
                : string.Empty;

            MapHtmlContent = $@"<!DOCTYPE html>
<html>
<head>
<meta charset='utf-8'/>
<meta name='viewport' content='width=device-width,initial-scale=1.0'>
<link rel='stylesheet' href='https://unpkg.com/leaflet@1.9.4/dist/leaflet.css'/>
<script src='https://unpkg.com/leaflet@1.9.4/dist/leaflet.js'></script>
<style>
body{{margin:0;padding:0;font-family:'Segoe UI',sans-serif;background:#f4f6f9;color:#1e293b;}}
#map{{position:absolute;top:0;bottom:0;width:100%;}}
.warn-banner{{position:absolute;top:12px;right:12px;z-index:1000;background:rgba(255,243,205,0.96);border:1px solid #f59e0b;color:#92400e;padding:8px 14px;border-radius:8px;font-size:12px;font-weight:600;box-shadow:0 2px 8px rgba(0,0,0,0.12);}}
.custom-marker{{background:none;border:none;}}
.marker-pin{{width:32px;height:32px;border-radius:50%;display:flex;align-items:center;justify-content:center;color:#fff;font-weight:700;font-size:14px;box-shadow:0 2px 8px rgba(0,0,0,0.3);border:2px solid #fff;}}
.marker-pending{{background:linear-gradient(135deg,#f44336,#e91e63);}}
.marker-visited{{background:linear-gradient(135deg,#4caf50,#2e7d32);}}
.popup-content{{min-width:200px;}}
</style>
</head>
<body>
<div id='map'></div>
{warnHtml}
<script>
var map = L.map('map').setView([{centerLat}, {centerLng}], 13);
L.tileLayer('https://{{s}}.tile.openstreetmap.org/{{z}}/{{x}}/{{y}}.png', {{ attribution: '© OpenStreetMap' }}).addTo(map);
var stops = [{allStopsJs}];
var latLngs = [];
stops.forEach(function(s) {{
  if (!s.hasCoords) return;
  latLngs.push([s.lat, s.lng]);
  var cls = s.visited ? 'marker-visited' : 'marker-pending';
  var icon = L.divIcon({{ className: 'custom-marker', html: '<div class=""marker-pin ' + cls + '"">' + s.order + '</div>', iconSize: [32, 32], iconAnchor: [16, 16] }});
  L.marker([s.lat, s.lng], {{ icon: icon }}).addTo(map).bindPopup('<div class=""popup-content""><b>' + s.order + '. ' + s.title + '</b><br/>' + s.customer + '<br/>' + s.address + '</div>');
}});
if (latLngs.length >= 2) {{
  L.polyline(latLngs, {{ color: '#2563eb', weight: 4, opacity: 0.85 }}).addTo(map);
  map.fitBounds(L.latLngBounds(latLngs).pad(0.2));
}} else if (latLngs.length === 1) {{
  map.setView(latLngs[0], 15);
}}
</script>
</body>
</html>";
        }

        private string GenerateEmptyMapHtml()
        {
            var brand = AppSettings.GetBrandProfile();
            var centerLat = (brand.OfficeLatitude ?? GeoDistanceCalculator.DefaultOfficeLatitude).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var centerLng = (brand.OfficeLongitude ?? GeoDistanceCalculator.DefaultOfficeLongitude).ToString(System.Globalization.CultureInfo.InvariantCulture);

            return $@"<!DOCTYPE html>
<html>
<head>
<meta charset='utf-8'/>
<link rel='stylesheet' href='https://unpkg.com/leaflet@1.9.4/dist/leaflet.css'/>
<script src='https://unpkg.com/leaflet@1.9.4/dist/leaflet.js'></script>
<style>body,html,#map{{margin:0;padding:0;width:100%;height:100%;}}</style>
</head>
<body>
<div id='map'></div>
<script>
var map = L.map('map').setView([{centerLat}, {centerLng}], 13);
L.tileLayer('https://{{s}}.tile.openstreetmap.org/{{z}}/{{x}}/{{y}}.png', {{ attribution: '© OpenStreetMap' }}).addTo(map);
</script>
</body>
</html>";
        }

        private static string EscapeJs(string? s)
            => System.Text.Json.JsonSerializer.Serialize(s ?? string.Empty);

        #endregion
    }

    #region Helper Classes

    public class RouteJobItem
    {
        public int ServiceJobId { get; set; }
        public string Title { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string CustomerPhone { get; set; } = "";
        public string Address { get; set; } = "";
        public string Description { get; set; } = "";
        public JobPriority Priority { get; set; }
        public JobCategory JobCategory { get; set; }
        public WorkOrderType WorkOrderType { get; set; } = WorkOrderType.Repair;
        public int? EstimatedDurationMinutes { get; set; }
        public bool IsRouteLocked { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public bool HasCoordinates { get; set; }
        public string PriorityDisplay { get; set; } = "";

        public string CategoryDisplay => JobCategory switch
        {
            JobCategory.CCTV => "Kamera",
            JobCategory.FireAlarm => "Yangın",
            JobCategory.BurglarAlarm => "Alarm",
            JobCategory.VideoIntercom => "Diafon",
            JobCategory.SatelliteSystem => "Uydu",
            JobCategory.AccessControl => "PDKS",
            JobCategory.SmartHome => "Akıllı Ev",
            JobCategory.FiberOptic => "Fiber",
            _ => JobCategory.ToString()
        };
    }

    public partial class RoutePointItem : ViewModelBase
    {
        public int Id { get; set; }
        public int? ServiceJobId { get; set; }
        public int? CustomerId { get; set; }
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public bool HasValidCoordinates => GeoDistanceCalculator.IsValidCoordinate(Latitude, Longitude);
        public string Address { get; set; } = "";
        public string Title { get; set; } = "";
        public string CustomerName { get; set; } = "";
        public string CustomerPhone { get; set; } = "";
        public string Description { get; set; } = "";
        public JobPriority Priority { get; set; } = JobPriority.Normal;
        public WorkOrderType WorkOrderType { get; set; } = WorkOrderType.Repair;
        public int? EstimatedDurationMinutes { get; set; }
        public double EstimatedTravelKm { get; set; }
        public int EstimatedTravelMinutes { get; set; }
        public DateTime? ScheduledDate { get; set; }
        public DateTime? EstimatedArrival { get; set; }
        public DateTime? ActualArrival { get; set; }

        private int _orderIndex;
        public int OrderIndex
        {
            get => _orderIndex;
            set => SetProperty(ref _orderIndex, value);
        }

        private bool _isLocked;
        public bool IsLocked
        {
            get => _isLocked;
            set => SetProperty(ref _isLocked, value);
        }

        private bool _isVisited;
        public bool IsVisited
        {
            get => _isVisited;
            set
            {
                if (SetProperty(ref _isVisited, value))
                {
                    OnPropertyChanged(nameof(StatusDisplay));
                    OnPropertyChanged(nameof(StatusColor));
                    OnPropertyChanged(nameof(StatusBgColor));
                }
            }
        }

        public string StatusDisplay => IsVisited ? "Ziyaret Edildi" : "Bekliyor";
        public System.Windows.Media.Brush StatusColor => KamatekCrm.Services.ThemeService.ResolveBrush(IsVisited ? "StatusSuccessFg" : "StatusWarningFg");
        public System.Windows.Media.Brush StatusBgColor => KamatekCrm.Services.ThemeService.ResolveBrush(IsVisited ? "StatusSuccessBg" : "StatusWarningBg");
    }

    #endregion
}
