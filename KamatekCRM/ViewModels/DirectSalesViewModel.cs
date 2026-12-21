using KamatekCrm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Customers;
using KamatekCrm.ApplicationCore.DTOs.Pos;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Enterprise POS (Perakende Satış) ViewModel
    /// 500k sunucu taraflı okuma, 3-stok görünürlüğü, RBAC kasiyer kalkanı,
    /// kalıcı çoklu-PC park, satır içi satış geçmişi & append-only iade,
    /// satır içi hızlı müşteri, banknot/para üstü, canlı cari risk bandı ve mağaza emanet.
    /// </summary>
    // @anchor: direct-sales-vm-500k-rbac-ds2
    public partial class DirectSalesViewModel : ViewModelBase, IDisposable
    {
        private const decimal StandardCashierMaxDiscountPercent = 15m;

        private readonly IAuthService _authService;
        private readonly IPosReadService _posReadService;
        private readonly IPosCartParkService _posCartParkService;
        private readonly IRetailTransactionService _retailTransactionService;
        private readonly ICustomerAppService _customerAppService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IDirectSalesService _directSalesService;
        private readonly IThermalReceiptPrintService _thermalPrintService;
        private readonly IPersonalDataProtectionService _personalDataProtection;
        private readonly IDialogService? _dialogService;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly IInvoicePdfService? _invoicePdfService;
        private readonly ICustomerDocumentService? _customerDocumentService;

        private CancellationTokenSource? _customerSearchCts;
        private CancellationTokenSource? _productSearchCts;
        private CancellationTokenSource? _customerRiskCts;
        private CancellationTokenSource? _dailySummaryCts;
        private decimal? _lastCashReceived;
        private decimal? _lastChangeDue;
        private int? _lastCompletedReturnId;
        private Guid _saleAttemptId = Guid.NewGuid();
        private bool _disposed;
        private bool _isValidatingCartItem;
        private bool _isCompletingSale;
        private bool _isBusy;

        private string _searchText = string.Empty;
        private string _barcodeText = string.Empty;
        private string _customerName = "Perakende Müşteri";
        private string _statusMessage = string.Empty;
        private bool _isActionSuccessful;
        private PosWarehouseDto? _selectedWarehouse;

        // Customer selection & live risk band
        private PosCustomerDto? _selectedCustomer;
        private string _customerSearch = string.Empty;
        private decimal _selectedCustomerOpenBalance;
        private decimal _selectedCustomerOverdueAmount;
        private bool _hasCustomerRiskBanner;
        private bool _hasCustomerOverdueRisk;
        private string _customerRiskSummaryText = string.Empty;

        // Global discount, below-cost override & store custody
        private decimal _globalDiscountPercent;
        private string _belowCostOverrideReason = string.Empty;
        private bool _holdInStoreAsCustody;

        // Split payment & Cash calculator
        private PaymentMethod _selectedPaymentMethod = PaymentMethod.Cash;
        private decimal _paymentAmount;
        private string _paymentReference = string.Empty;
        private decimal _tenderedAmount;
        private bool _autoPrintReceipt = true;
        private bool _confirmBeforeCompleteSale;
        private SalesOrder? _lastCompletedOrder;

        // Inline Drawers (modal pencere yok)
        private bool _isParkedCartsDrawerOpen;
        private bool _isReturnDrawerOpen;
        private bool _isQuickCustomerDrawerOpen;

        // Inline Return Drawer state
        private string _returnSearchText = string.Empty;
        private DateTime? _returnSearchDateFrom;
        private DateTime? _returnSearchDateTo;
        private SaleSummaryDto? _selectedReturnSale;
        private ReturnableSaleDto? _selectedReturnSaleDetail;
        private string _returnReason = string.Empty;
        private PaymentMethod _returnRefundMethod = PaymentMethod.Cash;

        // Inline Quick Customer Drawer state
        private string _quickCustomerFullName = string.Empty;
        private string _quickCustomerPhone = string.Empty;
        private string _quickCustomerTaxNumber = string.Empty;

        // Live Daily Cash Summary Strip (DS3)
        private int _dailySalesCount;
        private decimal _dailyCashTotal;
        private decimal _dailyCardTotal;
        private decimal _dailyBankTransferTotal;
        private decimal _dailyOnAccountTotal;
        private decimal _dailyReturnsTotal;
        private decimal _dailyNetCashDrawerTotal;
        private decimal _dailyNetTurnover;

        public ObservableCollection<PosProductItem> AllProducts { get; set; }
        public ObservableCollection<PosProductItem> QuickAccessProducts { get; }
        public ObservableCollection<PosCartItem> CartItems { get; set; }
        public ObservableCollection<PosWarehouseDto> Warehouses { get; set; }
        public ObservableCollection<PosPaymentEntry> Payments { get; set; }
        public ObservableCollection<ParkedPosCartSummaryDto> ParkedCarts { get; }
        public ObservableCollection<SaleSummaryDto> SalesHistory { get; }
        public ObservableCollection<PosReturnableLineItem> ReturnableLines { get; }

        public ICollectionView FilteredProducts { get; private set; }

        public IReadOnlyList<PosRefundMethodOption> ReturnRefundMethodOptions { get; } = new[]
        {
            new PosRefundMethodOption(PaymentMethod.Cash, "Nakit İade"),
            new PosRefundMethodOption(PaymentMethod.CreditCard, "Kredi Kartına İade"),
            new PosRefundMethodOption(PaymentMethod.OnAccount, "Cariye Alacak")
        };

        #region Properties

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsNotBusy));
                    OnPropertyChanged(nameof(CanCompleteSale));
                    NotifyCommandStates();
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        // RBAC Kasiyer Kalkanı
        public bool CanViewCost =>
            _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        public bool CanProcessReturns =>
            _authorizationService?.IsAuthorized(ApplicationPermission.ProcessReturns) ?? false;

        public bool CanOverrideDiscountLimit =>
            _authorizationService?.CanSellBelowCost() == true ||
            _authorizationService?.IsAuthorized(ApplicationPermission.ViewFinance) == true ||
            _authorizationService?.IsAuthorized(ApplicationPermission.AccessSettings) == true;

        public decimal MaxAllowedDiscountPercent =>
            _authorizationService?.GetMaxDiscountPercent()
            ?? (CanOverrideDiscountLimit ? 100m : StandardCashierMaxDiscountPercent);

        public string DiscountPolicyLabel =>
            MaxAllowedDiscountPercent >= 100m
                ? "Yetkili İskonto: %100"
                : $"İskonto Tavanı: %{MaxAllowedDiscountPercent:0.##}";

        public string BelowCostOverrideReason
        {
            get => _belowCostOverrideReason;
            set => SetProperty(ref _belowCostOverrideReason, value);
        }

        public bool HasBelowCostOverride => CartItems?.Any(i => i.IsBelowCostOverride) ?? false;

        public bool HoldInStoreAsCustody
        {
            get => _holdInStoreAsCustody;
            set => SetProperty(ref _holdInStoreAsCustody, value);
        }

        // Inline Drawers State
        public bool IsParkedCartsDrawerOpen
        {
            get => _isParkedCartsDrawerOpen;
            set
            {
                if (SetProperty(ref _isParkedCartsDrawerOpen, value))
                    OnPropertyChanged(nameof(HasAnyDrawerOpen));
            }
        }

        public bool IsReturnDrawerOpen
        {
            get => _isReturnDrawerOpen;
            set
            {
                if (SetProperty(ref _isReturnDrawerOpen, value))
                    OnPropertyChanged(nameof(HasAnyDrawerOpen));
            }
        }

        public bool IsQuickCustomerDrawerOpen
        {
            get => _isQuickCustomerDrawerOpen;
            set
            {
                if (SetProperty(ref _isQuickCustomerDrawerOpen, value))
                    OnPropertyChanged(nameof(HasAnyDrawerOpen));
            }
        }

        public bool HasAnyDrawerOpen =>
            IsParkedCartsDrawerOpen || IsReturnDrawerOpen || IsQuickCustomerDrawerOpen;

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    TriggerProductSearchAsync(value).SafeFireAndForget("DirectSalesViewModel.TriggerProductSearchAsync");
                }
            }
        }

        public string BarcodeText
        {
            get => _barcodeText;
            set => SetProperty(ref _barcodeText, value);
        }

        public string CustomerName
        {
            get => _customerName;
            set => SetProperty(ref _customerName, value);
        }

        public PosCustomerDto? SelectedCustomer
        {
            get => _selectedCustomer;
            set
            {
                if (SetProperty(ref _selectedCustomer, value))
                {
                    CustomerName = value?.FullName ?? "Perakende Müşteri";
                    OnPropertyChanged(nameof(CustomerDisplayName));
                    RefreshSelectedCustomerRiskAsync(value)
                        .SafeFireAndForget("DirectSalesViewModel.RefreshSelectedCustomerRiskAsync");
                }
            }
        }

        public decimal SelectedCustomerOpenBalance
        {
            get => _selectedCustomerOpenBalance;
            private set => SetProperty(ref _selectedCustomerOpenBalance, value);
        }

        public decimal SelectedCustomerOverdueAmount
        {
            get => _selectedCustomerOverdueAmount;
            private set => SetProperty(ref _selectedCustomerOverdueAmount, value);
        }

        public bool HasCustomerRiskBanner
        {
            get => _hasCustomerRiskBanner;
            private set => SetProperty(ref _hasCustomerRiskBanner, value);
        }

        public bool HasCustomerOverdueRisk
        {
            get => _hasCustomerOverdueRisk;
            private set => SetProperty(ref _hasCustomerOverdueRisk, value);
        }

        public string CustomerRiskSummaryText
        {
            get => _customerRiskSummaryText;
            private set => SetProperty(ref _customerRiskSummaryText, value);
        }

        public string CustomerSearch
        {
            get => _customerSearch;
            set
            {
                if (SetProperty(ref _customerSearch, value))
                {
                    TriggerCustomerSearchAsync(value).SafeFireAndForget("DirectSalesViewModel.TriggerCustomerSearchAsync");
                }
            }
        }

        public bool ConfirmBeforeCompleteSale
        {
            get => _confirmBeforeCompleteSale;
            set => SetProperty(ref _confirmBeforeCompleteSale, value);
        }

        public string CustomerDisplayName =>
            SelectedCustomer != null
                ? string.IsNullOrWhiteSpace(SelectedCustomer.PhoneNumber)
                    ? SelectedCustomer.FullName
                    : $"{SelectedCustomer.FullName} ({SelectedCustomer.PhoneNumber})"
                : "Perakende Müşteri";

        public ObservableCollection<PosCustomerDto> RecentCustomers { get; } = new();
        public ObservableCollection<PosCustomerDto> FilteredCustomers { get; } = new();
        public bool IsCustomerSearchOpen => !string.IsNullOrWhiteSpace(CustomerSearch) && FilteredCustomers.Count > 0;

        public decimal GlobalDiscountPercent
        {
            get => _globalDiscountPercent;
            set
            {
                var clamped = Math.Max(0m, value);
                if (clamped > MaxAllowedDiscountPercent)
                {
                    var warn = $"İskonto tavanı aşıldı. Yetkiniz en fazla %{MaxAllowedDiscountPercent:0.##} iskonto uygulamaya izin veriyor.";
                    StatusMessage = warn;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning(warn);
                    OnPropertyChanged(nameof(GlobalDiscountPercent));
                    return;
                }

                if (SetProperty(ref _globalDiscountPercent, clamped))
                    ApplyGlobalDiscount();
            }
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        public bool IsActionSuccessful
        {
            get => _isActionSuccessful;
            set => SetProperty(ref _isActionSuccessful, value);
        }

        public PosWarehouseDto? SelectedWarehouse
        {
            get => _selectedWarehouse;
            set
            {
                if (SetProperty(ref _selectedWarehouse, value) && value != null)
                {
                    LoadProductsForSelectedWarehouseAsync(value.Id)
                        .SafeFireAndForget("DirectSalesViewModel.LoadProductsForSelectedWarehouseAsync");
                }
            }
        }

        public PaymentMethod SelectedPaymentMethod
        {
            get => _selectedPaymentMethod;
            set => SetProperty(ref _selectedPaymentMethod, value);
        }

        public decimal PaymentAmount
        {
            get => _paymentAmount;
            set => SetProperty(ref _paymentAmount, value);
        }

        public string PaymentReference
        {
            get => _paymentReference;
            set => SetProperty(ref _paymentReference, value);
        }

        // Cash Change Calculator Properties
        public decimal TenderedAmount
        {
            get => _tenderedAmount;
            set
            {
                var sanitized = FinancialCalculator.RoundMoney(Math.Max(0m, value));
                if (SetProperty(ref _tenderedAmount, sanitized))
                {
                    OnPropertyChanged(nameof(ChangeAmount));
                    OnPropertyChanged(nameof(HasChangeDue));
                }
            }
        }

        public decimal ChangeAmount => TenderedAmount > GrandTotal
            ? FinancialCalculator.RoundMoney(TenderedAmount - GrandTotal)
            : 0m;

        public bool HasChangeDue => ChangeAmount > 0m;

        public bool AutoPrintReceipt
        {
            get => _autoPrintReceipt;
            set => SetProperty(ref _autoPrintReceipt, value);
        }

        public SalesOrder? LastCompletedOrder
        {
            get => _lastCompletedOrder;
            set
            {
                if (SetProperty(ref _lastCompletedOrder, value))
                    OnPropertyChanged(nameof(HasLastOrder));
            }
        }

        public bool HasLastOrder => LastCompletedOrder != null;
        public int? LastCompletedReturnId
        {
            get => _lastCompletedReturnId;
            private set
            {
                if (SetProperty(ref _lastCompletedReturnId, value))
                    OnPropertyChanged(nameof(HasLastReturn));
            }
        }
        public bool HasLastReturn => LastCompletedReturnId.HasValue;

        // Live Daily Cash Summary Properties
        public int DailySalesCount { get => _dailySalesCount; private set => SetProperty(ref _dailySalesCount, value); }
        public decimal DailyCashTotal { get => _dailyCashTotal; private set => SetProperty(ref _dailyCashTotal, value); }
        public decimal DailyCardTotal { get => _dailyCardTotal; private set => SetProperty(ref _dailyCardTotal, value); }
        public decimal DailyBankTransferTotal { get => _dailyBankTransferTotal; private set => SetProperty(ref _dailyBankTransferTotal, value); }
        public decimal DailyOnAccountTotal { get => _dailyOnAccountTotal; private set => SetProperty(ref _dailyOnAccountTotal, value); }
        public decimal DailyReturnsTotal { get => _dailyReturnsTotal; private set => SetProperty(ref _dailyReturnsTotal, value); }
        public decimal DailyNetCashDrawerTotal { get => _dailyNetCashDrawerTotal; private set => SetProperty(ref _dailyNetCashDrawerTotal, value); }
        public decimal DailyNetTurnover { get => _dailyNetTurnover; private set => SetProperty(ref _dailyNetTurnover, value); }
        public int ParkedCartCount => ParkedCarts.Count;
        public bool HasParkedCarts => ParkedCarts.Count > 0;
        public bool HasQuickAccessProducts => QuickAccessProducts.Count > 0;

        // Inline Return Drawer Properties
        public string ReturnSearchText
        {
            get => _returnSearchText;
            set => SetProperty(ref _returnSearchText, value);
        }

        public DateTime? ReturnSearchDateFrom
        {
            get => _returnSearchDateFrom;
            set => SetProperty(ref _returnSearchDateFrom, value);
        }

        public DateTime? ReturnSearchDateTo
        {
            get => _returnSearchDateTo;
            set => SetProperty(ref _returnSearchDateTo, value);
        }

        public SaleSummaryDto? SelectedReturnSale
        {
            get => _selectedReturnSale;
            set
            {
                if (SetProperty(ref _selectedReturnSale, value))
                {
                    OnPropertyChanged(nameof(HasSelectedReturnSale));
                    LoadSelectedReturnSaleAsync(value)
                        .SafeFireAndForget("DirectSalesViewModel.LoadSelectedReturnSaleAsync");
                }
            }
        }

        public bool HasSelectedReturnSale => SelectedReturnSale != null;

        public ReturnableSaleDto? SelectedReturnSaleDetail
        {
            get => _selectedReturnSaleDetail;
            private set => SetProperty(ref _selectedReturnSaleDetail, value);
        }

        public string ReturnReason
        {
            get => _returnReason;
            set
            {
                if (SetProperty(ref _returnReason, value))
                    ConfirmReturnCommand.NotifyCanExecuteChanged();
            }
        }

        public PaymentMethod ReturnRefundMethod
        {
            get => _returnRefundMethod;
            set => SetProperty(ref _returnRefundMethod, value);
        }

        public decimal CalculatedReturnTotal =>
            FinancialCalculator.RoundMoney(ReturnableLines.Sum(l => l.ReturnLineTotal));

        // Inline Quick Customer Drawer Properties
        public string QuickCustomerFullName
        {
            get => _quickCustomerFullName;
            set => SetProperty(ref _quickCustomerFullName, value);
        }

        public string QuickCustomerPhone
        {
            get => _quickCustomerPhone;
            set => SetProperty(ref _quickCustomerPhone, value);
        }

        public string QuickCustomerTaxNumber
        {
            get => _quickCustomerTaxNumber;
            set => SetProperty(ref _quickCustomerTaxNumber, value);
        }

        // --- Computed Totals ---
        public decimal SubTotal => FinancialCalculator.RoundMoney(CartItems?.Sum(i => i.SubTotal) ?? 0m);
        public decimal DiscountTotal => FinancialCalculator.RoundMoney(CartItems?.Sum(i => i.DiscountAmount) ?? 0m);
        public decimal TaxTotal => FinancialCalculator.RoundMoney(CartItems?.Sum(i => i.TaxAmount) ?? 0m);
        public decimal GrandTotal => FinancialCalculator.RoundMoney(CartItems?.Sum(i => i.LineTotal) ?? 0m);
        public decimal EstimatedCostTotal => CanViewCost
            ? FinancialCalculator.RoundMoney(CartItems?.Sum(i => i.Quantity * i.PurchasePrice) ?? 0m)
            : 0m;
        public decimal EstimatedProfitTotal => CanViewCost
            ? FinancialCalculator.RoundMoney((SubTotal - DiscountTotal) - EstimatedCostTotal)
            : 0m;
        public int CartItemCount => CartItems?.Sum(i => i.Quantity) ?? 0;
        public bool HasCartItems => CartItemCount > 0;
        public decimal PaidAmount => FinancialCalculator.RoundMoney(Payments?.Sum(p => p.Amount) ?? 0m);
        public decimal RemainingAmount => FinancialCalculator.RoundMoney(GrandTotal - PaidAmount);
        public bool CanCompleteSale => !IsBusy && !_isCompletingSale && RemainingAmount <= 0 && CartItems?.Count > 0;

        public Array PaymentMethods => Enum.GetValues(typeof(PaymentMethod));

        // Düşük stok uyarıları
        private string _stockWarningMessage = string.Empty;
        public string StockWarningMessage
        {
            get => _stockWarningMessage;
            set
            {
                if (SetProperty(ref _stockWarningMessage, value))
                    OnPropertyChanged(nameof(HasStockWarning));
            }
        }

        public bool HasStockWarning => !string.IsNullOrEmpty(StockWarningMessage);

        private bool _focusBarcodeRequested;
        public bool FocusBarcodeRequested
        {
            get => _focusBarcodeRequested;
            set => SetProperty(ref _focusBarcodeRequested, value);
        }

        private bool _focusCustomerSearchRequested;
        public bool FocusCustomerSearchRequested
        {
            get => _focusCustomerSearchRequested;
            set => SetProperty(ref _focusCustomerSearchRequested, value);
        }

        #endregion

        public DirectSalesViewModel(
            IAuthService authService,
            IPosReadService posReadService,
            IPosCartParkService posCartParkService,
            IRetailTransactionService retailTransactionService,
            ICustomerAppService customerAppService,
            IToastService toastService,
            ILoadingService loadingService,
            IDirectSalesService directSalesService,
            IThermalReceiptPrintService thermalPrintService,
            IPersonalDataProtectionService personalDataProtection,
            IDialogService? dialogService = null,
            IApplicationAuthorizationService? authorizationService = null,
            IInvoicePdfService? invoicePdfService = null,
            ICustomerDocumentService? customerDocumentService = null)
        {
            _authService = authService;
            _posReadService = posReadService ?? throw new ArgumentNullException(nameof(posReadService));
            _posCartParkService = posCartParkService ?? throw new ArgumentNullException(nameof(posCartParkService));
            _retailTransactionService = retailTransactionService ?? throw new ArgumentNullException(nameof(retailTransactionService));
            _customerAppService = customerAppService ?? throw new ArgumentNullException(nameof(customerAppService));
            _toastService = toastService;
            _loadingService = loadingService;
            _directSalesService = directSalesService;
            _thermalPrintService = thermalPrintService;
            _personalDataProtection = personalDataProtection;
            _dialogService = dialogService;
            _authorizationService = authorizationService;
            _invoicePdfService = invoicePdfService;
            _customerDocumentService = customerDocumentService;

            AllProducts = new ObservableCollection<PosProductItem>();
            QuickAccessProducts = new ObservableCollection<PosProductItem>();
            CartItems = new ObservableCollection<PosCartItem>();
            Warehouses = new ObservableCollection<PosWarehouseDto>();
            Payments = new ObservableCollection<PosPaymentEntry>();
            ParkedCarts = new ObservableCollection<ParkedPosCartSummaryDto>();
            SalesHistory = new ObservableCollection<SaleSummaryDto>();
            ReturnableLines = new ObservableCollection<PosReturnableLineItem>();

            FilteredProducts = CollectionViewSource.GetDefaultView(AllProducts);

            CartItems.CollectionChanged += OnCartItemsCollectionChanged;
            ParkedCarts.CollectionChanged += OnParkedCartsCollectionChanged;
            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

            InitializeAsync().SafeFireAndForget("DirectSalesViewModel.InitializeAsync");
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_disposed) return;
            if (string.Equals(evt.Scope, "ParkedPosCart", StringComparison.OrdinalIgnoreCase))
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(() => RefreshParkedCartsAsync().SafeFireAndForget("DirectSalesViewModel.RefreshParkedCartsAsync"));
                }
                else
                {
                    RefreshParkedCartsAsync().SafeFireAndForget("DirectSalesViewModel.RefreshParkedCartsAsync");
                }
            }
            else if (evt.Scope is "Sales" or "Finance")
            {
                TriggerDailyCashSummaryRefresh();
            }
        }

        private void TriggerDailyCashSummaryRefresh()
        {
            if (_disposed) return;
            _dailySummaryCts?.Cancel();
            _dailySummaryCts?.Dispose();
            _dailySummaryCts = new CancellationTokenSource();
            var ct = _dailySummaryCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200, ct);
                    if (_disposed || ct.IsCancellationRequested) return;
                    await LoadDailyCashSummaryAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    // Beklenen günlük kasa özet debounce iptali.
                }
            }, ct);
        }

        private async Task LoadDailyCashSummaryAsync(CancellationToken ct = default)
        {
            try
            {
                var result = await _posReadService.GetDailyCashSummaryAsync(null, SelectedWarehouse?.Id, ct);
                if (_disposed || ct.IsCancellationRequested || result.IsFailure || result.Value is not { } s)
                    return;

                var dispatcher = Application.Current?.Dispatcher;
                void Apply()
                {
                    if (_disposed) return;
                    DailySalesCount = s.SalesCount;
                    DailyCashTotal = s.CashTotal;
                    DailyCardTotal = s.CardTotal;
                    DailyBankTransferTotal = s.BankTransferTotal;
                    DailyOnAccountTotal = s.OnAccountTotal;
                    DailyReturnsTotal = s.ReturnsTotal;
                    DailyNetCashDrawerTotal = s.NetCashDrawerTotal;
                    DailyNetTurnover = s.NetDailyTurnover;
                }

                if (dispatcher != null && !dispatcher.CheckAccess())
                    dispatcher.Invoke(Apply);
                else
                    Apply();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.LoadDailyCashSummary] {ex.Message}");
            }
        }

        private void OnCartItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateAllTotals();
            if (TenderedAmount > 0)
            {
                OnPropertyChanged(nameof(ChangeAmount));
                OnPropertyChanged(nameof(HasChangeDue));
            }
        }

        private void OnParkedCartsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(HasParkedCarts));
            OnPropertyChanged(nameof(ParkedCartCount));
        }

        private async Task InitializeAsync()
        {
            IsBusy = true;
            _loadingService?.Show();
            try
            {
                var workspaceResult = await _posReadService.GetPosWorkspaceAsync(CanViewCost);
                if (_disposed) return;

                if (workspaceResult.IsFailure || workspaceResult.Value is not { } workspace)
                {
                    StatusMessage = workspaceResult.Error ?? "POS çalışma alanı yüklenemedi.";
                    IsActionSuccessful = false;
                    _toastService?.ShowError(StatusMessage);
                    return;
                }

                Warehouses.Clear();
                foreach (var w in workspace.Warehouses)
                    Warehouses.Add(w);

                QuickAccessProducts.Clear();
                foreach (var q in workspace.QuickAccessProducts)
                    QuickAccessProducts.Add(MapToPosProductItem(q));
                OnPropertyChanged(nameof(HasQuickAccessProducts));

                var defaultWarehouse = workspace.DefaultWarehouseId.HasValue
                    ? Warehouses.FirstOrDefault(w => w.Id == workspace.DefaultWarehouseId.Value)
                    : Warehouses.FirstOrDefault();

                if (defaultWarehouse != null)
                {
                    _selectedWarehouse = defaultWarehouse;
                    OnPropertyChanged(nameof(SelectedWarehouse));
                    await LoadProductsAsync(defaultWarehouse.Id, SearchText, CancellationToken.None);
                }

                await LoadRecentCustomersAsync();
                await RefreshParkedCartsAsync();
                await LoadDailyCashSummaryAsync();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Başlatma hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError("POS ekranı başlatılırken hata oluştu.");
            }
            finally
            {
                IsBusy = false;
                _loadingService?.Hide();
            }
        }

        #region Product Loading & 500k Server-Side Search

        private async Task LoadProductsForSelectedWarehouseAsync(int warehouseId)
        {
            if (_disposed) return;
            _productSearchCts?.Cancel();

            IsBusy = true;
            try
            {
                await LoadProductsAsync(warehouseId, SearchText, CancellationToken.None);

                var quickResult = await _posReadService.SearchPosProductsAsync(warehouseId, null, CanViewCost, 12);
                if (!_disposed && quickResult.IsSuccess && quickResult.Value is { } quickItems)
                {
                    QuickAccessProducts.Clear();
                    foreach (var p in quickItems)
                        QuickAccessProducts.Add(MapToPosProductItem(p));
                    OnPropertyChanged(nameof(HasQuickAccessProducts));
                }

                await RefreshParkedCartsAsync();
                await LoadDailyCashSummaryAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadProductsAsync(int warehouseId, string? query, CancellationToken ct)
        {
            var result = await _posReadService.SearchPosProductsAsync(warehouseId, query, CanViewCost, 40, ct);
            if (_disposed || ct.IsCancellationRequested) return;

            if (result.IsFailure || result.Value is not { } products)
            {
                StatusMessage = result.Error ?? "Ürünler yüklenemedi.";
                IsActionSuccessful = false;
                return;
            }

            AllProducts.Clear();
            foreach (var dto in products)
                AllProducts.Add(MapToPosProductItem(dto));

            StatusMessage = string.IsNullOrWhiteSpace(query)
                ? $"{AllProducts.Count} ürün listelendi."
                : $"'{query.Trim()}' için {AllProducts.Count} ürün bulundu.";
            IsActionSuccessful = true;
        }

        private async Task TriggerProductSearchAsync(string searchText)
        {
            if (_disposed || SelectedWarehouse == null) return;

            _productSearchCts?.Cancel();
            _productSearchCts?.Dispose();
            _productSearchCts = new CancellationTokenSource();
            var ct = _productSearchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                if (_disposed || ct.IsCancellationRequested || SelectedWarehouse == null) return;

                await LoadProductsAsync(SelectedWarehouse.Id, searchText, ct);
            }
            catch (OperationCanceledException)
            {
                // Beklenen ürün arama debounce iptali.
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.ProductSearch] {ex.Message}");
            }
        }

        private static PosProductItem MapToPosProductItem(PosProductDto dto)
        {
            return new PosProductItem
            {
                ProductId = dto.ProductId,
                ProductName = dto.ProductName,
                SKU = dto.Sku,
                Barcode = dto.Barcode,
                SalePrice = dto.SalePrice,
                PurchasePrice = dto.PurchasePrice,
                VatRate = dto.VatRate,
                PhysicalStock = dto.PhysicalStock,
                ReservedOrCustodyStock = dto.ReservedOrCustodyStock,
                AvailableStock = dto.AvailableStock,
                Unit = string.IsNullOrWhiteSpace(dto.Unit) ? "Adet" : dto.Unit,
                ImagePath = dto.ImagePath,
                CategoryName = dto.CategoryName
            };
        }

        #endregion

        #region Focus & Inline Drawers Commands

        [RelayCommand]
        private void RequestFocusBarcode()
        {
            FocusBarcodeRequested = true;
        }

        [RelayCommand]
        private void RequestFocusCustomerSearch()
        {
            FocusCustomerSearchRequested = true;
        }

        [RelayCommand]
        private void CloseActiveDrawer()
        {
            IsParkedCartsDrawerOpen = false;
            IsReturnDrawerOpen = false;
            IsQuickCustomerDrawerOpen = false;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task OpenParkedCartsDrawer()
        {
            IsReturnDrawerOpen = false;
            IsQuickCustomerDrawerOpen = false;
            IsParkedCartsDrawerOpen = true;
            await RefreshParkedCartsAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task OpenReturns()
        {
            if (!CanProcessReturns)
            {
                var warn = "Satış geçmişi ve iade işlemi için yetkiniz bulunmuyor.";
                StatusMessage = warn;
                IsActionSuccessful = false;
                _toastService?.ShowWarning(warn);
                return;
            }

            IsParkedCartsDrawerOpen = false;
            IsQuickCustomerDrawerOpen = false;
            IsReturnDrawerOpen = true;
            await SearchSalesHistoryAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void QuickAddCustomer()
        {
            IsParkedCartsDrawerOpen = false;
            IsReturnDrawerOpen = false;
            QuickCustomerFullName = string.Empty;
            QuickCustomerPhone = string.Empty;
            QuickCustomerTaxNumber = string.Empty;
            IsQuickCustomerDrawerOpen = true;
        }

        #endregion

        #region Customer Operations, Live Credit Risk & Inline Quick Customer

        private async Task RefreshSelectedCustomerRiskAsync(PosCustomerDto? customer)
        {
            _customerRiskCts?.Cancel();
            _customerRiskCts?.Dispose();
            _customerRiskCts = null;

            if (customer == null || customer.Id <= 0)
            {
                SelectedCustomerOpenBalance = 0m;
                SelectedCustomerOverdueAmount = 0m;
                HasCustomerRiskBanner = false;
                HasCustomerOverdueRisk = false;
                CustomerRiskSummaryText = string.Empty;
                return;
            }

            _customerRiskCts = new CancellationTokenSource();
            var ct = _customerRiskCts.Token;
            try
            {
                var riskResult = await _posReadService.GetCustomerCreditRiskAsync(customer.Id, ct);
                if (_disposed || ct.IsCancellationRequested || riskResult.IsFailure || riskResult.Value is not { } risk)
                    return;

                SelectedCustomerOpenBalance = risk.OpenReceivableBalance;
                SelectedCustomerOverdueAmount = risk.OverdueAmount;
                HasCustomerOverdueRisk = risk.OverdueAmount > 0m;
                HasCustomerRiskBanner = risk.OpenReceivableBalance > 0m || risk.OverdueAmount > 0m;

                if (risk.OverdueAmount > 0m)
                {
                    CustomerRiskSummaryText =
                        $"Cari Açık Bakiye: {risk.OpenReceivableBalance:N2} ₺ | Vadesi Geçmiş: {risk.OverdueAmount:N2} ₺ ({risk.OpenDebtCount} açık borç)";
                }
                else if (risk.OpenReceivableBalance > 0m)
                {
                    CustomerRiskSummaryText =
                        $"Cari Açık Bakiye: {risk.OpenReceivableBalance:N2} ₺ (Vadesi geçmiş borç yok)";
                }
                else
                {
                    CustomerRiskSummaryText = string.Empty;
                }
            }
            catch (OperationCanceledException)
            {
                // Beklenen iptal.
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.CustomerRisk] {ex.Message}");
            }
        }

        private async Task LoadRecentCustomersAsync()
        {
            try
            {
                var result = await _posReadService.SearchPosCustomersAsync(null, 25);
                if (_disposed || result.IsFailure || result.Value is not { } recentCustomers) return;

                RecentCustomers.Clear();
                foreach (var c in recentCustomers)
                    RecentCustomers.Add(c);

                FilterCustomersLocal();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.LoadRecentCustomers] {ex.Message}");
            }
        }

        private async Task TriggerCustomerSearchAsync(string searchText)
        {
            if (_disposed) return;

            _customerSearchCts?.Cancel();
            _customerSearchCts?.Dispose();
            _customerSearchCts = null;

            if (string.IsNullOrWhiteSpace(searchText))
            {
                FilterCustomersLocal();
                OnPropertyChanged(nameof(IsCustomerSearchOpen));
                return;
            }

            _customerSearchCts = new CancellationTokenSource();
            var ct = _customerSearchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                if (_disposed || ct.IsCancellationRequested) return;

                var result = await _posReadService.SearchPosCustomersAsync(searchText, 30, ct);
                if (_disposed || ct.IsCancellationRequested) return;

                FilteredCustomers.Clear();
                if (result.IsSuccess && result.Value is { } matchedCustomers)
                {
                    foreach (var c in matchedCustomers)
                        FilteredCustomers.Add(c);
                }
                OnPropertyChanged(nameof(IsCustomerSearchOpen));
            }
            catch (OperationCanceledException)
            {
                // Beklenen müşteri arama debounce iptali.
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.CustomerSearch] {ex.Message}");
                FilterCustomersLocal();
                OnPropertyChanged(nameof(IsCustomerSearchOpen));
            }
        }

        private void FilterCustomersLocal()
        {
            FilteredCustomers.Clear();
            var src = RecentCustomers.AsEnumerable();
            if (!string.IsNullOrWhiteSpace(CustomerSearch))
            {
                src = src.Where(c =>
                    c.FullName.Contains(CustomerSearch, StringComparison.OrdinalIgnoreCase) ||
                    c.CompanyName.Contains(CustomerSearch, StringComparison.OrdinalIgnoreCase) ||
                    c.CustomerCode.Contains(CustomerSearch, StringComparison.OrdinalIgnoreCase));
            }
            foreach (var c in src.Take(10))
                FilteredCustomers.Add(c);
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SaveQuickCustomer()
        {
            var fullName = QuickCustomerFullName?.Trim() ?? string.Empty;
            var phone = QuickCustomerPhone?.Trim() ?? string.Empty;
            var taxNo = QuickCustomerTaxNumber?.Trim();

            if (string.IsNullOrWhiteSpace(fullName))
            {
                _toastService?.ShowWarning("Ad Soyad veya Firma Unvanı zorunludur.");
                return;
            }
            if (string.IsNullOrWhiteSpace(phone))
            {
                _toastService?.ShowWarning("Telefon numarası zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var currentUser = _authService?.CurrentUser?.Username ?? "Kasiyer";
                var createDto = new CustomerCreateUpdateDto
                {
                    FullName = fullName,
                    CompanyName = string.IsNullOrWhiteSpace(taxNo) ? null : fullName,
                    PhoneNumber = phone,
                    TaxNumber = string.IsNullOrWhiteSpace(taxNo) ? null : taxNo,
                    City = "Belirtilmedi",
                    Type = string.IsNullOrWhiteSpace(taxNo) ? CustomerType.Individual : CustomerType.Corporate,
                    PerformedBy = currentUser
                };

                var createResult = await _customerAppService.CreateAsync(createDto);
                if (_disposed) return;

                if (createResult.IsFailure)
                {
                    var err = createResult.Error ?? "Müşteri oluşturulamadı.";
                    StatusMessage = err;
                    IsActionSuccessful = false;
                    _toastService?.ShowError(err);
                    return;
                }

                var newId = createResult.Value;
                var newCustomerDto = new PosCustomerDto(
                    newId,
                    string.Empty,
                    fullName,
                    createDto.CompanyName ?? string.Empty,
                    _personalDataProtection.Protect(phone, PersonalDataKind.Phone),
                    createDto.City,
                    string.Empty);

                RecentCustomers.Insert(0, newCustomerDto);
                FilterCustomersLocal();
                SelectedCustomer = newCustomerDto;
                IsQuickCustomerDrawerOpen = false;

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Customer", newId));
                StatusMessage = $"Müşteri eklendi ve seçildi: {fullName}";
                IsActionSuccessful = true;
                _toastService?.ShowSuccess($"Hızlı müşteri eklendi: {fullName}");
            }
            catch (Exception ex)
            {
                StatusMessage = $"Müşteri kayıt hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError(StatusMessage);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void SelectCustomer(PosCustomerDto? customer)
        {
            SelectedCustomer = customer;
            CustomerSearch = string.Empty;
        }

        [RelayCommand]
        private void ClearCustomer()
        {
            SelectedCustomer = null;
            CustomerSearch = string.Empty;
        }

        #endregion

        #region Global Discount & RBAC Validation

        private void ApplyGlobalDiscount()
        {
            foreach (var item in CartItems)
                item.DiscountPercent = _globalDiscountPercent;
            UpdateAllTotals();
        }

        private void ValidateCartItemRbac(PosCartItem item, string? propertyName)
        {
            if (_isValidatingCartItem) return;
            if (propertyName is not (nameof(PosCartItem.DiscountPercent) or nameof(PosCartItem.DiscountFlatAmount) or nameof(PosCartItem.UnitPrice) or nameof(PosCartItem.DiscountType)))
                return;

            _isValidatingCartItem = true;
            try
            {
                var effectiveDiscountPct = item.EffectiveDiscountPercent;
                if (effectiveDiscountPct > MaxAllowedDiscountPercent + 0.01m)
                {
                    item.DiscountPercent = item.LastValidDiscountPercent;
                    item.DiscountFlatAmount = item.LastValidDiscountFlatAmount;
                    var warn = $"İskonto tavanı aşıldı. Yetkiniz en fazla %{MaxAllowedDiscountPercent:0.##} iskonto uygulamaya izin veriyor.";
                    StatusMessage = warn;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning(warn);
                    return;
                }

                if (!CanOverrideDiscountLimit && item.ListSalePrice > 0m)
                {
                    var minAllowedUnitPrice = FinancialCalculator.RoundMoney(
                        item.ListSalePrice * (1m - MaxAllowedDiscountPercent / 100m));
                    if (item.UnitPrice < minAllowedUnitPrice)
                    {
                        item.UnitPrice = item.LastValidUnitPrice;
                        var warn = $"Birim fiyat yetkili iskonto tavanı (%{MaxAllowedDiscountPercent:0.##}) altına düşürülemez.";
                        StatusMessage = warn;
                        IsActionSuccessful = false;
                        _toastService?.ShowWarning(warn);
                        return;
                    }
                }

                if (item.PurchasePrice > 0m && item.EffectiveNetUnitPrice < item.PurchasePrice)
                {
                    if (!CanOverrideDiscountLimit)
                    {
                        item.UnitPrice = item.LastValidUnitPrice;
                        item.DiscountPercent = item.LastValidDiscountPercent;
                        item.DiscountFlatAmount = item.LastValidDiscountFlatAmount;
                        item.IsBelowCostOverride = false;
                        var warn = "Maliyet altı birim fiyat veya iskonto için yönetici yetkisi gereklidir.";
                        StatusMessage = warn;
                        IsActionSuccessful = false;
                        _toastService?.ShowWarning(warn);
                        return;
                    }

                    item.IsBelowCostOverride = true;
                    StatusMessage = $"Yönetici onayı: '{item.ProductName}' maliyet altı fiyatla işleniyor. Satış öncesi gerekçe belirtin.";
                    IsActionSuccessful = true;
                }
                else
                {
                    item.IsBelowCostOverride = false;
                }

                item.CommitValidPricing();
            }
            finally
            {
                _isValidatingCartItem = false;
                OnPropertyChanged(nameof(HasBelowCostOverride));
            }
        }

        #endregion

        #region Cart Operations

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void AddToCart(object? parameter)
        {
            if (parameter is not PosProductItem product) return;
            AddProductToCart(
                product.ProductId,
                product.ProductName,
                product.SalePrice,
                product.PurchasePrice,
                product.VatRate,
                product.AvailableStock);
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task BarcodeScan()
        {
            var term = BarcodeText?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(term) || SelectedWarehouse == null) return;

            IsBusy = true;
            try
            {
                var result = await _posReadService.ResolveByBarcodeAsync(SelectedWarehouse.Id, term, CanViewCost);
                if (_disposed) return;

                if (result.IsSuccess && result.Value is { } product)
                {
                    AddProductToCart(
                        product.ProductId,
                        product.ProductName,
                        product.SalePrice,
                        product.PurchasePrice,
                        product.VatRate,
                        product.AvailableStock);
                    if (product.AvailableStock > 0)
                    {
                        StatusMessage = $"'{product.ProductName}' barkod ile sepete eklendi.";
                        IsActionSuccessful = true;
                    }
                }
                else
                {
                    StatusMessage = $"Barkod veya SKU bulunamadı: {term}";
                    IsActionSuccessful = false;
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Barkod arama hatası: {ex.Message}";
                IsActionSuccessful = false;
            }
            finally
            {
                BarcodeText = string.Empty;
                IsBusy = false;
                FocusBarcodeRequested = true;
            }
        }

        private void OnCartItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (sender is PosCartItem item)
                ValidateCartItemRbac(item, e.PropertyName);

            UpdateAllTotals();
            if (TenderedAmount > 0)
            {
                OnPropertyChanged(nameof(ChangeAmount));
                OnPropertyChanged(nameof(HasChangeDue));
            }
        }

        private void AddProductToCart(
            int productId,
            string productName,
            decimal salePrice,
            decimal purchasePrice,
            int vatRate,
            int maxAvailableQty)
        {
            if (maxAvailableQty <= 5 && maxAvailableQty > 0)
            {
                StockWarningMessage = $"Uyarı: '{productName}' düşük stokta (Satılabilir: {maxAvailableQty}).";
            }
            else if (maxAvailableQty <= 0)
            {
                StockWarningMessage = $"Stok yok: '{productName}' satılabilir stoğu tükendi (Ayrılan/Emanet hariç).";
                StatusMessage = $"'{productName}' için satılabilir stok bulunmuyor.";
                IsActionSuccessful = false;
                return;
            }
            else
            {
                StockWarningMessage = string.Empty;
            }

            var existing = CartItems.FirstOrDefault(i => i.ProductId == productId);
            if (existing != null)
            {
                if (existing.Quantity >= maxAvailableQty)
                {
                    StatusMessage = $"Yetersiz satılabilir stok: '{productName}' (Maksimum: {maxAvailableQty}).";
                    IsActionSuccessful = false;
                    return;
                }
                existing.Quantity++;
            }
            else
            {
                var item = new PosCartItem
                {
                    ProductId = productId,
                    ProductName = productName,
                    ListSalePrice = salePrice,
                    PurchasePrice = purchasePrice,
                    UnitPrice = salePrice,
                    Quantity = 1,
                    MaxQuantity = maxAvailableQty,
                    TaxRate = vatRate,
                    DiscountPercent = _globalDiscountPercent,
                    DiscountType = DiscountType.Percentage
                };
                item.CommitValidPricing();
                item.PropertyChanged += OnCartItemPropertyChanged;
                CartItems.Add(item);
            }

            UpdateAllTotals();
            StatusMessage = $"'{productName}' sepete eklendi.";
            IsActionSuccessful = true;
            FocusBarcodeRequested = true;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void IncreaseQuantity(object? parameter)
        {
            if (parameter is PosCartItem item)
            {
                if (item.Quantity < item.MaxQuantity)
                {
                    item.Quantity++;
                    UpdateAllTotals();
                }
                else
                {
                    StatusMessage = $"Yetersiz satılabilir stok. Maksimum: {item.MaxQuantity}";
                    IsActionSuccessful = false;
                }
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void DecreaseQuantity(object? parameter)
        {
            if (parameter is PosCartItem item)
            {
                if (item.Quantity > 1)
                {
                    item.Quantity--;
                    UpdateAllTotals();
                }
                else
                {
                    item.PropertyChanged -= OnCartItemPropertyChanged;
                    CartItems.Remove(item);
                    UpdateAllTotals();
                }
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void RemoveFromCart(object? parameter)
        {
            if (parameter is PosCartItem item)
            {
                item.PropertyChanged -= OnCartItemPropertyChanged;
                CartItems.Remove(item);
                UpdateAllTotals();
                StatusMessage = $"'{item.ProductName}' sepetten çıkarıldı.";
                IsActionSuccessful = true;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ClearCart()
        {
            if (CartItems.Count == 0) return;
            bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                "Sepeti temizlemek istiyor musunuz?",
                "Sepeti Temizle");
            if (confirmed)
            {
                ResetCartState();
                StatusMessage = "Sepet temizlendi.";
                IsActionSuccessful = true;
            }
        }

        private void ResetCartState()
        {
            foreach (var item in CartItems)
            {
                item.PropertyChanged -= OnCartItemPropertyChanged;
            }
            CartItems.Clear();
            Payments.Clear();
            _saleAttemptId = Guid.NewGuid();
            TenderedAmount = 0m;
            HoldInStoreAsCustody = false;
            BelowCostOverrideReason = string.Empty;
            _globalDiscountPercent = 0m;
            OnPropertyChanged(nameof(GlobalDiscountPercent));
            OnPropertyChanged(nameof(HasBelowCostOverride));
            UpdateAllTotals();
        }

        #endregion

        #region Persistent Multi-PC Hold / Park Cart (IPosCartParkService)

        private async Task RefreshParkedCartsAsync()
        {
            try
            {
                var result = await _posCartParkService.GetParkedCartsAsync(SelectedWarehouse?.Id);
                if (_disposed || result.IsFailure || result.Value is not { } parkedList) return;

                ParkedCarts.Clear();
                foreach (var p in parkedList)
                    ParkedCarts.Add(p);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DirectSales.RefreshParkedCarts] {ex.Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ParkCurrentCart()
        {
            if (CartItems.Count == 0 || SelectedWarehouse == null)
            {
                StatusMessage = "Park edilecek ürün bulunmuyor.";
                IsActionSuccessful = false;
                return;
            }

            IsBusy = true;
            try
            {
                var localTimeText = DateTime.UtcNow.ToLocalTime().ToString("HH:mm");
                var label = SelectedCustomer != null
                    ? $"{SelectedCustomer.FullName} ({localTimeText})"
                    : $"Askı Sepet #{ParkedCarts.Count + 1} ({localTimeText})";

                var cashierName = _authService?.CurrentUser?.Username ?? "Kasiyer";
                var items = CartItems.Select(i => new ParkPosCartItemInput(
                    i.ProductId,
                    i.Quantity,
                    i.UnitPrice,
                    i.DiscountPercent,
                    i.TaxRate,
                    i.ProductName)).ToList();

                var request = new ParkPosCartRequest(
                    SelectedWarehouse.Id,
                    SelectedCustomer?.Id,
                    label,
                    cashierName,
                    GlobalDiscountPercent,
                    items);

                var result = await _posCartParkService.ParkCartAsync(request);
                if (_disposed) return;

                if (result.IsFailure || result.Value is not { } parkedSummary)
                {
                    StatusMessage = result.Error ?? "Sepet park edilemedi.";
                    IsActionSuccessful = false;
                    _toastService?.ShowError(StatusMessage);
                    return;
                }

                ResetCartState();
                SelectedCustomer = null;
                await RefreshParkedCartsAsync();

                StatusMessage = $"Sepet kalıcı olarak park edildi (stok kilitlenmedi): {parkedSummary.Label}";
                IsActionSuccessful = true;
                _toastService?.ShowSuccess($"Sepet askıya alındı: {parkedSummary.Label}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task RestoreParkedCart(ParkedPosCartSummaryDto? parkedCart)
        {
            if (parkedCart == null) return;

            if (CartItems.Count > 0)
            {
                bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                    "Mevcut sepet temizlenip askıdaki sepet yüklenecek. Devam edilsin mi?",
                    "Sepet Değiştir");
                if (!confirmed) return;
            }

            IsBusy = true;
            try
            {
                var result = await _posCartParkService.RestoreAndRemoveParkedCartAsync(parkedCart.Id, CanViewCost);
                if (_disposed) return;

                if (result.IsFailure || result.Value is not { } restored)
                {
                    StatusMessage = result.Error ?? "Askıdaki sepet geri çağrılamadı.";
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning(StatusMessage);
                    await RefreshParkedCartsAsync();
                    return;
                }

                ResetCartState();

                if (restored.WarehouseId > 0 && SelectedWarehouse?.Id != restored.WarehouseId)
                {
                    var matchingWarehouse = Warehouses.FirstOrDefault(w => w.Id == restored.WarehouseId);
                    if (matchingWarehouse != null)
                    {
                        _selectedWarehouse = matchingWarehouse;
                        OnPropertyChanged(nameof(SelectedWarehouse));
                    }
                }

                SelectedCustomer = restored.Customer;
                _globalDiscountPercent = Math.Min(restored.GlobalDiscountPercent, MaxAllowedDiscountPercent);
                OnPropertyChanged(nameof(GlobalDiscountPercent));

                foreach (var item in restored.Items)
                {
                    var cartItem = new PosCartItem
                    {
                        ProductId = item.ProductId,
                        ProductName = item.ProductName,
                        ListSalePrice = item.CurrentSalePrice,
                        PurchasePrice = item.PurchasePrice,
                        MaxQuantity = item.AvailableStock,
                        Quantity = item.AdjustedQuantity,
                        UnitPrice = item.UnitPrice,
                        TaxRate = item.TaxRate,
                        DiscountPercent = Math.Min(item.DiscountPercent, MaxAllowedDiscountPercent),
                        DiscountType = DiscountType.Percentage
                    };
                    cartItem.CommitValidPricing();
                    cartItem.PropertyChanged += OnCartItemPropertyChanged;
                    CartItems.Add(cartItem);
                }

                UpdateAllTotals();
                IsParkedCartsDrawerOpen = false;
                await RefreshParkedCartsAsync();

                if (restored.Warnings.Count > 0)
                {
                    var warningText = string.Join(" ", restored.Warnings);
                    StockWarningMessage = warningText;
                    _toastService?.ShowWarning(warningText);
                }
                else
                {
                    StockWarningMessage = string.Empty;
                }

                StatusMessage = $"Askıdaki sepet geri yüklendi: {restored.Label}";
                IsActionSuccessful = true;
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task DeleteParkedCart(ParkedPosCartSummaryDto? parkedCart)
        {
            if (parkedCart == null) return;

            IsBusy = true;
            try
            {
                var result = await _posCartParkService.DeleteParkedCartAsync(parkedCart.Id);
                if (_disposed) return;

                if (result.IsFailure)
                {
                    _toastService?.ShowError(result.Error ?? "Askıdaki sepet silinemedi.");
                    return;
                }

                await RefreshParkedCartsAsync();
                StatusMessage = $"Askıdaki sepet silindi: {parkedCart.Label}";
                IsActionSuccessful = true;
            }
            finally
            {
                IsBusy = false;
            }
        }

        #endregion

        #region Inline Sales History & Append-Only Return (IRetailTransactionService)

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SearchSalesHistoryAsync()
        {
            if (!CanProcessReturns) return;

            IsBusy = true;
            try
            {
                DateTime? startUtc = ReturnSearchDateFrom.HasValue
                    ? DateTime.SpecifyKind(ReturnSearchDateFrom.Value.Date, DateTimeKind.Local).ToUniversalTime()
                    : null;
                DateTime? endUtc = ReturnSearchDateTo.HasValue
                    ? DateTime.SpecifyKind(ReturnSearchDateTo.Value.Date.AddDays(1).AddTicks(-1), DateTimeKind.Local).ToUniversalTime()
                    : null;

                var query = new SaleSearchQuery(ReturnSearchText?.Trim(), startUtc, endUtc, 50);
                var result = await _retailTransactionService.SearchSalesAsync(query);
                if (_disposed) return;

                SalesHistory.Clear();
                if (result.IsSuccess && result.Value is { } historyItems)
                {
                    foreach (var s in historyItems)
                        SalesHistory.Add(s);
                }
                else
                {
                    _toastService?.ShowError(result.Error ?? "Satış geçmişi yüklenemedi.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadSelectedReturnSaleAsync(SaleSummaryDto? sale)
        {
            ClearReturnableLines();
            SelectedReturnSaleDetail = null;

            if (sale == null || !CanProcessReturns)
            {
                OnPropertyChanged(nameof(CalculatedReturnTotal));
                return;
            }

            IsBusy = true;
            try
            {
                var result = await _retailTransactionService.GetReturnableSaleAsync(sale.SalesOrderId);
                if (_disposed) return;

                if (result.IsFailure || result.Value is not { } returnableDetail)
                {
                    _toastService?.ShowError(result.Error ?? "Satış kalemleri alınamadı.");
                    return;
                }

                SelectedReturnSaleDetail = returnableDetail;
                foreach (var line in returnableDetail.Lines)
                {
                    var row = new PosReturnableLineItem(line);
                    row.PropertyChanged += OnReturnLinePropertyChanged;
                    ReturnableLines.Add(row);
                }

                OnPropertyChanged(nameof(CalculatedReturnTotal));
                ConfirmReturnCommand.NotifyCanExecuteChanged();
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void ClearReturnableLines()
        {
            foreach (var line in ReturnableLines)
                line.PropertyChanged -= OnReturnLinePropertyChanged;
            ReturnableLines.Clear();
        }

        private void OnReturnLinePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PosReturnableLineItem.ReturnQuantity))
            {
                OnPropertyChanged(nameof(CalculatedReturnTotal));
                ConfirmReturnCommand.NotifyCanExecuteChanged();
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void SelectAllReturnQuantities()
        {
            foreach (var line in ReturnableLines)
                line.ReturnQuantity = line.RemainingQuantity;
            OnPropertyChanged(nameof(CalculatedReturnTotal));
            ConfirmReturnCommand.NotifyCanExecuteChanged();
        }

        private bool CanConfirmReturn()
            => IsNotBusy
               && CanProcessReturns
               && SelectedReturnSale != null
               && !string.IsNullOrWhiteSpace(ReturnReason)
               && ReturnableLines.Any(l => l.ReturnQuantity > 0);

        [RelayCommand(CanExecute = nameof(CanConfirmReturn))]
        private async Task ConfirmReturn()
        {
            if (!CanConfirmReturn() || SelectedReturnSale == null || SelectedReturnSaleDetail == null)
                return;

            var selectedLines = ReturnableLines.Where(l => l.ReturnQuantity > 0).ToList();
            if (selectedLines.Count == 0) return;

            var returnTotal = CalculatedReturnTotal;
            if (returnTotal <= 0m) return;

            var warehouseId = SelectedReturnSaleDetail.OriginalWarehouseId
                              ?? SelectedWarehouse?.Id
                              ?? 0;
            if (warehouseId <= 0)
            {
                _toastService?.ShowWarning("İade için geçerli depo bulunamadı.");
                return;
            }

            var refundMethod = ReturnRefundMethod;
            if (refundMethod != PaymentMethod.OnAccount && returnTotal > SelectedReturnSaleDetail.ExternalPaymentRemaining)
            {
                _toastService?.ShowWarning(
                    $"Nakit/Kart iadesi kalan dış tahsilat tutarını ({SelectedReturnSaleDetail.ExternalPaymentRemaining:N2} ₺) aşamaz. Cariye Alacak seçin.");
                return;
            }

            IsBusy = true;
            try
            {
                var currentUser = _authService?.CurrentUser?.Username ?? "Kasiyer";
                var lineInputs = selectedLines
                    .Select(l => new SalesReturnLineInput(
                        l.SalesOrderItemId,
                        l.ReturnQuantity,
                        ReturnDisposition.Restock,
                        warehouseId))
                    .ToList();

                var refunds = new[]
                {
                    new PaymentAllocationInput(refundMethod, returnTotal, $"POS İade ({SelectedReturnSale.OrderNumber})")
                };

                var command = new ReturnSaleCommand(
                    SelectedReturnSale.SalesOrderId,
                    lineInputs,
                    refunds,
                    ReturnReason.Trim(),
                    "POS Satır İçi İade",
                    currentUser,
                    Guid.NewGuid().ToString());

                var result = await _retailTransactionService.ReturnSaleAsync(command);
                if (_disposed) return;

                if (result.IsFailure || result.Value is not { } returnResult)
                {
                    var err = result.Error ?? "İade işlemi tamamlanamadı.";
                    StatusMessage = err;
                    IsActionSuccessful = false;
                    _toastService?.ShowError(err);
                    return;
                }

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Sales", SelectedReturnSale.SalesOrderId));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Inventory", warehouseId));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("CustomerLedger"));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance", returnResult.ReturnId));

                ReturnReason = string.Empty;
                LastCompletedReturnId = returnResult.ReturnId;
                StatusMessage = $"İade tamamlandı. İade No: {returnResult.ReturnNumber} ({returnResult.TotalAmount:N2} ₺)";
                IsActionSuccessful = true;
                _toastService?.ShowSuccess($"İade onaylandı: {returnResult.ReturnNumber}");

                ArchiveReturnReceiptToDmsAsync(returnResult.ReturnId)
                    .SafeFireAndForget("DirectSalesViewModel.ArchiveReturnReceiptToDmsAsync");

                await LoadSelectedReturnSaleAsync(SelectedReturnSale);
                await SearchSalesHistoryAsync();
                await LoadDailyCashSummaryAsync();
                if (SelectedWarehouse != null)
                    await LoadProductsAsync(SelectedWarehouse.Id, SearchText, CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        #endregion

        #region Cash Change Calculator & Quick Banknotes

        [RelayCommand]
        private void SetTenderedPreset(object? param)
        {
            if (param == null) return;
            if (decimal.TryParse(param.ToString(), out var val))
            {
                TenderedAmount = val;
            }
        }

        [RelayCommand]
        private void AddTenderedBanknote(object? param)
        {
            if (param == null) return;
            if (decimal.TryParse(param.ToString(), out var val) && val > 0m)
            {
                TenderedAmount = FinancialCalculator.RoundMoney(TenderedAmount + val);
            }
        }

        [RelayCommand]
        private void ClearTendered()
        {
            TenderedAmount = 0m;
        }

        [RelayCommand]
        private void SetTenderedExact()
        {
            TenderedAmount = GrandTotal;
        }

        #endregion

        #region Payment Operations & Sale Completion

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task AddPayment()
        {
            if (PaymentAmount <= 0) return;

            var amount = Math.Min(PaymentAmount, RemainingAmount);
            if (amount <= 0)
            {
                StatusMessage = "Kalan tutar zaten ödendi.";
                return;
            }

            if (SelectedPaymentMethod == PaymentMethod.OnAccount)
            {
                if (SelectedCustomer == null)
                {
                    _toastService?.ShowWarning("Veresiye / Cari Satış yapabilmek için önce kayıtlı bir müşteri seçmelisiniz.");
                    return;
                }

                var confirmed = await CheckOnAccountRiskAsync(SelectedCustomer, amount);
                if (!confirmed)
                {
                    StatusMessage = "Cari ödeme kullanıcı tarafından onaylanmadı.";
                    return;
                }
            }

            Payments.Add(new PosPaymentEntry
            {
                PaymentMethod = SelectedPaymentMethod,
                Amount = amount,
                Reference = PaymentReference
            });

            PaymentAmount = 0;
            PaymentReference = string.Empty;
            UpdateAllTotals();

            StatusMessage = $"Ödeme eklendi. Kalan: {RemainingAmount:C}";
            IsActionSuccessful = true;

            if (CanCompleteSale)
            {
                await CompleteSale();
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void RemovePayment(object? parameter)
        {
            if (parameter is PosPaymentEntry entry)
            {
                Payments.Remove(entry);
                UpdateAllTotals();
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PayFullCash() => await PayFull(PaymentMethod.Cash);

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PayFullCard() => await PayFull(PaymentMethod.CreditCard);

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PayFullOnAccount()
        {
            if (SelectedCustomer == null)
            {
                _toastService?.ShowWarning("Veresiye / Cari Satış yapabilmek için önce kayıtlı bir müşteri seçmelisiniz (F4 / F7).");
                return;
            }

            var confirmed = await CheckOnAccountRiskAsync(SelectedCustomer, GrandTotal);
            if (!confirmed)
            {
                StatusMessage = "Cari satış kullanıcı tarafından onaylanmadı.";
                return;
            }

            await PayFull(PaymentMethod.OnAccount);
        }

        private async Task<bool> CheckOnAccountRiskAsync(PosCustomerDto customer, decimal additionalAmount)
        {
            try
            {
                var riskResult = await _posReadService.GetCustomerCreditRiskAsync(customer.Id);
                if (riskResult.IsFailure || riskResult.Value is not { } risk)
                    return true;

                if (risk.OpenReceivableBalance > 0 || risk.OverdueAmount > 0)
                {
                    var newTotal = FinancialCalculator.RoundMoney(risk.OpenReceivableBalance + additionalAmount);
                    var msg =
                        "CARİ RİSK UYARISI\n\n" +
                        $"Müşteri: {customer.FullName}\n" +
                        $"Mevcut Açık Bakiye: {risk.OpenReceivableBalance:C2}\n" +
                        $"Eklenecek Tutar: {additionalAmount:C2}\n" +
                        $"Yeni Toplam Borç: {newTotal:C2}\n";

                    if (risk.OverdueAmount > 0)
                    {
                        msg += $"\nDİKKAT: Bu müşterinin {risk.OverdueAmount:C2} tutarında vadesi geçmiş borcu bulunmaktadır.\n";
                    }

                    msg += "\nAçık hesap (veresiye) satışa devam etmek istiyor musunuz?";

                    if (_dialogService != null)
                        return await _dialogService.ShowConfirmationAsync(msg, "Cari Risk / Açık Hesap Onayı");

                    _toastService?.ShowWarning("Cari Risk Uyarısı", msg);
                    return false;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Cari risk kontrol hatası: {ex.Message}");
            }

            return true;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PayFull(PaymentMethod method)
        {
            if (CartItems.Count == 0 || GrandTotal <= 0) return;

            Payments.Clear();
            Payments.Add(new PosPaymentEntry
            {
                PaymentMethod = method,
                Amount = GrandTotal,
                Reference = string.Empty
            });

            UpdateAllTotals();
            await CompleteSale();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task CompleteSale()
        {
            if (SelectedWarehouse == null || _isCompletingSale || CartItems == null || CartItems.Count == 0 || GrandTotal <= 0)
                return;

            if (HasBelowCostOverride)
            {
                if (!CanOverrideDiscountLimit)
                {
                    var warn = "Sepette maliyet altı ürün bulunuyor; yetkiniz bu satışı tamamlamaya izin vermiyor.";
                    StatusMessage = warn;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning(warn);
                    return;
                }

                if (string.IsNullOrWhiteSpace(BelowCostOverrideReason))
                {
                    var reasonConfirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                        "Sepette maliyet altı birim fiyatlı ürün bulunuyor. Yönetici onayı ile devam edilsin mi?",
                        "Maliyet Altı Satış Onayı");
                    if (!reasonConfirmed)
                    {
                        StatusMessage = "Maliyet altı satış yönetici tarafından onaylanmadı.";
                        IsActionSuccessful = false;
                        return;
                    }
                    BelowCostOverrideReason = "Yönetici anlık POS onayı";
                }
            }

            if (RemainingAmount > 0 && Payments.Count == 0)
            {
                if (SelectedPaymentMethod == PaymentMethod.OnAccount)
                {
                    await PayFullOnAccount();
                    return;
                }

                await PayFull(SelectedPaymentMethod);
                return;
            }

            if (!CanCompleteSale) return;

            if (ConfirmBeforeCompleteSale)
            {
                var paymentDesc = string.Join(", ", Payments.Select(p =>
                    $"{GetPaymentMethodName(p.PaymentMethod)}: {p.Amount:C}"));
                var changeNotice = ChangeAmount > 0 ? $"\nPara Üstü: {ChangeAmount:C}" : string.Empty;
                var custodyNotice = HoldInStoreAsCustody ? "\nTeslimat: Mağazada Emanet (Teslim Bekleyecek)" : string.Empty;
                var confirmText =
                    $"Toplam: {GrandTotal:C}\n" +
                    $"Ödeme: {paymentDesc}{changeNotice}{custodyNotice}\n\n" +
                    "Satışı tamamlamak istiyor musunuz?";

                bool confirmed = _dialogService != null
                    ? await _dialogService.ShowConfirmationAsync(confirmText, "Satış Onayı")
                    : true;

                if (!confirmed) return;
            }

            var isCustodySale = HoldInStoreAsCustody;
            try
            {
                _isCompletingSale = true;
                IsBusy = true;
                _loadingService?.Show();

                var currentUserName = _authService?.CurrentUser?.Username ?? "Kasiyer";
                var soldQuantitiesByProduct = CartItems
                    .GroupBy(i => i.ProductId)
                    .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));

                var saleNotes = isCustodySale
                    ? $"POS Perakende Satış - Mağaza Emanet ({SelectedWarehouse.Name})"
                    : $"POS Perakende Satış ({SelectedWarehouse.Name})";
                if (HasBelowCostOverride)
                {
                    saleNotes += $" | [Maliyet Altı Yönetici Onayı: {BelowCostOverrideReason.Trim()} - {currentUserName}]";
                }

                var transferredQuoteId = SourceStandardQuoteId;
                var salesOrder = await _directSalesService.ProcessSaleAsync(
                    SelectedCustomer?.Id,
                    CustomerDisplayName,
                    SelectedWarehouse.Id,
                    CartItems,
                    Payments,
                    saleNotes,
                    currentUserName,
                    _saleAttemptId.ToString(),
                    holdInStoreAsCustody: isCustodySale,
                    sourceStandardQuoteId: transferredQuoteId,
                    quoteConversionIdempotencyKey: QuoteConversionIdempotencyKey);

                if (transferredQuoteId.HasValue)
                {
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Quote", transferredQuoteId.Value));
                    ClearSourceQuoteBridge();
                }

                LastCompletedOrder = salesOrder;
                _lastCashReceived = TenderedAmount > 0m ? TenderedAmount : null;
                _lastChangeDue = ChangeAmount > 0m ? ChangeAmount : null;
                StatusMessage = isCustodySale
                    ? $"Mal mağazada emanet ayrıldı (fiziksel stoktan düşülmedi). Sipariş No: {salesOrder.OrderNumber}"
                    : $"Satış tamamlandı. Sipariş No: {salesOrder.OrderNumber}";
                IsActionSuccessful = true;

                ArchiveSaleReceiptToDmsAsync(salesOrder, _lastCashReceived, _lastChangeDue)
                    .SafeFireAndForget("DirectSalesViewModel.ArchiveSaleReceiptToDmsAsync");

                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Sales", salesOrder.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Inventory", SelectedWarehouse.Id));
                if (SelectedCustomer != null)
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("CustomerLedger", SelectedCustomer.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance", salesOrder.Id));

                if (AutoPrintReceipt && _thermalPrintService != null)
                {
                    var printResult = await _thermalPrintService.PrintReceiptAsync(salesOrder);
                    if (printResult.IsFailure)
                    {
                        _toastService?.ShowWarning(printResult.Error ?? "Termal fiş yazdırılamadı.");
                    }
                }

                foreach (var (productId, soldQty) in soldQuantitiesByProduct)
                {
                    ApplyLocalStockUpdate(AllProducts, productId, soldQty, isCustodySale);
                    ApplyLocalStockUpdate(QuickAccessProducts, productId, soldQty, isCustodySale);
                }

                ResetCartState();
                await LoadDailyCashSummaryAsync();
                if (SelectedCustomer != null)
                {
                    RefreshSelectedCustomerRiskAsync(SelectedCustomer)
                        .SafeFireAndForget("DirectSalesViewModel.RefreshSelectedCustomerRiskAsync");
                }
                FocusBarcodeRequested = true;

                _toastService?.ShowSuccess(isCustodySale
                    ? $"Mal mağazada emanet ayrıldı: Sipariş #{salesOrder.OrderNumber}"
                    : $"Satış tamamlandı: Sipariş #{salesOrder.OrderNumber}");
            }
            catch (Exception ex)
            {
                StatusMessage = $"Satış hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError($"Satış tamamlanamadı:\n{ex.Message}");
            }
            finally
            {
                _isCompletingSale = false;
                IsBusy = false;
                _loadingService?.Hide();
            }
        }

        private static void ApplyLocalStockUpdate(
            IEnumerable<PosProductItem> list,
            int productId,
            int soldQty,
            bool isCustodySale)
        {
            var item = list.FirstOrDefault(p => p.ProductId == productId);
            if (item == null) return;

            if (isCustodySale)
            {
                item.ReservedOrCustodyStock += soldQty;
            }
            else
            {
                item.PhysicalStock = Math.Max(0, item.PhysicalStock - soldQty);
            }
            item.AvailableStock = Math.Max(0, item.PhysicalStock - item.ReservedOrCustodyStock);
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PrintLastReceipt()
        {
            if (LastCompletedOrder == null)
            {
                _toastService?.ShowError("Yazdırılacak son satış bulunamadı.");
                return;
            }

            if (_thermalPrintService != null)
            {
                var printResult = await _thermalPrintService.PrintReceiptAsync(LastCompletedOrder);
                if (printResult.IsSuccess)
                {
                    _toastService?.ShowSuccess("Fiş yazıcıya gönderildi.");
                }
                else
                {
                    _toastService?.ShowError(printResult.Error ?? "Fiş yazdırılamadı.");
                }
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PrintLastThermalReceipt(object? parameter)
        {
            if (_invoicePdfService is null)
            {
                _toastService?.ShowWarning("PDF yazdırma servisi yapılandırılmamış.");
                return;
            }

            SalesOrder? order = null;
            decimal? cashReceived = null;
            decimal? changeDue = null;

            if (parameter is SaleSummaryDto summary)
            {
                order = await _directSalesService.GetSalesOrderForReceiptAsync(summary.SalesOrderId);
            }
            else if (LastCompletedOrder != null)
            {
                order = LastCompletedOrder;
                cashReceived = _lastCashReceived;
                changeDue = _lastChangeDue;
            }

            if (order == null)
            {
                _toastService?.ShowWarning("80mm termal fiş için satış kaydı bulunamadı.");
                return;
            }

            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "KamatekPOS");
                Directory.CreateDirectory(dir);
                var safeNo = string.IsNullOrWhiteSpace(order.OrderNumber) ? $"SO_{order.Id}" : order.OrderNumber.Replace("/", "-");
                var filePath = Path.Combine(dir, $"Fis_80mm_{safeNo}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
                _invoicePdfService.GenerateThermalPosReceipt(order, filePath, cashReceived, changeDue);
                OpenPdfFile(filePath);
                StatusMessage = $"80mm termal fiş PDF oluşturuldu: {order.OrderNumber}";
                IsActionSuccessful = true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"80mm fiş PDF hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError(StatusMessage);
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PrintLastA4Receipt(object? parameter)
        {
            if (_invoicePdfService is null)
            {
                _toastService?.ShowWarning("PDF yazdırma servisi yapılandırılmamış.");
                return;
            }

            SalesOrder? order = parameter is SaleSummaryDto summary
                ? await _directSalesService.GetSalesOrderForReceiptAsync(summary.SalesOrderId)
                : LastCompletedOrder;

            if (order == null)
            {
                _toastService?.ShowWarning("A4 satış makbuzu için satış kaydı bulunamadı.");
                return;
            }

            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "KamatekPOS");
                Directory.CreateDirectory(dir);
                var safeNo = string.IsNullOrWhiteSpace(order.OrderNumber) ? $"SO_{order.Id}" : order.OrderNumber.Replace("/", "-");
                var filePath = Path.Combine(dir, $"Makbuz_A4_{safeNo}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
                _invoicePdfService.GenerateInvoice(order, filePath);
                OpenPdfFile(filePath);
                StatusMessage = $"A4 satış makbuzu PDF oluşturuldu: {order.OrderNumber}";
                IsActionSuccessful = true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"A4 makbuz PDF hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError(StatusMessage);
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task PrintReturnReceipt()
        {
            if (_invoicePdfService is null)
            {
                _toastService?.ShowWarning("PDF yazdırma servisi yapılandırılmamış.");
                return;
            }

            if (!LastCompletedReturnId.HasValue)
            {
                _toastService?.ShowWarning("Yazdırılacak iade makbuzu bulunamadı.");
                return;
            }

            try
            {
                var salesReturn = await _directSalesService.GetSalesReturnForReceiptAsync(LastCompletedReturnId.Value);
                if (salesReturn == null)
                {
                    _toastService?.ShowWarning("İade kaydı bulunamadı.");
                    return;
                }

                var dir = Path.Combine(Path.GetTempPath(), "KamatekPOS");
                Directory.CreateDirectory(dir);
                var safeNo = string.IsNullOrWhiteSpace(salesReturn.ReturnNumber) ? $"SRET_{salesReturn.Id}" : salesReturn.ReturnNumber.Replace("/", "-");
                var filePath = Path.Combine(dir, $"Iade_Makbuzu_{safeNo}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");
                _invoicePdfService.GeneratePosReturnReceipt(salesReturn, salesReturn.SalesOrder, filePath);
                OpenPdfFile(filePath);
                StatusMessage = $"İade/storno makbuzu PDF oluşturuldu: {salesReturn.ReturnNumber}";
                IsActionSuccessful = true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"İade makbuzu PDF hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError(StatusMessage);
            }
        }

        private async Task ArchiveSaleReceiptToDmsAsync(SalesOrder salesOrder, decimal? cashReceived, decimal? changeDue)
        {
            if (_customerDocumentService is null || _invoicePdfService is null) return;
            if (salesOrder.CustomerId is not > 0) return;

            string? tempFile = null;
            try
            {
                var dir = Path.Combine(Path.GetTempPath(), "KamatekPOS_DMS");
                Directory.CreateDirectory(dir);
                var safeNo = string.IsNullOrWhiteSpace(salesOrder.OrderNumber) ? $"SO_{salesOrder.Id}" : salesOrder.OrderNumber.Replace("/", "-");
                var fileName = $"POS_Fis_{safeNo}.pdf";
                tempFile = Path.Combine(dir, $"{Guid.NewGuid():N}_{fileName}");

                _invoicePdfService.GenerateThermalPosReceipt(salesOrder, tempFile, cashReceived, changeDue);
                var bytes = await File.ReadAllBytesAsync(tempFile);

                var currentUser = _authService?.CurrentUser?.Username ?? "Kasiyer";
                await _customerDocumentService.UploadBytesAsync(new CustomerDocumentUploadRequest
                {
                    CustomerId = salesOrder.CustomerId.Value,
                    Category = CustomerDocumentCategory.InvoiceReceipt,
                    Title = $"POS Satış Fişi — {salesOrder.OrderNumber}",
                    SourceModule = "DirectSales",
                    SourceEntityType = "SalesOrder",
                    SourceEntityId = salesOrder.Id,
                    CapturedByOverride = currentUser
                }, bytes, fileName);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "POS satış fişi DMS arşivleme başarısız (SalesOrderId={SalesOrderId})", salesOrder.Id);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempFile) && File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); }
                    catch (IOException ioEx) { System.Diagnostics.Debug.WriteLine($"[DirectSales.TempDelete] {ioEx.Message}"); }
                }
            }
        }

        private async Task ArchiveReturnReceiptToDmsAsync(int salesReturnId)
        {
            if (_customerDocumentService is null || _invoicePdfService is null) return;

            string? tempFile = null;
            try
            {
                var salesReturn = await _directSalesService.GetSalesReturnForReceiptAsync(salesReturnId);
                if (salesReturn?.SalesOrder?.CustomerId is not > 0) return;

                var dir = Path.Combine(Path.GetTempPath(), "KamatekPOS_DMS");
                Directory.CreateDirectory(dir);
                var safeNo = string.IsNullOrWhiteSpace(salesReturn.ReturnNumber) ? $"SRET_{salesReturn.Id}" : salesReturn.ReturnNumber.Replace("/", "-");
                var fileName = $"POS_Iade_{safeNo}.pdf";
                tempFile = Path.Combine(dir, $"{Guid.NewGuid():N}_{fileName}");

                _invoicePdfService.GeneratePosReturnReceipt(salesReturn, salesReturn.SalesOrder, tempFile);
                var bytes = await File.ReadAllBytesAsync(tempFile);

                var currentUser = _authService?.CurrentUser?.Username ?? "Kasiyer";
                await _customerDocumentService.UploadBytesAsync(new CustomerDocumentUploadRequest
                {
                    CustomerId = salesReturn.SalesOrder.CustomerId.Value,
                    Category = CustomerDocumentCategory.InvoiceReceipt,
                    Title = $"POS Satış İade Makbuzu — {salesReturn.ReturnNumber}",
                    SourceModule = "DirectSales",
                    SourceEntityType = "SalesReturn",
                    SourceEntityId = salesReturn.Id,
                    CapturedByOverride = currentUser
                }, bytes, fileName);
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "POS iade makbuzu DMS arşivleme başarısız (SalesReturnId={SalesReturnId})", salesReturnId);
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempFile) && File.Exists(tempFile))
                {
                    try { File.Delete(tempFile); }
                    catch (IOException ioEx) { System.Diagnostics.Debug.WriteLine($"[DirectSales.TempDelete] {ioEx.Message}"); }
                }
            }
        }

        private static void OpenPdfFile(string filePath)
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }

        private string GetPaymentMethodName(PaymentMethod method) => method switch
        {
            PaymentMethod.Cash => "Nakit",
            PaymentMethod.CreditCard => "Kredi Kartı",
            PaymentMethod.BankTransfer => "Banka Transferi",
            PaymentMethod.MobilePayment => "Mobil Ödeme",
            PaymentMethod.OnAccount => "Cari / Veresiye",
            _ => method.ToString()
        };

        #endregion

        #region Totals & Command State

        private void UpdateAllTotals()
        {
            OnPropertyChanged(nameof(SubTotal));
            OnPropertyChanged(nameof(DiscountTotal));
            OnPropertyChanged(nameof(TaxTotal));
            OnPropertyChanged(nameof(GrandTotal));
            OnPropertyChanged(nameof(EstimatedCostTotal));
            OnPropertyChanged(nameof(EstimatedProfitTotal));
            OnPropertyChanged(nameof(CartItemCount));
            OnPropertyChanged(nameof(HasCartItems));
            OnPropertyChanged(nameof(PaidAmount));
            OnPropertyChanged(nameof(RemainingAmount));
            OnPropertyChanged(nameof(CanCompleteSale));
            OnPropertyChanged(nameof(ChangeAmount));
            OnPropertyChanged(nameof(HasChangeDue));
            OnPropertyChanged(nameof(HasBelowCostOverride));
            PushCartToCustomerDisplay();
        }

        private void NotifyCommandStates()
        {
            AddToCartCommand.NotifyCanExecuteChanged();
            BarcodeScanCommand.NotifyCanExecuteChanged();
            IncreaseQuantityCommand.NotifyCanExecuteChanged();
            DecreaseQuantityCommand.NotifyCanExecuteChanged();
            RemoveFromCartCommand.NotifyCanExecuteChanged();
            ClearCartCommand.NotifyCanExecuteChanged();
            ParkCurrentCartCommand.NotifyCanExecuteChanged();
            RestoreParkedCartCommand.NotifyCanExecuteChanged();
            DeleteParkedCartCommand.NotifyCanExecuteChanged();
            OpenParkedCartsDrawerCommand.NotifyCanExecuteChanged();
            AddPaymentCommand.NotifyCanExecuteChanged();
            RemovePaymentCommand.NotifyCanExecuteChanged();
            PayFullCashCommand.NotifyCanExecuteChanged();
            PayFullCardCommand.NotifyCanExecuteChanged();
            PayFullOnAccountCommand.NotifyCanExecuteChanged();
            PayFullCommand.NotifyCanExecuteChanged();
            CompleteSaleCommand.NotifyCanExecuteChanged();
            PrintLastReceiptCommand.NotifyCanExecuteChanged();
            PrintLastThermalReceiptCommand.NotifyCanExecuteChanged();
            PrintLastA4ReceiptCommand.NotifyCanExecuteChanged();
            PrintReturnReceiptCommand.NotifyCanExecuteChanged();
            QuickAddCustomerCommand.NotifyCanExecuteChanged();
            SaveQuickCustomerCommand.NotifyCanExecuteChanged();
            OpenReturnsCommand.NotifyCanExecuteChanged();
            SearchSalesHistoryCommand.NotifyCanExecuteChanged();
            SelectAllReturnQuantitiesCommand.NotifyCanExecuteChanged();
            ConfirmReturnCommand.NotifyCanExecuteChanged();
        }

        public decimal CartTotal => GrandTotal;
        public decimal CartGrandTotal => GrandTotal;

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

                _customerSearchCts?.Cancel();
                _customerSearchCts?.Dispose();
                _customerSearchCts = null;

                _productSearchCts?.Cancel();
                _productSearchCts?.Dispose();
                _productSearchCts = null;

                _customerRiskCts?.Cancel();
                _customerRiskCts?.Dispose();
                _customerRiskCts = null;

                _dailySummaryCts?.Cancel();
                _dailySummaryCts?.Dispose();
                _dailySummaryCts = null;

                CartItems.CollectionChanged -= OnCartItemsCollectionChanged;
                ParkedCarts.CollectionChanged -= OnParkedCartsCollectionChanged;

                foreach (var item in CartItems)
                    item.PropertyChanged -= OnCartItemPropertyChanged;

                ClearReturnableLines();
            }
            catch (ObjectDisposedException)
            {
                // Çift Dispose güvenli.
            }
        }

        #endregion
    }

    #region POS Models

    public sealed record PosRefundMethodOption(PaymentMethod Method, string DisplayName);

    public sealed class PosReturnableLineItem : INotifyPropertyChanged
    {
        private int _returnQuantity;

        public PosReturnableLineItem(ReturnableSaleLineDto dto)
        {
            SalesOrderItemId = dto.SalesOrderItemId;
            ProductId = dto.ProductId;
            ProductName = dto.ProductName;
            SoldQuantity = dto.SoldQuantity;
            ReturnedQuantity = dto.ReturnedQuantity;
            RemainingQuantity = dto.RemainingQuantity;
            RemainingAmount = dto.RemainingAmount;
        }

        public int SalesOrderItemId { get; }
        public int ProductId { get; }
        public string ProductName { get; }
        public int SoldQuantity { get; }
        public int ReturnedQuantity { get; }
        public int RemainingQuantity { get; }
        public decimal RemainingAmount { get; }

        public int ReturnQuantity
        {
            get => _returnQuantity;
            set
            {
                var clamped = Math.Clamp(value, 0, RemainingQuantity);
                if (_returnQuantity != clamped)
                {
                    _returnQuantity = clamped;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReturnQuantity)));
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReturnLineTotal)));
                }
            }
        }

        public decimal ReturnLineTotal
        {
            get
            {
                if (ReturnQuantity <= 0 || RemainingQuantity <= 0) return 0m;
                if (ReturnQuantity == RemainingQuantity) return FinancialCalculator.RoundMoney(RemainingAmount);
                return FinancialCalculator.RoundMoney(RemainingAmount * ReturnQuantity / RemainingQuantity);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    public class PosParkedCart
    {
        public string Id { get; set; } = Guid.NewGuid().ToString();
        public string Label { get; set; } = string.Empty;
        public DateTime ParkedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime ParkedAt => ParkedAtUtc.ToLocalTime();
        public PosCustomerDto? Customer { get; set; }
        public decimal GlobalDiscountPercent { get; set; }
        public List<PosCartItem> CartItems { get; set; } = new();
        public decimal GrandTotal => FinancialCalculator.RoundMoney(CartItems.Sum(i => i.LineTotal));
        public int ItemCount => CartItems.Sum(i => i.Quantity);
    }

    public class PosProductItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public string ModelName { get; set; } = string.Empty;
        public string SKU { get; set; } = string.Empty;
        public string Barcode { get; set; } = string.Empty;
        public string CategoryName { get; set; } = string.Empty;
        public decimal SalePrice { get; set; }
        public decimal PurchasePrice { get; set; }
        public int VatRate { get; set; }

        private int _physicalStock;
        public int PhysicalStock
        {
            get => _physicalStock;
            set => SetProperty(ref _physicalStock, value);
        }

        private int _reservedOrCustodyStock;
        public int ReservedOrCustodyStock
        {
            get => _reservedOrCustodyStock;
            set => SetProperty(ref _reservedOrCustodyStock, value);
        }

        private int _availableStock;
        public int AvailableStock
        {
            get => _availableStock;
            set
            {
                if (SetProperty(ref _availableStock, value))
                {
                    OnPropertyChanged(nameof(StockQuantity));
                    OnPropertyChanged(nameof(IsOutOfStock));
                    OnPropertyChanged(nameof(CanAddToCart));
                }
            }
        }

        public int StockQuantity
        {
            get => AvailableStock;
            set => AvailableStock = value;
        }

        public bool IsOutOfStock => AvailableStock <= 0;
        public bool CanAddToCart => AvailableStock > 0;

        public string Unit { get; set; } = "Adet";
        public string? ImagePath { get; set; }
    }

    public class PosCartItem : INotifyPropertyChanged
    {
        private int _quantity;
        private decimal _unitPrice;
        private decimal _discountPercent;
        private decimal _discountFlatAmount;
        private DiscountType _discountType = DiscountType.Percentage;
        private int _taxRate;
        private bool _isBelowCostOverride;

        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int MaxQuantity { get; set; }
        public decimal ListSalePrice { get; set; }
        public decimal PurchasePrice { get; set; }

        public decimal LastValidUnitPrice { get; private set; }
        public decimal LastValidDiscountPercent { get; private set; }
        public decimal LastValidDiscountFlatAmount { get; private set; }

        public bool IsBelowCostOverride
        {
            get => _isBelowCostOverride;
            set { if (_isBelowCostOverride != value) { _isBelowCostOverride = value; Notify(); } }
        }

        public void CommitValidPricing()
        {
            LastValidUnitPrice = _unitPrice;
            LastValidDiscountPercent = _discountPercent;
            LastValidDiscountFlatAmount = _discountFlatAmount;
        }

        public int Quantity
        {
            get => _quantity;
            set { if (_quantity != value) { _quantity = value; Notify(); NotifyTotals(); } }
        }

        public decimal UnitPrice
        {
            get => _unitPrice;
            set
            {
                var sanitized = Math.Max(0m, value);
                if (_unitPrice != sanitized) { _unitPrice = sanitized; Notify(); NotifyTotals(); }
            }
        }

        public DiscountType DiscountType
        {
            get => _discountType;
            set { if (_discountType != value) { _discountType = value; Notify(); NotifyTotals(); } }
        }

        public decimal DiscountPercent
        {
            get => _discountPercent;
            set
            {
                var sanitized = Math.Clamp(value, 0m, 100m);
                if (_discountPercent != sanitized) { _discountPercent = sanitized; Notify(); NotifyTotals(); }
            }
        }

        public decimal DiscountFlatAmount
        {
            get => _discountFlatAmount;
            set
            {
                var sanitized = Math.Max(0m, value);
                if (_discountFlatAmount != sanitized) { _discountFlatAmount = sanitized; Notify(); NotifyTotals(); }
            }
        }

        public int TaxRate
        {
            get => _taxRate;
            set { if (_taxRate != value) { _taxRate = value; Notify(); NotifyTotals(); } }
        }

        public decimal SubTotal => FinancialCalculator.RoundMoney(Quantity * UnitPrice);

        public decimal DiscountAmount => FinancialCalculator.RoundMoney(DiscountType == DiscountType.Percentage
            ? SubTotal * DiscountPercent / 100m
            : DiscountFlatAmount);

        public decimal AfterDiscount => FinancialCalculator.RoundMoney(Math.Max(0m, SubTotal - DiscountAmount));

        public decimal EffectiveNetUnitPrice => Quantity > 0
            ? FinancialCalculator.RoundMoney(AfterDiscount / Quantity)
            : UnitPrice;

        public decimal EffectiveDiscountPercent => SubTotal > 0m
            ? FinancialCalculator.RoundMoney(DiscountAmount * 100m / SubTotal)
            : DiscountPercent;

        public decimal TaxAmount => FinancialCalculator.RoundMoney(AfterDiscount * TaxRate / 100m);

        public decimal LineTotal => FinancialCalculator.RoundMoney(AfterDiscount + TaxAmount);

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Notify([CallerMemberName] string? prop = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));

        private void NotifyTotals()
        {
            Notify(nameof(SubTotal));
            Notify(nameof(DiscountAmount));
            Notify(nameof(AfterDiscount));
            Notify(nameof(TaxAmount));
            Notify(nameof(LineTotal));
        }
    }

    public class PosPaymentEntry
    {
        public PaymentMethod PaymentMethod { get; set; }
        public decimal Amount { get; set; }
        public string Reference { get; set; } = string.Empty;

        public string DisplayName => PaymentMethod switch
        {
            PaymentMethod.Cash => "Nakit",
            PaymentMethod.CreditCard => "Kredi Kartı",
            PaymentMethod.BankTransfer => "Banka Transferi",
            PaymentMethod.MobilePayment => "Mobil Ödeme",
            PaymentMethod.OnAccount => "Cari / Veresiye",
            _ => PaymentMethod.ToString()
        };
    }

    public class ProductDisplayItem : PosProductItem { }
    public class CartItem : PosCartItem { }

    #endregion
}
