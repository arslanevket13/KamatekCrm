using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su2b-u01-direct-sales-smart-pos
    public partial class DirectSalesViewModel
    {
        public ObservableCollection<CrossSellSuggestionDto> CrossSellSuggestions { get; } = new();

        [ObservableProperty]
        private string? _lastSalePriceHintText;

        [ObservableProperty]
        private string _whatsAppReceiptPhoneInput = string.Empty;

        public bool HasLastSalePriceHint => !string.IsNullOrWhiteSpace(LastSalePriceHintText);
        public bool HasCrossSellSuggestions => CrossSellSuggestions.Count > 0;
        public bool CanSendLastReceiptWhatsApp => _lastCompletedOrder is not null;

        partial void OnLastSalePriceHintTextChanged(string? value)
            => OnPropertyChanged(nameof(HasLastSalePriceHint));

        [RelayCommand]
        private async Task RefreshSmartPosSuggestionsAsync()
        {
            var svc = App.ServiceProvider?.GetService<ISmartPosIntelligenceService>();
            if (svc is null) return;

            try
            {
                var cartIds = CartItems.Select(c => c.ProductId).Where(id => id > 0).Distinct().ToList();
                var res = await svc.GetCrossSellSuggestionsAsync(cartIds, 5);
                CrossSellSuggestions.Clear();
                if (res.IsSuccess && res.Value is not null)
                {
                    foreach (var s in res.Value)
                        CrossSellSuggestions.Add(s);
                }
                OnPropertyChanged(nameof(HasCrossSellSuggestions));

                if (SelectedCustomer is { Id: > 0 } && cartIds.Count > 0)
                {
                    var hint = await svc.GetLastSalePriceHintAsync(SelectedCustomer.Id, cartIds[^1]);
                    LastSalePriceHintText = hint.IsSuccess && hint.Value is not null
                        ? $"Son Satış: {hint.Value.LastUnitPrice:N2} ₺ ({hint.Value.LastSaleDateLocal:dd.MM.yyyy})"
                        : null;
                }
                else
                {
                    LastSalePriceHintText = null;
                }

                OnPropertyChanged(nameof(CanSendLastReceiptWhatsApp));
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "SmartPOS önerileri yenilenemedi.");
            }
        }

        [RelayCommand]
        private void SendLastReceiptWhatsApp()
        {
            if (_lastCompletedOrder is null)
            {
                _toastService.ShowWarning("Gönderilecek tamamlanmış satış bulunamadı.");
                return;
            }

            var quickMsg = App.ServiceProvider?.GetService<IQuickMessageTemplateService>();
            if (quickMsg is null)
            {
                _toastService.ShowError("WhatsApp servisi bulunamadı.");
                return;
            }

            try
            {
                var phone = string.IsNullOrWhiteSpace(WhatsAppReceiptPhoneInput)
                    ? SelectedCustomer?.PhoneNumber
                    : WhatsAppReceiptPhoneInput.Trim();

                var dto = new SalesOrderReceiptShareDto(
                    _lastCompletedOrder.OrderNumber,
                    _lastCompletedOrder.Date.ToLocalTime(),
                    _lastCompletedOrder.CustomerName,
                    _lastCompletedOrder.TotalAmount,
                    _lastCompletedOrder.PaymentMethod,
                    _lastCompletedOrder.Items
                        .Select(i => new DigitalReceiptLineDto(i.ProductName, i.Quantity, i.LineTotal))
                        .ToList());

                var built = PosReceiptWhatsAppBuilder.Build(dto, phone, quickMsg, _personalDataProtection);
                if (built.UsedClipboardFallback)
                {
                    Clipboard.SetText(built.FullMessage);
                    _toastService.ShowInfo("Fiş metni uzun olduğu için panoya kopyalandı; WhatsApp'ta yapıştırın.");
                }
                else if (built.UsedCompactMode)
                {
                    _toastService.ShowInfo("Uzun fiş nedeniyle kompakt WhatsApp mesajı açılıyor.");
                }

                Process.Start(new ProcessStartInfo(built.WhatsAppUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp fişi açılamadı: {ex.Message}");
            }
        }
    }
}
