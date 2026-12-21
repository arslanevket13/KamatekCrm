using FluentAssertions;
using KamatekCrm.Services.Geometry;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Xunit;

namespace KamatekCrm.Tests.Geometry
{
    public class SiteGeometryEngineTests
    {
        [Fact]
        public void Evaluate_EmptyGraph_ReturnsZeroWithoutCrash()
        {
            var result = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                LegacyBlocks = 0,
                LegacyFloors = 0,
                LegacyFlats = 0
            });

            result.CalculationSource.Should().Be(GeometryCalculationSource.FallbackLegacy);
            result.RecommendedCableMeters.Should().Be(0);
            result.TotalCameraCount.Should().Be(0);
        }

        [Fact]
        public void CalculateVoltageDrop_ClassifiesPoeAfAndAt()
        {
            var af = SiteGeometryEngine.CalculateVoltageDrop(30, 7.0, 48.0, GeometryPowerMode.PoE2Pair, GeometryCablePreset.Cat6Awg23Copper);
            af.PoeClass.Should().Be(PoeClassKind.Af8023);
            af.PoePseWatts.Should().Be(15.4);
            af.BelowSafeVoltageFloor.Should().BeFalse();

            var at = SiteGeometryEngine.CalculateVoltageDrop(30, 20.0, 48.0, GeometryPowerMode.PoE2Pair, GeometryCablePreset.Cat6Awg23Copper);
            at.PoeClass.Should().Be(PoeClassKind.At8023);
            at.PoePseWatts.Should().Be(30.0);
        }

        [Fact]
        public void Evaluate_ThreeFloorsTwoFlats_UsesTopologyParametricMode()
        {
            var block = new ScopeNode { Name = "A Blok", Type = NodeType.Block };
            for (int f = 1; f <= 3; f++)
            {
                var floor = block.AddChild($"Kat {f}", NodeType.Floor);
                floor.AddChild("Daire 1", NodeType.Flat);
                floor.AddChild("Daire 2", NodeType.Flat);
            }

            var result = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                RootNodes = new[] { block },
                WastePercent = 15
            });

            result.CalculationSource.Should().Be(GeometryCalculationSource.TopologyParametric);
            result.BlockCount.Should().Be(1);
            result.FloorCount.Should().Be(3);
            result.FlatCount.Should().Be(6);
            result.RecommendedCableMeters.Should().BeGreaterThan(0);
            result.SourceDisplayLabel.Should().Contain("ScopeNode Topoloji");
        }

        [Fact]
        public void Evaluate_TypicalFlatMultiplier40_ScalesCamerasTo80()
        {
            var typicalFlat = new ScopeNode { Name = "Tip Daire", Type = NodeType.Flat, Multiplier = 40 };
            typicalFlat.Items.Add(new ScopeNodeItem { Name = "4MP IP Kamera", Quantity = 2 });

            var result = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                RootNodes = new[] { typicalFlat }
            });

            result.CalculationSource.Should().Be(GeometryCalculationSource.TopologyParametric);
            result.FlatCount.Should().Be(40);
            result.TotalCameraCount.Should().Be(80);
            result.TotalDeviceCount.Should().Be(80);
        }

        [Fact]
        public void CalculateVoltageDrop_Detects100mLimitAnd2PairVs4PairDifference()
        {
            var twoPair = SiteGeometryEngine.CalculateVoltageDrop(120, 25.0, 48.0, GeometryPowerMode.PoE2Pair, GeometryCablePreset.Cat6Awg23Copper);
            var fourPair = SiteGeometryEngine.CalculateVoltageDrop(120, 25.0, 48.0, GeometryPowerMode.PoE4Pair, GeometryCablePreset.Cat6Awg23Copper);
            var dc12 = SiteGeometryEngine.CalculateVoltageDrop(50, 12.0, 12.0, GeometryPowerMode.Dc12V, GeometryCablePreset.Power2x075);

            twoPair.ExceedsEthernet100m.Should().BeTrue();
            fourPair.DeltaVolts.Should().BeLessThan(twoPair.DeltaVolts);
            dc12.BelowSafeVoltageFloor.Should().BeTrue();
        }

        [Fact]
        public void CalculateStorage_H265_4MP_8Ch_30Days_AndRaidSizing()
        {
            var none = SiteGeometryEngine.CalculateStorage(8, 30, VideoCodecMode.H265, 4.0, 1.0, StorageRaidMode.None);
            var raid1 = SiteGeometryEngine.CalculateStorage(8, 30, VideoCodecMode.H265, 4.0, 1.0, StorageRaidMode.Raid1);
            var raid5 = SiteGeometryEngine.CalculateStorage(8, 30, VideoCodecMode.H265, 4.0, 1.0, StorageRaidMode.Raid5);

            none.RawStorageTB.Should().BeApproximately(10.368, 0.01);
            raid1.RequiredBayCount.Should().BeGreaterThanOrEqualTo(2);
            raid5.RequiredBayCount.Should().BeGreaterThanOrEqualTo(3);
            raid5.TotalRawCapacityTB.Should().BeGreaterThan(none.TotalRawCapacityTB);
        }

        [Fact]
        public void Evaluate_NegativeAndNaNInputs_DoNotThrow()
        {
            var result = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                WastePercent = double.NaN,
                VerticalDropPerCameraM = -10,
                SourceVoltageV = double.PositiveInfinity,
                MotionDutyRatio = -5,
                StorageDays = -3,
                LegacyBlocks = -1,
                LegacyFloors = -2,
                LegacyFlats = -3
            });

            result.RecommendedCableMeters.Should().BeGreaterThanOrEqualTo(0);
            double.IsNaN(result.WorstCaseVoltageDrop.DeltaVolts).Should().BeFalse();
        }
    }
}
