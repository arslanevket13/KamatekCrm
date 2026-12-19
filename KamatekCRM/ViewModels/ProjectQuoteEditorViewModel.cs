using KamatekCrm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using GongSolutions.Wpf.DragDrop;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using KamatekCrm.Services;
using Serilog;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Proje Teklif Editörü ViewModel - Yenilenmiş 3 Panelli Workbench
    /// Drag & Drop, Tree Yönetimi, Finansal Hesaplamalar, Undo/Redo, Toplu Marj
    /// </summary>
    public partial class ProjectQuoteEditorViewModel : ViewModelBase, IDropTarget, IDisposable
    {
        private readonly IProjectQuoteReadService _readService;
        private readonly IProjectQuoteCommandService _commandService;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;
        private readonly PdfService _pdfService;
        private readonly EmailService _emailService;
        private readonly IDraftStorageService _draftStorageService;
        private readonly ICustomerDocumentService? _customerDocumentService;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private CancellationTokenSource? _productSearchCts;
        private bool _suppressDirty = true;

        private bool _isDirty;
        public bool IsDirty
        {
            get => _isDirty;
            private set => SetProperty(ref _isDirty, value);
        }
        private readonly Task _workspaceLoadTask;
        private Guid _saveOperationId = Guid.NewGuid();
        private ProjectQuotePricingResult _pricing = EmptyPricing();
        private long _autoSaveVersion;

        // Undo / Redo Yığınları
        private readonly Stack<string> _undoStack = new();
        private readonly Stack<string> _redoStack = new();
        private bool _isApplyingUndoRedo;

        #region Properties - Proje Bilgileri

        private ServiceProject _currentProject = new();
        public ServiceProject CurrentProject
        {
            get => _currentProject;
            set => SetProperty(ref _currentProject, value);
        }

        public Action? RequestCloseTab { get; set; }
        public event Action? RequestCloseWindow;
        public event Action? SaveCompleted;

        private CancellationTokenSource? _customerSearchCts;
        private string _customerSearchText = string.Empty;
        public string CustomerSearchText
        {
            get => _customerSearchText;
            set
            {
                if (SetProperty(ref _customerSearchText, value))
                {
                    DebounceCustomerSearchAsync(value).SafeFireAndForget("ProjectQuoteEditorViewModel.DebounceCustomerSearch");
                }
            }
        }

        private async Task DebounceCustomerSearchAsync(string query)
        {
            _customerSearchCts?.Cancel();
            _customerSearchCts?.Dispose();
            _customerSearchCts = new CancellationTokenSource();
            var ct = _customerSearchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                var result = await _readService.SearchCustomersAsync(query, 30, SelectedCustomer?.Id, ct);
                if (ct.IsCancellationRequested || result.IsFailure || result.Value is null) return;

                var prevId = SelectedCustomer?.Id;
                Customers.Clear();
                foreach (var dto in result.Value)
                {
                    Customers.Add(ToCustomer(dto));
                }

                if (prevId.HasValue)
                {
                    SelectedCustomer = Customers.FirstOrDefault(c => c.Id == prevId.Value);
                }
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Proje teklifi müşteri araması iptal edildi.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Proje teklifi müşteri araması başarısız oldu.");
            }
        }

        private Customer? _selectedCustomer;
        public Customer? SelectedCustomer
        {
            get => _selectedCustomer;
            set
            {
                if (SetProperty(ref _selectedCustomer, value) && value != null)
                {
                    CurrentProject.CustomerId = value.Id;
                }
            }
        }

        public ObservableCollection<Customer> Customers { get; } = new();

        private string _projectName = string.Empty;
        public string ProjectName
        {
            get => _projectName;
            set
            {
                if (SetProperty(ref _projectName, value))
                {
                    CurrentProject.Title = value;
                }
            }
        }

        #endregion

        #region Properties - Yapı Oluşturucu

        private int _blockCount = 1;
        public int BlockCount
        {
            get => _blockCount;
            set => SetProperty(ref _blockCount, Math.Max(1, value));
        }

        private int _floorCount = 5;
        public int FloorCount
        {
            get => _floorCount;
            set => SetProperty(ref _floorCount, Math.Max(1, value));
        }

        private int _flatsPerFloor = 4;
        public int FlatsPerFloor
        {
            get => _flatsPerFloor;
            set => SetProperty(ref _flatsPerFloor, Math.Max(1, value));
        }

        #endregion

        #region Properties - Tree (Sol Panel) & Undo/Redo

        public ObservableCollection<ScopeNode> RootNodes { get; } = new();

        private string _treeSearchText = string.Empty;
        public string TreeSearchText
        {
            get => _treeSearchText;
            set
            {
                if (SetProperty(ref _treeSearchText, value))
                {
                    FilterTreeNodes();
                }
            }
        }

        private ScopeNode? _selectedNode;
        public ScopeNode? SelectedNode
        {
            get => _selectedNode;
            set
            {
                if (_selectedNode != value)
                {
                    if (_selectedNode != null)
                    {
                        _selectedNode.IsSelected = false;
                    }

                    if (SetProperty(ref _selectedNode, value))
                    {
                        if (_selectedNode != null)
                        {
                            _selectedNode.ExpandParents();
                            _selectedNode.IsSelected = true;
                        }

                        RefreshCurrentNodeItems();
                        OnPropertyChanged(nameof(SelectedNodeName));
                        OnPropertyChanged(nameof(SelectedNodeSubTotal));
                        OnPropertyChanged(nameof(HasSelectedNode));
                        OnPropertyChanged(nameof(CanAddFloor));
                        OnPropertyChanged(nameof(CanAddFlat));
                    }
                }
            }
        }

        public string SelectedNodeName => SelectedNode?.Name ?? "Seçili Node Yok";
        public decimal SelectedNodeSubTotal => SelectedNode?.SubTotal ?? 0;
        public bool HasSelectedNode => SelectedNode != null;
        public bool CanAddFloor => SelectedNode?.Type == NodeType.Block;
        public bool CanAddFlat => SelectedNode?.Type == NodeType.Floor || SelectedNode?.Type == NodeType.Flat;

        public bool CanUndo => _undoStack.Count > 0;
        public bool CanRedo => _redoStack.Count > 0;

        #endregion

        #region Properties - Mahal Listesi (Orta Panel)

        public ObservableCollection<ScopeNodeItem> CurrentNodeItems { get; } = new();

        private ScopeNodeItem? _selectedItem;
        public ScopeNodeItem? SelectedItem
        {
            get => _selectedItem;
            set => SetProperty(ref _selectedItem, value);
        }

        #endregion

        #region Properties - Ürün Kataloğu & Kategori (Sağ Panel)

        public ObservableCollection<Product> ProductCatalog { get; } = new();
        public ObservableCollection<Product> FilteredProducts { get; } = new();
        public ObservableCollection<string> Categories { get; } = new();

        private string _selectedCategory = "Tümü";
        public string SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                if (SetProperty(ref _selectedCategory, value))
                {
                    FilterProducts();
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
                    DebounceProductSearchAsync(value).SafeFireAndForget("ProjectQuoteEditorViewModel.DebounceProductSearch");
                }
            }
        }

        private Product? _selectedProduct;
        public Product? SelectedProduct
        {
            get => _selectedProduct;
            set => SetProperty(ref _selectedProduct, value);
        }

        #endregion

        #region Properties - Finansal Özet

        public decimal TotalRevenue => _pricing.GrossRevenue;
        public decimal TotalCost => _pricing.TotalCost;

        private decimal _discountPercent;
        public decimal DiscountPercent
        {
            get => _discountPercent;
            set
            {
                if (SetProperty(ref _discountPercent, Math.Clamp(value, 0, 100)))
                {
                    CurrentProject.DiscountPercent = _discountPercent;
                    NotifyFinancialsChanged();
                }
            }
        }

        public decimal DiscountAmount => _pricing.DiscountAmount;
        public decimal SubTotalAfterDiscount => _pricing.NetRevenue;

        private decimal _kdvRate = 20;
        public decimal KdvRate
        {
            get => _kdvRate;
            set
            {
                if (SetProperty(ref _kdvRate, Math.Clamp(value, 0, 100)))
                {
                    CurrentProject.KdvRate = _kdvRate;
                    NotifyFinancialsChanged();
                }
            }
        }

        public decimal KdvAmount => _pricing.VatAmount;
        public decimal GrandTotal => _pricing.GrandTotal;
        public decimal TotalProfit => _pricing.TotalProfit;
        public decimal OverallMargin => _pricing.MarginPercent;

        public string TotalRevenueDisplay => $"₺{TotalRevenue:N2}";
        public string TotalCostDisplay => $"₺{TotalCost:N2}";
        public string DiscountAmountDisplay => $"-₺{DiscountAmount:N2}";
        public string SubTotalDisplay => $"₺{SubTotalAfterDiscount:N2}";
        public string KdvAmountDisplay => $"+₺{KdvAmount:N2}";
        public string GrandTotalDisplay => $"₺{GrandTotal:N2}";
        public string TotalProfitDisplay => $"₺{TotalProfit:N2}";
        public string OverallMarginDisplay => $"%{OverallMargin:N1}";
        public bool IsProfitPositive => TotalProfit >= 0;

        public string QuoteStatusDisplay => QuoteListViewModel.GetStatusText(CurrentProject.QuoteStatus);
        public string RevisionDisplay => $"R{CurrentProject.RevisionNumber}";

        #endregion

        #region Constructor

        public ProjectQuoteEditorViewModel(
            IProjectQuoteReadService readService,
            IProjectQuoteCommandService commandService,
            IDialogService dialogService,
            IToastService toastService,
            PdfService pdfService,
            EmailService emailService,
            IDraftStorageService? draftStorageService = null,
            ICustomerDocumentService? customerDocumentService = null,
            IApplicationAuthorizationService? authorizationService = null,
            IWorkspaceTabLauncher? tabLauncher = null)
        {
            _readService = readService;
            _commandService = commandService;
            _dialogService = dialogService;
            _toastService = toastService;
            _pdfService = pdfService;
            _emailService = emailService;
            _draftStorageService = draftStorageService ?? new DraftStorageService();
            _customerDocumentService = customerDocumentService;
            _authorizationService = authorizationService;
            _tabLauncher = tabLauncher;

            _workspaceLoadTask = RefreshAsync();
        }

        public void LoadExistingProject(int projectId)
        {
            LoadProjectAsync(projectId).SafeFireAndForget("ProjectQuoteEditorViewModel.LoadProjectAsync");
        }

        #endregion

        #region Data Loading (Async Short-Lived DbContext)

        private async Task RefreshAsync()
        {
            try
            {
                var result = await _readService.GetWorkspaceAsync();
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                Customers.Clear();
                foreach (var customer in result.Value.Customers)
                    Customers.Add(ToCustomer(customer));

                ProductCatalog.Clear();
                FilteredProducts.Clear();
                Categories.Clear();

                Categories.Add("Tümü");
                var categoryNames = result.Value.Products
                    .Select(product => product.Category.ToString())
                    .Distinct()
                    .OrderBy(c => c);

                foreach (var cat in categoryNames)
                {
                    Categories.Add(cat);
                }

                foreach (var product in result.Value.Products)
                {
                    var p = ToProduct(product);
                    ProductCatalog.Add(p);
                    FilteredProducts.Add(p);
                }

                IsDirty = false;
                _suppressDirty = false;
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Teklif çalışma alanı yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadProjectAsync(int projectId)
        {
            _suppressDirty = true;
            try
            {
                await _workspaceLoadTask;
                _suppressDirty = true;
                var result = await _readService.GetAsync(projectId);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                var detail = result.Value;
                var project = ToProject(detail);
                var nodes = ProjectScopeService.Deserialize(detail.ProjectScopeJson);
                CurrentProject = project;
                ApplyDiscoveryContext(detail);
                ProjectName = project.Title;
                var assignedCustomer = Customers.FirstOrDefault(c => c.Id == project.CustomerId);
                if (assignedCustomer is null && project.CustomerId > 0)
                {
                    var pinnedResult = await _readService.SearchCustomersAsync(null, 30, project.CustomerId);
                    if (pinnedResult.IsSuccess && pinnedResult.Value is not null)
                    {
                        var found = pinnedResult.Value.FirstOrDefault(c => c.Id == project.CustomerId);
                        if (found is not null)
                        {
                            assignedCustomer = ToCustomer(found);
                            Customers.Insert(0, assignedCustomer);
                        }
                    }
                }
                SelectedCustomer = assignedCustomer;

                _discountPercent = project.DiscountPercent;
                _kdvRate = project.KdvRate;
                _currencyCode = ProjectQuotePricingPolicy.NormalizeCurrency(project.CurrencyCode);
                _exchangeRate = project.ExchangeRate > 0m ? project.ExchangeRate : 1m;
                _exchangeRateDateUtc = project.ExchangeRateDateUtc;
                OnPropertyChanged(nameof(CurrencyCode));
                OnPropertyChanged(nameof(ExchangeRate));
                OnPropertyChanged(nameof(ExchangeRateDateUtc));
                OnPropertyChanged(nameof(IsForeignCurrency));
                OnPropertyChanged(nameof(CurrencySymbol));
                OnPropertyChanged(nameof(GrandTotalTryEquivalentDisplay));

                var draftKey = GetDraftKey();
                if (_draftStorageService.HasDraft(draftKey))
                {
                    try
                    {
                        var draft = await _draftStorageService.LoadDraftAsync<ProjectQuoteDraft>(draftKey);
                        if (draft != null && !string.IsNullOrWhiteSpace(draft.ScopeJson))
                        {
                            var draftNodes = ProjectScopeService.Deserialize(draft.ScopeJson);
                            if (draftNodes.Count > 0)
                            {
                                nodes = draftNodes;
                                _discountPercent = draft.DiscountPercent;
                                _kdvRate = draft.KdvRate;
                                _toastService.ShowInfo("Kaydedilmemiş taslak bulundu ve geri yüklendi.");
                            }
                        }
                    }
                    catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "ProjectQuoteEditorViewModel.cs"); }
                }

                OnPropertyChanged(nameof(DiscountPercent));
                OnPropertyChanged(nameof(KdvRate));

                RootNodes.Clear();
                foreach (var node in nodes)
                {
                    RootNodes.Add(node);
                }

                _undoStack.Clear();
                _redoStack.Clear();
                SaveSnapshot();
                _saveOperationId = Guid.NewGuid();
                IsDirty = false;
                _suppressDirty = false;

                NotifyFinancialsChanged();
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Proje teklifi yüklenemedi: {ex.Message}");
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
                if (ct.IsCancellationRequested) return;

                if (string.IsNullOrWhiteSpace(query))
                {
                    FilterProducts();
                    return;
                }

                var result = await _readService.SearchProductsAsync(query, null, CanViewCost, take: 50, cancellationToken: ct);
                if (ct.IsCancellationRequested || result.IsFailure || result.Value is null) return;

                FilteredProducts.Clear();
                foreach (var dto in result.Value)
                {
                    bool matchesCategory = SelectedCategory == "Tümü" ||
                        dto.Category.ToString().Equals(SelectedCategory, StringComparison.OrdinalIgnoreCase);
                    if (!matchesCategory) continue;

                    FilteredProducts.Add(new Product
                    {
                        Id = dto.Id,
                        ProductName = dto.ProductName,
                        SKU = dto.Sku ?? string.Empty,
                        ProductCategoryType = dto.Category,
                        PurchasePrice = dto.PurchasePrice,
                        SalePrice = dto.SalePrice,
                        ImagePath = dto.ImagePath
                    });
                }
            }
            catch (OperationCanceledException cancelEx)
            {
                Log.Debug(cancelEx, "Proje teklifi ürün arama debounce iptal edildi.");
            }
        }

        private void FilterProducts()
        {
            FilteredProducts.Clear();
            var searchLower = ProductSearchText.ToLowerInvariant();

            foreach (var p in ProductCatalog)
            {
                bool matchesCategory = SelectedCategory == "Tümü" || p.ProductCategoryType.ToString().Equals(SelectedCategory, StringComparison.OrdinalIgnoreCase);
                bool matchesSearch = string.IsNullOrEmpty(ProductSearchText) ||
                                     p.ProductName.ToLowerInvariant().Contains(searchLower) ||
                                     (p.SKU?.ToLowerInvariant().Contains(searchLower) ?? false);

                if (matchesCategory && matchesSearch)
                {
                    FilteredProducts.Add(p);
                }
            }
        }

        private void FilterTreeNodes()
        {
            if (string.IsNullOrWhiteSpace(TreeSearchText)) return;

            foreach (var node in RootNodes)
            {
                ApplyTreeFilterRecursive(node, TreeSearchText.Trim().ToLowerInvariant());
            }
        }

        private bool ApplyTreeFilterRecursive(ScopeNode node, string text)
        {
            bool selfMatches = node.Name.ToLowerInvariant().Contains(text);
            bool childMatches = false;

            foreach (var child in node.Children)
            {
                if (ApplyTreeFilterRecursive(child, text))
                {
                    childMatches = true;
                }
            }

            node.IsExpanded = selfMatches || childMatches;
            return selfMatches || childMatches;
        }

        #endregion

        #region Undo / Redo Mechanism

        private void SaveSnapshot()
        {
            if (_isApplyingUndoRedo) return;

            try
            {
                var snapshot = ProjectScopeService.Serialize(RootNodes.ToList());
                _undoStack.Push(snapshot);
                _redoStack.Clear();

                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));

                AutoSaveDraft(snapshot);
            }
            catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "ProjectQuoteEditorViewModel.cs"); }
        }

        private string GetDraftKey() => CurrentProject.Id > 0 
            ? $"project_quote_{CurrentProject.Id}_R{CurrentProject.RevisionNumber}" 
            : "project_quote_new";

        private void AutoSaveDraft(string scopeJson)
        {
            var version = Interlocked.Increment(ref _autoSaveVersion);
            DebouncedAutoSaveAsync(scopeJson, version).SafeFireAndForget("ProjectQuoteEditorViewModel.DebouncedAutoSaveAsync");
        }

        private async Task DebouncedAutoSaveAsync(string scopeJson, long expectedVersion)
        {
            try
            {
                // İstisna fırlatmayan sürüm kontrolü tabanlı debounce (TaskCanceledException üretmez)
                await Task.Delay(400);
                if (Interlocked.Read(ref _autoSaveVersion) != expectedVersion) return;

                var draft = new ProjectQuoteDraft
                {
                    ProjectId = CurrentProject.Id,
                    CustomerId = SelectedCustomer?.Id,
                    ProjectName = ProjectName,
                    DiscountPercent = DiscountPercent,
                    KdvRate = KdvRate,
                    ScopeJson = scopeJson,
                    SavedAt = DateTime.UtcNow
                };
                await _draftStorageService.SaveDraftAsync(GetDraftKey(), draft);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Taslak otomatik kaydedilemedi: {DraftKey}", GetDraftKey());
            }
        }

        [RelayCommand]
        private void Undo()
        {
            if (_undoStack.Count <= 1) return;

            _isApplyingUndoRedo = true;
            try
            {
                var currentSnapshot = _undoStack.Pop();
                _redoStack.Push(currentSnapshot);

                var previousSnapshot = _undoStack.Peek();
                RestoreFromSnapshot(previousSnapshot);
            }
            finally
            {
                _isApplyingUndoRedo = false;
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
            }
        }

        [RelayCommand]
        private void Redo()
        {
            if (_redoStack.Count == 0) return;

            _isApplyingUndoRedo = true;
            try
            {
                var nextSnapshot = _redoStack.Pop();
                _undoStack.Push(nextSnapshot);
                RestoreFromSnapshot(nextSnapshot);
            }
            finally
            {
                _isApplyingUndoRedo = false;
                OnPropertyChanged(nameof(CanUndo));
                OnPropertyChanged(nameof(CanRedo));
            }
        }

        private void RestoreFromSnapshot(string json)
        {
            var nodes = ProjectScopeService.Deserialize(json);
            RootNodes.Clear();
            foreach (var node in nodes)
            {
                RootNodes.Add(node);
            }

            SelectedNode = RootNodes.FirstOrDefault();
            NotifyFinancialsChanged();
        }

        #endregion

        #region Yapı Oluşturma & Toplu Marj

        [RelayCommand]
        private async Task GenerateStructure()
        {
            if (string.IsNullOrWhiteSpace(ProjectName))
            {
                _toastService.ShowWarning("Lütfen proje adı girin.");
                return;
            }

            var hasExistingItems = RootNodes.Any(r => r.GetAllDescendantsOrSelf().Any(n => n.Items.Any() || n.Children.Any()));
            var prompt = hasExistingItems
                ? $"Yapı ağacı güncellenecek:\n\n" +
                  $"Blok: {BlockCount}\nKat: {FloorCount}\nDaire/Kat: {FlatsPerFloor}\n\n" +
                  "Mevcut düğümlerdeki malzeme kalemleri KORUNARAK yalnızca yeni eklenen blok/kat/daireler ağaca eklenecektir.\n\nDevam edilsin mi?"
                : $"Yapı oluşturulacak:\n\n" +
                  $"Blok: {BlockCount}\nKat: {FloorCount}\nDaire/Kat: {FlatsPerFloor}\n\n" +
                  $"Toplam: {BlockCount * FloorCount * FlatsPerFloor} daire\n\nDevam edilsin mi?";

            var confirmed = await _dialogService.ShowConfirmationAsync(prompt, "Yapı Ağacını Güncelle");

            if (!confirmed) return;

            SaveSnapshot();

            var root = RootNodes.FirstOrDefault() ?? ProjectScopeService.CreateEmptyProjectTree(ProjectName);
            ProjectScopeService.MergeApartmentStructure(root, ProjectName, BlockCount, FloorCount, FlatsPerFloor);

            if (!RootNodes.Contains(root))
            {
                RootNodes.Add(root);
            }

            SelectedNode = root;
            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowSuccess("Yapı ağacı başarıyla güncellendi (mevcut kalemler korundu).");
        }

        [RelayCommand]
        private async Task ResetStructure()
        {
            if (string.IsNullOrWhiteSpace(ProjectName))
            {
                _toastService.ShowWarning("Lütfen proje adı girin.");
                return;
            }

            var confirmed = await _dialogService.ShowConfirmationAsync(
                "DİKKAT: Mevcut tüm yapı ağacı ve içine eklenmiş tüm malzemeler KALICI OLARAK SİLİNECEKTİR!\n\n" +
                $"Blok: {BlockCount}, Kat: {FloorCount}, Daire/Kat: {FlatsPerFloor}\n\n" +
                "Sıfırdan yeni bir ağaç oluşturmak istediğinize emin misiniz?",
                "Ağacı Sıfırla");

            if (!confirmed) return;

            SaveSnapshot();

            RootNodes.Clear();
            var projectNode = ProjectScopeService.CreateSampleApartmentStructure(
                ProjectName, BlockCount, FloorCount, FlatsPerFloor);
            RootNodes.Add(projectNode);

            SelectedNode = projectNode;
            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowInfo("Yapı ağacı sıfırlandı.");
        }

        [RelayCommand]
        private async Task CopyNodeItemsToSimilarNodes()
        {
            if (SelectedNode == null)
            {
                _toastService.ShowWarning("Lütfen önce malzeme içeren bir düğüm seçin.");
                return;
            }

            if (!SelectedNode.Items.Any())
            {
                _toastService.ShowWarning($"'{SelectedNode.Name}' düğümünde kopyalanacak malzeme kalemi yok.");
                return;
            }

            // Projedeki aynı tipteki tüm diğer düğümleri bul (kendisi hariç)
            var targets = RootNodes.SelectMany(r => r.GetAllDescendantsOrSelf())
                .Where(n => n.Type == SelectedNode.Type && n.Id != SelectedNode.Id)
                .ToList();

            if (!targets.Any())
            {
                _toastService.ShowInfo($"Projede '{SelectedNode.Type}' tipinde başka hedef düğüm bulunamadı.");
                return;
            }

            var targetTypeDisplay = SelectedNode.Type switch
            {
                NodeType.Flat => "daireye",
                NodeType.Floor => "kata",
                NodeType.Block => "bloğa",
                NodeType.Zone => "bölgeye",
                _ => "düğüme"
            };

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"'{SelectedNode.Name}' içindeki {SelectedNode.Items.Count} adet malzeme kalemi, " +
                $"projedeki diğer {targets.Count} {targetTypeDisplay} kopyalanacak.\n\n" +
                "Hedef düğümlerdeki mevcut kalemlerin üzerine yazılsın mı?",
                "Malzemeleri Benzer Düğümlere Çoğalt");

            if (!confirmed) return;

            SaveSnapshot();
            int updatedCount = ProjectScopeService.BroadcastItemsToTargets(SelectedNode, targets, clearTargetFirst: true);
            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowSuccess($"{updatedCount} adet {targetTypeDisplay} malzemeler başarıyla çoğaltıldı.");
        }

        [RelayCommand]
        private void CloneNodeStructure()
        {
            if (SelectedNode == null || SelectedNode.Parent == null)
            {
                _toastService.ShowWarning("Kök proje düğümü doğrudan klonlanamaz; bir blok, kat veya daire seçin.");
                return;
            }

            SaveSnapshot();
            var clone = SelectedNode.Clone($"{SelectedNode.Name} (Klon)");
            clone.Parent = SelectedNode.Parent;
            SelectedNode.Parent.Children.Add(clone);
            SelectedNode.Parent.NotifyTotalsChanged();

            SelectedNode = clone;
            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowSuccess($"'{SelectedNode.Name}' yapısı başarıyla klonlandı.");
        }

        [RelayCommand]
        private async Task ApplyBulkMargin()
        {
            var targetNode = SelectedNode ?? RootNodes.FirstOrDefault();
            if (targetNode == null) return;

            var input = await _dialogService.ShowInputAsync(
                $"'{targetNode.Name}' ve altındaki tüm ürünlere eklenmek istenen KAR MARJI (%) oranını girin:",
                "Toplu Kar Marjı Uygula",
                "20");

            if (decimal.TryParse(input, out decimal marginPercent))
            {
                if (marginPercent is < -100 or > 10_000)
                {
                    _toastService.ShowWarning("Kar marjı -100 ile 10.000 arasında olmalıdır.");
                    return;
                }
                SaveSnapshot();
                ApplyMarginRecursive(targetNode, marginPercent);
                NotifyFinancialsChanged();
                SaveSnapshot();
                _toastService.ShowSuccess($"%{marginPercent:N0} kar marjı uygulandı.");
            }
        }

        private void ApplyMarginRecursive(ScopeNode node, decimal marginPercent)
        {
            foreach (var item in node.Items)
            {
                var cost = item.TotalItemCost / Math.Max(1, item.Quantity);
                item.UnitPrice = cost * (1 + (marginPercent / 100m));
            }

            foreach (var child in node.Children)
            {
                ApplyMarginRecursive(child, marginPercent);
            }
            node.NotifyTotalsChanged();
        }

        #endregion

        #region Tree Yönetimi

        [RelayCommand]
        private void AddBlock()
        {
            SaveSnapshot();
            var projectNode = RootNodes.FirstOrDefault();
            if (projectNode == null)
            {
                projectNode = ProjectScopeService.CreateEmptyProjectTree(ProjectName ?? "Yeni Proje");
                RootNodes.Add(projectNode);
            }

            var blockLetter = (char)('A' + projectNode.Children.Count(c => c.Type == NodeType.Block));
            var block = projectNode.AddChild($"{blockLetter} Blok", NodeType.Block);

            SelectedNode = block;
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void AddFloor()
        {
            SaveSnapshot();
            var projectNode = RootNodes.FirstOrDefault();
            if (projectNode == null)
            {
                projectNode = ProjectScopeService.CreateEmptyProjectTree(string.IsNullOrWhiteSpace(ProjectName) ? "Yeni Proje" : ProjectName);
                RootNodes.Add(projectNode);
            }

            ScopeNode? targetBlock = SelectedNode?.Type == NodeType.Block ? SelectedNode : projectNode.Children.FirstOrDefault(c => c.Type == NodeType.Block);
            targetBlock ??= projectNode.AddChild("A Blok", NodeType.Block);

            var floorCount = targetBlock.Children.Count(c => c.Type == NodeType.Floor);
            var floor = targetBlock.AddChild($"{floorCount + 1}. Kat", NodeType.Floor);

            SelectedNode = floor;
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void AddFlat()
        {
            SaveSnapshot();
            var projectNode = RootNodes.FirstOrDefault();
            if (projectNode == null)
            {
                projectNode = ProjectScopeService.CreateEmptyProjectTree(string.IsNullOrWhiteSpace(ProjectName) ? "Yeni Proje" : ProjectName);
                RootNodes.Add(projectNode);
            }

            ScopeNode? targetFloor = SelectedNode?.Type == NodeType.Floor ? SelectedNode : null;
            if (targetFloor == null)
            {
                var firstBlock = projectNode.Children.FirstOrDefault(c => c.Type == NodeType.Block) ?? projectNode.AddChild("A Blok", NodeType.Block);
                targetFloor = firstBlock.Children.FirstOrDefault(c => c.Type == NodeType.Floor) ?? firstBlock.AddChild("1. Kat", NodeType.Floor);
            }

            var flatCount = targetFloor.Children.Count(c => c.Type == NodeType.Flat);
            var flat = targetFloor.AddChild($"Daire {flatCount + 1}", NodeType.Flat);

            SelectedNode = flat;
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void AddZone()
        {
            if (SelectedNode == null) return;
            SaveSnapshot();

            var zoneCount = SelectedNode.Children.Count(c => c.Type == NodeType.Zone);
            var zone = SelectedNode.AddChild($"Bölge {zoneCount + 1}", NodeType.Zone);

            SelectedNode = zone;
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void DuplicateNode()
        {
            if (SelectedNode == null || SelectedNode.Parent == null) return;

            SaveSnapshot();
            var clone = SelectedNode.Clone($"{SelectedNode.Name} (Kopya)");
            clone.Parent = SelectedNode.Parent;
            SelectedNode.Parent.Children.Add(clone);

            SelectedNode = clone;
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private async Task RenameNode(object? parameter)
        {
            if (SelectedNode == null) return;

            var newName = parameter as string;
            if (string.IsNullOrWhiteSpace(newName))
            {
                newName = await _dialogService.ShowInputAsync(
                    "Kapsam düğümü için yeni adı giriniz:",
                    "Yeniden Adlandır",
                    SelectedNode.Name);
            }

            if (!string.IsNullOrWhiteSpace(newName))
            {
                SaveSnapshot();
                SelectedNode.Name = newName.Trim();
                OnPropertyChanged(nameof(SelectedNodeName));
                SaveSnapshot();
            }
        }

        [RelayCommand]
        private async Task RemoveNode()
        {
            if (SelectedNode == null || SelectedNode.Type == NodeType.Project) return;

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"'{SelectedNode.Name}' ve tüm alt öğeleri silinecek. Devam edilsin mi?",
                "Kapsam Düğümünü Sil");

            if (!confirmed) return;

            SaveSnapshot();
            var parent = SelectedNode.Parent;
            if (parent != null)
            {
                parent.Children.Remove(SelectedNode);
                parent.NotifyTotalsChanged();
                SelectedNode = parent;
            }
            else
            {
                RootNodes.Remove(SelectedNode);
                SelectedNode = RootNodes.FirstOrDefault();
            }

            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private async Task ApplyToSiblings()
        {
            if (SelectedNode?.Parent == null) return;

            var siblings = SelectedNode.Parent.Children
                .Where(c => c.Type == SelectedNode.Type && c.Id != SelectedNode.Id)
                .ToList();

            if (!siblings.Any())
            {
                _toastService.ShowInfo("Aynı tipte başka kapsam düğümü bulunamadı.");
                return;
            }

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"Bu node'un kalemleri {siblings.Count} kardeş node'a kopyalanacak. Devam edilsin mi?",
                "Kardeşlere Uygula");

            if (!confirmed) return;

            SaveSnapshot();
            foreach (var sibling in siblings)
            {
                sibling.Items.Clear();
                SelectedNode.CopyItemsTo(sibling);
            }

            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowSuccess($"{siblings.Count} kapsam düğümü güncellendi.");
        }

        #endregion

        #region Kalem Yönetimi & Miktar Step

        private void RefreshCurrentNodeItems()
        {
            CurrentNodeItems.Clear();
            if (SelectedNode == null) return;

            foreach (var item in SelectedNode.Items)
            {
                item.OnItemChanged = () =>
                {
                    SelectedNode.NotifyTotalsChanged();
                    NotifyFinancialsChanged();
                };
                CurrentNodeItems.Add(item);
            }
        }

        [RelayCommand]
        private void AddItem()
        {
            if (SelectedNode == null || SelectedProduct == null) return;

            SaveSnapshot();
            var item = ScopeNodeItem.FromProduct(SelectedProduct);
            item.OnItemChanged = () =>
            {
                SelectedNode.NotifyTotalsChanged();
                NotifyFinancialsChanged();
            };

            SelectedNode.Items.Add(item);
            CurrentNodeItems.Add(item);
            SelectedNode.NotifyTotalsChanged();
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void RemoveItem()
        {
            if (SelectedNode == null || SelectedItem == null) return;

            SaveSnapshot();
            SelectedNode.Items.Remove(SelectedItem);
            CurrentNodeItems.Remove(SelectedItem);
            SelectedNode.NotifyTotalsChanged();
            NotifyFinancialsChanged();
            SaveSnapshot();
        }

        [RelayCommand]
        private void IncrementItemQuantity(ScopeNodeItem? item)
        {
            if (item != null)
            {
                item.Quantity += 1;
            }
        }

        [RelayCommand]
        private void DecrementItemQuantity(ScopeNodeItem? item)
        {
            if (item != null && item.Quantity > 1)
            {
                item.Quantity -= 1;
            }
        }

        #endregion

        #region Drag & Drop (IDropTarget)

        void IDropTarget.DragOver(IDropInfo dropInfo)
        {
            if (dropInfo.Data is Product && SelectedNode != null)
            {
                dropInfo.DropTargetAdorner = DropTargetAdorners.Highlight;
                dropInfo.Effects = DragDropEffects.Copy;
            }
        }

        void IDropTarget.Drop(IDropInfo dropInfo)
        {
            if (dropInfo.Data is Product product && SelectedNode != null)
            {
                SaveSnapshot();
                var item = ScopeNodeItem.FromProduct(product);
                item.OnItemChanged = () =>
                {
                    SelectedNode.NotifyTotalsChanged();
                    NotifyFinancialsChanged();
                };

                SelectedNode.Items.Add(item);
                CurrentNodeItems.Add(item);
                SelectedNode.NotifyTotalsChanged();
                NotifyFinancialsChanged();
                SaveSnapshot();
            }
        }

        public ObservableCollection<ConsolidatedBomItem> ConsolidatedBomItems { get; } = new();

        public bool HasNegativeMarginItems => RootNodes
            .SelectMany(r => r.GetAllDescendantsOrSelf())
            .SelectMany(n => n.Items)
            .Any(i => !i.IsOptional && i.UnitPrice < (i.UnitCost + i.LaborCost));

        public string NegativeMarginWarning => HasNegativeMarginItems
            ? "⚠️ Dikkat: Maliyetinin altında satılan zarar kalem(ler) var!"
            : string.Empty;

        [RelayCommand]
        private async Task SyncCurrentItemPriceToAllNodes()
        {
            if (SelectedItem == null)
            {
                _toastService.ShowWarning("Lütfen fiyatı senkronize edilecek bir kalem seçin.");
                return;
            }

            var targetName = SelectedItem.ProductName;
            var newPrice = SelectedItem.UnitPrice;

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"'{targetName}' ürününün birim fiyatı ({newPrice:N2} ₺), ağaçtaki tüm benzer ürün kalemlerine eşitlensin mi?",
                "Ürün Fiyatını Ağaca Eşitle");

            if (!confirmed) return;

            SaveSnapshot();
            int updatedCount = 0;
            using (ScopeNode.BeginBatchUpdate())
            {
                foreach (var root in RootNodes)
                {
                    foreach (var node in root.GetAllDescendantsOrSelf())
                    {
                        foreach (var item in node.Items)
                        {
                            bool match = (SelectedItem.ProductId.HasValue && item.ProductId.HasValue && item.ProductId == SelectedItem.ProductId)
                                         || string.Equals(item.ProductName, targetName, StringComparison.OrdinalIgnoreCase);
                            if (match && item != SelectedItem)
                            {
                                item.UnitPrice = newPrice;
                                item.NotifyChanged();
                                updatedCount++;
                            }
                        }
                    }
                }
            }

            foreach (var root in RootNodes)
            {
                ScopeNode.RecalculateTreeTotals(root);
            }

            NotifyFinancialsChanged();
            SaveSnapshot();
            _toastService.ShowSuccess($"{updatedCount} adet '{targetName}' kaleminin fiyatı senkronize edildi.");
        }

        [RelayCommand]
        private async Task ApplyTargetTotalDiscount()
        {
            if (TotalRevenue <= 0)
            {
                _toastService.ShowWarning("Hedef fiyat belirlemek için önce ağaca malzeme ekleyin.");
                return;
            }

            var input = await _dialogService.ShowInputAsync(
                $"Hedeflenen GENEL TOPLAM (KDV Dahil) tutarını girin (Şu anki: {GrandTotal:N2} ₺):",
                "Hedef Fiyat Çözücü (Goal-Seek)",
                $"{Math.Round(GrandTotal, 0):N0}");

            if (string.IsNullOrWhiteSpace(input)) return;

            // Türkçe para formatını temizle
            var cleanInput = input.Replace("₺", "").Replace(" ", "").Replace(".", "").Replace(",", ".");
            if (!decimal.TryParse(cleanInput, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out decimal targetTotal))
            {
                _toastService.ShowWarning("Geçerli bir hedef tutar girin.");
                return;
            }

            if (targetTotal <= 0)
            {
                _toastService.ShowWarning("Hedef tutar sıfırdan büyük olmalıdır.");
                return;
            }

            decimal grossTotal = TotalRevenue;
            decimal vatFactor = 1m + (KdvRate / 100m);
            decimal targetNet = FinancialCalculator.RoundMoney(targetTotal / vatFactor);

            if (targetNet >= grossTotal)
            {
                DiscountPercent = 0;
                _toastService.ShowInfo("Hedef tutar brüt toplamdan büyük veya eşit olduğundan iskonto %0 olarak ayarlandı.");
                return;
            }

            SaveSnapshot();

            decimal neededDiscountAmount = grossTotal - targetNet;
            decimal calculatedPercent = Math.Clamp(Math.Round((neededDiscountAmount / grossTotal) * 100m, 4, MidpointRounding.AwayFromZero), 0m, 100m);

            DiscountPercent = calculatedPercent;
            NotifyFinancialsChanged();
            SaveSnapshot();

            _toastService.ShowSuccess($"Hedef {targetTotal:N2} ₺ için iskonto %{calculatedPercent:N2} uygulandı (Yeni Toplam: {GrandTotal:N2} ₺).");
        }

        #endregion

        #region Finansal Güncellemeler

        public void NotifyFinancialsChanged()
        {
            var pricing = ProjectQuotePricingPolicy.Calculate(RootNodes, DiscountPercent, KdvRate);
            _pricing = pricing.Value ?? EmptyPricing();

            var bom = ProjectScopeService.GenerateConsolidatedBom(RootNodes, DiscountPercent, KdvRate);
            ConsolidatedBomItems.Clear();
            foreach (var item in bom.Items)
            {
                ConsolidatedBomItems.Add(item);
            }

            OnPropertyChanged(nameof(TotalRevenue));
            OnPropertyChanged(nameof(TotalCost));
            OnPropertyChanged(nameof(DiscountAmount));
            OnPropertyChanged(nameof(SubTotalAfterDiscount));
            OnPropertyChanged(nameof(KdvAmount));
            OnPropertyChanged(nameof(GrandTotal));
            OnPropertyChanged(nameof(TotalProfit));
            OnPropertyChanged(nameof(OverallMargin));
            OnPropertyChanged(nameof(HasNegativeMarginItems));
            OnPropertyChanged(nameof(NegativeMarginWarning));
            OnPropertyChanged(nameof(TotalRevenueDisplay));
            OnPropertyChanged(nameof(TotalCostDisplay));
            OnPropertyChanged(nameof(DiscountAmountDisplay));
            OnPropertyChanged(nameof(SubTotalDisplay));
            OnPropertyChanged(nameof(KdvAmountDisplay));
            OnPropertyChanged(nameof(GrandTotalDisplay));
            OnPropertyChanged(nameof(TotalProfitDisplay));
            OnPropertyChanged(nameof(OverallMarginDisplay));
            NotifyPhase18BProperties();
            OnPropertyChanged(nameof(IsProfitPositive));
            OnPropertyChanged(nameof(SelectedNodeSubTotal));
            OnPropertyChanged(nameof(QuoteStatusDisplay));
            OnPropertyChanged(nameof(RevisionDisplay));
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(CanRedo));
            if (!_suppressDirty)
            {
                IsDirty = true;
            }
        }

        private static ProjectQuotePricingResult EmptyPricing() =>
            new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        #endregion

        #region Kaydetme, PDF & E-Posta

        [RelayCommand]
        private async Task Save(Window? window = null)
        {
            if (SelectedCustomer == null)
            {
                await _dialogService.ShowWarningAsync("Projeyi kaydetmeden önce bir müşteri seçin.", "Müşteri Seçilmedi");
                return;
            }

            if (string.IsNullOrWhiteSpace(ProjectName))
            {
                await _dialogService.ShowWarningAsync("Projeyi kaydetmeden önce proje adı girin.", "Proje Adı Eksik");
                return;
            }

            if (!RootNodes.Any())
            {
                await _dialogService.ShowWarningAsync("Projeyi kaydetmeden önce yapı ağacını oluşturun.", "Yapı Ağacı Eksik");
                return;
            }

            try
            {
                var result = await _commandService.SaveAsync(new SaveProjectQuoteCommand(
                    _saveOperationId,
                    CurrentProject.Id > 0 ? CurrentProject.Id : null,
                    CurrentProject.RevisionNumber,
                    SelectedCustomer.Id,
                    ProjectName,
                    ProjectScopeService.Serialize(RootNodes.ToList()),
                    DiscountPercent,
                    KdvRate,
                    CurrencyCode,
                    ExchangeRate,
                    ExchangeRateDateUtc));
                if (result.IsFailure || result.Value is null)
                {
                    await _dialogService.ShowErrorAsync(result.Error, "Kayıt Başarısız");
                    return;
                }

                var saved = result.Value;
                CurrentProject.Id = saved.ProjectId;
                CurrentProject.Title = ProjectName.Trim();
                CurrentProject.CustomerId = SelectedCustomer.Id;
                CurrentProject.ProjectCode = saved.ProjectCode;
                CurrentProject.QuoteNumber = saved.QuoteNumber;
                CurrentProject.RevisionNumber = saved.RevisionNumber;
                CurrentProject.QuoteStatus = saved.Status;
                CurrentProject.ProjectScopeJson = ProjectScopeService.Serialize(RootNodes.ToList());
                CurrentProject.DiscountPercent = DiscountPercent;
                CurrentProject.KdvRate = KdvRate;
                CurrentProject.TotalBudget = saved.Pricing.NetRevenue;
                CurrentProject.TotalCost = saved.Pricing.TotalCost;
                CurrentProject.TotalProfit = saved.Pricing.TotalProfit;
                _pricing = saved.Pricing;
                _saveOperationId = Guid.NewGuid();
                _suppressDirty = true;
                NotifyFinancialsChanged();
                IsDirty = false;
                _suppressDirty = false;

                var message = saved.WasAlreadyApplied
                    ? $"Teklif daha önce kaydedilmişti: {saved.QuoteNumber} / R{saved.RevisionNumber}"
                    : saved.WasNoOp
                        ? $"Değişiklik bulunmadı: {saved.QuoteNumber} / R{saved.RevisionNumber}"
                        : $"Teklif kaydedildi: {saved.QuoteNumber} / R{saved.RevisionNumber} — {GrandTotalDisplay}";
                _toastService.ShowSuccess(message);

                Interlocked.Increment(ref _autoSaveVersion);
                await _draftStorageService.ClearDraftAsync(GetDraftKey());

                SaveCompleted?.Invoke();
                RequestCloseWindow?.Invoke();
                if (window is not null && !ReferenceEquals(window, Application.Current?.MainWindow))
                {
                    window.Close();
                }
            }
            catch (Exception ex)
            {
                await _dialogService.ShowErrorAsync($"Teklif kaydı tamamlanamadı: {ex.Message}", "Hata");
            }
        }

        [RelayCommand]
        private async Task ExportPdf()
        {
            if (!RootNodes.Any())
            {
                _toastService.ShowWarning("Dışa aktarılacak teklif kapsamı yok.");
                return;
            }

            var filePath = await _dialogService.ShowSaveFileDialogAsync(
                "Proje Teklifini Kaydet",
                "PDF Belgeleri (.pdf)|*.pdf",
                $"Teklif_{SanitizeFileName(ProjectName)}_{DateTime.UtcNow:yyyyMMdd}.pdf");
            if (!string.IsNullOrWhiteSpace(filePath)) await GeneratePdfAsync(filePath, true);
        }

        private async Task<bool> GeneratePdfAsync(string filePath, bool openAfter, bool hideLineUnitPrices = false)
        {
            try
            {
                var exportProject = CloneForExport();
                var snapshotNodes = ProjectScopeService.Deserialize(exportProject.ProjectScopeJson);

                _toastService.ShowInfo("PDF oluşturuluyor, lütfen bekleyin...");
                await Task.Run(() => _pdfService.GenerateProjectQuote(exportProject, snapshotNodes, filePath, hideLineUnitPrices));

                var archived = false;
                if (_customerDocumentService is not null && exportProject.CustomerId is int customerId && customerId > 0)
                {
                    var archiveRes = await _customerDocumentService.UploadFromFileAsync(
                        new CustomerDocumentUploadRequest
                        {
                            CustomerId = customerId,
                            Category = CustomerDocumentCategory.QuoteContract,
                            Title = string.IsNullOrWhiteSpace(exportProject.Title)
                                ? $"Proje Teklifi ({DateTime.UtcNow:dd.MM.yyyy})"
                                : $"Proje Teklifi — {exportProject.Title}",
                            Tags = "#teklif,#proje",
                            SourceModule = "ProjectQuote",
                            SourceEntityType = "ServiceProject",
                            SourceEntityId = exportProject.Id > 0 ? exportProject.Id : null
                        },
                        filePath);
                    archived = archiveRes.IsSuccess;
                }

                if (openAfter)
                {
                    if (archived)
                        _toastService.ShowSuccess("PDF oluşturuldu ve müşteri belgelerine arşivlendi");
                    var shouldOpen = await _dialogService.ShowConfirmationAsync(
                        "PDF oluşturuldu. Şimdi açmak ister misiniz?",
                        "Teklif PDF'i Hazır");
                    if (shouldOpen)
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath) { UseShellExecute = true });
                    }
                }
                else
                {
                    _toastService.ShowSuccess(archived
                        ? "PDF oluşturuldu ve müşteri belgelerine arşivlendi"
                        : "Teklif PDF'i oluşturuldu.");
                }
                return true;
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"PDF oluşturulamadı: {ex.Message}");
                return false;
            }
        }

        [RelayCommand]
        private async Task SendEmail()
        {
            if (SelectedCustomer == null || string.IsNullOrWhiteSpace(SelectedCustomer.Email))
            {
                _toastService.ShowWarning("Müşterinin e-posta adresi kayıtlı değil.");
                return;
            }

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"Teklif {SelectedCustomer.Email} adresine gönderilecek. Onaylıyor musunuz?",
                "E-Posta Gönder");
            if (!confirmed) return;

            string tempPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Teklif_{ProjectName}_{DateTime.UtcNow:yyyyMMddHHmmss}.pdf");

            try
            {
                if (!await GeneratePdfAsync(tempPath, false)) return;
                string subject = $"Teklif: {ProjectName}";
                string body = $"Sayın {SelectedCustomer.FullName},<br><br>Projenize ait teknik ve ticari teklifimiz ektedir.<br><br>Saygılarımızla,<br>Kamatek Teknik Servis";

                await _emailService.SendQuoteEmailAsync(SelectedCustomer.Email, subject, body, tempPath);
                _toastService.ShowSuccess("Teklif e-postası gönderildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"E-posta gönderilemedi: {ex.Message}");
            }
            finally
            {
                try { if (System.IO.File.Exists(tempPath)) System.IO.File.Delete(tempPath); } catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "ProjectQuoteEditorViewModel.cs"); }
            }
        }

        private ServiceProject CloneForExport() => new()
        {
            Id = CurrentProject.Id,
            Title = ProjectName.Trim(),
            Name = CurrentProject.Name,
            CustomerId = SelectedCustomer?.Id,
            Customer = SelectedCustomer,
            ProjectCode = CurrentProject.ProjectCode,
            ProjectScopeJson = ProjectScopeService.Serialize(RootNodes.ToList()),
            CurrencyCode = CurrencyCode,
            ExchangeRate = ExchangeRate,
            ExchangeRateDateUtc = ExchangeRateDateUtc,
            TotalBudget = SubTotalAfterDiscount,
            TotalCost = TotalCost,
            TotalProfit = TotalProfit,
            DiscountPercent = DiscountPercent,
            CreatedDate = CurrentProject.CreatedDate,
            PipelineStage = CurrentProject.PipelineStage,
            Status = CurrentProject.Status,
            TotalUnitCount = CurrentProject.TotalUnitCount,
            SurveyNotes = CurrentProject.SurveyNotes,
            QuoteItemsJson = CurrentProject.QuoteItemsJson,
            QuoteNumber = CurrentProject.QuoteNumber,
            QuoteStatus = CurrentProject.QuoteStatus,
            RevisionNumber = CurrentProject.RevisionNumber,
            SentDate = CurrentProject.SentDate,
            ValidUntil = CurrentProject.ValidUntil,
            ApprovedDate = CurrentProject.ApprovedDate,
            RejectedDate = CurrentProject.RejectedDate,
            RejectionReason = CurrentProject.RejectionReason,
            KdvRate = KdvRate,
            Notes = CurrentProject.Notes,
            PaymentTerms = CurrentProject.PaymentTerms,
            RevisionsJson = CurrentProject.RevisionsJson
        };

        private static Customer ToCustomer(ProjectQuoteCustomerDto source) => new()
        {
            Id = source.Id,
            CustomerCode = source.CustomerCode,
            FullName = source.FullName,
            PhoneNumber = source.PhoneNumber,
            Email = source.Email,
            City = source.City,
            District = source.District,
            Neighborhood = source.Neighborhood,
            Street = source.Street,
            BuildingNo = source.BuildingNo,
            ApartmentNo = source.ApartmentNo
        };

        private static Product ToProduct(ProjectQuoteProductDto source) => new()
        {
            Id = source.Id,
            ProductName = source.ProductName,
            SKU = source.Sku ?? string.Empty,
            ProductCategoryType = source.Category,
            PurchasePrice = source.PurchasePrice,
            SalePrice = source.SalePrice,
            ImagePath = source.ImagePath
        };

        private static ServiceProject ToProject(ProjectQuoteDetailDto source) => new()
        {
            Id = source.Id,
            Title = source.Title,
            Name = source.Title,
            CustomerId = source.CustomerId,
            ProjectCode = source.ProjectCode,
            ProjectScopeJson = source.ProjectScopeJson,
            CurrencyCode = source.CurrencyCode,
            ExchangeRate = source.ExchangeRate,
            ExchangeRateDateUtc = source.ExchangeRateDateUtc,
            ConvertedJobId = source.ConvertedJobId,
            ConvertedAtUtc = source.ConvertedAtUtc,
            DepositAmount = source.DepositAmount,
            TotalBudget = source.TotalBudget,
            TotalCost = source.TotalCost,
            TotalProfit = source.TotalProfit,
            DiscountPercent = source.DiscountPercent,
            CreatedDate = source.CreatedDate,
            PipelineStage = source.PipelineStage,
            Status = source.Status,
            TotalUnitCount = source.TotalUnitCount,
            SurveyNotes = source.SurveyNotes,
            QuoteItemsJson = source.QuoteItemsJson,
            QuoteNumber = source.QuoteNumber,
            QuoteStatus = source.QuoteStatus,
            RevisionNumber = source.RevisionNumber,
            SentDate = source.SentDate,
            ValidUntil = source.ValidUntil,
            ApprovedDate = source.ApprovedDate,
            RejectedDate = source.RejectedDate,
            RejectionReason = source.RejectionReason,
            KdvRate = source.KdvRate,
            Notes = source.Notes,
            PaymentTerms = source.PaymentTerms,
            RevisionsJson = source.RevisionsJson
        };

        private static string SanitizeFileName(string value)
        {
            var invalid = System.IO.Path.GetInvalidFileNameChars();
            return string.Concat(value.Trim().Select(character => invalid.Contains(character) ? '_' : character));
        }

        #region Ticari Şartname Şablonları (Apartman / Fabrika / Kurumsal Bakım)

        public sealed record CommercialTermTemplate(string Name, string TermsText);

        public IReadOnlyList<CommercialTermTemplate> CommercialTermTemplates { get; } = new[]
        {
            new CommercialTermTemplate(
                "Apartman / Site",
                "Ödeme: %40 sipariş avansı, %60 montaj ve devreye alma tesliminde.\n" +
                "Garanti: Kullanılan tüm ürünlerde 2 yıl distribütör, işçilikte 1 yıl servis garantisi.\n" +
                "Geçerlilik: Teklif tarihinden itibaren 15 takvim günü geçerlidir.\n" +
                "Teslimat: Onay sonrası 3-5 iş günü içinde montaj başlatılır; kablolama ve devreye alma dahildir."),
            new CommercialTermTemplate(
                "Fabrika / Endüstriyel",
                "Ödeme: %50 sipariş onayı ile peşin, %30 malzeme tesliminde, %20 geçici kabul ve test sonrasında.\n" +
                "Garanti: Endüstriyel ekipmanlarda 2 yıl garanti, 7/24 kritik arıza SLA desteği opsiyoneldir.\n" +
                "Geçerlilik: Teklif tarihinden itibaren 10 iş günü (kur değişimlerinde TCMB satış kuru esas alınır).\n" +
                "Teslimat: İş güvenliği (İSG) evrakları ve saha koordinasyonu sonrası 7-14 iş günü içinde teslim."),
            new CommercialTermTemplate(
                "Kurumsal Bakım Anlaşması",
                "Ödeme: Aylık / yıllık periyodik faturalandırma, fatura tarihinden itibaren 15 gün vade.\n" +
                "Garanti ve SLA: Yılda 4 periyodik koruyucu bakım + arıza bildiriminde en geç 24 saat içinde yerinde müdahale.\n" +
                "Geçerlilik: Teklif 30 gün geçerlidir; sözleşme süresi 12 aydır.\n" +
                "Kapsam: Yazılım güncellemeleri, sistem sağlık raporu ve arıza tespit işçiliği dahildir (yedek parça hariç).")
        };

        private CommercialTermTemplate? _selectedCommercialTemplate;
        public CommercialTermTemplate? SelectedCommercialTemplate
        {
            get => _selectedCommercialTemplate;
            set
            {
                if (SetProperty(ref _selectedCommercialTemplate, value))
                {
                    ApplyCommercialTemplateCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string CommercialTermsText
        {
            get => CurrentProject?.PaymentTerms ?? string.Empty;
            set
            {
                if (CurrentProject is null) return;
                if (CurrentProject.PaymentTerms != value)
                {
                    CurrentProject.PaymentTerms = value;
                    OnPropertyChanged();
                }
            }
        }

        private bool CanApplyCommercialTemplate() => SelectedCommercialTemplate is not null;

        [RelayCommand(CanExecute = nameof(CanApplyCommercialTemplate))]
        private void ApplyCommercialTemplate()
        {
            if (SelectedCommercialTemplate is null) return;
            CommercialTermsText = SelectedCommercialTemplate.TermsText;
            _toastService?.ShowSuccess($"'{SelectedCommercialTemplate.Name}' ticari şartnamesi uygulandı (UI + PDF).");
        }

        #endregion

        public async Task<bool> ConfirmCloseAsync()
        {
            if (!IsDirty) return true;
            return await _dialogService.ShowConfirmationAsync(
                "Kaydedilmemiş teklif değişiklikleri var. Kaydetmeden kapatmak istiyor musunuz?",
                "Kaydedilmemiş Değişiklikler");
        }

        [RelayCommand]
        private async Task Cancel(object? parameter)
        {
            if (!await ConfirmCloseAsync()) return;
            IsDirty = false;

            if (RequestCloseTab is not null)
            {
                RequestCloseTab.Invoke();
                return;
            }

            if (RequestCloseWindow is not null)
            {
                RequestCloseWindow.Invoke();
                return;
            }

            if (parameter is Window window && !ReferenceEquals(window, Application.Current?.MainWindow))
                window.Close();
        }

        public void Dispose()
        {
            Interlocked.Increment(ref _autoSaveVersion);
            _customerSearchCts?.Cancel();
            _customerSearchCts?.Dispose();
            _productSearchCts?.Cancel();
            _productSearchCts?.Dispose();
        }

        #endregion
    }

    /// <summary>
    /// Çevrimdışı otomatik kaydedilen teklif taslak verisi
    /// </summary>
    public class ProjectQuoteDraft
    {
        public int ProjectId { get; set; }
        public int? CustomerId { get; set; }
        public string ProjectName { get; set; } = string.Empty;
        public decimal DiscountPercent { get; set; }
        public decimal KdvRate { get; set; }
        public string ScopeJson { get; set; } = string.Empty;
        public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    }
}
