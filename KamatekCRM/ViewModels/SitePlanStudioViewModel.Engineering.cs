using System;
using System.Collections.Generic;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services.Geometry;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// SP2B: SitePlanStudioViewModel PoE/ΔV ve NVR Depolama/RAID mühendislik paneli.
    /// </summary>
    // @anchor: sp2b-siteplan-engineering-panel
    public partial class SitePlanStudioViewModel
    {
        public IReadOnlyList<GeometryPowerMode> PowerModeOptions { get; } =
            new[] { GeometryPowerMode.PoE2Pair, GeometryPowerMode.PoE4Pair, GeometryPowerMode.Dc12V };

        public IReadOnlyList<GeometryCablePreset> CablePresetOptions { get; } =
            new[] { GeometryCablePreset.Cat6Awg23Copper, GeometryCablePreset.Cat5eAwg24Copper, GeometryCablePreset.Power2x075, GeometryCablePreset.Power2x100 };

        public IReadOnlyList<VideoCodecMode> CodecOptions { get; } =
            new[] { VideoCodecMode.H265, VideoCodecMode.H264 };

        public IReadOnlyList<StorageRaidMode> RaidOptions { get; } =
            new[] { StorageRaidMode.None, StorageRaidMode.Raid1, StorageRaidMode.Raid5 };

        [ObservableProperty]
        private bool _isEngineeringPanelOpen;

        [ObservableProperty]
        private GeometryPowerMode _selectedPowerMode = GeometryPowerMode.PoE2Pair;

        [ObservableProperty]
        private GeometryCablePreset _selectedCablePreset = GeometryCablePreset.Cat6Awg23Copper;

        [ObservableProperty]
        private VideoCodecMode _selectedCodec = VideoCodecMode.H265;

        [ObservableProperty]
        private int _storageDays = 30;

        [ObservableProperty]
        private int _motionDutyPercent = 100;

        [ObservableProperty]
        private StorageRaidMode _selectedRaidMode = StorageRaidMode.None;

        [ObservableProperty]
        private double _worstCaseOneWayMeters;

        [ObservableProperty]
        private double _worstCaseDeltaVolts;

        [ObservableProperty]
        private double _worstCaseEndVoltageV = 48.0;

        [ObservableProperty]
        private bool _hasVoltageWarning;

        [ObservableProperty]
        private string _engineeringPoeBadge = "PoE / ΔV: -";

        [ObservableProperty]
        private string _engineeringStorageSummary = "NVR Depolama: -";

        [ObservableProperty]
        private string _engineeringCopperNote = SiteGeometryEngine.CopperAssumptionNote;

        [RelayCommand]
        private void ToggleEngineeringPanel() => IsEngineeringPanelOpen = !IsEngineeringPanelOpen;

        partial void OnSelectedPowerModeChanged(GeometryPowerMode value) => RecalculateEngineering();
        partial void OnSelectedCablePresetChanged(GeometryCablePreset value) => RecalculateEngineering();
        partial void OnSelectedCodecChanged(VideoCodecMode value) => RecalculateEngineering();
        partial void OnStorageDaysChanged(int value) => RecalculateEngineering();
        partial void OnMotionDutyPercentChanged(int value) => RecalculateEngineering();
        partial void OnSelectedRaidModeChanged(StorageRaidMode value) => RecalculateEngineering();

        private void RecalculateEngineering()
        {
            var duty = Math.Clamp(MotionDutyPercent, 5, 100) / 100.0;
            var sourceV = SelectedPowerMode == GeometryPowerMode.Dc12V ? 12.0 : 48.0;

            var geo = SiteGeometryEngine.Evaluate(new SiteTopologyGraph
            {
                PlanDocument = Document,
                VerticalDropPerCameraM = VerticalDropMetersPerCamera,
                WastePercent = CableSlackPercent,
                SourceVoltageV = sourceV,
                PowerMode = SelectedPowerMode,
                CablePreset = SelectedCablePreset,
                StorageDays = Math.Max(1, StorageDays),
                Codec = SelectedCodec,
                MotionDutyRatio = duty,
                RaidMode = SelectedRaidMode
            });

            WorstCaseOneWayMeters = geo.WorstCaseOneWayMeters;
            WorstCaseDeltaVolts = geo.WorstCaseVoltageDrop.DeltaVolts;
            WorstCaseEndVoltageV = geo.WorstCaseVoltageDrop.EndVoltageV;
            HasVoltageWarning = geo.WorstCaseVoltageDrop.ExceedsEthernet100m || geo.WorstCaseVoltageDrop.BelowSafeVoltageFloor;

            EngineeringPoeBadge = geo.WorstCaseVoltageDrop.ExceedsEthernet100m
                ? $"UYARI >100m ({geo.WorstCaseOneWayMeters:0.#}m) • ΔV {geo.WorstCaseVoltageDrop.DeltaVolts:0.00}V • Uç {geo.WorstCaseVoltageDrop.EndVoltageV:0.0}V"
                : $"En uzun: {geo.WorstCaseOneWayMeters:0.#}m • ΔV {geo.WorstCaseVoltageDrop.DeltaVolts:0.00}V • Uç {geo.WorstCaseVoltageDrop.EndVoltageV:0.0}V ({geo.WorstCaseVoltageDrop.PoeClass})";

            EngineeringStorageSummary = $"NVR: {geo.Storage.RawStorageTB:0.00} TB ham → {geo.Storage.SummaryLabel}";
            EngineeringCopperNote = geo.WorstCaseVoltageDrop.CopperNote;
        }
    }
}
