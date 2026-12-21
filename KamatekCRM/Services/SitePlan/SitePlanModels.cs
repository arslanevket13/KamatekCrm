using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace KamatekCrm.Services.SitePlan
{
    public enum SitePlanNodeKind
    {
        Camera = 0,
        Nvr = 1,
        Switch = 2
    }

    public sealed class SitePlanDocument
    {
        public int SchemaVersion { get; set; } = 1;
        public string Title { get; set; } = "Kat Planı Ön Keşif";
        public string? ProjectOrQuoteId { get; set; }
        public int ImageWidthPx { get; set; }
        public int ImageHeightPx { get; set; }
        public double MetersPerPixel { get; set; }
        public double VerticalDropMetersPerCamera { get; set; } = 3.5;
        public double CableSlackPercent { get; set; } = 15.0;
        public string CeilingNotes { get; set; } = string.Empty;
        public string? BackgroundImageDataUrl { get; set; }
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<SitePlanNode> Nodes { get; set; } = new();
        public List<SitePlanCableSegment> CableSegments { get; set; } = new();
    }

    public sealed class SitePlanNode
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public SitePlanNodeKind Kind { get; set; } = SitePlanNodeKind.Camera;
        public int? ProductId { get; set; }
        public string Label { get; set; } = "Kamera";
        public double XPx { get; set; }
        public double YPx { get; set; }
        public double RotationDeg { get; set; }
        public double FovDeg { get; set; } = 90.0;
        public double IrDistanceM { get; set; } = 30.0;
        public double PoeWatts { get; set; } = 7.0;
        public bool IsPoE { get; set; } = true;
        public bool HasAudio { get; set; }
        public bool HasColorVu { get; set; }
        public string? LensLabel { get; set; }
        public string? ResolutionLabel { get; set; }
        public string? TargetHubId { get; set; }
        public List<string> CableWaypointIds { get; set; } = new();
    }

    public sealed class SitePlanCableSegment
    {
        public string FromId { get; set; } = string.Empty;
        public string ToId { get; set; } = string.Empty;
        public double ManhattanMeters2D { get; set; }
    }

    public sealed class SitePlanCatalogItem
    {
        public int ProductId { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Sku { get; set; } = string.Empty;
        public SitePlanNodeKind Kind { get; set; } = SitePlanNodeKind.Camera;
        public decimal SalePrice { get; set; }
        public string LensLabel { get; set; } = string.Empty;
        public string ResolutionLabel { get; set; } = string.Empty;
        public double FovDeg { get; set; } = 90.0;
        public double IrDistanceM { get; set; } = 30.0;
        public double PoeWatts { get; set; } = 7.0;
        public bool IsPoE { get; set; } = true;
        public bool HasAudio { get; set; }
        public bool HasColorVu { get; set; }
    }

    public sealed class SitePlanBomLine
    {
        public string LineType { get; set; } = string.Empty; // Camera | Nvr | Switch | Cable
        public int? ProductId { get; set; }
        public string Title { get; set; } = string.Empty;
        public string Unit { get; set; } = "Adet";
        public double Quantity { get; set; }
        public decimal SuggestedUnitPrice { get; set; }
        public string Notes { get; set; } = string.Empty;
    }

    public sealed class SitePlanCalculationResult
    {
        public int TotalCameras { get; set; }
        public int RecommendedNvrChannels { get; set; }
        public double TotalPoEWatts { get; set; }
        public double RecommendedPoeBudgetWatts { get; set; }
        public string RecommendedSwitchHint { get; set; } = string.Empty;
        public double TotalCable2DMeters { get; set; }
        public double TotalVerticalDropMeters { get; set; }
        public double TotalCableWithSlackMeters { get; set; }
        public List<string> Warnings { get; set; } = new();
        public List<SitePlanBomLine> BomLines { get; set; } = new();
        public Dictionary<string, double> CameraCableMetersByNodeId { get; set; } = new(StringComparer.Ordinal);
        public string DisclaimerText { get; set; } = SitePlanCalculator.DefaultDisclaimer;
    }

    public sealed class SitePlanPdfModel
    {
        public string Title { get; set; } = "Kat Planı ve Kamera Yerleşim Teklif Eki";
        public string ProjectLabel { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string PreparedBy { get; set; } = string.Empty;
        public DateTime GeneratedAtUtc { get; set; } = DateTime.UtcNow;
        public string? PlanPngFilePath { get; set; }
        public string? PlanPngBase64 { get; set; }
        public SitePlanDocument Document { get; set; } = new();
        public SitePlanCalculationResult Calculation { get; set; } = new();
        public string CeilingNotes { get; set; } = string.Empty;
    }

    public interface ISitePlanPdfService
    {
        void GenerateSitePlanProposalPdf(SitePlanPdfModel model, string filePath);
    }

    public sealed class SitePlanTransferPayload
    {
        public string? QuoteContextKey { get; set; }
        public string? TargetNodeLabel { get; set; }
        public SitePlanDocument Document { get; set; } = new();
        public SitePlanCalculationResult Calculation { get; set; } = new();
        public string? ExportedPngPath { get; set; }
        public string? ExportedPdfPath { get; set; }
    }

    public sealed class SitePlanLaunchContext
    {
        public string PlanKey { get; set; } = "draft-default";
        public string Title { get; set; } = "Kat Planı Ön Keşif";
        public string? CustomerName { get; set; }
        public string? ProjectLabel { get; set; }
        public string? QuoteContextKey { get; set; }
        public string? TargetNodeLabel { get; set; }
        public Action<SitePlanTransferPayload>? OnTransferToQuote { get; set; }
    }
}
