using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using KamatekCrm.Helpers;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Zero-Loss Workspace Shell içinde canlı tutulan tek bir çalışma sekmesi.
    /// ViewModel bellekte korunur; sekme değiştirirken form/filtre/scroll kaybolmaz.
    /// </summary>
    public sealed partial class WorkspaceTabItem : ObservableObject
    {
        public string TabKey { get; }
        public object ViewModel { get; }
        public bool IsClosable { get; private set; }
        public bool IsTransientForm { get; }

        /// <summary>Kaydedilmemiş değişiklik koruması: false dönerse sekme kapatılmaz.</summary>
        public Func<Task<bool>>? ConfirmCloseAsync { get; set; }

        /// <summary>Form içindeki Kaydet/İptal aksiyonlarının sekmeyi (veya ayrılmış pencereyi) kapatması için tetikleyici.</summary>
        public Action? RequestCloseTab { get; set; }

        internal Window? DetachedWindow { get; set; }
        internal bool ClosePermanentlyRequested { get; set; }

        [ObservableProperty]
        private string _title;

        [ObservableProperty]
        private string _iconGlyph;

        [ObservableProperty]
        private bool _isActive;

        [ObservableProperty]
        private bool _isDetached;

        /// <summary>
        /// Ana pencerede görünür ve etkileşime açık olup olmadığını belirler.
        /// Yalnızca aktif VE koparılmamış (detached değil) sekme görünürdür.
        /// </summary>
        public bool IsVisibleInMainWindow => IsActive && !IsDetached;

        partial void OnIsActiveChanged(bool value) => OnPropertyChanged(nameof(IsVisibleInMainWindow));
        partial void OnIsDetachedChanged(bool value) => OnPropertyChanged(nameof(IsVisibleInMainWindow));

        /// <summary>
        /// Sabitlenmiş sekme mi? Sabit sekmeler kapatılamaz ve şeridin başında kalır.
        /// </summary>
        [ObservableProperty]
        private bool _isPinned;

        public WorkspaceTabItem(
            string tabKey,
            string title,
            string iconGlyph,
            object viewModel,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false)
        {
            TabKey = tabKey;
            _title = title;
            _iconGlyph = iconGlyph;
            ViewModel = viewModel;
            _isPinned = isPinned;
            IsTransientForm = isTransientForm;
            IsClosable = isPinned ? false : isClosable;
        }

        /// <summary>
        /// Sekmeyi sabitler: kapatma devre dışı kalır ve şeridin başında konumlanır.
        /// </summary>
        public void MarkPinned()
        {
            IsPinned = true;
            IsClosable = false;
        }
    }

    /// <summary>
    /// Evrensel Komut Paleti (Ctrl+K) öğesi.
    /// </summary>
    public sealed record WorkspaceCommandItem(
        string Title,
        string Category,
        string ShortcutHint,
        Action Execute);

    /// <summary>
    /// Tüm açık sekmeleri, aktif sekme durumunu ve çift monitör Tear-Off / Reattach
    /// yaşam döngüsünü yöneten merkezi Zero-Loss Sekme Motoru.
    /// </summary>
    public sealed partial class WorkspaceTabEngine : ObservableObject
    {
        public static WorkspaceTabEngine Instance { get; } = new();

        public ObservableCollection<WorkspaceTabItem> Tabs { get; } = new();

        [ObservableProperty]
        private WorkspaceTabItem? _activeTab;

        private WorkspaceTabItem? _previousActiveTab;

        [ObservableProperty]
        private int _liveRiskCount;

        public event Action<WorkspaceTabItem>? ActiveTabChanged;

        private WorkspaceTabEngine() { }

        public WorkspaceTabItem OpenOrActivate(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false)
        {
            var existing = Tabs.FirstOrDefault(t => string.Equals(t.TabKey, tabKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                if (isPinned && !existing.IsPinned)
                {
                    existing.MarkPinned();
                    MoveToPinnedRegion(existing);
                }

                EnsureDetachedStateValid(existing);
                if (existing.IsDetached)
                {
                    if (WorkstationWindowRegistry.TryActivate($"TabTearOff:{existing.TabKey}"))
                    {
                        return existing;
                    }
                    existing.IsDetached = false;
                    existing.DetachedWindow = null;
                }

                Activate(existing);
                return existing;
            }

            var vm = viewModelFactory();
            var tab = new WorkspaceTabItem(tabKey, title, iconGlyph, vm, isClosable, isPinned, isTransientForm);
            tab.RequestCloseTab = () => CloseAsync(tab, skipConfirm: true).SafeFireAndForget("WorkspaceTabEngine.RequestCloseTab");
            AddTab(tab);
            Activate(tab);
            return tab;
        }

        /// <summary>
        /// Tek paylaşılan ViewModel yaşam döngüsüyle sekmeyi açar (varsa mevcut sekmeyi kullanır)
        /// ve doğrudan 2. monitörde bağımsız pencere olarak koparır.
        /// </summary>
        public WorkspaceTabItem OpenAndTearOff(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false,
            bool forceSendToNextMonitor = false)
        {
            var existing = Tabs.FirstOrDefault(t => string.Equals(t.TabKey, tabKey, StringComparison.OrdinalIgnoreCase));
            if (existing is null)
            {
                var vm = viewModelFactory();
                existing = new WorkspaceTabItem(tabKey, title, iconGlyph, vm, isClosable, isPinned, isTransientForm);
                existing.RequestCloseTab = () => CloseAsync(existing, skipConfirm: true).SafeFireAndForget("WorkspaceTabEngine.RequestCloseTab");
                AddTab(existing);
            }

            TearOff(existing, forceSendToNextMonitor);
            return existing;
        }

        /// <summary>
        /// Sabit sekmeleri şeridin en başında tutar; normal sekmeler sabitlerin arkasında kalır.
        /// </summary>
        private void AddTab(WorkspaceTabItem tab)
        {
            if (!tab.IsPinned)
            {
                Tabs.Add(tab);
                return;
            }

            int insertIndex = 0;
            while (insertIndex < Tabs.Count && Tabs[insertIndex].IsPinned)
            {
                insertIndex++;
            }
            Tabs.Insert(insertIndex, tab);
        }

        private void MoveToPinnedRegion(WorkspaceTabItem tab)
        {
            int currentIndex = Tabs.IndexOf(tab);
            if (currentIndex <= 0) return;

            Tabs.RemoveAt(currentIndex);
            int insertIndex = 0;
            while (insertIndex < Tabs.Count && Tabs[insertIndex].IsPinned)
            {
                insertIndex++;
            }
            Tabs.Insert(insertIndex, tab);
        }

        public WorkspaceTabItem RegisterExistingInstance(
            string tabKey,
            string title,
            string iconGlyph,
            object viewModel,
            bool isClosable = true,
            bool isPinned = false)
        {
            var existingByVm = Tabs.FirstOrDefault(t => ReferenceEquals(t.ViewModel, viewModel));
            if (existingByVm is not null)
            {
                existingByVm.IsDetached = false;
                if (isPinned && !existingByVm.IsPinned)
                {
                    existingByVm.MarkPinned();
                    MoveToPinnedRegion(existingByVm);
                }
                Activate(existingByVm);
                return existingByVm;
            }

            var existingByKey = Tabs.FirstOrDefault(t => string.Equals(t.TabKey, tabKey, StringComparison.OrdinalIgnoreCase));
            if (existingByKey is not null)
            {
                if (isPinned && !existingByKey.IsPinned)
                {
                    existingByKey.MarkPinned();
                    MoveToPinnedRegion(existingByKey);
                }

                EnsureDetachedStateValid(existingByKey);
                if (existingByKey.IsDetached && WorkstationWindowRegistry.TryActivate($"TabTearOff:{existingByKey.TabKey}"))
                {
                    return existingByKey;
                }
                existingByKey.IsDetached = false;
                existingByKey.DetachedWindow = null;
                Activate(existingByKey);
                return existingByKey;
            }

            var tab = new WorkspaceTabItem(tabKey, title, iconGlyph, viewModel, isClosable, isPinned);
            AddTab(tab);
            Activate(tab);
            return tab;
        }

        private static void EnsureDetachedStateValid(WorkspaceTabItem tab)
        {
            if (!tab.IsDetached) return;
            if (tab.DetachedWindow is null || !tab.DetachedWindow.IsLoaded || !tab.DetachedWindow.IsVisible)
            {
                tab.IsDetached = false;
                tab.DetachedWindow = null;
            }
        }

        public void Activate(WorkspaceTabItem? tab)
        {
            if (tab is null) return;
            EnsureDetachedStateValid(tab);
            if (tab.IsDetached)
            {
                WorkstationWindowRegistry.TryActivate($"TabTearOff:{tab.TabKey}");
                return;
            }

            if (ActiveTab is not null && !ReferenceEquals(ActiveTab, tab) && !ActiveTab.IsDetached)
            {
                _previousActiveTab = ActiveTab;
            }

            // Önce tüm diğer sekmeleri kesinlikle pasife çek (aynı anda 2 sekme asla üst üste binmesin)
            foreach (var item in Tabs)
            {
                if (!ReferenceEquals(item, tab) && item.IsActive)
                {
                    item.IsActive = false;
                }
            }

            tab.IsActive = true;
            ActiveTab = tab;
            ActiveTabChanged?.Invoke(tab);
        }

        public void Close(WorkspaceTabItem? tab)
        {
            if (tab is null || tab.IsPinned || !tab.IsClosable) return;
            if (tab.ConfirmCloseAsync is not null)
            {
                CloseAsync(tab, skipConfirm: false).SafeFireAndForget("WorkspaceTabEngine.CloseAsync");
                return;
            }
            FinalizeClose(tab);
        }

        public async Task<bool> CloseAsync(WorkspaceTabItem? tab, bool skipConfirm = false)
        {
            if (tab is null || tab.IsPinned || !tab.IsClosable) return false;

            if (!skipConfirm && tab.ConfirmCloseAsync is not null)
            {
                try
                {
                    bool allowClose = await tab.ConfirmCloseAsync();
                    if (!allowClose) return false;
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Sekme kapatma onayı sırasında hata oluştu: {TabKey}", tab.TabKey);
                    return false;
                }
            }

            if (tab.IsDetached && tab.DetachedWindow is not null)
            {
                tab.ClosePermanentlyRequested = true;
                var win = tab.DetachedWindow;
                tab.DetachedWindow = null;
                try
                {
                    win.Close();
                }
                catch (Exception ex)
                {
                    Serilog.Log.Warning(ex, "Ayrılmış sekme penceresi kapatılırken hata oluştu: {TabKey}", tab.TabKey);
                    FinalizeClose(tab);
                }
                return true;
            }

            FinalizeClose(tab);
            return true;
        }

        private void FinalizeClose(WorkspaceTabItem tab)
        {
            int idx = Tabs.IndexOf(tab);
            if (idx < 0) return;

            bool wasActive = tab.IsActive;
            Tabs.RemoveAt(idx);
            tab.DetachedWindow = null;
            tab.IsDetached = false;

            if (tab.ViewModel is IDisposable disposable)
            {
                try { disposable.Dispose(); }
                catch (Exception ex) { Serilog.Log.Debug(ex, "Sekme kapatılırken Dispose uyarısı: {TabKey}", tab.TabKey); }
            }

            if (wasActive)
            {
                var next = (_previousActiveTab is not null && Tabs.Contains(_previousActiveTab) && !_previousActiveTab.IsDetached)
                    ? _previousActiveTab
                    : Tabs.Where(t => !t.IsDetached).ElementAtOrDefault(Math.Max(0, idx - 1))
                      ?? Tabs.FirstOrDefault(t => !t.IsDetached);
                Activate(next);
            }
        }

        /// <summary>
        /// Aktif sekmeyi kapatır (sabit sekmeler yok sayılır, bir sonraki kapatılabilir sekmeye odaklanır).
        /// </summary>
        public void CloseActiveTab()
        {
            if (ActiveTab is null) return;
            Close(ActiveTab);
        }

        /// <summary>
        /// Bir sonraki canlı (detached olmayan) sekmeye geçer; şerit sonunda başa döner.
        /// </summary>
        public void ActivateNextTab()
        {
            var ordered = Tabs.Where(t => !t.IsDetached).ToList();
            if (ordered.Count == 0) return;

            int currentIndex = ActiveTab is null ? -1 : ordered.IndexOf(ActiveTab);
            var next = ordered[(currentIndex + 1 + ordered.Count) % ordered.Count];
            Activate(next);
        }

        /// <summary>
        /// Bir önceki canlı (detached olmayan) sekmeye geçer; şerit başında sona döner.
        /// </summary>
        public void ActivatePreviousTab()
        {
            var ordered = Tabs.Where(t => !t.IsDetached).ToList();
            if (ordered.Count == 0) return;

            int currentIndex = ActiveTab is null ? 0 : ordered.IndexOf(ActiveTab);
            if (currentIndex < 0) currentIndex = 0;
            var previous = ordered[(currentIndex - 1 + ordered.Count) % ordered.Count];
            Activate(previous);
        }

        /// <summary>
        /// Sekmeyi ana pencereden koparıp ikinci monitörde aynı WorkspaceShell temasıyla bağımsız pencere olarak açar.
        /// Kapatıldığında sekme otomatik olarak ana pencereye geri döner (Zero-Loss Reattach).
        /// </summary>
        public void TearOff(WorkspaceTabItem? tab, bool forceSendToNextMonitor = false)
        {
            if (tab is null) return;
            var registryKey = $"TabTearOff:{tab.TabKey}";
            if (WorkstationWindowRegistry.TryActivate(registryKey)) return;

            bool hasSavedPlacement = WindowPlacementService.HasSavedPlacement(registryKey);

            tab.IsDetached = true;
            tab.ClosePermanentlyRequested = false;
            if (tab.IsActive)
            {
                tab.IsActive = false;
                var fallback = (_previousActiveTab is not null && Tabs.Contains(_previousActiveTab) && !_previousActiveTab.IsDetached && !ReferenceEquals(_previousActiveTab, tab))
                    ? _previousActiveTab
                    : Tabs.FirstOrDefault(t => !t.IsDetached && !ReferenceEquals(t, tab));
                Activate(fallback);
            }

            var hostContent = new System.Windows.Controls.ContentControl { Content = tab.ViewModel };
            var detachedWindow = new Views.DetachedModuleWindow(tab.Title, registryKey, hostContent)
            {
                Owner = null,
                Topmost = false,
                ShowInTaskbar = true,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };
            tab.DetachedWindow = detachedWindow;
            WorkstationWindowRegistry.Register(registryKey, detachedWindow);

            detachedWindow.Closed += (_, _) =>
            {
                hostContent.Content = null;
                tab.DetachedWindow = null;

                if (tab.IsTransientForm || tab.ClosePermanentlyRequested)
                {
                    FinalizeClose(tab);
                    return;
                }

                tab.IsDetached = false;
                if (Tabs.Contains(tab))
                {
                    Activate(tab);
                }
            };

            detachedWindow.Show();
            if ((forceSendToNextMonitor || !hasSavedPlacement) && Helpers.MonitorHelper.HasMultipleMonitors)
            {
                Helpers.MonitorHelper.SendToNextMonitor(detachedWindow, maximize: true);
            }
        }

        public static (string Title, string IconGlyph) ResolveTabMeta(object viewModel)
        {
            if (viewModel is KamatekCrm.ViewModels.CustomerInteractionsViewModel)
                return ("İletişim Kutusu", "\uE717");
            if (viewModel is KamatekCrm.ViewModels.ServiceJobViewModel)
                return ("İş Emirleri", "\uE90F");
            if (viewModel is KamatekCrm.ViewModels.QuoteListViewModel)
                return ("Proje & Teklif", "\uE8A5");
            if (viewModel is KamatekCrm.ViewModels.CustomerDetailViewModel)
                return ("Müşteri Detayı", "\uE77B");

            var typeName = viewModel.GetType().Name.Replace("ViewModel", "").Replace("View", "");
            return typeName switch
            {
                "Dashboard" => ("Ana Sayfa", "\uE80F"),
                "ServiceJob" => ("İş Emirleri", "\uE90F"),
                "QuoteList" => ("Proje & Teklif", "\uE8A5"),
                "CustomerInteractions" => ("İletişim Kutusu", "\uE717"),
                "Customers" => ("Müşteriler", "\uE716"),
                "CustomerDetail" => ("Müşteri Detayı", "\uE77B"),
                "Product" => ("Stoklar", "\uE7B8"),
                "Finance" => ("Finans", "\uE8C7"),
                "Suppliers" => ("Tedarikçiler", "\uE7BF"),
                "Purchasing" => ("Satın Alma", "\uE719"),
                "RepairList" => ("Tamir Listesi", "\uE90F"),
                "FieldJobList" => ("Saha İşleri", "\uE707"),
                "ManagerAgenda" => ("Yönetici Gündemi", "\uE787"),
                "Settings" => ("Ayarlar", "\uE713"),
                "Users" => ("Kullanıcılar", "\uE716"),
                "Analytics" => ("Analitik", "\uE9D2"),
                _ => (typeName, "\uE8A5")
            };
        }
    }
}
