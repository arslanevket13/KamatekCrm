using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Events;
using KamatekCrm.Helpers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Views;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public enum InteractionViewMode
    {
        Feed,
        Daily,
        Weekly,
        Monthly
    }

    public enum InteractionFolder
    {
        Today,
        Overdue,
        Blocked,
        BallInCourtUs,
        BallInCourtCustomer,
        BallInCourtManager,
        AssignedToMe,
        Completed,
        All
    }

    public class CalendarDayItemViewModel : ViewModelBase
    {
        private static readonly CultureInfo TrCulture = CultureInfo.GetCultureInfo("tr-TR");
        public DateTime Date { get; set; }
        public int DayNumber => Date.Day;
        public string ShortDayName => Date.ToString("ddd", TrCulture);
        public bool IsCurrentMonth { get; set; }
        public bool IsToday { get; set; }
        
        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private int _interactionCount;
        public int InteractionCount
        {
            get => _interactionCount;
            set
            {
                if (SetProperty(ref _interactionCount, value))
                {
                    OnPropertyChanged(nameof(HasInteractions));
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

        public bool HasInteractions => InteractionCount > 0;
        public bool HasOverdue => OverdueCount > 0;
    }

    public partial class CustomerInteractionsViewModel : ViewModelBase, IDisposable
    {
        private readonly ICustomerInteractionReadService _readService;
        private readonly ICustomerInteractionCommandService _commandService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IServiceProvider _serviceProvider;
        private readonly IAuthService _authService;
        private readonly IUserAppService _userAppService;
        private readonly IActivityTimelineService? _timelineService;
        private readonly ISmartAlertEngine? _alertEngine;
        private readonly DebouncedSearchController _searchDebouncer = new(220);

        private InteractionViewMode _viewMode = InteractionViewMode.Feed;
        private InteractionFolder _activeFolder = InteractionFolder.All;
        private string _activeKpiFilter = string.Empty;
        private string _searchText = string.Empty;
        private string _selectedSortMode = "SLA Aciliyeti";
        private bool _isMonthCalendarOpen;
        private bool _suppressAssignedUserSync;
        private UserListItemDto? _drawerAssignedUser;
        private string _activeDrawerCategory = "Fiyat";
        private string _activeDrawerFollowUpOption = "+30dk";
        private bool _isSavingDrawer;
        private CustomerInteractionDto? _selectedInteraction;
        private UserListItemDto? _selectedAssignedUser;

        // Actionable MicroKpiChip Counts
        private int _todayCallCount;
        private int _pendingDiscoveryCount;
        private int _unansweredQuote48hCount;
        private int _riskCount;

        // InspectorDrawer + Immutable Timeline State
        private bool _isInspectorOpen;
        private string _selectedCustomerAddress = "Adres kaydı bulunmuyor";
        private string _quickTimelineNote = string.Empty;
        public ObservableCollection<ActivityTimelineEntryDto> TimelineEntries { get; } = new();

        // Mini Calendar State
        private DateTime _currentCalendarMonth = DateTime.UtcNow;
        private CalendarDayItemViewModel? _selectedCalendarDay;
        private DateTime? _selectedCalendarDate;

        // Drawer State
        private bool _isDrawerOpen;
        private InteractionDirection _drawerDirection = InteractionDirection.InboundRequest;
        private InteractionRequestType _drawerRequestType = InteractionRequestType.PriceQuote;
        private InteractionPriority _drawerPriority = InteractionPriority.Normal;
        private BallInCourtStatus _drawerBallInCourt = BallInCourtStatus.Us;
        private string _drawerCallerPhone = string.Empty;
        private string _drawerCallerName = string.Empty;
        private string _drawerSubject = string.Empty;
        private string _drawerNotes = string.Empty;
        private string _drawerValidationError = string.Empty;
        private DateTime? _drawerFollowUpDate;
        private int? _drawerSelectedCustomerId;
        private string? _drawerSelectedCustomerName;
        private CallerContextDto? _drawerCallerContext;
        private bool _isLoadingDrawerContext;
        private string _drawerNewChecklistText = string.Empty;
        private CancellationTokenSource? _drawerLookupCts;

        // Right Panel Case Book State
        private string _newChecklistTitle = string.Empty;
        private string _newThreadNoteContent = string.Empty;
        private ThreadEntryType _selectedThreadEntryType = ThreadEntryType.Note;

        // Collections
        public ObservableCollection<CustomerInteractionDto> Interactions { get; } = new ObservableCollection<CustomerInteractionDto>();
        public ObservableCollection<CalendarDayItemViewModel> CalendarDays { get; } = new ObservableCollection<CalendarDayItemViewModel>();
        public ObservableCollection<CalendarDayItemViewModel> WeekStripDays { get; } = new ObservableCollection<CalendarDayItemViewModel>();
        public ObservableCollection<UserListItemDto> Users { get; } = new ObservableCollection<UserListItemDto>();
        public ObservableCollection<InteractionChecklistItem> RightPanelChecklist { get; } = new ObservableCollection<InteractionChecklistItem>();
        public ObservableCollection<InteractionThreadEntry> RightPanelThread { get; } = new ObservableCollection<InteractionThreadEntry>();
        public ObservableCollection<string> DrawerChecklistItems { get; } = new ObservableCollection<string>();
        public string[] SortOptions { get; } = { "SLA Aciliyeti", "En Yeni", "Takip Saati" };

        [RelayCommand]
        public void SetViewMode(string mode)
        {
            if (Enum.TryParse<InteractionViewMode>(mode, out var m))
            {
                ViewMode = m;
            }
        }

        [RelayCommand]
        public async Task SelectFolderAsync(string folder)
        {
            if (!Enum.TryParse<InteractionFolder>(folder, out var f)) return;

            _activeKpiFilter = string.Empty;
            _selectedCalendarDate = null;
            if (_selectedCalendarDay != null)
            {
                _selectedCalendarDay.IsSelected = false;
                _selectedCalendarDay = null;
            }
            foreach (var wd in WeekStripDays) wd.IsSelected = false;
            _activeFolder = f;

            NotifyFolderAndFilterFlags();

            await LoadInteractionsAsync();
        }

        public bool HasInteractions => Interactions.Count > 0;
        public bool HasChecklistItems => RightPanelChecklist.Count > 0;
        public bool HasCustomerOpenBalance => CustomerOpenBalance != 0m;
        public string StreamCountText => $"{Interactions.Count} kayıt";
        public string StreamTitle
        {
            get
            {
                if (SelectedCalendarDate.HasValue)
                    return $"{SelectedCalendarDate.Value:dd.MM.yyyy} Vakaları";
                if (!string.IsNullOrEmpty(ActiveKpiFilter))
                {
                    return ActiveKpiFilter switch
                    {
                        "CriticalPriority" => "Kritik Vakalar",
                        "Blocked" => "Blokeli Vakalar",
                        "TodayCall" => "Bugün Randevu & Takip",
                        "UnansweredQuote48h" => "48s Yanıtsız Teklifler",
                        _ => "Filtrelenen Vakalar"
                    };
                }
                return ActiveFolder switch
                {
                    InteractionFolder.Today => "Bugün",
                    InteractionFolder.Overdue => "Gecikenler",
                    InteractionFolder.Blocked => "Blokeli Vakalar",
                    InteractionFolder.BallInCourtUs => "Ekip İşleminde",
                    InteractionFolder.BallInCourtCustomer => "Müşteri Dönüşü",
                    InteractionFolder.BallInCourtManager => "Yönetici Onayında",
                    InteractionFolder.AssignedToMe => "Bana Atanan",
                    InteractionFolder.Completed => "Tamamlananlar",
                    _ => "Tüm Vakalar"
                };
            }
        }

        public string SelectedSortMode
        {
            get => _selectedSortMode;
            set
            {
                if (SetProperty(ref _selectedSortMode, value))
                {
                    LoadInteractionsAsync().SafeFireAndForget("CustomerInteractionsViewModel.SortChanged");
                }
            }
        }

        public bool IsMonthCalendarOpen
        {
            get => _isMonthCalendarOpen;
            set
            {
                if (SetProperty(ref _isMonthCalendarOpen, value))
                {
                    OnPropertyChanged(nameof(MonthCalendarToggleLabel));
                }
            }
        }

        public string MonthCalendarToggleLabel => IsMonthCalendarOpen ? "Kapat" : "Ay Takvimi";

        [RelayCommand]
        private void ToggleMonthCalendar() => IsMonthCalendarOpen = !IsMonthCalendarOpen;

        private int _countToday;
        public int CountToday { get => _countToday; set => SetProperty(ref _countToday, value); }

        private int _countOverdue;
        public int CountOverdue
        {
            get => _countOverdue;
            set { if (SetProperty(ref _countOverdue, value)) OnPropertyChanged(nameof(HasCountOverdue)); }
        }
        public bool HasCountOverdue => CountOverdue > 0;

        private int _countBlocked;
        public int CountBlocked
        {
            get => _countBlocked;
            set
            {
                if (SetProperty(ref _countBlocked, value))
                {
                    OnPropertyChanged(nameof(HasCountBlocked));
                    OnPropertyChanged(nameof(BlockedCasesCount));
                }
            }
        }
        public bool HasCountBlocked => CountBlocked > 0;

        private int _criticalPriorityCount;
        public int CriticalPriorityCount
        {
            get => _criticalPriorityCount;
            set { if (SetProperty(ref _criticalPriorityCount, value)) OnPropertyChanged(nameof(HasCriticalPriority)); }
        }
        public bool HasCriticalPriority => CriticalPriorityCount > 0;

        private int _countBallInCourtUs;
        public int CountBallInCourtUs { get => _countBallInCourtUs; set => SetProperty(ref _countBallInCourtUs, value); }

        private int _countBallInCourtCustomer;
        public int CountBallInCourtCustomer { get => _countBallInCourtCustomer; set => SetProperty(ref _countBallInCourtCustomer, value); }

        private int _countBallInCourtManager;
        public int CountBallInCourtManager
        {
            get => _countBallInCourtManager;
            set { if (SetProperty(ref _countBallInCourtManager, value)) OnPropertyChanged(nameof(HasCountManager)); }
        }
        public bool HasCountManager => CountBallInCourtManager > 0;

        public bool IsFolderToday => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.Today;
        public bool IsFolderOverdue => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.Overdue;
        public bool IsFolderBlocked => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.Blocked;
        public bool IsFolderUs => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.BallInCourtUs;
        public bool IsFolderCustomer => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.BallInCourtCustomer;
        public bool IsFolderManager => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.BallInCourtManager;
        public bool IsFolderAssignedToMe => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.AssignedToMe;
        public bool IsFolderCompleted => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.Completed;
        public bool IsFolderAll => string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.All;

        private void NotifyFolderAndFilterFlags()
        {
            OnPropertyChanged(nameof(ActiveFolder));
            OnPropertyChanged(nameof(ActiveKpiFilter));
            OnPropertyChanged(nameof(SelectedCalendarDate));
            OnPropertyChanged(nameof(HasActiveFilters));
            OnPropertyChanged(nameof(StreamTitle));
            OnPropertyChanged(nameof(IsFolderToday));
            OnPropertyChanged(nameof(IsFolderOverdue));
            OnPropertyChanged(nameof(IsFolderBlocked));
            OnPropertyChanged(nameof(IsFolderUs));
            OnPropertyChanged(nameof(IsFolderCustomer));
            OnPropertyChanged(nameof(IsFolderManager));
            OnPropertyChanged(nameof(IsFolderAssignedToMe));
            OnPropertyChanged(nameof(IsFolderCompleted));
            OnPropertyChanged(nameof(IsFolderAll));
            OnPropertyChanged(nameof(IsCriticalChipActive));
            OnPropertyChanged(nameof(IsBlockedChipActive));
            OnPropertyChanged(nameof(IsTodayCallChipActive));
            OnPropertyChanged(nameof(IsPendingDiscoveryChipActive));
            OnPropertyChanged(nameof(IsUnansweredQuote48hChipActive));
            OnPropertyChanged(nameof(IsRiskChipActive));
        }

        private int _countAssignedToMe;
        public int CountAssignedToMe { get => _countAssignedToMe; set => SetProperty(ref _countAssignedToMe, value); }

        private int _countCompleted;
        public int CountCompleted { get => _countCompleted; set => SetProperty(ref _countCompleted, value); }

        private int _countAll;
        public int CountAll { get => _countAll; set => SetProperty(ref _countAll, value); }

        // Properties
        public InteractionViewMode ViewMode
        {
            get => _viewMode;
            set
            {
                if (SetProperty(ref _viewMode, value))
                {
                    OnPropertyChanged(nameof(IsFeedView));
                    OnPropertyChanged(nameof(IsDailyView));
                    OnPropertyChanged(nameof(IsWeeklyView));
                    OnPropertyChanged(nameof(IsMonthlyView));
                }
            }
        }

        public bool IsFeedView => ViewMode == InteractionViewMode.Feed;
        public bool IsDailyView => ViewMode == InteractionViewMode.Daily;
        public bool IsWeeklyView => ViewMode == InteractionViewMode.Weekly;
        public bool IsMonthlyView => ViewMode == InteractionViewMode.Monthly;

        public InteractionFolder ActiveFolder
        {
            get => _activeFolder;
            set
            {
                if (SetProperty(ref _activeFolder, value))
                {
                    _selectedCalendarDate = null;
                    if (_selectedCalendarDay != null)
                    {
                        _selectedCalendarDay.IsSelected = false;
                        _selectedCalendarDay = null;
                    }
                    OnPropertyChanged(nameof(SelectedCalendarDate));
                    LoadInteractionsAsync().SafeFireAndForget("CustomerInteractionsViewModel.ActiveFolderChanged");
                }
            }
        }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    OnPropertyChanged(nameof(HasSearchText));
                    OnPropertyChanged(nameof(HasActiveFilters));
                    _searchDebouncer.TriggerAsync(async _ => await LoadInteractionsAsync())
                        .SafeFireAndForget("CustomerInteractionsViewModel.SearchDebounced");
                }
            }
        }

        public bool HasSearchText => !string.IsNullOrWhiteSpace(SearchText);
        public bool HasActiveFilters =>
            !string.IsNullOrWhiteSpace(SearchText) ||
            !string.IsNullOrEmpty(ActiveKpiFilter) ||
            SelectedCalendarDate.HasValue ||
            ActiveFolder != InteractionFolder.All;

        public string ActiveDrawerCategory
        {
            get => _activeDrawerCategory;
            set
            {
                if (SetProperty(ref _activeDrawerCategory, value))
                {
                    OnPropertyChanged(nameof(IsDrawerCatPrice));
                    OnPropertyChanged(nameof(IsDrawerCatDiscovery));
                    OnPropertyChanged(nameof(IsDrawerCatService));
                    OnPropertyChanged(nameof(IsDrawerCatManager));
                    OnPropertyChanged(nameof(IsDrawerCatComplaint));
                    OnPropertyChanged(nameof(IsDrawerCatCallBack));
                }
            }
        }

        public string ActiveDrawerFollowUpOption
        {
            get => _activeDrawerFollowUpOption;
            set
            {
                if (SetProperty(ref _activeDrawerFollowUpOption, value))
                {
                    OnPropertyChanged(nameof(IsDrawerFollow30m));
                    OnPropertyChanged(nameof(IsDrawerFollow2h));
                    OnPropertyChanged(nameof(IsDrawerFollowTomorrow));
                    OnPropertyChanged(nameof(IsDrawerFollowIn2Days));
                }
            }
        }

        public bool IsDrawerDirInbound => DrawerDirection == InteractionDirection.InboundRequest;
        public bool IsDrawerDirOutbound => DrawerDirection == InteractionDirection.OutboundInfoRequest;
        public bool IsDrawerDirInternal => DrawerDirection == InteractionDirection.InternalNote;

        public bool IsDrawerCatPrice => ActiveDrawerCategory == "Fiyat";
        public bool IsDrawerCatDiscovery => ActiveDrawerCategory == "Keşif";
        public bool IsDrawerCatService => ActiveDrawerCategory == "Servis";
        public bool IsDrawerCatManager => ActiveDrawerCategory == "Yönetici" || ActiveDrawerCategory == "Patron";
        public bool IsDrawerCatComplaint => ActiveDrawerCategory == "Şikâyet";
        public bool IsDrawerCatCallBack => ActiveDrawerCategory == "Geri Ara";

        public bool IsDrawerPriorityNormal => DrawerPriority == InteractionPriority.Normal || DrawerPriority == InteractionPriority.Low;
        public bool IsDrawerPriorityHigh => DrawerPriority == InteractionPriority.High;
        public bool IsDrawerPriorityCritical => DrawerPriority == InteractionPriority.Critical;

        public bool IsDrawerBallUs => DrawerBallInCourt == BallInCourtStatus.Us;
        public bool IsDrawerBallCustomer => DrawerBallInCourt == BallInCourtStatus.Customer;
        public bool IsDrawerBallManager => DrawerBallInCourt == BallInCourtStatus.Manager;

        public bool IsDrawerFollow30m => ActiveDrawerFollowUpOption == "+30dk";
        public bool IsDrawerFollow2h => ActiveDrawerFollowUpOption == "+2saat";
        public bool IsDrawerFollowTomorrow => ActiveDrawerFollowUpOption == "Yarın 09:30";
        public bool IsDrawerFollowIn2Days => ActiveDrawerFollowUpOption == "2 Gün Sonra";

        public UserListItemDto? DrawerAssignedUser
        {
            get => _drawerAssignedUser;
            set => SetProperty(ref _drawerAssignedUser, value);
        }

        public string DrawerFollowUpPreview => DrawerFollowUpDate.HasValue
            ? $"Takip: {DrawerFollowUpDate.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
            : "Takip tarihi seçilmedi";

        [RelayCommand]
        public void ClearSearch()
        {
            SearchText = string.Empty;
        }

        [RelayCommand]
        public async Task ClearAllFiltersAsync()
        {
            _searchText = string.Empty;
            _activeKpiFilter = string.Empty;
            _selectedCalendarDate = null;
            if (_selectedCalendarDay != null) { _selectedCalendarDay.IsSelected = false; _selectedCalendarDay = null; }
            foreach (var wd in WeekStripDays) wd.IsSelected = false;
            _activeFolder = InteractionFolder.All;
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(HasSearchText));
            NotifyFolderAndFilterFlags();
            await LoadInteractionsAsync();
        }

        public int TodayCallCount { get => _todayCallCount; set => SetProperty(ref _todayCallCount, value); }
        public int PendingDiscoveryCount { get => _pendingDiscoveryCount; set => SetProperty(ref _pendingDiscoveryCount, value); }
        public int UnansweredQuote48hCount { get => _unansweredQuote48hCount; set => SetProperty(ref _unansweredQuote48hCount, value); }
        public int RiskCount { get => _riskCount; set => SetProperty(ref _riskCount, value); }

        public string ActiveKpiFilter
        {
            get => _activeKpiFilter;
            set
            {
                if (SetProperty(ref _activeKpiFilter, value))
                {
                    NotifyFolderAndFilterFlags();
                }
            }
        }

        public bool IsCriticalChipActive => ActiveKpiFilter == "CriticalPriority";
        public bool IsBlockedChipActive => ActiveKpiFilter == "Blocked";
        public bool IsTodayCallChipActive => ActiveKpiFilter == "TodayCall";
        public bool IsPendingDiscoveryChipActive => ActiveKpiFilter == "PendingDiscovery";
        public bool IsUnansweredQuote48hChipActive => ActiveKpiFilter == "UnansweredQuote48h";
        public bool IsRiskChipActive => ActiveKpiFilter == "Risk";

        public bool IsInspectorOpen
        {
            get => _isInspectorOpen;
            set => SetProperty(ref _isInspectorOpen, value);
        }

        public string InspectorTitle => SelectedInteraction?.CallerName ?? "Vaka Özeti";
        public string InspectorSubtitle => SelectedInteraction != null
            ? $"{SelectedInteraction.InteractionNumber} • {SelectedInteraction.CallerPhone}"
            : string.Empty;

        public string SelectedCustomerAddress
        {
            get => _selectedCustomerAddress;
            set => SetProperty(ref _selectedCustomerAddress, value);
        }

        public string QuickTimelineNote
        {
            get => _quickTimelineNote;
            set
            {
                if (SetProperty(ref _quickTimelineNote, value))
                {
                    AddTimelineNoteCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public CustomerInteractionDto? SelectedInteraction
        {
            get => _selectedInteraction;
            set
            {
                if (SetProperty(ref _selectedInteraction, value))
                {
                    OnPropertyChanged(nameof(HasSelectedInteraction));
                    if (value != null)
                        IsComposerMode = false;
                    OnPropertyChanged(nameof(ShowSelectedInteractionWorkspace));
                    OnSelectedInteractionChangedForC2(value);
                    ExportSelectedInteractionPdfCommand.NotifyCanExecuteChanged();
                    OnPropertyChanged(nameof(InspectorTitle));
                    OnPropertyChanged(nameof(InspectorSubtitle));
                    OnPropertyChanged(nameof(IsSelectedBallUs));
                    OnPropertyChanged(nameof(IsSelectedBallCustomer));
                    OnPropertyChanged(nameof(IsSelectedBallManager));
                    IsInspectorOpen = value != null;
                    CompleteInteractionCommand.NotifyCanExecuteChanged();
                    ConvertToQuoteCommand.NotifyCanExecuteChanged();
                    ConvertToServiceJobCommand.NotifyCanExecuteChanged();
                    ConvertToFaultTicketCommand.NotifyCanExecuteChanged();
                    AddTimelineNoteCommand.NotifyCanExecuteChanged();
                    MarkAsBlockedCommand.NotifyCanExecuteChanged();
                    LinkToExistingJobCommand.NotifyCanExecuteChanged();
                    QuickSetReminderCommand.NotifyCanExecuteChanged();
                    EscalateToManagerCommand.NotifyCanExecuteChanged();
                    ToggleEscalationPopoverCommand.NotifyCanExecuteChanged();
                    ToggleClosurePopoverCommand.NotifyCanExecuteChanged();
                    ToggleConvertMenuCommand.NotifyCanExecuteChanged();
                    ToggleOutcomePopoverCommand.NotifyCanExecuteChanged();
                    ToggleSnoozePopoverCommand.NotifyCanExecuteChanged();
                    CopyCallerPhoneCommand.NotifyCanExecuteChanged();
                    ApplyCallOutcomeCommand.NotifyCanExecuteChanged();
                    IsEscalationPopoverOpen = false;
                    IsClosurePopoverOpen = false;
                    IsConvertMenuOpen = false;
                    IsOutcomePopoverOpen = false;
                    IsSnoozePopoverOpen = false;
                    PopulateRightPanel();
                    if (IsCustomerMemoryOpen)
                    {
                        RefreshCustomerMemoryAsync(value).SafeFireAndForget("CustomerInteractions.RefreshCustomerMemory");
                    }
                }
            }
        }

        public bool HasSelectedInteraction => SelectedInteraction != null;
        public bool IsSelectedBallUs => SelectedInteraction?.BallInCourt == BallInCourtStatus.Us;
        public bool IsSelectedBallCustomer => SelectedInteraction?.BallInCourt == BallInCourtStatus.Customer;
        public bool IsSelectedBallManager => SelectedInteraction?.BallInCourt == BallInCourtStatus.Manager;

        private bool _isEscalationPopoverOpen;
        public bool IsEscalationPopoverOpen
        {
            get => _isEscalationPopoverOpen;
            set => SetProperty(ref _isEscalationPopoverOpen, value);
        }

        private bool _isClosurePopoverOpen;
        public bool IsClosurePopoverOpen
        {
            get => _isClosurePopoverOpen;
            set => SetProperty(ref _isClosurePopoverOpen, value);
        }

        private bool _isConvertMenuOpen;
        public bool IsConvertMenuOpen
        {
            get => _isConvertMenuOpen;
            set => SetProperty(ref _isConvertMenuOpen, value);
        }

        private bool _isOutcomePopoverOpen;
        public bool IsOutcomePopoverOpen
        {
            get => _isOutcomePopoverOpen;
            set => SetProperty(ref _isOutcomePopoverOpen, value);
        }

        private bool _isSnoozePopoverOpen;
        public bool IsSnoozePopoverOpen
        {
            get => _isSnoozePopoverOpen;
            set => SetProperty(ref _isSnoozePopoverOpen, value);
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedCaseAction))]
        public void ToggleConvertMenu()
        {
            IsEscalationPopoverOpen = false;
            IsClosurePopoverOpen = false;
            IsConvertMenuOpen = !IsConvertMenuOpen;
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public void ToggleOutcomePopover()
        {
            IsSnoozePopoverOpen = false;
            IsOutcomePopoverOpen = !IsOutcomePopoverOpen;
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public void ToggleSnoozePopover()
        {
            IsOutcomePopoverOpen = false;
            IsSnoozePopoverOpen = !IsSnoozePopoverOpen;
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedCaseAction))]
        public void CopyCallerPhone()
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(SelectedInteraction.CallerPhone) || SelectedInteraction.CallerPhone == "-")
                return;
            try
            {
                Clipboard.SetText(SelectedInteraction.CallerPhone);
                _toastService.ShowInfo($"Telefon panoya kopyalandı: {SelectedInteraction.CallerPhone}");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Telefon kopyalanamadı.");
            }
        }

        [RelayCommand]
        public void SelectNextInteraction()
        {
            if (Interactions.Count == 0) return;
            if (SelectedInteraction == null)
            {
                SelectedInteraction = Interactions[0];
                return;
            }
            var idx = Interactions.IndexOf(SelectedInteraction);
            if (idx >= 0 && idx + 1 < Interactions.Count)
                SelectedInteraction = Interactions[idx + 1];
        }

        [RelayCommand]
        public void SelectPreviousInteraction()
        {
            if (Interactions.Count == 0) return;
            if (SelectedInteraction == null)
            {
                SelectedInteraction = Interactions[0];
                return;
            }
            var idx = Interactions.IndexOf(SelectedInteraction);
            if (idx > 0)
                SelectedInteraction = Interactions[idx - 1];
        }

        [RelayCommand]
        public async Task OpenExistingCallerCaseAsync()
        {
            var existingId = DrawerCallerContext?.LatestOpenInteractionId;
            if (!existingId.HasValue || existingId.Value <= 0) return;

            CloseDrawer();
            var inList = Interactions.FirstOrDefault(x => x.Id == existingId.Value);
            if (inList != null)
            {
                SelectedInteraction = inList;
                return;
            }

            try
            {
                var fetched = await _readService.GetByIdAsync(existingId.Value);
                if (fetched.IsSuccess && fetched.Value != null)
                {
                    SelectedInteraction = fetched.Value;
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Mevcut vaka açılamadı.");
            }
        }

        public UserListItemDto? SelectedAssignedUser
        {
            get => _selectedAssignedUser;
            set
            {
                if (SetProperty(ref _selectedAssignedUser, value))
                {
                    if (!_suppressAssignedUserSync && value != null && SelectedInteraction != null && SelectedInteraction.AssignedUserId != value.Id)
                    {
                        ReassignUserAsync(value).SafeFireAndForget("CustomerInteractionsViewModel.ReassignSelectedUser");
                    }
                }
            }
        }

        // Mini Calendar properties
        public string CalendarMonthTitle => _currentCalendarMonth.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("tr-TR")).ToUpper(CultureInfo.GetCultureInfo("tr-TR"));

        public DateTime? SelectedCalendarDate
        {
            get => _selectedCalendarDate;
            set => SetProperty(ref _selectedCalendarDate, value);
        }

        // Slide-Over Drawer Properties
        public bool IsDrawerOpen
        {
            get => _isDrawerOpen;
            set => SetProperty(ref _isDrawerOpen, value);
        }

        public InteractionDirection DrawerDirection
        {
            get => _drawerDirection;
            set
            {
                if (SetProperty(ref _drawerDirection, value))
                {
                    OnPropertyChanged(nameof(IsDrawerDirInbound));
                    OnPropertyChanged(nameof(IsDrawerDirOutbound));
                    OnPropertyChanged(nameof(IsDrawerDirInternal));
                }
            }
        }

        public InteractionRequestType DrawerRequestType
        {
            get => _drawerRequestType;
            set => SetProperty(ref _drawerRequestType, value);
        }

        public InteractionPriority DrawerPriority
        {
            get => _drawerPriority;
            set
            {
                if (SetProperty(ref _drawerPriority, value))
                {
                    OnPropertyChanged(nameof(IsDrawerPriorityNormal));
                    OnPropertyChanged(nameof(IsDrawerPriorityHigh));
                    OnPropertyChanged(nameof(IsDrawerPriorityCritical));
                }
            }
        }

        public BallInCourtStatus DrawerBallInCourt
        {
            get => _drawerBallInCourt;
            set
            {
                if (SetProperty(ref _drawerBallInCourt, value))
                {
                    OnPropertyChanged(nameof(IsDrawerBallUs));
                    OnPropertyChanged(nameof(IsDrawerBallCustomer));
                    OnPropertyChanged(nameof(IsDrawerBallManager));
                }
            }
        }

        public string DrawerCallerPhone
        {
            get => _drawerCallerPhone;
            set
            {
                if (SetProperty(ref _drawerCallerPhone, value))
                {
                    DebouncedLookupCallerContext();
                }
            }
        }

        public string DrawerCallerName
        {
            get => _drawerCallerName;
            set => SetProperty(ref _drawerCallerName, value);
        }

        public string DrawerSubject
        {
            get => _drawerSubject;
            set => SetProperty(ref _drawerSubject, value);
        }

        public string DrawerNotes
        {
            get => _drawerNotes;
            set => SetProperty(ref _drawerNotes, value);
        }

        public DateTime? DrawerFollowUpDate
        {
            get => _drawerFollowUpDate;
            set => SetProperty(ref _drawerFollowUpDate, value);
        }

        public int? DrawerSelectedCustomerId
        {
            get => _drawerSelectedCustomerId;
            set => SetProperty(ref _drawerSelectedCustomerId, value);
        }

        public string? DrawerSelectedCustomerName
        {
            get => _drawerSelectedCustomerName;
            set => SetProperty(ref _drawerSelectedCustomerName, value);
        }

        public CallerContextDto? DrawerCallerContext
        {
            get => _drawerCallerContext;
            set
            {
                if (SetProperty(ref _drawerCallerContext, value))
                {
                    OnPropertyChanged(nameof(HasDrawerCallerContext));
                }
            }
        }

        public bool HasDrawerCallerContext => DrawerCallerContext != null;

        public bool IsLoadingDrawerContext
        {
            get => _isLoadingDrawerContext;
            set => SetProperty(ref _isLoadingDrawerContext, value);
        }

        public string DrawerNewChecklistText
        {
            get => _drawerNewChecklistText;
            set => SetProperty(ref _drawerNewChecklistText, value);
        }

        // Right Panel Case Book Properties
        public string NewChecklistTitle
        {
            get => _newChecklistTitle;
            set => SetProperty(ref _newChecklistTitle, value);
        }

        public string NewThreadNoteContent
        {
            get => _newThreadNoteContent;
            set => SetProperty(ref _newThreadNoteContent, value);
        }

        public ThreadEntryType SelectedThreadEntryType
        {
            get => _selectedThreadEntryType;
            set => SetProperty(ref _selectedThreadEntryType, value);
        }

        public Array ThreadEntryTypes => Enum.GetValues(typeof(ThreadEntryType));

        // Constructor
        public CustomerInteractionsViewModel(
            ICustomerInteractionReadService readService,
            ICustomerInteractionCommandService commandService,
            IToastService toastService,
            ILoadingService loadingService,
            IServiceProvider serviceProvider,
            IAuthService authService,
            IUserAppService userAppService,
            IActivityTimelineService? timelineService = null,
            ISmartAlertEngine? alertEngine = null,
            ISavedViewService? savedViewService = null)
        {
            _readService = readService;
            _commandService = commandService;
            _toastService = toastService;
            _loadingService = loadingService;
            _serviceProvider = serviceProvider;
            _authService = authService;
            _userAppService = userAppService;
            _timelineService = timelineService;
            _alertEngine = alertEngine;
            _savedViewService = savedViewService;

            _interactionChangedSubscription = EventAggregator.Instance.Subscribe<CustomerInteractionChangedEvent>(OnInteractionChanged);

            InitializeAsync().SafeFireAndForget("CustomerInteractionsViewModel.InitializeAsync");
        }

        private readonly object _reloadDebounceLock = new();
        private IDisposable? _interactionChangedSubscription;
        private CancellationTokenSource? _eventReloadDebounceCts;
        private bool _disposed;

        // @anchor: ia1-customer-interactions-dispose
        public void Dispose()
        {
            CancellationTokenSource? debounceCts;
            lock (_reloadDebounceLock)
            {
                if (_disposed) return;
                _disposed = true;
                debounceCts = _eventReloadDebounceCts;
                _eventReloadDebounceCts = null;
            }

            _interactionChangedSubscription?.Dispose();
            _interactionChangedSubscription = null;

            debounceCts?.Cancel();
            debounceCts?.Dispose();

            _lookupCts?.Cancel();
            _lookupCts?.Dispose();
            _lookupCts = null;

            _composerLookupCts?.Cancel();
            _composerLookupCts?.Dispose();
            _composerLookupCts = null;

            _smartQueueSearchCts?.Cancel();
            _smartQueueSearchCts?.Dispose();
            _smartQueueSearchCts = null;
        }

        private async Task InitializeAsync()
        {
            await LoadUsersAsync();
            BuildCalendarMonth();
            await LoadCalendarCountsAsync();
            await LoadSavedViewsAsync();
            await LoadInteractionsAsync();
            await InitializeCommandCenterAsync();
        }

        // @anchor: ia1-debounced-safe-reload
        private void OnInteractionChanged(CustomerInteractionChangedEvent evt)
        {
            CancellationTokenSource newCts;
            CancellationTokenSource? prevCts;
            lock (_reloadDebounceLock)
            {
                if (_disposed) return;
                prevCts = _eventReloadDebounceCts;
                newCts = new CancellationTokenSource();
                _eventReloadDebounceCts = newCts;
            }

            if (prevCts != null)
            {
                prevCts.Cancel();
                prevCts.Dispose();
            }

            var ct = newCts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(400, ct);
                    if (_disposed || ct.IsCancellationRequested) return;

                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher is null) return;

                    await dispatcher.InvokeAsync(async () =>
                    {
                        if (_disposed || ct.IsCancellationRequested) return;
                        try
                        {
                            await LoadInteractionsAsync();
                            await LoadCalendarCountsAsync();
                            await LoadSmartPriorityQueueAsync(ct);
                            if (SelectedInteraction != null && SelectedInteraction.Id == evt.InteractionId)
                            {
                                var updated = await _readService.GetByIdAsync(evt.InteractionId, ct);
                                if (updated.IsSuccess && updated.Value != null)
                                    SelectedInteraction = updated.Value;
                            }
                        }
                        catch (OperationCanceledException)
                        {
                            // Beklenen debounce iptali.
                        }
                        catch (Exception ex)
                        {
                            Serilog.Log.Warning(ex, "İletişim otomatik yenileme hatası.");
                        }
                    }).Task.Unwrap();
                }
                catch (OperationCanceledException)
                {
                    // Beklenen debounce iptali.
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "İletişim debounce görevi hatası.");
                }
            }, ct);
        }

        private async Task LoadUsersAsync()
        {
            try
            {
                var res = await _userAppService.GetAllAsync();
                if (res.IsSuccess && res.Value != null)
                {
                    Users.Clear();
                    foreach (var u in res.Value)
                    {
                        Users.Add(u);
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Kullanıcılar yüklenirken hata oluştu.");
            }
        }

        private void BuildCalendarMonth()
        {
            CalendarDays.Clear();
            var firstDayOfMonth = new DateTime(_currentCalendarMonth.Year, _currentCalendarMonth.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var daysInMonth = DateTime.DaysInMonth(_currentCalendarMonth.Year, _currentCalendarMonth.Month);
            var today = DateTime.UtcNow.Date;

            // Pazartesi = 1, Pazar = 7
            int firstDayOfWeek = (int)firstDayOfMonth.DayOfWeek;
            if (firstDayOfWeek == 0) firstDayOfWeek = 7;
            int paddingDaysBefore = firstDayOfWeek - 1;

            var prevMonth = firstDayOfMonth.AddMonths(-1);
            int prevMonthDays = DateTime.DaysInMonth(prevMonth.Year, prevMonth.Month);
            for (int i = paddingDaysBefore - 1; i >= 0; i--)
            {
                var d = new DateTime(prevMonth.Year, prevMonth.Month, prevMonthDays - i, 0, 0, 0, DateTimeKind.Utc);
                CalendarDays.Add(new CalendarDayItemViewModel
                {
                    Date = d,
                    IsCurrentMonth = false,
                    IsToday = d.Date == today
                });
            }

            for (int day = 1; day <= daysInMonth; day++)
            {
                var d = new DateTime(_currentCalendarMonth.Year, _currentCalendarMonth.Month, day, 0, 0, 0, DateTimeKind.Utc);
                var isToday = d.Date == today;
                var item = new CalendarDayItemViewModel
                {
                    Date = d,
                    IsCurrentMonth = true,
                    IsToday = isToday
                };
                if (SelectedCalendarDate.HasValue && SelectedCalendarDate.Value.Date == d.Date)
                {
                    item.IsSelected = true;
                    _selectedCalendarDay = item;
                }
                CalendarDays.Add(item);
            }

            int remaining = 42 - CalendarDays.Count; // 6 satır x 7 sütun
            var nextMonth = firstDayOfMonth.AddMonths(1);
            for (int day = 1; day <= remaining; day++)
            {
                var d = new DateTime(nextMonth.Year, nextMonth.Month, day, 0, 0, 0, DateTimeKind.Utc);
                CalendarDays.Add(new CalendarDayItemViewModel
                {
                    Date = d,
                    IsCurrentMonth = false,
                    IsToday = d.Date == today
                });
            }

            OnPropertyChanged(nameof(CalendarMonthTitle));
            BuildWeekStrip();
        }

        private void BuildWeekStrip()
        {
            WeekStripDays.Clear();
            var localToday = DateTime.Today;
            int dow = (int)localToday.DayOfWeek;
            if (dow == 0) dow = 7;
            var monday = localToday.AddDays(-(dow - 1));
            for (int i = 0; i < 7; i++)
            {
                var d = monday.AddDays(i);
                var matched = CalendarDays.FirstOrDefault(c => c.Date.Date == d.Date);
                WeekStripDays.Add(new CalendarDayItemViewModel
                {
                    Date = d,
                    IsCurrentMonth = true,
                    IsToday = d.Date == localToday,
                    IsSelected = SelectedCalendarDate.HasValue && SelectedCalendarDate.Value.Date == d.Date,
                    InteractionCount = matched?.InteractionCount ?? 0,
                    OverdueCount = matched?.OverdueCount ?? 0
                });
            }
        }

        [RelayCommand]
        private async Task PreviousMonthAsync()
        {
            _currentCalendarMonth = _currentCalendarMonth.AddMonths(-1);
            BuildCalendarMonth();
            await LoadCalendarCountsAsync();
        }

        [RelayCommand]
        private async Task NextMonthAsync()
        {
            _currentCalendarMonth = _currentCalendarMonth.AddMonths(1);
            BuildCalendarMonth();
            await LoadCalendarCountsAsync();
        }

        [RelayCommand]
        private async Task ResetToTodayAsync()
        {
            _currentCalendarMonth = DateTime.Today;
            _selectedCalendarDate = DateTime.Today;
            _activeKpiFilter = string.Empty;
            BuildCalendarMonth();
            NotifyFolderAndFilterFlags();
            await LoadCalendarCountsAsync();
            await LoadInteractionsAsync();
        }

        [RelayCommand]
        private async Task SelectCalendarDayAsync(CalendarDayItemViewModel? day)
        {
            if (day == null) return;
            if (SelectedCalendarDate.HasValue && SelectedCalendarDate.Value.Date == day.Date.Date)
            {
                _selectedCalendarDate = null;
                if (_selectedCalendarDay != null) { _selectedCalendarDay.IsSelected = false; _selectedCalendarDay = null; }
                foreach (var wd in WeekStripDays) wd.IsSelected = false;
                foreach (var cd in CalendarDays) cd.IsSelected = false;
            }
            else
            {
                _activeKpiFilter = string.Empty;
                foreach (var wd in WeekStripDays) wd.IsSelected = (wd.Date.Date == day.Date.Date);
                foreach (var cd in CalendarDays) cd.IsSelected = (cd.Date.Date == day.Date.Date);
                _selectedCalendarDay = day;
                day.IsSelected = true;
                _selectedCalendarDate = day.Date.Date;
            }
            NotifyFolderAndFilterFlags();
            await LoadInteractionsAsync();
        }

        private async Task LoadCalendarCountsAsync()
        {
            try
            {
                var countsRes = await _readService.GetCalendarDayCountsAsync(_currentCalendarMonth.Year, _currentCalendarMonth.Month);
                if (countsRes.IsSuccess && countsRes.Value != null)
                {
                    var lookup = countsRes.Value.ToDictionary(k => k.Date.Date, v => v);
                    foreach (var dayItem in CalendarDays)
                    {
                        if (lookup.TryGetValue(dayItem.Date.Date, out var summary))
                        {
                            dayItem.InteractionCount = summary.TotalCount;
                            dayItem.OverdueCount = summary.OverdueCount;
                        }
                        else
                        {
                            dayItem.InteractionCount = 0;
                            dayItem.OverdueCount = 0;
                        }
                    }
                    foreach (var wItem in WeekStripDays)
                    {
                        if (lookup.TryGetValue(wItem.Date.Date, out var wSum))
                        {
                            wItem.InteractionCount = wSum.TotalCount;
                            wItem.OverdueCount = wSum.OverdueCount;
                        }
                        else
                        {
                            wItem.InteractionCount = 0;
                            wItem.OverdueCount = 0;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Takvim gün sayıları yüklenirken hata oluştu.");
            }
        }

        [RelayCommand]
        public async Task LoadInteractionsAsync()
        {
            _loadingService.Show();
            try
            {
                var filter = new CustomerInteractionFilterDto
                {
                    SearchText = SearchText,
                    PageNumber = 1,
                    PageSize = 250
                };

                // Eğer tamamlayıcı hızlı KPI çipi aktifse filtreyi uygula
                if (!string.IsNullOrEmpty(ActiveKpiFilter))
                {
                    var localToday = DateTime.Today;
                    switch (ActiveKpiFilter)
                    {
                        case "CriticalPriority":
                            filter.Priority = InteractionPriority.Critical;
                            break;
                        case "Blocked":
                            break;
                        case "TodayCall":
                            filter.FollowUpEndDate = localToday.AddDays(1).AddTicks(-1).ToUniversalTime();
                            break;
                        case "PendingDiscovery":
                            filter.RequestType = InteractionRequestType.Discovery;
                            break;
                        case "UnansweredQuote48h":
                            filter.RequestType = InteractionRequestType.PriceQuote;
                            break;
                        case "Risk":
                            filter.IsOverdueOnly = true;
                            break;
                    }
                }
                // Eğer takvimden gün seçilmişse o günü filtrele
                else if (SelectedCalendarDate.HasValue)
                {
                    var d = DateTime.SpecifyKind(SelectedCalendarDate.Value.Date, DateTimeKind.Local);
                    filter.FollowUpStartDate = d.ToUniversalTime();
                    filter.FollowUpEndDate = d.AddDays(1).AddTicks(-1).ToUniversalTime();
                }
                else
                {
                    switch (ActiveFolder)
                    {
                        case InteractionFolder.Today:
                            var localToday = DateTime.Today;
                            filter.FollowUpStartDate = localToday.ToUniversalTime();
                            filter.FollowUpEndDate = localToday.AddDays(1).AddTicks(-1).ToUniversalTime();
                            break;
                        case InteractionFolder.Overdue:
                            filter.IsOverdueOnly = true;
                            break;
                        case InteractionFolder.Blocked:
                            break;
                        case InteractionFolder.BallInCourtUs:
                            filter.BallInCourt = BallInCourtStatus.Us;
                            break;
                        case InteractionFolder.BallInCourtCustomer:
                            filter.BallInCourt = BallInCourtStatus.Customer;
                            break;
                        case InteractionFolder.BallInCourtManager:
                            filter.BallInCourt = BallInCourtStatus.Manager;
                            break;
                        case InteractionFolder.AssignedToMe:
                            filter.AssignedUserId = _authService.CurrentUser?.Id;
                            break;
                        case InteractionFolder.Completed:
                            filter.Status = InteractionStatus.Completed;
                            break;
                        case InteractionFolder.All:
                            break;
                    }
                }

                var previouslySelectedId = SelectedInteraction?.Id;
                var res = await _readService.FilterAsync(filter);
                Interactions.Clear();
                if (res.IsSuccess && res.Value != null)
                {
                    IEnumerable<CustomerInteractionDto> rows = res.Value.Items;
                    if (ActiveKpiFilter == "UnansweredQuote48h")
                    {
                        var cutoff = DateTime.UtcNow.AddHours(-48);
                        rows = rows.Where(x => x.CreatedDate <= cutoff &&
                                               x.Status != InteractionStatus.Completed &&
                                               x.Status != InteractionStatus.Cancelled);
                    }
                    else if (ActiveKpiFilter == "Blocked" || (string.IsNullOrEmpty(ActiveKpiFilter) && !SelectedCalendarDate.HasValue && ActiveFolder == InteractionFolder.Blocked))
                    {
                        rows = rows.Where(x => x.IsBlocked);
                    }
                    else if (ActiveKpiFilter == "CriticalPriority" || ActiveKpiFilter == "TodayCall" || ActiveKpiFilter == "PendingDiscovery")
                    {
                        rows = rows.Where(x => x.Status != InteractionStatus.Completed &&
                                               x.Status != InteractionStatus.Cancelled);
                    }

                    rows = SelectedSortMode switch
                    {
                        "En Yeni" => rows.OrderByDescending(x => x.CreatedDate),
                        "Takip Saati" => rows.OrderBy(x => x.FollowUpDate ?? DateTime.MaxValue).ThenByDescending(x => x.PriorityScore),
                        _ => rows.OrderByDescending(x => x.IsOverdue).ThenByDescending(x => x.PriorityScore).ThenBy(x => x.FollowUpDate ?? DateTime.MaxValue)
                    };

                    foreach (var item in rows)
                    {
                        Interactions.Add(item);
                    }
                }
                OnPropertyChanged(nameof(HasInteractions));
                OnPropertyChanged(nameof(StreamCountText));
                OnPropertyChanged(nameof(StreamTitle));

                await RefreshSmartFolderCountsAsync();

                if (previouslySelectedId.HasValue)
                {
                    SelectedInteraction = Interactions.FirstOrDefault(x => x.Id == previouslySelectedId.Value);
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Görüşme kayıtları yüklenemedi.");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        private async Task RefreshSmartFolderCountsAsync()
        {
            try
            {
                // Hafif sorgu ile tüm kayıtları çekip klasör sayılarını güncelle
                var allRes = await _readService.FilterAsync(new CustomerInteractionFilterDto { PageNumber = 1, PageSize = 500 });
                if (allRes.IsSuccess && allRes.Value != null)
                {
                    var items = allRes.Value.Items;
                    var localTodayStartUtc = DateTime.Today.ToUniversalTime();
                    var localTodayEndUtc = DateTime.Today.AddDays(1).AddTicks(-1).ToUniversalTime();
                    var currentUserId = _authService.CurrentUser?.Id;

                    CountAll = items.Count;
                    CountCompleted = items.Count(x => x.Status == InteractionStatus.Completed);
                    CountOverdue = items.Count(x => x.IsOverdue && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);
                    CountBlocked = items.Count(x => x.IsBlocked);
                    CountToday = items.Count(x => x.FollowUpDate.HasValue && x.FollowUpDate.Value >= localTodayStartUtc && x.FollowUpDate.Value <= localTodayEndUtc && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);
                    CountBallInCourtUs = items.Count(x => x.BallInCourt == BallInCourtStatus.Us && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);
                    CountBallInCourtCustomer = items.Count(x => x.BallInCourt == BallInCourtStatus.Customer && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);
                    CountBallInCourtManager = items.Count(x => x.BallInCourt == BallInCourtStatus.Manager && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);
                    CountAssignedToMe = items.Count(x => currentUserId.HasValue && x.AssignedUserId == currentUserId && x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled);

                    var openItems = items.Where(x => x.Status != InteractionStatus.Completed && x.Status != InteractionStatus.Cancelled).ToList();
                    var cutoff48h = DateTime.UtcNow.AddHours(-48);
                    CriticalPriorityCount = openItems.Count(x => x.Priority == InteractionPriority.Critical);
                    TodayCallCount = openItems.Count(x => x.FollowUpDate.HasValue && x.FollowUpDate.Value <= localTodayEndUtc);
                    PendingDiscoveryCount = openItems.Count(x => x.RequestType == InteractionRequestType.Discovery);
                    UnansweredQuote48hCount = openItems.Count(x => x.RequestType == InteractionRequestType.PriceQuote && x.CreatedDate <= cutoff48h);
                    RiskCount = openItems.Count(x => x.IsOverdue || x.Priority == InteractionPriority.Critical || x.Priority == InteractionPriority.High);

                    OnPropertyChanged(nameof(QueueHealthProgressSegments));
                    OnPropertyChanged(nameof(TodayAppointmentsCount));
                    OnPropertyChanged(nameof(PendingApprovalCount));
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Klasör sayaçları güncellenirken hata oluştu.");
            }
        }

        // ==========================================
        // SLIDE-OVER DRAWER METHODS
        // ==========================================
        [RelayCommand]
        public void OpenNewDrawer()
        {
            DrawerDirection = InteractionDirection.InboundRequest;
            DrawerRequestType = InteractionRequestType.PriceQuote;
            DrawerPriority = InteractionPriority.Normal;
            DrawerBallInCourt = BallInCourtStatus.Us;
            ActiveDrawerCategory = "Fiyat";
            ActiveDrawerFollowUpOption = "+30dk";
            DrawerAssignedUser = Users.FirstOrDefault(u => u.Id == _authService.CurrentUser?.Id) ?? Users.FirstOrDefault();
            DrawerCallerPhone = string.Empty;
            DrawerCallerName = string.Empty;
            DrawerSubject = string.Empty;
            DrawerNotes = string.Empty;
            DrawerValidationError = string.Empty;
            DrawerFollowUpDate = DateTime.UtcNow.AddMinutes(30);
            OnPropertyChanged(nameof(DrawerFollowUpPreview));
            DrawerSelectedCustomerId = null;
            DrawerSelectedCustomerName = null;
            DrawerCallerContext = null;
            DrawerChecklistItems.Clear();
            DrawerNewChecklistText = string.Empty;
            IsDrawerOpen = true;
        }

        [RelayCommand]
        public void CloseDrawer()
        {
            IsDrawerOpen = false;
        }

        [RelayCommand]
        public void SetDrawerCategory(string category)
        {
            ActiveDrawerCategory = category;
            switch (category)
            {
                case "Fiyat":
                    DrawerRequestType = InteractionRequestType.PriceQuote;
                    DrawerPriority = InteractionPriority.Normal;
                    break;
                case "Keşif":
                    DrawerRequestType = InteractionRequestType.Discovery;
                    DrawerPriority = InteractionPriority.Normal;
                    break;
                case "Servis":
                    DrawerRequestType = InteractionRequestType.ServiceStatus;
                    DrawerPriority = InteractionPriority.High;
                    break;
                case "Yönetici":
                case "Patron":
                    DrawerRequestType = InteractionRequestType.ManagerAgenda;
                    DrawerPriority = InteractionPriority.Critical;
                    DrawerBallInCourt = BallInCourtStatus.Manager;
                    break;
                case "Şikâyet":
                    DrawerRequestType = InteractionRequestType.Complaint;
                    DrawerPriority = InteractionPriority.High;
                    break;
                case "Geri Ara":
                    DrawerRequestType = InteractionRequestType.CallBack;
                    DrawerPriority = InteractionPriority.Normal;
                    DrawerFollowUpDate = DateTime.UtcNow.AddHours(2);
                    ActiveDrawerFollowUpOption = "+2saat";
                    OnPropertyChanged(nameof(DrawerFollowUpPreview));
                    break;
            }
        }

        [RelayCommand]
        public void SetDrawerBallInCourt(string? statusKey)
        {
            if (Enum.TryParse<BallInCourtStatus>(statusKey, ignoreCase: true, out var parsed))
            {
                DrawerBallInCourt = parsed;
            }
        }

        [RelayCommand]
        public void SetDrawerPriority(string? priorityKey)
        {
            if (Enum.TryParse<InteractionPriority>(priorityKey, ignoreCase: true, out var parsed))
            {
                DrawerPriority = parsed;
            }
        }

        [RelayCommand]
        public void SetDrawerFollowUp(string option)
        {
            ActiveDrawerFollowUpOption = option;
            var now = DateTime.UtcNow;
            switch (option)
            {
                case "+30dk":
                    DrawerFollowUpDate = now.AddMinutes(30);
                    break;
                case "+2saat":
                    DrawerFollowUpDate = now.AddHours(2);
                    break;
                case "Yarın 09:30":
                    var tomorrow = DateTime.Today.AddDays(1);
                    DrawerFollowUpDate = new DateTime(tomorrow.Year, tomorrow.Month, tomorrow.Day, 9, 30, 0, DateTimeKind.Local).ToUniversalTime();
                    break;
                case "2 Gün Sonra":
                    var in2Days = DateTime.Today.AddDays(2);
                    DrawerFollowUpDate = new DateTime(in2Days.Year, in2Days.Month, in2Days.Day, 9, 30, 0, DateTimeKind.Local).ToUniversalTime();
                    break;
            }
            OnPropertyChanged(nameof(DrawerFollowUpPreview));
        }

        [RelayCommand]
        public void AddDrawerChecklistItem()
        {
            if (!string.IsNullOrWhiteSpace(DrawerNewChecklistText))
            {
                DrawerChecklistItems.Add(DrawerNewChecklistText.Trim());
                DrawerNewChecklistText = string.Empty;
            }
        }

        [RelayCommand]
        public void RemoveDrawerChecklistItem(string item)
        {
            if (DrawerChecklistItems.Contains(item))
            {
                DrawerChecklistItems.Remove(item);
            }
        }

        private void DebouncedLookupCallerContext()
        {
            _drawerLookupCts?.Cancel();
            _drawerLookupCts = new CancellationTokenSource();
            var token = _drawerLookupCts.Token;

            Task.Delay(300, token).ContinueWith(async t =>
            {
                if (token.IsCancellationRequested) return;
                var phone = DrawerCallerPhone?.Trim();
                if (string.IsNullOrWhiteSpace(phone) || phone.Length < 4)
                {
                    var disp1 = Application.Current?.Dispatcher;
                    if (disp1 is not null)
                    {
                        await disp1.InvokeAsync(() =>
                        {
                            DrawerCallerContext = null;
                            IsLoadingDrawerContext = false;
                        });
                    }
                    return;
                }

                var disp2 = Application.Current?.Dispatcher;
                if (disp2 is not null)
                    await disp2.InvokeAsync(() => IsLoadingDrawerContext = true);
                try
                {
                    var res = await _readService.LookupCallerContextAsync(phone, token);
                    if (!token.IsCancellationRequested && res.IsSuccess && res.Value != null && disp2 is not null)
                    {
                        await disp2.InvokeAsync(() =>
                        {
                            DrawerCallerContext = res.Value;
                            if (res.Value.CustomerId.HasValue)
                            {
                                DrawerSelectedCustomerId = res.Value.CustomerId;
                                DrawerSelectedCustomerName = res.Value.CustomerName;
                                if (string.IsNullOrWhiteSpace(DrawerCallerName))
                                {
                                    DrawerCallerName = res.Value.CustomerName ?? string.Empty;
                                }
                            }
                        });
                    }
                }
                catch (OperationCanceledException ex)
                {
                    Serilog.Log.Debug(ex, "Arayan bağlamı araması iptal edildi.");
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "Arayan bağlamı aranırken hata.");
                }
                finally
                {
                    if (!token.IsCancellationRequested && disp2 is not null)
                    {
                        await disp2.InvokeAsync(() => IsLoadingDrawerContext = false);
                    }
                }
            }, TaskScheduler.Default);
        }

        public string DrawerValidationError
        {
            get => _drawerValidationError;
            set
            {
                if (SetProperty(ref _drawerValidationError, value))
                {
                    OnPropertyChanged(nameof(HasDrawerValidationError));
                }
            }
        }

        public bool HasDrawerValidationError => !string.IsNullOrWhiteSpace(DrawerValidationError);

        [RelayCommand]
        private void SetDrawerDirection(string? directionKey)
        {
            if (Enum.TryParse<InteractionDirection>(directionKey, ignoreCase: true, out var parsed))
            {
                DrawerDirection = parsed;
            }
        }

        [RelayCommand]
        private void HandleEscape()
        {
            if (IsDrawerOpen)
            {
                CloseDrawer();
            }
            else if (IsInspectorOpen)
            {
                CloseInspector();
            }
        }

        private bool CanSaveDrawerRecord() => !_isSavingDrawer;

        [RelayCommand(CanExecute = nameof(CanSaveDrawerRecord))]
        public async Task SaveDrawerRecordAsync()
        {
            if (_isSavingDrawer) return;
            DrawerValidationError = string.Empty;

            // Servis katmanı CallerPhone zorunlu tutuyor; "-" gibi sahte değerler
            // NormalizedPhone/PhoneDigits eşleştirmesini bozuyordu.
            if (string.IsNullOrWhiteSpace(DrawerCallerPhone))
            {
                DrawerValidationError = "Telefon numarası zorunludur.";
                _toastService.ShowWarning(DrawerValidationError, "Eksik Bilgi");
                return;
            }

            _isSavingDrawer = true;
            SaveDrawerRecordCommand.NotifyCanExecuteChanged();
            _loadingService.Show();
            try
            {
                var callerName = string.IsNullOrWhiteSpace(DrawerCallerName) ? "Bilinmeyen Arayan" : DrawerCallerName.Trim();
                var callerPhone = DrawerCallerPhone.Trim();
                var subject = string.IsNullOrWhiteSpace(DrawerSubject) ? $"{DrawerRequestType} Talebi" : DrawerSubject.Trim();
                var notes = DrawerNotes?.Trim() ?? string.Empty;
                var summary = string.IsNullOrWhiteSpace(notes) ? subject : notes;

                DateTime? followUpUtc = null;
                if (DrawerFollowUpDate.HasValue)
                {
                    var d = DrawerFollowUpDate.Value;
                    followUpUtc = d.Kind switch
                    {
                        DateTimeKind.Utc => d,
                        DateTimeKind.Local => d.ToUniversalTime(),
                        _ => DateTime.SpecifyKind(d, DateTimeKind.Local).ToUniversalTime()
                    };
                }

                var dto = new CreateCustomerInteractionDto
                {
                    IdempotencyKey = Guid.NewGuid(),
                    Direction = DrawerDirection,
                    BallInCourt = DrawerBallInCourt,
                    RequestType = DrawerRequestType,
                    Priority = DrawerPriority,
                    Channel = InteractionChannel.Phone,
                    CallerPhone = callerPhone,
                    CallerName = callerName,
                    Subject = subject,
                    Summary = summary,
                    DetailedNotes = notes,
                    CustomerId = DrawerSelectedCustomerId,
                    RequiresFollowUp = followUpUtc.HasValue,
                    FollowUpDate = followUpUtc,
                    RequiresManagerAttention = DrawerBallInCourt == BallInCourtStatus.Manager,
                    AssignedToUserId = DrawerAssignedUser?.Id ?? _authService.CurrentUser?.Id,
                    AssignedToUsername = DrawerAssignedUser?.AdSoyad ?? _authService.CurrentUser?.AdSoyad,
                    InitialChecklist = DrawerChecklistItems.Count > 0 ? DrawerChecklistItems.ToList() : null
                };

                var createRes = await _commandService.CreateAsync(dto);
                if (createRes.IsSuccess && createRes.Value != null)
                {
                    int newId = createRes.Value.Id;

                    // Çekmeceyi sıfırla ve kapat
                    DrawerCallerPhone = string.Empty;
                    DrawerCallerName = string.Empty;
                    DrawerSubject = string.Empty;
                    DrawerNotes = string.Empty;
                    DrawerChecklistItems.Clear();
                    DrawerNewChecklistText = string.Empty;
                    DrawerValidationError = string.Empty;
                    IsDrawerOpen = false;

                    // Yeni açılan vakanın listede anında görünmesi için kısıtlayıcı filtreleri temizle
                    _searchText = string.Empty;
                    _activeKpiFilter = string.Empty;
                    _selectedCalendarDate = null;
                    if (_selectedCalendarDay != null) { _selectedCalendarDay.IsSelected = false; _selectedCalendarDay = null; }
                    foreach (var wd in WeekStripDays) wd.IsSelected = false;
                    _activeFolder = InteractionFolder.All;
                    OnPropertyChanged(nameof(SearchText));
                    OnPropertyChanged(nameof(HasSearchText));
                    NotifyFolderAndFilterFlags();

                    PublishInteractionChanged(createRes.Value, InteractionChangeType.Created);
                    _toastService.ShowSuccess("Yeni vaka kaydı başarıyla açıldı.", "Kayıt Oluşturuldu");
                    await LoadInteractionsAsync();
                    await LoadCalendarCountsAsync();
                    SelectedInteraction = Interactions.FirstOrDefault(x => x.Id == newId) ?? createRes.Value;
                }
                else
                {
                    DrawerValidationError = createRes.Error ?? "Vaka kaydı oluşturulamadı.";
                    Serilog.Log.Warning("Vaka kaydı oluşturma başarısız: {Error}", DrawerValidationError);
                    ReportInteractionFailure(createRes.Error, "Vaka kaydı oluşturulamadı.");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Vaka kaydı kaydedilirken beklenmeyen hata oluştu: {BaseMessage}", ex.GetBaseException().Message);
                DrawerValidationError = "Vaka kaydı kaydedilirken beklenmeyen bir hata oluştu.";
                ReportInteractionException(ex, "Vaka kaydı kaydedilirken bir sorun oluştu.");
            }
            finally
            {
                _isSavingDrawer = false;
                SaveDrawerRecordCommand.NotifyCanExecuteChanged();
                _loadingService.Hide();
            }
        }

        // ==========================================
        // RIGHT PANEL (MULTI-LAYER CASE BOOK)
        // ==========================================
        private void PopulateRightPanel()
        {
            RightPanelChecklist.Clear();
            RightPanelThread.Clear();
            NewChecklistTitle = string.Empty;
            NewThreadNoteContent = string.Empty;

            if (SelectedInteraction != null)
            {
                if (SelectedInteraction.ChecklistItems != null)
                {
                    foreach (var item in SelectedInteraction.ChecklistItems)
                    {
                        RightPanelChecklist.Add(item);
                    }
                }

                if (SelectedInteraction.ThreadEntries != null && SelectedInteraction.ThreadEntries.Count > 0)
                {
                    foreach (var entry in SelectedInteraction.ThreadEntries.OrderBy(x => x.CreatedAtUtc))
                    {
                        RightPanelThread.Add(entry);
                    }
                }
                else
                {
                    var initialContent = !string.IsNullOrWhiteSpace(SelectedInteraction.DetailedNotes)
                        ? SelectedInteraction.DetailedNotes
                        : (!string.IsNullOrWhiteSpace(SelectedInteraction.Summary) ? SelectedInteraction.Summary : SelectedInteraction.Subject);
                    RightPanelThread.Add(new InteractionThreadEntry
                    {
                        Id = Guid.Empty,
                        CreatedAtUtc = SelectedInteraction.CreatedDate == default ? DateTime.UtcNow : SelectedInteraction.CreatedDate,
                        AuthorName = string.IsNullOrWhiteSpace(SelectedInteraction.CreatedByUsername) ? "Sistem" : SelectedInteraction.CreatedByUsername,
                        AuthorRole = "Kayıt",
                        EntryType = ThreadEntryType.Note,
                        Content = initialContent ?? "Vaka kaydı oluşturuldu."
                    });
                }

                _suppressAssignedUserSync = true;
                try
                {
                    SelectedAssignedUser = Users.FirstOrDefault(u => u.Id == SelectedInteraction.AssignedUserId);
                }
                finally
                {
                    _suppressAssignedUserSync = false;
                }
                OnPropertyChanged(nameof(HasChecklistItems));
                OnPropertyChanged(nameof(IsSelectedBallUs));
                OnPropertyChanged(nameof(IsSelectedBallCustomer));
                OnPropertyChanged(nameof(IsSelectedBallManager));
                LoadSelectedInspectorDetailsAsync(SelectedInteraction).SafeFireAndForget("CustomerInteractionsViewModel.LoadInspector");
            }
            else
            {
                TimelineEntries.Clear();
                SelectedCustomerAddress = "Adres kaydı bulunmuyor";
                OnPropertyChanged(nameof(HasChecklistItems));
            }
        }

        [RelayCommand]
        private void ToggleKpiFilter(string? filterKey)
        {
            if (string.IsNullOrWhiteSpace(filterKey)) return;
            _selectedCalendarDate = null;
            if (_selectedCalendarDay != null) { _selectedCalendarDay.IsSelected = false; _selectedCalendarDay = null; }
            foreach (var wd in WeekStripDays) wd.IsSelected = false;
            ActiveKpiFilter = ActiveKpiFilter == filterKey ? string.Empty : filterKey;
            LoadInteractionsAsync().SafeFireAndForget("CustomerInteractionsViewModel.ToggleKpiFilter");
        }

        [RelayCommand]
        private void CloseInspector()
        {
            IsInspectorOpen = false;
            SelectedInteraction = null;
        }

        private bool CanAddTimelineNote() =>
            SelectedInteraction != null && !string.IsNullOrWhiteSpace(QuickTimelineNote);

        [RelayCommand(CanExecute = nameof(CanAddTimelineNote))]
        private async Task AddTimelineNoteAsync()
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(QuickTimelineNote)) return;
            var note = QuickTimelineNote.Trim();
            try
            {
                if (_timelineService != null)
                {
                    var req = new AppendTimelineEntryRequest(
                        EntityType: "CustomerInteraction",
                        EntityId: SelectedInteraction.Id,
                        ActorUsername: _authService.CurrentUser?.Username ?? "Sistem",
                        ActionType: "Not",
                        Summary: note,
                        ActorUserId: _authService.CurrentUser?.Id);

                    var res = await _timelineService.AppendAsync(req);
                    if (res.IsSuccess && res.Value != null)
                    {
                        TimelineEntries.Insert(0, res.Value);
                    }
                }

                await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.Note,
                    Content = note
                });

                QuickTimelineNote = string.Empty;
                _toastService.ShowSuccess("Zaman çizelgesine not eklendi.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Zaman çizelgesine not eklenirken hata oluştu.");
                _toastService.ShowError("Not eklenemedi.");
            }
        }

        private async Task LoadSelectedInspectorDetailsAsync(CustomerInteractionDto interaction)
        {
            try
            {
                SelectedCustomerAddress = "Adres yükleniyor...";
                if (!string.IsNullOrWhiteSpace(interaction.CallerPhone))
                {
                    var ctxRes = await _readService.LookupCallerContextAsync(interaction.CallerPhone, CancellationToken.None);
                    SelectedCustomerAddress = ctxRes.IsSuccess && !string.IsNullOrWhiteSpace(ctxRes.Value?.FullAddress)
                        ? ctxRes.Value.FullAddress
                        : "Adres kaydı bulunmuyor";
                }
                else
                {
                    SelectedCustomerAddress = "Adres kaydı bulunmuyor";
                }

                TimelineEntries.Clear();
                if (_timelineService != null)
                {
                    var tlRes = await _timelineService.GetTimelineAsync("CustomerInteraction", interaction.Id, 50);
                    if (tlRes.IsSuccess && tlRes.Value != null)
                    {
                        foreach (var e in tlRes.Value)
                        {
                            TimelineEntries.Add(e);
                        }
                    }
                }

                // Mevcut thread kayıtlarını da kronolojik zaman çizelgesinde göster (eğer timeline boşsa)
                if (TimelineEntries.Count == 0 && interaction.ThreadEntries != null)
                {
                    foreach (var t in interaction.ThreadEntries.OrderByDescending(x => x.CreatedAtUtc))
                    {
                        TimelineEntries.Add(new ActivityTimelineEntryDto(
                            0,
                            "CustomerInteraction",
                            interaction.Id,
                            t.CreatedAtUtc,
                            null,
                            t.AuthorName ?? "Sistem",
                            t.EntryType.ToString(),
                            t.Content ?? string.Empty,
                            null,
                            null,
                            null,
                            null));
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Vaka detayları ve zaman çizelgesi yüklenirken hata oluştu. Id={InteractionId}", interaction.Id);
            }
        }

        [RelayCommand]
        public async Task AddChecklistItemAsync()
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(NewChecklistTitle)) return;
            try
            {
                var title = NewChecklistTitle.Trim();
                var res = await _commandService.AddChecklistItemAsync(SelectedInteraction.Id, title);
                if (res.IsSuccess)
                {
                    NewChecklistTitle = string.Empty;
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    OnPropertyChanged(nameof(HasChecklistItems));
                }
                else
                {
                    ReportInteractionFailure(res.Error, "Kontrol listesi maddesi eklenemedi.");
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Kontrol listesi maddesi eklenemedi.");
            }
        }

        [RelayCommand]
        public async Task ToggleChecklistItemAsync(InteractionChecklistItem? item)
        {
            if (SelectedInteraction == null || item == null) return;
            try
            {
                var res = await _commandService.ToggleChecklistItemAsync(SelectedInteraction.Id, item.Id);
                if (res.IsSuccess)
                {
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Kontrol listesi güncellenemedi.");
            }
        }

        [RelayCommand]
        public async Task DeleteChecklistItemAsync(InteractionChecklistItem? item)
        {
            if (SelectedInteraction == null || item == null) return;
            try
            {
                var res = await _commandService.DeleteChecklistItemAsync(SelectedInteraction.Id, item.Id);
                if (res.IsSuccess)
                {
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Kontrol listesi maddesi silinemedi.");
            }
        }

        [RelayCommand]
        public async Task AddThreadEntryAsync()
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(NewThreadNoteContent)) return;
            try
            {
                var dto = new AddThreadEntryDto
                {
                    EntryType = SelectedThreadEntryType,
                    Content = NewThreadNoteContent.Trim()
                };

                var res = await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, dto);
                if (res.IsSuccess)
                {
                    NewThreadNoteContent = string.Empty;
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                    _toastService.ShowSuccess("Zaman çizelgesine yeni kayıt eklendi.", "Kayıt Eklendi");
                }
                else
                {
                    ReportInteractionFailure(res.Error, "Zaman çizelgesine kayıt eklenemedi.");
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Zaman çizelgesine kayıt eklenemedi.");
            }
        }

        [RelayCommand]
        public async Task ChangeBallInCourtAsync(string statusStr)
        {
            if (SelectedInteraction == null) return;
            if (Enum.TryParse<BallInCourtStatus>(statusStr, out var newStatus))
            {
                try
                {
                    var label = newStatus switch
                    {
                        BallInCourtStatus.Us => "Ekip İşleminde",
                        BallInCourtStatus.Customer => "Müşteri Yanıtında",
                        BallInCourtStatus.Manager => "Yönetici Onayında",
                        _ => "Ekip İşleminde"
                    };
                    var dto = new AddThreadEntryDto
                    {
                        EntryType = ThreadEntryType.Handoff,
                        Content = $"Sorumluluk durumu güncellendi: {label}",
                        NewBallInCourt = newStatus
                    };
                    var res = await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, dto);
                    if (res.IsSuccess)
                    {
                        var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                        if (updated.IsSuccess && updated.Value != null)
                        {
                            SelectedInteraction = updated.Value;
                        }
                        PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                    }
                }
                catch (Exception ex)
                {
                    ReportInteractionException(ex, "Sorumluluk durumu güncellenemedi.");
                }
            }
        }

        [RelayCommand]
        public async Task QuickSnoozeAsync(string option)
        {
            if (SelectedInteraction == null) return;
            IsSnoozePopoverOpen = false;
            var now = DateTime.UtcNow;
            DateTime snoozeUntil;
            string reason;

            switch (option)
            {
                case "+30dk":
                    snoozeUntil = now.AddMinutes(30);
                    reason = "30 dakika ertelendi";
                    break;
                case "+2s":
                    snoozeUntil = now.AddHours(2);
                    reason = "2 saat ertelendi";
                    break;
                case "Bugün 16:00":
                    var localNow = DateTime.UtcNow.ToLocalTime();
                    var today16 = new DateTime(localNow.Year, localNow.Month, localNow.Day, 16, 0, 0, DateTimeKind.Local);
                    snoozeUntil = (today16 > localNow ? today16 : localNow.AddHours(1)).ToUniversalTime();
                    reason = "Bugün 16:00'a ertelendi";
                    break;
                case "Yarın 09:30":
                    var t = now.AddDays(1);
                    snoozeUntil = new DateTime(t.Year, t.Month, t.Day, 6, 30, 0, DateTimeKind.Utc);
                    reason = "Yarın 09:30'a ertelendi";
                    break;
                case "Haftaya Pzt":
                    int daysUntilMon = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
                    if (daysUntilMon == 0) daysUntilMon = 7;
                    var mon = now.AddDays(daysUntilMon);
                    snoozeUntil = new DateTime(mon.Year, mon.Month, mon.Day, 6, 30, 0, DateTimeKind.Utc);
                    reason = "Gelecek Pazartesiye ertelendi";
                    break;
                default:
                    snoozeUntil = now.AddHours(1);
                    reason = "Ertelendi";
                    break;
            }

            try
            {
                var res = await _commandService.SnoozeInteractionAsync(SelectedInteraction.Id, snoozeUntil, reason);
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess($"{reason}.", "Ertelendi");
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                    await LoadInteractionsAsync();
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Erteleme işlemi gerçekleştirilemedi.");
            }
        }

        [RelayCommand]
        public async Task ReassignUserAsync(UserListItemDto? user)
        {
            if (SelectedInteraction == null || user == null) return;
            try
            {
                var res = await _commandService.AssignUserAsync(SelectedInteraction.Id, user.Id, user.AdSoyad);
                if (res.IsSuccess)
                {
                    await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, new AddThreadEntryDto
                    {
                        EntryType = ThreadEntryType.Handoff,
                        Content = $"Vaka {user.AdSoyad} personeline devredildi.",
                        UpdateAssignedToUserId = user.Id,
                        UpdateAssignedToUsername = user.AdSoyad
                    });

                    _toastService.ShowSuccess($"Sorumlu: {user.AdSoyad}", "Devredildi");
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                    await LoadInteractionsAsync();
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Sorumlu devir işlemi gerçekleştirilemedi.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public void ToggleEscalationPopover()
        {
            IsClosurePopoverOpen = false;
            IsEscalationPopoverOpen = !IsEscalationPopoverOpen;
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public void ToggleClosurePopover()
        {
            IsEscalationPopoverOpen = false;
            IsClosurePopoverOpen = !IsClosurePopoverOpen;
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public async Task EscalateToManagerAsync(string? reason = null)
        {
            if (SelectedInteraction == null) return;
            IsEscalationPopoverOpen = false;
            try
            {
                var detail = string.IsNullOrWhiteSpace(reason)
                    ? "Vaka yönetici incelemesine ve kararına sevk edildi."
                    : $"Vaka yönetici incelemesine sevk edildi — Gerekçe: {reason}";

                var dto = new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.Handoff,
                    Content = detail,
                    NewBallInCourt = BallInCourtStatus.Manager
                };
                var res = await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, dto);
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess("Vaka yönetici gündemine iletildi.", "Yöneticiye Sevk Edildi");
                    var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                    if (updated.IsSuccess && updated.Value != null)
                    {
                        SelectedInteraction = updated.Value;
                    }
                    PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                    await LoadInteractionsAsync();
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Vaka yönetici gündemine iletilemedi.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        public async Task ApplyCallOutcomeAsync(string outcome)
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(outcome)) return;
            IsOutcomePopoverOpen = false;
            try
            {
                var dto = new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.CallAttempt,
                    CallOutcome = outcome,
                    Content = $"Arama sonucu: {outcome}"
                };

                var res = await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, dto);
                if (!res.IsSuccess)
                {
                    ReportInteractionFailure(res.Error, "Arama sonucu kaydedilemedi.");
                    return;
                }

                // Ulaşılamadı durumunda akıllı geri arama hatırlatıcısını otomatik kur
                if (outcome.StartsWith("Ulaşılamadı", StringComparison.OrdinalIgnoreCase))
                {
                    var localNow = DateTime.UtcNow.ToLocalTime();
                    DateTime followUpUtc;
                    string snoozeLabel;
                    if (localNow.Hour < 16)
                    {
                        followUpUtc = DateTime.UtcNow.AddHours(2);
                        snoozeLabel = "+2 saat";
                    }
                    else
                    {
                        var nextDay = localNow.AddDays(1);
                        followUpUtc = new DateTime(nextDay.Year, nextDay.Month, nextDay.Day, 9, 30, 0, DateTimeKind.Local).ToUniversalTime();
                        snoozeLabel = "Yarın 09:30";
                    }
                    await _commandService.SnoozeInteractionAsync(
                        SelectedInteraction.Id,
                        followUpUtc,
                        $"Ulaşılamadı — otomatik geri arama ({snoozeLabel})");
                    _toastService.ShowSuccess($"Arama kaydedildi ve {snoozeLabel} için geri arama planlandı.", "Arama Sonucu");
                }
                else
                {
                    _toastService.ShowSuccess($"Arama sonucu kaydedildi: {outcome}", "Arama Sonucu");
                }

                var updated = await _readService.GetByIdAsync(SelectedInteraction.Id);
                if (updated.IsSuccess && updated.Value != null)
                {
                    SelectedInteraction = updated.Value;
                }
                PublishInteractionChanged(SelectedInteraction, InteractionChangeType.Updated);
                await LoadInteractionsAsync();
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Arama sonucu kaydedilemedi.");
            }
        }

        private static void PublishInteractionChanged(CustomerInteractionDto? item, InteractionChangeType changeType)
        {
            if (item == null) return;
            EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                item.Id,
                item.InteractionNumber,
                item.CustomerId,
                changeType));
        }

        [RelayCommand]
        public void OpenWhatsApp()
        {
            if (SelectedInteraction == null || string.IsNullOrWhiteSpace(SelectedInteraction.CallerPhone)) return;
            try
            {
                var digits = new string(SelectedInteraction.CallerPhone.Where(char.IsDigit).ToArray());
                if (digits.StartsWith("0")) digits = "9" + digits;
                else if (!digits.StartsWith("90") && digits.Length == 10) digits = "90" + digits;

                var psi = new ProcessStartInfo
                {
                    FileName = $"https://wa.me/{digits}",
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "WhatsApp bağlantısı açılamadı.");
            }
        }

        private bool CanActOnSelected() => SelectedInteraction != null && SelectedInteraction.Status != InteractionStatus.Completed;

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task CompleteInteractionAsync(string? closureReason = null)
        {
            if (SelectedInteraction == null) return;
            IsClosurePopoverOpen = false;
            _loadingService.Show();
            try
            {
                var reasonText = string.IsNullOrWhiteSpace(closureReason)
                    ? "Çözüldü"
                    : closureReason;

                var dto = new UpdateCustomerInteractionStatusDto
                {
                    InteractionId = SelectedInteraction.Id,
                    NewStatus = InteractionStatus.Completed,
                    Reason = $"Kapanış gerekçesi: {reasonText}",
                    ResolutionNotes = $"Vaka kapatıldı ({reasonText})."
                };

                var res = await _commandService.UpdateStatusAsync(dto);
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess($"{SelectedInteraction.InteractionNumber} tamamlandı ({reasonText}).", "Tamamlandı");
                    PublishInteractionChanged(SelectedInteraction, InteractionChangeType.StatusChanged);
                    await LoadInteractionsAsync();
                }
                else
                {
                    ReportInteractionFailure(res.Error, "Görüşme tamamlanamadı.");
                }
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Görüşme tamamlanırken bir sorun oluştu.");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task ConvertToQuote()
        {
            if (SelectedInteraction == null) return;
            try
            {
                var quotationLauncher = _serviceProvider.GetRequiredService<IQuotationLauncher>();
                await quotationLauncher.ShowAsync(SelectedInteraction.CustomerId);

                var dto = new UpdateCustomerInteractionStatusDto
                {
                    InteractionId = SelectedInteraction.Id,
                    NewStatus = InteractionStatus.InProgress,
                    Reason = "Teklif ekranına aktarıldı.",
                    ResolutionNotes = $"Standart teklif ekranı açıldı. Tarih: {DateTime.UtcNow:dd.MM.yyyy HH:mm}"
                };
                await _commandService.UpdateStatusAsync(dto);

                await _commandService.AddThreadEntryAsync(SelectedInteraction.Id, new AddThreadEntryDto
                {
                    EntryType = ThreadEntryType.SystemConversion,
                    Content = "Teklif hazırlama ekranına aktarıldı."
                });

                EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                    SelectedInteraction.Id,
                    SelectedInteraction.InteractionNumber,
                    SelectedInteraction.CustomerId,
                    InteractionChangeType.Converted));

                _toastService.ShowSuccess($"{SelectedInteraction.InteractionNumber} teklif hazırlama ekranına aktarıldı.", "Teklife Dönüştür");
                await LoadInteractionsAsync();
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Teklif hazırlama ekranı açılamadı.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task ConvertToServiceJobAsync()
        {
            if (SelectedInteraction == null) return;
            try
            {
                var serviceJobVm = _serviceProvider.GetRequiredService<ServiceJobViewModel>();
                await serviceJobVm.InitializeForCreateAsync();

                if (SelectedInteraction.CustomerId.HasValue && SelectedInteraction.CustomerId.Value > 0)
                {
                    serviceJobVm.QuickCustomerName = !string.IsNullOrWhiteSpace(SelectedInteraction.CustomerName)
                        ? SelectedInteraction.CustomerName
                        : SelectedInteraction.CallerName;
                    serviceJobVm.QuickCustomerPhone = SelectedInteraction.CallerPhone;
                }
                else
                {
                    serviceJobVm.QuickCustomerName = SelectedInteraction.CallerName;
                    serviceJobVm.QuickCustomerPhone = SelectedInteraction.CallerPhone;
                    serviceJobVm.IsQuickAddCustomer = true;
                }

                serviceJobVm.Description = $"[Talep: {SelectedInteraction.InteractionNumber}] {SelectedInteraction.Subject}\n{SelectedInteraction.Summary}\n{SelectedInteraction.DetailedNotes}".Trim();

                var interactionId = SelectedInteraction.Id;
                var interactionNumber = SelectedInteraction.InteractionNumber;
                var interactionCustomerId = SelectedInteraction.CustomerId;

                async Task CompleteConversionAsync()
                {
                    try
                    {
                        var dto = new UpdateCustomerInteractionStatusDto
                        {
                            InteractionId = interactionId,
                            NewStatus = InteractionStatus.InProgress,
                            Reason = "Servis iş emrine aktarıldı.",
                            ResolutionNotes = $"İş emri oluşturuldu. Tarih: {DateTime.UtcNow:dd.MM.yyyy HH:mm}"
                        };
                        await _commandService.UpdateStatusAsync(dto);

                        await _commandService.AddThreadEntryAsync(interactionId, new AddThreadEntryDto
                        {
                            EntryType = ThreadEntryType.SystemConversion,
                            Content = "Servis iş emrine dönüştürüldü."
                        });

                        EventAggregator.Instance.Publish(new CustomerInteractionChangedEvent(
                            interactionId,
                            interactionNumber,
                            interactionCustomerId,
                            InteractionChangeType.Converted));

                        _toastService.ShowSuccess($"{interactionNumber} iş emrine dönüştürüldü.", "Dönüştürüldü");
                        await LoadInteractionsAsync();
                    }
                    catch (Exception convEx)
                    {
                        ReportInteractionException(convEx, "Kayıt iş emrine dönüştürme sonrası güncellenemedi.");
                    }
                }

                var tabLauncher = App.ServiceProvider.GetService<IWorkspaceTabLauncher>();
                if (tabLauncher != null)
                {
                    tabLauncher.OpenNewServiceJobTab(serviceJobVm, $"Yeni İş Emri ({interactionNumber})", () =>
                        CompleteConversionAsync().SafeFireAndForget("CustomerInteractionsViewModel.CompleteJobConversion"));
                    return;
                }

                var window = new NewServiceJobWindow(serviceJobVm)
                {
                    Owner = null,
                    Topmost = false,
                    ShowInTaskbar = true
                };
                WorkstationWindowRegistry.Register($"NewServiceJob:{interactionId}:{Guid.NewGuid():N}", window);
                serviceJobVm.SaveCompleted += () =>
                    CompleteConversionAsync().SafeFireAndForget("CustomerInteractionsViewModel.CompleteJobConversionWindow");
                window.Show();
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Kayıt iş emrine dönüştürülemedi.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelected))]
        private async Task ConvertToFaultTicketAsync()
        {
            if (SelectedInteraction == null) return;
            try
            {
                var faultVm = _serviceProvider.GetRequiredService<FaultTicketViewModel>();
                faultVm.SetInitialData(
                    SelectedInteraction.CustomerId,
                    SelectedInteraction.CustomerName,
                    SelectedInteraction.CallerPhone,
                    SelectedInteraction.Subject,
                    $"{SelectedInteraction.Summary}\n{SelectedInteraction.DetailedNotes}".Trim());

                var window = new Views.FaultTicketWindow(faultVm)
                {
                    Owner = Application.Current?.MainWindow,
                    WindowStartupLocation = WindowStartupLocation.CenterOwner
                };

                var interactionId = SelectedInteraction.Id;
                var interactionNumber = SelectedInteraction.InteractionNumber;
                var interactionCustomerId = SelectedInteraction.CustomerId;

                window.Closed += async (_, _) =>
                {
                    try
                    {
                        await LoadInteractionsAsync();
                        await LoadSmartPriorityQueueAsync(CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        Serilog.Log.Warning(ex, "Arıza kaydı penceresi kapandıktan sonra liste yenilenemedi.");
                    }
                };

                window.Show();
                _toastService.ShowInfo("Arıza Kaydı Açıldı", $"{interactionNumber} için arıza kaydı formu açıldı.");
            }
            catch (Exception ex)
            {
                ReportInteractionException(ex, "Kayıt arıza kaydına dönüştürülemedi.");
            }
        }

        private void ReportInteractionException(Exception ex, string friendlyMessage)
        {
            var correlationId = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
            Serilog.Log.Error(ex, "{FriendlyMessage} [CorrelationId: {CorrelationId}]", friendlyMessage, correlationId);
            _toastService.ShowError($"{friendlyMessage} Lütfen tekrar deneyin. (Ref: {correlationId})", "Hata");
        }

        private void ReportInteractionFailure(string? errorText, string fallbackMessage)
        {
            if (string.IsNullOrWhiteSpace(errorText) || ToastService.ContainsRawDatabaseError(errorText))
            {
                var correlationId = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
                Serilog.Log.Error(
                    "Görüşme işlemi başarısız [CorrelationId: {CorrelationId}] Detay: {RawError}",
                    correlationId, errorText);
                _toastService.ShowError($"{fallbackMessage} (Ref: {correlationId})", "Hata");
                return;
            }

            _toastService.ShowError(errorText, "Hata");
        }
    }
}
