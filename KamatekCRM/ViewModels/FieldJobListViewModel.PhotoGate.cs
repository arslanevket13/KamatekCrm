using System;
using System.Globalization;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su4b-u10-field-job-photo-gate-vm
    public partial class FieldJobListViewModel
    {
        [ObservableProperty] private FieldJobDisplayItem? _photoGateBlockedJob;
        [ObservableProperty] private string _photoGateWarningText = string.Empty;
        [ObservableProperty] private string _photoGateOverrideReason = string.Empty;
        [ObservableProperty] private string _fuelExpenseInputText = string.Empty;
        [ObservableProperty] private bool _isPhotoGateWarningOpen;

        [RelayCommand]
        private async Task CheckPhotoGateForJobAsync(FieldJobDisplayItem? job)
        {
            if (job is null) return;
            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.CheckCompletionPhotoGateAsync(job.Id);
            if (res.IsSuccess && res.Value is not null)
            {
                if (!res.Value.IsGatePassed)
                {
                    PhotoGateBlockedJob = job;
                    PhotoGateWarningText = res.Value.Message;
                    IsPhotoGateWarningOpen = true;
                }
                else
                {
                    IsPhotoGateWarningOpen = false;
                    _toastService?.ShowSuccess("Fotoğraf Kapısı", res.Value.Message);
                }
            }
        }

        [RelayCommand]
        private async Task SubmitPhotoGateOverrideAsync()
        {
            if (PhotoGateBlockedJob is null) return;
            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.RecordPhotoGateOverrideAsync(PhotoGateBlockedJob.Id, PhotoGateOverrideReason, Environment.UserName);
            if (res.IsSuccess)
            {
                PhotoGateOverrideReason = string.Empty;
                IsPhotoGateWarningOpen = false;
                _toastService?.ShowWarning("İstisna Kaydedildi", "Fotoğraf kapısı gerekçeyle aşıldı (PHOTO_GATE_OVERRIDE).");
            }
            else
            {
                _toastService?.ShowError("İstisna Hatası", res.Error ?? "Gerekçe yetersiz.");
            }
        }

        [RelayCommand]
        private async Task SaveFuelExpenseForJobAsync(FieldJobDisplayItem? job)
        {
            var target = job ?? PhotoGateBlockedJob;
            if (target is null)
            {
                _toastService?.ShowWarning("Yakıt", "Önce bir iş seçin.");
                return;
            }
            if (!decimal.TryParse(FuelExpenseInputText.Trim().Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var amount) || amount < 0m)
            {
                _toastService?.ShowWarning("Yakıt", "Geçerli yakıt tutarı girin.");
                return;
            }

            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.RecordJobFuelExpenseAsync(target.Id, amount, Environment.UserName);
            if (res.IsSuccess)
            {
                FuelExpenseInputText = string.Empty;
                _toastService?.ShowSuccess("Yakıt Kaydedildi", $"#{target.Id}: {amount:N2} ₺");
            }
            else
            {
                _toastService?.ShowError("Yakıt Hatası", res.Error ?? "Kaydedilemedi.");
            }
        }
    }
}
