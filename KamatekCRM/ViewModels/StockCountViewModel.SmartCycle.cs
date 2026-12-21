using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su3b-u03-stockcount-smart-cycle-vm
    public partial class StockCountViewModel
    {
        public ObservableCollection<SmartCycleCountSuggestionDto> SmartCycleSuggestions { get; } = new();

        [ObservableProperty]
        private bool _isSmartCycleBusy;

        [ObservableProperty]
        private string? _smartCycleStatus;

        public bool HasSmartCycleSuggestions => SmartCycleSuggestions.Count > 0;

        [RelayCommand]
        private async Task LoadSmartCycleSuggestionsAsync()
        {
            if (IsSmartCycleBusy) return;
            var svc = App.ServiceProvider?.GetService<IInventoryIntelligenceService>();
            if (svc is null) return;

            try
            {
                IsSmartCycleBusy = true;
                var res = await svc.GetSmartCycleCountSuggestionsAsync(50);
                SmartCycleSuggestions.Clear();
                if (res.IsSuccess && res.Value is not null)
                {
                    foreach (var s in res.Value)
                        SmartCycleSuggestions.Add(s);
                }
                OnPropertyChanged(nameof(HasSmartCycleSuggestions));
                SmartCycleStatus = $"{SmartCycleSuggestions.Count} ABC döngüsel sayım önerisi listelendi.";
            }
            catch (Exception ex)
            {
                SmartCycleStatus = $"Öneri hatası: {ex.Message}";
            }
            finally
            {
                IsSmartCycleBusy = false;
            }
        }
    }
}
