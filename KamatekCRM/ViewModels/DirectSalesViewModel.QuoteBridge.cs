using System;
using System.Linq;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf1b-w05-direct-sales-quote-bridge
    public partial class DirectSalesViewModel
    {
        private int? _sourceStandardQuoteId;
        private Guid? _quoteConversionIdempotencyKey;
        private string? _sourceQuoteBannerText;

        public int? SourceStandardQuoteId
        {
            get => _sourceStandardQuoteId;
            private set => SetProperty(ref _sourceStandardQuoteId, value);
        }

        public Guid? QuoteConversionIdempotencyKey
        {
            get => _quoteConversionIdempotencyKey;
            private set => SetProperty(ref _quoteConversionIdempotencyKey, value);
        }

        public string? SourceQuoteBannerText
        {
            get => _sourceQuoteBannerText;
            private set
            {
                if (SetProperty(ref _sourceQuoteBannerText, value))
                    OnPropertyChanged(nameof(HasSourceQuoteBanner));
            }
        }

        public bool HasSourceQuoteBanner => !string.IsNullOrWhiteSpace(SourceQuoteBannerText);

        public async Task LoadApprovedQuoteAsync(int quoteId)
        {
            if (quoteId <= 0) return;

            try
            {
                var quoteService = App.ServiceProvider?.GetService<IStandardQuoteCommandService>();
                if (quoteService is null)
                {
                    _toastService?.ShowError("Teklif servisi bulunamadı.");
                    return;
                }

                var result = await quoteService.GetApprovedQuoteCartPayloadAsync(quoteId);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService?.ShowWarning(result.Error ?? "Teklif POS sepetine aktarılamadı.");
                    return;
                }

                var payload = result.Value;

                if (payload.WarehouseId.HasValue)
                {
                    var wh = Warehouses.FirstOrDefault(w => w.Id == payload.WarehouseId.Value);
                    if (wh != null)
                        SelectedWarehouse = wh;
                }

                if (payload.CustomerId.HasValue)
                {
                    var cust = RecentCustomers.FirstOrDefault(c => c.Id == payload.CustomerId.Value)
                               ?? FilteredCustomers.FirstOrDefault(c => c.Id == payload.CustomerId.Value);
                    if (cust != null)
                        SelectedCustomer = cust;
                }

                CartItems.Clear();
                foreach (var line in payload.Lines)
                {
                    var item = new PosCartItem
                    {
                        ProductId = line.ProductId,
                        ProductName = line.ProductName,
                        Quantity = line.Quantity,
                        MaxQuantity = Math.Max(line.Quantity, 9999),
                        UnitPrice = line.UnitPriceTry,
                        ListSalePrice = line.UnitPriceTry,
                        DiscountPercent = line.DiscountPercent,
                        TaxRate = line.TaxRate
                    };
                    CartItems.Add(item);
                }

                SourceStandardQuoteId = payload.QuoteId;
                QuoteConversionIdempotencyKey = payload.ConversionIdempotencyKey;
                SourceQuoteBannerText = $"Teklif #{payload.QuoteNumber} yüklendi - Ödeme sonrası teklif otomatik kapatılacak.";
                UpdateAllTotals();
                _toastService?.ShowSuccess($"Teklif #{payload.QuoteNumber} ({payload.Lines.Count} kalem) POS sepetine aktarıldı.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Teklif aktarılırken hata: {ex.Message}");
            }
        }

        private void ClearSourceQuoteBridge()
        {
            SourceStandardQuoteId = null;
            QuoteConversionIdempotencyKey = null;
            SourceQuoteBannerText = null;
        }
    }
}
