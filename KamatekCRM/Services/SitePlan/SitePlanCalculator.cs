using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Specs;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.SitePlan
{
    // @anchor: sp1a-siteplan-calculator
    public static class SitePlanCalculator
    {
        public const string DefaultDisclaimer = "Ön Keşif Tahmini — ±%10 kablo ve görüş açısı toleransı";

        private static readonly Regex FocalRangeRegex = new(
            @"(\d+(?:[.,]\d+)?)\s*[-–~]\s*(\d+(?:[.,]\d+)?)\s*(?:mm)?",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private static readonly Regex SingleNumberRegex = new(
            @"(\d+(?:[.,]\d+)?)",
            RegexOptions.Compiled);

        /// <summary>
        /// Lens odağından yaklaşık yatay görüş açısı (HFOV, derece) tahmini.
        /// Varifocal (örn. 2.8-12mm) için varsayılan geniş açı ucu kullanılır.
        /// </summary>
        public static double ParseLensToFovDegrees(string? lensType)
        {
            if (string.IsNullOrWhiteSpace(lensType))
                return 90.0;

            var normalized = lensType.Trim().ToLowerInvariant();
            double focalMm;

            var rangeMatch = FocalRangeRegex.Match(normalized);
            if (rangeMatch.Success && TryParseDouble(rangeMatch.Groups[1].Value, out var wideMm))
            {
                focalMm = wideMm;
            }
            else
            {
                var numMatch = SingleNumberRegex.Match(normalized);
                if (!numMatch.Success || !TryParseDouble(numMatch.Groups[1].Value, out focalMm))
                    return 90.0;
            }

            if (focalMm <= 2.2) return 118.0;
            if (focalMm <= 3.0) return 103.0; // 2.8mm
            if (focalMm <= 3.8) return 82.0;  // 3.6mm
            if (focalMm <= 4.5) return 78.0;  // 4mm
            if (focalMm <= 7.0) return 52.0;  // 6mm
            if (focalMm <= 10.0) return 36.0; // 8mm
            return 26.0;                      // 12mm+
        }

        public static double ParseIrDistanceMeters(string? irDistance)
        {
            if (string.IsNullOrWhiteSpace(irDistance))
                return 30.0;

            var match = SingleNumberRegex.Match(irDistance);
            if (match.Success && TryParseDouble(match.Groups[1].Value, out var meters))
                return Math.Clamp(meters, 0.0, 200.0);

            return 30.0;
        }

        /// <summary>
        /// CameraSpecs içinde watt alanı bulunmadığı için güvenli PoE watt sezgisel tablosu.
        /// </summary>
        public static double EstimatePoEWatts(CameraSpecs specs, string? productName = null)
        {
            if (specs is null || !specs.IsPoE)
                return 0.0;

            var ir = ParseIrDistanceMeters(specs.IRDistance);
            var combined = $"{specs.CameraType} {specs.Resolution} {productName}".ToLowerInvariant();

            if (ir >= 50.0 || combined.Contains("ptz") || combined.Contains("speed dome"))
                return 18.0;

            if (specs.HasColorVu || specs.HasAudio || combined.Contains("4k") || combined.Contains("8mp") || combined.Contains("8 mp"))
                return 10.0;

            return 7.0;
        }

        public static int RecommendNvrChannels(int cameraCount)
        {
            if (cameraCount <= 0) return 0;
            if (cameraCount <= 4) return 4;
            if (cameraCount <= 8) return 8;
            if (cameraCount <= 16) return 16;
            if (cameraCount <= 32) return 32;
            return ((cameraCount + 31) / 32) * 32;
        }

        public static string RecommendSwitchHint(int poeCameraCount, double requiredBudgetWatts)
        {
            if (poeCameraCount <= 0 || requiredBudgetWatts <= 0.0)
                return "PoE switch gerekmiyor";

            if (poeCameraCount <= 4 && requiredBudgetWatts <= 60.0)
                return "4+2 Port PoE Switch (min. 60W)";
            if (poeCameraCount <= 8 && requiredBudgetWatts <= 120.0)
                return "8+2 Port PoE Switch (min. 120W)";
            if (poeCameraCount <= 16 && requiredBudgetWatts <= 250.0)
                return "16+2 Port PoE Switch (min. 250W)";
            return "24+2 Port PoE Switch (min. 370W) veya çoklu switch";
        }

        public static SitePlanCalculationResult Calculate(SitePlanDocument document)
        {
            if (document is null)
                throw new ArgumentNullException(nameof(document));

            var result = new SitePlanCalculationResult
            {
                DisclaimerText = DefaultDisclaimer
            };

            var nodes = document.Nodes ?? new List<SitePlanNode>();
            var cameras = nodes.Where(n => n.Kind == SitePlanNodeKind.Camera).ToList();
            var hubs = nodes.Where(n => n.Kind is SitePlanNodeKind.Nvr or SitePlanNodeKind.Switch).ToList();
            var nodeById = nodes.Where(n => !string.IsNullOrWhiteSpace(n.Id))
                                .GroupBy(n => n.Id, StringComparer.Ordinal)
                                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

            result.TotalCameras = cameras.Count;
            result.RecommendedNvrChannels = RecommendNvrChannels(cameras.Count);

            var isCalibrated = document.MetersPerPixel > 0.000001 && !double.IsNaN(document.MetersPerPixel) && !double.IsInfinity(document.MetersPerPixel);
            if (!isCalibrated)
            {
                result.Warnings.Add("Ölçek kalibre edilmedi. Kablo metrajı için 'Ölçek Çiz' aracıyla bilinen bir duvar uzunluğunu girin.");
            }

            if (cameras.Count > 0 && hubs.Count == 0)
            {
                result.Warnings.Add("Planda NVR veya PoE Switch düğümü yok. Kablo rotası hesaplanamadı.");
            }

            var verticalDropPerCam = Math.Max(0.0, document.VerticalDropMetersPerCamera);
            var slackPercent = Math.Clamp(document.CableSlackPercent, 0.0, 100.0);

            double totalPoE = 0.0;
            int poeCount = 0;
            double total2D = 0.0;
            double totalVertical = 0.0;

            var recalculatedSegments = new List<SitePlanCableSegment>();

            foreach (var cam in cameras)
            {
                if (cam.IsPoE && cam.PoeWatts > 0.0)
                {
                    totalPoE += cam.PoeWatts;
                    poeCount++;
                }

                SitePlanNode? targetHub = null;
                if (!string.IsNullOrWhiteSpace(cam.TargetHubId) &&
                    nodeById.TryGetValue(cam.TargetHubId, out var explicitHub) &&
                    explicitHub.Kind is SitePlanNodeKind.Nvr or SitePlanNodeKind.Switch)
                {
                    targetHub = explicitHub;
                }
                else if (hubs.Count > 0)
                {
                    targetHub = hubs
                        .OrderBy(h => Math.Abs(h.XPx - cam.XPx) + Math.Abs(h.YPx - cam.YPx))
                        .First();
                }

                if (targetHub is null)
                {
                    result.Warnings.Add($"'{cam.Label}' için hedef NVR/Switch bulunamadı.");
                    result.CameraCableMetersByNodeId[cam.Id] = 0.0;
                    continue;
                }

                double pathPx = 0.0;
                var prevX = targetHub.XPx;
                var prevY = targetHub.YPx;

                if (cam.CableWaypointIds is { Count: > 0 })
                {
                    foreach (var wpId in cam.CableWaypointIds)
                    {
                        if (nodeById.TryGetValue(wpId, out var wp))
                        {
                            pathPx += Math.Abs(wp.XPx - prevX) + Math.Abs(wp.YPx - prevY);
                            prevX = wp.XPx;
                            prevY = wp.YPx;
                        }
                    }
                }

                pathPx += Math.Abs(cam.XPx - prevX) + Math.Abs(cam.YPx - prevY);

                var segMeters2D = isCalibrated ? Math.Round(pathPx * document.MetersPerPixel, 2) : 0.0;
                recalculatedSegments.Add(new SitePlanCableSegment
                {
                    FromId = targetHub.Id,
                    ToId = cam.Id,
                    ManhattanMeters2D = segMeters2D
                });

                total2D += segMeters2D;
                totalVertical += verticalDropPerCam;
                var camWithSlack = (segMeters2D + verticalDropPerCam) * (1.0 + (slackPercent / 100.0));
                result.CameraCableMetersByNodeId[cam.Id] = isCalibrated ? Math.Round(camWithSlack, 1) : 0.0;
            }

            document.CableSegments = recalculatedSegments;

            result.TotalPoEWatts = Math.Round(totalPoE, 1);
            result.RecommendedPoeBudgetWatts = totalPoE > 0.0 ? Math.Ceiling(totalPoE * 1.20) : 0.0;
            result.RecommendedSwitchHint = RecommendSwitchHint(poeCount, result.RecommendedPoeBudgetWatts);
            result.TotalCable2DMeters = Math.Round(total2D, 1);
            result.TotalVerticalDropMeters = Math.Round(totalVertical, 1);
            result.TotalCableWithSlackMeters = isCalibrated && cameras.Count > 0
                ? Math.Ceiling((total2D + totalVertical) * (1.0 + (slackPercent / 100.0)))
                : 0.0;

            // BOM satırları oluştur
            foreach (var group in cameras.GroupBy(c => new { c.ProductId, Name = string.IsNullOrWhiteSpace(c.Label) ? "IP Kamera" : c.Label.Trim() }))
            {
                var sample = group.First();
                var specsNote = $"FOV {sample.FovDeg:0}° | IR {sample.IrDistanceM:0}m | {(sample.IsPoE ? $"PoE {sample.PoeWatts:0.#}W" : "Adaptörlü")}";
                result.BomLines.Add(new SitePlanBomLine
                {
                    LineType = "Camera",
                    ProductId = group.Key.ProductId,
                    Title = group.Key.Name,
                    Unit = "Adet",
                    Quantity = group.Count(),
                    Notes = specsNote
                });
            }

            if (result.RecommendedNvrChannels > 0)
            {
                var nvrNode = hubs.FirstOrDefault(h => h.Kind == SitePlanNodeKind.Nvr);
                result.BomLines.Add(new SitePlanBomLine
                {
                    LineType = "Nvr",
                    ProductId = nvrNode?.ProductId,
                    Title = nvrNode is not null && !string.IsNullOrWhiteSpace(nvrNode.Label)
                        ? nvrNode.Label
                        : $"{result.RecommendedNvrChannels} Kanal NVR Kayıt Cihazı",
                    Unit = "Adet",
                    Quantity = 1,
                    Notes = $"{result.TotalCameras} kamera için önerilen kanal: {result.RecommendedNvrChannels}"
                });
            }

            if (poeCount > 0 && result.RecommendedPoeBudgetWatts > 0.0)
            {
                var switchNode = hubs.FirstOrDefault(h => h.Kind == SitePlanNodeKind.Switch);
                result.BomLines.Add(new SitePlanBomLine
                {
                    LineType = "Switch",
                    ProductId = switchNode?.ProductId,
                    Title = switchNode is not null && !string.IsNullOrWhiteSpace(switchNode.Label)
                        ? switchNode.Label
                        : result.RecommendedSwitchHint,
                    Unit = "Adet",
                    Quantity = 1,
                    Notes = $"Toplam PoE: {result.TotalPoEWatts:0.#}W (+%20 pay = {result.RecommendedPoeBudgetWatts:0}W)"
                });
            }

            if (result.TotalCableWithSlackMeters > 0.0)
            {
                result.BomLines.Add(new SitePlanBomLine
                {
                    LineType = "Cable",
                    Title = "Cat6 UTP Ağ Kablosu",
                    Unit = "Metre",
                    Quantity = result.TotalCableWithSlackMeters,
                    Notes = $"Yatay {result.TotalCable2DMeters:0.#}m + dikey iniş {result.TotalVerticalDropMeters:0.#}m + %{slackPercent:0} pay"
                });
            }

            return result;
        }

        public static async Task<List<SitePlanCatalogItem>> BuildCatalogAsync(
            IDbContextFactory<AppDbContext> dbFactory,
            CancellationToken cancellationToken = default)
        {
            if (dbFactory is null)
                throw new ArgumentNullException(nameof(dbFactory));

            await using var context = await dbFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var products = await context.Products
                .AsNoTracking()
                .Where(p => !p.IsDeleted &&
                            (p.ProductCategoryType == ProductCategoryType.Camera ||
                             p.ProductCategoryType == ProductCategoryType.Security ||
                             p.ProductCategoryType == ProductCategoryType.Network))
                .OrderBy(p => p.ProductName)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var catalog = new List<SitePlanCatalogItem>(products.Count);

            foreach (var product in products)
            {
                try
                {
                    var nameLower = $"{product.ProductName} {product.SKU} {product.ModelName}".ToLowerInvariant();
                    SitePlanNodeKind? kind = null;

                    if (product.Specifications is CameraSpecs)
                    {
                        kind = SitePlanNodeKind.Camera;
                    }
                    else if (nameLower.Contains("nvr") || nameLower.Contains("dvr") || nameLower.Contains("xvr") || nameLower.Contains("kayıt"))
                    {
                        kind = SitePlanNodeKind.Nvr;
                    }
                    else if (nameLower.Contains("switch") || nameLower.Contains("poe switch"))
                    {
                        kind = SitePlanNodeKind.Switch;
                    }
                    else if (product.ProductCategoryType == ProductCategoryType.Camera ||
                             nameLower.Contains("kamera") || nameLower.Contains("camera") ||
                             nameLower.Contains("bullet") || nameLower.Contains("turret") ||
                             nameLower.Contains("dome") || nameLower.Contains("ptz"))
                    {
                        kind = SitePlanNodeKind.Camera;
                    }

                    if (kind is null) continue;

                    var item = new SitePlanCatalogItem
                    {
                        ProductId = product.Id,
                        Name = product.ProductName,
                        Sku = product.SKU,
                        Kind = kind.Value,
                        SalePrice = product.SalePrice
                    };

                    if (product.Specifications is CameraSpecs camSpecs)
                    {
                        item.LensLabel = camSpecs.LensType;
                        item.ResolutionLabel = camSpecs.Resolution;
                        item.FovDeg = ParseLensToFovDegrees(camSpecs.LensType);
                        item.IrDistanceM = ParseIrDistanceMeters(camSpecs.IRDistance);
                        item.IsPoE = camSpecs.IsPoE;
                        item.HasAudio = camSpecs.HasAudio;
                        item.HasColorVu = camSpecs.HasColorVu;
                        item.PoeWatts = EstimatePoEWatts(camSpecs, product.ProductName);
                    }
                    else if (kind == SitePlanNodeKind.Camera)
                    {
                        item.FovDeg = ParseLensToFovDegrees(product.ProductName);
                        item.IrDistanceM = 30.0;
                        item.IsPoE = nameLower.Contains("poe");
                        item.PoeWatts = item.IsPoE ? 7.0 : 0.0;
                    }
                    else
                    {
                        item.IsPoE = false;
                        item.PoeWatts = 0.0;
                    }

                    catalog.Add(item);
                }
                catch
                {
                    // Bozuk/eksik teknik özellik tekil ürünü atla, kataloğu düşürme
                }
            }

            return catalog;
        }

        private static bool TryParseDouble(string raw, out double value)
        {
            var normalized = raw.Trim().Replace(',', '.');
            return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
