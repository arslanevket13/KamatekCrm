using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su2b-u06-customer-detail-nba
    public partial class CustomerDetailViewModel
    {
        public ObservableCollection<CustomerNbaItemDto> NextBestActions { get; } = new();

        [ObservableProperty]
        private bool _hasNextBestActions;

        [RelayCommand]
        private async Task LoadNextBestActionsAsync()
        {
            if (_customerId <= 0) return;
            var svc = App.ServiceProvider?.GetService<ICustomerIntelligenceService>();
            if (svc is null) return;

            try
            {
                var res = await svc.GetCustomerNextBestActionsAsync(_customerId);
                NextBestActions.Clear();
                if (res.IsSuccess && res.Value is not null)
                {
                    foreach (var item in res.Value.Take(3))
                        NextBestActions.Add(item);
                }
                HasNextBestActions = NextBestActions.Count > 0;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Müşteri NBA önerileri yüklenemedi.");
            }
        }

        [RelayCommand]
        private void ExecuteNextBestActionWhatsApp(CustomerNbaItemDto? item)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.SuggestedMessageText)) return;
            var quickMsg = App.ServiceProvider?.GetService<IQuickMessageTemplateService>();
            if (quickMsg is null) return;

            try
            {
                var url = quickMsg.BuildWhatsAppUrl(null, item.SuggestedMessageText);
                if (!string.IsNullOrWhiteSpace(url))
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }
    }
}
