using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su1b-u02-quote-cost-drift-vm
    public partial class QuoteListViewModel
    {
        public ObservableCollection<QuoteCostDriftItemDto> CostDriftItems { get; } = new();

        [ObservableProperty]
        private bool _hasCostDriftWarning;

        [ObservableProperty]
        private bool _isCostDriftExpanded;

        [ObservableProperty]
        private string _costDriftBannerText = string.Empty;

        [RelayCommand]
        private async Task CheckOpenQuoteCostDriftAsync()
        {
            var svc = App.ServiceProvider?.GetService<IQuoteCostDriftService>();
            if (svc is null) return;

            try
            {
                var res = await svc.GetOpenQuoteCostDriftAsync();
                if (!res.IsSuccess || res.Value is null) return;

                var d = res.Value;
                HasCostDriftWarning = d.HasCostWarning;
                CostDriftItems.Clear();
                foreach (var item in d.Items)
                    CostDriftItems.Add(item);

                if (d.HasCostWarning)
                {
                    CostDriftBannerText = d.CostMasked
                        ? $"Uyarı: {d.AffectedQuotesCount} açık teklifte maliyet artışı tespit edildi ({d.AffectedLinesCount} satır)."
                        : $"Uyarı: {d.AffectedQuotesCount} açık teklifte maliyet sapması (maks. %{d.MaxCostIncreasePct ?? 0:N1}, {d.ProjectedNegativeMarginCount} zarar riski).";
                }
                else
                {
                    CostDriftBannerText = string.Empty;
                    IsCostDriftExpanded = false;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Açık teklif maliyet sapma kontrolü atlandı.");
            }
        }

        [RelayCommand]
        private void ToggleCostDriftExpanded()
            => IsCostDriftExpanded = !IsCostDriftExpanded;
    }
}
