using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su3b-u03-product-bundles-serial360-vm
    public partial class ProductViewModel
    {
        public ObservableCollection<SerialLifecycleEventDto> SerialTimelineEvents { get; } = new();
        public ObservableCollection<BundleItemViewDto> BundleItems { get; } = new();

        [ObservableProperty] private string _serialSearchText = string.Empty;
        [ObservableProperty] private string? _serialSearchStatus;
        [ObservableProperty] private string _newBundleChildIdText = string.Empty;
        [ObservableProperty] private string _newBundleQtyText = "1";
        [ObservableProperty] private string? _bundleStatusMessage;

        public bool HasSerialTimelineEvents => SerialTimelineEvents.Count > 0;
        public bool HasBundleItems => BundleItems.Count > 0;

        [RelayCommand]
        private async Task TraceSerialLifecycleAsync()
        {
            var svc = App.ServiceProvider?.GetService<IInventoryIntelligenceService>();
            if (svc is null) return;

            var res = await svc.TraceSerialOrLotLifecycleAsync(SerialSearchText);
            SerialTimelineEvents.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var e in res.Value)
                    SerialTimelineEvents.Add(e);
                SerialSearchStatus = $"{SerialTimelineEvents.Count} yaşam döngüsü olayı bulundu.";
            }
            else
            {
                SerialSearchStatus = res.Error ?? "Kayıt bulunamadı.";
            }
            OnPropertyChanged(nameof(HasSerialTimelineEvents));
        }

        [RelayCommand]
        private async Task LoadSelectedProductBundleAsync()
        {
            if (SelectedProduct is null) return;
            var svc = App.ServiceProvider?.GetService<IInventoryIntelligenceService>();
            if (svc is null) return;

            var res = await svc.GetBundleRecipeAsync(SelectedProduct.Id);
            BundleItems.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var b in res.Value)
                    BundleItems.Add(b);
            }
            OnPropertyChanged(nameof(HasBundleItems));
        }

        [RelayCommand]
        private async Task AddBundleComponentAsync()
        {
            if (SelectedProduct is null)
            {
                BundleStatusMessage = "Önce bir ana ürün seçin.";
                return;
            }
            if (!int.TryParse(NewBundleChildIdText.Trim(), out var childId) || childId <= 0
                || !decimal.TryParse(NewBundleQtyText.Trim().Replace(',', '.'), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var qty) || qty <= 0m)
            {
                BundleStatusMessage = "Geçerli alt ürün ID ve miktar (>0) girin.";
                return;
            }

            var svc = App.ServiceProvider?.GetService<IInventoryIntelligenceService>();
            if (svc is null) return;

            var inputs = BundleItems.Select(b => new BundleItemInputDto(b.ChildProductId, b.Quantity)).ToList();
            inputs.Add(new BundleItemInputDto(childId, qty));

            var res = await svc.SaveBundleRecipeAsync(SelectedProduct.Id, inputs, Environment.UserName);
            if (res.IsSuccess)
            {
                NewBundleChildIdText = string.Empty;
                NewBundleQtyText = "1";
                BundleStatusMessage = "Kit reçetesi kaydedildi.";
                await LoadSelectedProductBundleAsync();
            }
            else
            {
                BundleStatusMessage = res.Error;
            }
        }
    }
}
