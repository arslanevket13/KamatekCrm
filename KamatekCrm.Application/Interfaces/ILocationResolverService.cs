using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record GeoCoordinateResult(
    double Latitude,
    double Longitude,
    string Source,
    string? ResolvedUrl = null);

// @anchor: rp1a-location-resolver-interface
public interface ILocationResolverService
{
    bool TryParseMapsUrl(string? input, out GeoCoordinateResult? coordinate);
    Task<Result<string>> ResolveShortMapsUrlAsync(string url, CancellationToken ct = default);
    Task<Result<GeoCoordinateResult>> GeocodeAndCacheAsync(
        int? customerId,
        int? serviceJobId,
        string? address,
        string? mapsUrlOrCoords = null,
        CancellationToken ct = default);
    string BuildFallbackSearchUrl(string address);
    string BuildNavigationUrl(double? latitude, double? longitude, string address);
}
