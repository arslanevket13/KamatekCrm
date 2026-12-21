using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su2b-u06-customers-churn
    public partial class CustomersViewModel
    {
        public ObservableCollection<ChurnRiskCustomerDto> ChurnRiskCustomers { get; } = new();

        [ObservableProperty]
        private bool _isChurnPanelOpen;

        [ObservableProperty]
        private bool _isChurnBusy;

        public bool HasChurnRiskCustomers => ChurnRiskCustomers.Count > 0;

        [RelayCommand]
        private async Task ToggleChurnPanelAsync()
        {
            if (IsChurnPanelOpen)
            {
                IsChurnPanelOpen = false;
                return;
            }

            IsChurnPanelOpen = true;
            await LoadChurnRiskCustomersAsync();
        }

        [RelayCommand]
        private async Task LoadChurnRiskCustomersAsync()
        {
            if (IsChurnBusy) return;
            var svc = App.ServiceProvider?.GetService<ICustomerIntelligenceService>();
            if (svc is null) return;

            try
            {
                IsChurnBusy = true;
                var res = await svc.GetChurnRiskCustomersAsync(180, 50);
                ChurnRiskCustomers.Clear();
                if (res.IsSuccess && res.Value is not null)
                {
                    foreach (var c in res.Value)
                        ChurnRiskCustomers.Add(c);
                }
                OnPropertyChanged(nameof(HasChurnRiskCustomers));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Kayıp riski yüklenemedi: {ex.Message}");
            }
            finally
            {
                IsChurnBusy = false;
            }
        }

        [RelayCommand]
        private void SendChurnWinBackWhatsApp(ChurnRiskCustomerDto? customer)
        {
            if (customer is null) return;
            var quickMsg = App.ServiceProvider?.GetService<IQuickMessageTemplateService>();
            if (quickMsg is null) return;

            try
            {
                var url = quickMsg.BuildWhatsAppUrl(null, customer.WinBackMessageText);
                if (!string.IsNullOrWhiteSpace(url))
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }
    }
}
