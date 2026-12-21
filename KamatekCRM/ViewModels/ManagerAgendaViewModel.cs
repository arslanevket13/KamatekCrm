using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Events;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public enum AgendaFilterType
    {
        All,
        Overdue,
        ManagerDecision,
        WaitingCustomer,
        Today,
        Critical,
        AssignedToMe
    }

    public class AgendaDayStripItemViewModel : ViewModelBase
    {
        public DateTime Date { get; set; }
        public string DayName { get; set; } = string.Empty;
        public string DateFormatted { get; set; } = string.Empty;
        public bool IsToday { get; set; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private int _itemCount;
        public int ItemCount
        {
            get => _itemCount;
            set
            {
                if (SetProperty(ref _itemCount, value))
                {
                    OnPropertyChanged(nameof(HasItems));
                }
            }
        }

        private int _overdueCount;
        public int OverdueCount
        {
            get => _overdueCount;
            set
            {
                if (SetProperty(ref _overdueCount, value))
                {
                    OnPropertyChanged(nameof(HasOverdue));
                }
            }
        }

        public bool HasItems => ItemCount > 0;
        public bool HasOverdue => OverdueCount > 0;
    }

    public class StaffWorkloadItemViewModel : ViewModelBase
    {
        public int UserId { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public int TotalCount { get; set; }
        public int OverdueCount { get; set; }
        public bool HasOverdue => OverdueCount > 0;
        public string Label => OverdueCount > 0
            ? $"{DisplayName}: {TotalCount} ({OverdueCount} geciken)"
            : $"{DisplayName}: {TotalCount}";

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    public partial class ManagerAgendaViewModel : ViewModelBase, IDisposable
    {
        private readonly ICustomerInteractionReadService _readService;
        private readonly ICustomerInteractionCommandService _commandService;
        private readonly IServiceJobCommandService _serviceJobCommandService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IAuthService _authService;
        private readonly NavigationService _navigationService;
        private readonly IUserAppService _userAppService;
        private readonly IServiceProvider _serviceProvider;

        private CustomerInteractionDto? _selectedAgendaItem;
        private readonly List<CustomerInteractionDto> _allAgendaItems = new();
        private AgendaFilterType _selectedFilter = AgendaFilterType.All;
        private UserListItemDto? _selectedUser;
        private AgendaDayStripItemViewModel? _selectedDayStripItem;
        private string _instructionText = string.Empty;

        // KPI Counts
        private int _overdueCount;
        private int _managerDecisionCount;
        private int _waitingCustomerCount;
        private int _todayCount;
        private int _totalPendingCount;
        private int _completedCount;

        // Collections
        public ObservableCollection<CustomerInteractionDto> AgendaItems { get; } = new();
        public ObservableCollection<UserListItemDto> Users { get; } = new();
        public ObservableCollection<AgendaDayStripItemViewModel> DayStrip { get; } = new();
        public ObservableCollection<InteractionThreadEntry> SelectedAgendaItemThread { get; } = new();
        public ObservableCollection<StaffWorkloadItemViewModel> StaffWorkload { get; } = new();
        public ObservableCollection<UpcomingSupplierDueDto> UpcomingSupplierDues { get; } = new();
        public ObservableCollection<SupplierRmaDto> OpenSupplierRmas { get; } = new();
        public ObservableCollection<ExpiringQuoteSummaryDto> ExpiringQuotes { get; } = new();
        public ObservableCollection<KamatekCrm.ApplicationCore.DTOs.Finance.RecurringExpenseDto> UpcomingRecurringExpenses { get; } = new();

        private int _financeUnclosedDaysCount;
        public int FinanceUnclosedDaysCount
        {
            get => _financeUnclosedDaysCount;
            private set
            {
                if (SetProperty(ref _financeUnclosedDaysCount, value))
                {
                    OnPropertyChanged(nameof(HasFinanceUnclosedDays));
                    OnPropertyChanged(nameof(HasFinanceAgendaAlerts));
                }
            }
        }
        public bool HasFinanceUnclosedDays => FinanceUnclosedDaysCount > 0;
        public bool HasUpcomingRecurringExpenses => UpcomingRecurringExpenses.Count > 0;
        public bool HasFinanceAgendaAlerts => HasFinanceUnclosedDays || HasUpcomingRecurringExpenses;

        public bool CanViewCost => _serviceProvider?.GetService<IApplicationAuthorizationService>()?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        public bool HasStaffWorkload => StaffWorkload.Count > 0;
        public bool HasUpcomingSupplierDues => UpcomingSupplierDues.Count > 0;
        public bool HasOpenSupplierRmas => OpenSupplierRmas.Count > 0;
        public bool HasSupplierAlerts => HasUpcomingSupplierDues || HasOpenSupplierRmas;
        public int UpcomingSupplierDuesCount => UpcomingSupplierDues.Count;
        public int OverdueSupplierDuesCount => UpcomingSupplierDues.Count(d => d.IsOverdue);
        public int OpenSupplierRmasCount => OpenSupplierRmas.Count;
        public bool HasExpiringQuotes => ExpiringQuotes.Count > 0;
        public int ExpiringQuotesCount => ExpiringQuotes.Count;
        public int ExpiredQuotesCount => ExpiringQuotes.Count(q => q.IsExpired);
        public string UpcomingSupplierDuesSummary => UpcomingSupplierDues.Count == 0
            ? string.Empty
            : $"Yaklaşan / geciken {UpcomingSupplierDues.Count} tedarikçi vadesi" + (CanViewCost ? $" (₺{UpcomingSupplierDues.Sum(d => d.Amount):N2})" : string.Empty);
        public bool HasOverdueItems => OverdueCount > 0;

        private UserListItemDto? _reassignTargetUser;
        public UserListItemDto? ReassignTargetUser
        {
            get => _reassignTargetUser;
            set
            {
                if (SetProperty(ref _reassignTargetUser, value))
                {
                    ReassignSelectedItemCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private IDisposable? _interactionChangedSubscription;

        private static readonly UserListItemDto AllUsersOption = new()
        {
            Id = 0,
            AdSoyad = "Tüm Personel"
        };

        public CustomerInteractionDto? SelectedAgendaItem
        {
            get => _selectedAgendaItem;
            set
            {
                if (SetProperty(ref _selectedAgendaItem, value))
                {
                    OnPropertyChanged(nameof(HasSelectedItem));
                    MarkAsSeenCommand.NotifyCanExecuteChanged();
                    ResolveAgendaCommand.NotifyCanExecuteChanged();
                    CompleteItemCommand.NotifyCanExecuteChanged();
                    SnoozeItemCommand.NotifyCanExecuteChanged();
                    NavigateToSourceCommand.NotifyCanExecuteChanged();
                    SendManagerInstructionCommand.NotifyCanExecuteChanged();
                    ReassignSelectedItemCommand.NotifyCanExecuteChanged();
                    ReassignTargetUser = value?.AssignedToUserId is > 0
                        ? Users.FirstOrDefault(u => u.Id == value.AssignedToUserId.Value)
                        : null;
                    PopulateSelectedItemDetails();
                }
            }
        }

        public bool HasSelectedItem => SelectedAgendaItem != null;
        public bool IsAdmin => _authService.IsAdmin;

        public AgendaFilterType SelectedFilter
        {
            get => _selectedFilter;
            set
            {
                if (SetProperty(ref _selectedFilter, value))
                {
                    ApplyFilter();
                }
            }
        }

        public UserListItemDto? SelectedUser
        {
            get => _selectedUser;
            set
            {
                if (SetProperty(ref _selectedUser, value))
                {
                    ApplyFilter();
                }
            }
        }

        public AgendaDayStripItemViewModel? SelectedDayStripItem
        {
            get => _selectedDayStripItem;
            set
            {
                if (SetProperty(ref _selectedDayStripItem, value))
                {
                    ApplyFilter();
                }
            }
        }

        public string InstructionText
        {
            get => _instructionText;
            set
            {
                if (SetProperty(ref _instructionText, value))
                {
                    SendManagerInstructionCommand.NotifyCanExecuteChanged();
                }
            }
        }

        // KPI Properties
        public int OverdueCount
        {
            get => _overdueCount;
            set => SetProperty(ref _overdueCount, value);
        }

        public int ManagerDecisionCount
        {
            get => _managerDecisionCount;
            set => SetProperty(ref _managerDecisionCount, value);
        }

        public int WaitingCustomerCount
        {
            get => _waitingCustomerCount;
            set => SetProperty(ref _waitingCustomerCount, value);
        }

        public int TodayCount
        {
            get => _todayCount;
            set => SetProperty(ref _todayCount, value);
        }

        public int TotalPendingCount
        {
            get => _totalPendingCount;
            set => SetProperty(ref _totalPendingCount, value);
        }

        public int CompletedCount
        {
            get => _completedCount;
            set => SetProperty(ref _completedCount, value);
        }

        public ManagerAgendaViewModel(
            ICustomerInteractionReadService readService,
            ICustomerInteractionCommandService commandService,
            IServiceJobCommandService serviceJobCommandService,
            IToastService toastService,
            ILoadingService loadingService,
            IAuthService authService,
            NavigationService navigationService,
            IUserAppService userAppService,
            IServiceProvider serviceProvider)
        {
            _readService = readService;
            _commandService = commandService;
            _serviceJobCommandService = serviceJobCommandService;
            _toastService = toastService;
            _loadingService = loadingService;
            _authService = authService;
            _navigationService = navigationService;
            _userAppService = userAppService;
            _serviceProvider = serviceProvider;

            _interactionChangedSubscription = EventAggregator.Instance.Subscribe<CustomerInteractionChangedEvent>(OnInteractionChanged);
            _workstationChangedSubscription = EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);

            BuildDayStrip();
            LoadUsersAsync().SafeFireAndForget("ManagerAgendaViewModel.LoadUsersAsync");
            LoadAgendaAsync().SafeFireAndForget("ManagerAgendaViewModel.LoadAgendaAsync");
        }

        private CancellationTokenSource? _interactionDebounceCts;

        // @anchor: ia1-manager-agenda-debounced-interaction
        private void OnInteractionChanged(CustomerInteractionChangedEvent evt)
        {
            if (_isAgendaDisposed) return;

            _interactionDebounceCts?.Cancel();
            _interactionDebounceCts?.Dispose();
            _interactionDebounceCts = new CancellationTokenSource();
            var ct = _interactionDebounceCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400, ct);
                    if (_isAgendaDisposed || ct.IsCancellationRequested) return;
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher is not null)
                    {
                        await dispatcher.InvokeAsync(async () =>
                        {
                            if (!_isAgendaDisposed && !ct.IsCancellationRequested)
                                await LoadAgendaAsync();
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    // Beklenen debounce iptali.
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Yönetici gündemi otomatik yenileme hatası.");
                }
            }, ct);
        }

        private void BuildDayStrip()
        {
            DayStrip.Clear();
            var today = DateTime.UtcNow.Date;

            // 7 gün: Dün (-1), Bugün (0), Yarın (+1), ... (+5)
            for (int i = -1; i <= 5; i++)
            {
                var d = today.AddDays(i);
                string dayName;
                if (i == -1) dayName = "Dün";
                else if (i == 0) dayName = "Bugün";
                else if (i == 1) dayName = "Yarın";
                else dayName = d.ToString("ddd", CultureInfo.GetCultureInfo("tr-TR"));

                var item = new AgendaDayStripItemViewModel
                {
                    Date = d,
                    DayName = dayName,
                    DateFormatted = d.ToString("dd MMM", CultureInfo.GetCultureInfo("tr-TR")),
                    IsToday = (i == 0)
                };
                DayStrip.Add(item);
            }
        }

        private async Task LoadUsersAsync()
        {
            try
            {
                var res = await _userAppService.GetAllAsync();
                if (res.IsSuccess && res.Value != null)
                {
                    Users.Clear();
                    Users.Add(AllUsersOption);
                    foreach (var u in res.Value.Where(x => x.IsActive))
                    {
                        Users.Add(u);
                    }

                    if (SelectedUser == null)
                    {
                        SelectedUser = AllUsersOption;
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Personel listesi yüklenemedi: {Message}", ex.Message);
            }
        }

        private bool _isAgendaBusy;
        public bool IsAgendaBusy
        {
            get => _isAgendaBusy;
            private set => SetProperty(ref _isAgendaBusy, value);
        }

        // @anchor: ia1-manager-agenda-fault-isolation
        [RelayCommand]
        public async Task LoadAgendaAsync()
        {
            if (_isAgendaBusy || _isAgendaDisposed) return;
            IsAgendaBusy = true;
            var failedSources = new List<string>();
            try
            {
                async Task RunIsolatedAsync(string label, Func<Task> loader)
                {
                    try
                    {
                        await loader();
                    }
                    catch (Exception ex)
                    {
                        failedSources.Add(label);
                        Serilog.Log.Warning(ex, "Gündem kaynağı yüklenemedi: {Source}", label);
                    }
                }

                var mainTask = RunIsolatedAsync("Gündem", async () =>
                {
                    var res = await _readService.GetManagerAgendaAsync();
                    if (res.IsSuccess && res.Value != null)
                    {
                        _allAgendaItems.Clear();
                        _allAgendaItems.AddRange(res.Value);
                        UpdateDayStripCounts();
                        ApplyFilter();
                    }
                    else if (res.IsFailure)
                    {
                        failedSources.Add("Gündem");
                    }
                });

                await Task.WhenAll(
                    mainTask,
                    RunIsolatedAsync("Müşteri Hatırlatmaları", LoadCustomerRemindersAsync),
                    RunIsolatedAsync("Tedarikçi Vadeleri", LoadUpcomingSupplierDuesAsync),
                    RunIsolatedAsync("Teklif Uyarıları", LoadMaterialQuoteAlertsAsync),
                    RunIsolatedAsync("Acil Talepler", LoadUrgentPulseRequestsAsync));

                if (failedSources.Count > 0)
                    _toastService.ShowWarning("Kısmi Yükleme", $"Bazı gündem kaynakları alınamadı: {string.Join(", ", failedSources.Distinct())}");

                RefreshTop5CriticalItems();
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Hata", ex.Message ?? "Gündem yüklenemedi.");
            }
            finally
            {
                IsAgendaBusy = false;
            }
        }

        private async Task LoadUpcomingSupplierDuesAsync()
        {
            try
            {
                var purchasing = _serviceProvider?.GetService<IPurchasingCommandService>();
                if (purchasing != null)
                {
                    var res = await purchasing.GetUpcomingSupplierDuesAsync(14, 25);
                    UpcomingSupplierDues.Clear();
                    if (res.IsSuccess && res.Value != null)
                        foreach (var due in res.Value) UpcomingSupplierDues.Add(due);
                }

                var supplier360 = _serviceProvider?.GetService<ISupplier360Service>();
                if (supplier360 != null)
                {
                    var rmaRes = await supplier360.GetOpenRmasSummaryAsync(50);
                    OpenSupplierRmas.Clear();
                    if (rmaRes.IsSuccess && rmaRes.Value != null)
                        foreach (var rma in rmaRes.Value) OpenSupplierRmas.Add(rma);
                }

                var quoteRead = _serviceProvider?.GetService<IProjectQuoteReadService>();
                if (quoteRead != null)
                {
                    var expRes = await quoteRead.GetExpiringQuotesSummaryAsync(7, 20, CanViewCost);
                    ExpiringQuotes.Clear();
                    if (expRes.IsSuccess && expRes.Value != null)
                        foreach (var q in expRes.Value) ExpiringQuotes.Add(q);
                }

                var financeRead = _serviceProvider?.GetService<IFinanceReadService>();
                if (financeRead != null)
                {
                    var pulseRes = await financeRead.GetFinancePulseForDashboardAndAgendaAsync(7);
                    UpcomingRecurringExpenses.Clear();
                    if (pulseRes.IsSuccess && pulseRes.Value is { } pulse)
                    {
                        FinanceUnclosedDaysCount = pulse.UnclosedRecentDaysCount;
                        foreach (var rec in pulse.UpcomingRecurringExpenses)
                            UpcomingRecurringExpenses.Add(rec);
                    }
                    else
                    {
                        FinanceUnclosedDaysCount = 0;
                    }
                }

                OnPropertyChanged(nameof(HasUpcomingSupplierDues));
                OnPropertyChanged(nameof(HasOpenSupplierRmas));
                OnPropertyChanged(nameof(HasSupplierAlerts));
                OnPropertyChanged(nameof(UpcomingSupplierDuesCount));
                OnPropertyChanged(nameof(OverdueSupplierDuesCount));
                OnPropertyChanged(nameof(OpenSupplierRmasCount));
                OnPropertyChanged(nameof(UpcomingSupplierDuesSummary));
                OnPropertyChanged(nameof(HasExpiringQuotes));
                OnPropertyChanged(nameof(ExpiringQuotesCount));
                OnPropertyChanged(nameof(ExpiredQuotesCount));
                OnPropertyChanged(nameof(HasUpcomingRecurringExpenses));
                OnPropertyChanged(nameof(HasFinanceAgendaAlerts));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Yaklaşan tedarikçi vadeleri veya açık RMA'lar yüklenemedi.");
            }
        }

        [RelayCommand]
        private void OpenSupplierDue(UpcomingSupplierDueDto? due)
        {
            if (due is null) return;
            _serviceProvider?.GetService<IWorkspaceTabLauncher>()?.OpenSuppliersTab(due.SupplierId, initialTabIndex: 1);
        }

        [RelayCommand]
        private void OpenExpiringQuote(ExpiringQuoteSummaryDto? quote)
        {
            if (quote is null) return;
            _serviceProvider?.GetService<IWorkspaceTabLauncher>()?.OpenProjectQuoteTab(quote.ProjectId);
        }

        [RelayCommand]
        private void OpenSupplierRma(SupplierRmaDto? rma)
        {
            if (rma is null) return;
            _serviceProvider?.GetService<IWorkspaceTabLauncher>()?.OpenSuppliersTab(rma.SupplierId, initialTabIndex: 4);
        }

        [RelayCommand]
        private void OpenFinanceFromAgenda(string? tabIndexParam)
        {
            int? tabIndex = int.TryParse(tabIndexParam, out var idx) ? idx : null;
            _serviceProvider?.GetService<IWorkspaceTabLauncher>()?.OpenFinanceTab(tabIndex);
        }

        // ======================== C3B: GECİKEN & SAHİPSİZ TALEPLER ========================
        public ObservableCollection<UrgentInteractionPulseItemDto> UrgentPulseRequests { get; } = new();

        private int _pulseOverdueCount;
        public int PulseOverdueCount
        {
            get => _pulseOverdueCount;
            private set => SetProperty(ref _pulseOverdueCount, value);
        }

        private int _pulseUnassignedCount;
        public int PulseUnassignedCount
        {
            get => _pulseUnassignedCount;
            private set => SetProperty(ref _pulseUnassignedCount, value);
        }

        private bool _hasUrgentPulseRequests;
        public bool HasUrgentPulseRequests
        {
            get => _hasUrgentPulseRequests;
            private set => SetProperty(ref _hasUrgentPulseRequests, value);
        }

        private async Task LoadUrgentPulseRequestsAsync()
        {
            try
            {
                var res = await _readService.GetInteractionPulseForAgendaAsync(_authService.CurrentUser?.Id, 8);
                if (!res.IsSuccess || res.Value is null) return;

                PulseOverdueCount = res.Value.OverdueCount;
                PulseUnassignedCount = res.Value.UnassignedCount;
                UrgentPulseRequests.Clear();
                foreach (var item in res.Value.UrgentItems)
                {
                    UrgentPulseRequests.Add(item);
                }
                HasUrgentPulseRequests = UrgentPulseRequests.Count > 0;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Ajanda geciken/sahipsiz talepler yüklenemedi.");
            }
        }

        [RelayCommand]
        private void OpenInteractionDeepLink(UrgentInteractionPulseItemDto? item)
        {
            if (item is null || item.Id <= 0) return;
            _serviceProvider?.GetService<IWorkspaceTabLauncher>()?.OpenInteractionById(item.Id);
        }

        private void UpdateDayStripCounts()
        {
            var todayUtc = DateTime.UtcNow.Date;
            foreach (var stripItem in DayStrip)
            {
                var targetDate = stripItem.Date.Date;
                stripItem.ItemCount = _allAgendaItems.Count(x =>
                    x.FollowUpDate.HasValue && x.FollowUpDate.Value.Date == targetDate);

                stripItem.OverdueCount = _allAgendaItems.Count(x =>
                    x.IsOverdue && x.FollowUpDate.HasValue && x.FollowUpDate.Value.Date == targetDate);
            }
        }

        private IEnumerable<CustomerInteractionDto> GetRoleAndUserScopedItems()
        {
            var query = _allAgendaItems.AsEnumerable();

            if (!IsAdmin)
            {
                var currentUserId = _authService.CurrentUser?.Id;
                if (currentUserId.HasValue)
                {
                    query = query.Where(x => !x.AssignedToUserId.HasValue || x.AssignedToUserId == currentUserId.Value);
                }
            }
            else if (SelectedUser != null && SelectedUser.Id > 0)
            {
                query = query.Where(x => x.AssignedToUserId == SelectedUser.Id);
            }

            return query;
        }

        private void UpdateMetrics(IReadOnlyCollection<CustomerInteractionDto> scopedItems)
        {
            var todayUtc = DateTime.UtcNow.Date;

            // 1. Geciken Sözler & SLA
            OverdueCount = scopedItems.Count(x => x.IsOverdue);
            OnPropertyChanged(nameof(HasOverdueItems));

            // 2. Yönetici Kararı Bekleyenler
            ManagerDecisionCount = scopedItems.Count(x =>
                x.BallInCourt == BallInCourtStatus.Manager ||
                x.RequiresManagerAttention ||
                x.RequestType == InteractionRequestType.ManagerAgenda);

            // 3. Müşteriden Bilgi Beklenenler
            WaitingCustomerCount = scopedItems.Count(x =>
                x.BallInCourt == BallInCourtStatus.Customer ||
                x.Status == InteractionStatus.WaitingCustomer);

            // 4. Bugünkü Randevu & Takipler
            TodayCount = scopedItems.Count(x =>
                !x.IsOverdue && x.FollowUpDate.HasValue && x.FollowUpDate.Value.Date == todayUtc);

            TotalPendingCount = scopedItems.Count;
        }

        private void ApplyFilter()
        {
            var scopedList = GetRoleAndUserScopedItems().ToList();
            UpdateMetrics(scopedList);
            UpdateStaffWorkload();

            var query = scopedList.AsEnumerable();
            var todayUtc = DateTime.UtcNow.Date;

            // Eğer yatay takvim gün şeridinden bir gün seçilmişse
            if (SelectedDayStripItem != null)
            {
                var targetDate = SelectedDayStripItem.Date.Date;
                query = query.Where(x => x.FollowUpDate.HasValue && x.FollowUpDate.Value.Date == targetDate);
            }
            else
            {
                // KPI Filtresi
                switch (SelectedFilter)
                {
                    case AgendaFilterType.Overdue:
                        query = query.Where(x => x.IsOverdue);
                        break;
                    case AgendaFilterType.ManagerDecision:
                        query = query.Where(x =>
                            x.BallInCourt == BallInCourtStatus.Manager ||
                            x.RequiresManagerAttention ||
                            x.RequestType == InteractionRequestType.ManagerAgenda);
                        break;
                    case AgendaFilterType.WaitingCustomer:
                        query = query.Where(x =>
                            x.BallInCourt == BallInCourtStatus.Customer ||
                            x.Status == InteractionStatus.WaitingCustomer);
                        break;
                    case AgendaFilterType.Today:
                        query = query.Where(x => !x.IsOverdue && x.FollowUpDate.HasValue && x.FollowUpDate.Value.Date == todayUtc);
                        break;
                    case AgendaFilterType.Critical:
                        query = query.Where(x => x.PriorityLevel == "Critical" || x.Priority == InteractionPriority.Critical);
                        break;
                    case AgendaFilterType.AssignedToMe:
                        var myId = _authService.CurrentUser?.Id;
                        if (myId.HasValue)
                            query = query.Where(x => x.AssignedToUserId == myId.Value);
                        break;
                    case AgendaFilterType.All:
                    default:
                        break;
                }
            }

            AgendaItems.Clear();
            foreach (var item in query)
            {
                AgendaItems.Add(item);
            }

            if (SelectedAgendaItem != null && !AgendaItems.Contains(SelectedAgendaItem))
            {
                SelectedAgendaItem = AgendaItems.FirstOrDefault();
            }
            else if (SelectedAgendaItem == null && AgendaItems.Any())
            {
                SelectedAgendaItem = AgendaItems.FirstOrDefault();
            }
        }

        private void PopulateSelectedItemDetails()
        {
            SelectedAgendaItemThread.Clear();
            InstructionText = string.Empty;

            if (SelectedAgendaItem != null)
            {
                foreach (var entry in SelectedAgendaItem.ThreadEntries.OrderBy(x => x.CreatedAtUtc))
                {
                    SelectedAgendaItemThread.Add(entry);
                }
            }
        }

        [RelayCommand]
        public void SelectFilter(string filterName)
        {
            if (Enum.TryParse<AgendaFilterType>(filterName, out var filter))
            {
                if (SelectedDayStripItem != null)
                {
                    SelectedDayStripItem.IsSelected = false;
                    _selectedDayStripItem = null;
                    OnPropertyChanged(nameof(SelectedDayStripItem));
                }
                SelectedFilter = filter;
            }
        }

        [RelayCommand]
        public void SelectDayStrip(AgendaDayStripItemViewModel? day)
        {
            if (day == null) return;
            if (_selectedDayStripItem != null)
            {
                _selectedDayStripItem.IsSelected = false;
            }

            if (_selectedDayStripItem == day)
            {
                _selectedDayStripItem = null;
            }
            else
            {
                _selectedDayStripItem = day;
                day.IsSelected = true;
            }

            OnPropertyChanged(nameof(SelectedDayStripItem));
            ApplyFilter();
        }

        [RelayCommand]
        public void ClearDayStripSelection()
        {
            if (_selectedDayStripItem != null)
            {
                _selectedDayStripItem.IsSelected = false;
                _selectedDayStripItem = null;
                OnPropertyChanged(nameof(SelectedDayStripItem));
                ApplyFilter();
            }
        }

        [RelayCommand]
        public void ApplyTemplate(string templateText)
        {
            InstructionText = templateText;
        }

        private void UpdateStaffWorkload()
        {
            var baseItems = _allAgendaItems.Where(x => x.AssignedToUserId is > 0 && !string.IsNullOrWhiteSpace(x.AssignedToUsername));
            var grouped = baseItems
                .GroupBy(x => new { Id = x.AssignedToUserId!.Value, Name = x.AssignedToUsername! })
                .Select(g => new StaffWorkloadItemViewModel
                {
                    UserId = g.Key.Id,
                    DisplayName = g.Key.Name,
                    TotalCount = g.Count(),
                    OverdueCount = g.Count(x => x.IsOverdue),
                    IsSelected = SelectedUser != null && SelectedUser.Id == g.Key.Id
                })
                .OrderByDescending(x => x.OverdueCount)
                .ThenByDescending(x => x.TotalCount)
                .Take(8)
                .ToList();

            StaffWorkload.Clear();
            foreach (var item in grouped)
                StaffWorkload.Add(item);
            OnPropertyChanged(nameof(HasStaffWorkload));
        }

        [RelayCommand]
        public void SelectStaffWorkload(StaffWorkloadItemViewModel? chip)
        {
            if (chip == null) return;
            if (SelectedUser != null && SelectedUser.Id == chip.UserId)
            {
                SelectedUser = Users.FirstOrDefault(u => u.Id == 0) ?? AllUsersOption;
            }
            else
            {
                var matched = Users.FirstOrDefault(u => u.Id == chip.UserId);
                if (matched != null)
                    SelectedUser = matched;
            }
        }

        private bool CanReassignSelectedItem() =>
            SelectedAgendaItem != null &&
            SelectedAgendaItem.SourceType == "Interaction" &&
            SelectedAgendaItem.SourceEntityId is > 0 &&
            ReassignTargetUser != null &&
            ReassignTargetUser.Id > 0;

        [RelayCommand(CanExecute = nameof(CanReassignSelectedItem))]
        public async Task ReassignSelectedItemAsync()
        {
            if (SelectedAgendaItem == null || ReassignTargetUser == null || ReassignTargetUser.Id <= 0) return;
            _loadingService.Show();
            try
            {
                int targetId = SelectedAgendaItem.SourceEntityId ?? SelectedAgendaItem.Id;
                var res = await _commandService.AssignUserAsync(targetId, ReassignTargetUser.Id, ReassignTargetUser.AdSoyad);
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess("Sorumlu Güncellendi", $"{SelectedAgendaItem.InteractionNumber} → {ReassignTargetUser.AdSoyad} olarak atandı.");
                    EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                        targetId,
                        SelectedAgendaItem.InteractionNumber,
                        SelectedAgendaItem.CustomerId,
                        InteractionChangeType.Updated));
                    await LoadAgendaAsync();
                }
                else
                {
                    _toastService.ShowError("Hata", res.Error ?? "Sorumlu atanamadı.");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Yönetici gündeminde sorumlu atama hatası: {BaseMessage}", ex.GetBaseException().Message);
                _toastService.ShowError("Hata", "Sorumlu atama işlemi başarısız oldu.");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        public void SelectNextAgendaItem()
        {
            if (AgendaItems.Count == 0) return;
            if (SelectedAgendaItem == null) { SelectedAgendaItem = AgendaItems[0]; return; }
            var idx = AgendaItems.IndexOf(SelectedAgendaItem);
            if (idx >= 0 && idx + 1 < AgendaItems.Count) SelectedAgendaItem = AgendaItems[idx + 1];
        }

        public void SelectPreviousAgendaItem()
        {
            if (AgendaItems.Count == 0) return;
            if (SelectedAgendaItem == null) { SelectedAgendaItem = AgendaItems[0]; return; }
            var idx = AgendaItems.IndexOf(SelectedAgendaItem);
            if (idx > 0) SelectedAgendaItem = AgendaItems[idx - 1];
        }

        private bool CanSendInstruction() => SelectedAgendaItem != null && !string.IsNullOrWhiteSpace(InstructionText);

        [RelayCommand(CanExecute = nameof(CanSendInstruction))]
        public async Task SendManagerInstructionAsync()
        {
            if (SelectedAgendaItem == null || string.IsNullOrWhiteSpace(InstructionText)) return;
            _loadingService.Show();
            try
            {
                int targetId = SelectedAgendaItem.SourceEntityId ?? SelectedAgendaItem.Id;
                var interactionNo = SelectedAgendaItem.InteractionNumber;
                var customerId = SelectedAgendaItem.CustomerId;

                var dto = new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.ManagerInstruction,
                    Content = $"[YÖNETİCİ TALİMATI] {InstructionText.Trim()}",
                    UpdateBallInCourt = BallInCourtStatus.Us
                };

                var res = await _commandService.AddThreadEntryAsync(targetId, dto);
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess("Talimat İletildi", "Yönetici talimatı eklendi ve vaka ekibe devredildi.");
                    InstructionText = string.Empty;
                    EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                        targetId,
                        interactionNo,
                        customerId,
                        InteractionChangeType.Updated));
                    await LoadAgendaAsync();

                    var updated = await _readService.GetByIdAsync(targetId);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedAgendaItem = updated.Value;
                    }
                }
                else
                {
                    _toastService.ShowError("Hata", res.Error ?? "Talimat iletilemedi.");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Yönetici talimatı gönderilemedi: {BaseMessage}", ex.GetBaseException().Message);
                _toastService.ShowError("Hata", "Talimat gönderilemedi.");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        private bool CanActOnAgenda() => SelectedAgendaItem != null && SelectedAgendaItem.Status != InteractionStatus.Completed;

        private bool CanSnoozeOrMarkSeen() =>
            CanActOnAgenda() &&
            SelectedAgendaItem?.SourceEntityId is > 0 &&
            (SelectedAgendaItem.SourceType == "Interaction" || SelectedAgendaItem.SourceType == "ServiceJob");

        [RelayCommand(CanExecute = nameof(CanActOnAgenda))]
        public async Task CompleteItemAsync()
        {
            if (SelectedAgendaItem == null) return;
            _loadingService.Show();
            try
            {
                var current = SelectedAgendaItem;
                if (current.SourceType == "ServiceJob" && current.SourceEntityId.HasValue)
                {
                    var changeRes = await _serviceJobCommandService.ChangeStatusAsync(
                        current.SourceEntityId.Value,
                        JobStatus.Completed,
                        _authService.CurrentUser?.Username ?? "Yönetici");

                    if (changeRes.IsSuccess)
                    {
                        _toastService.ShowSuccess("Tamamlandı", $"{current.InteractionNumber} iş emri tamamlandı.");
                    }
                    else
                    {
                        _toastService.ShowError("Hata", changeRes.Error ?? "İş emri tamamlanamadı.");
                        return;
                    }
                }
                else
                {
                    var dto = new UpdateCustomerInteractionStatusDto
                    {
                        InteractionId = current.SourceEntityId ?? current.Id,
                        NewStatus = InteractionStatus.Completed,
                        Reason = "Yönetici gündeminden onaylandı ve kapatıldı.",
                        ResolutionNotes = $"Yönetici tarafından sonuçlandırıldı ({DateTime.UtcNow:dd.MM.yyyy HH:mm})."
                    };

                    var res = await _commandService.UpdateStatusAsync(dto);
                    if (res.IsSuccess)
                    {
                        _toastService.ShowSuccess("Sonuçlandırıldı", $"{current.InteractionNumber} tamamlandı.");
                        EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                            current.SourceEntityId ?? current.Id,
                            current.InteractionNumber,
                            current.CustomerId,
                            InteractionChangeType.StatusChanged));
                    }
                    else
                    {
                        _toastService.ShowError("Hata", res.Error ?? "Hata oluştu.");
                        return;
                    }
                }

                CompletedCount++;
                _allAgendaItems.Remove(current);
                AgendaItems.Remove(current);
                UpdateMetrics(GetRoleAndUserScopedItems().ToList());
                SelectedAgendaItem = AgendaItems.FirstOrDefault();
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        [RelayCommand(CanExecute = nameof(CanSnoozeOrMarkSeen))]
        public async Task SnoozeItemAsync(string? daysParam)
        {
            if (SelectedAgendaItem == null || !CanSnoozeOrMarkSeen()) return;
            int days = 1;
            if (int.TryParse(daysParam, out var d) && d > 0) days = d;

            _loadingService.Show();
            try
            {
                var current = SelectedAgendaItem;
                var newDateUtc = DateTime.SpecifyKind(DateTime.UtcNow.AddDays(days), DateTimeKind.Utc);
                string actor = _authService.CurrentUser?.Username ?? "Yönetici";
                string reason = $"Yönetici gündeminden +{days} gün ertelendi.";

                if (current.SourceType == "Interaction")
                {
                    var res = await _commandService.RescheduleAsync(
                        current.SourceEntityId ?? current.Id,
                        newDateUtc,
                        reason);

                    if (res.IsSuccess)
                    {
                        _toastService.ShowSuccess("Ertelendi", $"{current.InteractionNumber} {newDateUtc:dd.MM.yyyy} tarihine ertelendi.");
                        EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                            current.SourceEntityId ?? current.Id,
                            current.InteractionNumber,
                            current.CustomerId,
                            InteractionChangeType.Updated));
                        await LoadAgendaAsync();
                    }
                    else
                    {
                        _toastService.ShowError("Hata", res.Error ?? "Erteleme işlemi başarısız.");
                    }
                }
                else if (current.SourceType == "ServiceJob" && current.SourceEntityId.HasValue)
                {
                    bool isSla = current.InteractionNumber.StartsWith("SLA-", StringComparison.OrdinalIgnoreCase);
                    var res = await _serviceJobCommandService.SnoozeAgendaItemAsync(
                        current.SourceEntityId.Value,
                        newDateUtc,
                        isSla,
                        actor,
                        reason);

                    if (res.IsSuccess)
                    {
                        _toastService.ShowSuccess("Ertelendi", $"{current.InteractionNumber} {newDateUtc:dd.MM.yyyy} tarihine ertelendi.");
                        await LoadAgendaAsync();
                    }
                    else
                    {
                        _toastService.ShowError("Hata", res.Error ?? "İş emri ertelenemedi.");
                    }
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Hata", ex.Message ?? "Erteleme hatası.");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        // @anchor: ia1-manager-agenda-tab-launcher
        [RelayCommand]
        public void NavigateToSource()
        {
            if (SelectedAgendaItem == null) return;
            var current = SelectedAgendaItem;
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();

            if (current.CustomerId.HasValue && current.CustomerId.Value > 0 && launcher is not null)
            {
                launcher.OpenCustomerDetailTab(current.CustomerId.Value, current.CustomerName);
            }
            else if (current.SourceType == "ServiceJob")
            {
                var jobVm = _navigationService.NavigateTo<ServiceJobViewModel>();
                if (current.SourceEntityId.HasValue)
                {
                    jobVm.FocusJobByIdAsync(current.SourceEntityId.Value).SafeFireAndForget("ManagerAgendaViewModel.jobVm.FocusJobByIdAsync");
                }
            }
            else if (launcher is not null)
            {
                launcher.OpenInteractionById(current.Id);
            }
        }

        [RelayCommand(CanExecute = nameof(CanSnoozeOrMarkSeen))]
        public async Task MarkAsSeenAsync()
        {
            if (SelectedAgendaItem == null || !CanSnoozeOrMarkSeen()) return;
            _loadingService.Show();
            try
            {
                var current = SelectedAgendaItem;
                string actor = _authService.CurrentUser?.Username ?? "Yönetici";

                if (current.SourceType == "Interaction")
                {
                    var dto = new UpdateCustomerInteractionStatusDto
                    {
                        InteractionId = current.SourceEntityId ?? current.Id,
                        NewStatus = InteractionStatus.Seen,
                        Reason = "Yönetici tarafından incelendi."
                    };

                    var res = await _commandService.UpdateStatusAsync(dto);
                    if (res.IsSuccess)
                    {
                        _toastService.ShowSuccess("İncelendi", $"{current.InteractionNumber} incelendi olarak işaretlendi.");
                        current.Status = InteractionStatus.Seen;
                        OnPropertyChanged(nameof(SelectedAgendaItem));
                    }
                    else
                    {
                        _toastService.ShowError("Hata", res.Error ?? "İncelendi olarak işaretlenemedi.");
                    }
                }
                else if (current.SourceType == "ServiceJob" && current.SourceEntityId.HasValue)
                {
                    var res = await _serviceJobCommandService.MarkAgendaItemSeenAsync(
                        current.SourceEntityId.Value,
                        actor,
                        $"{current.InteractionNumber} yönetici gündeminden incelendi.");

                    if (res.IsSuccess)
                    {
                        _toastService.ShowSuccess("İncelendi", $"{current.InteractionNumber} incelendi olarak kaydedildi.");
                        current.Status = InteractionStatus.Seen;
                        OnPropertyChanged(nameof(SelectedAgendaItem));
                    }
                    else
                    {
                        _toastService.ShowError("Hata", res.Error ?? "İşlem kaydedilemedi.");
                    }
                }
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnAgenda))]
        public async Task ResolveAgendaAsync()
        {
            await CompleteItemAsync();
        }

        // ===== MÜŞTERİ NOT HATIRLATMALARI (CANLI SENKRON + DEEP-LINK) =====

        private readonly IDisposable? _workstationChangedSubscription;
        private CancellationTokenSource? _remindersDebounceCts;
        private readonly List<CustomerNoteReminderItem> _allCustomerReminders = new();
        private bool _isRemindersBusy;
        private bool _isAgendaDisposed;

        public ObservableCollection<CustomerNoteReminderItem> FilteredCustomerReminders { get; } = new();

        private string _selectedReminderFilter = "Tümü";
        public string SelectedReminderFilter
        {
            get => _selectedReminderFilter;
            set
            {
                if (SetProperty(ref _selectedReminderFilter, value))
                    ApplyCustomerReminderFilter();
            }
        }

        private bool _isCustomerRemindersExpanded = true;
        public bool IsCustomerRemindersExpanded
        {
            get => _isCustomerRemindersExpanded;
            set => SetProperty(ref _isCustomerRemindersExpanded, value);
        }

        private int _overdueCustomerRemindersCount;
        public int OverdueCustomerRemindersCount
        {
            get => _overdueCustomerRemindersCount;
            private set
            {
                if (SetProperty(ref _overdueCustomerRemindersCount, value))
                    OnPropertyChanged(nameof(HasOverdueCustomerReminders));
            }
        }

        private int _todayCustomerRemindersCount;
        public int TodayCustomerRemindersCount
        {
            get => _todayCustomerRemindersCount;
            private set
            {
                if (SetProperty(ref _todayCustomerRemindersCount, value))
                    OnPropertyChanged(nameof(HasTodayCustomerReminders));
            }
        }

        public bool HasOverdueCustomerReminders => OverdueCustomerRemindersCount > 0;
        public bool HasTodayCustomerReminders => TodayCustomerRemindersCount > 0;
        public bool HasNoCustomerReminders => FilteredCustomerReminders.Count == 0;

        private static bool CanViewPrivateCustomerNotes =>
            string.Equals(App.CurrentUser?.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(App.CurrentUser?.Role, "Manager", StringComparison.OrdinalIgnoreCase);

        private bool CanRunReminderAction() => !_isRemindersBusy;

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_isAgendaDisposed) return;
            if (evt.Scope is "Finance" or "Sales" or "CustomerLedger" or "Supplier" or "SupplierRma" or "Purchasing" or "ProjectQuote" or "Quote" or "StandardQuotes" or "StandardQuote")
            {
                _remindersDebounceCts?.Cancel();
                _remindersDebounceCts?.Dispose();
                _remindersDebounceCts = new CancellationTokenSource();
                var sct = _remindersDebounceCts.Token;
                Task.Run(async () =>
                {
                    try
                    {
                        await Task.Delay(200, sct);
                        if (sct.IsCancellationRequested || _isAgendaDisposed) return;
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            LoadUpcomingSupplierDuesAsync().SafeFireAndForget("ManagerAgenda.RefreshSupplierAlerts");
                            LoadMaterialQuoteAlertsAsync().SafeFireAndForget("ManagerAgenda.RefreshMaterialQuoteAlerts");
                        });
                    }
                    catch (OperationCanceledException cancelEx)
                    {
                        Serilog.Log.Debug(cancelEx, "Tedarikçi uyarı yenileme iptal edildi.");
                    }
                }, sct);
                return;
            }
            if (evt.Scope is not ("CustomerNote" or "Customer")) return;

            _remindersDebounceCts?.Cancel();
            _remindersDebounceCts?.Dispose();
            _interactionDebounceCts?.Cancel();
            _interactionDebounceCts?.Dispose();
            _remindersDebounceCts = new CancellationTokenSource();
            var ct = _remindersDebounceCts.Token;

            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(200, ct);
                    if (!ct.IsCancellationRequested)
                        await LoadCustomerRemindersAsync();
                }
                catch (OperationCanceledException)
                {
                    // Yeni olay geldi
                }
            }, ct);
        }

        public async Task LoadCustomerRemindersAsync()
        {
            if (_isAgendaDisposed) return;
            var noteService = _serviceProvider.GetService<ICustomerNoteService>();
            if (noteService is null) return;

            var res = await noteService.GetUpcomingFollowUpsAsync(
                upToUtc: null,
                includeOverdue: true,
                canViewPrivate: CanViewPrivateCustomerNotes,
                maxResults: 100);

            if (res.IsFailure || res.Value is null) return;

            var items = res.Value.Select(dto => new CustomerNoteReminderItem(dto)).ToList();
            var overdueCnt = items.Count(x => x.IsOverdue);
            var todayCnt = items.Count(x => x.IsDueToday);

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                _allCustomerReminders.Clear();
                _allCustomerReminders.AddRange(items);
                OverdueCustomerRemindersCount = overdueCnt;
                TodayCustomerRemindersCount = todayCnt;
                ApplyCustomerReminderFilter();
            });
        }

        private void ApplyCustomerReminderFilter()
        {
            var endOfWeekUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(7), DateTimeKind.Local).ToUniversalTime();
            IEnumerable<CustomerNoteReminderItem> filtered = SelectedReminderFilter switch
            {
                "Geciken" => _allCustomerReminders.Where(x => x.IsOverdue),
                "Bugün" => _allCustomerReminders.Where(x => x.IsDueToday),
                "Bu Hafta" => _allCustomerReminders.Where(x => x.FollowUpAtUtc <= endOfWeekUtc),
                _ => _allCustomerReminders
            };

            FilteredCustomerReminders.Clear();
            foreach (var item in filtered) FilteredCustomerReminders.Add(item);
            OnPropertyChanged(nameof(HasNoCustomerReminders));
        }

        [RelayCommand]
        private void SetReminderFilter(string? filterKey)
        {
            SelectedReminderFilter = string.IsNullOrWhiteSpace(filterKey) ? "Tümü" : filterKey;
        }

        [RelayCommand]
        private void ToggleCustomerRemindersPanel() => IsCustomerRemindersExpanded = !IsCustomerRemindersExpanded;

        [RelayCommand]
        private void ToggleReminderSnoozeMenu(CustomerNoteReminderItem? item)
        {
            if (item is null) return;
            var next = !item.IsSnoozeMenuOpen;
            foreach (var r in FilteredCustomerReminders) r.IsSnoozeMenuOpen = false;
            item.IsSnoozeMenuOpen = next;
        }

        [RelayCommand(CanExecute = nameof(CanRunReminderAction))]
        private async Task CompleteCustomerReminderAsync(CustomerNoteReminderItem? item)
        {
            if (item is null || _isRemindersBusy) return;
            var noteService = _serviceProvider.GetService<ICustomerNoteService>();
            if (noteService is null) return;

            _isRemindersBusy = true;
            NotifyReminderCommandsChanged();
            try
            {
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var res = await noteService.ToggleFollowUpCompletedAsync(item.NoteId, actor);
                if (res.IsFailure)
                {
                    _toastService.ShowError("Hata", res.Error);
                    return;
                }

                await LoadCustomerRemindersAsync();
                _toastService.ShowSuccess("Hatırlatma Tamamlandı", $"{item.CustomerName} hatırlatması kapatıldı.");
            }
            finally
            {
                _isRemindersBusy = false;
                NotifyReminderCommandsChanged();
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunReminderAction))]
        private async Task SnoozeReminderTomorrowAsync(CustomerNoteReminderItem? item)
        {
            if (item is null) return;
            var tomorrowUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(1).AddHours(10), DateTimeKind.Local).ToUniversalTime();
            await SnoozeReminderCoreAsync(item, tomorrowUtc, "Yarın 10:00");
        }

        [RelayCommand(CanExecute = nameof(CanRunReminderAction))]
        private async Task SnoozeReminderThreeDaysAsync(CustomerNoteReminderItem? item)
        {
            if (item is null) return;
            var targetUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(3).AddHours(10), DateTimeKind.Local).ToUniversalTime();
            await SnoozeReminderCoreAsync(item, targetUtc, "+3 Gün");
        }

        [RelayCommand(CanExecute = nameof(CanRunReminderAction))]
        private async Task SnoozeReminderOneWeekAsync(CustomerNoteReminderItem? item)
        {
            if (item is null) return;
            var targetUtc = DateTime.SpecifyKind(DateTime.Today.AddDays(7).AddHours(10), DateTimeKind.Local).ToUniversalTime();
            await SnoozeReminderCoreAsync(item, targetUtc, "+1 Hafta");
        }

        private async Task SnoozeReminderCoreAsync(CustomerNoteReminderItem item, DateTime newFollowUpUtc, string label)
        {
            if (_isRemindersBusy) return;
            var noteService = _serviceProvider.GetService<ICustomerNoteService>();
            if (noteService is null) return;

            _isRemindersBusy = true;
            NotifyReminderCommandsChanged();
            try
            {
                item.IsSnoozeMenuOpen = false;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var res = await noteService.SnoozeFollowUpAsync(item.NoteId, newFollowUpUtc, actor);
                if (res.IsFailure)
                {
                    _toastService.ShowError("Hata", res.Error);
                    return;
                }

                await LoadCustomerRemindersAsync();
                _toastService.ShowSuccess("Hatırlatma Ertelendi", $"{item.CustomerName} -> {label}");
            }
            finally
            {
                _isRemindersBusy = false;
                NotifyReminderCommandsChanged();
            }
        }

        [RelayCommand]
        private void OpenCustomerReminderNotes(CustomerNoteReminderItem? item)
        {
            if (item is null) return;
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            launcher?.OpenCustomerDetailTab(item.CustomerId, item.CustomerName, "Notes");
        }

        private void NotifyReminderCommandsChanged()
        {
            CompleteCustomerReminderCommand.NotifyCanExecuteChanged();
            SnoozeReminderTomorrowCommand.NotifyCanExecuteChanged();
            SnoozeReminderThreeDaysCommand.NotifyCanExecuteChanged();
            SnoozeReminderOneWeekCommand.NotifyCanExecuteChanged();
        }

        public ObservableCollection<KamatekCrm.ApplicationCore.DTOs.Quotes.MaterialReservationAlertDto> MaterialReservationAlerts { get; } = [];
        public ObservableCollection<KamatekCrm.ApplicationCore.DTOs.Quotes.MaterialCustodyAlertDto> MaterialCustodyAlerts { get; } = [];

        private int _materialExpiredReservationCount;
        public int MaterialExpiredReservationCount
        {
            get => _materialExpiredReservationCount;
            private set => SetProperty(ref _materialExpiredReservationCount, value);
        }

        private int _materialExpiringSoonReservationCount;
        public int MaterialExpiringSoonReservationCount
        {
            get => _materialExpiringSoonReservationCount;
            private set => SetProperty(ref _materialExpiringSoonReservationCount, value);
        }

        private int _materialLongWaitingCustodyCount;
        public int MaterialLongWaitingCustodyCount
        {
            get => _materialLongWaitingCustodyCount;
            private set => SetProperty(ref _materialLongWaitingCustodyCount, value);
        }

        public bool HasMaterialQuoteAlerts => MaterialReservationAlerts.Count > 0 || MaterialCustodyAlerts.Count > 0;

        public async Task LoadMaterialQuoteAlertsAsync()
        {
            var readService = _serviceProvider.GetService<IStandardQuoteReadService>();
            if (readService is null) return;
            var res = await readService.GetReservationAndCustodyAlertsAsync(expiringWithinHours: 48, custodyMinDays: 7, take: 20);
            if (res.IsFailure || res.Value is null) return;

            MaterialReservationAlerts.Clear();
            foreach (var r in res.Value.ExpiringOrExpiredReservations)
                MaterialReservationAlerts.Add(r);

            MaterialCustodyAlerts.Clear();
            foreach (var c in res.Value.LongWaitingCustodies)
                MaterialCustodyAlerts.Add(c);

            MaterialExpiredReservationCount = res.Value.ExpiredReservationCount;
            MaterialExpiringSoonReservationCount = res.Value.ExpiringSoonReservationCount;
            MaterialLongWaitingCustodyCount = res.Value.LongWaitingCustodyCount;
            OnPropertyChanged(nameof(HasMaterialQuoteAlerts));
        }

        [RelayCommand]
        private async Task OpenMaterialQuoteAsync(int quoteId)
        {
            if (quoteId <= 0) return;
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is not null)
                await launcher.OpenMaterialQuoteTabAsync(quoteId);
        }

        public void Dispose()
        {
            if (_isAgendaDisposed) return;
            _isAgendaDisposed = true;
            _interactionChangedSubscription?.Dispose();
            _workstationChangedSubscription?.Dispose();
            _remindersDebounceCts?.Cancel();
            _remindersDebounceCts?.Dispose();
            _interactionDebounceCts?.Cancel();
            _interactionDebounceCts?.Dispose();
        }
    }
}
