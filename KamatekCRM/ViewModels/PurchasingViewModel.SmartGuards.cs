using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su1b-u04-purchasing-smart-guards-vm
    public partial class PurchasingViewModel
    {
        public ObservableCollection<ReplenishmentSupplierGroupDto> ReplenishmentGroups { get; } = new();

        [ObservableProperty]
        private bool _isReplenishmentOpen;

        [ObservableProperty]
        private bool _isReplenishmentBusy;

        [ObservableProperty]
        private string? _duplicateInvoiceWarningMessage;

        public bool HasDuplicateInvoiceWarning => !string.IsNullOrWhiteSpace(DuplicateInvoiceWarningMessage);
        public bool HasReplenishmentGroups => ReplenishmentGroups.Count > 0;

        partial void OnDuplicateInvoiceWarningMessageChanged(string? value)
            => OnPropertyChanged(nameof(HasDuplicateInvoiceWarning));

        [RelayCommand]
        private async Task ToggleReplenishmentCartAsync()
        {
            if (IsReplenishmentOpen)
            {
                IsReplenishmentOpen = false;
                return;
            }

            IsReplenishmentOpen = true;
            await LoadReplenishmentPreviewAsync();
        }

        [RelayCommand]
        private async Task LoadReplenishmentPreviewAsync()
        {
            if (IsReplenishmentBusy) return;
            var svc = App.ServiceProvider?.GetService<ISmartPurchasingGuardService>();
            if (svc is null) return;

            try
            {
                IsReplenishmentBusy = true;
                var res = await svc.GetConsolidatedReplenishmentPreviewAsync();
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "İkmal listesi hesaplanamadı.");
                    return;
                }

                ReplenishmentGroups.Clear();
                foreach (var g in res.Value)
                    ReplenishmentGroups.Add(g);
                OnPropertyChanged(nameof(HasReplenishmentGroups));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"İkmal hatası: {ex.Message}");
            }
            finally
            {
                IsReplenishmentBusy = false;
            }
        }
    }
}
