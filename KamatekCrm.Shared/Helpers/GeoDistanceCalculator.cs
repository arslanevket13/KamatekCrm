using System;

namespace KamatekCrm.Shared.Helpers;

/// <summary>
/// Tek kaynak coğrafi mesafe ve şehir içi seyahat süresi hesaplayıcı (Haversine).
/// </summary>
// @anchor: rp1a-geo-distance-calculator
public static class GeoDistanceCalculator
{
    public const double EarthRadiusKm = 6371.0;
    public const double DefaultRoadFactor = 1.28;
    public const double DefaultCityAvgKmh = 30.0;

    public const double TurkeyMinLat = 35.5;
    public const double TurkeyMaxLat = 42.5;
    public const double TurkeyMinLng = 25.5;
    public const double TurkeyMaxLng = 45.0;

    public const double DefaultOfficeLatitude = 39.7766;
    public const double DefaultOfficeLongitude = 30.5206;

    public static bool IsValidCoordinate(double lat, double lng)
        => lat != 0 && lng != 0 && !double.IsNaN(lat) && !double.IsNaN(lng)
           && lat >= -90 && lat <= 90 && lng >= -180 && lng <= 180;

    public static bool IsWithinTurkeyBounds(double lat, double lng)
        => IsValidCoordinate(lat, lng)
           && lat >= TurkeyMinLat && lat <= TurkeyMaxLat
           && lng >= TurkeyMinLng && lng <= TurkeyMaxLng;

    public static double HaversineKm(double lat1, double lng1, double lat2, double lng2)
    {
        if (!IsValidCoordinate(lat1, lng1) || !IsValidCoordinate(lat2, lng2))
            return 0;

        var dLat = ToRadians(lat2 - lat1);
        var dLon = ToRadians(lng2 - lng1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
                + Math.Cos(ToRadians(lat1)) * Math.Cos(ToRadians(lat2))
                * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return EarthRadiusKm * c;
    }

    public static double EstimateRoadKm(double straightKm, double roadFactor = DefaultRoadFactor)
        => straightKm <= 0 ? 0 : Math.Round(straightKm * Math.Max(1.0, roadFactor), 2);

    public static int EstimateTravelMinutes(double roadKm, double avgKmh = DefaultCityAvgKmh)
    {
        if (roadKm <= 0 || avgKmh <= 0) return 0;
        return Math.Max(1, (int)Math.Ceiling((roadKm / avgKmh) * 60.0));
    }

    private static double ToRadians(double deg) => deg * (Math.PI / 180.0);
}
