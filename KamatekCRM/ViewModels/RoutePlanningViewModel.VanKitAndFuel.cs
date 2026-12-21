using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su4b-u10-route-van-kit-fuel-vm
    public partial class RoutePlanningViewModel
    {
        public ObservableCollection<VehicleKitShortageDto> VanKitShortages { get; } = new();
        public ObservableCollection<RouteFuelAnomalyRowDto> FuelAnomalies { get; } = new();

        [ObservableProperty] private string _newKitProductIdText = string.Empty;
        [ObservableProperty] private string _newKitMinQtyText = "2";
        [ObservableProperty] private string? _vanKitStatusMessage;

        public bool HasVanKitShortages => VanKitShortages.Count > 0;
        public bool HasFuelAnomalies => FuelAnomalies.Count > 0;

        [RelayCommand]
        private async Task EvaluateVanKitAsync()
        {
            if (SelectedSourceWarehouse is null || SelectedVehicleWarehouse is null)
            {
                await LoadPickListWarehousesAsync();
            }
            if (SelectedSourceWarehouse is null || SelectedVehicleWarehouse is null)
            {
                VanKitStatusMessage = "Kaynak ve araç deposu seçilmelidir.";
                return;
            }

            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.EvaluateVehicleKitShortagesAsync(SelectedSourceWarehouse.Id, SelectedVehicleWarehouse.Id);
            VanKitShortages.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var s in res.Value)
                    VanKitShortages.Add(s);
                VanKitStatusMessage = $"{VanKitShortages.Count} çanta kalemi kontrol edildi.";
            }
            OnPropertyChanged(nameof(HasVanKitShortages));

            var fuel = await svc.GetRouteFuelAnomalyReportAsync(30);
            FuelAnomalies.Clear();
            if (fuel.IsSuccess && fuel.Value is not null)
            {
                foreach (var f in fuel.Value)
                    FuelAnomalies.Add(f);
            }
            OnPropertyChanged(nameof(HasFuelAnomalies));
        }

        [RelayCommand]
        private async Task AddVanKitTemplateItemAsync()
        {
            if (!int.TryParse(NewKitProductIdText.Trim(), out var productId) || productId <= 0
                || !int.TryParse(NewKitMinQtyText.Trim(), out var minQty) || minQty <= 0)
            {
                VanKitStatusMessage = "Geçerli ürün ID ve min adet (>0) girin.";
                return;
            }

            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.SaveKitTemplateItemAsync("Standart Çanta", productId, minQty, Environment.UserName);
            if (res.IsSuccess)
            {
                NewKitProductIdText = string.Empty;
                VanKitStatusMessage = "Standart çanta şablonu güncellendi.";
                await EvaluateVanKitAsync();
            }
            else
            {
                VanKitStatusMessage = res.Error;
            }
        }

        [RelayCommand]
        private async Task ReplenishVanKitAsync()
        {
            if (SelectedSourceWarehouse is null || SelectedVehicleWarehouse is null)
            {
                VanKitStatusMessage = "Kaynak ve araç deposu seçilmelidir.";
                return;
            }

            var svc = App.ServiceProvider?.GetService<IVanKitAndFuelService>();
            if (svc is null) return;

            var res = await svc.ReplenishVehicleKitAsync(SelectedSourceWarehouse.Id, SelectedVehicleWarehouse.Id, Environment.UserName);
            if (res.IsSuccess)
            {
                VanKitStatusMessage = $"Araç çantasına {res.Value} adet transfer edildi.";
                _toastService?.ShowSuccess(VanKitStatusMessage);
                await EvaluateVanKitAsync();
            }
            else
            {
                VanKitStatusMessage = res.Error;
            }
        }
    }
}
