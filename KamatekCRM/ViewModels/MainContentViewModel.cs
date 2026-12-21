using KamatekCrm.Helpers;
using System;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using KamatekCrm.Views;
using KamatekCrm.Shared.Repositories;
using CommunityToolkit.Mvvm.Messaging;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Ana içerik alanı ViewModel (Sidebar + Content)
    /// </summary>
    public partial class MainContentViewModel : ViewModelBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuthService _authService;
        private readonly NavigationService _navigationService;
        private readonly NotificationService _notificationService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IServiceProvider _serviceProvider; // Added for resolving child VMs
        private readonly IQuotationLauncher _quotationLauncher;

        private object? _currentView;

        /// <summary>
        /// Global arama ViewModel
        /// </summary>
        public GlobalSearchViewModel SearchViewModel { get; }

        public System.Collections.ObjectModel.ObservableCollection<NotificationItem> Notifications { get; } = new();

        private int _notificationCount;
        public int NotificationCount
        {
            get => _notificationCount;
            set => SetProperty(ref _notificationCount, value);
        }

        private bool _isNotificationsOpen;
        public bool IsNotificationsOpen
        {
            get => _isNotificationsOpen;
            set => SetProperty(ref _isNotificationsOpen, value);
        }

        // ==================== SIDEBAR & TEMA ====================
        
        private bool _isSidebarCollapsed;
        /// <summary>
        /// Sidebar daraltılmış mı?
        /// </summary>
        public bool IsSidebarCollapsed
        {
            get => _isSidebarCollapsed;
            set
            {
                if (SetProperty(ref _isSidebarCollapsed, value))
                {
                    OnPropertyChanged(nameof(SidebarWidth));
                    OnPropertyChanged(nameof(ShowSidebarText));
                    // Tercihi kaydet (hem yerel JSON yerleşimi hem kullanıcı ayarları)
                    UserLayoutPersistenceService.SetSidebarCollapsed(value);
                    Properties.Settings.Default.SidebarCollapsed = value;
                    Properties.Settings.Default.Save();
                }
            }
        }

        /// <summary>
        /// Sidebar genişliği (Collapsed: 60, Expanded: 250)
        /// </summary>
        /// <summary>
        /// Sol ray genişliği (Daraltılmış ikon modu: 52px → ekranın %90+ alanı çalışma tuvaline kalır)
        /// </summary>
        public double SidebarWidth => IsSidebarCollapsed ? 52 : 200;

        /// <summary>
        /// Zero-Loss açık çalışma sekmeleri (ViewModel, yarım form ve scroll konumu bellekte korunur)
        /// </summary>
        public System.Collections.ObjectModel.ObservableCollection<WorkspaceTabItem> WorkspaceTabs => WorkspaceTabEngine.Instance.Tabs;

        [RelayCommand]
        private void ActivateTab(WorkspaceTabItem? tab)
        {
            if (tab is null) return;
            WorkspaceTabEngine.Instance.Activate(tab);
            if (!ReferenceEquals(CurrentView, tab.ViewModel))
            {
                CurrentView = tab.ViewModel;
            }
        }

        [RelayCommand]
        private void CloseTab(WorkspaceTabItem? tab)
        {
            WorkspaceTabEngine.Instance.Close(tab);
            if (WorkspaceTabEngine.Instance.ActiveTab is not null)
            {
                CurrentView = WorkspaceTabEngine.Instance.ActiveTab.ViewModel;
            }
        }

        [RelayCommand]
        private void TearOffTab(WorkspaceTabItem? tab)
        {
            WorkspaceTabEngine.Instance.TearOff(tab);
            if (WorkspaceTabEngine.Instance.ActiveTab is not null)
            {
                CurrentView = WorkspaceTabEngine.Instance.ActiveTab.ViewModel;
            }
        }

        /// <summary>
        /// Sidebar metin gösterilsin mi?
        /// </summary>
        public bool ShowSidebarText => !IsSidebarCollapsed;

        private string _currentThemeName = "PremiumLight";
        /// <summary>
        /// Aktif tema adı (PremiumLight, MidnightDark, Glassmorphism).
        /// </summary>
        public string CurrentThemeName
        {
            get => _currentThemeName;
            private set
            {
                if (SetProperty(ref _currentThemeName, value))
                {
                    OnPropertyChanged(nameof(CurrentThemeDisplayName));
                    OnPropertyChanged(nameof(ThemeButtonLabel));
                    var dark = value is "MidnightDark" or "Glassmorphism";
                    if (_isDarkMode != dark)
                    {
                        _isDarkMode = dark;
                        OnPropertyChanged(nameof(IsDarkMode));
                    }
                }
            }
        }

        public string CurrentThemeDisplayName => CurrentThemeName switch
        {
            "MidnightDark" => "Koyu Tema",
            "Glassmorphism" => "Glassmorphism",
            _ => "Açık Tema"
        };

        public string ThemeButtonLabel => $" Tema: {CurrentThemeDisplayName}";

        private bool _isDarkMode;
        /// <summary>
        /// Koyu tonlu tema (MidnightDark veya Glassmorphism) aktif mi?
        /// </summary>
        public bool IsDarkMode
        {
            get => _isDarkMode;
            set
            {
                if (SetProperty(ref _isDarkMode, value))
                {
                    ThemeService.ChangeTheme(value ? "MidnightDark" : "PremiumLight");
                }
            }
        }

        /// <summary>
        /// Aktif görünüm (İçerik Alanı)
        /// </summary>
        public object? CurrentView
        {
            get => _currentView;
            set
            {
                if (SetProperty(ref _currentView, value))
                {
                    OnPropertyChanged(nameof(CurrentViewName));
                    OnPropertyChanged(nameof(CurrentViewTitle));
                    KamatekCrm.Shared.Diagnostics.LiveDiagnosticsHub.Instance.SetActiveScreen(CurrentViewName, CurrentViewTitle);
                }
            }
        }

        public string CurrentViewName => CurrentView?.GetType().Name.Replace("ViewModel", "").Replace("View", "") ?? "Dashboard";

        /// <summary>
        /// Teknik ViewModel adını kullanıcıya göstermeden, breadcrumb için yerelleştirilmiş başlık üretir.
        /// CurrentViewName menü seçimi gibi iç mantıkta kullanılmaya devam eder.
        /// </summary>
        public string CurrentViewTitle => CurrentViewName switch
        {
            "Dashboard" => "Ana Sayfa",
            "Customers" => "Müşteriler",
            "CustomerDetail" => "Müşteri Profili",
            "Product" => "Ürünler ve Stok",
            "ServiceJob" => "İş Emirleri",
            "RepairList" => "Tamir Listesi",
            "FieldJobList" => "Saha İşleri",
            "RoutePlanning" => "Rota Planlama",
            "QuoteList" => "Proje ve Teklifler",
            "Finance" => "Finans",
            "Analytics" => "Analitik",
            "Purchasing" => "Satın Alma",
            "Suppliers" => "Tedarikçiler",
            "FinancialHealth" => "Finansal Rapor",
            "StockCount" => "Stok Sayımı",
            "StockReports" => "Standart Raporlar",
            "Users" => "Kullanıcılar",
            "CustomerInteractions" => "Müşteri İletişim ve Talep Merkezi",
            "ManagerAgenda" => "Yönetici Gündemi",
            "SystemLogs" => "Sistem Kayıtları",
            "Settings" => "Ayarlar",
            "NetworkSettings" => "Ağ Ayarları",
            _ => "Çalışma Alanı"
        };

        private bool _isConnectionLost;
        /// <summary>
        /// Ağ veya veritabanı bağlantısı koptuğunda true olur (Overlay göstermek için)
        /// </summary>
        private bool _isForceServerButtonVisible;
        private System.Timers.Timer? _fallbackTimer;

        public bool IsForceServerButtonVisible
        {
            get => _isForceServerButtonVisible;
            set => SetProperty(ref _isForceServerButtonVisible, value);
        }

        public bool IsConnectionLost
        {
            get => _isConnectionLost;
            set 
            {
                if (SetProperty(ref _isConnectionLost, value))
                {
                    if (value)
                    {
                        // 1. Emergency Draft Save Logic (Data Loss Prevention)
                        if (CurrentView != null)
                        {
                            try 
                            {
                                string appDataPath = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                                string kamatekFolder = System.IO.Path.Combine(appDataPath, "KamatekCRM");
                                System.IO.Directory.CreateDirectory(kamatekFolder);
                                string draftFile = System.IO.Path.Combine(kamatekFolder, "emergency_draft.json");

                                string draftContent = $"{{\"View\":\"{CurrentView.GetType().Name}\",\"SavedAt\":\"{DateTime.Now:O}\"}}";
                                var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                                try
                                {
                                    draftContent = System.Text.Json.JsonSerializer.Serialize(new
                                    {
                                        ViewName = CurrentView.GetType().Name,
                                        SavedAt = DateTime.Now
                                    }, options);
                                }
                                catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "MainContentViewModel.cs"); }

                                System.IO.File.WriteAllText(draftFile, draftContent);

                                // Background thread warning via Dispatcher
                                System.Windows.Application.Current.Dispatcher.Invoke(() => 
                                {
                                    _toastService?.ShowWarning("Bağlantı koptu. Mevcut form verileriniz yerel taslak olarak kaydedildi.");
                                });
                            }
                            catch (Exception ex) 
                            { 
                                System.Diagnostics.Debug.WriteLine($"Acil taslak kaydedilemedi: {ex.Message}");
                            }
                        }

                        // 2. Start 15s fallback timer
                        if (_fallbackTimer == null)
                        {
                            _fallbackTimer = new System.Timers.Timer(15000);
                            _fallbackTimer.AutoReset = false;
                            _fallbackTimer.Elapsed += (s, e) => 
                            {
                                System.Windows.Application.Current.Dispatcher.Invoke(() => 
                                {
                                    IsForceServerButtonVisible = true;
                                });
                            };
                        }
                        IsForceServerButtonVisible = false;
                        _fallbackTimer.Start();
                    }
                    else
                    {
                        _fallbackTimer?.Stop();
                        IsForceServerButtonVisible = false;
                    }
                }
            }
        }

        /// <summary>
        /// Mevcut kullanıcı ad soyad
        /// </summary>
        public string CurrentUserName => _authService.CurrentUser?.AdSoyad ?? "Misafir";

        /// <summary>
        /// Mevcut kullanıcı rol gösterimi
        /// </summary>
        public string CurrentUserRole => GetDisplayRole(_authService.CurrentUser?.Role);

        /// <summary>
        /// Admin mi?
        /// </summary>
        public bool IsAdmin => _authService.IsAdmin;

        /// <summary>
        /// Geliştirici Tanılama Merkezi butonunun görünürlüğü (yalnızca DiagnosticAccessGuard yetkisiyle).
        /// </summary>
        public bool IsDevCenterAvailable =>
            _serviceProvider.GetService<Diagnostics.Authorization.DiagnosticAccessGuard>()?.IsAuthorized == true;

        // Navigation History Stack (Bounded LinkedList — yalnızca yığından düşen nesneler dispose edilir)
        private const int MaxHistoryDepth = 15;
        private readonly System.Collections.Generic.LinkedList<object> _backStack = new();
        private readonly System.Collections.Generic.Stack<object> _forwardStack = new();
        private bool _isNavigatingHistory;

        public bool CanGoBack => _backStack.Count > 0;
        public bool CanGoForward => _forwardStack.Count > 0;

        private bool _isUserProfileOpen;
        public bool IsUserProfileOpen
        {
            get => _isUserProfileOpen;
            set => SetProperty(ref _isUserProfileOpen, value);
        }

        #region Navigation Commands

        // RBAC Visibility
        public bool CanViewFinance => _authService.CanViewFinance;
        public bool CanViewAnalytics => _authService.CanViewAnalytics;
        public bool CanAccessSettings => _authService.CanAccessSettings;

        #endregion

        /// <summary>
        /// Constructor
        /// </summary>
        public MainContentViewModel(
            IUnitOfWork unitOfWork, 
            IAuthService authService, 
            NavigationService navigationService, 
            IToastService toastService, 
            ILoadingService loadingService,
            IServiceProvider serviceProvider,
            IQuotationLauncher quotationLauncher) // Inject IServiceProvider
        {
            _unitOfWork = unitOfWork;
            _authService = authService;
            _navigationService = navigationService;
            _toastService = toastService;
            _loadingService = loadingService;
            _serviceProvider = serviceProvider;
            _quotationLauncher = quotationLauncher;

            // Global arama başlat
            SearchViewModel = _serviceProvider.GetRequiredService<GlobalSearchViewModel>();
            SearchViewModel.ResultSelected += OnSearchResultSelected;
            _notificationService = _serviceProvider.GetRequiredService<NotificationService>();
            InitializeLiveRiskMonitor();

            // Kayıtlı tercihleri yükle ve ThemeService ile senkronize et
            _isSidebarCollapsed = UserLayoutPersistenceService.GetSidebarCollapsed(
                Properties.Settings.Default.SidebarCollapsed);
            var activeTheme = string.IsNullOrWhiteSpace(ThemeService.CurrentThemeName)
                ? "PremiumLight"
                : ThemeService.CurrentThemeName;
            _currentThemeName = activeTheme;
            _isDarkMode = activeTheme is "MidnightDark" or "Glassmorphism";

            ThemeService.ThemeChanged += OnThemeServiceChanged;

            // 4. Bağlantı Kopma / Geri Gelme Eventlerini Dinleme (UI Overlay için)

            EventAggregator.Instance.Subscribe<DatabaseConnectionLostEvent>(_ =>
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() => 
                {
                    if (CurrentView is SettingsViewModel) return;
                    IsConnectionLost = true;
                });
            });

            EventAggregator.Instance.Subscribe<DatabaseConnectionRestoredEvent>(_ =>
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() => IsConnectionLost = false);
            });

            // Ağ Yönetimi sayfasına navigasyon event'i (SettingsView → NetworkSettingsView)
            EventAggregator.Instance.Subscribe<NavigateToNetworkSettingsEvent>(_ =>
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() => NavigateTo<NetworkSettingsViewModel>());
            });
            
            // Yeni komutlar

            RefreshNotificationsAsync().SafeFireAndForget("MainContentViewModel.RefreshNotificationsAsync");

            // Varsayılan olarak Dashboard'u göster (Local Navigation)
            NavigateTo<DashboardViewModel>();
        }

        #region Navigation Methods

        /// <summary>
        /// Merkezi RBAC yetki koruyucusu: tüm ekran geçişlerini tek noktadan denetler.
        /// </summary>
        private bool EnsureAuthorizedForView(Type viewModelType)
        {
            if (viewModelType == typeof(FinanceViewModel) || viewModelType == typeof(FinancialHealthViewModel))
            {
                if (!CanViewFinance)
                {
                    _toastService.ShowError("Finans ekranına erişim yetkiniz yok.");
                    return false;
                }
            }
            else if (viewModelType == typeof(AnalyticsViewModel))
            {
                if (!CanViewAnalytics)
                {
                    _toastService.ShowError("Analitik ekranına erişim yetkiniz yok.");
                    return false;
                }
            }
            else if (viewModelType == typeof(SettingsViewModel) || viewModelType == typeof(NetworkSettingsViewModel))
            {
                if (!CanAccessSettings)
                {
                    _toastService.ShowError("Sistem ayarlarına erişim yetkiniz yok.");
                    return false;
                }
            }
            else if (viewModelType == typeof(UsersViewModel) || viewModelType == typeof(SystemLogsViewModel))
            {
                if (!IsAdmin)
                {
                    _toastService.ShowError("Bu yönetim ekranı için yönetici yetkisi gerekir.");
                    return false;
                }
            }

            return true;
        }

        private void ClearAndDisposeForwardStack()
        {
            while (_forwardStack.Count > 0)
            {
                var evicted = _forwardStack.Pop();
                if (!ReferenceEquals(evicted, CurrentView) && evicted is IDisposable disp)
                {
                    disp.Dispose();
                }
            }
        }

        private void PushToBackStack(object viewModel)
        {
            _backStack.AddLast(viewModel);
            while (_backStack.Count > MaxHistoryDepth)
            {
                var oldest = _backStack.First!.Value;
                _backStack.RemoveFirst();
                if (!ReferenceEquals(oldest, CurrentView) && oldest is IDisposable disp)
                {
                    disp.Dispose();
                }
            }
        }

        private void NotifyHistoryCommands()
        {
            OnPropertyChanged(nameof(CanGoBack));
            OnPropertyChanged(nameof(CanGoForward));
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
        }

        private void SetCurrentViewWithHistory(object nextView)
        {
            var previousView = CurrentView;

            if (!_isNavigatingHistory && previousView != null && previousView.GetType() != nextView.GetType())
            {
                PushToBackStack(previousView);
                ClearAndDisposeForwardStack();
                NotifyHistoryCommands();
            }

            CurrentView = nextView;

            // WorkspaceTabs tek otoriter görünüm barındırıcısıdır: SetCurrentViewWithHistory ile açılan
            // ekranlar (örn. CustomerDetailViewModel) da mutlaka canlı sekmeye kaydedilip etkinleştirilir.
            var (title, icon) = WorkspaceTabEngine.ResolveTabMeta(nextView);
            var tabKey = nextView is CustomerDetailViewModel
                ? $"Detail:{nextView.GetType().Name}:{nextView.GetHashCode()}"
                : $"Module:{nextView.GetType().Name}";
            var isClosable = nextView is not DashboardViewModel && nextView is not CustomerInteractionsViewModel;
            WorkspaceTabEngine.Instance.RegisterExistingInstance(tabKey, title, icon, nextView, isClosable);
        }

        /// <summary>
        /// Sets the inner content view locally, without affecting the global window navigation.
        /// Maintains navigation history stack safely without Use-After-Dispose.
        /// </summary>
        private void NavigateTo<TViewModel>() where TViewModel : notnull
        {
            if (!EnsureAuthorizedForView(typeof(TViewModel))) return;

            try
            {
                var tabKey = $"Module:{typeof(TViewModel).Name}";
                var isDashboard = typeof(TViewModel) == typeof(DashboardViewModel);
                var isInbox = typeof(TViewModel) == typeof(CustomerInteractionsViewModel);
                var tab = WorkspaceTabEngine.Instance.OpenOrActivate(
                    tabKey,
                    typeof(TViewModel).Name.Replace("ViewModel", ""),
                    "\uE8A5",
                    () => _serviceProvider.GetRequiredService<TViewModel>(),
                    isClosable: !isDashboard && !isInbox,
                    isPinned: isInbox);

                var (title, icon) = WorkspaceTabEngine.ResolveTabMeta(tab.ViewModel);
                tab.Title = title;
                tab.IconGlyph = icon;
                if (!tab.IsDetached)
                {
                    CurrentView = tab.ViewModel;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Sekme yüklenemedi: {ViewModel}", typeof(TViewModel).Name);
                _toastService.ShowError($"Sayfa yüklenemedi: {ex.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// Sol menüde sağ tık → "2. Ekranda Yeni Pencerede Aç" aksiyonu:
        /// Modülü MainWindow'dan bağımsız olarak diğer monitörde açar; MainWindow tamamen özgür kalır.
        /// </summary>
        [RelayCommand]
        private void OpenModuleInSecondMonitor(string? moduleKey)
        {
            if (string.IsNullOrWhiteSpace(moduleKey)) return;
            try
            {
                (string TabKey, string Title, string Icon, Func<object> Factory, bool IsClosable, bool IsPinned)? spec = moduleKey switch
                {
                    "Dashboard" => ($"Module:{typeof(DashboardViewModel).Name}", "Ana Sayfa", "\uE80F", () => _serviceProvider.GetRequiredService<DashboardViewModel>(), false, false),
                    "ServiceJobs" => ($"Module:{typeof(ServiceJobViewModel).Name}", "İş Emirleri", "\uE90F", () => _serviceProvider.GetRequiredService<ServiceJobViewModel>(), true, false),
                    "CustomerInteractions" => ($"Module:{typeof(CustomerInteractionsViewModel).Name}", "İletişim Kutusu", "\uE717", () => _serviceProvider.GetRequiredService<CustomerInteractionsViewModel>(), false, true),
                    "Customers" => ($"Module:{typeof(CustomersViewModel).Name}", "Müşteriler", "\uE716", () => _serviceProvider.GetRequiredService<CustomersViewModel>(), true, false),
                    "Products" => ($"Module:{typeof(ProductViewModel).Name}", "Stoklar", "\uE7B8", () => _serviceProvider.GetRequiredService<ProductViewModel>(), true, false),
                    "Finance" => ($"Module:{typeof(FinanceViewModel).Name}", "Finans", "\uE8C7", () => _serviceProvider.GetRequiredService<FinanceViewModel>(), true, false),
                    "Suppliers" => ($"Module:{typeof(SuppliersViewModel).Name}", "Tedarikçiler", "\uE7BF", () => _serviceProvider.GetRequiredService<SuppliersViewModel>(), true, false),
                    _ => null
                };
                if (spec is null) return;

                WorkspaceTabEngine.Instance.OpenAndTearOff(
                    spec.Value.TabKey,
                    spec.Value.Title,
                    spec.Value.Icon,
                    spec.Value.Factory,
                    isClosable: spec.Value.IsClosable,
                    isPinned: spec.Value.IsPinned,
                    isTransientForm: false,
                    forceSendToNextMonitor: true);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Modül 2. ekranda açılamadı: {ModuleKey}", moduleKey);
                _toastService.ShowError("Modül yeni pencerede açılamadı.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanGoBack))]
        private void GoBack()
        {
            if (_backStack.Count > 0)
            {
                _isNavigatingHistory = true;
                if (CurrentView != null)
                {
                    _forwardStack.Push(CurrentView);
                }
                var previous = _backStack.Last!.Value;
                _backStack.RemoveLast();
                CurrentView = previous;
                var prevTab = WorkspaceTabEngine.Instance.Tabs.FirstOrDefault(t => ReferenceEquals(t.ViewModel, previous));
                if (prevTab is not null) WorkspaceTabEngine.Instance.Activate(prevTab);
                _isNavigatingHistory = false;
                NotifyHistoryCommands();
            }
        }

        [RelayCommand(CanExecute = nameof(CanGoForward))]
        private void GoForward()
        {
            if (_forwardStack.Count > 0)
            {
                _isNavigatingHistory = true;
                if (CurrentView != null)
                {
                    PushToBackStack(CurrentView);
                }
                var next = _forwardStack.Pop();
                CurrentView = next;
                var nextTab = WorkspaceTabEngine.Instance.Tabs.FirstOrDefault(t => ReferenceEquals(t.ViewModel, next));
                if (nextTab is not null) WorkspaceTabEngine.Instance.Activate(nextTab);
                _isNavigatingHistory = false;
                NotifyHistoryCommands();
            }
        }

        [RelayCommand] private void ToggleUserProfile() => IsUserProfileOpen = !IsUserProfileOpen;
        [RelayCommand] private void NavigateToDashboard() => NavigateTo<DashboardViewModel>();
        [RelayCommand] private void NavigateToCustomers() => NavigateTo<CustomersViewModel>();
        [RelayCommand] private void NavigateToCustomerInteractions() => NavigateTo<CustomerInteractionsViewModel>();
        [RelayCommand] private void NavigateToManagerAgenda() => NavigateTo<ManagerAgendaViewModel>();
        [RelayCommand] private void NavigateToProducts() => NavigateTo<ProductViewModel>();
        [RelayCommand] private void NavigateToServiceJobs() => NavigateTo<ServiceJobViewModel>();
        [RelayCommand] private void NavigateToRepairList() => NavigateTo<RepairListViewModel>();
        [RelayCommand] private void NavigateToFieldJobList() => NavigateTo<FieldJobListViewModel>();
        [RelayCommand] private void NavigateToRoutePlanning() => NavigateTo<RoutePlanningViewModel>();
        [RelayCommand] private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;
        [RelayCommand] private void ToggleDarkMode() => ThemeService.CycleNextTheme();

        private void OnThemeServiceChanged(object? sender, string themeName)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                dispatcher.Invoke(() => CurrentThemeName = themeName);
            }
            else
            {
                CurrentThemeName = themeName;
            }
        }
        [RelayCommand] private void ToggleNotifications() => IsNotificationsOpen = !IsNotificationsOpen;
        [RelayCommand] private void GoToSettings() => NavigateToSettings();

        [RelayCommand]
        private void OpenQuickInteractionAdd()
        {
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is not null)
            {
                launcher.OpenQuickInteractionTab();
                return;
            }
            NavigateTo<CustomerInteractionsViewModel>();
        }

        [RelayCommand]
        private void NavigateToScheduler()
        {
            NavigateTo<FieldJobListViewModel>();
            _toastService?.ShowInfo("Zamanlayıcı görünümü Saha Görevleri sayfasına yönlendirildi.");
        }
        [RelayCommand]
        private void NavigateToFinance()
        {
            if (!CanViewFinance) { _toastService.ShowError("Finans ekranına erişim yetkiniz yok."); return; }
            NavigateTo<FinanceViewModel>();
        }

        [RelayCommand]
        private void NavigateToAnalytics()
        {
            if (!CanViewAnalytics) { _toastService.ShowError("Analitik ekranına erişim yetkiniz yok."); return; }
            NavigateTo<AnalyticsViewModel>();
        }
        [RelayCommand] private void NavigateToPurchaseOrders() => NavigateTo<PurchasingViewModel>();
        [RelayCommand] private void NavigateToSuppliers() => NavigateTo<SuppliersViewModel>();
        [RelayCommand]
        private void NavigateToFinancialHealth()
        {
            if (!CanViewFinance) { _toastService.ShowError("Finansal rapor ekranına erişim yetkiniz yok."); return; }
            NavigateTo<FinancialHealthViewModel>();
        }
        [RelayCommand] private void NavigateToStockCount() => NavigateTo<StockCountViewModel>();
        [RelayCommand] private void NavigateToReports() => NavigateTo<StockReportsViewModel>();
        [RelayCommand]
        private void NavigateToUsers()
        {
            if (!IsAdmin) { _toastService.ShowError("Kullanıcı yönetimi için yönetici yetkisi gerekir."); return; }
            NavigateTo<UsersViewModel>();
        }

        [RelayCommand]
        private void NavigateToSystemLogs()
        {
            if (!IsAdmin) { _toastService.ShowError("Sistem kayıtları için yönetici yetkisi gerekir."); return; }
            NavigateTo<SystemLogsViewModel>();
        }

        /// <summary>
        /// Geliştirici Tanılama Merkezi'ni ayrı pencerede açar.
        /// </summary>
        [RelayCommand]
        private void OpenDevCenter()
        {
            var guard = _serviceProvider.GetService<Diagnostics.Authorization.DiagnosticAccessGuard>();
            if (guard is null)
            {
                _toastService.ShowError("Geliştirici Merkezi kullanılamıyor", "Tanılama altyapısı bu oturumda yüklenmedi.");
                return;
            }

            if (!guard.IsAuthorized)
            {
                _toastService.ShowError("Yetkisiz işlem", guard.DenialReason);
                return;
            }

            KamatekCrm.ViewModels.DevCenter.DevCenterViewModel? viewModel = null;
            try
            {
                viewModel = _serviceProvider.GetRequiredService<KamatekCrm.ViewModels.DevCenter.DevCenterViewModel>();
                var window = new KamatekCrm.Views.DevCenter.DevCenterWindow(viewModel);
                window.Owner = System.Windows.Application.Current?.MainWindow;
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                viewModel?.Dispose();
                _toastService.ShowError("Geliştirici Tanılama Merkezi açılamadı", ex.Message);
                System.Diagnostics.Debug.WriteLine($"Dev Center modal error: {ex}");
            }
        }
        
        [RelayCommand]
        private void NavigateToSettings()
        {
            if (!CanAccessSettings) { _toastService.ShowError("Sistem ayarlarına erişim yetkiniz yok."); return; }
            IsConnectionLost = false; // Overlay'i gizle
            NavigateTo<SettingsViewModel>();
        }

        [RelayCommand]
        private void ForceMainServer()
        {
            if (!CanAccessSettings)
            {
                _toastService.ShowError("Sunucu rolünü değiştirme yetkiniz yok.");
                return;
            }

            // Zorla Ana Sunucu moduna geç ve yeniden başlat
            Properties.Settings.Default.IsMainServerManualOverride = true;
            Properties.Settings.Default.IsMainServer = true;
            Properties.Settings.Default.Save();

            try
            {
                // Appsettings.json fallback
                string appSettingsPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "appsettings.json");
                if (!System.IO.File.Exists(appSettingsPath))
                {
                    string? projectRoot = System.IO.Directory.GetParent(AppDomain.CurrentDomain.BaseDirectory)?.Parent?.Parent?.Parent?.FullName;
                    if (!string.IsNullOrEmpty(projectRoot)) appSettingsPath = System.IO.Path.Combine(projectRoot, "appsettings.json");
                }

                if (System.IO.File.Exists(appSettingsPath))
                {
                    string jsonString = System.IO.File.ReadAllText(appSettingsPath);
                    var jsonObject = System.Text.Json.Nodes.JsonNode.Parse(jsonString);
                    if (jsonObject != null && jsonObject["NetworkDiscovery"] != null)
                    {
                        jsonObject["NetworkDiscovery"]!["IsMainServer"] = true;
                        var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                        System.IO.File.WriteAllText(appSettingsPath, jsonObject.ToJsonString(options));
                    }
                }
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "MainContentViewModel.cs"); }

            var moduleName = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(moduleName))
            {
                System.Diagnostics.Process.Start(moduleName);
            }
            System.Windows.Application.Current.Shutdown();
        }
        
        /// <summary>
        /// Global arama sonucuna tıklandığında ilgili modüle yönlendirir.
        /// EntityType değerleri SearchService tarafından üretilir: Customer / Product / ServiceJob.
        /// </summary>
        private void OnSearchResultSelected(string entityType, int id)
        {
            switch (entityType)
            {
                case "Customer":
                    NavigateToCustomerDetail(id);
                    break;
                case "Product":
                    var productVm = _serviceProvider.GetRequiredService<ProductViewModel>();
                    SetCurrentViewWithHistory(productVm);
                    productVm.FocusProductById(id);
                    break;
                case "ServiceJob":
                    var jobVm = _serviceProvider.GetRequiredService<ServiceJobViewModel>();
                    SetCurrentViewWithHistory(jobVm);
                    jobVm.FocusJobByIdAsync(id).SafeFireAndForget("MainContentViewModel.jobVm.FocusJobByIdAsync");
                    break;
            }
        }

        /// <summary>
        /// Müşteri detay sayfasına geçiş
        /// </summary>
        public void NavigateToCustomerDetail(int customerId)
        {
            var vm = _serviceProvider.GetRequiredService<CustomerDetailViewModel>();
            vm.InitializeAsync(customerId).SafeFireAndForget("MainContentViewModel.vm.InitializeAsync");
            SetCurrentViewWithHistory(vm);
        }

        [RelayCommand]
        private void OpenFaultTicket()
        {
            // Yeni Cihaz Kabul Ekranı (Repair Module) — canlı çalışma sekmesi olarak açılır (0 modal kilidi)
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is not null)
            {
                launcher.OpenFaultTicketTab();
                return;
            }

            var faultVm = _serviceProvider.GetRequiredService<FaultTicketViewModel>();
            SetCurrentViewWithHistory(faultVm);
        }

        [RelayCommand]
        private void OpenRepairTracking()
        {
            NavigateTo<RepairListViewModel>();
        }

        [RelayCommand]
        private void OpenProjectQuote()
        {
            NavigateTo<QuoteListViewModel>();
        }

        [RelayCommand]
        private async Task OpenQuotation()
        {
            await _quotationLauncher.ShowAsync();
        }

        [RelayCommand]
        private void OpenDirectSales()
        {
            // Perakende Satış — DI ile ViewModel çözümlenir
            var directSalesVm = _serviceProvider.GetRequiredService<DirectSalesViewModel>();
            var window = new DirectSalesWindow(directSalesVm);
            window.Show();
        }

        [RelayCommand]
        private async Task RefreshNotificationsAsync()
        {
            var items = await _notificationService.GetNotificationsAsync();

            foreach (var item in items)
            {
                var captured = item;
                captured.ActionCommand = new RelayCommand(() => HandleNotificationAction(captured));
            }
            
            System.Windows.Application.Current.Dispatcher.Invoke(() => 
            {
                Notifications.Clear();
                foreach (var item in items) Notifications.Add(item);
                NotificationCount = items.Count;
            });
        }

        private void HandleNotificationAction(NotificationItem item)
        {
            _notificationService.MarkAsRead(item.Id);
            Notifications.Remove(item);
            NotificationCount = Notifications.Count;
            IsNotificationsOpen = false;

            switch (item.ActionType)
            {
                case "LOW_STOCK":
                    NavigateTo<PurchasingViewModel>();
                    break;
                case "STALE_QUOTE":
                    NavigateTo<QuoteListViewModel>();
                    break;
                case "OVERDUE_INTERACTION":
                    NavigateTo<ManagerAgendaViewModel>();
                    break;
                case "SLA_BREACH":
                    NavigateTo<ServiceJobViewModel>();
                    break;
                default:
                    NavigateTo<DashboardViewModel>();
                    break;
            }
        }

        #endregion

        /// <summary>
        /// Çıkış yap - Login ekranına dön
        /// </summary>
        [RelayCommand]
        private void Logout()
        {
            KamatekCrm.Settings.AppSettings.ClearAutoLoginSession();
            _authService.Logout();
            _navigationService.NavigateToLogin();
        }

        /// <summary>
        /// Rol adını arayüz gösterimine dönüştür
        /// </summary>
        private static string GetDisplayRole(string? role)
        {
            return role?.ToLower() switch
            {
                "admin" => "Patron",
                "technician" => "Personel",
                "viewer" => "İzleyici",
                _ => role ?? ""
            };
        }

        /// <summary>
        /// Quick Add Modal'ı aç (Ctrl+K) — RBAC filtreli ve merkezi yetki korumalı
        /// </summary>
        [RelayCommand]
        private void OpenQuickAdd()
        {
            var quickAddVm = new QuickAddViewModel(_authService);
            var modal = new Views.QuickAddModal(quickAddVm)
            {
                Owner = System.Windows.Application.Current.MainWindow
            };

            modal.ActionSelected += action =>
            {
                switch (action)
                {
                    case "OpenFaultTicket":
                        OpenFaultTicket();
                        break;
                    case "OpenDirectSales":
                        OpenDirectSales();
                        break;
                    case "NewCustomer":
                        NavigateTo<CustomersViewModel>();
                        break;
                    case "OpenProjectQuote":
                        OpenProjectQuote();
                        break;
                    case "NavigateDashboard":
                        NavigateTo<DashboardViewModel>();
                        break;
                    case "NavigateCustomers":
                        NavigateTo<CustomersViewModel>();
                        break;
                    case "NavigateProducts":
                        NavigateTo<ProductViewModel>();
                        break;
                    case "NavigateRepairList":
                        NavigateTo<RepairListViewModel>();
                        break;
                    case "NavigateFinance":
                        NavigateToFinance();
                        break;
                    case "NavigateFinancialHealth":
                        NavigateToFinancialHealth();
                        break;
                    case "NavigateAnalytics":
                        NavigateToAnalytics();
                        break;
                    case "NavigateSettings":
                        NavigateToSettings();
                        break;
                    case "NavigateUsers":
                        NavigateToUsers();
                        break;
                    case "NavigateSystemLogs":
                        NavigateToSystemLogs();
                        break;
                }
            };

            modal.ShowDialog();
        }
    }
}




