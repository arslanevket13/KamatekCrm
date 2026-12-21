using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Analitik &amp; Raporlar AN2B — Anomali/Fırsatlar, Ürün ABC, Müşteri RFM
    /// ve Personel Karneleri alt sekme partial ViewModel'i.
    /// </summary>
    // @anchor: analytics-vm-insights-an2b
    public partial class AnalyticsViewModel
    {
        private readonly List<AnalyticsInsightItemDto> _allInsights = new();
        private CancellationTokenSource? _insightsCts;
        private int _selectedSubTabIndex;
        private string _selectedSeverityFilter = "All";
        private bool _isInsightsBusy;

        public ObservableCollection<AnalyticsInsightItemDto> FilteredInsights { get; } = new();
        public ObservableCollection<AbcClassSummaryDto> AbcSummaries { get; } = new();
        public ObservableCollection<AbcProductRowDto> TopAbcProducts { get; } = new();
        public ObservableCollection<RfmSegmentSummaryDto> RfmSummaries { get; } = new();
        public ObservableCollection<RfmCustomerRowDto> ActionableRfmCustomers { get; } = new();
        public ObservableCollection<TechnicianScorecardRowDto> TechnicianScorecards { get; } = new();
        public ObservableCollection<SalesChannelScorecardRowDto> SalesChannelScorecards { get; } = new();

        public int SelectedSubTabIndex
        {
            get => _selectedSubTabIndex;
            set
            {
                if (SetProperty(ref _selectedSubTabIndex, value))
                {
                    OnPropertyChanged(nameof(IsOverviewSubTab));
                    OnPropertyChanged(nameof(IsAnomaliesSubTab));
                    OnPropertyChanged(nameof(IsAbcRfmSubTab));
                    OnPropertyChanged(nameof(IsScorecardsSubTab));
                    OnPropertyChanged(nameof(IsTemplatesSubTab));
                    LoadActiveInsightsTabAsync().SafeFireAndForget("AnalyticsViewModel.LoadActiveInsightsTabAsync");
                }
            }
        }

        public bool IsOverviewSubTab => SelectedSubTabIndex == 0;
        public bool IsAnomaliesSubTab => SelectedSubTabIndex == 1;
        public bool IsAbcRfmSubTab => SelectedSubTabIndex == 2;
        public bool IsScorecardsSubTab => SelectedSubTabIndex == 3;

        public bool IsInsightsBusy
        {
            get => _isInsightsBusy;
            private set => SetProperty(ref _isInsightsBusy, value);
        }

        public string SelectedSeverityFilter
        {
            get => _selectedSeverityFilter;
            private set
            {
                if (SetProperty(ref _selectedSeverityFilter, value))
                {
                    OnPropertyChanged(nameof(IsSeverityAll));
                    OnPropertyChanged(nameof(IsSeverityCritical));
                    OnPropertyChanged(nameof(IsSeverityWarn));
                    OnPropertyChanged(nameof(IsSeverityOpportunity));
                    ApplyInsightFilter();
                }
            }
        }

        public bool IsSeverityAll => SelectedSeverityFilter == "All";
        public bool IsSeverityCritical => SelectedSeverityFilter == "Critical";
        public bool IsSeverityWarn => SelectedSeverityFilter == "Warn";
        public bool IsSeverityOpportunity => SelectedSeverityFilter == "Opportunity";

        public bool HasFilteredInsights => FilteredInsights.Count > 0;
        public int InsightsCount => FilteredInsights.Count;

        [RelayCommand]
        private void SetSubTab(string? tabKey)
        {
            SelectedSubTabIndex = tabKey?.Trim() switch
            {
                "Anomalies" => 1,
                "AbcRfm" => 2,
                "Scorecards" => 3,
                "Templates" => 4,
                _ => 0
            };
        }

        [RelayCommand]
        private void SetSeverityFilter(string? severity)
        {
            SelectedSeverityFilter = severity?.Trim() switch
            {
                "Critical" => "Critical",
                "Warn" => "Warn",
                "Opportunity" => "Opportunity",
                _ => "All"
            };
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void OpenInsightDeepLink(AnalyticsInsightItemDto? item)
        {
            if (item is null) return;
            var launcher = App.ServiceProvider?.GetService<IWorkspaceTabLauncher>();
            if (launcher is null)
            {
                _toastService?.ShowInfo("Yönlendirme", $"{item.EntityLabel} ({item.DeepLinkType}) açılıyor.");
                return;
            }

            switch (item.DeepLinkType)
            {
                case "Interactions":
                    launcher.OpenInteractionComposerForCustomer(item.EntityId, $"VIP Takip: {item.EntityLabel}");
                    break;
                case "Customer" when item.EntityId > 0:
                    launcher.OpenCustomerDetailTab(item.EntityId, item.EntityLabel);
                    break;
                case "Finance":
                    launcher.OpenFinanceTab();
                    break;
                case "Product":
                default:
                    _toastService?.ShowInfo("Detay", $"{item.Category}: {item.EntityLabel}");
                    break;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void StartCustomerFollowUp(RfmCustomerRowDto? customer)
        {
            if (customer is null) return;
            var launcher = App.ServiceProvider?.GetService<IWorkspaceTabLauncher>();
            if (launcher is null)
            {
                _toastService?.ShowInfo("Takip", $"{customer.CustomerName} için takip talebi hazırlanıyor.");
                return;
            }

            launcher.OpenInteractionComposerForCustomer(
                customer.CustomerId,
                $"RFM {customer.Segment} Takibi: {customer.CustomerName}");
        }

        private void OnPeriodOrModuleRefreshedForInsights()
        {
            if (SelectedSubTabIndex > 0)
                LoadActiveInsightsTabAsync().SafeFireAndForget("AnalyticsViewModel.RefreshInsights");
        }

        private async Task LoadActiveInsightsTabAsync()
        {
            if (_disposed || SelectedSubTabIndex == 0) return;

            _insightsCts?.Cancel();
            _insightsCts?.Dispose();
            _insightsCts = new CancellationTokenSource();
            var ct = _insightsCts.Token;

            IsInsightsBusy = true;
            try
            {
                var (localStart, localEnd) = GetLocalDateRange();

                if (SelectedSubTabIndex == 1)
                {
                    var res = await _analyticsReadService.GetAnomaliesAndOpportunitiesAsync(
                        localStart, localEnd, CanViewCost, ct);
                    if (ct.IsCancellationRequested || _disposed) return;

                    _allInsights.Clear();
                    if (res.IsSuccess && res.Value is not null)
                        _allInsights.AddRange(res.Value);
                    ApplyInsightFilter();
                }
                else if (SelectedSubTabIndex == 2)
                {
                    var res = await _analyticsReadService.GetAbcAndRfmAsync(
                        localStart, localEnd, CanViewCost, ct);
                    if (ct.IsCancellationRequested || _disposed) return;

                    AbcSummaries.Clear();
                    TopAbcProducts.Clear();
                    RfmSummaries.Clear();
                    ActionableRfmCustomers.Clear();

                    if (res.IsSuccess && res.Value is not null)
                    {
                        foreach (var s in res.Value.AbcSummaries) AbcSummaries.Add(s);
                        foreach (var p in res.Value.TopAbcProducts) TopAbcProducts.Add(p);
                        foreach (var rs in res.Value.RfmSummaries) RfmSummaries.Add(rs);
                        foreach (var rc in res.Value.ActionableRfmCustomers) ActionableRfmCustomers.Add(rc);
                    }
                }
                else if (SelectedSubTabIndex == 3)
                {
                    var res = await _analyticsReadService.GetStaffScorecardsAsync(
                        localStart, localEnd, CanViewCost, ct);
                    if (ct.IsCancellationRequested || _disposed) return;

                    TechnicianScorecards.Clear();
                    SalesChannelScorecards.Clear();

                    if (res.IsSuccess && res.Value is not null)
                    {
                        foreach (var t in res.Value.Technicians) TechnicianScorecards.Add(t);
                        foreach (var c in res.Value.SalesChannels) SalesChannelScorecards.Add(c);
                    }
                }
                else if (SelectedSubTabIndex == 4)
                {
                    await LoadTemplatesAndRunsAsync();
                }
            }
            catch (OperationCanceledException)
            {
                // Yeni sekme/dönem isteği öncekini iptal etti.
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Analitik Alt Sekme Hatası", ex.Message);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    IsInsightsBusy = false;
            }
        }

        private void ApplyInsightFilter()
        {
            FilteredInsights.Clear();
            var source = SelectedSeverityFilter == "All"
                ? _allInsights
                : _allInsights.Where(i => string.Equals(i.Severity, SelectedSeverityFilter, StringComparison.OrdinalIgnoreCase));

            foreach (var item in source)
                FilteredInsights.Add(item);

            OnPropertyChanged(nameof(HasFilteredInsights));
            OnPropertyChanged(nameof(InsightsCount));
        }
    }
}
