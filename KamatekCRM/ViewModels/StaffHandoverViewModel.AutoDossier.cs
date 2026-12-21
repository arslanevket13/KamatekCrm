using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su2b-u08-staff-handover-auto-dossier
    public partial class StaffHandoverViewModel
    {
        public ObservableCollection<TechnicianDurationCalibrationDto> DurationCalibrations { get; } = new();
        public ObservableCollection<LossPreventionAlertDto> LossPreventionAlerts { get; } = new();

        [ObservableProperty]
        private ShiftHandoverDossierDto? _shiftDossier;

        [ObservableProperty]
        private bool _isRadarBusy;

        [ObservableProperty]
        private string? _radarStatusMessage;

        public bool HasShiftDossier => ShiftDossier is not null;
        public bool HasDurationCalibrations => DurationCalibrations.Count > 0;
        public bool HasLossPreventionAlerts => LossPreventionAlerts.Count > 0;

        [RelayCommand]
        private async Task LoadOperationsRadarAsync()
        {
            if (IsRadarBusy) return;
            var svc = App.ServiceProvider?.GetService<IOperationsRadarService>();
            if (svc is null)
            {
                _toastService.ShowError("Operasyon radarı servisi bulunamadı.");
                return;
            }

            try
            {
                IsRadarBusy = true;

                var dossier = await svc.BuildShiftHandoverDossierAsync();
                if (dossier.IsSuccess && dossier.Value is not null)
                {
                    ShiftDossier = dossier.Value;
                    OnPropertyChanged(nameof(HasShiftDossier));
                }

                var calib = await svc.GetTechnicianDurationCalibrationAsync(90);
                DurationCalibrations.Clear();
                if (calib.IsSuccess && calib.Value is not null)
                {
                    foreach (var c in calib.Value)
                        DurationCalibrations.Add(c);
                }
                OnPropertyChanged(nameof(HasDurationCalibrations));

                var radar = await svc.GetLossPreventionRadarAsync(14);
                LossPreventionAlerts.Clear();
                if (radar.IsSuccess && radar.Value is not null)
                {
                    foreach (var a in radar.Value)
                        LossPreventionAlerts.Add(a);
                    RadarStatusMessage = $"{LossPreventionAlerts.Count} güvenlik kaydı listelendi.";
                }
                else
                {
                    RadarStatusMessage = radar.Error;
                }
                OnPropertyChanged(nameof(HasLossPreventionAlerts));
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Radar hatası: {ex.Message}");
            }
            finally
            {
                IsRadarBusy = false;
            }
        }

        [RelayCommand]
        private void CopyShiftDossier()
        {
            if (ShiftDossier is null || string.IsNullOrWhiteSpace(ShiftDossier.SummaryText))
            {
                _toastService.ShowWarning("Önce devir dosyasını yükleyin.");
                return;
            }

            Clipboard.SetText(ShiftDossier.SummaryText);
            _toastService.ShowSuccess("Vardiya devir özeti panoya kopyalandı.");
        }
    }
}
