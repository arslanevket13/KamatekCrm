using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;

namespace KamatekCrm.Services.Messaging;

public sealed record RouteBriefingResult(
    string FullMessage,
    string SelectedMessage,
    string WhatsAppUrl,
    bool UsedCompactMode,
    bool UsedClipboardFallback,
    IReadOnlyList<string> MultiStopMapUrls);

public interface IRouteBriefingBuilder
{
    Task<RouteBriefingResult> BuildTechnicianBriefingAsync(
        string technicianName,
        string? technicianPhone,
        DateTime localRouteDate,
        IReadOnlyList<RouteStopOptimizedDto> stops,
        double totalRoadKm,
        int totalMinutes,
        double? officeLat,
        double? officeLng,
        int? sourceWarehouseId = null,
        int? vehicleWarehouseId = null,
        int? technicianUserId = null,
        CancellationToken ct = default);

    RouteBriefingResult BuildTeamGroupBriefing(
        DateTime localRouteDate,
        IReadOnlyList<MultiTechTechnicianSummaryDto> technicianRoutes,
        int unassignedCount);
}

/// <summary>
/// Tek tık WhatsApp teknisyen &amp; ekip grubu brifing üreticisi.
/// - Encoded wa.me URL uzunluk kalkanı (&lt;= 2000 karakter)
/// - Full -> Compact -> Pano (Clipboard) yedeği
/// - Çoklu durak Google Maps rota linkleri (en fazla 9 durak / parça)
/// </summary>
// @anchor: rp1a-route-briefing-builder
public sealed class RouteBriefingBuilder : IRouteBriefingBuilder
{
    public const int MaxSafeWaUrlLength = 2000;
    public const int MaxWaypointsPerGoogleMapsUrl = 9;

    private readonly IQuickMessageTemplateService _quickMessage;
    private readonly ILocationResolverService _locationResolver;
    private readonly IPersonalDataProtectionService _pdp;
    private readonly IFieldLogisticsService? _fieldLogistics;

    public RouteBriefingBuilder(
        IQuickMessageTemplateService quickMessage,
        ILocationResolverService locationResolver,
        IPersonalDataProtectionService pdp,
        IFieldLogisticsService? fieldLogistics = null)
    {
        _quickMessage = quickMessage ?? throw new ArgumentNullException(nameof(quickMessage));
        _locationResolver = locationResolver ?? throw new ArgumentNullException(nameof(locationResolver));
        _pdp = pdp ?? throw new ArgumentNullException(nameof(pdp));
        _fieldLogistics = fieldLogistics;
    }

    public async Task<RouteBriefingResult> BuildTechnicianBriefingAsync(
        string technicianName,
        string? technicianPhone,
        DateTime localRouteDate,
        IReadOnlyList<RouteStopOptimizedDto> stops,
        double totalRoadKm,
        int totalMinutes,
        double? officeLat,
        double? officeLng,
        int? sourceWarehouseId = null,
        int? vehicleWarehouseId = null,
        int? technicianUserId = null,
        CancellationToken ct = default)
    {
        var mapUrls = BuildChunkedGoogleMapsDirUrls(officeLat, officeLng, stops);

        string? materialsSummary = null;
        if (_fieldLogistics is not null && sourceWarehouseId is > 0 && stops.Any(s => s.ServiceJobId is > 0))
        {
            var jobIds = stops.Where(s => s.ServiceJobId is > 0).Select(s => s.ServiceJobId!.Value).Distinct().ToList();
            var pickRes = await _fieldLogistics.BuildDailyPickListAsync(technicianUserId, jobIds, sourceWarehouseId.Value, vehicleWarehouseId, ct);
            if (pickRes.IsSuccess && pickRes.Value?.Lines.Count > 0)
            {
                materialsSummary = string.Join(", ", pickRes.Value.Lines
                    .Where(l => l.NetToLoadQty > 0)
                    .Take(10)
                    .Select(l => $"{l.ProductName} x{l.NetToLoadQty}"));
            }
        }

        var fullMessage = FormatTechnicianMessage(technicianName, localRouteDate, stops, totalRoadKm, totalMinutes, mapUrls, materialsSummary, compact: false);
        var fullUrl = _quickMessage.BuildWhatsAppUrl(technicianPhone, fullMessage) ?? "https://wa.me/";
        if (fullUrl.Length <= MaxSafeWaUrlLength)
            return new RouteBriefingResult(fullMessage, fullMessage, fullUrl, false, false, mapUrls);

        // Kompakt mod dene (uzun notlar ve malzeme detaylarını çıkar)
        var compactMessage = FormatTechnicianMessage(technicianName, localRouteDate, stops, totalRoadKm, totalMinutes, mapUrls, null, compact: true);
        var compactUrl = _quickMessage.BuildWhatsAppUrl(technicianPhone, compactMessage) ?? "https://wa.me/";
        if (compactUrl.Length <= MaxSafeWaUrlLength)
            return new RouteBriefingResult(fullMessage, compactMessage, compactUrl, true, false, mapUrls);

        // Pano yedeği: tam metni dışarıda clipboard'a kopyala, çıplak wa.me/<tel> aç
        var normalized = _quickMessage.NormalizeTrPhoneForWhatsApp(technicianPhone);
        var bareUrl = string.IsNullOrWhiteSpace(normalized) ? "https://wa.me/" : $"https://wa.me/{normalized}";
        return new RouteBriefingResult(fullMessage, fullMessage, bareUrl, true, true, mapUrls);
    }

    public RouteBriefingResult BuildTeamGroupBriefing(
        DateTime localRouteDate,
        IReadOnlyList<MultiTechTechnicianSummaryDto> technicianRoutes,
        int unassignedCount)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*SABAH EKİP DAĞITIM ÖZETİ — {localRouteDate:dd.MM.yyyy}*");
        sb.AppendLine($"Aktif Teknisyen: {technicianRoutes.Count(t => t.StopCount > 0)} | Atanmamış İş: {unassignedCount}");
        sb.AppendLine();

        foreach (var tech in technicianRoutes.Where(t => t.StopCount > 0))
        {
            var loadPct = tech.ShiftMinutesCap > 0 ? (int)Math.Round(tech.TotalShiftMinutes * 100.0 / tech.ShiftMinutesCap) : 0;
            var warn = tech.IsOverShiftCap ? " [LIMIT AŞIMI]" : string.Empty;
            sb.AppendLine($"• *{tech.TechnicianName}*: {tech.StopCount} durak | {tech.TotalRoadKm:N1} km | {tech.TotalShiftMinutes}/{tech.ShiftMinutesCap} dk (%{loadPct}){warn}");
        }

        var fullMessage = sb.ToString().TrimEnd();
        var fullUrl = _quickMessage.BuildWhatsAppUrl(null, fullMessage) ?? "https://wa.me/";
        if (fullUrl.Length <= MaxSafeWaUrlLength)
            return new RouteBriefingResult(fullMessage, fullMessage, fullUrl, false, false, Array.Empty<string>());

        return new RouteBriefingResult(fullMessage, fullMessage, "https://wa.me/", true, true, Array.Empty<string>());
    }

    private string FormatTechnicianMessage(
        string technicianName,
        DateTime localRouteDate,
        IReadOnlyList<RouteStopOptimizedDto> stops,
        double totalRoadKm,
        int totalMinutes,
        IReadOnlyList<string> mapUrls,
        string? materialsSummary,
        bool compact)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"*GÜNLÜK ROTA BRİFİNGİ — {localRouteDate:dd.MM.yyyy}*");
        sb.AppendLine($"Teknisyen: {technicianName}");
        sb.AppendLine($"Durak: {stops.Count} | Tahmini: {totalRoadKm:N1} km / ~{totalMinutes} dk");

        if (mapUrls.Count == 1)
            sb.AppendLine($"Tüm Rota: {mapUrls[0]}");
        else
        {
            for (var i = 0; i < mapUrls.Count; i++)
                sb.AppendLine($"Rota ({i + 1}/{mapUrls.Count}): {mapUrls[i]}");
        }

        if (!compact && !string.IsNullOrWhiteSpace(materialsSummary))
            sb.AppendLine($"Gerekli Malzeme: {materialsSummary}");

        sb.AppendLine();

        foreach (var stop in stops.OrderBy(s => s.OrderIndex))
        {
            var tag = stop.Priority is JobPriority.Critical or JobPriority.Urgent ? "ACİL" : stop.WorkOrderType.ToString();
            var jobTag = stop.ServiceJobId is > 0 ? $"#{stop.ServiceJobId.Value}" : "Durak";
            var customer = string.IsNullOrWhiteSpace(stop.CustomerName) ? stop.Title : stop.CustomerName;
            var etaLocal = stop.EstimatedArrivalUtc?.ToLocalTime().ToString("HH:mm") ?? "--:--";

            sb.AppendLine($"{stop.OrderIndex}. [{tag}] {jobTag} — {customer} (Saat: {etaLocal})");

            if (!compact)
            {
                var safeAddr = _pdp.Protect(stop.Address, PersonalDataKind.Address);
                if (!string.IsNullOrWhiteSpace(safeAddr))
                    sb.AppendLine($"   Adres: {safeAddr}");

                var safePhone = _pdp.Protect(stop.CustomerPhone, PersonalDataKind.Phone);
                if (!string.IsNullOrWhiteSpace(safePhone))
                    sb.AppendLine($"   Tel: {safePhone}");

                if (!string.IsNullOrWhiteSpace(stop.Description))
                {
                    var note = stop.Description.Length > 90 ? stop.Description[..90] + "..." : stop.Description;
                    sb.AppendLine($"   Detay: {note}");
                }
            }

            var navUrl = _locationResolver.BuildNavigationUrl(
                stop.Latitude != 0 ? stop.Latitude : null,
                stop.Longitude != 0 ? stop.Longitude : null,
                stop.Address);
            sb.AppendLine($"   Konum: {navUrl}");
        }

        return sb.ToString().TrimEnd();
    }

    private static IReadOnlyList<string> BuildChunkedGoogleMapsDirUrls(
        double? officeLat,
        double? officeLng,
        IReadOnlyList<RouteStopOptimizedDto> stops)
    {
        var validStops = stops
            .OrderBy(s => s.OrderIndex)
            .Select(s => GeoDistanceCalculator.IsValidCoordinate(s.Latitude, s.Longitude)
                ? $"{s.Latitude.ToString(CultureInfo.InvariantCulture)},{s.Longitude.ToString(CultureInfo.InvariantCulture)}"
                : Uri.EscapeDataString(string.IsNullOrWhiteSpace(s.Address) ? "Eskişehir" : s.Address))
            .ToList();

        if (validStops.Count == 0)
            return Array.Empty<string>();

        var originLat = officeLat ?? GeoDistanceCalculator.DefaultOfficeLatitude;
        var originLng = officeLng ?? GeoDistanceCalculator.DefaultOfficeLongitude;
        var origin = $"{originLat.ToString(CultureInfo.InvariantCulture)},{originLng.ToString(CultureInfo.InvariantCulture)}";

        var urls = new List<string>();
        for (var i = 0; i < validStops.Count; i += MaxWaypointsPerGoogleMapsUrl)
        {
            var chunk = validStops.Skip(i).Take(MaxWaypointsPerGoogleMapsUrl).ToList();
            var start = i == 0 ? origin : validStops[i - 1];
            urls.Add($"https://www.google.com/maps/dir/{start}/{string.Join("/", chunk)}");
        }

        return urls;
    }
}
