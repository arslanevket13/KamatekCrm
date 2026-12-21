using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Helpers;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Sıfır maliyetli konum çözücü:
/// 1) Google Maps URL / koordinat regex ayrıştırıcı (0 ağ isteği)
/// 2) SSRF-güvenli kısa link (maps.app.goo.gl / goo.gl/maps) yönlendirme çözücü
/// 3) Önbellekli ve hız sınırlı (>=1100 ms) OpenStreetMap Nominatim geocoder
/// </summary>
// @anchor: rp1a-location-resolver-service
public sealed class LocationResolverService : ILocationResolverService
{
    private const int MaxRedirects = 3;
    private const int RequestTimeoutSeconds = 4;
    private const int NominatimMinDelayMs = 1100;
    private const string NominatimUserAgent = "KamatekCRM-Desktop/1.0 (https://kamatekelektrik.com)";

    private static readonly Regex[] CoordinatePatterns =
    {
        new(@"@(-?\d{1,2}\.\d+),(-?\d{1,3}\.\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"!3d(-?\d{1,2}\.\d+)!4d(-?\d{1,3}\.\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant),
        new(@"[?&](?:q|query|destination|ll)=(-?\d{1,2}\.\d+)(?:,|%2C)(-?\d{1,3}\.\d+)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
        new(@"^\s*(-?\d{1,2}\.\d+)\s*,\s*(-?\d{1,3}\.\d+)\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant)
    };

    private static readonly SemaphoreSlim NominatimGate = new(1, 1);
    private static DateTime _lastNominatimRequestUtc = DateTime.MinValue;

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public LocationResolverService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public bool TryParseMapsUrl(string? input, out GeoCoordinateResult? coordinate)
    {
        coordinate = null;
        if (string.IsNullOrWhiteSpace(input))
            return false;

        var trimmed = input.Trim();
        foreach (var regex in CoordinatePatterns)
        {
            var match = regex.Match(trimmed);
            if (!match.Success) continue;

            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)
                && GeoDistanceCalculator.IsWithinTurkeyBounds(lat, lng))
            {
                coordinate = new GeoCoordinateResult(lat, lng, "MapsUrl", trimmed.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? trimmed : null);
                return true;
            }
        }

        return false;
    }

    public async Task<Result<string>> ResolveShortMapsUrlAsync(string url, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var currentUri))
            return Result.Failure<string>("Geçersiz harita bağlantısı.");

        using var handler = new HttpClientHandler { AllowAutoRedirect = false };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(NominatimUserAgent);

        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedMapsUri(currentUri))
                return Result.Failure<string>("Güvenlik nedeniyle yalnızca https:// Google Maps bağlantıları çözümlenebilir.");

            if (!await IsSafePublicHostAsync(currentUri.Host, ct))
                return Result.Failure<string>("Güvenlik kalkanı: Özel/yerel ağ adresine yönlendirme engellendi.");

            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);

                if (resp.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found
                    or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    if (resp.Headers.Location is null)
                        return Result.Success(currentUri.ToString());

                    currentUri = resp.Headers.Location.IsAbsoluteUri
                        ? resp.Headers.Location
                        : new Uri(currentUri, resp.Headers.Location);
                    continue;
                }

                return Result.Success(resp.RequestMessage?.RequestUri?.ToString() ?? currentUri.ToString());
            }
            catch (TaskCanceledException)
            {
                return Result.Failure<string>("Harita bağlantısı zaman aşımına uğradı (4 sn).");
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"Harita bağlantısı çözümlenemedi: {ex.Message}");
            }
        }

        return Result.Failure<string>($"Maksimum yönlendirme limiti ({MaxRedirects}) aşıldı.");
    }

    public async Task<Result<GeoCoordinateResult>> GeocodeAndCacheAsync(
        int? customerId,
        int? serviceJobId,
        string? address,
        string? mapsUrlOrCoords = null,
        CancellationToken ct = default)
    {
        // 1. Doğrudan yapıştırılan URL / koordinat (0 ağ isteği veya SSRF-güvenli kısa link)
        if (!string.IsNullOrWhiteSpace(mapsUrlOrCoords))
        {
            var raw = mapsUrlOrCoords.Trim();
            if (TryParseMapsUrl(raw, out var parsed) && parsed is not null)
            {
                await PersistCoordinatesAsync(customerId, serviceJobId, parsed, raw, ct);
                return Result.Success(parsed);
            }

            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri) && IsAllowedMapsUri(uri))
            {
                var resolved = await ResolveShortMapsUrlAsync(raw, ct);
                if (resolved.IsSuccess && TryParseMapsUrl(resolved.Value, out var resolvedCoord) && resolvedCoord is not null)
                {
                    var result = resolvedCoord with { ResolvedUrl = resolved.Value };
                    await PersistCoordinatesAsync(customerId, serviceJobId, result, raw, ct);
                    return Result.Success(result);
                }
            }
        }

        // 2. DB önbellek kontrolü (GeocodedAtUtc != null ise tekrar ağa çıkma)
        await using (var readCtx = await _dbContextFactory.CreateDbContextAsync(ct))
        {
            if (serviceJobId is > 0)
            {
                var job = await readCtx.ServiceJobs.AsNoTracking()
                    .Where(j => j.Id == serviceJobId.Value && !j.IsDeleted)
                    .Select(j => new { j.Latitude, j.Longitude, j.GeocodedAtUtc, j.LocationUrl })
                    .FirstOrDefaultAsync(ct);

                if (job?.GeocodedAtUtc is not null && job.Latitude.HasValue && job.Longitude.HasValue
                    && GeoDistanceCalculator.IsValidCoordinate(job.Latitude.Value, job.Longitude.Value))
                {
                    return Result.Success(new GeoCoordinateResult(job.Latitude.Value, job.Longitude.Value, "Cache:ServiceJob", job.LocationUrl));
                }
            }

            if (customerId is > 0)
            {
                var customer = await readCtx.Customers.AsNoTracking()
                    .Where(c => c.Id == customerId.Value && !c.IsDeleted)
                    .Select(c => new { c.Latitude, c.Longitude, c.GeocodedAtUtc, c.LocationUrl })
                    .FirstOrDefaultAsync(ct);

                if (customer?.GeocodedAtUtc is not null && customer.Latitude.HasValue && customer.Longitude.HasValue
                    && GeoDistanceCalculator.IsValidCoordinate(customer.Latitude.Value, customer.Longitude.Value))
                {
                    return Result.Success(new GeoCoordinateResult(customer.Latitude.Value, customer.Longitude.Value, "Cache:Customer", customer.LocationUrl));
                }
            }
        }

        if (string.IsNullOrWhiteSpace(address))
            return Result.Failure<GeoCoordinateResult>("Konum çözümlemek için adres veya harita bağlantısı gereklidir.");

        // 3. Hız sınırlı (>=1100 ms) OpenStreetMap Nominatim sorgusu
        await NominatimGate.WaitAsync(ct);
        try
        {
            var elapsed = (DateTime.UtcNow - _lastNominatimRequestUtc).TotalMilliseconds;
            if (elapsed < NominatimMinDelayMs)
                await Task.Delay(TimeSpan.FromMilliseconds(NominatimMinDelayMs - elapsed), ct);

            _lastNominatimRequestUtc = DateTime.UtcNow;

            var query = Uri.EscapeDataString($"{address.Trim()}, Türkiye");
            var requestUrl = $"https://nominatim.openstreetmap.org/search?q={query}&format=json&limit=1&countrycodes=tr";

            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(RequestTimeoutSeconds) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(NominatimUserAgent);
            using var resp = await client.GetAsync(requestUrl, ct);
            if (!resp.IsSuccessStatusCode)
                return Result.Failure<GeoCoordinateResult>($"Nominatim yanıt vermedi (HTTP {(int)resp.StatusCode}).");

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (doc.RootElement.ValueKind != JsonValueKind.Array || doc.RootElement.GetArrayLength() == 0)
                return Result.Failure<GeoCoordinateResult>("Adres koordinata çevrilemedi; harita arama yedeği kullanılacak.");

            var first = doc.RootElement[0];
            if (double.TryParse(first.GetProperty("lat").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat)
                && double.TryParse(first.GetProperty("lon").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lng)
                && GeoDistanceCalculator.IsWithinTurkeyBounds(lat, lng))
            {
                var coord = new GeoCoordinateResult(lat, lng, "Nominatim", BuildFallbackSearchUrl(address));
                await PersistCoordinatesAsync(customerId, serviceJobId, coord, mapsUrlOrCoords, ct);
                return Result.Success(coord);
            }

            return Result.Failure<GeoCoordinateResult>("Dönen koordinat Türkiye sınırları dışında.");
        }
        catch (TaskCanceledException)
        {
            return Result.Failure<GeoCoordinateResult>("Nominatim zaman aşımına uğradı.");
        }
        catch (Exception ex)
        {
            return Result.Failure<GeoCoordinateResult>($"Geocoding hatası: {ex.Message}");
        }
        finally
        {
            NominatimGate.Release();
        }
    }

    public string BuildFallbackSearchUrl(string address)
    {
        var encoded = Uri.EscapeDataString(string.IsNullOrWhiteSpace(address) ? "Eskişehir, Türkiye" : $"{address.Trim()}, Türkiye");
        return $"https://www.google.com/maps/search/?api=1&query={encoded}";
    }

    public string BuildNavigationUrl(double? latitude, double? longitude, string address)
    {
        if (latitude.HasValue && longitude.HasValue && GeoDistanceCalculator.IsValidCoordinate(latitude.Value, longitude.Value))
        {
            return $"https://www.google.com/maps/dir/?api=1&destination={latitude.Value.ToString(CultureInfo.InvariantCulture)},{longitude.Value.ToString(CultureInfo.InvariantCulture)}";
        }

        return BuildFallbackSearchUrl(address);
    }

    private async Task PersistCoordinatesAsync(
        int? customerId,
        int? serviceJobId,
        GeoCoordinateResult coord,
        string? rawUrl,
        CancellationToken ct)
    {
        var nowUtc = DateTime.UtcNow;
        var cleanUrl = string.IsNullOrWhiteSpace(rawUrl)
            ? coord.ResolvedUrl
            : rawUrl.Trim();
        if (cleanUrl is { Length: > 500 })
            cleanUrl = cleanUrl[..500];

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        if (serviceJobId is > 0)
        {
            var job = await ctx.ServiceJobs.FirstOrDefaultAsync(j => j.Id == serviceJobId.Value && !j.IsDeleted, ct);
            if (job is not null)
            {
                job.Latitude = coord.Latitude;
                job.Longitude = coord.Longitude;
                job.LocationUrl = cleanUrl;
                job.GeocodedAtUtc = nowUtc;
                job.GpsLocation = $"{coord.Latitude.ToString(CultureInfo.InvariantCulture)},{coord.Longitude.ToString(CultureInfo.InvariantCulture)}";
            }
        }

        if (customerId is > 0)
        {
            var customer = await ctx.Customers.FirstOrDefaultAsync(c => c.Id == customerId.Value && !c.IsDeleted, ct);
            if (customer is not null)
            {
                customer.Latitude = coord.Latitude;
                customer.Longitude = coord.Longitude;
                customer.LocationUrl = cleanUrl;
                customer.GeocodedAtUtc = nowUtc;
            }
        }

        await ctx.SaveChangesAsync(ct);
    }

    private static bool IsAllowedMapsUri(Uri uri)
    {
        if (!string.Equals(uri.Scheme, "https", StringComparison.OrdinalIgnoreCase))
            return false;

        var host = uri.Host.ToLowerInvariant();
        if (host is "maps.app.goo.gl" or "maps.google.com")
            return true;

        if (host is "goo.gl" or "www.google.com" or "google.com")
            return uri.AbsolutePath.StartsWith("/maps", StringComparison.OrdinalIgnoreCase);

        return false;
    }

    private static async Task<bool> IsSafePublicHostAsync(string host, CancellationToken ct)
    {
        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            if (addresses.Length == 0) return false;

            foreach (var ip in addresses)
            {
                if (IsPrivateOrReservedIp(ip))
                    return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsPrivateOrReservedIp(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;

        if (ip.IsIPv4MappedToIPv6)
            ip = ip.MapToIPv4();

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 0
                   || b[0] == 10
                   || b[0] == 127
                   || (b[0] == 169 && b[1] == 254)
                   || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
                   || (b[0] == 192 && b[1] == 168);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
                return true;
            var b = ip.GetAddressBytes();
            // fc00::/7 Unique Local Address
            if ((b[0] & 0xFE) == 0xFC)
                return true;
        }

        return false;
    }
}
