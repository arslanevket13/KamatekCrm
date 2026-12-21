using System;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// RepairListViewModel önce / sonra WebView2 karşılaştırma kaydırıcısı durumu.
    /// </summary>
    // @anchor: repair-list-compare-slider-h1b
    public partial class RepairListViewModel
    {
        private bool _isCompareSliderOpen;
        private string _compareSliderStatus = string.Empty;
        private RepairComparePair? _currentComparePair;
        private ICommand? _openCompareSliderCommand;
        private ICommand? _closeCompareSliderCommand;

        public event EventHandler<RepairComparePair>? ComparePairLoaded;

        public bool IsCompareSliderOpen
        {
            get => _isCompareSliderOpen;
            set => SetProperty(ref _isCompareSliderOpen, value);
        }

        public string CompareSliderStatus
        {
            get => _compareSliderStatus;
            set => SetProperty(ref _compareSliderStatus, value);
        }

        public RepairComparePair? CurrentComparePair
        {
            get => _currentComparePair;
            private set => SetProperty(ref _currentComparePair, value);
        }

        public ICommand OpenCompareSliderCommand =>
            _openCompareSliderCommand ??= new AsyncRelayCommand(LoadAndOpenCompareSliderAsync);

        public ICommand CloseCompareSliderCommand =>
            _closeCompareSliderCommand ??= new RelayCommand(() => IsCompareSliderOpen = false);

        private async Task LoadAndOpenCompareSliderAsync()
        {
            if (SelectedJob == null)
            {
                CompareSliderStatus = "Önce bir servis işi seçiniz.";
                IsCompareSliderOpen = true;
                return;
            }

            var service = App.ServiceProvider?.GetService<IRepairCompareService>();
            if (service == null)
            {
                CompareSliderStatus = "Karşılaştırma servisi bulunamadı.";
                IsCompareSliderOpen = true;
                return;
            }

            try
            {
                var pair = await service.ResolveLatestPairAsync(SelectedJob.Id);
                CurrentComparePair = pair;
                CompareSliderStatus = pair.StatusMessage;
                IsCompareSliderOpen = true;
                ComparePairLoaded?.Invoke(this, pair);
            }
            catch (Exception ex)
            {
                CompareSliderStatus = $"Fotoğraflar yüklenemedi: {ex.Message}";
                IsCompareSliderOpen = true;
            }
        }
    }
}
