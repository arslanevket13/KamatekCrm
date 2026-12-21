using KamatekCrm.Helpers;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Cihaz Kabul & Tamir Listesi ViewModel — DI + Async + Toast
    /// </summary>
    public partial class RepairListViewModel : ViewModelBase, IDisposable
    {
        private bool _isSubscribed;
        private CancellationTokenSource? _searchCts;
        private CancellationTokenSource? _productSearchCts;
        private CancellationTokenSource? _selectionCts;
        private int _selectionVersion;

        public const int PageSize = 50;
        private int _currentPage = 1;
        public int CurrentPage
        {
            get => _currentPage;
            set
            {
                if (SetProperty(ref _currentPage, Math.Max(1, value)))
                {
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.PageChanged");
                }
            }
        }

        private int _totalDbCount;
        public int TotalDbCount { get => _totalDbCount; private set => SetProperty(ref _totalDbCount, value); }

        private int _filteredCount;
        public int FilteredCount
        {
            get => _filteredCount;
            private set
            {
                if (SetProperty(ref _filteredCount, value))
                {
                    OnPropertyChanged(nameof(TotalCount));
                    OnPropertyChanged(nameof(TotalPages));
                    OnPropertyChanged(nameof(HasNoRepairJobs));
                    OnPropertyChanged(nameof(HasPreviousPage));
                    OnPropertyChanged(nameof(HasNextPage));
                    OnPropertyChanged(nameof(PageRangeDisplay));
                    PreviousPageCommand.NotifyCanExecuteChanged();
                    NextPageCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public int TotalPages => Math.Max(1, (int)Math.Ceiling(FilteredCount / (double)PageSize));
        public bool HasNoRepairJobs => !IsBusy && FilteredCount == 0;
        public bool HasPreviousPage => CurrentPage > 1;
        public bool HasNextPage => CurrentPage < TotalPages;
        public string PageRangeDisplay
        {
            get
            {
                if (FilteredCount == 0) return $"0 / {TotalDbCount}";
                int start = (CurrentPage - 1) * PageSize + 1;
                int end = Math.Min(CurrentPage * PageSize, FilteredCount);
                return $"{start}–{end} / {FilteredCount} (Toplam: {TotalDbCount})";
            }
        }

        public ObservableCollection<string> SortOptions { get; } = new()
        {
            "En Yeni",
            "En Eski",
            "Duruma Göre",
            "Tutara Göre"
        };

        private string _selectedSortOption = "En Yeni";
        public string SelectedSortOption
        {
            get => _selectedSortOption;
            set
            {
                if (SetProperty(ref _selectedSortOption, value))
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.SortChanged");
                }
            }
        }

        private string _productSearchText = string.Empty;
        public string ProductSearchText
        {
            get => _productSearchText;
            set
            {
                if (SetProperty(ref _productSearchText, value))
                {
                    DebounceProductSearchAsync(value).SafeFireAndForget("RepairListViewModel.DebounceProductSearch");
                }
            }
        }

        public bool HasActiveFilters =>
            !string.IsNullOrWhiteSpace(SearchText) ||
            !string.IsNullOrWhiteSpace(ShelfFilterText) ||
            SelectedStatus.HasValue ||
            StartDate.HasValue ||
            EndDate.HasValue ||
            IsTriageModeActive ||
            IsTodayFollowUpFilterActive ||
            (!string.IsNullOrWhiteSpace(SelectedTechnicianFilter) && SelectedTechnicianFilter != "Tüm Teknisyenler");

        public bool IsDirty => !string.IsNullOrWhiteSpace(NewNoteText) || HasUnsavedJobEdits;

        public async Task<bool> ConfirmCloseAsync()
        {
            if (!IsDirty) return true;
            var dialogService = _serviceProvider.GetService(typeof(IDialogService)) as IDialogService;
            if (dialogService == null) return true;

            return await dialogService.ShowConfirmationAsync(
                "Kaydedilmemiş tamir düzenlemeleriniz veya teknik notunuz var. Sekmeyi kapatmak istiyor musunuz?",
                "Kaydedilmemiş Değişiklikler");
        }

        public string PartValidationError
        {
            get
            {
                if (QuantityToAdd <= 0) return "Miktar en az 1 olmalıdır.";
                if (UnitPriceToAdd < 0m) return "Birim fiyat 0'dan küçük olamaz.";
                return string.Empty;
            }
        }

        public bool HasPartValidationError => !string.IsNullOrEmpty(PartValidationError);

        private int _pendingCount;
        private int _inProgressCount;
        private int _readyForPickupCount;
        private int _deliveredCount;
        private readonly IServiceProvider _serviceProvider;
        private readonly IToastService _toastService;
        private readonly IServiceJobCommandService _serviceJobCommandService;
        private readonly IPersonalDataProtectionService _personalDataProtection;
        private readonly PdfService _pdfService;

        private string _searchText = string.Empty;
        private RepairStatus? _selectedStatus;
        private DateTime? _startDate;
        private DateTime? _endDate;

        public ObservableCollection<RepairJobDisplayItem> AllRepairJobs { get; set; }
        public ICollectionView FilteredRepairJobs { get; private set; }
        public ObservableCollection<RepairStatusOption> StatusOptions { get; set; }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    DebounceSearchAsync().SafeFireAndForget("RepairListViewModel.DebounceSearch");
                }
            }
        }

        public RepairStatus? SelectedStatus
        {
            get => _selectedStatus;
            set
            {
                if (SetProperty(ref _selectedStatus, value))
                {
                    SyncStatusOptionSelection();
                    OnPropertyChanged(nameof(HasActiveFilters));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.StatusFilterChanged");
                }
            }
        }

        public DateTime? StartDate
        {
            get => _startDate;
            set
            {
                if (SetProperty(ref _startDate, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.StartDateChanged");
                }
            }
        }

        public DateTime? EndDate
        {
            get => _endDate;
            set
            {
                if (SetProperty(ref _endDate, value))
                {
                    OnPropertyChanged(nameof(HasActiveFilters));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.EndDateChanged");
                }
            }
        }

        public int TotalCount => FilteredCount;
        public int PendingCount { get => _pendingCount; private set => SetProperty(ref _pendingCount, value); }
        public int InProgressCount { get => _inProgressCount; private set => SetProperty(ref _inProgressCount, value); }
        public int ReadyForPickupCount { get => _readyForPickupCount; private set => SetProperty(ref _readyForPickupCount, value); }
        public int DeliveredCount { get => _deliveredCount; private set => SetProperty(ref _deliveredCount, value); }

        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    NotifyActionCommandsChanged();
                }
            }
        }

        public bool CanModifyParts =>
            !IsBusy &&
            SelectedJob != null &&
            SelectedJob.Status != JobStatus.Completed &&
            !SelectedJob.IsStockDeducted;

        public bool CanAddPart =>
            CanModifyParts &&
            SelectedProductToAdd != null &&
            !HasPartValidationError;

        // Inline zero-modal teslimat çubuğu durumu
        private bool _isDeliveryBarOpen;
        public bool IsDeliveryBarOpen
        {
            get => _isDeliveryBarOpen;
            set => SetProperty(ref _isDeliveryBarOpen, value);
        }

        private decimal _deliveryPaidAmount;
        public decimal DeliveryPaidAmount
        {
            get => _deliveryPaidAmount;
            set => SetProperty(ref _deliveryPaidAmount, Math.Max(0m, value));
        }

        public ObservableCollection<string> DeliveryPaymentMethods { get; } = new()
        {
            "Nakit",
            "Kredi Kartı",
            "Havale / EFT",
            "Açık Hesap"
        };

        private string _deliveryPaymentMethod = "Nakit";
        public string DeliveryPaymentMethod
        {
            get => _deliveryPaymentMethod;
            set => SetProperty(ref _deliveryPaymentMethod, value);
        }

        private string _deliveryReceiverName = string.Empty;
        public string DeliveryReceiverName
        {
            get => _deliveryReceiverName;
            set
            {
                if (SetProperty(ref _deliveryReceiverName, value))
                    NotifyDeliveryChecklistChanged();
            }
        }

        private bool _isWarrantyFreeDelivery;
        public bool IsWarrantyFreeDelivery
        {
            get => _isWarrantyFreeDelivery;
            set
            {
                if (SetProperty(ref _isWarrantyFreeDelivery, value))
                    NotifyDeliveryChecklistChanged();
            }
        }

        private bool _isAdvancedFiltersOpen;
        public bool IsAdvancedFiltersOpen
        {
            get => _isAdvancedFiltersOpen;
            set => SetProperty(ref _isAdvancedFiltersOpen, value);
        }

        [RelayCommand]
        private void ToggleAdvancedFilters() => IsAdvancedFiltersOpen = !IsAdvancedFiltersOpen;

        private bool _isCustomerProfileExpanded;
        public bool IsCustomerProfileExpanded
        {
            get => _isCustomerProfileExpanded;
            set => SetProperty(ref _isCustomerProfileExpanded, value);
        }

        [RelayCommand]
        private void ToggleCustomerProfile() => IsCustomerProfileExpanded = !IsCustomerProfileExpanded;

        private void NotifyActionCommandsChanged()
        {
            OnPropertyChanged(nameof(CanModifyParts));
            OnPropertyChanged(nameof(CanShowPartReturnAction));
            OnPropertyChanged(nameof(HasNoRepairJobs));
            RefreshCommand.NotifyCanExecuteChanged();
            AddItemToJobCommand.NotifyCanExecuteChanged();
            RemoveItemFromJobCommand.NotifyCanExecuteChanged();
            UpdateStatusCommand.NotifyCanExecuteChanged();
            AddNoteCommand.NotifyCanExecuteChanged();
            OpenDeliveryBarCommand.NotifyCanExecuteChanged();
            ConfirmDeliveryCommand.NotifyCanExecuteChanged();
            SaveBenchCheckpointCommand.NotifyCanExecuteChanged();
            SaveRepairMetadataCommand.NotifyCanExecuteChanged();
            ExecutePrimaryNextActionCommand.NotifyCanExecuteChanged();
            SaveFollowUpCommand.NotifyCanExecuteChanged();
            PrintQrLabelCommand.NotifyCanExecuteChanged();
            NotifyCustomerWhatsAppCommand.NotifyCanExecuteChanged();
            NotifyCustomerSmsCommand.NotifyCanExecuteChanged();
            NotifyCustomerEmailCommand.NotifyCanExecuteChanged();
            ToggleCustomerApprovedCommand.NotifyCanExecuteChanged();
            AddPhotoCommand.NotifyCanExecuteChanged();
            DeleteEvidenceCommand.NotifyCanExecuteChanged();
            ForceStartRepairCommand.NotifyCanExecuteChanged();
            SwitchToWaitingForPartsCommand.NotifyCanExecuteChanged();
            ToggleEditJobDetailsCommand.NotifyCanExecuteChanged();
            SaveJobDetailsCommand.NotifyCanExecuteChanged();
            SaveDiagnosisQuoteCommand.NotifyCanExecuteChanged();
            SaveCustomerQuoteApprovalCommand.NotifyCanExecuteChanged();
            ForceStartUnapprovedRepairCommand.NotifyCanExecuteChanged();
            ToggleBenchWorkSessionCommand.NotifyCanExecuteChanged();
            StartBurnInTestCommand.NotifyCanExecuteChanged();
            ConfirmPartReturnCommand.NotifyCanExecuteChanged();
        }

        // Commands

        // ===== DETAY & İŞLEM =====
        private RepairJobDisplayItem? _selectedDisplayItem;
        public RepairJobDisplayItem? SelectedDisplayItem
        {
            get => _selectedDisplayItem;
            set
            {
                if (SetProperty(ref _selectedDisplayItem, value))
                {
                    if (value != null)
                        LoadFullJobAsync(value.Id).SafeFireAndForget("RepairListViewModel.LoadFullJobAsync");
                    else
                        SelectedJob = null;
                }
            }
        }

        private ServiceJob? _selectedJob;
        public ServiceJob? SelectedJob
        {
            get => _selectedJob;
            set
            {
                var previousJobId = _selectedJob?.Id;
                if (SetProperty(ref _selectedJob, value))
                {
                    OnPropertyChanged(nameof(IsJobSelected));
                    if (previousJobId != value?.Id)
                    {
                        if (previousJobId.HasValue && IsDirty)
                        {
                            _toastService.ShowWarning(HasUnsavedJobEdits
                                ? "Kaydedilmemiş tamir düzenlemeleri temizlendi."
                                : "Kaydedilmemiş teknik not temizlendi.");
                        }
                        NewNoteText = string.Empty;
                    }

                    // Müşteri bilgi property'lerini güncelle
                    OnPropertyChanged(nameof(SelectedCustomerFullName));
                    OnPropertyChanged(nameof(SelectedCustomerPhone));
                    OnPropertyChanged(nameof(SelectedCustomerEmail));
                    OnPropertyChanged(nameof(SelectedCustomerAddress));
                    OnPropertyChanged(nameof(SelectedCustomerCompanyName));
                    OnPropertyChanged(nameof(SelectedCustomerCode));
                    OnPropertyChanged(nameof(SelectedCustomerSegment));
                    OnPropertyChanged(nameof(SelectedCustomerLoyaltyLevel));
                    OnPropertyChanged(nameof(SelectedCustomerLoyaltyPoints));
                    OnPropertyChanged(nameof(SelectedCustomerTotalSpent));
                    OnPropertyChanged(nameof(SelectedCustomerTotalPurchaseCount));
                    OnPropertyChanged(nameof(SelectedCustomerLastInteraction));
                    OnPropertyChanged(nameof(SelectedCustomerNotes));
                    OnPropertyChanged(nameof(SelectedCustomerType));
                    OnPropertyChanged(nameof(SelectedCustomerTcKimlikNo));
                    OnPropertyChanged(nameof(HasCustomerCompany));
                    OnPropertyChanged(nameof(HasCustomerNotes));
                    OnPropertyChanged(nameof(GrandTotal));
                    IsDeliveryBarOpen = false;
                    HydrateB1FieldsFromJob(value);
                    HydrateB2FieldsFromJob(value);
                    NotifyActionCommandsChanged();
                }
            }
        }

        public bool IsJobSelected => SelectedJob != null;

        // ═══════ Müşteri Bilgi Property'leri ═══════
        public string SelectedCustomerFullName => SelectedJob?.Customer?.FullName ?? "";
        public string SelectedCustomerPhone => _personalDataProtection.Protect(SelectedJob?.Customer?.PhoneNumber, PersonalDataKind.Phone);
        public string SelectedCustomerEmail => _personalDataProtection.Protect(SelectedJob?.Customer?.Email, PersonalDataKind.Email);
        public string SelectedCustomerAddress => _personalDataProtection.Protect(SelectedJob?.Customer?.FullAddress, PersonalDataKind.Address);
        public string SelectedCustomerNotes => SelectedJob?.Customer?.Notes ?? "";
        public string SelectedCustomerSegment => SelectedJob?.Customer?.Segment.ToString() ?? "";
        public string SelectedCustomerLoyaltyLevel => SelectedJob?.Customer?.LoyaltyLevel ?? "";
        public int SelectedCustomerLoyaltyPoints => SelectedJob?.Customer?.LoyaltyPoints ?? 0;
        public decimal SelectedCustomerTotalSpent => SelectedJob?.Customer?.TotalSpent ?? 0;
        public int SelectedCustomerTotalPurchaseCount => SelectedJob?.Customer?.TotalPurchaseCount ?? 0;
        public DateTime? SelectedCustomerLastInteraction => SelectedJob?.Customer?.LastInteractionDate;
        public string SelectedCustomerType => SelectedJob?.Customer?.Type.ToString() ?? "";
        public string SelectedCustomerCode => SelectedJob?.Customer?.CustomerCode ?? "";
        public string SelectedCustomerCompanyName => SelectedJob?.Customer?.CompanyName ?? "";
        public string SelectedCustomerTcKimlikNo => _personalDataProtection.Protect(SelectedJob?.Customer?.TcKimlikNo, PersonalDataKind.NationalIdentity);
        public bool HasCustomerCompany => !string.IsNullOrWhiteSpace(SelectedJob?.Customer?.CompanyName);
        public bool HasCustomerNotes => !string.IsNullOrWhiteSpace(SelectedJob?.Customer?.Notes);
        public ObservableCollection<ServiceJobHistory> JobHistory { get; set; } = new();
        public ObservableCollection<ServiceJobItem> CurrentJobItems { get; set; } = new();
        public ObservableCollection<Product> Products { get; set; } = new();
        public ObservableCollection<string> PhotoPaths { get; set; } = new();

        // Yeni Not
        private string _newNoteText = string.Empty;
        public string NewNoteText
        {
            get => _newNoteText;
            set
            {
                if (SetProperty(ref _newNoteText, value))
                {
                    OnPropertyChanged(nameof(IsDirty));
                }
            }
        }

        // Parça Ekleme
        private Product? _selectedProductToAdd;
        public Product? SelectedProductToAdd
        {
            get => _selectedProductToAdd;
            set
            {
                if (SetProperty(ref _selectedProductToAdd, value))
                {
                    if (value != null)
                        UnitPriceToAdd = value.SalePrice;
                    AddItemToJobCommand.NotifyCanExecuteChanged();
                }
            }
        }
        private int _quantityToAdd = 1;
        public int QuantityToAdd
        {
            get => _quantityToAdd;
            set
            {
                if (SetProperty(ref _quantityToAdd, value))
                {
                    OnPropertyChanged(nameof(PartValidationError));
                    OnPropertyChanged(nameof(HasPartValidationError));
                    AddItemToJobCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private decimal _unitPriceToAdd;
        public decimal UnitPriceToAdd
        {
            get => _unitPriceToAdd;
            set
            {
                if (SetProperty(ref _unitPriceToAdd, value))
                {
                    OnPropertyChanged(nameof(PartValidationError));
                    OnPropertyChanged(nameof(HasPartValidationError));
                    AddItemToJobCommand.NotifyCanExecuteChanged();
                }
            }
        }

        // Maliyet
        public decimal MaterialTotal => CurrentJobItems.Sum(x => x.UnitPrice * x.QuantityUsed);
        public decimal GrandTotal => SelectedJob == null
            ? 0m
            : FinancialCalculator.RoundMoney(Math.Max(0m, MaterialTotal + SelectedJob.LaborCost + SelectedJob.TaxAmount - SelectedJob.DiscountAmount));

        // ===== WORKFLOW COMMANDS =====

        public RepairListViewModel(
            IServiceProvider serviceProvider,
            IToastService toastService,
            IServiceJobCommandService serviceJobCommandService,
            IPersonalDataProtectionService personalDataProtection,
            PdfService pdfService)
        {
            _serviceProvider = serviceProvider;
            _toastService = toastService;
            _serviceJobCommandService = serviceJobCommandService;
            _personalDataProtection = personalDataProtection;
            _pdfService = pdfService;

            AllRepairJobs = new ObservableCollection<RepairJobDisplayItem>();
            StatusOptions = new ObservableCollection<RepairStatusOption>();

            InitializeStatusOptions();

            // Commands

            // Workflow Commands

            // CollectionView
            FilteredRepairJobs = CollectionViewSource.GetDefaultView(AllRepairJobs);
            FilteredRepairJobs.Filter = FilterRepairJobs;
            FilteredRepairJobs.CollectionChanged += (s, e) => 
            {
                OnPropertyChanged(nameof(TotalCount));
                OnPropertyChanged(nameof(PendingCount));
                OnPropertyChanged(nameof(InProgressCount));
                OnPropertyChanged(nameof(DeliveredCount));
            };

            // Canlı sekme senkronizasyonu (EventAggregator)
            if (!_isSubscribed)
            {
                EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
                _isSubscribed = true;
            }

            // Load Initial Data
            InitializeAsync().SafeFireAndForget("RepairListViewModel.InitializeAsync");
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (evt.Scope is not ("ServiceJob" or "Stock" or "CustomerLedger")) return;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null) return;
            _ = dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    if (IsBusy) return;
                    await RefreshAsync();
                    if (SelectedJob != null)
                    {
                        await LoadFullJobAsync(SelectedJob.Id);
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Debug(ex, "RepairListViewModel canlı senkron yenilemesi atlandı.");
                }
            });
        }

        public void Dispose()
        {
            if (_isSubscribed)
            {
                EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
                _isSubscribed = false;
            }
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _productSearchCts?.Cancel();
            _productSearchCts?.Dispose();
            _shelfSearchCts?.Cancel();
            _shelfSearchCts?.Dispose();
            _selectionCts?.Cancel();
            _selectionCts?.Dispose();
        }

        private async Task DebounceSearchAsync()
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;
            try
            {
                await Task.Delay(250, ct);
                await RefreshAsync();
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Tamir araması iptal edildi.");
            }
        }

        private async Task DebounceProductSearchAsync(string query)
        {
            _productSearchCts?.Cancel();
            _productSearchCts?.Dispose();
            _productSearchCts = new CancellationTokenSource();
            var ct = _productSearchCts.Token;
            try
            {
                await Task.Delay(250, ct);
                await LoadProductsAsync(query, ct);
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Parça ürün araması iptal edildi.");
            }
        }

        private void SyncStatusOptionSelection()
        {
            foreach (var opt in StatusOptions)
            {
                opt.IsSelected = opt.Status == SelectedStatus;
            }
        }

        private async Task InitializeAsync()
        {
            await LoadProductsAsync(null, CancellationToken.None);
            await LoadTechnicianFilterOptionsAsync();
            await RefreshAsync();
        }

        // ===== DATA LOADING (Async + Scoped DbContext) =====

        private async Task LoadProductsAsync(string? query = null, CancellationToken ct = default)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var q = ctx.Products.AsNoTracking();
                if (!string.IsNullOrWhiteSpace(query))
                {
                    var pattern = $"%{query.Trim()}%";
                    q = q.Where(p =>
                        EF.Functions.ILike(p.ProductName, pattern) ||
                        (p.SKU != null && EF.Functions.ILike(p.SKU, pattern)));
                }

                var products = await q
                    .OrderBy(p => p.ProductName)
                    .Take(30)
                    .ToListAsync(ct);

                if (ct.IsCancellationRequested) return;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    Products.Clear();
                    foreach (var p in products) Products.Add(p);
                });
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Ürün yükleme iptal edildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Ürünler yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadFullJobAsync(int id)
        {
            _selectionCts?.Cancel();
            _selectionCts?.Dispose();
            _selectionCts = new CancellationTokenSource();
            var ct = _selectionCts.Token;
            var version = Interlocked.Increment(ref _selectionVersion);

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var job = await ctx.ServiceJobs.AsNoTracking()
                    .Include(j => j.Customer)
                    .FirstOrDefaultAsync(j => j.Id == id, ct);

                if (ct.IsCancellationRequested || version != _selectionVersion) return;

                if (job != null)
                {
                    SelectedJob = job;
                    await LoadHistoryAsync(id);
                    if (ct.IsCancellationRequested || version != _selectionVersion) return;
                    await LoadJobItemsAsync(id);
                    if (ct.IsCancellationRequested || version != _selectionVersion) return;
                    await LoadEvidenceVaultAsync(id, ct);
                    if (ct.IsCancellationRequested || version != _selectionVersion) return;
                    await LoadRepeatShieldAndWorkshopMemoryAsync(job, ct);
                    if (ct.IsCancellationRequested || version != _selectionVersion) return;
                    await LoadPartReadinessAsync(id, ct);
                    if (ct.IsCancellationRequested || version != _selectionVersion) return;
                    await LoadCustomerDmsSummaryAsync(job.CustomerId, ct);
                    NotifyDeliveryChecklistChanged();
                }
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "İş detayı yükleme iptal edildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"İş detayı yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadHistoryAsync(int jobId)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var history = await ctx.ServiceJobHistories.AsNoTracking()
                    .Where(h => h.ServiceJobId == jobId)
                    .OrderByDescending(h => h.Date)
                    .ToListAsync();

                foreach (var h in history)
                {
                    if (h.Date.Kind == DateTimeKind.Utc)
                    {
                        h.Date = h.Date.ToLocalTime();
                    }
                    else if (h.Date.Kind == DateTimeKind.Unspecified)
                    {
                        h.Date = DateTime.SpecifyKind(h.Date, DateTimeKind.Utc).ToLocalTime();
                    }
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    JobHistory.Clear();
                    foreach (var h in history) JobHistory.Add(h);
                });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Geçmiş yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadJobItemsAsync(int jobId)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var items = await ctx.ServiceJobItems.AsNoTracking()
                    .Include(i => i.Product)
                    .Where(i => i.ServiceJobId == jobId)
                    .ToListAsync();

                Application.Current.Dispatcher.Invoke(() =>
                {
                    CurrentJobItems.Clear();
                    foreach (var item in items) CurrentJobItems.Add(item);
                    NotifyCostChanged();
                });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Parça listesi yüklenemedi: {ex.Message}");
            }
        }

        private void LoadPhotoGallery()
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                PhotoPaths.Clear();
                if (SelectedJob == null || string.IsNullOrEmpty(SelectedJob.PhotoPathsJson)) return;

                try
                {
                    var paths = System.Text.Json.JsonSerializer.Deserialize<System.Collections.Generic.List<string>>(SelectedJob.PhotoPathsJson);
                    if (paths != null)
                        foreach (var p in paths) PhotoPaths.Add(p);
                }
                catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "RepairListViewModel.cs"); }
            });
        }

        private void NotifyCostChanged()
        {
            OnPropertyChanged(nameof(MaterialTotal));
            OnPropertyChanged(nameof(GrandTotal));
        }

        // ===== WORKFLOW ACTIONS (Async) =====

        private bool CanRunStatusAction() => !IsBusy && SelectedJob != null;

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task UpdateStatusAsync(RepairStatus? newStatus)
        {
            if (IsBusy || SelectedJob == null || newStatus == null) return;
            IsOtherStatusMenuOpen = false;

            if (!RepairStatusHelper.CanTransition(SelectedJob.RepairStatus, newStatus.Value, out var transitionError))
            {
                _toastService.ShowWarning(transitionError ?? "Geçersiz durum geçişi.");
                return;
            }

            if (newStatus == RepairStatus.Delivered)
            {
                OpenDeliveryBar();
                return;
            }

            if (newStatus == RepairStatus.InRepair && !SelectedJob.IsCustomerApproved)
            {
                IsUnapprovedRepairWarningOpen = true;
                return;
            }

            if (newStatus == RepairStatus.InRepair && HasMissingParts)
            {
                IsPartReadinessWarningOpen = true;
                return;
            }

            await ExecuteStatusChangeCoreAsync(newStatus.Value);
        }

        private async Task ExecuteStatusChangeCoreAsync(RepairStatus newStatus, string? overrideNote = null)
        {
            if (IsBusy || SelectedJob == null) return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var combinedNote = string.IsNullOrWhiteSpace(overrideNote)
                    ? NewNoteText
                    : (string.IsNullOrWhiteSpace(NewNoteText) ? overrideNote : $"{overrideNote} | {NewNoteText}");
                var result = await _serviceJobCommandService.ChangeRepairStatusAsync(
                    jobId,
                    newStatus,
                    actor,
                    combinedNote);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.RepairStatus = newStatus;
                SelectedJob.Status = result.Value.CurrentStatus;
                if (result.Value.CurrentStatus == JobStatus.Cancelled)
                {
                    SelectedJob.IsStockReserved = false;
                }
                NewNoteText = string.Empty;
                NotifyBenchAndBurnInChanged();

                // Parça Bekliyor'a geçildiğinde otomatik +2 gün takip önerisi
                if (newStatus == RepairStatus.WaitingForParts && !SelectedJob.NextFollowUpUtc.HasValue)
                {
                    var autoFollowUpUtc = DateTime.UtcNow.AddDays(2);
                    await _serviceJobCommandService.UpdateFollowUpAndApprovalAsync(
                        jobId,
                        autoFollowUpUtc,
                        "Parça tedarik takibi (otomatik +2 gün)",
                        null,
                        null,
                        actor);
                    SelectedJob.NextFollowUpUtc = autoFollowUpUtc;
                    SelectedJob.FollowUpNote = "Parça tedarik takibi (otomatik +2 gün)";
                }

                HydrateB2FieldsFromJob(SelectedJob);
                await LoadHistoryAsync(jobId);

                var listItem = AllRepairJobs.FirstOrDefault(x => x.Id == jobId);
                if (listItem != null)
                {
                    listItem.RepairStatus = newStatus;
                    FilteredRepairJobs.Refresh();
                }

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess($"Durum güncellendi: {listItem?.StatusDisplay}");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Durum güncellenemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task AddNoteAsync()
        {
            if (IsBusy || SelectedJob == null || string.IsNullOrWhiteSpace(NewNoteText)) return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var result = await _serviceJobCommandService.AddJobNoteAsync(
                    jobId,
                    NewNoteText,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                NewNoteText = string.Empty;
                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Teknik not eklendi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Not eklenemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanAddPart))]
        private async Task AddItemToJobAsync()
        {
            if (IsBusy || SelectedJob == null || SelectedProductToAdd == null) return;
            if (SelectedJob.Status == JobStatus.Completed || SelectedJob.IsStockDeducted)
            {
                _toastService.ShowWarning("Tamamlanmış veya stoğu düşülmüş iş emrine parça eklenemez.");
                return;
            }

            IsBusy = true;
            try
            {
                var newItem = new ServiceJobItem
                {
                    ServiceJobId = SelectedJob.Id,
                    ProductId = SelectedProductToAdd.Id,
                    Product = SelectedProductToAdd,
                    QuantityUsed = QuantityToAdd,
                    UnitPrice = UnitPriceToAdd,
                    UnitCost = SelectedProductToAdd.PurchasePrice
                };

                var proposedItems = CurrentJobItems.Concat([newItem]).ToList();
                var save = await _serviceJobCommandService.SaveAsync(new ServiceJobSaveRequest(
                    SelectedJob,
                    proposedItems,
                    true,
                    App.CurrentUser?.Username ?? "Sistem"));
                if (save.IsFailure)
                {
                    _toastService.ShowError(save.Error);
                    return;
                }

                await LoadJobItemsAsync(SelectedJob.Id);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", SelectedJob.Id));

                _toastService.ShowSuccess($"{SelectedProductToAdd.ProductName} eklendi");
                SelectedProductToAdd = null;
                QuantityToAdd = 1;
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Parça eklenemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanModifyParts))]
        private async Task RemoveItemFromJobAsync(object? param)
        {
            if (IsBusy || param is not ServiceJobItem item || SelectedJob == null) return;
            if (SelectedJob.Status == JobStatus.Completed || SelectedJob.IsStockDeducted)
            {
                _toastService.ShowWarning("Tamamlanmış veya stoğu düşülmüş iş emrinden parça kaldırılamaz.");
                return;
            }

            IsBusy = true;
            try
            {
                var proposedItems = CurrentJobItems.Where(existing => existing.Id != item.Id).ToList();
                var save = await _serviceJobCommandService.SaveAsync(new ServiceJobSaveRequest(
                    SelectedJob,
                    proposedItems,
                    true,
                    App.CurrentUser?.Username ?? "Sistem"));
                if (save.IsFailure)
                {
                    _toastService.ShowError(save.Error);
                    return;
                }

                await LoadJobItemsAsync(SelectedJob.Id);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", SelectedJob.Id));
                _toastService.ShowSuccess("Parça kaldırıldı");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Parça kaldırılamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private void OpenDeliveryBar()
        {
            if (SelectedJob == null) return;
            if (SelectedJob.Status == JobStatus.Pending)
            {
                _toastService.ShowWarning("Teslim etmeden önce işleme/tamire alınız.");
                return;
            }

            DeliveryPaidAmount = GrandTotal;
            DeliveryReceiverName = SelectedJob.Customer?.FullName ?? string.Empty;
            DeliveryPaymentMethod = "Nakit";
            IsWarrantyFreeDelivery = false;
            IsDeliveryBarOpen = true;
        }

        [RelayCommand]
        private void CancelDeliveryBar() => IsDeliveryBarOpen = false;

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ConfirmDeliveryAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            if (SelectedJob.Status == JobStatus.Pending)
            {
                _toastService.ShowWarning("Teslim etmeden önce işleme/tamire alınız.");
                return;
            }

            if (GrandTotal <= 0m && !IsWarrantyFreeDelivery)
            {
                _toastService.ShowWarning("Tutar sıfır; parça/işçilik girin veya Ücretsiz/Garanti teslimi işaretleyin.");
                return;
            }

            if (HasDeliveryGateWarnings && string.IsNullOrWhiteSpace(DeliveryOverrideReason))
            {
                _toastService.ShowWarning("Teslim kapısında eksik kalem var; eksikleri tamamlayın veya yetkili onay gerekçesi girin.");
                return;
            }

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";

                // Teslimat öncesi parça garantisi / teknik profil değiştiyse kaydet ki CompleteAsync garanti bitişini hesaplasın
                int? desiredWarrantyMonths = EditPartWarrantyMonths > 0 ? EditPartWarrantyMonths : null;
                if (SelectedJob.PartWarrantyMonths != desiredWarrantyMonths ||
                    (SelectedJob.WarrantyScopeNote ?? string.Empty) != (EditWarrantyScopeNote?.Trim() ?? string.Empty))
                {
                    var metaRes = await _serviceJobCommandService.UpdateRepairMetadataAsync(
                        jobId,
                        BuildCurrentDeviceProfileJson(),
                        EditAccessories,
                        EditPhysicalCondition,
                        desiredWarrantyMonths,
                        EditWarrantyScopeNote,
                        null,
                        null,
                        actor);
                    if (metaRes.IsFailure)
                    {
                        _toastService.ShowError(metaRes.Error);
                        return;
                    }
                }

                var warrantyTag = IsWarrantyFreeDelivery ? "Garanti İçi / Ücretsiz Teslim" : $"Ödeme: {DeliveryPaidAmount:N2} ₺ ({DeliveryPaymentMethod})";
                var receiverTag = string.IsNullOrWhiteSpace(DeliveryReceiverName) ? "" : $" | Teslim Alan: {DeliveryReceiverName.Trim()}";
                var warrantyDurTag = desiredWarrantyMonths.HasValue ? $" | Parça Garantisi: {desiredWarrantyMonths.Value} Ay" : "";
                var overrideTag = HasDeliveryGateWarnings && !string.IsNullOrWhiteSpace(DeliveryOverrideReason)
                    ? $" | Yetkili Teslim Onay Gerekçesi: {DeliveryOverrideReason.Trim()}"
                    : "";
                var userNote = string.IsNullOrWhiteSpace(NewNoteText) ? "" : $" | Not: {NewNoteText.Trim()}";
                var completionNote = $"{warrantyTag}{receiverTag}{warrantyDurTag}{overrideTag}{userNote}";

                var result = await _serviceJobCommandService.CompleteAsync(
                    jobId,
                    SelectedJob.LaborCost,
                    SelectedJob.DiscountAmount,
                    completionNote,
                    actor);

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                IsDeliveryBarOpen = false;
                DeliveryOverrideReason = string.Empty;
                NewNoteText = string.Empty;
                await LoadFullJobAsync(jobId);

                if (SelectedJob != null)
                {
                    await ArchiveDeliveryPdfAsync(SelectedJob, actor);
                    await LoadEvidenceVaultAsync(jobId, CancellationToken.None);
                }

                var listItem = AllRepairJobs.FirstOrDefault(x => x.Id == jobId);
                if (listItem != null)
                {
                    listItem.RepairStatus = RepairStatus.Delivered;
                    FilteredRepairJobs.Refresh();
                }

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Teslimat tamamlandı; stok, müşteri profili ve arşiv PDF tutanağı kaydedildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Teslimat hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private Task CompleteJobAsync()
        {
            OpenDeliveryBar();
            return Task.CompletedTask;
        }

        // ===== PHOTO MANAGEMENT =====

        [RelayCommand(CanExecute = nameof(CanRunEvidenceAction))]
        private async Task AddPhotoAsync()
        {
            await UploadEvidenceFilesInternalAsync();
        }

        [RelayCommand]
        private void OpenPhoto(string? path)
        {
            var resolved = KamatekCrm.Shared.Services.EvidenceStorageHelper.ResolveFullPath(path);
            if (string.IsNullOrWhiteSpace(resolved) || !System.IO.File.Exists(resolved))
            {
                _toastService.ShowWarning("Kanıt dosyası diskte bulunamadı veya taşınmış.");
                return;
            }

            new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo(resolved) { UseShellExecute = true }
            }.Start();
        }

        // ===== INITIALIZATION & FILTERS =====

        private void InitializeStatusOptions()
        {
            StatusOptions.Add(new RepairStatusOption { Status = null, DisplayName = "Tümü", IsSelected = true });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Registered, DisplayName = "Kayıt Açıldı" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Pending, DisplayName = "Beklemede" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Diagnosing, DisplayName = "Arıza Tespiti" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.WaitingForParts, DisplayName = "Parça Bekliyor" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.SentToFactory, DisplayName = "Fabrikada" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.ReturnedFromFactory, DisplayName = "Fabrikadan Geldi" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.InRepair, DisplayName = "Tamirde" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Testing, DisplayName = "Test" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.ReadyForPickup, DisplayName = "Teslime Hazır" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Completed, DisplayName = "Tamamlandı" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Delivered, DisplayName = "Teslim Edildi" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Unrepairable, DisplayName = "İade / Hurda" });
            StatusOptions.Add(new RepairStatusOption { Status = RepairStatus.Cancelled, DisplayName = "İptal" });
        }

        private bool CanRefresh() => !IsBusy;

        [RelayCommand(CanExecute = nameof(CanRefresh))]
        private async Task RefreshAsync()
        {
            if (IsBusy) return;
            IsBusy = true;

            try
            {
                var prevSelectedId = SelectedDisplayItem?.Id ?? SelectedJob?.Id;

                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var baseQuery = ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.WorkOrderType == WorkOrderType.Repair);

                // Tek SQL GroupBy sorgusu ile tüm DB KPI sayıları
                var statusCounts = await baseQuery
                    .GroupBy(j => j.RepairStatus)
                    .Select(g => new { Status = g.Key, Count = g.Count() })
                    .ToListAsync();

                int dbTotal = statusCounts.Sum(x => x.Count);
                int pendingCnt = statusCounts.Where(x => x.Status is RepairStatus.Registered or RepairStatus.Pending or RepairStatus.WaitingForParts).Sum(x => x.Count);
                int inProgCnt = statusCounts.Where(x => x.Status is RepairStatus.Diagnosing or RepairStatus.InProgress or RepairStatus.InRepair or RepairStatus.Testing or RepairStatus.SentToFactory or RepairStatus.ReturnedFromFactory).Sum(x => x.Count);
                int readyCnt = statusCounts.Where(x => x.Status == RepairStatus.ReadyForPickup).Sum(x => x.Count);
                int deliveredCnt = statusCounts.Where(x => x.Status is RepairStatus.Delivered or RepairStatus.Completed).Sum(x => x.Count);

                // Sunucu taraflı filtreleme (UTC gün sınırları + PostgreSQL ILike)
                var filtered = baseQuery;
                if (SelectedStatus.HasValue)
                {
                    var st = SelectedStatus.Value;
                    filtered = filtered.Where(j => j.RepairStatus == st);
                }

                if (StartDate.HasValue)
                {
                    var startUtc = DateTime.SpecifyKind(StartDate.Value.Date, DateTimeKind.Local).ToUniversalTime();
                    filtered = filtered.Where(j => j.CreatedDate >= startUtc);
                }

                if (EndDate.HasValue)
                {
                    var endExclusiveUtc = DateTime.SpecifyKind(EndDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
                    filtered = filtered.Where(j => j.CreatedDate < endExclusiveUtc);
                }

                if (!string.IsNullOrWhiteSpace(ShelfFilterText))
                {
                    var shelfPat = $"%{ShelfFilterText.Trim()}%";
                    filtered = filtered.Where(j => j.BenchLocation != null && EF.Functions.ILike(j.BenchLocation, shelfPat));
                }

                if (!string.IsNullOrWhiteSpace(SelectedTechnicianFilter) && SelectedTechnicianFilter != "Tüm Teknisyenler")
                {
                    var tech = SelectedTechnicianFilter;
                    filtered = filtered.Where(j => j.AssignedTechnician == tech);
                }

                if (IsTriageModeActive)
                {
                    filtered = filtered.Where(j =>
                        j.Status != JobStatus.Completed &&
                        j.Status != JobStatus.Cancelled &&
                        j.RepairStatus != RepairStatus.Delivered &&
                        j.RepairStatus != RepairStatus.Unrepairable);
                }
                else if (IsTodayFollowUpFilterActive)
                {
                    var endOfTodayUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(1), DateTimeKind.Local).ToUniversalTime();
                    filtered = filtered.Where(j =>
                        j.Status != JobStatus.Completed &&
                        j.Status != JobStatus.Cancelled &&
                        j.NextFollowUpUtc != null &&
                        j.NextFollowUpUtc < endOfTodayUtc);
                }

                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    var raw = SearchText.Trim();
                    var pattern = $"%{raw}%";
                    var digits = new string(raw.Where(char.IsDigit).ToArray());
                    int.TryParse(digits, out var parsedId);

                    filtered = filtered.Where(j =>
                        (parsedId > 0 && j.Id == parsedId) ||
                        (j.Customer != null && (EF.Functions.ILike(j.Customer.FullName, pattern) || EF.Functions.ILike(j.Customer.PhoneNumber, pattern))) ||
                        (j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, pattern)) ||
                        (j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, pattern)) ||
                        (j.SerialNumber != null && EF.Functions.ILike(j.SerialNumber, pattern)) ||
                        (j.BenchLocation != null && EF.Functions.ILike(j.BenchLocation, pattern)) ||
                        EF.Functions.ILike(j.Description, pattern));
                }

                int filteredTotal = await filtered.CountAsync();
                int maxPage = Math.Max(1, (int)Math.Ceiling(filteredTotal / (double)PageSize));
                if (_currentPage > maxPage)
                {
                    _currentPage = maxPage;
                    OnPropertyChanged(nameof(CurrentPage));
                }

                var nowUtc = DateTime.UtcNow;
                var ordered = IsTriageModeActive
                    ? filtered
                        .OrderByDescending(j => j.SlaDeadline != null && j.SlaDeadline < nowUtc)
                        .ThenByDescending(j => j.IsRepeatRepair)
                        .ThenByDescending(j => j.Priority)
                        .ThenBy(j => j.ModifiedDate ?? j.CreatedDate)
                    : SelectedSortOption switch
                    {
                        "En Eski" => filtered.OrderBy(j => j.CreatedDate).ThenBy(j => j.Id),
                        "Duruma Göre" => filtered.OrderBy(j => j.RepairStatus).ThenByDescending(j => j.CreatedDate),
                        "Tutara Göre" => filtered.OrderByDescending(j => j.TotalAmount).ThenByDescending(j => j.Id),
                        _ => filtered.OrderByDescending(j => j.CreatedDate).ThenByDescending(j => j.Id)
                    };

                var pageRows = await ordered
                    .Skip((_currentPage - 1) * PageSize)
                    .Take(PageSize)
                    .Select(j => new
                    {
                        j.Id,
                        CustomerName = j.Customer != null ? j.Customer.FullName : "Bilinmiyor",
                        CustomerPhone = j.Customer != null ? j.Customer.PhoneNumber : "",
                        j.DeviceBrand,
                        j.DeviceModel,
                        j.SerialNumber,
                        j.RepairStatus,
                        j.Status,
                        j.Priority,
                        j.SlaDeadline,
                        j.AssignedTechnician,
                        j.IsStockReserved,
                        j.IsStockDeducted,
                        j.ModifiedDate,
                        j.NextFollowUpUtc,
                        j.CreatedDate,
                        Price = j.TotalAmount > 0 ? j.TotalAmount : j.Price,
                        j.Description,
                        j.PhotoPathsJson,
                        j.BenchLocation,
                        j.BenchPausedAtUtc,
                        j.IsRepeatRepair,
                        j.BurnInTargetEndUtc
                    })
                    .ToListAsync();

                Application.Current.Dispatcher.Invoke(() =>
                {
                    TotalDbCount = dbTotal;
                    PendingCount = pendingCnt;
                    InProgressCount = inProgCnt;
                    ReadyForPickupCount = readyCnt;
                    DeliveredCount = deliveredCnt;
                    FilteredCount = filteredTotal;

                    AllRepairJobs.Clear();
                    foreach (var job in pageRows)
                    {
                        AllRepairJobs.Add(new RepairJobDisplayItem
                        {
                            Id = job.Id,
                            TicketNo = $"#TK-{job.Id:D4}",
                            CustomerName = job.CustomerName ?? "Bilinmiyor",
                            CustomerPhone = job.CustomerPhone ?? "",
                            DeviceBrand = job.DeviceBrand ?? "",
                            DeviceModel = job.DeviceModel ?? "",
                            SerialNumber = job.SerialNumber ?? "",
                            RepairStatus = job.RepairStatus,
                            CreatedDate = job.CreatedDate,
                            Price = job.Price,
                            Description = job.Description ?? "",
                            PhotoPathsJson = job.PhotoPathsJson,
                            BenchLocation = job.BenchLocation ?? "",
                            IsBenchPaused = job.BenchPausedAtUtc.HasValue,
                            IsRepeatRepair = job.IsRepeatRepair,
                            JobStatus = job.Status,
                            Priority = job.Priority,
                            SlaDeadline = job.SlaDeadline,
                            ModifiedDate = job.ModifiedDate,
                            NextFollowUpUtc = job.NextFollowUpUtc,
                            IsStockReserved = job.IsStockReserved,
                            IsStockDeducted = job.IsStockDeducted,
                            AssignedTechnician = job.AssignedTechnician ?? "",
                            BurnInTargetEndUtc = job.BurnInTargetEndUtc
                        });
                    }

                    if (prevSelectedId.HasValue)
                    {
                        var preserved = AllRepairJobs.FirstOrDefault(x => x.Id == prevSelectedId.Value);
                        if (preserved != null)
                        {
                            _selectedDisplayItem = preserved;
                            OnPropertyChanged(nameof(SelectedDisplayItem));
                        }
                    }
                });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Veriler yüklenirken hata: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool FilterRepairJobs(object obj) => true;

        [RelayCommand(CanExecute = nameof(HasPreviousPage))]
        private void PreviousPage() => CurrentPage--;

        [RelayCommand(CanExecute = nameof(HasNextPage))]
        private void NextPage() => CurrentPage++;

        [RelayCommand]
        private void ClearSearch() => SearchText = string.Empty;

        // @anchor: repair-barcode-scan-to-open
        [RelayCommand]
        private async Task ExactCodeOrSerialJumpAsync()
        {
            var raw = (SearchText ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(raw)) return;

            var cleaned = raw;
            if (cleaned.StartsWith("kamatek://job/", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned["kamatek://job/".Length..];
            if (cleaned.StartsWith("#TK-", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[4..];
            else if (cleaned.StartsWith("TK-", StringComparison.OrdinalIgnoreCase))
                cleaned = cleaned[3..];
            else if (cleaned.StartsWith("#", StringComparison.Ordinal))
                cleaned = cleaned[1..];

            var parsedId = int.TryParse(cleaned.Trim(), out var idVal) && idVal > 0 ? idVal : 0;
            var normalizedSerial = raw.ToUpperInvariant();

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();

                var query = ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.WorkOrderType == WorkOrderType.Repair);

                var match = parsedId > 0
                    ? await query.Where(j => j.Id == parsedId)
                        .Select(j => new
                        {
                            j.Id,
                            CustomerName = j.Customer != null ? j.Customer.FullName : "Bilinmiyor",
                            CustomerPhone = j.Customer != null ? j.Customer.PhoneNumber : "",
                            j.DeviceBrand,
                            j.DeviceModel,
                            j.SerialNumber,
                            j.RepairStatus,
                            j.Status,
                            j.Priority,
                            j.SlaDeadline,
                            j.AssignedTechnician,
                            j.IsStockReserved,
                            j.IsStockDeducted,
                            j.ModifiedDate,
                            j.NextFollowUpUtc,
                            j.CreatedDate,
                            Price = j.TotalAmount > 0 ? j.TotalAmount : j.Price,
                            j.Description,
                            j.PhotoPathsJson,
                            j.BenchLocation,
                            j.BenchPausedAtUtc,
                            j.IsRepeatRepair,
                            j.BurnInTargetEndUtc
                        })
                        .FirstOrDefaultAsync()
                    : await query.Where(j => j.SerialNumber != null && j.SerialNumber.ToUpper() == normalizedSerial)
                        .OrderByDescending(j => j.CreatedDate)
                        .Select(j => new
                        {
                            j.Id,
                            CustomerName = j.Customer != null ? j.Customer.FullName : "Bilinmiyor",
                            CustomerPhone = j.Customer != null ? j.Customer.PhoneNumber : "",
                            j.DeviceBrand,
                            j.DeviceModel,
                            j.SerialNumber,
                            j.RepairStatus,
                            j.Status,
                            j.Priority,
                            j.SlaDeadline,
                            j.AssignedTechnician,
                            j.IsStockReserved,
                            j.IsStockDeducted,
                            j.ModifiedDate,
                            j.NextFollowUpUtc,
                            j.CreatedDate,
                            Price = j.TotalAmount > 0 ? j.TotalAmount : j.Price,
                            j.Description,
                            j.PhotoPathsJson,
                            j.BenchLocation,
                            j.BenchPausedAtUtc,
                            j.IsRepeatRepair,
                            j.BurnInTargetEndUtc
                        })
                        .FirstOrDefaultAsync();

                if (match == null)
                {
                    return;
                }

                var existing = AllRepairJobs.FirstOrDefault(x => x.Id == match.Id);
                if (existing == null)
                {
                    var injected = new RepairJobDisplayItem
                    {
                        Id = match.Id,
                        TicketNo = $"#TK-{match.Id:D4}",
                        CustomerName = match.CustomerName ?? "Bilinmiyor",
                        CustomerPhone = match.CustomerPhone ?? "",
                        DeviceBrand = match.DeviceBrand ?? "",
                        DeviceModel = match.DeviceModel ?? "",
                        SerialNumber = match.SerialNumber ?? "",
                        RepairStatus = match.RepairStatus,
                        CreatedDate = match.CreatedDate,
                        Price = match.Price,
                        Description = match.Description ?? "",
                        PhotoPathsJson = match.PhotoPathsJson,
                        BenchLocation = match.BenchLocation ?? "",
                        IsBenchPaused = match.BenchPausedAtUtc.HasValue,
                        IsRepeatRepair = match.IsRepeatRepair,
                        JobStatus = match.Status,
                        Priority = match.Priority,
                        SlaDeadline = match.SlaDeadline,
                        ModifiedDate = match.ModifiedDate,
                        NextFollowUpUtc = match.NextFollowUpUtc,
                        IsStockReserved = match.IsStockReserved,
                        IsStockDeducted = match.IsStockDeducted,
                        AssignedTechnician = match.AssignedTechnician ?? "",
                        BurnInTargetEndUtc = match.BurnInTargetEndUtc
                    };
                    AllRepairJobs.Insert(0, injected);
                    existing = injected;
                }

                SelectedDisplayItem = existing;
                _toastService.ShowSuccess($"Barkod eşleşti: #{match.Id:D6} açıldı.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Barkod okut-aç sorgusu atlandı.");
            }
        }

        [RelayCommand]
        private void EscapeAction()
        {
            if (IsPartReturnPopoverOpen) { CancelPartReturnPopover(); return; }
            if (IsOtherStatusMenuOpen) { IsOtherStatusMenuOpen = false; return; }
            if (IsDocumentsMenuOpen) { IsDocumentsMenuOpen = false; return; }
            if (IsFollowUpPopoverOpen) { IsFollowUpPopoverOpen = false; return; }
            if (IsWhatsAppPopoverOpen) { IsWhatsAppPopoverOpen = false; return; }
            if (IsUnapprovedRepairWarningOpen) { IsUnapprovedRepairWarningOpen = false; return; }
            if (IsQuoteWhatsAppPreviewOpen) { IsQuoteWhatsAppPreviewOpen = false; return; }
            if (IsQuoteApprovalFormOpen) { IsQuoteApprovalFormOpen = false; return; }
            if (IsEditingJobDetails) { CancelEditJobDetails(); return; }
            if (IsPartReadinessWarningOpen) { IsPartReadinessWarningOpen = false; return; }
            if (IsAdvancedFiltersOpen) { IsAdvancedFiltersOpen = false; return; }
            if (IsBenchPopoverOpen)
            {
                IsBenchPopoverOpen = false;
                return;
            }
            if (IsDeliveryBarOpen)
            {
                IsDeliveryBarOpen = false;
                return;
            }
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                SearchText = string.Empty;
            }
        }

        [RelayCommand]
        private void SelectStatusFilter(RepairStatus? status)
        {
            SelectedStatus = status;
        }

        [RelayCommand]
        private void ClearFilters()
        {
            _searchText = string.Empty;
            _shelfFilterText = string.Empty;
            _selectedStatus = null;
            _startDate = null;
            _endDate = null;
            _isTriageModeActive = false;
            _isTodayFollowUpFilterActive = false;
            _selectedTechnicianFilter = "Tüm Teknisyenler";
            _currentPage = 1;
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(ShelfFilterText));
            OnPropertyChanged(nameof(HasShelfFilter));
            OnPropertyChanged(nameof(SelectedStatus));
            OnPropertyChanged(nameof(IsTriageModeActive));
            OnPropertyChanged(nameof(IsTodayFollowUpFilterActive));
            OnPropertyChanged(nameof(SelectedTechnicianFilter));
            OnPropertyChanged(nameof(StartDate));
            OnPropertyChanged(nameof(EndDate));
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(HasActiveFilters));
            SyncStatusOptionSelection();
            RefreshAsync().SafeFireAndForget("RepairListViewModel.ClearFilters");
        }

        [RelayCommand]
        private async Task CreateNewRepair(object? parameter)
        {
            var faultVm = _serviceProvider.GetRequiredService<FaultTicketViewModel>();
            var regWindow = new Views.FaultTicketWindow(faultVm)
            {
                Owner = Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            };
            if (WpfDialogService.ShowModalWindow(regWindow) == true)
            {
                await RefreshAsync();
                if (regWindow.CreatedJobId.HasValue)
                {
                    var createdItem = AllRepairJobs.FirstOrDefault(x => x.Id == regWindow.CreatedJobId.Value);
                    if (createdItem != null)
                    {
                        SelectedDisplayItem = createdItem;
                    }
                    else
                    {
                        _toastService.ShowInfo($"Kayıt #{regWindow.CreatedJobId.Value:D6} oluşturuldu ancak mevcut filtre dışında kaldığı için listede görünmüyor.");
                    }
                }
            }
        }

    }

    /// <summary>
    /// Tamir işi görüntüleme modeli (INotifyPropertyChanged + tema fırçaları, 0 hex tahsisi)
    /// </summary>
    public class RepairJobDisplayItem : ObservableObject
    {
        public int Id { get; set; }
        public string TicketNo { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;
        public string CustomerPhone { get; set; } = string.Empty;
        public string DeviceBrand { get; set; } = string.Empty;
        public string DeviceModel { get; set; } = string.Empty;
        public string SerialNumber { get; set; } = string.Empty;

        private RepairStatus _repairStatus;
        public RepairStatus RepairStatus
        {
            get => _repairStatus;
            set
            {
                if (SetProperty(ref _repairStatus, value))
                {
                    OnPropertyChanged(nameof(StatusDisplay));
                    OnPropertyChanged(nameof(StatusColor));
                    OnPropertyChanged(nameof(StatusBgColor));
                }
            }
        }

        public DateTime CreatedDate { get; set; }
        public DateTime CreatedDateLocal => CreatedDate.Kind == DateTimeKind.Utc
            ? CreatedDate.ToLocalTime()
            : DateTime.SpecifyKind(CreatedDate, DateTimeKind.Utc).ToLocalTime();
        public decimal Price { get; set; }
        public string Description { get; set; } = string.Empty;
        public string? PhotoPathsJson { get; set; }

        // Computed
        public string DeviceDisplay => $"{DeviceBrand} {DeviceModel}".Trim();
        public int DaysInShop => Math.Max(0, (DateTime.UtcNow - CreatedDate).Days);

        private string _benchLocation = string.Empty;
        public string BenchLocation
        {
            get => _benchLocation;
            set
            {
                if (SetProperty(ref _benchLocation, value))
                {
                    OnPropertyChanged(nameof(HasBenchLocation));
                    OnPropertyChanged(nameof(BenchPillDisplay));
                }
            }
        }

        private bool _isBenchPaused;
        public bool IsBenchPaused
        {
            get => _isBenchPaused;
            set => SetProperty(ref _isBenchPaused, value);
        }

        private DateTime? _burnInTargetEndUtc;
        public DateTime? BurnInTargetEndUtc
        {
            get => _burnInTargetEndUtc;
            set
            {
                if (SetProperty(ref _burnInTargetEndUtc, value))
                    OnPropertyChanged(nameof(IsBurnInExpired));
            }
        }

        public bool IsBurnInExpired =>
            BurnInTargetEndUtc.HasValue &&
            BurnInTargetEndUtc.Value <= DateTime.UtcNow &&
            RepairStatus is not (RepairStatus.ReadyForPickup or RepairStatus.Delivered or RepairStatus.Completed or RepairStatus.Cancelled);

        public bool IsRepeatRepair { get; set; }
        public JobStatus JobStatus { get; set; }
        public JobPriority Priority { get; set; } = JobPriority.Normal;
        public DateTime? SlaDeadline { get; set; }
        public DateTime? ModifiedDate { get; set; }
        public DateTime? NextFollowUpUtc { get; set; }
        public bool IsStockReserved { get; set; }
        public bool IsStockDeducted { get; set; }
        public string AssignedTechnician { get; set; } = string.Empty;

        public bool IsTerminal =>
            JobStatus is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered ||
            RepairStatus is RepairStatus.Delivered or RepairStatus.Completed or RepairStatus.Unrepairable or RepairStatus.Cancelled;

        public bool IsSlaBreachedAlert =>
            !IsTerminal && SlaDeadline.HasValue && SlaDeadline.Value < DateTime.UtcNow;

        public bool IsAgingAlert
        {
            get
            {
                if (IsTerminal || IsSlaBreachedAlert) return false;
                var lastMove = ModifiedDate ?? CreatedDate;
                var hoursSinceMove = (DateTime.UtcNow - lastMove).TotalHours;
                if (RepairStatus is RepairStatus.WaitingForParts or RepairStatus.ReadyForPickup && DaysInShop > 5)
                    return true;
                return hoursSinceMove > 48;
            }
        }

        public bool HasTriageAlert => IsSlaBreachedAlert || IsAgingAlert;

        public string TriageBadgeText
        {
            get
            {
                if (IsSlaBreachedAlert) return "SLA Aşıldı";
                if (!IsAgingAlert) return string.Empty;
                if (RepairStatus == RepairStatus.ReadyForPickup && DaysInShop > 5) return "Rafta Bekliyor";
                return "48s+ Hareketsiz";
            }
        }

        public bool HasPriorityBadge => Priority is JobPriority.Urgent or JobPriority.Critical;
        public string PriorityBadgeText => Priority switch
        {
            JobPriority.Critical => "Kritik",
            JobPriority.Urgent => "Acil",
            _ => string.Empty
        };

        public bool HasBenchLocation => !string.IsNullOrWhiteSpace(BenchLocation);
        public string BenchPillDisplay => HasBenchLocation
            ? $"{BenchLocation} · {DaysInShop}g"
            : $"{DaysInShop} gün";

        public string StatusDisplay => RepairStatus switch
        {
            RepairStatus.Registered => "Kayıt Açıldı",
            RepairStatus.Pending => "Beklemede",
            RepairStatus.Diagnosing => "Arıza Tespiti",
            RepairStatus.WaitingForParts => "Parça Bekliyor",
            RepairStatus.SentToFactory => "Fabrikada",
            RepairStatus.ReturnedFromFactory => "Fabrikadan Geldi",
            RepairStatus.InProgress or RepairStatus.InRepair => "Tamirde",
            RepairStatus.Testing => "Test Aşaması",
            RepairStatus.ReadyForPickup => "Teslime Hazır",
            RepairStatus.Completed => "Tamamlandı",
            RepairStatus.Delivered => "Teslim Edildi",
            RepairStatus.Unrepairable => "İade / Hurda",
            RepairStatus.Cancelled => "İptal Edildi",
            _ => "İşlemde"
        };

        private static System.Windows.Media.Brush ResolveThemeBrush(string key, System.Windows.Media.Brush fallback)
        {
            return Application.Current?.TryFindResource(key) as System.Windows.Media.Brush ?? fallback;
        }

        public System.Windows.Media.Brush StatusColor => RepairStatus switch
        {
            RepairStatus.ReadyForPickup or RepairStatus.Delivered or RepairStatus.Completed =>
                ResolveThemeBrush("StatusSuccessFgBrush", System.Windows.Media.Brushes.SeaGreen),
            RepairStatus.WaitingForParts =>
                ResolveThemeBrush("StatusWarningFgBrush", System.Windows.Media.Brushes.DarkOrange),
            RepairStatus.Unrepairable or RepairStatus.Cancelled =>
                ResolveThemeBrush("StatusErrorFgBrush", System.Windows.Media.Brushes.Crimson),
            RepairStatus.SentToFactory or RepairStatus.ReturnedFromFactory =>
                ResolveThemeBrush("DsManagerFgBrush", System.Windows.Media.Brushes.MediumPurple),
            RepairStatus.Diagnosing or RepairStatus.InProgress or RepairStatus.InRepair or RepairStatus.Testing =>
                ResolveThemeBrush("DsAccentFgBrush", System.Windows.Media.Brushes.DodgerBlue),
            _ => ResolveThemeBrush("DsTextSecondaryBrush", System.Windows.Media.Brushes.SlateGray)
        };

        public System.Windows.Media.Brush StatusBgColor => RepairStatus switch
        {
            RepairStatus.ReadyForPickup or RepairStatus.Delivered or RepairStatus.Completed =>
                ResolveThemeBrush("StatusSuccessBgBrush", System.Windows.Media.Brushes.Transparent),
            RepairStatus.WaitingForParts =>
                ResolveThemeBrush("StatusWarningBgBrush", System.Windows.Media.Brushes.Transparent),
            RepairStatus.Unrepairable or RepairStatus.Cancelled =>
                ResolveThemeBrush("StatusErrorBgBrush", System.Windows.Media.Brushes.Transparent),
            RepairStatus.SentToFactory or RepairStatus.ReturnedFromFactory =>
                ResolveThemeBrush("DsManagerBgBrush", System.Windows.Media.Brushes.Transparent),
            RepairStatus.Diagnosing or RepairStatus.InProgress or RepairStatus.InRepair or RepairStatus.Testing =>
                ResolveThemeBrush("AccentSubtleBgBrush", System.Windows.Media.Brushes.Transparent),
            _ => ResolveThemeBrush("SurfaceSubtleBrush", System.Windows.Media.Brushes.Transparent)
        };
    }

    /// <summary>
    /// Status filtre çipi seçeneği (INotifyPropertyChanged + IsSelected)
    /// </summary>
    public class RepairStatusOption : ObservableObject
    {
        public RepairStatus? Status { get; set; }
        public string DisplayName { get; set; } = string.Empty;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public string FullDisplay => DisplayName;
    }
}




