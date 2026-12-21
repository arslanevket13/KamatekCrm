using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services.Messaging;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Helpers;
using Microsoft.EntityFrameworkCore;
using Serilog;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// RP1B: Akıllı Saha &amp; Rota Otopilotu kısmi ViewModel (0 ShowDialog).
    /// - Çoklu-teknisyen dağıtım panosu &amp; vardiya yükü
    /// - Kilitli/sabitlenmiş durak yönetimi
    /// - Link yapıştır / Nominatim konum çözümleme + Merkez (Stop 0) ayarı
    /// - "Kim En Yakın?" acil iş yönlendirme
    /// - Tek tık Teknisyen &amp; Ekip Grubu WhatsApp brifingi
    /// </summary>
    // @anchor: rp1b-route-planning-autopilot-vm
    public partial class RoutePlanningViewModel
    {
        public ObservableCollection<MultiTechDispatchCardItem> MultiTechSummaries { get; } = new();
        public ObservableCollection<NearestTechnicianSuggestionDto> NearestSuggestions { get; } = new();

        [ObservableProperty]
        private string _locationInputText = string.Empty;

        [ObservableProperty]
        private string _nearestQueryInput = string.Empty;

        [ObservableProperty]
        private string _officeMapsUrlInput = AppSettings.GetBrandProfile().OfficeMapsUrl ?? string.Empty;

        [ObservableProperty]
        private string _autopilotStatusMessage = string.Empty;

        [ObservableProperty]
        private RoutePointItem? _selectedRoutePoint;

        public string ShiftLoadDisplay
        {
            get
            {
                var cap = SelectedTechnician?.ShiftMinutesCap > 0 ? SelectedTechnician.ShiftMinutesCap : 480;
                return $"{EstimatedDurationMinutes} / {cap} dk";
            }
        }

        public bool IsShiftOverloaded
        {
            get
            {
                var cap = SelectedTechnician?.ShiftMinutesCap > 0 ? SelectedTechnician.ShiftMinutesCap : 480;
                return EstimatedDurationMinutes > cap;
            }
        }

        public bool HasNearestSuggestions => NearestSuggestions.Count > 0;
        public bool HasMultiTechSummaries => MultiTechSummaries.Count > 0;

        partial void OnSelectedRoutePointChanged(RoutePointItem? value)
        {
            OnPropertyChanged(nameof(ShiftLoadDisplay));
            OnPropertyChanged(nameof(IsShiftOverloaded));
        }

        [RelayCommand]
        private async Task ToggleLockStopAsync(RoutePointItem? point)
        {
            if (point == null) return;
            var nextLocked = !point.IsLocked;
            point.IsLocked = nextLocked;

            if (_dispatchService is not null && (point.Id > 0 || point.ServiceJobId is > 0))
            {
                var res = await _dispatchService.ToggleStopLockAsync(point.Id, point.ServiceJobId, nextLocked, Environment.UserName);
                if (!res.IsSuccess)
                    _toastService?.ShowWarning(res.Error ?? "Durak kilidi güncellenemedi.");
            }

            _toastService?.ShowInfo(nextLocked ? $"#{point.OrderIndex} numaralı durak kilitlendi." : $"#{point.OrderIndex} durak kilidi açıldı.");
            GenerateMapHtml();
        }

        [RelayCommand]
        private async Task ResolveLocationForStopAsync()
        {
            if (IsBusy) return;
            if (_locationResolver is null)
            {
                _toastService?.ShowError("Konum çözücü servisi bulunamadı.");
                return;
            }

            var target = SelectedRoutePoint ?? RoutePoints.FirstOrDefault(p => !p.HasValidCoordinates);
            if (target == null)
            {
                _toastService?.ShowWarning("Konumu çözümlenecek durak seçin.");
                return;
            }

            try
            {
                IsBusy = true;
                var res = await _locationResolver.GeocodeAndCacheAsync(
                    target.CustomerId,
                    target.ServiceJobId,
                    target.Address,
                    string.IsNullOrWhiteSpace(LocationInputText) ? null : LocationInputText.Trim());

                if (res.IsSuccess && res.Value is not null)
                {
                    target.Latitude = res.Value.Latitude;
                    target.Longitude = res.Value.Longitude;
                    LocationInputText = string.Empty;
                    AutopilotStatusMessage = $"Konum çözüldü ({res.Value.Source}): {target.Title}";
                    _toastService?.ShowSuccess(AutopilotStatusMessage);
                    RecalculateStats();
                    GenerateMapHtml();
                }
                else
                {
                    var fallback = _locationResolver.BuildFallbackSearchUrl(target.Address);
                    AutopilotStatusMessage = res.Error ?? "Koordinat bulunamadı; arama yedeği hazır.";
                    _toastService?.ShowWarning($"{AutopilotStatusMessage}");
                    Log.Information("Konum fallback URL: {Url}", fallback);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Konum çözümleme hatası");
                _toastService?.ShowError($"Konum çözülemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task SaveOfficeLocationAsync()
        {
            if (IsBusy || _locationResolver is null) return;
            if (string.IsNullOrWhiteSpace(OfficeMapsUrlInput))
            {
                _toastService?.ShowWarning("Şirket merkezi için harita bağlantısı veya koordinat girin.");
                return;
            }

            try
            {
                IsBusy = true;
                var raw = OfficeMapsUrlInput.Trim();
                GeoCoordinateResult? coord = null;

                if (_locationResolver.TryParseMapsUrl(raw, out var parsed) && parsed is not null)
                {
                    coord = parsed;
                }
                else
                {
                    var resolved = await _locationResolver.ResolveShortMapsUrlAsync(raw);
                    if (resolved.IsSuccess && _locationResolver.TryParseMapsUrl(resolved.Value, out var rCoord) && rCoord is not null)
                        coord = rCoord;
                }

                if (coord is null)
                {
                    _toastService?.ShowWarning("Geçerli bir Google Maps linki veya enlem,boylam girilemedi.");
                    return;
                }

                var brand = AppSettings.GetBrandProfile();
                brand.OfficeLatitude = coord.Latitude;
                brand.OfficeLongitude = coord.Longitude;
                brand.OfficeMapsUrl = raw;
                AppSettings.SaveBrandProfile(brand);

                AutopilotStatusMessage = $"Merkez (Stop 0) güncellendi: {coord.Latitude:F4}, {coord.Longitude:F4}";
                _toastService?.ShowSuccess(AutopilotStatusMessage);
                GenerateMapHtml();
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Merkez kaydedilemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task AutoDispatchMultiTechAsync()
        {
            if (IsBusy || _dispatchService is null) return;

            try
            {
                IsBusy = true;
                var brand = AppSettings.GetBrandProfile();
                var res = await _dispatchService.AutoDispatchMultiTechAsync(
                    SelectedDate,
                    brand.OfficeLatitude,
                    brand.OfficeLongitude,
                    Environment.UserName);

                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "Akıllı dağıtım başarısız.");
                    return;
                }

                MultiTechSummaries.Clear();
                foreach (var item in res.Value.TechnicianRoutes)
                {
                    MultiTechSummaries.Add(new MultiTechDispatchCardItem(
                        item.UserId,
                        item.TechnicianName,
                        item.Phone,
                        item.StopCount,
                        item.TotalRoadKm,
                        item.TotalShiftMinutes,
                        item.ShiftMinutesCap,
                        item.IsOverShiftCap,
                        item));
                }

                OnPropertyChanged(nameof(HasMultiTechSummaries));
                var warnCount = res.Value.Warnings.Count;
                AutopilotStatusMessage = warnCount > 0
                    ? $"Dağıtım hazır ({MultiTechSummaries.Count} teknisyen, {warnCount} vardiya uyarısı)."
                    : $"Akıllı dağıtım hazır ({MultiTechSummaries.Count} teknisyen).";
                _toastService?.ShowSuccess(AutopilotStatusMessage);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Çoklu teknisyen dağıtım hatası");
                _toastService?.ShowError($"Dağıtım hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task ApplyDispatchCardAsync(MultiTechDispatchCardItem? card)
        {
            if (card == null || _dispatchService is null) return;

            var tech = Technicians.FirstOrDefault(t => t.Id == card.UserId);
            if (tech != null)
                SelectedTechnician = tech;

            RoutePoints.Clear();
            foreach (var s in card.Summary.Stops)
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

            TotalDistance = card.TotalRoadKm;
            EstimatedDurationMinutes = card.TotalShiftMinutes;
            NotifyStatsChanged();
            OnPropertyChanged(nameof(ShiftLoadDisplay));
            OnPropertyChanged(nameof(IsShiftOverloaded));
            GenerateMapHtml();
            await SaveRouteAsync();
        }

        [RelayCommand]
        private async Task FindNearestTechniciansAsync()
        {
            if (IsBusy || _dispatchService is null || _locationResolver is null) return;

            try
            {
                IsBusy = true;
                NearestSuggestions.Clear();

                double? lat = null;
                double? lng = null;

                if (!string.IsNullOrWhiteSpace(NearestQueryInput))
                {
                    var res = await _locationResolver.GeocodeAndCacheAsync(null, null, NearestQueryInput.Trim(), NearestQueryInput.Trim());
                    if (res.IsSuccess && res.Value is not null)
                    {
                        lat = res.Value.Latitude;
                        lng = res.Value.Longitude;
                    }
                }
                else if (SelectedRoutePoint is { HasValidCoordinates: true })
                {
                    lat = SelectedRoutePoint.Latitude;
                    lng = SelectedRoutePoint.Longitude;
                }

                if (!lat.HasValue || !lng.HasValue)
                {
                    _toastService?.ShowWarning("Adres, koordinat veya harita bağlantısı girin.");
                    return;
                }

                var nearest = await _dispatchService.SuggestNearestTechnicianAsync(lat.Value, lng.Value, SelectedDate);
                if (nearest.IsSuccess && nearest.Value is not null)
                {
                    foreach (var n in nearest.Value)
                        NearestSuggestions.Add(n);
                    OnPropertyChanged(nameof(HasNearestSuggestions));
                    AutopilotStatusMessage = $"{NearestSuggestions.Count} yakın teknisyen listelendi.";
                }
                else
                {
                    _toastService?.ShowWarning(nearest.Error ?? "Yakın teknisyen bulunamadı.");
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Arama hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void AssignNearestTechnician(NearestTechnicianSuggestionDto? suggestion)
        {
            if (suggestion == null) return;
            var tech = Technicians.FirstOrDefault(t => t.Id == suggestion.UserId);
            if (tech != null)
            {
                SelectedTechnician = tech;
                _toastService?.ShowInfo($"{suggestion.TechnicianName} seçildi ({suggestion.DistanceKm:N1} km).");
            }
        }

        [RelayCommand]
        private async Task SendTechnicianWhatsAppAsync()
        {
            if (IsBusy || SelectedTechnician == null || _briefingBuilder is null) return;
            if (RoutePoints.Count == 0)
            {
                _toastService?.ShowWarning("WhatsApp brifingi için rotada en az 1 durak olmalıdır.");
                return;
            }

            try
            {
                IsBusy = true;
                var brand = AppSettings.GetBrandProfile();
                var stops = RoutePoints.Select(p => new RouteStopOptimizedDto(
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
                    p.EstimatedDurationMinutes ?? 45,
                    p.EstimatedArrival,
                    p.ActualArrival)).ToList();

                var briefing = await _briefingBuilder.BuildTechnicianBriefingAsync(
                    SelectedTechnician.FullName,
                    SelectedTechnician.Phone,
                    SelectedDate,
                    stops,
                    TotalDistance,
                    EstimatedDurationMinutes,
                    brand.OfficeLatitude,
                    brand.OfficeLongitude,
                    SelectedSourceWarehouse?.Id,
                    SelectedVehicleWarehouse?.Id,
                    SelectedTechnician.Id);

                if (briefing.UsedClipboardFallback)
                {
                    Clipboard.SetText(briefing.FullMessage);
                    _toastService?.ShowInfo("Mesaj uzun olduğu için panoya kopyalandı; WhatsApp'ta yapıştırın.");
                }
                else if (briefing.UsedCompactMode)
                {
                    _toastService?.ShowInfo("Uzun rota nedeniyle kompakt WhatsApp brifingi açılıyor.");
                }

                Process.Start(new ProcessStartInfo(briefing.WhatsAppUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error(ex, "WhatsApp brifingi açılamadı");
                _toastService?.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task SendTeamGroupWhatsAppAsync()
        {
            if (IsBusy || _briefingBuilder is null) return;

            if (MultiTechSummaries.Count == 0)
                await AutoDispatchMultiTechAsync();

            if (MultiTechSummaries.Count == 0)
            {
                _toastService?.ShowWarning("Ekip özeti için aktif teknisyen rotası bulunamadı.");
                return;
            }

            try
            {
                var summary = _briefingBuilder.BuildTeamGroupBriefing(
                    SelectedDate,
                    MultiTechSummaries.Select(m => m.Summary).ToList(),
                    AvailableJobs.Count);

                Clipboard.SetText(summary.FullMessage);
                Process.Start(new ProcessStartInfo(summary.WhatsAppUrl) { UseShellExecute = true });
                _toastService?.ShowSuccess("Ekip özeti panoya kopyalandı ve WhatsApp paylaşımı açıldı.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Grup özeti açılamadı: {ex.Message}");
            }
        }

        public async Task PreselectJobAsync(int serviceJobId)
        {
            await LoadAvailableJobsAsync();
            var match = AvailableJobs.FirstOrDefault(j => j.ServiceJobId == serviceJobId);
            if (match != null)
            {
                AddToRoute(match);
                _toastService?.ShowInfo($"#{serviceJobId} rotaya eklendi.");
            }
            else
            {
                try
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                    var job = await ctx.ServiceJobs.AsNoTracking()
                        .Include(j => j.Customer)
                        .FirstOrDefaultAsync(j => j.Id == serviceJobId && !j.IsDeleted);
                    if (job != null)
                    {
                        var lat = job.Latitude ?? job.Customer?.Latitude ?? 0;
                        var lng = job.Longitude ?? job.Customer?.Longitude ?? 0;
                        AddToRoute(new RouteJobItem
                        {
                            ServiceJobId = job.Id,
                            Title = job.Title,
                            CustomerName = job.Customer?.FullName ?? "Bilinmiyor",
                            CustomerPhone = job.Customer?.PhoneNumber ?? string.Empty,
                            Address = $"{job.Customer?.Street}, {job.Customer?.District}/{job.Customer?.City}".Trim(' ', ',', '/'),
                            Description = job.Description ?? string.Empty,
                            Priority = job.Priority,
                            JobCategory = job.JobCategory,
                            WorkOrderType = job.WorkOrderType,
                            EstimatedDurationMinutes = job.EstimatedDuration,
                            IsRouteLocked = job.IsRouteLocked,
                            ScheduledDate = job.ScheduledDate,
                            Latitude = lat,
                            Longitude = lng,
                            HasCoordinates = GeoDistanceCalculator.IsValidCoordinate(lat, lng)
                        });
                        _toastService?.ShowInfo($"#{serviceJobId} rotaya eklendi.");
                    }
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Önceden seçili iş rotaya eklenemedi: {JobId}", serviceJobId);
                }
            }
        }
    }

    public sealed record MultiTechDispatchCardItem(
        int UserId,
        string TechnicianName,
        string? Phone,
        int StopCount,
        double TotalRoadKm,
        int TotalShiftMinutes,
        int ShiftMinutesCap,
        bool IsOverShiftCap,
        MultiTechTechnicianSummaryDto Summary)
    {
        public string LoadDisplay => $"{TotalShiftMinutes}/{ShiftMinutesCap} dk";
        public string StatsDisplay => $"{StopCount} durak · {TotalRoadKm:N1} km";
    }
}
