using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;

namespace KamatekCrm
{
    /// <summary>
    /// Tek vücut Workspace Shell ana penceresi:
    /// 36px ince başlık çubuğu, Zero-Loss sekme şeridi, Ctrl+K Evrensel Komut Paleti,
    /// canlı risk rozeti, Win32 Maximized görev çubuğu koruması ve global kısayol iskeleti.
    /// </summary>
    public partial class MainWindow : Window
    {
        private readonly NavigationService _navigationService;
        private readonly ICustomerReadService? _customerReadService;
        private readonly IServiceJobReadService? _serviceJobReadService;
        private readonly ISavedViewService? _savedViewService;
        private readonly IProjectQuoteReadService? _projectQuoteReadService;
        private readonly IServiceProvider? _serviceProvider;
        private readonly DebouncedSearchController _paletteSearchDebouncer = new(220);
        private List<WorkspaceCommandItem> _allPaletteCommands = new();
        private bool _shutdownReady;
        private bool _shutdownInProgress;

        public MainWindow(
            NavigationService navigationService,
            ToastViewModel toastViewModel,
            LoadingViewModel loadingViewModel,
            ICustomerReadService? customerReadService = null,
            IServiceJobReadService? serviceJobReadService = null,
            ISavedViewService? savedViewService = null,
            IProjectQuoteReadService? projectQuoteReadService = null,
            IServiceProvider? serviceProvider = null)
        {
            InitializeComponent();
            MaxHeight = SystemParameters.WorkArea.Height;
            MaxWidth = SystemParameters.WorkArea.Width;
            Closing += async (s, e) =>
            {
                if (_shutdownReady) return;
                e.Cancel = true;
                if (_shutdownInProgress) return;
                _shutdownInProgress = true;
                try
                {
                    if (Application.Current is App app)
                    {
                        await app.ShutdownAsync();
                    }
                }
                finally
                {
                    _shutdownReady = true;
                    Application.Current.Shutdown();
                }
            };
            _navigationService = navigationService;
            _customerReadService = customerReadService;
            _serviceJobReadService = serviceJobReadService;
            _savedViewService = savedViewService;
            _projectQuoteReadService = projectQuoteReadService;
            _serviceProvider = serviceProvider;

            DataContext = navigationService;
            ToastControl.DataContext = toastViewModel;
            LoadingControl.DataContext = loadingViewModel;

            // 36px chrome şeridindeki bildirim zili aktif MainContentViewModel'e bağlanır
            UpdateChromeBindings();
            _navigationService.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(NavigationService.CurrentView))
                {
                    UpdateChromeBindings();
                }
            };

            // Zero-Loss sekme şeridi bağlama
            WorkspaceTabStrip.ItemsSource = WorkspaceTabEngine.Instance.Tabs;
            WorkspaceTabEngine.Instance.ActiveTabChanged += OnActiveTabChanged;
            WorkspaceTabEngine.Instance.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(WorkspaceTabEngine.LiveRiskCount))
                {
                    Dispatcher.Invoke(() => LiveRiskChip.Count = WorkspaceTabEngine.Instance.LiveRiskCount);
                }
            };

            // Win32 Maximized görev çubuğu taşma düzeltmesi + konum kalıcılığı
            WindowChromeFixHelper.Attach(this);
            WindowPlacementService.Attach(this, "MainWindow");

            SendToScreenButton.Visibility = MonitorHelper.HasMultipleMonitors
                ? Visibility.Visible
                : Visibility.Collapsed;

            StateChanged += (_, _) =>
            {
                MaximizeRestoreButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            };

            // Pencere seviyesi global kısayol iskeleti (Ctrl+K, Ctrl+S, Esc, F2/F3/F4)
            PreviewKeyDown += MainWindow_PreviewKeyDown;

            // Başka pencereye veya 2. monitöre geçildiğinde Ctrl+K komut paleti asılı kalmasın
            Deactivated += (_, _) => CloseCommandPalette();

            // Ana pencere kapanınca tüm bağımsız 2. ekran pencerelerini temizce kapat (Owner bağımlılığı olmadan)
            Closed += (_, _) => WorkstationWindowRegistry.CloseAll();
        }

        private void OnActiveTabChanged(WorkspaceTabItem tab)
        {
            if (_navigationService.CurrentView is MainContentViewModel mainContentVm &&
                !ReferenceEquals(mainContentVm.CurrentView, tab.ViewModel))
            {
                mainContentVm.CurrentView = tab.ViewModel;
            }
        }

        /// <summary>
        /// Chrome şeridindeki bildirim zili/popup'ının veri bağlamını aktif içerik ViewModel'ine taşır.
        /// </summary>
        private void UpdateChromeBindings()
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(UpdateChromeBindings));
                return;
            }

            if (NotificationBellHost is not null)
            {
                NotificationBellHost.DataContext = _navigationService.CurrentView as MainContentViewModel;
            }
        }

        #region Window Chrome & Tab Strip Actions

        private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e) =>
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e) =>
            MonitorHelper.SendToNextMonitor(this, maximize: true);

        private void TabPill_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: WorkspaceTabItem tab })
            {
                return;
            }

            // Orta tık: sekme kapatılabilirse kapat
            if (e.ChangedButton == MouseButton.Middle)
            {
                if (tab.IsClosable)
                {
                    WorkspaceTabEngine.Instance.Close(tab);
                }
                e.Handled = true;
                return;
            }

            if (e.ChangedButton != MouseButton.Left)
            {
                return;
            }

            // Tear-Off / Kapat düğmelerine yapılan tıklamalar sekme aktivasyonuna dönüşmesin
            if (IsWithinButton(e.OriginalSource as DependencyObject))
            {
                return;
            }

            WorkspaceTabEngine.Instance.Activate(tab);
            e.Handled = true;
        }

        private static bool IsWithinButton(DependencyObject? source)
        {
            while (source is not null)
            {
                if (source is Button)
                {
                    return true;
                }

                source = source is Visual
                    ? VisualTreeHelper.GetParent(source)
                    : LogicalTreeHelper.GetParent(source);
            }

            return false;
        }

        private void TabTearOffButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: WorkspaceTabItem tab })
            {
                WorkspaceTabEngine.Instance.TearOff(tab);
                e.Handled = true;
            }
        }

        private void TabCloseButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { Tag: WorkspaceTabItem tab })
            {
                WorkspaceTabEngine.Instance.Close(tab);
                e.Handled = true;
            }
        }

        private void LiveRiskChip_Click(object sender, RoutedEventArgs e)
        {
            if (_navigationService.CurrentView is MainContentViewModel mainContentVm)
            {
                mainContentVm.NavigateToServiceJobsCommand.Execute(null);
            }
        }

        private async void LanSyncChip_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var svc = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                    .GetService<KamatekCrm.Services.LanSync.IPostgresLanSyncService>(App.ServiceProvider);
                if (svc is not null)
                {
                    await svc.ReconnectAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LanSyncChip_Click: {ex.Message}");
            }
        }

        #endregion

        #region Global Keyboard Shortcuts (Ctrl+K, Ctrl+S, Esc, F2/F3/F4)

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            // Sekme ergonomisi: Ctrl+W kapat, Ctrl+Tab ileri, Ctrl+Shift+Tab geri
            if (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control)
            {
                WorkspaceTabEngine.Instance.CloseActiveTab();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
            {
                WorkspaceTabEngine.Instance.ActivatePreviousTab();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab && Keyboard.Modifiers == ModifierKeys.Control)
            {
                WorkspaceTabEngine.Instance.ActivateNextTab();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                ToggleCommandPalette();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (CommandPaletteOverlay.Visibility == Visibility.Visible)
                {
                    CloseCommandPalette();
                    e.Handled = true;
                    return;
                }

                if (TryCloseActiveTabDrawer())
                {
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (TrySaveActiveTab())
                {
                    e.Handled = true;
                    return;
                }
            }

            if (_navigationService.CurrentView is MainContentViewModel contentVm && Keyboard.Modifiers == ModifierKeys.None)
            {
                if (e.Key == Key.F2)
                {
                    contentVm.NavigateToCustomerInteractionsCommand.Execute(null);
                    if (WorkspaceTabEngine.Instance.ActiveTab?.ViewModel is CustomerInteractionsViewModel ivm)
                        ivm.OpenNewDrawer();
                    e.Handled = true;
                }
                else if (e.Key == Key.F3)
                {
                    contentVm.NavigateToServiceJobsCommand.Execute(null);
                    if (WorkspaceTabEngine.Instance.ActiveTab?.ViewModel is ServiceJobViewModel sjvm &&
                        sjvm.OpenNewJobFormCommand?.CanExecute(null) == true)
                        sjvm.OpenNewJobFormCommand.Execute(null);
                    e.Handled = true;
                }
                else if (e.Key == Key.F4)
                {
                    contentVm.OpenProjectQuoteCommand.Execute(null);
                    if (WorkspaceTabEngine.Instance.ActiveTab?.ViewModel is QuoteListViewModel qvm &&
                        qvm.NewQuoteCommand?.CanExecute(null) == true)
                        qvm.NewQuoteCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }

        private bool TrySaveActiveTab()
        {
            var activeVm = WorkspaceTabEngine.Instance.ActiveTab?.ViewModel;
            if (activeVm is NewServiceJobTabViewModel wrapper)
            {
                activeVm = wrapper.Inner;
            }
            if (activeVm is null) return false;

            string[] saveCommandNames =
            {
                "SaveCommand", "SaveShortcutCommand", "SaveServiceJobCommand",
                "SaveSupplierCommand", "SaveCustomerCommand", "SaveProductCommand",
                "SaveQuoteCommand", "SaveInteractionCommand", "ConfirmCommand"
            };

            var type = activeVm.GetType();
            foreach (var name in saveCommandNames)
            {
                var prop = type.GetProperty(name);
                if (prop?.GetValue(activeVm) is ICommand cmd && cmd.CanExecute(null))
                {
                    cmd.Execute(null);
                    return true;
                }
            }
            return false;
        }

        private bool TryCloseActiveTabDrawer()
        {
            var activeVm = WorkspaceTabEngine.Instance.ActiveTab?.ViewModel;
            if (activeVm is CustomerInteractionsViewModel ivm && ivm.IsDrawerOpen)
            {
                ivm.CloseDrawer();
                return true;
            }
            return false;
        }

        #endregion

        #region Universal Command Palette (Ctrl+K)

        private void CommandPaletteTriggerButton_Click(object sender, RoutedEventArgs e) => ToggleCommandPalette();

        private void ToggleCommandPalette()
        {
            if (CommandPaletteOverlay.Visibility == Visibility.Visible)
            {
                CloseCommandPalette();
                return;
            }

            RebuildPaletteCommands();
            CommandPaletteSearchBox.Text = string.Empty;
            CommandPaletteList.ItemsSource = _allPaletteCommands;
            CommandPaletteOverlay.IsHitTestVisible = true;
            CommandPaletteOverlay.Visibility = Visibility.Visible;
            CommandPaletteSearchBox.Focus();
            if (CommandPaletteList.Items.Count > 0) CommandPaletteList.SelectedIndex = 0;
        }

        private void CloseCommandPalette()
        {
            CommandPaletteOverlay.Visibility = Visibility.Collapsed;
            CommandPaletteOverlay.IsHitTestVisible = false;
        }

        private void RebuildPaletteCommands()
        {
            var list = new List<WorkspaceCommandItem>();
            if (_navigationService.CurrentView is MainContentViewModel vm)
            {
                list.Add(new("> Yeni Keşif", "Hızlı Aksiyon", "F3", () => vm.NavigateToServiceJobsCommand.Execute(null)));
                list.Add(new("> Personel Devri", "Hızlı Aksiyon", "Devir", OpenStaffHandoverCenter));
                list.Add(new("> Yeni İletişim / Talep", "Hızlı Aksiyon", "F2", () => vm.NavigateToCustomerInteractionsCommand.Execute(null)));
                list.Add(new("> Yeni Proje & Fiyat Teklifi", "Hızlı Aksiyon", "F4", () => vm.OpenProjectQuoteCommand.Execute(null)));
                list.Add(new("İş Emirleri", "Günlük Operasyon", "", () => vm.NavigateToServiceJobsCommand.Execute(null)));
                list.Add(new("Proje & Fiyat Teklifi", "Günlük Operasyon", "", () => vm.OpenProjectQuoteCommand.Execute(null)));
                list.Add(new("İletişim & Talepler", "Günlük Operasyon", "", () => vm.NavigateToCustomerInteractionsCommand.Execute(null)));
                list.Add(new("Ana Sayfa", "Genel", "", () => vm.NavigateToDashboardCommand.Execute(null)));
                list.Add(new("Müşteriler & Cari", "CRM", "", () => vm.NavigateToCustomersCommand.Execute(null)));
                list.Add(new("Stoklar / Ürünler", "Stok", "", () => vm.NavigateToProductsCommand.Execute(null)));
                list.Add(new("Finans & Kasa", "Finans", "", () => vm.NavigateToFinanceCommand.Execute(null)));
                list.Add(new("Tedarikçiler & Satın Alma", "Tedarik", "", () => vm.NavigateToSuppliersCommand.Execute(null)));
                list.Add(new("Sol Menüyü Daralt / Genişlet", "Görünüm", "Ctrl+B", () => vm.ToggleSidebarCommand.Execute(null)));
                list.Add(new("Ayarlar", "Sistem", "", () => vm.NavigateToSettingsCommand.Execute(null)));
            }

            foreach (var tab in WorkspaceTabEngine.Instance.Tabs)
            {
                var captured = tab;
                list.Add(new($"Sekmeye Geç: {captured.Title}", "Açık Sekmeler", captured.IsDetached ? "Ayrı Pencere" : "Aktif",
                    () => WorkspaceTabEngine.Instance.Activate(captured)));
            }

            _allPaletteCommands = list;
            LoadSavedViewsIntoPaletteAsync().SafeFireAndForget("MainWindow.LoadSavedViewsIntoPalette");
        }

        private async Task LoadSavedViewsIntoPaletteAsync()
        {
            if (_savedViewService == null || _navigationService.CurrentView is not MainContentViewModel vm) return;
            try
            {
                var res = await _savedViewService.GetByModuleAsync("Customers");
                if (res.IsSuccess && res.Value != null && res.Value.Count > 0)
                {
                    await Dispatcher.InvokeAsync(() =>
                    {
                        foreach (var sv in res.Value)
                        {
                            var captured = sv;
                            if (_allPaletteCommands.Any(c => c.Category == "Kayıtlı Görünüm" && c.Title == captured.Name)) continue;
                            _allPaletteCommands.Add(new WorkspaceCommandItem(
                                captured.Name,
                                "Kayıtlı Görünüm",
                                captured.ModuleKey,
                                () => vm.NavigateToCustomersCommand.Execute(null)));
                        }
                        if (CommandPaletteOverlay.Visibility == Visibility.Visible && string.IsNullOrWhiteSpace(CommandPaletteSearchBox.Text))
                        {
                            CommandPaletteList.ItemsSource = null;
                            CommandPaletteList.ItemsSource = _allPaletteCommands;
                        }
                    });
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ctrl+K paleti için Saved Views yüklenemedi.");
            }
        }

        private void OpenStaffHandoverCenter()
        {
            try
            {
                if (_serviceProvider == null) return;
                if (_serviceProvider.GetService(typeof(IWorkspaceTabLauncher)) is IWorkspaceTabLauncher tabLauncher)
                {
                    tabLauncher.OpenStaffHandoverTab();
                    return;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Personel Devir Merkezi açılırken hata oluştu.");
            }
        }

        private void CommandPaletteSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            var rawQuery = (CommandPaletteSearchBox.Text ?? string.Empty).Trim();
            bool isActionOnly = rawQuery.StartsWith(">", StringComparison.Ordinal);
            bool isJobOnly = rawQuery.StartsWith("#", StringComparison.Ordinal);
            var cleanQuery = (isActionOnly || isJobOnly) ? rawQuery.Substring(1).Trim() : rawQuery;

            var localFiltered = string.IsNullOrWhiteSpace(rawQuery)
                ? _allPaletteCommands
                : _allPaletteCommands.Where(c =>
                    (!isActionOnly || c.Category == "Hızlı Aksiyon") &&
                    (string.IsNullOrEmpty(cleanQuery) ||
                     c.Title.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase) ||
                     c.Category.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase))).ToList();

            CommandPaletteList.ItemsSource = localFiltered;
            if (localFiltered.Count > 0) CommandPaletteList.SelectedIndex = 0;

            if (!isActionOnly && (cleanQuery.Length >= 2 || (isJobOnly && cleanQuery.Length >= 1)))
            {
                _paletteSearchDebouncer.TriggerAsync(ct => SearchPaletteEntitiesAsync(rawQuery, cleanQuery, isJobOnly, localFiltered, ct))
                    .SafeFireAndForget("MainWindow.SearchPaletteEntities");
            }
        }

        private async Task SearchPaletteEntitiesAsync(
            string rawQuery,
            string cleanQuery,
            bool isJobOnly,
            List<WorkspaceCommandItem> baseItems,
            CancellationToken ct)
        {
            if (_navigationService.CurrentView is not MainContentViewModel vm) return;
            var liveResults = new List<WorkspaceCommandItem>(baseItems);
            try
            {
                // 1. İş Emirleri (#... veya metin araması)
                if (_serviceJobReadService != null && (isJobOnly || cleanQuery.Length >= 2))
                {
                    var jobReq = new KamatekCrm.ApplicationCore.DTOs.ServiceJobs.ServiceJobSearchRequest(
                        SearchText: cleanQuery,
                        Status: null,
                        StartDate: null,
                        EndDate: null,
                        Take: 6);
                    var jobRes = await _serviceJobReadService.SearchAsync(jobReq, ct);
                    if (jobRes.IsSuccess && jobRes.Value != null)
                    {
                        foreach (var j in jobRes.Value)
                        {
                            liveResults.Add(new WorkspaceCommandItem(
                                $"#{j.Id} {j.CustomerFullName} — {j.Description}",
                                "İş Emri",
                                j.Status.ToString(),
                                () => vm.NavigateToServiceJobsCommand.Execute(null)));
                        }
                    }
                }

                // 2. Müşteriler
                if (!isJobOnly && _customerReadService != null)
                {
                    var custRes = await _customerReadService.GetPagedAsync(cleanQuery, null, 1, 5, ct);
                    if (custRes.IsSuccess && custRes.Value != null)
                    {
                        foreach (var c in custRes.Value.Items)
                        {
                            liveResults.Add(new WorkspaceCommandItem(
                                $"{c.FullName} ({c.PhoneNumber})",
                                "Müşteri",
                                c.CustomerCode ?? "Cari",
                                () => vm.NavigateToCustomersCommand.Execute(null)));
                        }
                    }
                }

                // 3. Ürünler / SKU / Barkod
                if (!isJobOnly && _serviceJobReadService != null && cleanQuery.Length >= 2)
                {
                    var prodRes = await _serviceJobReadService.SearchProductsAsync(cleanQuery, 5, ct);
                    if (prodRes.IsSuccess && prodRes.Value != null)
                    {
                        foreach (var p in prodRes.Value)
                        {
                            liveResults.Add(new WorkspaceCommandItem(
                                $"{p.ProductName} ({p.Sku})",
                                "Ürün (Stok)",
                                $"{p.SalePrice:N2} ₺",
                                () => vm.NavigateToProductsCommand.Execute(null)));
                        }
                    }
                }

                // 4. Teklifler
                if (!isJobOnly && _projectQuoteReadService != null && cleanQuery.Length >= 2)
                {
                    var quoteRes = await _projectQuoteReadService.GetListAsync(ct);
                    if (quoteRes.IsSuccess && quoteRes.Value != null)
                    {
                        var matchedQuotes = quoteRes.Value
                            .Where(q =>
                                (q.Title != null && q.Title.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase)) ||
                                (q.ProjectCode != null && q.ProjectCode.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase)) ||
                                (q.QuoteNumber != null && q.QuoteNumber.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase)) ||
                                (q.CustomerName != null && q.CustomerName.Contains(cleanQuery, StringComparison.CurrentCultureIgnoreCase)))
                            .Take(5);

                        foreach (var q in matchedQuotes)
                        {
                            liveResults.Add(new WorkspaceCommandItem(
                                $"{q.QuoteNumber ?? q.ProjectCode} — {q.Title} ({q.CustomerName})",
                                "Teklif",
                                $"{q.TotalBudget:N0} ₺",
                                () => vm.OpenProjectQuoteCommand.Execute(null)));
                        }
                    }
                }

                if (ct.IsCancellationRequested) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (CommandPaletteOverlay.Visibility != Visibility.Visible) return;
                    CommandPaletteList.ItemsSource = liveResults;
                    if (liveResults.Count > 0) CommandPaletteList.SelectedIndex = 0;
                });
            }
            catch (OperationCanceledException)
            {
                // Yeni tuş vuruşunda iptal normal akış
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ctrl+K canlı modül araması sırasında hata oluştu (Query={Query}).", rawQuery);
            }
        }

        private void CommandPaletteSearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Down && CommandPaletteList.Items.Count > 0)
            {
                CommandPaletteList.SelectedIndex = Math.Min(CommandPaletteList.Items.Count - 1, CommandPaletteList.SelectedIndex + 1);
                CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Up && CommandPaletteList.Items.Count > 0)
            {
                CommandPaletteList.SelectedIndex = Math.Max(0, CommandPaletteList.SelectedIndex - 1);
                CommandPaletteList.ScrollIntoView(CommandPaletteList.SelectedItem);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                ExecuteSelectedPaletteItem();
                e.Handled = true;
            }
        }

        private void CommandPaletteList_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ExecuteSelectedPaletteItem();
                e.Handled = true;
            }
        }

        private void CommandPaletteList_MouseDoubleClick(object sender, MouseButtonEventArgs e) => ExecuteSelectedPaletteItem();

        private void ExecuteSelectedPaletteItem()
        {
            if (CommandPaletteList.SelectedItem is WorkspaceCommandItem item)
            {
                CloseCommandPalette();
                item.Execute();
            }
        }

        private void CommandPaletteOverlay_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => CloseCommandPalette();

        private void CommandPaletteCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

        #endregion
    }
}
