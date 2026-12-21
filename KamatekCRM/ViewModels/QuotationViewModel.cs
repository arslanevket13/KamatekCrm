using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Quotes;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels;

public partial class QuotationViewModel : ViewModelBase, IDisposable
{
    private readonly IStandardQuoteReadService _readService;
    private readonly IStandardQuoteCommandService _commandService;
    private readonly IDialogService _dialogService;
    private readonly IToastService _toastService;
    private readonly PdfService _pdfService;
    private readonly ICustomerDocumentService? _customerDocumentService;
    private readonly IApplicationAuthorizationService? _authorizationService;

    private CancellationTokenSource? _searchCancellation;
    private CancellationTokenSource? _customerSearchCancellation;
    private CancellationTokenSource? _savedQuotesSearchCancellation;

    private Guid _saveOperationId = Guid.NewGuid();
    private int? _editingQuoteId;
    private QuoteStatus _editingStatus = QuoteStatus.Draft;
    private QuoteFulfillmentStatus _editingFulfillmentStatus = QuoteFulfillmentStatus.None;
    private DateTime? _editingReservationExpiresAtUtc;
    private int? _convertedSalesOrderId;
    private bool _isDirty = true;
    private int? _sourceServiceJobId;
    private bool _disposed;
    private StandardQuotePricingResult _pricing = EmptyPricing();

    public ObservableCollection<Customer> Customers { get; } = [];
    public ObservableCollection<StandardQuoteWarehouseDto> Warehouses { get; } = [];
    public ObservableCollection<StandardQuoteLineViewModel> QuoteLines { get; } = [];
    public ObservableCollection<StandardQuoteProductDto> SearchResults { get; } = [];
    public ObservableCollection<StandardQuoteListItemViewModel> SavedQuotes { get; } = [];

    private bool _canViewCost;
    public bool CanViewCost
    {
        get => _canViewCost;
        private set
        {
            if (SetProperty(ref _canViewCost, value))
                OnPropertyChanged(nameof(ProfitDisplay));
        }
    }

    private int _activeTabIndex;
    public int ActiveTabIndex
    {
        get => _activeTabIndex;
        set
        {
            if (!SetProperty(ref _activeTabIndex, value)) return;
            OnPropertyChanged(nameof(IsEditorTabActive));
            OnPropertyChanged(nameof(IsSavedListTabActive));
            if (value == 1)
                LoadSavedQuotesAsync().SafeFireAndForget("QuotationViewModel.LoadSavedQuotesAsync");
        }
    }

    public bool IsEditorTabActive => ActiveTabIndex == 0;
    public bool IsSavedListTabActive => ActiveTabIndex == 1;

    private string _customerSearchTerm = string.Empty;
    public string CustomerSearchTerm
    {
        get => _customerSearchTerm;
        set
        {
            if (!SetProperty(ref _customerSearchTerm, value)) return;
            DebouncedSearchCustomersAsync(value).SafeFireAndForget("QuotationViewModel.DebouncedSearchCustomersAsync");
        }
    }

    private Customer? _selectedCustomer;
    public Customer? SelectedCustomer
    {
        get => _selectedCustomer;
        set
        {
            if (!SetProperty(ref _selectedCustomer, value)) return;
            MarkDirty();
            OnPropertyChanged(nameof(ReservationBannerText));
            NotifyActionStates();
        }
    }

    private StandardQuoteWarehouseDto? _selectedWarehouse;
    public StandardQuoteWarehouseDto? SelectedWarehouse
    {
        get => _selectedWarehouse;
        set
        {
            if (!SetProperty(ref _selectedWarehouse, value)) return;
            MarkDirty();
            NotifyActionStates();
            if (SearchTerm.Trim().Length >= 2)
                DebouncedSearchProductsAsync(SearchTerm).SafeFireAndForget("QuotationViewModel.WarehouseProductRefresh");
        }
    }

    private string _quoteTitle = string.Empty;
    public string QuoteTitle
    {
        get => _quoteTitle;
        set
        {
            if (SetProperty(ref _quoteTitle, value)) MarkDirty();
        }
    }

    private DateTime _quoteDate = DateTime.Today;
    public DateTime QuoteDate
    {
        get => _quoteDate;
        set
        {
            if (SetProperty(ref _quoteDate, value)) MarkDirty();
        }
    }

    private DateTime _validUntil = DateTime.Today.AddDays(15);
    public DateTime ValidUntil
    {
        get => _validUntil;
        set
        {
            if (SetProperty(ref _validUntil, value)) MarkDirty();
        }
    }

    private string _termsAndConditions = string.Empty;
    public string TermsAndConditions
    {
        get => _termsAndConditions;
        set
        {
            if (SetProperty(ref _termsAndConditions, value)) MarkDirty();
        }
    }

    private bool _isSidebarOpen;
    public bool IsSidebarOpen
    {
        get => _isSidebarOpen;
        set => SetProperty(ref _isSidebarOpen, value);
    }

    private string _searchTerm = string.Empty;
    public string SearchTerm
    {
        get => _searchTerm;
        set
        {
            if (!SetProperty(ref _searchTerm, value)) return;
            DebouncedSearchProductsAsync(value).SafeFireAndForget("QuotationViewModel.DebouncedSearchProductsAsync");
        }
    }

    private StandardQuoteProductDto? _selectedProduct;
    public StandardQuoteProductDto? SelectedProduct
    {
        get => _selectedProduct;
        set => SetProperty(ref _selectedProduct, value);
    }

    private int _newQuantity = 1;
    public int NewQuantity
    {
        get => _newQuantity;
        set => SetProperty(ref _newQuantity, Math.Max(1, value));
    }

    private decimal _newDiscount;
    public decimal NewDiscount
    {
        get => _newDiscount;
        set => SetProperty(ref _newDiscount, Math.Clamp(value, 0, 100));
    }

    private int _reserveDays = 7;
    public int ReserveDays
    {
        get => _reserveDays;
        set
        {
            var clamped = Math.Clamp(value, 1, 90);
            if (!SetProperty(ref _reserveDays, clamped)) return;
            OnPropertyChanged(nameof(IsReserve2Days));
            OnPropertyChanged(nameof(IsReserve3Days));
            OnPropertyChanged(nameof(IsReserve7Days));
        }
    }

    public bool IsReserve2Days => ReserveDays == 2;
    public bool IsReserve3Days => ReserveDays == 3;
    public bool IsReserve7Days => ReserveDays == 7;

    // ─── Saved Quotes & Reservations Tab State ───────────────────────────────
    private string _savedQuoteSearchText = string.Empty;
    public string SavedQuoteSearchText
    {
        get => _savedQuoteSearchText;
        set
        {
            if (!SetProperty(ref _savedQuoteSearchText, value)) return;
            SavedQuotesPage = 1;
            DebouncedLoadSavedQuotesAsync().SafeFireAndForget("QuotationViewModel.DebouncedLoadSavedQuotesAsync");
        }
    }

    private string _savedFilterMode = "All";
    public string SavedFilterMode
    {
        get => _savedFilterMode;
        private set
        {
            if (!SetProperty(ref _savedFilterMode, value)) return;
            OnPropertyChanged(nameof(IsFilterAll));
            OnPropertyChanged(nameof(IsFilterDraft));
            OnPropertyChanged(nameof(IsFilterReserved));
            OnPropertyChanged(nameof(IsFilterCustody));
        }
    }

    public bool IsFilterAll => SavedFilterMode == "All";
    public bool IsFilterDraft => SavedFilterMode == "Draft";
    public bool IsFilterReserved => SavedFilterMode == "Reserved";
    public bool IsFilterCustody => SavedFilterMode == "Custody";

    private int _savedQuotesPage = 1;
    public int SavedQuotesPage
    {
        get => _savedQuotesPage;
        private set
        {
            if (SetProperty(ref _savedQuotesPage, Math.Max(1, value)))
                NotifyPaginationState();
        }
    }

    private int _savedQuotesTotalCount;
    public int SavedQuotesTotalCount
    {
        get => _savedQuotesTotalCount;
        private set
        {
            if (SetProperty(ref _savedQuotesTotalCount, Math.Max(0, value)))
                NotifyPaginationState();
        }
    }

    private const int SavedQuotesPageSize = 25;
    public int SavedQuotesTotalPages => Math.Max(1, (int)Math.Ceiling(SavedQuotesTotalCount / (double)SavedQuotesPageSize));
    public string SavedQuotesPageInfo => $"Sayfa {SavedQuotesPage} / {SavedQuotesTotalPages} (Toplam {SavedQuotesTotalCount})";
    public bool CanGoPreviousPage => !IsBusy && SavedQuotesPage > 1;
    public bool CanGoNextPage => !IsBusy && SavedQuotesPage < SavedQuotesTotalPages;

    private int _activeReservationCount;
    public int ActiveReservationCount
    {
        get => _activeReservationCount;
        private set
        {
            if (SetProperty(ref _activeReservationCount, value))
                OnPropertyChanged(nameof(HasActiveReservations));
        }
    }

    public bool HasActiveReservations => ActiveReservationCount > 0;

    private int _custodyPendingCount;
    public int CustodyPendingCount
    {
        get => _custodyPendingCount;
        private set => SetProperty(ref _custodyPendingCount, value);
    }

    // ─── Pricing & Status Computed Properties ────────────────────────────────
    public decimal SubTotal => _pricing.SubTotal;
    public decimal TotalDiscount => _pricing.TotalDiscount;
    public decimal SubTotalAfterDiscount => _pricing.NetTotal;
    public decimal TotalTax => _pricing.TotalTax;
    public decimal GrandTotal => _pricing.GrandTotal;
    public decimal TotalCost => CanViewCost ? _pricing.TotalCost : 0m;
    public decimal TotalProfit => CanViewCost ? _pricing.TotalProfit : 0m;
    public decimal ProfitMarginPercent => CanViewCost ? _pricing.ProfitMarginPercent : 0m;
    public bool IsProfitable => TotalProfit >= 0;
    public string ProfitDisplay => !CanViewCost
        ? string.Empty
        : TotalProfit >= 0
            ? $"Net Kâr: ₺{TotalProfit:N2} (%{ProfitMarginPercent:N1})"
            : $"Zarar: ₺{Math.Abs(TotalProfit):N2} (%{ProfitMarginPercent:N1})";

    private string _quoteNumber = "Yeni Taslak";
    public string QuoteNumber
    {
        get => _quoteNumber;
        private set => SetProperty(ref _quoteNumber, value);
    }

    public bool IsQuoteReserved => _editingFulfillmentStatus == QuoteFulfillmentStatus.Reserved;
    public bool IsReservationExpired =>
        IsQuoteReserved && _editingReservationExpiresAtUtc.HasValue && _editingReservationExpiresAtUtc.Value <= DateTime.UtcNow;

    public string ReservationBannerText
    {
        get
        {
            if (!IsQuoteReserved) return string.Empty;
            var customerName = SelectedCustomer?.FullName ?? "Müşteri";
            var expiry = _editingReservationExpiresAtUtc.HasValue
                ? _editingReservationExpiresAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                : "-";
            return IsReservationExpired
                ? $"Rezervasyon süresi doldu ({customerName}) — Son tarih: {expiry}. Süreyi uzatabilir veya boşa çıkarabilirsiniz."
                : $"Ürünler {customerName} için ayrıldı — Mağazada rafta mevcut (Bitiş: {expiry})";
        }
    }

    public bool CanEditLines =>
        !_editingQuoteId.HasValue
        || (_editingFulfillmentStatus == QuoteFulfillmentStatus.None
            && !_convertedSalesOrderId.HasValue
            && _editingStatus is QuoteStatus.Draft or QuoteStatus.Sent);

    public bool CanSaveQuote => !IsBusy && CanEditLines && SelectedCustomer is not null && QuoteLines.Count > 0;
    public bool CanReserveStock =>
        !IsBusy
        && SelectedCustomer is not null
        && SelectedWarehouse is not null
        && QuoteLines.Count > 0
        && !_convertedSalesOrderId.HasValue
        && _editingFulfillmentStatus is QuoteFulfillmentStatus.None or QuoteFulfillmentStatus.Reserved;
    public bool CanReleaseReservation => !IsBusy && _editingQuoteId.HasValue && IsQuoteReserved;
    public bool CanDuplicateOrRevise => !IsBusy && _editingQuoteId.HasValue;
    public bool CanExportPdf => !IsBusy && QuoteLines.Count > 0;
    public bool CanExportSaleReceipt => !IsBusy && _editingQuoteId.HasValue && _convertedSalesOrderId.HasValue;
    public bool CanExportCustodyDeliveryNote =>
        !IsBusy && _editingQuoteId.HasValue
        && _editingFulfillmentStatus is QuoteFulfillmentStatus.SoldPendingPickup
            or QuoteFulfillmentStatus.PartiallyDelivered
            or QuoteFulfillmentStatus.Delivered;
    public bool CanCreateShortagePos => !IsBusy && _editingQuoteId.HasValue && QuoteLines.Count > 0;
    public bool CanSendToPosCart =>
        !IsBusy && _editingQuoteId.HasValue
        && _editingStatus == QuoteStatus.Approved
        && !_convertedSalesOrderId.HasValue;

    [RelayCommand(CanExecute = nameof(CanSendToPosCart))]
    private void SendToPosCart()
    {
        if (!_editingQuoteId.HasValue) return;
        var launcher = App.ServiceProvider?.GetService(typeof(KamatekCrm.Services.IWorkspaceTabLauncher)) as KamatekCrm.Services.IWorkspaceTabLauncher;
        if (launcher is null)
        {
            _toastService.ShowError("POS ekranı başlatıcısı bulunamadı.");
            return;
        }
        launcher.OpenDirectSalesFromQuote(_editingQuoteId.Value);
    }

    private bool _hideDiscountColumnInPdf;
    public bool HideDiscountColumnInPdf
    {
        get => _hideDiscountColumnInPdf;
        set => SetProperty(ref _hideDiscountColumnInPdf, value);
    }

    private string _quickBarcodeInput = string.Empty;
    public string QuickBarcodeInput
    {
        get => _quickBarcodeInput;
        set => SetProperty(ref _quickBarcodeInput, value);
    }

    private bool _isExcelPasteDrawerOpen;
    public bool IsExcelPasteDrawerOpen
    {
        get => _isExcelPasteDrawerOpen;
        set => SetProperty(ref _isExcelPasteDrawerOpen, value);
    }

    private string _excelClipboardText = string.Empty;
    public string ExcelClipboardText
    {
        get => _excelClipboardText;
        set => SetProperty(ref _excelClipboardText, value);
    }

    private string _excelPasteUnmatchedSummary = string.Empty;
    public string ExcelPasteUnmatchedSummary
    {
        get => _excelPasteUnmatchedSummary;
        private set => SetProperty(ref _excelPasteUnmatchedSummary, value);
    }

    private bool _isWhatsAppDraftOpen;
    public bool IsWhatsAppDraftOpen
    {
        get => _isWhatsAppDraftOpen;
        set => SetProperty(ref _isWhatsAppDraftOpen, value);
    }

    private string _whatsAppDraftText = string.Empty;
    public string WhatsAppDraftText
    {
        get => _whatsAppDraftText;
        set => SetProperty(ref _whatsAppDraftText, value);
    }

    private string _shortagePoResultMessage = string.Empty;
    public string ShortagePoResultMessage
    {
        get => _shortagePoResultMessage;
        private set => SetProperty(ref _shortagePoResultMessage, value);
    }

    private string _selectedCurrency = "TRY";
    public string SelectedCurrency
    {
        get => _selectedCurrency;
        set
        {
            if (SetProperty(ref _selectedCurrency, "TRY")) MarkDirty();
        }
    }

    public string[] Currencies { get; } = ["TRY"];

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            NotifyActionStates();
            NotifyPaginationState();
        }
    }

    public QuotationViewModel(
        IStandardQuoteReadService readService,
        IStandardQuoteCommandService commandService,
        IDialogService dialogService,
        IToastService toastService,
        PdfService pdfService,
        ICustomerDocumentService? customerDocumentService = null,
        IApplicationAuthorizationService? authorizationService = null)
    {
        _readService = readService;
        _commandService = commandService;
        _dialogService = dialogService;
        _toastService = toastService;
        _pdfService = pdfService;
        _customerDocumentService = customerDocumentService;
        _authorizationService = authorizationService;
        _canViewCost = _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

        if (!DesignerProperties.GetIsInDesignMode(new System.Windows.DependencyObject()))
            RefreshAsync().SafeFireAndForget("QuotationViewModel.RefreshAsync");
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _customerSearchCancellation?.Cancel();
        _customerSearchCancellation?.Dispose();
        _savedQuotesSearchCancellation?.Cancel();
        _savedQuotesSearchCancellation?.Dispose();
    }

    private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
    {
        if (_disposed) return;
        if (evt.Scope is "StandardQuotes" or "Inventory")
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (_disposed) return;
                await LoadSavedQuotesAsync();
            });
        }
    }

    public async Task SelectCustomerByIdAsync(int customerId)
    {
        var workspace = await _readService.GetWorkspaceAsync(customerId);
        if (workspace.IsSuccess && workspace.Value is not null)
        {
            CanViewCost = workspace.Value.CanViewCost;
            var pinned = workspace.Value.Customers.FirstOrDefault(c => c.Id == customerId);
            if (pinned is not null)
            {
                var mapped = ToCustomer(pinned);
                if (Customers.All(c => c.Id != mapped.Id))
                    Customers.Insert(0, mapped);
                SelectedCustomer = Customers.First(c => c.Id == mapped.Id);
                return;
            }
        }
        _toastService.ShowWarning("Teklif oluşturulacak müşteri bulunamadı.");
    }

    public async Task InitializeFromServiceJobAsync(int serviceJobId, int customerId)
    {
        _sourceServiceJobId = serviceJobId;
        await SelectCustomerByIdAsync(customerId);
    }

    private async Task RefreshAsync()
    {
        try
        {
            var selectedCustomerId = SelectedCustomer?.Id;
            var selectedWarehouseId = SelectedWarehouse?.Id;
            var result = await _readService.GetWorkspaceAsync(selectedCustomerId);
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            CanViewCost = result.Value.CanViewCost;

            Warehouses.Clear();
            foreach (var warehouse in result.Value.Warehouses)
                Warehouses.Add(warehouse);

            SelectedWarehouse = selectedWarehouseId.HasValue
                ? Warehouses.FirstOrDefault(w => w.Id == selectedWarehouseId.Value) ?? Warehouses.FirstOrDefault()
                : Warehouses.FirstOrDefault();

            var customerResult = await _readService.SearchCustomersAsync(CustomerSearchTerm, 30);
            var loadedCustomers = customerResult.IsSuccess && customerResult.Value is not null
                ? customerResult.Value
                : result.Value.Customers;

            Customers.Clear();
            foreach (var customer in loadedCustomers)
                Customers.Add(ToCustomer(customer));

            if (selectedCustomerId.HasValue)
            {
                var match = Customers.FirstOrDefault(c => c.Id == selectedCustomerId.Value);
                if (match is null && result.Value.Customers.FirstOrDefault(c => c.Id == selectedCustomerId.Value) is { } pinned)
                {
                    match = ToCustomer(pinned);
                    Customers.Insert(0, match);
                }
                SelectedCustomer = match;
            }

            await LoadSavedQuotesAsync();
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Teklif verileri yüklenemedi: {exception.Message}");
        }
    }

    private async Task DebouncedSearchCustomersAsync(string searchText)
    {
        _customerSearchCancellation?.Cancel();
        _customerSearchCancellation?.Dispose();
        _customerSearchCancellation = new CancellationTokenSource();
        var token = _customerSearchCancellation.Token;

        try
        {
            await Task.Delay(250, token);
            var result = await _readService.SearchCustomersAsync(searchText, 30, token);
            if (result.IsFailure || result.Value is null) return;

            var currentSelected = SelectedCustomer;
            Customers.Clear();
            foreach (var dto in result.Value)
                Customers.Add(ToCustomer(dto));

            if (currentSelected is not null && Customers.All(c => c.Id != currentSelected.Id))
                Customers.Insert(0, currentSelected);
        }
        catch (OperationCanceledException)
        {
            // Beklenen müşteri arama debounce iptali.
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Müşteri araması başarısız: {exception.Message}");
        }
    }

    private async Task DebouncedSearchProductsAsync(string searchText)
    {
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var cancellationToken = _searchCancellation.Token;

        try
        {
            await Task.Delay(250, cancellationToken);
            if (searchText.Trim().Length < 2)
            {
                SearchResults.Clear();
                return;
            }

            var result = await _readService.SearchProductsAsync(
                searchText,
                take: 30,
                warehouseId: SelectedWarehouse?.Id,
                cancellationToken: cancellationToken);
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            SearchResults.Clear();
            foreach (var product in result.Value) SearchResults.Add(product);
        }
        catch (OperationCanceledException)
        {
            // Beklenen arama debounce iptali; stack trace basılmaz.
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Ürün araması başarısız: {exception.Message}");
        }
    }

    private async Task DebouncedLoadSavedQuotesAsync()
    {
        _savedQuotesSearchCancellation?.Cancel();
        _savedQuotesSearchCancellation?.Dispose();
        _savedQuotesSearchCancellation = new CancellationTokenSource();
        var token = _savedQuotesSearchCancellation.Token;

        try
        {
            await Task.Delay(250, token);
            await LoadSavedQuotesAsync(token);
        }
        catch (OperationCanceledException)
        {
            // Beklenen teklif listesi arama iptali.
        }
    }

    [RelayCommand]
    private async Task LoadSavedQuotesAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            QuoteStatus? statusFilter = SavedFilterMode == "Draft" ? QuoteStatus.Draft : null;
            QuoteFulfillmentStatus? fulfillmentFilter = SavedFilterMode switch
            {
                "Reserved" => QuoteFulfillmentStatus.Reserved,
                "Custody" => QuoteFulfillmentStatus.SoldPendingPickup,
                _ => null
            };

            var result = await _readService.GetPagedQuotesAsync(
                SavedQuoteSearchText,
                statusFilter,
                fulfillmentFilter,
                SavedQuotesPage,
                SavedQuotesPageSize,
                cancellationToken);

            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            CanViewCost = result.Value.CanViewCost;
            ActiveReservationCount = result.Value.ActiveReservationCount;
            CustodyPendingCount = result.Value.CustodyPendingCount;
            SavedQuotesTotalCount = result.Value.TotalCount;

            SavedQuotes.Clear();
            foreach (var item in result.Value.Items)
                SavedQuotes.Add(new StandardQuoteListItemViewModel(item));
        }
        catch (OperationCanceledException)
        {
            // İptal edildi.
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Kayıtlı teklifler yüklenemedi: {exception.Message}");
        }
    }

    [RelayCommand]
    private void SwitchToEditorTab() => ActiveTabIndex = 0;

    [RelayCommand]
    private void SwitchToSavedListTab() => ActiveTabIndex = 1;

    [RelayCommand]
    private void SetSavedFilter(string? mode)
    {
        var normalized = mode is "Draft" or "Reserved" or "Custody" ? mode : "All";
        SavedFilterMode = normalized;
        SavedQuotesPage = 1;
        LoadSavedQuotesAsync().SafeFireAndForget("QuotationViewModel.SetSavedFilter");
    }

    [RelayCommand(CanExecute = nameof(CanGoPreviousPage))]
    private async Task PreviousSavedQuotesPageAsync()
    {
        if (SavedQuotesPage <= 1) return;
        SavedQuotesPage--;
        await LoadSavedQuotesAsync();
    }

    [RelayCommand(CanExecute = nameof(CanGoNextPage))]
    private async Task NextSavedQuotesPageAsync()
    {
        if (SavedQuotesPage >= SavedQuotesTotalPages) return;
        SavedQuotesPage++;
        await LoadSavedQuotesAsync();
    }

    [RelayCommand]
    private void SetReserveDays(string? daysText)
    {
        if (int.TryParse(daysText, out var days))
            ReserveDays = days;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;

    [RelayCommand]
    private void NewQuote()
    {
        if (IsBusy) return;
        _editingQuoteId = null;
        _editingStatus = QuoteStatus.Draft;
        _editingFulfillmentStatus = QuoteFulfillmentStatus.None;
        _editingReservationExpiresAtUtc = null;
        _convertedSalesOrderId = null;
        _sourceServiceJobId = null;
        _saveOperationId = Guid.NewGuid();
        QuoteNumber = "Yeni Taslak";
        QuoteTitle = string.Empty;
        QuoteDate = DateTime.Today;
        ValidUntil = DateTime.Today.AddDays(15);
        TermsAndConditions = string.Empty;
        QuoteLines.Clear();
        _pricing = EmptyPricing();
        _isDirty = true;
        UpdateTotalsDisplayOnly();
        NotifyQuoteStatusProperties();
        NotifyActionStates();
        ActiveTabIndex = 0;
    }

    [RelayCommand]
    private async Task LoadQuoteAsync(StandardQuoteListItemViewModel? item)
    {
        if (item is null) return;
        await LoadQuoteByIdAsync(item.Id);
    }

    public async Task LoadQuoteByIdAsync(int quoteId)
    {
        if (IsBusy || quoteId <= 0) return;
        IsBusy = true;
        try
        {
            var docResult = await _readService.GetDocumentAsync(quoteId);
            if (docResult.IsFailure || docResult.Value is null)
            {
                _toastService.ShowError(docResult.Error);
                return;
            }

            var quote = docResult.Value.Quote;
            _editingQuoteId = quote.Id;
            _editingStatus = quote.Status;
            _editingFulfillmentStatus = quote.FulfillmentStatus;
            _editingReservationExpiresAtUtc = quote.ReservationExpiresAtUtc;
            _convertedSalesOrderId = quote.ConvertedSalesOrderId;
            _saveOperationId = Guid.NewGuid();
            QuoteNumber = quote.QuoteNumber;
            QuoteTitle = quote.QuoteTitle;
            QuoteDate = quote.Date.ToLocalTime().Date;
            ValidUntil = quote.ValidUntil.ToLocalTime().Date;
            TermsAndConditions = quote.TermsAndConditions;

            if (quote.Customer is not null)
            {
                var existingCustomer = Customers.FirstOrDefault(c => c.Id == quote.Customer.Id);
                if (existingCustomer is null)
                {
                    existingCustomer = quote.Customer;
                    Customers.Insert(0, existingCustomer);
                }
                SelectedCustomer = existingCustomer;
            }

            if (quote.WarehouseId.HasValue)
            {
                SelectedWarehouse = Warehouses.FirstOrDefault(w => w.Id == quote.WarehouseId.Value)
                                    ?? SelectedWarehouse;
            }

            QuoteLines.Clear();
            foreach (var line in docResult.Value.Lines)
            {
                QuoteLines.Add(new StandardQuoteLineViewModel(UpdateTotals)
                {
                    ProductId = line.ProductId,
                    ProductName = line.ProductName,
                    ProductCode = line.ProductCode,
                    Quantity = line.Quantity,
                    Unit = string.IsNullOrWhiteSpace(line.Unit) ? "Adet" : line.Unit,
                    UnitPrice = line.UnitPrice,
                    PurchasePrice = CanViewCost ? line.PurchasePrice : 0m,
                    DiscountPercent = line.DiscountPercent,
                    TaxPercent = line.TaxPercent,
                    CurrentStockQuantity = line.CurrentStockQuantity,
                    PhysicalStock = line.CurrentStockQuantity,
                    ReservedStock = 0,
                    AvailableStock = line.CurrentStockQuantity
                });
            }

            UpdateTotals();
            _isDirty = false;
            NotifyQuoteStatusProperties();
            NotifyActionStates();
            ActiveTabIndex = 0;
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Teklif yüklenemedi: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void AddProduct()
    {
        if (SelectedProduct is null || !CanEditLines) return;
        AddOrIncrement(SelectedProduct, NewQuantity, NewDiscount);
        IsSidebarOpen = false;
    }

    [RelayCommand]
    private void AddProductDirect(StandardQuoteProductDto? product)
    {
        if (product is not null && CanEditLines)
            AddOrIncrement(product, 1, 0);
    }

    private void AddOrIncrement(StandardQuoteProductDto product, int quantity, decimal discountPercent)
    {
        var existing = QuoteLines.FirstOrDefault(line => line.ProductId == product.Id);
        if (existing is not null)
        {
            existing.Quantity += Math.Max(1, quantity);
            return;
        }

        QuoteLines.Add(new StandardQuoteLineViewModel(UpdateTotals)
        {
            ProductId = product.Id,
            ProductName = product.ProductName,
            ProductCode = product.Sku,
            Quantity = Math.Max(1, quantity),
            Unit = string.IsNullOrWhiteSpace(product.Unit) ? "Adet" : product.Unit,
            UnitPrice = product.SalePrice,
            PurchasePrice = CanViewCost ? product.PurchasePrice : 0m,
            DiscountPercent = Math.Clamp(discountPercent, 0, 100),
            TaxPercent = Math.Clamp(product.TaxPercent, 0, 100),
            CurrentStockQuantity = product.AvailableStock,
            PhysicalStock = product.PhysicalStock,
            ReservedStock = product.ReservedOrCustodyStock,
            AvailableStock = product.AvailableStock
        });
        UpdateTotals();
        NotifyActionStates();
    }

    [RelayCommand]
    private void IncreaseLineQuantity(StandardQuoteLineViewModel? line)
    {
        if (line is not null && CanEditLines) line.Quantity++;
    }

    [RelayCommand]
    private void DecreaseLineQuantity(StandardQuoteLineViewModel? line)
    {
        if (line is null || !CanEditLines) return;
        if (line.Quantity > 1) line.Quantity--;
        else
        {
            QuoteLines.Remove(line);
            UpdateTotals();
            NotifyActionStates();
        }
    }

    [RelayCommand]
    private void RemoveLine(StandardQuoteLineViewModel? line)
    {
        if (line is not null && CanEditLines && QuoteLines.Remove(line))
        {
            UpdateTotals();
            NotifyActionStates();
        }
    }

    private void UpdateTotals()
    {
        var result = StandardQuotePricingPolicy.Calculate(QuoteLines.Select(line =>
            (line.ProductId, line.Quantity, line.UnitPrice, line.PurchasePrice,
                line.DiscountPercent, line.TaxPercent)).ToList());
        _pricing = result.Value ?? EmptyPricing();
        for (var index = 0; index < QuoteLines.Count && index < _pricing.Lines.Count; index++)
            QuoteLines[index].SetCalculatedTotal(_pricing.Lines[index].LineTotal);
        MarkDirty();
        UpdateTotalsDisplayOnly();
    }

    [RelayCommand(CanExecute = nameof(CanSaveQuote))]
    private async Task SaveQuoteAsync() => await SaveOrUpdateCoreAsync(QuoteStatus.Draft);

    [RelayCommand(CanExecute = nameof(CanSaveQuote))]
    private async Task SaveAndSendAsync()
    {
        if (!await _dialogService.ShowConfirmationAsync(
                "Teklif kaydedilecek ve müşteriye iletildi olarak işaretlenecek. Devam edilsin mi?",
                "Kaydet ve Gönderildi İşaretle")) return;
        await SaveOrUpdateCoreAsync(QuoteStatus.Sent);
    }

    private async Task<bool> SaveOrUpdateCoreAsync(QuoteStatus status)
    {
        if (IsBusy) return false;
        if (SelectedCustomer is null)
        {
            _toastService.ShowWarning("Lütfen müşteri seçin.");
            return false;
        }
        if (QuoteLines.Count == 0)
        {
            _toastService.ShowWarning("Teklifte en az bir ürün kalemi olmalıdır.");
            return false;
        }

        IsBusy = true;
        try
        {
            var lineInputs = QuoteLines.Select(line => new StandardQuoteLineInput(
                line.ProductId, line.Quantity, line.UnitPrice, line.DiscountPercent)).ToList();

            var result = _editingQuoteId.HasValue
                ? await _commandService.UpdateDraftAsync(new UpdateStandardQuoteCommand(
                    _saveOperationId,
                    _editingQuoteId.Value,
                    SelectedCustomer.Id,
                    QuoteDate,
                    ValidUntil,
                    "TRY",
                    TermsAndConditions,
                    status,
                    lineInputs,
                    SelectedWarehouse?.Id,
                    QuoteTitle))
                : await _commandService.SaveAsync(new SaveStandardQuoteCommand(
                    _saveOperationId,
                    SelectedCustomer.Id,
                    QuoteDate,
                    ValidUntil,
                    "TRY",
                    TermsAndConditions,
                    status,
                    lineInputs,
                    _sourceServiceJobId,
                    SelectedWarehouse?.Id,
                    QuoteTitle));

            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return false;
            }

            var wasUpdate = _editingQuoteId.HasValue;
            _editingQuoteId = result.Value.QuoteId;
            _editingStatus = result.Value.Status;
            QuoteNumber = result.Value.QuoteNumber;
            _pricing = result.Value.Pricing;
            _isDirty = false;
            _saveOperationId = Guid.NewGuid();
            UpdateTotalsDisplayOnly();
            NotifyQuoteStatusProperties();
            NotifyActionStates();
            _toastService.ShowSuccess(wasUpdate
                ? $"Teklif güncellendi: {QuoteNumber}"
                : $"Teklif kaydedildi: {QuoteNumber}");
            await LoadSavedQuotesAsync();
            return true;
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Teklif kaydedilemedi: {exception.Message}");
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanDuplicateOrRevise))]
    private async Task DuplicateOrReviseAsync()
    {
        if (IsBusy || !_editingQuoteId.HasValue) return;
        IsBusy = true;
        try
        {
            var result = await _commandService.DuplicateOrReviseAsync(
                new DuplicateStandardQuoteCommand(Guid.NewGuid(), _editingQuoteId.Value, CreateAsRevision: true));
            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _toastService.ShowSuccess($"Yeni revizyon oluşturuldu: {result.Value.QuoteNumber}");
            await LoadSavedQuotesAsync();
            var created = SavedQuotes.FirstOrDefault(q => q.Id == result.Value.QuoteId);
            if (created is not null)
            {
                IsBusy = false;
                await LoadQuoteAsync(created);
            }
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Revizyon oluşturulamadı: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanReserveStock))]
    private async Task ReserveStockAsync()
    {
        if (IsBusy || SelectedWarehouse is null) return;

        if (!_editingQuoteId.HasValue || (_isDirty && CanEditLines))
        {
            var savedOk = await SaveOrUpdateCoreAsync(_editingStatus);
            if (!savedOk || !_editingQuoteId.HasValue) return;
        }

        IsBusy = true;
        try
        {
            var result = await _commandService.ReserveStockAsync(new ReserveStandardQuoteCommand(
                Guid.NewGuid(),
                _editingQuoteId.Value,
                SelectedWarehouse.Id,
                ReserveDays));

            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _editingFulfillmentStatus = result.Value.FulfillmentStatus;
            _editingReservationExpiresAtUtc = result.Value.ReservationExpiresAtUtc;
            NotifyQuoteStatusProperties();
            NotifyActionStates();
            _toastService.ShowSuccess(
                $"{result.Value.QuoteNumber} için {result.Value.ReservedTotalQuantity} adet ürün {ReserveDays} gün ayrıldı (Mağazada rafta).");
            await LoadSavedQuotesAsync();
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Stok rezervasyonu başarısız: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanReleaseReservation))]
    private async Task ReleaseReservationAsync()
    {
        if (IsBusy || !_editingQuoteId.HasValue) return;
        if (!await _dialogService.ShowConfirmationAsync(
                $"{QuoteNumber} teklifindeki stok rezervasyonu serbest bırakılsın mı? Ürünler tekrar genel satılabilir stoğa dönecektir.",
                "Rezervasyonu Boşa Çıkar")) return;

        await ReleaseReservationByIdAsync(_editingQuoteId.Value, "Kullanıcı tarafından serbest bırakıldı");
    }

    [RelayCommand]
    private async Task ReleaseSavedQuoteReservationAsync(StandardQuoteListItemViewModel? item)
    {
        if (IsBusy || item is null || !item.IsReserved) return;
        if (!await _dialogService.ShowConfirmationAsync(
                $"{item.QuoteNumber} teklifindeki stok rezervasyonu serbest bırakılsın mı?",
                "Rezervasyonu Boşa Çıkar")) return;

        await ReleaseReservationByIdAsync(item.Id, "Listeden serbest bırakıldı");
    }

    private async Task ReleaseReservationByIdAsync(int quoteId, string reason)
    {
        IsBusy = true;
        try
        {
            var result = await _commandService.ReleaseReservationAsync(
                new ReleaseStandardQuoteReservationCommand(Guid.NewGuid(), quoteId, reason));

            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            if (_editingQuoteId == quoteId)
            {
                _editingFulfillmentStatus = result.Value.FulfillmentStatus;
                _editingReservationExpiresAtUtc = result.Value.ReservationExpiresAtUtc;
                NotifyQuoteStatusProperties();
                NotifyActionStates();
            }

            _toastService.ShowSuccess($"{result.Value.QuoteNumber} rezervasyonu serbest bırakıldı.");
            await LoadSavedQuotesAsync();
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Rezervasyon kaldırılamadı: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportPdf))]
    private async Task ExportPdfAsync() => await ExportToPdfAsync();

    [RelayCommand(CanExecute = nameof(CanExportPdf))]
    private async Task ExportQuotePdfAsync() => await ExportToPdfAsync();

    private async Task ExportToPdfAsync()
    {
        if (IsBusy || QuoteLines.Count == 0) return;
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            "Standart Teklifi Kaydet", "PDF Dosyası (*.pdf)|*.pdf",
            $"Teklif_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
        if (string.IsNullOrWhiteSpace(filePath)) return;

        IsBusy = true;
        try
        {
            var quote = CreateDocument();
            var hideDiscount = HideDiscountColumnInPdf;
            await Task.Run(() => _pdfService.GenerateStandardQuote(quote, filePath, hideDiscount));
            var archived = await ArchivePdfBytesToDmsAsync(
                quote.CustomerId,
                quote.Id > 0 ? quote.Id : null,
                CustomerDocumentCategory.QuoteContract,
                $"Fiyat Teklifi ({quote.QuoteNumber})",
                "#teklif #malzeme",
                filePath);
            _toastService.ShowSuccess(archived
                ? "Teklif PDF oluşturuldu ve müşteri belgelerine arşivlendi."
                : "Teklif PDF'i oluşturuldu.");
            if (await _dialogService.ShowConfirmationAsync(
                    "PDF oluşturuldu. Şimdi açmak ister misiniz?", "Teklif PDF'i Hazır"))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath)
                {
                    UseShellExecute = true
                });
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"PDF oluşturulamadı: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportSaleReceipt))]
    private async Task ExportSaleReceiptPdfAsync()
    {
        if (IsBusy || !_editingQuoteId.HasValue || !_convertedSalesOrderId.HasValue) return;
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            "Satış Makbuzu PDF Kaydet", "PDF Dosyası (*.pdf)|*.pdf",
            $"SatisMakbuzu_{QuoteNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
        if (string.IsNullOrWhiteSpace(filePath)) return;

        IsBusy = true;
        try
        {
            var docRes = await _readService.GetDocumentAsync(_editingQuoteId.Value);
            if (docRes.IsFailure || docRes.Value is null)
            {
                _toastService.ShowError(docRes.Error);
                return;
            }
            var q = docRes.Value.Quote;
            var rate = q.ExchangeRate > 0m ? q.ExchangeRate : 1m;
            var tryTotal = FinancialCalculator.RoundMoney(q.GrandTotal * rate);
            var deliveryStatus = q.FulfillmentStatus switch
            {
                QuoteFulfillmentStatus.Delivered => "Teslim Edildi",
                QuoteFulfillmentStatus.PartiallyDelivered => "Kısmi Teslim (Emanet Kalan Var)",
                QuoteFulfillmentStatus.SoldPendingPickup => "Mağazada Emanet Bekliyor",
                _ => "Satış Tamamlandı"
            };
            var model = new MaterialSaleReceiptPdfModel(
                q.QuoteNumber,
                $"ORD-{_convertedSalesOrderId.Value}",
                q.ConvertedAtUtc ?? DateTime.UtcNow,
                q.Customer?.FullName ?? SelectedCustomer?.FullName ?? "Perakende Müşteri",
                q.Customer?.PhoneNumber ?? SelectedCustomer?.PhoneNumber,
                q.Customer?.FullAddress,
                q.Warehouse?.Name ?? SelectedWarehouse?.Name ?? "Merkez Depo",
                q.Currency,
                rate,
                q.GrandTotal,
                tryTotal,
                deliveryStatus,
                docRes.Value.Lines.Select(l => new MaterialSaleReceiptLinePdfModel(
                    l.ProductName, l.ProductCode, l.Quantity, l.Unit,
                    FinancialCalculator.RoundMoney(l.UnitPrice * rate),
                    l.DiscountPercent,
                    FinancialCalculator.RoundMoney(l.LineTotal * rate))).ToList(),
                [new MaterialSaleReceiptPaymentPdfModel("Satış Toplamı", tryTotal, q.QuoteNumber)],
                q.TermsAndConditions);

            await Task.Run(() => _pdfService.GenerateMaterialSaleReceipt(model, filePath));
            var archived = await ArchivePdfBytesToDmsAsync(
                q.CustomerId, q.Id, CustomerDocumentCategory.InvoiceReceipt,
                $"Satış Makbuzu ({q.QuoteNumber})", "#makbuz #satis", filePath);
            _toastService.ShowSuccess(archived
                ? "Satış makbuzu PDF oluşturuldu ve DMS'e arşivlendi."
                : "Satış makbuzu PDF oluşturuldu.");
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Satış makbuzu PDF oluşturulamadı: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExportCustodyDeliveryNote))]
    private async Task ExportCustodyDeliveryPdfAsync()
    {
        if (IsBusy || !_editingQuoteId.HasValue) return;
        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            "Fiyatsız Teslim İrsaliyesi PDF Kaydet", "PDF Dosyası (*.pdf)|*.pdf",
            $"TeslimIrsaliyesi_{QuoteNumber}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
        if (string.IsNullOrWhiteSpace(filePath)) return;

        IsBusy = true;
        try
        {
            var docRes = await _readService.GetDocumentAsync(_editingQuoteId.Value);
            if (docRes.IsFailure || docRes.Value is null)
            {
                _toastService.ShowError(docRes.Error);
                return;
            }
            var q = docRes.Value.Quote;
            var model = new CustodyDeliveryNotePdfModel(
                $"IRS-{DateTime.UtcNow:yyyyMMdd}-{q.Id:D4}",
                q.QuoteNumber,
                q.ConvertedSalesOrderId.HasValue ? $"ORD-{q.ConvertedSalesOrderId.Value}" : null,
                DateTime.UtcNow,
                q.Customer?.FullName ?? SelectedCustomer?.FullName ?? "Müşteri",
                q.Customer?.PhoneNumber ?? SelectedCustomer?.PhoneNumber,
                q.Customer?.FullAddress,
                q.Warehouse?.Name ?? SelectedWarehouse?.Name ?? "Merkez Depo",
                App.CurrentUser?.AdSoyad ?? "Mağaza Yetkilisi",
                q.Customer?.FullName ?? SelectedCustomer?.FullName,
                "Fiyatsız mağaza / emanet teslim irsaliyesidir.",
                docRes.Value.Lines.Select(l => new CustodyDeliveryNoteLinePdfModel(
                    l.ProductName,
                    l.ProductCode,
                    null,
                    l.Unit,
                    l.Quantity,
                    l.DeliveredQuantity,
                    0,
                    Math.Max(0, l.Quantity - l.DeliveredQuantity))).ToList());

            await Task.Run(() => _pdfService.GenerateCustodyDeliveryNote(model, filePath));
            var archived = await ArchivePdfBytesToDmsAsync(
                q.CustomerId, q.Id, CustomerDocumentCategory.ServiceDelivery,
                $"Teslim İrsaliyesi ({q.QuoteNumber})", "#irsaliye #emanet", filePath);
            _toastService.ShowSuccess(archived
                ? "Fiyatsız teslim irsaliyesi oluşturuldu ve DMS'e arşivlendi."
                : "Fiyatsız teslim irsaliyesi oluşturuldu.");
        }
        catch (Exception exception)
        {
            _toastService.ShowError($"Teslim irsaliyesi oluşturulamadı: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> ArchivePdfBytesToDmsAsync(
        int? customerId,
        int? quoteId,
        CustomerDocumentCategory category,
        string title,
        string tags,
        string filePath)
    {
        if (_customerDocumentService is null || !customerId.HasValue || customerId.Value <= 0)
            return false;
        var bytes = await System.IO.File.ReadAllBytesAsync(filePath);
        var res = await _customerDocumentService.UploadBytesAsync(
            new CustomerDocumentUploadRequest
            {
                CustomerId = customerId.Value,
                Category = category,
                Title = title,
                Tags = tags,
                SourceModule = "StandardQuote",
                SourceEntityType = "Quote",
                SourceEntityId = quoteId
            },
            bytes,
            System.IO.Path.GetFileName(filePath));
        return res.IsSuccess;
    }

    [RelayCommand]
    private void PrepareWhatsAppDraft()
    {
        var customerName = SelectedCustomer?.FullName ?? "Değerli Müşterimiz";
        if (_editingFulfillmentStatus is QuoteFulfillmentStatus.SoldPendingPickup or QuoteFulfillmentStatus.PartiallyDelivered)
        {
            WhatsAppDraftText =
                $"Sayın {customerName}, {QuoteNumber} numaralı siparişinizdeki ürünler mağazamızda emanet olarak teslimata hazırdır. Müsait olduğunuzda teslim alabilirsiniz.";
        }
        else
        {
            WhatsAppDraftText =
                $"Sayın {customerName}, {QuoteNumber} numaralı fiyat teklifiniz hazırlanmıştır. Toplam: ₺{GrandTotal:N2} (Geçerlilik: {ValidUntil:dd.MM.yyyy}). Bilginize sunarız.";
        }
        IsWhatsAppDraftOpen = true;
    }

    [RelayCommand]
    private void ToggleExcelPasteDrawer() => IsExcelPasteDrawerOpen = !IsExcelPasteDrawerOpen;

    [RelayCommand]
    private void CloseWhatsAppDraft() => IsWhatsAppDraftOpen = false;

    [RelayCommand]
    private void OpenWhatsAppUrl()
    {
        if (string.IsNullOrWhiteSpace(WhatsAppDraftText)) return;
        var digits = new string((SelectedCustomer?.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length == 10 && digits.StartsWith('5')) digits = "90" + digits;
        else if (digits.Length == 11 && digits.StartsWith('0')) digits = "9" + digits;
        var encoded = Uri.EscapeDataString(WhatsAppDraftText);
        var url = digits.Length >= 10
            ? $"https://wa.me/{digits}?text={encoded}"
            : $"https://wa.me/?text={encoded}";
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url)
        {
            UseShellExecute = true
        });
    }

    [RelayCommand]
    private void CopyWhatsAppDraft()
    {
        if (string.IsNullOrWhiteSpace(WhatsAppDraftText)) return;
        System.Windows.Clipboard.SetText(WhatsAppDraftText);
        _toastService.ShowSuccess("WhatsApp mesaj taslağı panoya kopyalandı.");
    }

    [RelayCommand]
    private async Task QuickAddByBarcodeAsync()
    {
        if (IsBusy || !CanEditLines) return;
        var code = QuickBarcodeInput?.Trim();
        if (string.IsNullOrWhiteSpace(code)) return;

        IsBusy = true;
        try
        {
            var res = await _readService.ResolveProductsByCodesAsync([code], SelectedWarehouse?.Id);
            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowError(res.Error);
                return;
            }
            var match = res.Value.FirstOrDefault();
            if (match is null)
            {
                _toastService.ShowWarning($"'{code}' barkod/SKU ile eşleşen ürün bulunamadı.");
                return;
            }
            AddOrIncrement(match, 1, 0);
            QuickBarcodeInput = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportFromExcelClipboardAsync()
    {
        if (IsBusy || !CanEditLines) return;
        var raw = string.IsNullOrWhiteSpace(ExcelClipboardText)
            ? (System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : string.Empty)
            : ExcelClipboardText;

        var parsed = BulkQuotePasteParser.Parse(raw);
        if (parsed.Entries.Count == 0)
        {
            _toastService.ShowWarning("Yapıştırılan metinde geçerli Barkod/SKU satırı bulunamadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var codes = parsed.Entries.Select(e => e.Code).ToList();
            var res = await _readService.ResolveProductsByCodesAsync(codes, SelectedWarehouse?.Id);
            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            var byCode = new Dictionary<string, StandardQuoteProductDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in res.Value)
            {
                if (!string.IsNullOrWhiteSpace(p.Barcode)) byCode[p.Barcode] = p;
                if (!string.IsNullOrWhiteSpace(p.Sku)) byCode[p.Sku] = p;
            }

            var addedCount = 0;
            var notFound = new List<string>();
            foreach (var entry in parsed.Entries)
            {
                if (byCode.TryGetValue(entry.Code, out var prod))
                {
                    AddOrIncrement(prod, entry.Quantity, 0);
                    addedCount++;
                }
                else
                {
                    notFound.Add(entry.Code);
                }
            }

            ExcelPasteUnmatchedSummary = notFound.Count > 0
                ? $"Bulunamayan kodlar ({notFound.Count}): {string.Join(", ", notFound.Take(10))}"
                : string.Empty;
            ExcelClipboardText = string.Empty;
            IsExcelPasteDrawerOpen = false;
            _toastService.ShowSuccess(notFound.Count > 0
                ? $"{addedCount} ürün eklendi, {notFound.Count} kod bulunamadı."
                : $"{addedCount} ürün panodan eklendi.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanCreateShortagePos))]
    private async Task CreateShortagePosAsync()
    {
        if (IsBusy || !_editingQuoteId.HasValue) return;
        IsBusy = true;
        try
        {
            var actor = App.CurrentUser?.Username ?? "Sistem";
            var res = await _commandService.CreateShortageDraftPosForQuoteAsync(_editingQuoteId.Value, actor);
            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowError(res.Error);
                return;
            }
            ShortagePoResultMessage = res.Value.SummaryMessage;
            _toastService.ShowSuccess(res.Value.SummaryMessage);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private Quote CreateDocument()
    {
        var quote = new Quote
        {
            Id = _editingQuoteId ?? 0,
            QuoteNumber = _editingQuoteId.HasValue && !_isDirty ? QuoteNumber : "ÖNİZLEME",
            QuoteTitle = QuoteTitle,
            CustomerId = SelectedCustomer?.Id,
            Customer = SelectedCustomer,
            WarehouseId = SelectedWarehouse?.Id,
            Date = QuoteDate,
            ValidUntil = ValidUntil,
            Status = _editingQuoteId.HasValue ? _editingStatus : QuoteStatus.Draft,
            FulfillmentStatus = _editingFulfillmentStatus,
            Currency = "TRY",
            SubTotal = SubTotal,
            TotalDiscount = TotalDiscount,
            TotalTax = TotalTax,
            GrandTotal = GrandTotal,
            TermsAndConditions = TermsAndConditions
        };
        foreach (var source in QuoteLines)
            quote.Lines.Add(new QuoteLine
            {
                ProductId = source.ProductId,
                ProductName = source.ProductName,
                ProductCode = source.ProductCode,
                Quantity = source.Quantity,
                Unit = source.Unit,
                PurchasePrice = CanViewCost ? source.PurchasePrice : 0m,
                UnitPrice = source.UnitPrice,
                DiscountPercent = source.DiscountPercent,
                TaxPercent = source.TaxPercent,
                LineTotal = source.LineTotal
            });
        return quote;
    }

    private void MarkDirty() => _isDirty = true;

    private void NotifyQuoteStatusProperties()
    {
        OnPropertyChanged(nameof(IsQuoteReserved));
        OnPropertyChanged(nameof(IsReservationExpired));
        OnPropertyChanged(nameof(ReservationBannerText));
        OnPropertyChanged(nameof(CanEditLines));
    }

    private void NotifyActionStates()
    {
        OnPropertyChanged(nameof(CanSaveQuote));
        OnPropertyChanged(nameof(CanReserveStock));
        OnPropertyChanged(nameof(CanReleaseReservation));
        OnPropertyChanged(nameof(CanDuplicateOrRevise));
        OnPropertyChanged(nameof(CanExportPdf));
        OnPropertyChanged(nameof(CanExportSaleReceipt));
        OnPropertyChanged(nameof(CanExportCustodyDeliveryNote));
        OnPropertyChanged(nameof(CanCreateShortagePos));
        OnPropertyChanged(nameof(CanSendToPosCart));
        SendToPosCartCommand.NotifyCanExecuteChanged();
        SaveQuoteCommand.NotifyCanExecuteChanged();
        SaveAndSendCommand.NotifyCanExecuteChanged();
        ReserveStockCommand.NotifyCanExecuteChanged();
        ReleaseReservationCommand.NotifyCanExecuteChanged();
        DuplicateOrReviseCommand.NotifyCanExecuteChanged();
        ExportPdfCommand.NotifyCanExecuteChanged();
        ExportQuotePdfCommand.NotifyCanExecuteChanged();
        ExportSaleReceiptPdfCommand.NotifyCanExecuteChanged();
        ExportCustodyDeliveryPdfCommand.NotifyCanExecuteChanged();
        CreateShortagePosCommand.NotifyCanExecuteChanged();
    }

    private void NotifyPaginationState()
    {
        OnPropertyChanged(nameof(SavedQuotesTotalPages));
        OnPropertyChanged(nameof(SavedQuotesPageInfo));
        OnPropertyChanged(nameof(CanGoPreviousPage));
        OnPropertyChanged(nameof(CanGoNextPage));
        PreviousSavedQuotesPageCommand.NotifyCanExecuteChanged();
        NextSavedQuotesPageCommand.NotifyCanExecuteChanged();
    }

    private void UpdateTotalsDisplayOnly()
    {
        OnPropertyChanged(nameof(SubTotal));
        OnPropertyChanged(nameof(TotalDiscount));
        OnPropertyChanged(nameof(SubTotalAfterDiscount));
        OnPropertyChanged(nameof(TotalTax));
        OnPropertyChanged(nameof(GrandTotal));
        OnPropertyChanged(nameof(TotalCost));
        OnPropertyChanged(nameof(TotalProfit));
        OnPropertyChanged(nameof(ProfitMarginPercent));
        OnPropertyChanged(nameof(ProfitDisplay));
        OnPropertyChanged(nameof(IsProfitable));
    }

    private static Customer ToCustomer(StandardQuoteCustomerDto customer) => new()
    {
        Id = customer.Id,
        CustomerCode = customer.CustomerCode,
        FullName = customer.FullName,
        PhoneNumber = customer.PhoneNumber,
        Email = customer.Email,
        City = customer.City,
        District = customer.District,
        Neighborhood = customer.Neighborhood,
        Street = customer.Street,
        BuildingNo = customer.BuildingNo,
        ApartmentNo = customer.ApartmentNo
    };

    private static StandardQuotePricingResult EmptyPricing() =>
        new(0, 0, 0, 0, 0, 0, 0, 0, []);
}

public sealed class StandardQuoteListItemViewModel
{
    public StandardQuoteListItemViewModel(StandardQuoteListItemDto dto)
    {
        Id = dto.Id;
        QuoteNumber = dto.QuoteNumber;
        CustomerName = dto.CustomerName;
        CustomerPhone = dto.CustomerPhone;
        DateLocal = dto.Date.ToLocalTime();
        ValidUntilLocal = dto.ValidUntil.ToLocalTime();
        Status = dto.Status;
        FulfillmentStatus = dto.FulfillmentStatus;
        IsReservationExpired = dto.IsReservationExpired;
        ReservationExpiresDisplay = dto.ReservationExpiresAtUtc.HasValue
            ? dto.ReservationExpiresAtUtc.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : "-";
        WarehouseName = dto.WarehouseName ?? "-";
        GrandTotal = dto.GrandTotal;
        LineCount = dto.LineCount;
        RevisionLabel = dto.RevisionNumber > 1 ? $"Rev {dto.RevisionNumber}" : "Rev 1";
    }

    public int Id { get; }
    public string QuoteNumber { get; }
    public string CustomerName { get; }
    public string CustomerPhone { get; }
    public DateTime DateLocal { get; }
    public DateTime ValidUntilLocal { get; }
    public QuoteStatus Status { get; }
    public QuoteFulfillmentStatus FulfillmentStatus { get; }
    public bool IsReservationExpired { get; }
    public bool IsReserved => FulfillmentStatus == QuoteFulfillmentStatus.Reserved;
    public string ReservationExpiresDisplay { get; }
    public string WarehouseName { get; }
    public decimal GrandTotal { get; }
    public int LineCount { get; }
    public string RevisionLabel { get; }

    public string StatusDisplay => Status switch
    {
        QuoteStatus.Draft => "Taslak",
        QuoteStatus.Sent => "Gönderildi",
        QuoteStatus.Approved => "Onaylandı",
        QuoteStatus.Rejected => "Reddedildi",
        QuoteStatus.Expired => "Süresi Doldu",
        QuoteStatus.Revised => "Revize",
        _ => Status.ToString()
    };

    public string FulfillmentDisplay => FulfillmentStatus switch
    {
        QuoteFulfillmentStatus.Reserved => IsReservationExpired ? "Rezerve Süresi Doldu" : "Ayrıldı (Mağazada)",
        QuoteFulfillmentStatus.SoldPendingPickup => "Emanet (Teslim Bekliyor)",
        QuoteFulfillmentStatus.PartiallyDelivered => "Kısmi Teslim",
        QuoteFulfillmentStatus.Delivered => "Teslim Edildi",
        QuoteFulfillmentStatus.Cancelled => "İptal",
        _ => "Stok Ayrılmadı"
    };
}

public sealed class StandardQuoteLineViewModel : ViewModelBase
{
    private readonly Action _changed;
    private int _quantity = 1;
    private decimal _unitPrice;
    private decimal _discountPercent;
    private decimal _lineTotal;

    public StandardQuoteLineViewModel(Action changed) => _changed = changed;

    public int ProductId { get; init; }
    public string ProductName { get; init; } = string.Empty;
    public string ProductCode { get; init; } = string.Empty;
    public string Unit { get; init; } = string.Empty;
    public decimal PurchasePrice { get; init; }
    public decimal TaxPercent { get; init; }
    public int CurrentStockQuantity { get; init; }
    public int PhysicalStock { get; init; }
    public int ReservedStock { get; init; }
    public int AvailableStock { get; init; }

    public int Quantity
    {
        get => _quantity;
        set
        {
            if (SetProperty(ref _quantity, Math.Max(1, value))) _changed();
        }
    }

    public decimal UnitPrice
    {
        get => _unitPrice;
        set
        {
            if (SetProperty(ref _unitPrice, Math.Max(0, value))) _changed();
        }
    }

    public decimal DiscountPercent
    {
        get => _discountPercent;
        set
        {
            if (SetProperty(ref _discountPercent, Math.Clamp(value, 0, 100))) _changed();
        }
    }

    public decimal LineTotal
    {
        get => _lineTotal;
        private set => SetProperty(ref _lineTotal, value);
    }

    public void SetCalculatedTotal(decimal value) => LineTotal = value;
}
