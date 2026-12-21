using System;
using System.Collections.Generic;
using System.Linq;
using KamatekCrm.Services.SitePlan;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.Services.Geometry
{
    public enum GeometryCalculationSource
    {
        PlanCoordinates,
        TopologyParametric,
        FallbackLegacy
    }

    public enum GeometryPowerMode
    {
        PoE2Pair,
        PoE4Pair,
        Dc12V
    }

    public enum GeometryCablePreset
    {
        Cat6Awg23Copper,
        Cat5eAwg24Copper,
        Power2x075,
        Power2x100
    }

    public enum VideoCodecMode
    {
        H265,
        H264
    }

    public enum StorageRaidMode
    {
        None,
        Raid1,
        Raid5
    }

    public enum PoeClassKind
    {
        None,
        Af8023,
        At8023,
        BtType3,
        BtType4
    }

    public sealed record SiteTopologyGraph
    {
        public IReadOnlyList<ScopeNode> RootNodes { get; init; } = Array.Empty<ScopeNode>();
        public SitePlanDocument? PlanDocument { get; init; }
        public double VerticalDropPerCameraM { get; init; } = 3.5;
        public double FloorHeightM { get; init; } = 3.0;
        public double AvgFlatInternalRunM { get; init; } = 10.0;
        public double RiserDistancePerFloorM { get; init; } = 4.0;
        public double WastePercent { get; init; } = 15.0;
        public double SourceVoltageV { get; init; } = 48.0;
        public GeometryPowerMode PowerMode { get; init; } = GeometryPowerMode.PoE2Pair;
        public GeometryCablePreset CablePreset { get; init; } = GeometryCablePreset.Cat6Awg23Copper;
        public int StorageDays { get; init; } = 30;
        public VideoCodecMode Codec { get; init; } = VideoCodecMode.H265;
        public double MotionDutyRatio { get; init; } = 1.0;
        public StorageRaidMode RaidMode { get; init; } = StorageRaidMode.None;
        public double DefaultCameraWatts { get; init; } = 7.0;
        public double DefaultCameraBitrateMbpsH265 { get; init; } = 4.0; // 4MP varsayılan
        public int LegacyBlocks { get; init; } = 1;
        public int LegacyFloors { get; init; } = 5;
        public int LegacyFlats { get; init; } = 20;
    }

    public sealed record VoltageDropResult(
        double OneWayMeters,
        double Watts,
        double SourceVoltageV,
        double EffectiveConductorAreaMm2,
        double CurrentAmps,
        double DeltaVolts,
        double EndVoltageV,
        double SafeFloorVoltageV,
        PoeClassKind PoeClass,
        double PoePseWatts,
        bool ExceedsEthernet100m,
        bool BelowSafeVoltageFloor,
        string CopperNote,
        IReadOnlyList<string> Warnings);

    public sealed record NvrStorageResult(
        int Channels,
        int StorageDays,
        VideoCodecMode Codec,
        double EffectiveBitrateMbpsPerChannel,
        double MotionDutyRatio,
        double RawStorageTB,
        double UsableDiskRequirementTB,
        int RecommendedSingleDriveSizeTB,
        int RequiredBayCount,
        int TotalRawCapacityTB,
        StorageRaidMode RaidMode,
        string SummaryLabel);

    public sealed record SiteGeometryResult(
        GeometryCalculationSource CalculationSource,
        string SourceDisplayLabel,
        int BlockCount,
        int FloorCount,
        int FlatCount,
        int TotalDeviceCount,
        int TotalCameraCount,
        int RecommendedSwitchCount,
        int RecommendedPsuCount,
        int RecommendedCableMeters,
        double WorstCaseOneWayMeters,
        VoltageDropResult WorstCaseVoltageDrop,
        NvrStorageResult Storage,
        IReadOnlyList<string> Warnings);

    /// <summary>
    /// Saf C# (sıfır WPF / WebView2 bağımlılığı) saha geometrisi, PoE/12V ΔV ve NVR/RAID motoru.
    /// İkili mod: PlanCoordinates (SP1 SitePlanCalculator yeniden kullanılır) ve TopologyParametric (ScopeNode çarpan zinciri).
    /// </summary>
    // @anchor: pure-site-geometry-engine-sp2a
    public static class SiteGeometryEngine
    {
        public const double CopperResistivityOhmMm2PerM = 0.0172;
        public const double FilesystemUsableFactor = 0.91;
        public const string CopperAssumptionNote = "Saf bakır (~20°C) varsayımı; CCA/alüminyum kabloda gerilim düşümü belirgin artar.";

        private static readonly int[] CommercialDriveSizesTB = { 1, 2, 4, 6, 8, 10, 12, 16, 18, 20 };

        public static SiteGeometryResult Evaluate(SiteTopologyGraph? graph)
        {
            var g = graph ?? new SiteTopologyGraph();
            double wastePct = ClampFinite(g.WastePercent, 0.0, 100.0);
            double wasteMultiplier = 1.0 + wastePct / 100.0;
            double verticalDrop = ClampFinite(g.VerticalDropPerCameraM, 0.0, 50.0);
            double floorHeight = ClampFinite(g.FloorHeightM, 1.0, 20.0);
            double flatRun = ClampFinite(g.AvgFlatInternalRunM, 0.0, 100.0);
            double riserPerFloor = ClampFinite(g.RiserDistancePerFloorM, 0.0, 50.0);
            double defaultWatts = ClampFinite(g.DefaultCameraWatts, 0.0, 90.0);

            // MOD 1: PlanCoordinates — SP1 SitePlanCalculator yeniden kullanılır (sıfır kopya matematik)
            if (g.PlanDocument?.Nodes is { Count: > 0 })
            {
                var planCalc = SitePlanCalculator.Calculate(g.PlanDocument);
                int cameraCount = planCalc.TotalCameras;
                double cableMeters = planCalc.TotalCableWithSlackMeters;
                double worstOneWay = planCalc.CameraCableMetersByNodeId.Count > 0
                    ? planCalc.CameraCableMetersByNodeId.Values.Max()
                    : 0.0;

                double worstWatts = g.PlanDocument.Nodes
                    .Where(n => n.Kind == SitePlanNodeKind.Camera && n.IsPoE)
                    .Select(n => ClampFinite(n.PoeWatts, 0.0, 90.0))
                    .DefaultIfEmpty(defaultWatts)
                    .Max();

                var vd = CalculateVoltageDrop(
                    worstOneWay,
                    worstWatts,
                    g.SourceVoltageV,
                    g.PowerMode,
                    g.CablePreset);

                var storage = CalculateStorage(
                    cameraCount,
                    g.StorageDays,
                    g.Codec,
                    g.DefaultCameraBitrateMbpsH265,
                    g.MotionDutyRatio,
                    g.RaidMode);

                var warnings = new List<string>(planCalc.Warnings);
                warnings.AddRange(vd.Warnings);

                int switchCount = cameraCount <= 0
                    ? 0
                    : Math.Max(1, (int)Math.Ceiling(cameraCount / 8.0));
                int psuCount = g.PowerMode == GeometryPowerMode.Dc12V && cameraCount > 0
                    ? Math.Max(1, (int)Math.Ceiling(cameraCount / 8.0))
                    : (cameraCount > 0 ? 1 : 0);

                return new SiteGeometryResult(
                    CalculationSource: GeometryCalculationSource.PlanCoordinates,
                    SourceDisplayLabel: $"Kat Planı Geometri + Dikey İniş + %{wastePct:0.#} fire",
                    BlockCount: Math.Max(1, g.LegacyBlocks),
                    FloorCount: Math.Max(1, g.LegacyFloors),
                    FlatCount: Math.Max(0, g.LegacyFlats),
                    TotalDeviceCount: g.PlanDocument.Nodes.Count,
                    TotalCameraCount: cameraCount,
                    RecommendedSwitchCount: switchCount,
                    RecommendedPsuCount: psuCount,
                    RecommendedCableMeters: (int)Math.Ceiling(Math.Max(0.0, cableMeters)),
                    WorstCaseOneWayMeters: Math.Round(worstOneWay, 2),
                    WorstCaseVoltageDrop: vd,
                    Storage: storage,
                    Warnings: warnings);
            }

            // MOD 2: TopologyParametric — ScopeNode hiyerarşisi + kümülatif Multiplier zinciri
            if (g.RootNodes is { Count: > 0 })
            {
                var flattened = FlattenTopology(g.RootNodes);
                bool hasMeaningfulTopology = flattened.TotalDevices > 0 || flattened.FlatCount > 0 || flattened.FloorCount > 0;

                if (hasMeaningfulTopology)
                {
                    int effectiveFlats = Math.Max(0, flattened.FlatCount);
                    int effectiveFloors = Math.Max(0, flattened.FloorCount);
                    int effectiveBlocks = Math.Max(1, flattened.BlockCount);
                    int cameraCount = Math.Max(0, flattened.CameraCount);
                    int totalDevices = Math.Max(0, flattened.TotalDevices);

                    // Topoloji tabanlı gerçek hat uzunluğu:
                    // Daire içi yatay + kat dikey kolon + kamera/cihaz dikey iniş + ortak alan/giriş/bahçe payı
                    double rawMeters =
                        (effectiveFlats * flatRun) +
                        (effectiveFloors * (floorHeight + riserPerFloor)) +
                        (cameraCount * verticalDrop) +
                        (flattened.OutdoorZoneCount * 15.0);

                    if (rawMeters <= 0.0 && totalDevices > 0)
                    {
                        rawMeters = totalDevices * (flatRun * 0.5 + verticalDrop);
                    }

                    double totalWithWaste = rawMeters * wasteMultiplier;
                    int cableMeters = (int)Math.Ceiling(Math.Max(0.0, totalWithWaste));

                    // En kötü tek yönlü hat tahmini (en derin kat + dikey iniş + ortalama iç hat)
                    double worstOneWay = Math.Max(
                        0.0,
                        (flattened.MaxDepth * floorHeight) + riserPerFloor + flatRun + verticalDrop);

                    if (totalDevices == 0 && effectiveFlats == 0)
                        worstOneWay = 0.0;

                    int switchCount = Math.Max(
                        effectiveBlocks,
                        totalDevices > 0
                            ? (int)Math.Ceiling(Math.Max(totalDevices, effectiveFlats) / 8.0)
                            : (effectiveFlats > 0 ? (int)Math.Ceiling(effectiveFlats / 4.0) : 0));

                    int psuCount = totalDevices > 0 || effectiveFlats > 0
                        ? Math.Max(1, (int)Math.Ceiling(Math.Max(totalDevices, effectiveFlats) / 16.0))
                        : 0;

                    var vd = CalculateVoltageDrop(
                        worstOneWay,
                        cameraCount > 0 ? defaultWatts : 0.0,
                        g.SourceVoltageV,
                        g.PowerMode,
                        g.CablePreset);

                    var storage = CalculateStorage(
                        cameraCount,
                        g.StorageDays,
                        g.Codec,
                        g.DefaultCameraBitrateMbpsH265,
                        g.MotionDutyRatio,
                        g.RaidMode);

                    return new SiteGeometryResult(
                        CalculationSource: GeometryCalculationSource.TopologyParametric,
                        SourceDisplayLabel: $"ScopeNode Topoloji (Çarpanlı) + %{wastePct:0.#} fire",
                        BlockCount: effectiveBlocks,
                        FloorCount: effectiveFloors,
                        FlatCount: effectiveFlats,
                        TotalDeviceCount: totalDevices,
                        TotalCameraCount: cameraCount,
                        RecommendedSwitchCount: switchCount,
                        RecommendedPsuCount: psuCount,
                        RecommendedCableMeters: cableMeters,
                        WorstCaseOneWayMeters: Math.Round(worstOneWay, 2),
                        WorstCaseVoltageDrop: vd,
                        Storage: storage,
                        Warnings: vd.Warnings);
                }
            }

            // MOD 3: Boş / geçersiz girişte güvenli FallbackLegacy (0 cihaz varsa 0m, çökme yok)
            int lBlocks = Math.Max(0, g.LegacyBlocks);
            int lFloors = Math.Max(0, g.LegacyFloors);
            int lFlats = Math.Max(0, g.LegacyFlats);
            bool allEmpty = lBlocks == 0 && lFloors == 0 && lFlats == 0;

            int legacyCable = allEmpty
                ? 0
                : (int)Math.Ceiling((lBlocks * lFloors * 14 + lFlats * 18) * wasteMultiplier);
            int legacySwitch = allEmpty ? 0 : Math.Max(1, (int)Math.Ceiling(lFlats / 4.0));
            int legacyPsu = allEmpty ? 0 : Math.Max(1, (int)Math.Ceiling(lFlats / 16.0));
            double legacyOneWay = allEmpty ? 0.0 : (lFloors * floorHeight) + flatRun;

            var legacyVd = CalculateVoltageDrop(
                legacyOneWay,
                allEmpty ? 0.0 : defaultWatts,
                g.SourceVoltageV,
                g.PowerMode,
                g.CablePreset);

            var legacyStorage = CalculateStorage(
                0,
                g.StorageDays,
                g.Codec,
                g.DefaultCameraBitrateMbpsH265,
                g.MotionDutyRatio,
                g.RaidMode);

            return new SiteGeometryResult(
                CalculationSource: GeometryCalculationSource.FallbackLegacy,
                SourceDisplayLabel: $"Tahmini (Sabit Varsayım) + %{wastePct:0.#} fire",
                BlockCount: lBlocks,
                FloorCount: lFloors,
                FlatCount: lFlats,
                TotalDeviceCount: 0,
                TotalCameraCount: 0,
                RecommendedSwitchCount: legacySwitch,
                RecommendedPsuCount: legacyPsu,
                RecommendedCableMeters: legacyCable,
                WorstCaseOneWayMeters: Math.Round(legacyOneWay, 2),
                WorstCaseVoltageDrop: legacyVd,
                Storage: legacyStorage,
                Warnings: legacyVd.Warnings);
        }

        public static VoltageDropResult CalculateVoltageDrop(
            double oneWayMeters,
            double watts,
            double sourceVoltageV,
            GeometryPowerMode powerMode,
            GeometryCablePreset cablePreset)
        {
            double lengthM = ClampFinite(oneWayMeters, 0.0, 2000.0);
            double powerW = ClampFinite(watts, 0.0, 200.0);
            double sourceV = ClampFinite(sourceVoltageV, 5.0, 60.0);
            if (powerMode == GeometryPowerMode.Dc12V && sourceV > 24.0)
                sourceV = 12.0;

            double areaMm2 = GetEffectiveConductorAreaMm2(powerMode, cablePreset);
            double currentA = sourceV > 0.0 ? powerW / sourceV : 0.0;
            double deltaV = areaMm2 > 0.0
                ? (2.0 * currentA * CopperResistivityOhmMm2PerM * lengthM) / areaMm2
                : 0.0;
            double endV = Math.Max(0.0, sourceV - deltaV);

            var (poeClass, pseWatts) = ClassifyPoe(powerMode, powerW);
            double safeFloor = powerMode switch
            {
                GeometryPowerMode.Dc12V => 10.8,
                _ => poeClass switch
                {
                    PoeClassKind.Af8023 => 37.0,
                    PoeClassKind.At8023 => 42.5,
                    PoeClassKind.BtType3 => 42.5,
                    PoeClassKind.BtType4 => 42.5,
                    _ => 37.0
                }
            };

            bool exceeds100m = powerMode != GeometryPowerMode.Dc12V && lengthM > 100.0;
            bool belowFloor = powerW > 0.0 && lengthM > 0.0 && endV < safeFloor;

            var warnings = new List<string>();
            if (exceeds100m)
            {
                warnings.Add($"Hat uzunluğu ({lengthM:0.#} m) Ethernet/PoE standart 100 m sınırını aşıyor.");
            }
            if (belowFloor)
            {
                warnings.Add($"Uç gerilimi ({endV:0.00} V) güvenli minimum eşiğin ({safeFloor:0.#} V) altında.");
            }

            return new VoltageDropResult(
                OneWayMeters: Math.Round(lengthM, 2),
                Watts: Math.Round(powerW, 2),
                SourceVoltageV: Math.Round(sourceV, 2),
                EffectiveConductorAreaMm2: Math.Round(areaMm2, 3),
                CurrentAmps: Math.Round(currentA, 4),
                DeltaVolts: Math.Round(deltaV, 3),
                EndVoltageV: Math.Round(endV, 3),
                SafeFloorVoltageV: safeFloor,
                PoeClass: poeClass,
                PoePseWatts: pseWatts,
                ExceedsEthernet100m: exceeds100m,
                BelowSafeVoltageFloor: belowFloor,
                CopperNote: CopperAssumptionNote,
                Warnings: warnings);
        }

        public static NvrStorageResult CalculateStorage(
            int channels,
            int storageDays,
            VideoCodecMode codec,
            double bitrateMbpsH265,
            double motionDutyRatio = 1.0,
            StorageRaidMode raidMode = StorageRaidMode.None)
        {
            int ch = Math.Max(0, channels);
            int days = Math.Max(0, storageDays);
            double duty = ClampFinite(motionDutyRatio, 0.05, 1.0);
            double baseMbps = ClampFinite(bitrateMbpsH265, 0.2, 50.0);
            double effectiveMbps = codec == VideoCodecMode.H264 ? baseMbps * 1.8 : baseMbps;

            // Ondalık TB (1 TB = 10^12 byte — disk üreticisi standardı)
            double bytesPerSecondPerCh = (effectiveMbps * 1_000_000.0) / 8.0;
            double totalBytes = bytesPerSecondPerCh * ch * days * 86_400.0 * duty;
            double rawTB = totalBytes / 1_000_000_000_000.0;
            double usableReqTB = rawTB > 0.0 ? rawTB / FilesystemUsableFactor : 0.0;

            if (usableReqTB <= 0.0)
            {
                return new NvrStorageResult(ch, days, codec, Math.Round(effectiveMbps, 2), duty, 0, 0, 0, 0, 0, raidMode, "Depolama gerekmiyor");
            }

            int driveSize = PickCommercialDriveSize(usableReqTB, raidMode);
            int bays;
            switch (raidMode)
            {
                case StorageRaidMode.Raid1:
                    bays = 2;
                    while ((driveSize * (bays / 2)) < usableReqTB && bays < 16)
                    {
                        bays += 2;
                    }
                    break;
                case StorageRaidMode.Raid5:
                    bays = 3;
                    while ((driveSize * (bays - 1)) < usableReqTB && bays < 16)
                    {
                        bays++;
                    }
                    break;
                default:
                    bays = Math.Max(1, (int)Math.Ceiling(usableReqTB / driveSize));
                    break;
            }

            int totalRawCapTB = driveSize * bays;
            string raidText = raidMode switch
            {
                StorageRaidMode.Raid1 => "RAID 1",
                StorageRaidMode.Raid5 => "RAID 5",
                _ => "RAID Yok"
            };
            string summary = $"{bays} × {driveSize} TB ({totalRawCapTB} TB ham, {raidText})";

            return new NvrStorageResult(
                Channels: ch,
                StorageDays: days,
                Codec: codec,
                EffectiveBitrateMbpsPerChannel: Math.Round(effectiveMbps, 2),
                MotionDutyRatio: Math.Round(duty, 2),
                RawStorageTB: Math.Round(rawTB, 3),
                UsableDiskRequirementTB: Math.Round(usableReqTB, 3),
                RecommendedSingleDriveSizeTB: driveSize,
                RequiredBayCount: bays,
                TotalRawCapacityTB: totalRawCapTB,
                RaidMode: raidMode,
                SummaryLabel: summary);
        }

        public static double GetPresetH265BitrateMbps(string? resolutionLabel)
        {
            if (string.IsNullOrWhiteSpace(resolutionLabel)) return 4.0;
            var s = resolutionLabel.ToLowerInvariant();
            if (s.Contains("8mp") || s.Contains("8 mp") || s.Contains("4k")) return 7.0;
            if (s.Contains("5mp") || s.Contains("5 mp")) return 5.0;
            if (s.Contains("4mp") || s.Contains("4 mp")) return 4.0;
            if (s.Contains("2mp") || s.Contains("2 mp") || s.Contains("1080")) return 2.0;
            return 4.0;
        }

        private static double GetEffectiveConductorAreaMm2(GeometryPowerMode powerMode, GeometryCablePreset preset)
        {
            if (powerMode == GeometryPowerMode.Dc12V)
            {
                return preset switch
                {
                    GeometryCablePreset.Power2x100 => 1.0,
                    _ => 0.75
                };
            }

            double singleConductor = preset == GeometryCablePreset.Cat5eAwg24Copper ? 0.205 : 0.258;
            int conductorsPerLeg = powerMode == GeometryPowerMode.PoE4Pair ? 4 : 2;
            return singleConductor * conductorsPerLeg;
        }

        private static (PoeClassKind Kind, double PseWatts) ClassifyPoe(GeometryPowerMode mode, double pdWatts)
        {
            if (mode == GeometryPowerMode.Dc12V || pdWatts <= 0.0)
                return (PoeClassKind.None, 0.0);

            if (pdWatts <= 12.95) return (PoeClassKind.Af8023, 15.4);
            if (pdWatts <= 25.5) return (PoeClassKind.At8023, 30.0);
            if (pdWatts <= 51.0) return (PoeClassKind.BtType3, 60.0);
            return (PoeClassKind.BtType4, 90.0);
        }

        private static int PickCommercialDriveSize(double usableReqTB, StorageRaidMode raidMode)
        {
            if (raidMode == StorageRaidMode.Raid5)
            {
                double perDataDisk = usableReqTB / 2.0;
                return CommercialDriveSizesTB.FirstOrDefault(s => s >= perDataDisk) is > 0 and var found5
                    ? found5
                    : CommercialDriveSizesTB[^1];
            }

            return CommercialDriveSizesTB.FirstOrDefault(s => s >= usableReqTB) is > 0 and var found
                ? found
                : CommercialDriveSizesTB[^1];
        }

        private static FlattenedTopology FlattenTopology(IReadOnlyList<ScopeNode> roots)
        {
            int blocks = 0, floors = 0, flats = 0, outdoor = 0, cameras = 0, devices = 0, maxDepth = 0;

            void Walk(ScopeNode node, int cumulativeMultiplier, int depth)
            {
                if (node == null) return;
                int mult = Math.Max(1, node.Multiplier);
                int effectiveMult = safeMultiply(cumulativeMultiplier, mult);
                if (depth > maxDepth) maxDepth = depth;

                switch (node.Type)
                {
                    case NodeType.Block:
                        blocks += effectiveMult;
                        break;
                    case NodeType.Floor:
                        floors += effectiveMult;
                        break;
                    case NodeType.Flat:
                        flats += effectiveMult;
                        break;
                    case NodeType.Entrance:
                    case NodeType.Garden:
                    case NodeType.Parking:
                    case NodeType.Zone:
                    case NodeType.CommonArea:
                        outdoor += effectiveMult;
                        break;
                }

                if (node.Items != null)
                {
                    foreach (var item in node.Items)
                    {
                        if (item == null || item.IsOptional) continue;
                        int qty = Math.Max(0, item.Quantity);
                        if (qty == 0) continue;

                        int scaledQty = safeMultiply(qty, effectiveMult);
                        devices += scaledQty;

                        var lowerName = (item.Name ?? string.Empty).ToLowerInvariant();
                        if (lowerName.Contains("kamera") || lowerName.Contains("camera") ||
                            lowerName.Contains("dome") || lowerName.Contains("bullet") ||
                            lowerName.Contains("ptz") || lowerName.Contains("ip cam"))
                        {
                            cameras += scaledQty;
                        }
                    }
                }

                if (node.Children != null)
                {
                    foreach (var child in node.Children)
                    {
                        Walk(child, effectiveMult, depth + 1);
                    }
                }
            }

            foreach (var root in roots)
            {
                Walk(root, 1, 0);
            }

            return new FlattenedTopology(blocks, floors, flats, outdoor, cameras, devices, maxDepth);
        }

        private static int safeMultiply(int a, int b)
        {
            long res = (long)a * b;
            return res > int.MaxValue ? int.MaxValue : (int)Math.Max(0, res);
        }

        private static double ClampFinite(double value, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return min;
            return Math.Clamp(value, min, max);
        }

        private readonly record struct FlattenedTopology(
            int BlockCount,
            int FloorCount,
            int FlatCount,
            int OutdoorZoneCount,
            int CameraCount,
            int TotalDevices,
            int MaxDepth);
    }
}
