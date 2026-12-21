using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Services;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;

namespace KamatekCrm.ViewModels
{
    public sealed record AnalyticsChipOption(string Key, string Label);

    /// <summary>
    /// Analitik & Raporlar 360 ViewModel (AN1B)
    /// 500k sunucu-taraflı IAnalyticsReadService, sıfır AppDbContext, ViewCosts maskesi,
    /// tema-duyarlı LiveChartsCore, IDisposable/CTS ve 250ms canlı event debounce.
    /// </summary>
    // @anchor: analytics-vm-500k-bi
    public partial class AnalyticsViewModel : ViewModelBase, IDisposable
    {
        private readonly IAnalyticsReadService _analyticsReadService;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly PdfService? _pdfService;
        private readonly IDialogService? _dialogService;
        private readonly IToastService? _toastService;

        private CancellationTokenSource? _refreshCts;
        private CancellationTokenSource? _debounceCts;
        private bool _disposed;
        private bool _isBusy;
        private string _selectedPeriod = "Month";
        private string _selectedModule = "Summary";
        private string _errorMessage = string.Empty;

        private List<(string Category, int Count)> _lastCategoryBreakdown = new();
        private List<(string Technician, int CompletedCount)> _lastTechnicianStats = new();

        public IReadOnlyList<AnalyticsChipOption> PeriodOptions { get; } = new[]
        {
            new AnalyticsChipOption("Today", "Bugün"),
            new AnalyticsChipOption("Week", "7G"),
            new AnalyticsChipOption("Days30", "30G"),
            new AnalyticsChipOption("Month", "Bu Ay"),
            new AnalyticsChipOption("Quarter", "Çeyrek"),
            new AnalyticsChipOption("Year", "Bu Yıl")
        };

        public IReadOnlyList<AnalyticsChipOption> ModuleOptions { get; } = new[]
        {
            new AnalyticsChipOption("Summary", "Özet"),
            new AnalyticsChipOption("Sales", "Satış"),
            new AnalyticsChipOption("Finance", "Finans"),
            new AnalyticsChipOption("Service", "Servis"),
            new AnalyticsChipOption("Stock", "Stok")
        };

        public ObservableCollection<AnalyticsKpiDto> Kpis { get; } = new();

        public AnalyticsViewModel(
            IAnalyticsReadService analyticsReadService,
            IApplicationAuthorizationService? authorizationService = null,
            PdfService? pdfService = null,
            IDialogService? dialogService = null,
            IToastService? toastService = null)
        {
            _analyticsReadService = analyticsReadService ?? throw new ArgumentNullException(nameof(analyticsReadService));
            _authorizationService = authorizationService;
            _pdfService = pdfService;
            _dialogService = dialogService;
            _toastService = toastService;

            _jobDistributionSeries = Array.Empty<ISeries>();
            _techPerformanceSeries = Array.Empty<ISeries>();
            _techXAxes = Array.Empty<Axis>();
            _techYAxes = Array.Empty<Axis>();
            _trendSeries = Array.Empty<ISeries>();
            _trendXAxes = Array.Empty<Axis>();
            _trendYAxes = Array.Empty<Axis>();
            _salesTrendSeries = Array.Empty<ISeries>();
            _salesTrendXAxes = Array.Empty<Axis>();
            _salesTrendYAxes = Array.Empty<Axis>();

            ThemeService.ThemeChanged += OnThemeChangedForCharts;
            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

            RefreshAsync().SafeFireAndForget("AnalyticsViewModel.InitialRefreshAsync");
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsNotBusy));
                    SetPeriodCommand.NotifyCanExecuteChanged();
                    SetModuleCommand.NotifyCanExecuteChanged();
                    RefreshDataCommand.NotifyCanExecuteChanged();
                    ExportPdfCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        public bool CanViewCost =>
            _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        public string ErrorMessage
        {
            get => _errorMessage;
            private set
            {
                if (SetProperty(ref _errorMessage, value))
                    OnPropertyChanged(nameof(HasError));
            }
        }

        public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

        public string SelectedPeriod
        {
            get => _selectedPeriod;
            private set
            {
                if (SetProperty(ref _selectedPeriod, value))
                {
                    OnPropertyChanged(nameof(IsTodaySelected));
                    OnPropertyChanged(nameof(IsWeekSelected));
                    OnPropertyChanged(nameof(IsDays30Selected));
                    OnPropertyChanged(nameof(IsMonthSelected));
                    OnPropertyChanged(nameof(IsQuarterSelected));
                    OnPropertyChanged(nameof(IsYearSelected));
                    OnPropertyChanged(nameof(SelectedPeriodDisplay));
                }
            }
        }

        public string SelectedModule
        {
            get => _selectedModule;
            private set
            {
                if (SetProperty(ref _selectedModule, value))
                {
                    OnPropertyChanged(nameof(IsSummaryModule));
                    OnPropertyChanged(nameof(IsSalesModule));
                    OnPropertyChanged(nameof(IsFinanceModule));
                    OnPropertyChanged(nameof(IsServiceModule));
                    OnPropertyChanged(nameof(IsStockModule));
                }
            }
        }

        public bool IsTodaySelected => SelectedPeriod == "Today";
        public bool IsWeekSelected => SelectedPeriod == "Week";
        public bool IsDays30Selected => SelectedPeriod == "Days30";
        public bool IsMonthSelected => SelectedPeriod == "Month";
        public bool IsQuarterSelected => SelectedPeriod == "Quarter";
        public bool IsYearSelected => SelectedPeriod == "Year";

        public bool IsSummaryModule => SelectedModule == "Summary";
        public bool IsSalesModule => SelectedModule == "Sales";
        public bool IsFinanceModule => SelectedModule == "Finance";
        public bool IsServiceModule => SelectedModule == "Service";
        public bool IsStockModule => SelectedModule == "Stock";

        public string SelectedPeriodDisplay => SelectedPeriod switch
        {
            "Today" => "Bugün",
            "Week" => "Son 7 Gün",
            "Days30" => "Son 30 Gün",
            "Quarter" => "Bu Çeyrek",
            "Year" => "Bu Yıl",
            _ => "Bu Ay"
        };

        // ═══ KPI Özellikleri ═══
        private decimal _netSales;
        public decimal NetSales { get => _netSales; private set => SetProperty(ref _netSales, value); }

        private decimal? _netSalesDeltaPercent;
        public decimal? NetSalesDeltaPercent { get => _netSalesDeltaPercent; private set => SetProperty(ref _netSalesDeltaPercent, value); }

        private decimal _operatingProfit;
        public decimal OperatingProfit { get => _operatingProfit; private set => SetProperty(ref _operatingProfit, value); }

        private decimal _operatingIncome;
        public decimal OperatingIncome { get => _operatingIncome; private set => SetProperty(ref _operatingIncome, value); }

        private decimal _operatingExpense;
        public decimal OperatingExpense { get => _operatingExpense; private set => SetProperty(ref _operatingExpense, value); }

        private decimal _grossProfit;
        public decimal GrossProfit { get => _grossProfit; private set => SetProperty(ref _grossProfit, value); }

        private decimal _grossMarginPercent;
        public decimal GrossMarginPercent { get => _grossMarginPercent; private set => SetProperty(ref _grossMarginPercent, value); }

        private bool _isCostMasked = true;
        public bool IsCostMasked { get => _isCostMasked; private set => SetProperty(ref _isCostMasked, value); }

        private int _totalJobs;
        public int TotalJobs { get => _totalJobs; private set => SetProperty(ref _totalJobs, value); }

        private int _completedJobs;
        public int CompletedJobs { get => _completedJobs; private set => SetProperty(ref _completedJobs, value); }

        private double _successRate;
        public double SuccessRate { get => _successRate; private set => SetProperty(ref _successRate, value); }

        public string NetSalesDeltaText =>
            NetSalesDeltaPercent.HasValue
                ? $"{(NetSalesDeltaPercent.Value >= 0m ? "+" : string.Empty)}{NetSalesDeltaPercent.Value:N1}% önceki döneme göre"
                : "Önceki dönem karşılaştırması";

        public string GrossProfitDisplay => IsCostMasked ? "Yetki gerekli" : $"{GrossProfit:N2} ₺";
        public string GrossMarginDisplay => IsCostMasked ? "-" : $"%{GrossMarginPercent:N1} marj";

        // ═══ Grafik Özellikleri ═══
        private SolidColorPaint? _legendTextPaint;
        public SolidColorPaint? LegendTextPaint { get => _legendTextPaint; set => SetProperty(ref _legendTextPaint, value); }

        private ISeries[] _jobDistributionSeries;
        public ISeries[] JobDistributionSeries { get => _jobDistributionSeries; set => SetProperty(ref _jobDistributionSeries, value); }

        private ISeries[] _techPerformanceSeries;
        public ISeries[] TechPerformanceSeries { get => _techPerformanceSeries; set => SetProperty(ref _techPerformanceSeries, value); }

        private Axis[] _techXAxes;
        public Axis[] TechXAxes { get => _techXAxes; set => SetProperty(ref _techXAxes, value); }

        private Axis[] _techYAxes;
        public Axis[] TechYAxes { get => _techYAxes; set => SetProperty(ref _techYAxes, value); }

        private ISeries[] _trendSeries;
        public ISeries[] TrendSeries { get => _trendSeries; set => SetProperty(ref _trendSeries, value); }

        private Axis[] _trendXAxes;
        public Axis[] TrendXAxes { get => _trendXAxes; set => SetProperty(ref _trendXAxes, value); }

        private Axis[] _trendYAxes;
        public Axis[] TrendYAxes { get => _trendYAxes; set => SetProperty(ref _trendYAxes, value); }

        private ISeries[] _salesTrendSeries;
        public ISeries[] SalesTrendSeries { get => _salesTrendSeries; set => SetProperty(ref _salesTrendSeries, value); }

        private Axis[] _salesTrendXAxes;
        public Axis[] SalesTrendXAxes { get => _salesTrendXAxes; set => SetProperty(ref _salesTrendXAxes, value); }

        private Axis[] _salesTrendYAxes;
        public Axis[] SalesTrendYAxes { get => _salesTrendYAxes; set => SetProperty(ref _salesTrendYAxes, value); }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SetPeriodAsync(string? period)
        {
            var normalized = period?.Trim() switch
            {
                "Today" => "Today",
                "Week" => "Week",
                "Days30" => "Days30",
                "Quarter" => "Quarter",
                "Year" => "Year",
                _ => "Month"
            };

            if (SelectedPeriod == normalized) return;
            SelectedPeriod = normalized;
            await RefreshAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SetModuleAsync(string? moduleKey)
        {
            var normalized = moduleKey?.Trim() switch
            {
                "Sales" => "Sales",
                "Finance" => "Finance",
                "Service" => "Service",
                "Stock" => "Stock",
                _ => "Summary"
            };

            if (SelectedModule == normalized) return;
            SelectedModule = normalized;
            await RefreshAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private Task RefreshDataAsync() => RefreshAsync();

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ExportPdfAsync()
        {
            if (_pdfService == null || _dialogService == null)
            {
                _toastService?.ShowError("Hata", "PDF dışa aktarma servisi kullanılamıyor.");
                return;
            }

            try
            {
                var stamp = DateTime.UtcNow.ToLocalTime().ToString("yyyyMMdd_HHmm");
                string defaultName = $"AnalitikRapor_{SelectedPeriod}_{stamp}.pdf";
                string? filePath = await _dialogService.ShowSaveFileDialogAsync(
                    "Analitik Raporu PDF Olarak Kaydet",
                    "PDF Dosyası (*.pdf)|*.pdf",
                    defaultName);

                if (string.IsNullOrWhiteSpace(filePath)) return;

                _pdfService.GenerateAnalyticsReport(
                    SelectedPeriodDisplay,
                    TotalJobs,
                    CompletedJobs,
                    SuccessRate,
                    _lastCategoryBreakdown,
                    _lastTechnicianStats,
                    filePath);

                _toastService?.ShowSuccess("PDF Raporu Hazır", $"Rapor kaydedildi: {System.IO.Path.GetFileName(filePath)}");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("PDF Oluşturma Hatası", ex.Message);
            }
        }

        private (DateTime LocalStart, DateTime LocalEnd) GetLocalDateRange()
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            return SelectedPeriod switch
            {
                "Today" => (today, today),
                "Week" => (today.AddDays(-6), today),
                "Days30" => (today.AddDays(-29), today),
                "Quarter" => (new DateTime(today.Year, ((today.Month - 1) / 3) * 3 + 1, 1), today),
                "Year" => (new DateTime(today.Year, 1, 1), today),
                _ => (new DateTime(today.Year, today.Month, 1), today)
            };
        }

        private async Task RefreshAsync()
        {
            if (_disposed) return;

            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = new CancellationTokenSource();
            var ct = _refreshCts.Token;

            IsBusy = true;
            ErrorMessage = string.Empty;

            try
            {
                var (localStart, localEnd) = GetLocalDateRange();
                var result = await _analyticsReadService.GetAnalyticsWorkspaceAsync(
                    localStart, localEnd, SelectedModule, CanViewCost, ct);

                if (ct.IsCancellationRequested || _disposed) return;

                if (result.IsFailure || result.Value is null)
                {
                    ErrorMessage = result.Error ?? "Analitik veriler alınamadı.";
                    _toastService?.ShowError("Analitik Yükleme Hatası", ErrorMessage);
                    return;
                }

                var data = result.Value;
                _lastWorkspace = data;

                NetSales = data.NetSales;
                NetSalesDeltaPercent = data.NetSalesDeltaPercent;
                OperatingIncome = data.OperatingIncome;
                OperatingExpense = data.OperatingExpense;
                OperatingProfit = data.NetOperatingProfit;
                IsCostMasked = data.CostMasked;
                GrossProfit = data.GrossProfit ?? 0m;
                GrossMarginPercent = data.GrossMarginPercent ?? 0m;
                TotalJobs = data.TotalServiceJobs;
                CompletedJobs = data.CompletedServiceJobs;
                SuccessRate = data.ServiceSuccessRate;

                OnPropertyChanged(nameof(NetSalesDeltaText));
                OnPropertyChanged(nameof(GrossProfitDisplay));
                OnPropertyChanged(nameof(GrossMarginDisplay));

                Kpis.Clear();
                foreach (var kpi in data.Kpis)
                    Kpis.Add(kpi);

                _lastCategoryBreakdown = data.JobCategoryBreakdown
                    .Select(x => (x.Label, x.Count))
                    .ToList();
                _lastTechnicianStats = data.TopTechnicians
                    .Select(x => (x.Label, x.Count))
                    .ToList();

                RebuildCharts(data);
                OnPeriodOrModuleRefreshedForInsights();
            }
            catch (OperationCanceledException)
            {
                // Yeni dönem seçildiğinde önceki istek iptal edilir.
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                _toastService?.ShowError("Analitik Yükleme Hatası", ex.Message);
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                    IsBusy = false;
            }
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_disposed) return;
            if (evt.Scope is not ("Finance" or "Sales" or "ServiceJob" or "Inventory")) return;

            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
            _debounceCts = new CancellationTokenSource();
            var ct = _debounceCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(250, ct);
                    if (_disposed || ct.IsCancellationRequested) return;
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher != null && !dispatcher.CheckAccess())
                        await dispatcher.InvokeAsync(() => RefreshAsync().SafeFireAndForget("AnalyticsViewModel.EventRefresh"));
                    else
                        await RefreshAsync();
                }
                catch (OperationCanceledException)
                {
                    // Beklenen debounce iptali.
                }
            }, ct);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ThemeService.ThemeChanged -= OnThemeChangedForCharts;
            EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _debounceCts?.Cancel();
            _debounceCts?.Dispose();
        }
    }
}
