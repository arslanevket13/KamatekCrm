using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Finance;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Finans & Hazine 360 ViewModel (PAKET_F1)
    /// 500k sunucu taraflı SQL agregasyonu, çoklu kasa/banka/POS hesabı,
    /// atomik hesaplar arası virman, append-only storno, RBAC ve canlı event senkronu.
    /// </summary>
    // @anchor: finance-vm-500k-treasury
    public partial class FinanceViewModel : ViewModelBase, IDisposable
    {
        private const int DefaultPageSize = 50;

        private readonly IFinanceReadService _financeReadService;
        private readonly IFinanceCommandService _financeCommandService;
        private readonly IAuthService _authService;
        private readonly IToastService _toastService;
        private readonly IDialogService? _dialogService;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private readonly IFinancePdfService? _financePdfService;

        private string? _lastExportedFilePath;
        private string _lastExportedLabel = string.Empty;

        private CancellationTokenSource? _refreshCts;
        private CancellationTokenSource? _searchCts;
        private CancellationTokenSource? _eventDebounceCts;
        private bool _disposed;
        private bool _isBusy;

        // Date range & filters
        private DateTime _startDate = new DateTime(DateTime.UtcNow.ToLocalTime().Year, DateTime.UtcNow.ToLocalTime().Month, 1);
        private DateTime _endDate = DateTime.UtcNow.ToLocalTime().Date;
        private FinancialAccountSummaryDto? _selectedAccountFilter;
        private string _searchText = string.Empty;
        private string _selectedCategoryFilter = "Tümü";
        private bool _includeReversed = true;
        private int _currentPage = 1;
        private int _totalPages = 1;
        private int _totalCount;

        // KPIs
        private decimal _totalLiquidity;
        private decimal _openingBalance;
        private decimal _cashIncomeTotal;
        private decimal _cardIncomeTotal;
        private decimal _bankTransferIncomeTotal;
        private decimal _totalOperatingIncome;
        private decimal _totalOperatingExpense;
        private decimal _netPeriodCashFlow;
        private decimal _closingBalance;

        // Inline drawers state
        private bool _isEntryDrawerOpen;
        private bool _isTransferDrawerOpen;
        private bool _isStornoDrawerOpen;
        private bool _isAccountDrawerOpen;
        private bool _isDayClosingDrawerOpen;
        private bool _isRecurringDrawerOpen;

        // 4 Tabs state (0=Ledger, 1=Aging/Cashflow, 2=P&L, 3=Closings)
        private int _selectedTabIndex;

        // Drawer 5: Day Closing (Z-Report)
        private DateTime _closingDate = DateTime.UtcNow.ToLocalTime().Date;
        private FinancialAccountSummaryDto? _closingAccount;
        private CashDayClosingPreviewDto? _closingPreview;
        private decimal _countedCashInput;
        private string _closingNotes = string.Empty;

        // Drawer 6: Recurring Expenses
        private string _newRecurringTitle = string.Empty;
        private string _newRecurringCategory = "Kira";
        private decimal _newRecurringAmount;
        private int _newRecurringDayOfMonth = 1;
        private FinancialAccountSummaryDto? _newRecurringAccount;

        // Tab 1 (Aging & 30d CashFlow) + Tab 2 (COGS P&L)
        private UnifiedAgingAndCashFlowDto? _agingData;
        private ProfitLossSummaryDto? _profitLossData;

        // Drawer 1: Manual Income / Expense
        private bool _entryIsIncome;
        private FinancialAccountSummaryDto? _entryAccount;
        private PaymentMethod _entryPaymentMethod = PaymentMethod.Cash;
        private string _entryCategory = "Genel";
        private decimal _entryAmount;
        private string _entryDescription = string.Empty;
        private string _entryReference = string.Empty;

        // Drawer 2: Virman (Account Transfer)
        private FinancialAccountSummaryDto? _transferSourceAccount;
        private FinancialAccountSummaryDto? _transferTargetAccount;
        private decimal _transferAmount;
        private string _transferDescription = string.Empty;

        // Drawer 3: Storno (Append-Only Reversal)
        private CashTransactionItemDto? _stornoTargetTransaction;
        private string _stornoReason = string.Empty;

        // Drawer 4: New Account
        private string _newAccountName = string.Empty;
        private string _newAccountType = "Bank";
        private string _newAccountCurrency = "TRY";
        private decimal _newAccountOpeningBalance;
        private bool _newAccountIsDefault;

        public ObservableCollection<FinancialAccountSummaryDto> Accounts { get; } = new();
        public ObservableCollection<CashTransactionItemDto> Transactions { get; } = new();
        public ObservableCollection<FinanceCategoryBreakdownDto> TopExpenseCategories { get; } = new();
        public ObservableCollection<CashDayClosingDto> RecentDayClosings { get; } = new();
        public ObservableCollection<RecurringExpenseDto> RecurringExpenses { get; } = new();
        public ObservableCollection<AgingPartySummaryDto> TopDebtorCustomers { get; } = new();
        public ObservableCollection<AgingPartySummaryDto> TopCreditorSuppliers { get; } = new();
        public ObservableCollection<WeeklyCashFlowBucketDto> WeeklyForecast { get; } = new();
        public ObservableCollection<FinanceCategoryBreakdownDto> ProfitLossExpenseCategories { get; } = new();

        public IReadOnlyList<string> ExpenseCategories { get; } = new[]
        {
            "Genel",
            "Kira",
            "Elektrik / Fatura",
            "Yakıt / Araç",
            "Personel",
            "Kargo / Nakliye",
            "Vergi / Resmi",
            "Bakım / Onarım",
            "Malzeme / Sarf",
            "Diğer"
        };

        public IReadOnlyList<string> FilterCategories { get; } = new[]
        {
            "Tümü",
            "Genel",
            "Kira",
            "Elektrik / Fatura",
            "Yakıt / Araç",
            "Personel",
            "Kargo / Nakliye",
            "Vergi / Resmi",
            "Bakım / Onarım",
            "Malzeme / Sarf",
            "Perakende Satış",
            "Virman",
            "Storno",
            "Diğer"
        };

        public IReadOnlyList<FinancePaymentMethodOption> EntryPaymentMethodOptions { get; } = new[]
        {
            new FinancePaymentMethodOption(PaymentMethod.Cash, "Nakit"),
            new FinancePaymentMethodOption(PaymentMethod.CreditCard, "Kredi Kartı / POS"),
            new FinancePaymentMethodOption(PaymentMethod.BankTransfer, "Banka Havalesi / EFT")
        };

        public IReadOnlyList<FinanceAccountTypeOption> AccountTypeOptions { get; } = new[]
        {
            new FinanceAccountTypeOption("Cash", "Nakit Kasa"),
            new FinanceAccountTypeOption("Bank", "Banka Hesabı"),
            new FinanceAccountTypeOption("Pos", "POS Hesabı")
        };

        public IReadOnlyList<string> CurrencyOptions { get; } = new[] { "TRY", "USD", "EUR" };

        #region Properties

        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsNotBusy));
                    NotifyAllCommands();
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        // RBAC
        public bool CanViewFinance =>
            _authorizationService?.IsAuthorized(ApplicationPermission.ViewFinance) ?? _authService.CanViewFinance;

        public bool CanViewCost =>
            _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        public bool CanManageAccounts =>
            _authorizationService?.IsAuthorized(ApplicationPermission.AccessSettings) == true || _authService.IsAdmin;

        public DateTime StartDate
        {
            get => _startDate;
            set
            {
                if (SetProperty(ref _startDate, value.Date))
                {
                    CurrentPage = 1;
                    RefreshAsync().SafeFireAndForget("FinanceViewModel.RefreshAsync");
                }
            }
        }

        public DateTime EndDate
        {
            get => _endDate;
            set
            {
                if (SetProperty(ref _endDate, value.Date))
                {
                    CurrentPage = 1;
                    RefreshAsync().SafeFireAndForget("FinanceViewModel.RefreshAsync");
                }
            }
        }

        public FinancialAccountSummaryDto? SelectedAccountFilter
        {
            get => _selectedAccountFilter;
            set
            {
                if (SetProperty(ref _selectedAccountFilter, value))
                {
                    OnPropertyChanged(nameof(HasAccountFilter));
                    OnPropertyChanged(nameof(ActiveAccountFilterLabel));
                    CurrentPage = 1;
                    RefreshAsync().SafeFireAndForget("FinanceViewModel.RefreshAsync");
                }
            }
        }

        public bool HasAccountFilter => SelectedAccountFilter != null;

        public string ActiveAccountFilterLabel =>
            SelectedAccountFilter != null ? $"Hesap: {SelectedAccountFilter.Name}" : "Tüm Hesaplar";

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    CurrentPage = 1;
                    TriggerDebouncedSearchAsync().SafeFireAndForget("FinanceViewModel.TriggerDebouncedSearchAsync");
                }
            }
        }

        public string SelectedCategoryFilter
        {
            get => _selectedCategoryFilter;
            set
            {
                if (SetProperty(ref _selectedCategoryFilter, value))
                {
                    CurrentPage = 1;
                    LoadTransactionsPageAsync().SafeFireAndForget("FinanceViewModel.LoadTransactionsPageAsync");
                }
            }
        }

        public bool IncludeReversed
        {
            get => _includeReversed;
            set
            {
                if (SetProperty(ref _includeReversed, value))
                {
                    CurrentPage = 1;
                    LoadTransactionsPageAsync().SafeFireAndForget("FinanceViewModel.LoadTransactionsPageAsync");
                }
            }
        }

        public int CurrentPage
        {
            get => _currentPage;
            private set
            {
                if (SetProperty(ref _currentPage, Math.Max(1, value)))
                {
                    OnPropertyChanged(nameof(CanGoPreviousPage));
                    OnPropertyChanged(nameof(CanGoNextPage));
                    OnPropertyChanged(nameof(PaginationSummary));
                    PreviousPageCommand.NotifyCanExecuteChanged();
                    NextPageCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public int TotalPages
        {
            get => _totalPages;
            private set
            {
                if (SetProperty(ref _totalPages, Math.Max(1, value)))
                {
                    OnPropertyChanged(nameof(CanGoNextPage));
                    OnPropertyChanged(nameof(PaginationSummary));
                    NextPageCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public int TotalCount
        {
            get => _totalCount;
            private set
            {
                if (SetProperty(ref _totalCount, Math.Max(0, value)))
                {
                    OnPropertyChanged(nameof(IsTransactionsEmpty));
                    OnPropertyChanged(nameof(PaginationSummary));
                }
            }
        }

        public bool IsTransactionsEmpty => !IsBusy && TotalCount == 0;
        public bool CanGoPreviousPage => IsNotBusy && CurrentPage > 1;
        public bool CanGoNextPage => IsNotBusy && CurrentPage < TotalPages;
        public string PaginationSummary => $"Sayfa {CurrentPage} / {TotalPages} ({TotalCount:N0} kayıt)";

        // KPIs
        public decimal TotalLiquidity { get => _totalLiquidity; private set => SetProperty(ref _totalLiquidity, value); }
        public decimal OpeningBalance { get => _openingBalance; private set => SetProperty(ref _openingBalance, value); }
        public decimal CashIncomeTotal { get => _cashIncomeTotal; private set => SetProperty(ref _cashIncomeTotal, value); }
        public decimal CardIncomeTotal { get => _cardIncomeTotal; private set => SetProperty(ref _cardIncomeTotal, value); }
        public decimal BankTransferIncomeTotal { get => _bankTransferIncomeTotal; private set => SetProperty(ref _bankTransferIncomeTotal, value); }
        public decimal TotalOperatingIncome { get => _totalOperatingIncome; private set => SetProperty(ref _totalOperatingIncome, value); }
        public decimal TotalOperatingExpense { get => _totalOperatingExpense; private set => SetProperty(ref _totalOperatingExpense, value); }
        public decimal NetPeriodCashFlow { get => _netPeriodCashFlow; private set => SetProperty(ref _netPeriodCashFlow, value); }
        public decimal ClosingBalance { get => _closingBalance; private set => SetProperty(ref _closingBalance, value); }

        // Inline Drawers
        public bool IsEntryDrawerOpen
        {
            get => _isEntryDrawerOpen;
            set { if (SetProperty(ref _isEntryDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool IsTransferDrawerOpen
        {
            get => _isTransferDrawerOpen;
            set { if (SetProperty(ref _isTransferDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool IsStornoDrawerOpen
        {
            get => _isStornoDrawerOpen;
            set { if (SetProperty(ref _isStornoDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool IsAccountDrawerOpen
        {
            get => _isAccountDrawerOpen;
            set { if (SetProperty(ref _isAccountDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool IsDayClosingDrawerOpen
        {
            get => _isDayClosingDrawerOpen;
            set { if (SetProperty(ref _isDayClosingDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool IsRecurringDrawerOpen
        {
            get => _isRecurringDrawerOpen;
            set { if (SetProperty(ref _isRecurringDrawerOpen, value)) OnPropertyChanged(nameof(HasAnyDrawerOpen)); }
        }

        public bool HasAnyDrawerOpen =>
            IsEntryDrawerOpen || IsTransferDrawerOpen || IsStornoDrawerOpen ||
            IsAccountDrawerOpen || IsDayClosingDrawerOpen || IsRecurringDrawerOpen;

        // Inline Export Banner (0 ShowDialog)
        public string? LastExportedFilePath
        {
            get => _lastExportedFilePath;
            private set
            {
                if (SetProperty(ref _lastExportedFilePath, value))
                    OnPropertyChanged(nameof(HasLastExportedFile));
            }
        }

        public string LastExportedLabel
        {
            get => _lastExportedLabel;
            private set => SetProperty(ref _lastExportedLabel, value);
        }

        public bool HasLastExportedFile => !string.IsNullOrWhiteSpace(LastExportedFilePath);

        // 4 Tabs Properties
        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set
            {
                if (SetProperty(ref _selectedTabIndex, value))
                {
                    OnPropertyChanged(nameof(IsLedgerTabActive));
                    OnPropertyChanged(nameof(IsAgingTabActive));
                    OnPropertyChanged(nameof(IsProfitLossTabActive));
                    OnPropertyChanged(nameof(IsClosingsTabActive));
                    LoadActiveTabDataAsync().SafeFireAndForget("FinanceViewModel.LoadActiveTabDataAsync");
                }
            }
        }

        public bool IsLedgerTabActive => SelectedTabIndex == 0;
        public bool IsAgingTabActive => SelectedTabIndex == 1;
        public bool IsProfitLossTabActive => SelectedTabIndex == 2;
        public bool IsClosingsTabActive => SelectedTabIndex == 3;

        // Tab 1 & Tab 2 Data Properties
        public UnifiedAgingAndCashFlowDto? AgingData
        {
            get => _agingData;
            private set
            {
                if (SetProperty(ref _agingData, value))
                    OnPropertyChanged(nameof(IsProjectedCashNegative));
            }
        }

        public bool IsProjectedCashNegative => (AgingData?.ProjectedNetCash30d ?? 0m) < 0m;

        public ProfitLossSummaryDto? ProfitLossData
        {
            get => _profitLossData;
            private set => SetProperty(ref _profitLossData, value);
        }

        // Drawer 5: Day Closing Properties
        public DateTime ClosingDate
        {
            get => _closingDate;
            set
            {
                if (SetProperty(ref _closingDate, value.Date) && IsDayClosingDrawerOpen)
                    LoadDayClosingPreviewAsync().SafeFireAndForget("FinanceViewModel.LoadDayClosingPreviewAsync");
            }
        }

        public FinancialAccountSummaryDto? ClosingAccount
        {
            get => _closingAccount;
            set
            {
                if (SetProperty(ref _closingAccount, value) && IsDayClosingDrawerOpen)
                    LoadDayClosingPreviewAsync().SafeFireAndForget("FinanceViewModel.LoadDayClosingPreviewAsync");
            }
        }

        public CashDayClosingPreviewDto? ClosingPreview
        {
            get => _closingPreview;
            private set
            {
                if (SetProperty(ref _closingPreview, value))
                {
                    OnPropertyChanged(nameof(ClosingVariance));
                    OnPropertyChanged(nameof(ClosingVarianceLabel));
                    OnPropertyChanged(nameof(IsClosingVarianceZero));
                    OnPropertyChanged(nameof(IsClosingVarianceShort));
                    OnPropertyChanged(nameof(CanSubmitDayClosing));
                    ConfirmCloseCashDayCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public decimal CountedCashInput
        {
            get => _countedCashInput;
            set
            {
                if (SetProperty(ref _countedCashInput, Math.Max(0m, value)))
                {
                    OnPropertyChanged(nameof(ClosingVariance));
                    OnPropertyChanged(nameof(ClosingVarianceLabel));
                    OnPropertyChanged(nameof(IsClosingVarianceZero));
                    OnPropertyChanged(nameof(IsClosingVarianceShort));
                }
            }
        }

        public string ClosingNotes
        {
            get => _closingNotes;
            set => SetProperty(ref _closingNotes, value);
        }

        public decimal ClosingVariance =>
            KamatekCrm.Shared.Services.FinancialCalculator.RoundMoney(CountedCashInput - (ClosingPreview?.ExpectedCash ?? 0m));

        public bool IsClosingVarianceZero => ClosingVariance == 0m;
        public bool IsClosingVarianceShort => ClosingVariance < 0m;

        public string ClosingVarianceLabel => ClosingVariance switch
        {
            0m => "Tam Mutabık (0,00 ₺)",
            > 0m => $"Kasa Fazlası (+{ClosingVariance:N2} ₺)",
            < 0m => $"Kasa Açığı ({ClosingVariance:N2} ₺)"
        };

        public bool CanSubmitDayClosing => IsNotBusy && CanViewFinance && ClosingPreview is { IsAlreadyClosed: false };

        // Drawer 6: Recurring Expense Properties
        public string NewRecurringTitle { get => _newRecurringTitle; set => SetProperty(ref _newRecurringTitle, value); }
        public string NewRecurringCategory { get => _newRecurringCategory; set => SetProperty(ref _newRecurringCategory, value); }
        public decimal NewRecurringAmount { get => _newRecurringAmount; set => SetProperty(ref _newRecurringAmount, Math.Max(0m, value)); }
        public int NewRecurringDayOfMonth { get => _newRecurringDayOfMonth; set => SetProperty(ref _newRecurringDayOfMonth, Math.Clamp(value, 1, 28)); }
        public FinancialAccountSummaryDto? NewRecurringAccount { get => _newRecurringAccount; set => SetProperty(ref _newRecurringAccount, value); }

        // Drawer 1 properties
        public bool EntryIsIncome
        {
            get => _entryIsIncome;
            set
            {
                if (SetProperty(ref _entryIsIncome, value))
                    OnPropertyChanged(nameof(EntryDrawerTitle));
            }
        }

        public string EntryDrawerTitle => EntryIsIncome ? "Manuel Gelir Kaydı" : "Manuel Gider Kaydı";

        public FinancialAccountSummaryDto? EntryAccount
        {
            get => _entryAccount;
            set => SetProperty(ref _entryAccount, value);
        }

        public PaymentMethod EntryPaymentMethod
        {
            get => _entryPaymentMethod;
            set => SetProperty(ref _entryPaymentMethod, value);
        }

        public string EntryCategory
        {
            get => _entryCategory;
            set => SetProperty(ref _entryCategory, value);
        }

        public decimal EntryAmount
        {
            get => _entryAmount;
            set => SetProperty(ref _entryAmount, value);
        }

        public string EntryDescription
        {
            get => _entryDescription;
            set => SetProperty(ref _entryDescription, value);
        }

        public string EntryReference
        {
            get => _entryReference;
            set => SetProperty(ref _entryReference, value);
        }

        // Drawer 2 properties
        public FinancialAccountSummaryDto? TransferSourceAccount
        {
            get => _transferSourceAccount;
            set => SetProperty(ref _transferSourceAccount, value);
        }

        public FinancialAccountSummaryDto? TransferTargetAccount
        {
            get => _transferTargetAccount;
            set => SetProperty(ref _transferTargetAccount, value);
        }

        public decimal TransferAmount
        {
            get => _transferAmount;
            set => SetProperty(ref _transferAmount, value);
        }

        public string TransferDescription
        {
            get => _transferDescription;
            set => SetProperty(ref _transferDescription, value);
        }

        // Drawer 3 properties
        public CashTransactionItemDto? StornoTargetTransaction
        {
            get => _stornoTargetTransaction;
            private set => SetProperty(ref _stornoTargetTransaction, value);
        }

        public string StornoReason
        {
            get => _stornoReason;
            set => SetProperty(ref _stornoReason, value);
        }

        // Drawer 4 properties
        public string NewAccountName
        {
            get => _newAccountName;
            set => SetProperty(ref _newAccountName, value);
        }

        public string NewAccountType
        {
            get => _newAccountType;
            set => SetProperty(ref _newAccountType, value);
        }

        public string NewAccountCurrency
        {
            get => _newAccountCurrency;
            set => SetProperty(ref _newAccountCurrency, value);
        }

        public decimal NewAccountOpeningBalance
        {
            get => _newAccountOpeningBalance;
            set => SetProperty(ref _newAccountOpeningBalance, value);
        }

        public bool NewAccountIsDefault
        {
            get => _newAccountIsDefault;
            set => SetProperty(ref _newAccountIsDefault, value);
        }

        #endregion

        public FinanceViewModel(
            IFinanceReadService financeReadService,
            IFinanceCommandService financeCommandService,
            IAuthService authService,
            IToastService toastService,
            IDialogService? dialogService = null,
            IApplicationAuthorizationService? authorizationService = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            IFinancePdfService? financePdfService = null)
        {
            _financeReadService = financeReadService ?? throw new ArgumentNullException(nameof(financeReadService));
            _financeCommandService = financeCommandService ?? throw new ArgumentNullException(nameof(financeCommandService));
            _authService = authService;
            _toastService = toastService;
            _dialogService = dialogService;
            _authorizationService = authorizationService;
            _tabLauncher = tabLauncher;
            _financePdfService = financePdfService;

            InitializeSmartStudio();

            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

            if (CanViewFinance)
            {
                RefreshAsync().SafeFireAndForget("FinanceViewModel.InitialRefreshAsync");
            }
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_disposed || !CanViewFinance) return;
            if (evt.Scope is not ("Finance" or "Sales" or "CustomerLedger" or "Purchasing")) return;

            _eventDebounceCts?.Cancel();
            _eventDebounceCts?.Dispose();
            _eventDebounceCts = new CancellationTokenSource();
            var ct = _eventDebounceCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200, ct);
                    if (_disposed || ct.IsCancellationRequested) return;
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher != null && !dispatcher.CheckAccess())
                        await dispatcher.InvokeAsync(() => RefreshAsync().SafeFireAndForget("FinanceViewModel.EventRefresh"));
                    else
                        await RefreshAsync();
                }
                catch (OperationCanceledException)
                {
                    // Beklenen canlı yenileme debounce iptali.
                }
            }, ct);
        }

        #region Load & Pagination Commands

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task RefreshAsync()
        {
            if (_disposed || !CanViewFinance) return;

            _refreshCts?.Cancel();
            _refreshCts?.Dispose();
            _refreshCts = new CancellationTokenSource();
            var ct = _refreshCts.Token;

            IsBusy = true;
            try
            {
                var selectedAccountId = SelectedAccountFilter?.Id;
                var wsResult = await _financeReadService.GetFinanceWorkspaceAsync(
                    StartDate,
                    EndDate,
                    selectedAccountId,
                    CanViewCost,
                    ct);

                if (_disposed || ct.IsCancellationRequested) return;

                if (wsResult.IsFailure || wsResult.Value is not { } ws)
                {
                    _toastService?.ShowError(wsResult.Error ?? "Finans özeti yüklenemedi.");
                    return;
                }

                Accounts.Clear();
                foreach (var acc in ws.Accounts)
                    Accounts.Add(acc);

                if (selectedAccountId.HasValue)
                {
                    _selectedAccountFilter = Accounts.FirstOrDefault(a => a.Id == selectedAccountId.Value);
                    OnPropertyChanged(nameof(SelectedAccountFilter));
                    OnPropertyChanged(nameof(HasAccountFilter));
                    OnPropertyChanged(nameof(ActiveAccountFilterLabel));
                }

                TotalLiquidity = ws.TotalLiquidity;
                OpeningBalance = ws.OpeningBalance;
                CashIncomeTotal = ws.CashIncomeTotal;
                CardIncomeTotal = ws.CardIncomeTotal;
                BankTransferIncomeTotal = ws.BankTransferIncomeTotal;
                TotalOperatingIncome = ws.TotalOperatingIncome;
                TotalOperatingExpense = ws.TotalOperatingExpense;
                NetPeriodCashFlow = ws.NetPeriodCashFlow;
                ClosingBalance = ws.ClosingBalance;

                TopExpenseCategories.Clear();
                foreach (var c in ws.TopExpenseCategories)
                    TopExpenseCategories.Add(c);

                await LoadTransactionsPageCoreAsync(ct);
                await LoadActiveTabDataCoreAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Beklenen iptal.
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Finans verileri yüklenirken hata: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
                OnPropertyChanged(nameof(IsTransactionsEmpty));
            }
        }

        private async Task TriggerDebouncedSearchAsync()
        {
            if (_disposed) return;
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            _searchCts = new CancellationTokenSource();
            var ct = _searchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                if (_disposed || ct.IsCancellationRequested) return;
                await LoadTransactionsPageAsync();
            }
            catch (OperationCanceledException)
            {
                // Beklenen arama debounce iptali.
            }
        }

        private async Task LoadTransactionsPageAsync()
        {
            if (_disposed || !CanViewFinance) return;
            IsBusy = true;
            try
            {
                await LoadTransactionsPageCoreAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
                OnPropertyChanged(nameof(IsTransactionsEmpty));
            }
        }

        private async Task LoadTransactionsPageCoreAsync(CancellationToken ct)
        {
            var category = string.Equals(SelectedCategoryFilter, "Tümü", StringComparison.OrdinalIgnoreCase)
                ? null
                : SelectedCategoryFilter;

            var filter = new CashTransactionQueryFilter(
                LocalStartDate: StartDate,
                LocalEndDate: EndDate,
                AccountId: SelectedAccountFilter?.Id,
                Category: category,
                SearchText: SearchText,
                IncludeReversed: IncludeReversed,
                Page: CurrentPage,
                PageSize: DefaultPageSize);

            var pageResult = await _financeReadService.GetPagedCashTransactionsAsync(filter, ct);
            if (_disposed || ct.IsCancellationRequested) return;

            if (pageResult.IsFailure || pageResult.Value is not { } paged)
            {
                _toastService?.ShowError(pageResult.Error ?? "Hareket listesi yüklenemedi.");
                return;
            }

            Transactions.Clear();
            foreach (var item in paged.Items)
                Transactions.Add(item);

            TotalCount = paged.TotalCount;
            TotalPages = paged.TotalPages;
            CurrentPage = paged.Page;
        }

        [RelayCommand(CanExecute = nameof(CanGoPreviousPage))]
        private async Task PreviousPage()
        {
            if (CurrentPage <= 1) return;
            CurrentPage--;
            await LoadTransactionsPageAsync();
        }

        [RelayCommand(CanExecute = nameof(CanGoNextPage))]
        private async Task NextPage()
        {
            if (CurrentPage >= TotalPages) return;
            CurrentPage++;
            await LoadTransactionsPageAsync();
        }

        #endregion

        #region Date Presets & Account Filter Commands

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void SetRangeToday()
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            _startDate = today;
            _endDate = today;
            OnPropertyChanged(nameof(StartDate));
            OnPropertyChanged(nameof(EndDate));
            CurrentPage = 1;
            RefreshAsync().SafeFireAndForget("FinanceViewModel.SetRangeToday");
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void SetRangeThisWeek()
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            var diff = (7 + (today.DayOfWeek - DayOfWeek.Monday)) % 7;
            _startDate = today.AddDays(-diff);
            _endDate = today;
            OnPropertyChanged(nameof(StartDate));
            OnPropertyChanged(nameof(EndDate));
            CurrentPage = 1;
            RefreshAsync().SafeFireAndForget("FinanceViewModel.SetRangeThisWeek");
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void SetRangeThisMonth()
        {
            var today = DateTime.UtcNow.ToLocalTime().Date;
            _startDate = new DateTime(today.Year, today.Month, 1);
            _endDate = today;
            OnPropertyChanged(nameof(StartDate));
            OnPropertyChanged(nameof(EndDate));
            CurrentPage = 1;
            RefreshAsync().SafeFireAndForget("FinanceViewModel.SetRangeThisMonth");
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void SelectAccountFilter(FinancialAccountSummaryDto? account)
        {
            SelectedAccountFilter = SelectedAccountFilter?.Id == account?.Id ? null : account;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private void ClearAccountFilter()
        {
            SelectedAccountFilter = null;
        }

        #endregion

        #region Inline Drawers & Append-Only Commands

        [RelayCommand]
        private void CloseActiveDrawer()
        {
            IsEntryDrawerOpen = false;
            IsTransferDrawerOpen = false;
            IsStornoDrawerOpen = false;
            IsAccountDrawerOpen = false;
            IsDayClosingDrawerOpen = false;
            IsRecurringDrawerOpen = false;
        }

        [RelayCommand]
        private void SelectTab(object? param)
        {
            if (param != null && int.TryParse(param.ToString(), out var idx))
                SelectedTabIndex = Math.Clamp(idx, 0, 3);
        }

        private async Task LoadActiveTabDataAsync()
        {
            if (_disposed || !CanViewFinance) return;
            IsBusy = true;
            try
            {
                await LoadActiveTabDataCoreAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadActiveTabDataCoreAsync(CancellationToken ct)
        {
            if (SelectedTabIndex == 1)
            {
                var agingRes = await _financeReadService.GetUnifiedAgingAndCashFlowAsync(30, ct);
                if (!_disposed && !ct.IsCancellationRequested && agingRes.IsSuccess && agingRes.Value is { } aging)
                {
                    AgingData = aging;
                    TopDebtorCustomers.Clear();
                    foreach (var c in aging.TopDebtorCustomers) TopDebtorCustomers.Add(c);
                    TopCreditorSuppliers.Clear();
                    foreach (var s in aging.TopCreditorSuppliers) TopCreditorSuppliers.Add(s);
                    WeeklyForecast.Clear();
                    foreach (var w in aging.WeeklyForecast) WeeklyForecast.Add(w);
                }
            }
            else if (SelectedTabIndex == 2)
            {
                var pnlRes = await _financeReadService.GetProfitLossSummaryAsync(StartDate, EndDate, CanViewCost, ct);
                if (!_disposed && !ct.IsCancellationRequested && pnlRes.IsSuccess && pnlRes.Value is { } pnl)
                {
                    ProfitLossData = pnl;
                    ProfitLossExpenseCategories.Clear();
                    foreach (var c in pnl.ExpenseCategories) ProfitLossExpenseCategories.Add(c);
                }
            }
            else if (SelectedTabIndex == 3)
            {
                var closingsRes = await _financeReadService.GetRecentDayClosingsAsync(30, ct);
                if (!_disposed && !ct.IsCancellationRequested && closingsRes.IsSuccess && closingsRes.Value is { } list)
                {
                    RecentDayClosings.Clear();
                    foreach (var row in list) RecentDayClosings.Add(row);
                }
            }
        }

        // --- Drawer 5: Gün Sonu Sayımı (Z-Raporu) ---
        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task OpenDayClosingDrawer()
        {
            CloseActiveDrawer();
            _closingDate = DateTime.UtcNow.ToLocalTime().Date;
            _closingAccount = Accounts.FirstOrDefault(a => a.AccountType == "Cash" && a.IsDefault)
                              ?? Accounts.FirstOrDefault(a => a.AccountType == "Cash");
            OnPropertyChanged(nameof(ClosingDate));
            OnPropertyChanged(nameof(ClosingAccount));
            ClosingNotes = string.Empty;
            IsDayClosingDrawerOpen = true;
            await LoadDayClosingPreviewAsync();
        }

        private async Task LoadDayClosingPreviewAsync()
        {
            if (_disposed || !CanViewFinance) return;
            IsBusy = true;
            try
            {
                var res = await _financeReadService.GetDayClosingPreviewAsync(ClosingDate, ClosingAccount?.Id);
                if (_disposed) return;
                if (res.IsSuccess && res.Value is { } preview)
                {
                    ClosingPreview = preview;
                    CountedCashInput = preview.IsAlreadyClosed && preview.ExistingClosing != null
                        ? preview.ExistingClosing.CountedCash
                        : Math.Max(0m, preview.ExpectedCash);
                }
                else
                {
                    _toastService?.ShowError(res.Error ?? "Gün sonu önizlemesi alınamadı.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanSubmitDayClosing))]
        private async Task ConfirmCloseCashDay()
        {
            if (ClosingPreview == null || ClosingPreview.IsAlreadyClosed) return;
            if (ClosingVariance != 0m && (string.IsNullOrWhiteSpace(ClosingNotes) || ClosingNotes.Trim().Length < 3))
            {
                _toastService?.ShowWarning("Sayım farkı için en az 3 karakter açıklama zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var req = new CloseCashDayRequest(
                    DateOnly.FromDateTime(ClosingDate.Date),
                    ClosingAccount?.Id,
                    CountedCashInput,
                    ClosingNotes,
                    actor);

                var res = await _financeCommandService.CloseCashDayAsync(req);
                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Gün sonu kapanışı kaydedilemedi.");
                    return;
                }

                IsDayClosingDrawerOpen = false;
                _toastService?.ShowSuccess($"Gün sonu Z-Raporu kapatıldı ve kilitlendi ({req.ClosingDateLocal:dd.MM.yyyy}).");

                if (res.Value is { } closedDto && _financePdfService is not null)
                {
                    try
                    {
                        var zPath = BuildFinanceReportPath($"Z_Raporu_{closedDto.ClosingDateLocal:yyyyMMdd}_{closedDto.Id}.pdf");
                        await Task.Run(() => _financePdfService.GenerateCashDayClosingZReportPdf(
                            new CashDayClosingZReportModel(closedDto, GeneratedBy: actor), zPath));
                        SetExportBanner(zPath, $"Z-Raporu PDF hazır ({closedDto.ClosingDateLocal:dd.MM.yyyy})");
                    }
                    catch (Exception pdfEx)
                    {
                        Serilog.Log.Warning(pdfEx, "Kapanış sonrası Z-Raporu PDF oluşturulamadı.");
                    }
                }

                SelectedTabIndex = 3;
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        // --- Drawer 6: Tekrarlayan Sabit Giderler ---
        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task OpenRecurringDrawer()
        {
            CloseActiveDrawer();
            NewRecurringTitle = string.Empty;
            NewRecurringCategory = "Kira";
            NewRecurringAmount = 0m;
            NewRecurringDayOfMonth = 1;
            NewRecurringAccount = Accounts.FirstOrDefault(a => a.IsDefault) ?? Accounts.FirstOrDefault();
            IsRecurringDrawerOpen = true;
            await LoadRecurringExpensesAsync();
        }

        private async Task LoadRecurringExpensesAsync()
        {
            if (_disposed || !CanViewFinance) return;
            var res = await _financeReadService.GetRecurringExpensesAsync(activeOnly: false);
            if (_disposed || res.IsFailure || res.Value is not { } list) return;
            RecurringExpenses.Clear();
            foreach (var r in list) RecurringExpenses.Add(r);
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task SaveRecurringExpense()
        {
            if (string.IsNullOrWhiteSpace(NewRecurringTitle) || NewRecurringAmount <= 0m)
            {
                _toastService?.ShowWarning("Başlık ve sıfırdan büyük tutar zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var req = new SaveRecurringExpenseRequest(
                    null,
                    NewRecurringTitle,
                    NewRecurringCategory,
                    NewRecurringAmount,
                    NewRecurringAccount?.Id,
                    NewRecurringDayOfMonth,
                    actor);

                var res = await _financeCommandService.SaveRecurringExpenseAsync(req);
                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Sabit gider şablonu kaydedilemedi.");
                    return;
                }

                NewRecurringTitle = string.Empty;
                NewRecurringAmount = 0m;
                _toastService?.ShowSuccess("Tekrarlayan gider şablonu eklendi.");
                await LoadRecurringExpensesAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task PostRecurringExpense(RecurringExpenseDto? item)
        {
            if (item == null || item.IsPostedThisMonth) return;

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var res = await _financeCommandService.PostRecurringExpenseAsync(
                    item.Id,
                    DateTime.UtcNow.ToLocalTime().Date,
                    actor);

                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Sabit gider tahakkuk ettirilemedi.");
                    return;
                }

                _toastService?.ShowSuccess($"'{item.Title}' bu ay için kasaya gider işlendi.");
                await LoadRecurringExpensesAsync();
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task ToggleRecurringExpense(RecurringExpenseDto? item)
        {
            if (item == null) return;
            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var res = await _financeCommandService.ToggleRecurringExpenseActiveAsync(item.Id, !item.IsActive, actor);
                if (res.IsSuccess)
                    await LoadRecurringExpensesAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        // --- Kaynak Modül Deep-Link ---
        [RelayCommand]
        private void NavigateToSource(CashTransactionItemDto? item)
        {
            if (item == null || _tabLauncher == null) return;

            if (item.CustomerId is > 0)
            {
                _tabLauncher.OpenCustomerDetailTab(item.CustomerId.Value, item.CustomerName, "Finance");
            }
            else if (string.Equals(item.SourceModule, "Supplier", StringComparison.OrdinalIgnoreCase) && item.SourceEntityId is > 0)
            {
                _tabLauncher.OpenSuppliersTab(item.SourceEntityId.Value);
            }
            else if (string.Equals(item.SourceModule, "PurchaseOrder", StringComparison.OrdinalIgnoreCase))
            {
                _tabLauncher.OpenPurchasingTab();
            }
        }

        [RelayCommand]
        private void OpenCustomerFromAging(AgingPartySummaryDto? party)
        {
            if (party == null || party.PartyId <= 0 || _tabLauncher == null) return;
            _tabLauncher.OpenCustomerDetailTab(party.PartyId, party.PartyName, "Finance");
        }

        [RelayCommand]
        private void OpenSupplierFromAging(AgingPartySummaryDto? party)
        {
            if (party == null || party.PartyId <= 0 || _tabLauncher == null) return;
            _tabLauncher.OpenSuppliersTab(party.PartyId);
        }

        private bool CanRunFinanceWrite() => IsNotBusy && CanViewFinance;
        private bool CanRunFinanceRead() => IsNotBusy && CanViewFinance;
        private bool CanRunAccountCreate() => IsNotBusy && CanViewFinance && CanManageAccounts;

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void OpenEntryDrawer()
        {
            CloseActiveDrawer();
            EntryIsIncome = false;
            EntryAccount = SelectedAccountFilter ?? Accounts.FirstOrDefault(a => a.IsDefault) ?? Accounts.FirstOrDefault();
            EntryPaymentMethod = PaymentMethod.Cash;
            EntryCategory = "Genel";
            EntryAmount = 0m;
            EntryDescription = string.Empty;
            EntryReference = string.Empty;
            IsEntryDrawerOpen = true;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task SaveManualEntry()
        {
            if (!CanViewFinance) return;
            if (EntryAmount <= 0m)
            {
                _toastService?.ShowWarning("Tutar sıfırdan büyük olmalıdır.");
                return;
            }
            if (string.IsNullOrWhiteSpace(EntryDescription))
            {
                _toastService?.ShowWarning("Açıklama zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var req = new CreateManualCashTransactionRequest(
                    EntryIsIncome,
                    EntryAccount?.Id,
                    EntryPaymentMethod,
                    EntryAmount,
                    EntryCategory,
                    EntryDescription,
                    EntryReference,
                    actor);

                var res = await _financeCommandService.AddManualTransactionAsync(req);
                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Kayıt eklenemedi.");
                    return;
                }

                IsEntryDrawerOpen = false;
                _toastService?.ShowSuccess(EntryIsIncome ? "Gelir kaydı eklendi." : "Gider kaydı eklendi.");
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void OpenTransferDrawer()
        {
            CloseActiveDrawer();
            TransferSourceAccount = Accounts.FirstOrDefault(a => a.IsDefault) ?? Accounts.FirstOrDefault();
            TransferTargetAccount = Accounts.FirstOrDefault(a => a.Id != TransferSourceAccount?.Id);
            TransferAmount = 0m;
            TransferDescription = string.Empty;
            IsTransferDrawerOpen = true;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task ExecuteTransfer()
        {
            if (TransferSourceAccount == null || TransferTargetAccount == null)
            {
                _toastService?.ShowWarning("Kaynak ve hedef hesap seçilmelidir.");
                return;
            }
            if (TransferSourceAccount.Id == TransferTargetAccount.Id)
            {
                _toastService?.ShowWarning("Kaynak ve hedef hesap aynı olamaz.");
                return;
            }
            if (TransferAmount <= 0m)
            {
                _toastService?.ShowWarning("Virman tutarı sıfırdan büyük olmalıdır.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var req = new AccountTransferRequest(
                    TransferSourceAccount.Id,
                    TransferTargetAccount.Id,
                    TransferAmount,
                    TransferDescription,
                    actor);

                var res = await _financeCommandService.TransferBetweenAccountsAsync(req);
                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Virman tamamlanamadı.");
                    return;
                }

                IsTransferDrawerOpen = false;
                _toastService?.ShowSuccess($"Virman tamamlandı ({res.Value?.ReferenceNumber}).");
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private void OpenStornoDrawer(CashTransactionItemDto? item)
        {
            if (item == null || !item.CanReverse) return;
            CloseActiveDrawer();
            StornoTargetTransaction = item;
            StornoReason = string.Empty;
            IsStornoDrawerOpen = true;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceWrite))]
        private async Task ConfirmStorno()
        {
            if (StornoTargetTransaction == null) return;
            if (string.IsNullOrWhiteSpace(StornoReason) || StornoReason.Trim().Length < 3)
            {
                _toastService?.ShowWarning("Storno gerekçesi en az 3 karakter olmalıdır.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var res = await _financeCommandService.ReverseCashTransactionAsync(
                    StornoTargetTransaction.Id,
                    StornoReason,
                    actor);

                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Storno işlemi başarısız.");
                    return;
                }

                IsStornoDrawerOpen = false;
                StornoTargetTransaction = null;
                StornoReason = string.Empty;
                _toastService?.ShowSuccess("Kasa hareketi append-only storno (ters kayıt) ile nötrlendi.");
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunAccountCreate))]
        private void OpenAccountDrawer()
        {
            CloseActiveDrawer();
            NewAccountName = string.Empty;
            NewAccountType = "Bank";
            NewAccountCurrency = "TRY";
            NewAccountOpeningBalance = 0m;
            NewAccountIsDefault = false;
            IsAccountDrawerOpen = true;
        }

        [RelayCommand(CanExecute = nameof(CanRunAccountCreate))]
        private async Task SaveNewAccount()
        {
            if (string.IsNullOrWhiteSpace(NewAccountName))
            {
                _toastService?.ShowWarning("Hesap adı zorunludur.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var req = new CreateFinancialAccountRequest(
                    NewAccountName,
                    NewAccountType,
                    NewAccountCurrency,
                    NewAccountOpeningBalance,
                    NewAccountIsDefault,
                    actor);

                var res = await _financeCommandService.CreateFinancialAccountAsync(req);
                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error ?? "Hesap oluşturulamadı.");
                    return;
                }

                IsAccountDrawerOpen = false;
                _toastService?.ShowSuccess($"Hesap eklendi: {NewAccountName}");
                await RefreshAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        private static string BuildFinanceReportPath(string fileName)
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KamatekCRM", "Raporlar", "Finans");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, fileName);
        }

        private void SetExportBanner(string filePath, string label)
        {
            LastExportedFilePath = filePath;
            LastExportedLabel = label;
        }

        [RelayCommand]
        private void OpenLastExportedFile()
        {
            if (string.IsNullOrWhiteSpace(LastExportedFilePath) || !File.Exists(LastExportedFilePath))
            {
                _toastService?.ShowWarning("Dışa aktarılan dosya bulunamadı.");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(LastExportedFilePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Dosya açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void DismissExportBanner()
        {
            LastExportedFilePath = null;
            LastExportedLabel = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task ExportCashLedgerPdf()
        {
            if (_financePdfService is null)
            {
                _toastService?.ShowWarning("PDF servisi yapılandırılmamış.");
                return;
            }

            IsBusy = true;
            try
            {
                var filter = new CashTransactionQueryFilter(
                    LocalStartDate: StartDate,
                    LocalEndDate: EndDate,
                    AccountId: SelectedAccountFilter?.Id,
                    Category: SelectedCategoryFilter == "Tümü" ? null : SelectedCategoryFilter,
                    SearchText: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
                    IncludeReversed: IncludeReversed);

                var exportRes = await _financeReadService.GetCashTransactionsForExportAsync(filter);
                if (exportRes.IsFailure || exportRes.Value is not { } data)
                {
                    _toastService?.ShowError(exportRes.Error ?? "Hareket defteri verisi alınamadı.");
                    return;
                }

                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var model = new CashLedgerReportModel(
                    data.LocalStartDate,
                    data.LocalEndDate,
                    ActiveAccountFilterLabel,
                    OpeningBalance,
                    TotalOperatingIncome,
                    TotalOperatingExpense,
                    NetPeriodCashFlow,
                    ClosingBalance,
                    data.Rows,
                    data.IsTruncated,
                    actor);

                var path = BuildFinanceReportPath($"Kasa_Hareket_Defteri_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.pdf");
                await Task.Run(() => _financePdfService.GenerateCashLedgerPdf(model, path));
                SetExportBanner(path, $"Hareket Defteri PDF hazır ({data.Rows.Count:N0} kayıt)");
                _toastService?.ShowSuccess("Kasa/Banka Hareket Defteri PDF oluşturuldu.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"PDF oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task ExportAccountantCsv()
        {
            IsBusy = true;
            try
            {
                var filter = new CashTransactionQueryFilter(
                    LocalStartDate: StartDate,
                    LocalEndDate: EndDate,
                    AccountId: SelectedAccountFilter?.Id,
                    Category: SelectedCategoryFilter == "Tümü" ? null : SelectedCategoryFilter,
                    SearchText: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
                    IncludeReversed: IncludeReversed);

                var exportRes = await _financeReadService.GetCashTransactionsForExportAsync(filter);
                if (exportRes.IsFailure || exportRes.Value is not { } data)
                {
                    _toastService?.ShowError(exportRes.Error ?? "CSV verisi alınamadı.");
                    return;
                }

                var path = BuildFinanceReportPath($"Mali_Musavir_Kasa_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.csv");
                await Task.Run(() => KamatekCrm.ApplicationCore.Services.FinanceCsvExporter.WriteToFile(data.Rows, path));
                var truncNote = data.IsTruncated ? " (ilk 10.000)" : string.Empty;
                SetExportBanner(path, $"Mali Müşavir CSV hazır ({data.Rows.Count:N0} kayıt{truncNote})");
                _toastService?.ShowSuccess("Mali Müşavir uyumlu UTF-8 CSV dışa aktarıldı.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"CSV oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task ExportProfitLossPdf()
        {
            if (_financePdfService is null)
            {
                _toastService?.ShowWarning("PDF servisi yapılandırılmamış.");
                return;
            }

            IsBusy = true;
            try
            {
                var pnlRes = await _financeReadService.GetProfitLossSummaryAsync(StartDate, EndDate, CanViewCost);
                if (pnlRes.IsFailure || pnlRes.Value is not { } summary)
                {
                    _toastService?.ShowError(pnlRes.Error ?? "Kâr/Zarar özeti alınamadı.");
                    return;
                }

                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var path = BuildFinanceReportPath($"Kar_Zarar_Ozeti_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.pdf");
                await Task.Run(() => _financePdfService.GenerateProfitLossSummaryPdf(new ProfitLossReportModel(summary, actor), path));
                SetExportBanner(path, summary.CostMasked ? "Gelir & Gider Özeti PDF hazır" : "Kâr / Zarar (COGS) PDF hazır");
                _toastService?.ShowSuccess("Finansal özet PDF oluşturuldu.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"PDF oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunFinanceRead))]
        private async Task ExportDayClosingZReportPdf(CashDayClosingDto? closing)
        {
            if (closing is null || _financePdfService is null) return;

            IsBusy = true;
            try
            {
                var actor = _authService.CurrentUser?.Username ?? _authService.CurrentUser?.AdSoyad ?? "Sistem";
                var path = BuildFinanceReportPath($"Z_Raporu_{closing.ClosingDateLocal:yyyyMMdd}_{closing.Id}.pdf");
                await Task.Run(() => _financePdfService.GenerateCashDayClosingZReportPdf(
                    new CashDayClosingZReportModel(closing, GeneratedBy: actor), path));
                SetExportBanner(path, $"Z-Raporu PDF hazır ({closing.ClosingDateLocal:dd.MM.yyyy})");
                _toastService?.ShowSuccess($"Z-Raporu PDF oluşturuldu ({closing.ClosingDateLocal:dd.MM.yyyy}).");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Z-Raporu PDF oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void NotifyAllCommands()
        {
            RefreshCommand.NotifyCanExecuteChanged();
            PreviousPageCommand.NotifyCanExecuteChanged();
            NextPageCommand.NotifyCanExecuteChanged();
            SetRangeTodayCommand.NotifyCanExecuteChanged();
            SetRangeThisWeekCommand.NotifyCanExecuteChanged();
            SetRangeThisMonthCommand.NotifyCanExecuteChanged();
            SelectAccountFilterCommand.NotifyCanExecuteChanged();
            ClearAccountFilterCommand.NotifyCanExecuteChanged();
            OpenEntryDrawerCommand.NotifyCanExecuteChanged();
            SaveManualEntryCommand.NotifyCanExecuteChanged();
            OpenTransferDrawerCommand.NotifyCanExecuteChanged();
            ExecuteTransferCommand.NotifyCanExecuteChanged();
            OpenStornoDrawerCommand.NotifyCanExecuteChanged();
            ConfirmStornoCommand.NotifyCanExecuteChanged();
            OpenAccountDrawerCommand.NotifyCanExecuteChanged();
            SaveNewAccountCommand.NotifyCanExecuteChanged();
            OpenDayClosingDrawerCommand.NotifyCanExecuteChanged();
            ConfirmCloseCashDayCommand.NotifyCanExecuteChanged();
            OpenRecurringDrawerCommand.NotifyCanExecuteChanged();
            SaveRecurringExpenseCommand.NotifyCanExecuteChanged();
            PostRecurringExpenseCommand.NotifyCanExecuteChanged();
            ToggleRecurringExpenseCommand.NotifyCanExecuteChanged();
            ExportCashLedgerPdfCommand.NotifyCanExecuteChanged();
            ExportAccountantCsvCommand.NotifyCanExecuteChanged();
            ExportProfitLossPdfCommand.NotifyCanExecuteChanged();
            ExportDayClosingZReportPdfCommand.NotifyCanExecuteChanged();
        }

        #endregion

        #region IDisposable

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

                _refreshCts?.Cancel();
                _refreshCts?.Dispose();
                _refreshCts = null;

                _searchCts?.Cancel();
                _searchCts?.Dispose();
                _searchCts = null;

                _eventDebounceCts?.Cancel();
                _eventDebounceCts?.Dispose();
                _eventDebounceCts = null;
            }
            catch (ObjectDisposedException)
            {
                // Çift Dispose güvenli.
            }
        }

        #endregion
    }

    public sealed record FinancePaymentMethodOption(PaymentMethod Method, string DisplayName);
    public sealed record FinanceAccountTypeOption(string Code, string DisplayName);
}
