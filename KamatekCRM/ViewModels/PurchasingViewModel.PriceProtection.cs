using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public sealed partial class PriceProtectionRowItem : ObservableObject
    {
        public int ProductId { get; }
        public string ProductName { get; }
        public decimal OldCost { get; }
        public decimal NewCost { get; }
        public decimal CurrentSalePrice { get; }
        public decimal CurrentMarginPercent { get; }
        public decimal TargetMarginPercent { get; }

        [ObservableProperty]
        private bool _isSelected = true;

        [ObservableProperty]
        private decimal _suggestedSalePrice;

        public PriceProtectionRowItem(PriceProtectionSuggestionDto dto)
        {
            ProductId = dto.ProductId;
            ProductName = dto.ProductName;
            OldCost = dto.OldCost;
            NewCost = dto.NewCost;
            CurrentSalePrice = dto.CurrentSalePrice;
            CurrentMarginPercent = dto.CurrentMarginPercent;
            TargetMarginPercent = dto.TargetMarginPercent;
            _suggestedSalePrice = dto.SuggestedSalePrice;
        }
    }

    // @anchor: wf2b-w03-purchasing-price-protection
    public partial class PurchasingViewModel
    {
        public ObservableCollection<PriceProtectionRowItem> PriceProtectionSuggestions { get; } = new();

        public bool HasPriceProtectionSuggestions => CanViewCost && PriceProtectionSuggestions.Count > 0;

        public string PriceProtectionSummary => PriceProtectionSuggestions.Count == 0
            ? string.Empty
            : $"{PriceProtectionSuggestions.Count} üründe maliyet/marj koruma önerisi hazır.";

        private bool _isApplyingPriceProtection;

        public bool CanApplyPriceProtection => CanViewCost && !IsBusy && !_isApplyingPriceProtection && PriceProtectionSuggestions.Count > 0;

        private void ApplyPriceProtectionFromResult(PurchaseCommandResult? result)
        {
            PriceProtectionSuggestions.Clear();
            if (CanViewCost && result?.PriceProtectionSuggestions is { Count: > 0 } suggestions)
            {
                foreach (var s in suggestions.Where(x => !x.CostMasked))
                    PriceProtectionSuggestions.Add(new PriceProtectionRowItem(s));
            }
            NotifyPriceProtectionState();
        }

        private void NotifyPriceProtectionState()
        {
            OnPropertyChanged(nameof(HasPriceProtectionSuggestions));
            OnPropertyChanged(nameof(PriceProtectionSummary));
            OnPropertyChanged(nameof(CanApplyPriceProtection));
            ApplySelectedPriceUpdatesCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(CanApplyPriceProtection))]
        private async Task ApplySelectedPriceUpdatesAsync()
        {
            if (!CanViewCost || _isApplyingPriceProtection) return;
            var selected = PriceProtectionSuggestions
                .Where(r => r.IsSelected && r.SuggestedSalePrice > 0m)
                .Select(r => new SalePriceUpdateItem(r.ProductId, r.SuggestedSalePrice, r.TargetMarginPercent))
                .ToList();

            if (selected.Count == 0)
            {
                _toastService.ShowWarning("Güncellenecek en az bir ürün seçin.");
                return;
            }

            _isApplyingPriceProtection = true;
            NotifyPriceProtectionState();
            try
            {
                var actor = App.ServiceProvider?.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
                var res = await _purchasingCommands.ApplyBulkSalePriceUpdatesAsync(selected, actor);
                if (res.IsFailure)
                {
                    _toastService.ShowError(res.Error ?? "Satış fiyatları güncellenemedi.");
                    return;
                }

                PriceProtectionSuggestions.Clear();
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Products"));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing"));
                _toastService.ShowSuccess($"{res.Value} ürünün satış fiyatı güncellendi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Satış fiyatı güncelleme hatası: {ex.Message}");
            }
            finally
            {
                _isApplyingPriceProtection = false;
                NotifyPriceProtectionState();
            }
        }

        [RelayCommand]
        private void DismissPriceProtection()
        {
            PriceProtectionSuggestions.Clear();
            NotifyPriceProtectionState();
        }
    }
}
