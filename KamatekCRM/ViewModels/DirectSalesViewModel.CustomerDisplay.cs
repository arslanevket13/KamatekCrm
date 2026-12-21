using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using KamatekCrm.Views;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// DirectSalesViewModel müşteri ekranı (2. monitör) ve QR ödeme köprüsü.
    /// Mevcut constructor ve test mock'ları korunur.
    /// </summary>
    // @anchor: direct-sales-customer-display-h1b
    public partial class DirectSalesViewModel
    {
        private ICustomerDisplayService? _customerDisplayService;
        private CustomerDisplayWindow? _customerDisplayWindow;
        private ICommand? _toggleCustomerDisplayCommand;
        private ICommand? _showCustomerQrCommand;

        public ICommand ToggleCustomerDisplayCommand =>
            _toggleCustomerDisplayCommand ??= new RelayCommand(ToggleCustomerDisplay);

        public ICommand ShowCustomerQrCommand =>
            _showCustomerQrCommand ??= new RelayCommand(PushCustomerPaymentQr);

        private ICustomerDisplayService? ResolveCustomerDisplayService()
        {
            if (_customerDisplayService != null) return _customerDisplayService;
            _customerDisplayService = App.ServiceProvider?.GetService<ICustomerDisplayService>();
            return _customerDisplayService;
        }

        private void ToggleCustomerDisplay()
        {
            var service = ResolveCustomerDisplayService();
            if (service == null) return;

            if (_customerDisplayWindow != null && _customerDisplayWindow.IsLoaded)
            {
                _customerDisplayWindow.Close();
                _customerDisplayWindow = null;
                return;
            }

            PushCartToCustomerDisplay();

            var window = new CustomerDisplayWindow(service);
            window.Closed += (_, _) => _customerDisplayWindow = null;
            _customerDisplayWindow = window;
            window.Show(); // Non-modal (0 ShowDialog)
        }

        public void PushCartToCustomerDisplay()
        {
            var service = ResolveCustomerDisplayService();
            if (service == null) return;

            var items = (CartItems ?? Enumerable.Empty<PosCartItem>())
                .Select(i => new CustomerDisplayLineItem(
                    i.ProductName,
                    i.Quantity,
                    i.UnitPrice,
                    i.DiscountAmount,
                    i.LineTotal))
                .ToList();

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                service.UpdateCart(items, SubTotal, DiscountTotal, GrandTotal);
            }
            else
            {
                dispatcher.BeginInvoke(() => service.UpdateCart(items, SubTotal, DiscountTotal, GrandTotal));
            }
        }

        public void PushCustomerPaymentQr()
        {
            var service = ResolveCustomerDisplayService();
            if (service == null) return;

            service.ShowPaymentQr(GrandTotal);
            if (_customerDisplayWindow == null || !_customerDisplayWindow.IsLoaded)
            {
                ToggleCustomerDisplay();
            }
        }

        public void PushCustomerThankYou(decimal paidTotal)
        {
            var service = ResolveCustomerDisplayService();
            service?.ShowThankYou(paidTotal);
        }

        public IReadOnlyList<ExplainWhyFormulaStep> BuildCartExplainSteps()
        {
            return new List<ExplainWhyFormulaStep>
            {
                new("Sepet Ara Toplamı", $"{CartItemCount} adet kalem toplamı", $"{SubTotal:N2} ₺"),
                new("Toplam İndirim", "Satır bazlı indirimler toplamı", $"-{DiscountTotal:N2} ₺"),
                new("KDV Tutarı", "Hesaplanan vergi toplamı", $"{TaxTotal:N2} ₺"),
                new("Genel Toplam", "Ara Toplam - İndirim + KDV", $"{GrandTotal:N2} ₺")
            };
        }
    }
}
