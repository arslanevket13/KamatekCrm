using KamatekCrm.Helpers;
using KamatekCrm.Events;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using ClosedXML.Excel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Services.Domain;
using KamatekCrm.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Stok/Ürün yönetimi ViewModel - GÜNCELLENMİŞ VERSİYON
    /// </summary>
    public partial class ProductViewModel : ViewModelBase
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IInventoryDomainService _inventoryDomainService;
        private readonly IProductImageService _imageService;
        private readonly KamatekCrm.Shared.Services.IDialogService? _dialogService;
        private readonly IToastService? _toastService;
        private readonly IWorkOrderIntelligenceService? _intelligenceService;
        private readonly IServiceJobReadService? _serviceJobReadService;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private Product? _selectedProduct;
        private string _searchText = string.Empty;
        private System.Threading.CancellationTokenSource? _stockUpdateDebounceCts;
        private System.Threading.CancellationTokenSource? _searchCts;
        private System.Threading.CancellationTokenSource? _loadCts;
        private ICollectionView? _productsView;
        private string _statusMessage = string.Empty;
        private bool _isActionSuccessful;
        private int _currentPage = 1;
        private const int DefaultPageSize = 50;
        private int _totalFilteredCount;
        private int _totalProductCount;
        private int _totalStockQuantityCount;
        private int _totalMetersInStock;
        private int _totalKgInStock;
        private int _lowStockCount;
        private decimal _totalInventoryValue;

        public bool CanViewCost => _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        /// <summary>
        /// Ürünler koleksiyonu
        /// </summary>
        public ObservableCollection<Product> Products { get; set; }

        /// <summary>
        /// Filtrelenmiş ürün listesi
        /// </summary>
        public ICollectionView ProductsView => _productsView!;

        /// <summary>
        /// Seçili ürün
        /// </summary>
        public Product? SelectedProduct
        {
            get => _selectedProduct;
            set
            {
                if (SetProperty(ref _selectedProduct, value))
                {
                    OnPropertyChanged(nameof(IsProductSelected));
                    OnPropertyChanged(nameof(HasProductPhoto));
                    UploadProductPhotoCommand.NotifyCanExecuteChanged();
                    DeleteProductPhotoCommand.NotifyCanExecuteChanged();
                    TransferStockCommand.NotifyCanExecuteChanged();
                    EditProductCommand.NotifyCanExecuteChanged();
                    DeleteProductCommand.NotifyCanExecuteChanged();
                    PrintBarcodeLabelCommand.NotifyCanExecuteChanged();
                }
            }
        }

        /// <summary>
        /// Arama metni
        /// </summary>
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    _searchCts?.Cancel();
                    _searchCts = new System.Threading.CancellationTokenSource();
                    var token = _searchCts.Token;
                    DebouncedFilterAsync(token).SafeFireAndForget("ProductViewModel.DebouncedFilterAsync");
                }
            }
        }

        private async Task DebouncedFilterAsync(System.Threading.CancellationToken token)
        {
            try
            {
                await Task.Delay(300, token);
                if (!token.IsCancellationRequested)
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    await LoadProductsAsync(token);
                }
            }
            catch (System.OperationCanceledException catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "ProductViewModel.cs"); }
        }

        /// <summary>
        /// Durum mesajı
        /// </summary>
        public string StatusMessage
        {
            get => _statusMessage;
            set => SetProperty(ref _statusMessage, value);
        }

        /// <summary>
        /// İşlem başarılı mı?
        /// </summary>
        public bool IsActionSuccessful
        {
            get => _isActionSuccessful;
            set => SetProperty(ref _isActionSuccessful, value);
        }

        public bool IsProductSelected => SelectedProduct != null;
        public bool HasProductPhoto => SelectedProduct != null && !string.IsNullOrWhiteSpace(SelectedProduct.ImagePath);

        // ===== SAYFALAMA & KPI METRİK PROPERTİES (SQL AGGREGATE) =====
        public int PageSize => DefaultPageSize;

        public int CurrentPage
        {
            get => _currentPage;
            set
            {
                var clamped = Math.Max(1, Math.Min(value, Math.Max(1, TotalPages)));
                if (SetProperty(ref _currentPage, clamped))
                {
                    NotifyPagingProperties();
                    LoadProductsAsync().SafeFireAndForget("ProductViewModel.LoadProductsAsync");
                }
            }
        }

        public int TotalFilteredCount => _totalFilteredCount;
        public int TotalPages => Math.Max(1, (int)Math.Ceiling(_totalFilteredCount / (double)DefaultPageSize));
        public bool HasPreviousPage => _currentPage > 1;
        public bool HasNextPage => _currentPage < TotalPages;
        public string PageDisplay => $"{_currentPage} / {TotalPages} ({_totalFilteredCount:N0} kayıt)";

        private void NotifyPagingProperties()
        {
            OnPropertyChanged(nameof(TotalFilteredCount));
            OnPropertyChanged(nameof(TotalPages));
            OnPropertyChanged(nameof(HasPreviousPage));
            OnPropertyChanged(nameof(HasNextPage));
            OnPropertyChanged(nameof(PageDisplay));
            NextPageCommand.NotifyCanExecuteChanged();
            PreviousPageCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(HasNextPage))]
        private void NextPage() => CurrentPage++;

        [RelayCommand(CanExecute = nameof(HasPreviousPage))]
        private void PreviousPage() => CurrentPage--;

        public int TotalProductCount => _totalProductCount;
        public int TotalStockQuantityCount => _totalStockQuantityCount;
        public int TotalMetersInStock => _totalMetersInStock;
        public int TotalKgInStock => _totalKgInStock;
        public int LowStockCount => _lowStockCount;
        public decimal TotalInventoryValue => _totalInventoryValue;
        public string TotalInventoryValueDisplay => $"₺{TotalInventoryValue:N0}";

        // ===== FİLTRELEME PROPERTİES =====
        private string _selectedCategoryFilter = "Tümü";
        public string SelectedCategoryFilter
        {
            get => _selectedCategoryFilter;
            set
            {
                if (SetProperty(ref _selectedCategoryFilter, value))
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    LoadProductsAsync().SafeFireAndForget("ProductViewModel.FilterCategory");
                }
            }
        }

        private string _stockStatusFilter = "Tümü";
        public string StockStatusFilter
        {
            get => _stockStatusFilter;
            set
            {
                if (SetProperty(ref _stockStatusFilter, value))
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    LoadProductsAsync().SafeFireAndForget("ProductViewModel.FilterStockStatus");
                }
            }
        }

        public ObservableCollection<string> CategoryFilterItems { get; } = new()
        {
            "Tümü", "Kamera", "Diyafon", "Yangın Alarmı", "Hırsız Alarmı", "Akıllı Ev", "Erişim Kontrolü", "Uydu", "Fiber Optik", "Genel"
        };

        public void NotifyKpiMetrics()
        {
            OnPropertyChanged(nameof(TotalProductCount));
            OnPropertyChanged(nameof(TotalStockQuantityCount));
            OnPropertyChanged(nameof(TotalMetersInStock));
            OnPropertyChanged(nameof(TotalKgInStock));
            OnPropertyChanged(nameof(LowStockCount));
            OnPropertyChanged(nameof(TotalInventoryValue));
            OnPropertyChanged(nameof(TotalInventoryValueDisplay));
        }

        /// <summary>
        /// Constructor
        /// </summary>
        public ProductViewModel(
            IInventoryDomainService inventoryDomainService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            KamatekCrm.Shared.Services.IDialogService? dialogService = null,
            IToastService? toastService = null,
            IWorkOrderIntelligenceService? intelligenceService = null,
            IServiceJobReadService? serviceJobReadService = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            IApplicationAuthorizationService? authorizationService = null)
        {
            _inventoryDomainService = inventoryDomainService;
            _dbContextFactory = dbContextFactory;
            _dialogService = dialogService;
            _toastService = toastService;
            _intelligenceService = intelligenceService;
            _serviceJobReadService = serviceJobReadService;
            _tabLauncher = tabLauncher;
            _authorizationService = authorizationService;
            _imageService = new ProductImageService();
            Products = new ObservableCollection<Product>();

            _productsView = CollectionViewSource.GetDefaultView(Products);

            // Verileri sayfalı ve asenkron yükle (500k ölçek uyumlu)
            LoadProductsAsync().SafeFireAndForget("ProductViewModel.InitialLoadAsync");

            // Stok güncellemelerine abone ol (Debounced UI refresh)
            EventAggregator.Instance.Subscribe<StockUpdatedEvent>(OnStockUpdated);
        }

        /// <summary>
        /// Ürünleri veritabanından server-side filtreli, sayfalı ve SQL KPI ile yükler (500k ölçek).
        /// </summary>
        public async Task LoadProductsAsync(System.Threading.CancellationToken cancellationToken = default)
        {
            _loadCts?.Cancel();
            _loadCts = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var ct = _loadCts.Token;

            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

                IQueryable<Product> query = context.Products.AsNoTracking();

                if (!string.IsNullOrWhiteSpace(SearchText))
                {
                    var search = SearchText.Trim().ToLower();
                    query = query.Where(p =>
                        (p.ProductName != null && p.ProductName.ToLower().Contains(search)) ||
                        (p.SKU != null && p.SKU.ToLower().Contains(search)) ||
                        (p.Barcode != null && p.Barcode.ToLower().Contains(search)) ||
                        (p.Category != null && p.Category.Name != null && p.Category.Name.ToLower().Contains(search)) ||
                        (p.Brand != null && p.Brand.BrandName != null && p.Brand.BrandName.ToLower().Contains(search)));
                }

                if (!string.IsNullOrEmpty(SelectedCategoryFilter) && SelectedCategoryFilter != "Tümü")
                {
                    var cat = SelectedCategoryFilter;
                    query = query.Where(p => p.Category != null && p.Category.Name == cat);
                }

                if (!string.IsNullOrEmpty(StockStatusFilter) && StockStatusFilter != "Tümü")
                {
                    if (StockStatusFilter == "Stokta Var")
                        query = query.Where(p => p.TotalStockQuantity > 0);
                    else if (StockStatusFilter == "Kritik Stok")
                        query = query.Where(p => p.TotalStockQuantity > 0 && p.TotalStockQuantity <= (p.MinStockLevel > 0 ? p.MinStockLevel : 5));
                    else if (StockStatusFilter == "Tükenenler")
                        query = query.Where(p => p.TotalStockQuantity <= 0);
                }

                var filteredCount = await query.CountAsync(ct);
                var totalPages = Math.Max(1, (int)Math.Ceiling(filteredCount / (double)DefaultPageSize));
                var safePage = Math.Max(1, Math.Min(_currentPage, totalPages));

                var pageProducts = await query
                    .OrderBy(p => p.ProductName)
                    .ThenBy(p => p.Id)
                    .Skip((safePage - 1) * DefaultPageSize)
                    .Take(DefaultPageSize)
                    .Include(p => p.Category)
                    .Include(p => p.Brand)
                    .ToListAsync(ct);

                var pageIds = pageProducts.Select(p => p.Id).ToList();
                var physicalByProduct = pageIds.Count > 0
                    ? await context.Inventories
                        .AsNoTracking()
                        .Where(i => i.ProductId.HasValue && pageIds.Contains(i.ProductId.Value))
                        .GroupBy(i => i.ProductId!.Value)
                        .Select(g => new { ProductId = g.Key, Total = g.Sum(i => i.Quantity) })
                        .ToDictionaryAsync(x => x.ProductId, x => x.Total, ct)
                    : new Dictionary<int, int>();

                var reservedByProduct = pageIds.Count > 0
                    ? await _inventoryDomainService.GetReservedQuantitiesByProductIdsAsync(pageIds, ct)
                    : new Dictionary<int, int>();

                foreach (var product in pageProducts)
                {
                    if (physicalByProduct.TryGetValue(product.Id, out var physicalQty))
                        product.TotalStockQuantity = physicalQty;
                    product.ReservedStockQuantity = reservedByProduct.TryGetValue(product.Id, out var resQty) ? resQty : 0;
                }

                var allProductsQuery = context.Products.AsNoTracking();
                var totalProducts = await allProductsQuery.CountAsync(ct);
                var lowStock = await allProductsQuery.CountAsync(p => p.TotalStockQuantity <= (p.MinStockLevel > 0 ? p.MinStockLevel : 5), ct);
                var totalValue = await allProductsQuery.SumAsync(p => (decimal?)(p.TotalStockQuantity * p.PurchasePrice), ct) ?? 0m;
                var totalPieces = await allProductsQuery
                    .Where(p => p.Unit == null || p.Unit == "" || p.Unit == "Adet" || p.Unit == "Paket" || p.Unit == "Kutu" || p.Unit == "Set" || p.Unit == "pcs")
                    .SumAsync(p => (int?)p.TotalStockQuantity, ct) ?? 0;
                var totalMeters = await allProductsQuery
                    .Where(p => p.Unit == "Metre" || p.Unit == "m")
                    .SumAsync(p => (int?)p.TotalStockQuantity, ct) ?? 0;
                var totalKg = await allProductsQuery
                    .Where(p => p.Unit == "Kg" || p.Unit == "Kilogram" || p.Unit == "Litre")
                    .SumAsync(p => (int?)p.TotalStockQuantity, ct) ?? 0;

                if (ct.IsCancellationRequested) return;

                void ApplyToUi()
                {
                    _currentPage = safePage;
                    _totalFilteredCount = filteredCount;
                    _totalProductCount = totalProducts;
                    _lowStockCount = lowStock;
                    _totalInventoryValue = totalValue;
                    _totalStockQuantityCount = totalPieces;
                    _totalMetersInStock = totalMeters;
                    _totalKgInStock = totalKg;

                    Products.Clear();
                    foreach (var product in pageProducts)
                    {
                        Products.Add(product);
                    }

                    OnPropertyChanged(nameof(CurrentPage));
                    NotifyPagingProperties();
                    NotifyKpiMetrics();
                }

                if (Application.Current != null && !Application.Current.Dispatcher.CheckAccess())
                {
                    await Application.Current.Dispatcher.InvokeAsync(ApplyToUi);
                }
                else
                {
                    ApplyToUi();
                }
            }
            catch (System.OperationCanceledException cancelEx)
            {
                Serilog.Log.Debug(cancelEx, "Ürün listesi yükleme iptal edildi.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Ürün listesi yüklenirken hata oluştu.");
                StatusMessage = $"Ürünler yüklenirken hata: {ex.Message}";
                IsActionSuccessful = false;
            }
        }

        /// <summary>
        /// Global arama veya Dashboard drill-down üzerinden belirli bir ürünü listede seçer.
        /// </summary>
        public void FocusProductById(int productId)
        {
            if (productId <= 0) return;

            var target = Products.FirstOrDefault(p => p.Id == productId);
            if (target != null)
            {
                SelectedProduct = target;
                StatusMessage = $"Ürün seçildi: {target.ProductName} (SKU: {target.SKU})";
                IsActionSuccessful = true;
                return;
            }

            FocusProductByIdAsync(productId).SafeFireAndForget("ProductViewModel.FocusProductByIdAsync");
        }

        private async Task FocusProductByIdAsync(int productId)
        {
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync();
                var target = await context.Products
                    .AsNoTracking()
                    .Include(p => p.Category)
                    .Include(p => p.Brand)
                    .FirstOrDefaultAsync(p => p.Id == productId);

                if (target == null)
                {
                    StatusMessage = $"Aranan ürün bulunamadı (ID: {productId}).";
                    IsActionSuccessful = false;
                    return;
                }

                var reserved = await _inventoryDomainService.GetReservedQuantitiesByProductIdsAsync(new[] { productId });
                target.ReservedStockQuantity = reserved.TryGetValue(productId, out var resQty) ? resQty : 0;

                if (Products.All(p => p.Id != productId))
                {
                    Products.Insert(0, target);
                }
                SelectedProduct = Products.FirstOrDefault(p => p.Id == productId) ?? target;
                StatusMessage = $"Ürün seçildi: {target.ProductName} (SKU: {target.SKU})";
                IsActionSuccessful = true;
            }
            catch (Exception ex)
            {
                StatusMessage = $"Ürün seçilirken hata: {ex.Message}";
                IsActionSuccessful = false;
            }
        }

        /// <summary>
        /// Ürün filtreleme mantığı
        /// </summary>
        private void OnStockUpdated(StockUpdatedEvent e)
        {
            _stockUpdateDebounceCts?.Cancel();
            _stockUpdateDebounceCts = new System.Threading.CancellationTokenSource();
            var token = _stockUpdateDebounceCts.Token;
            DebouncedReloadProductsAsync(token).SafeFireAndForget("ProductViewModel.DebouncedReloadProductsAsync");
        }

        private async Task DebouncedReloadProductsAsync(System.Threading.CancellationToken token)
        {
            try
            {
                await Task.Delay(250, token);
                if (token.IsCancellationRequested) return;
                await LoadProductsAsync(token);
            }
            catch (System.OperationCanceledException catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "ProductViewModel.cs"); }
        }

        /// <summary>
        /// Yeni ürün ekleme penceresini aç
        /// </summary>
        [RelayCommand]
        private async Task OpenMaterialKitManagerAsync()
        {
            if (_intelligenceService is null || _serviceJobReadService is null || _dialogService is null || _toastService is null)
            {
                _toastService?.ShowWarning("Paket / Reçete yöneticisi servisi hazır değil.");
                return;
            }

            try
            {
                var vm = new MaterialKitManagerViewModel(_intelligenceService, _serviceJobReadService, _dialogService, _toastService);
                await vm.InitializeAsync();
                var win = new Views.MaterialKitManagerWindow(vm);
                WpfDialogService.ShowModalWindow(win);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Stok modülünden Paket / Reçete yöneticisi açılamadı.");
                _toastService.ShowError($"Paket yöneticisi açılamadı: {ex.GetBaseException().Message}");
            }
        }

        [RelayCommand]
        private void AddNewProduct()
        {
            _tabLauncher?.OpenAddProductTab(null, onSaved: RefreshProductList);
        }

        /// <summary>
        /// Seçili ürün için Barkod Etiketi Yazdır penceresini aç
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsProductSelected))]
        private void PrintBarcodeLabel()
        {
            if (SelectedProduct == null) return;

            var vm = new BarcodeLabelPrintViewModel(
                SelectedProduct.ProductName,
                SelectedProduct.SKU,
                SelectedProduct.Barcode,
                SelectedProduct.SalePrice,
                SelectedProduct.Currency,
                _dialogService,
                _toastService);

            var window = new Views.BarcodeLabelPrintWindow
            {
                DataContext = vm
            };
            WpfDialogService.ShowModalWindow(window);
        }

        /// <summary>
        /// Seçili ürünü düzenle
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsProductSelected))]
        private void EditProduct()
        {
            if (SelectedProduct == null) return;

            _tabLauncher?.OpenAddProductTab(SelectedProduct, onSaved: () =>
            {
                RefreshProductList();
                StatusMessage = "Ürün güncellendi.";
                IsActionSuccessful = true;
            });
        }

        /// <summary>
        /// Seçili ürünü sil
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsProductSelected))]
        private async Task DeleteProduct()
        {
            if (SelectedProduct == null) return;

            if (_authorizationService != null)
            {
                var auth = _authorizationService.Authorize(ApplicationPermission.DeleteRecords);
                if (auth.IsFailure)
                {
                    StatusMessage = auth.Error;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning("Yetki Gerekli", auth.Error);
                    return;
                }
            }

            bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                $"'{SelectedProduct.ProductName}' ürününü silmek istediğinize emin misiniz?",
                "Ürün Sil");
            if (confirmed)
            {
                try
                {
                    await using var context = await _dbContextFactory.CreateDbContextAsync();
                    var productToDelete = await context.Products.FindAsync(SelectedProduct.Id);
                    if (productToDelete != null)
                    {
                        context.Products.Remove(productToDelete);
                        await context.SaveChangesAsync();

                        RefreshProductList();
                        StatusMessage = "Ürün başarıyla silindi.";
                        IsActionSuccessful = true;
                    }
                }
                catch (DbUpdateConcurrencyException)
                {
                    StatusMessage = "Bu ürün başka bir kullanıcı tarafından değiştirilmiş. Listeyi yenileyip tekrar deneyin.";
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning("Eşzamanlılık Çakışması", StatusMessage);
                    RefreshProductList();
                }
                catch (Exception ex)
                {
                    StatusMessage = $"Ürün silinirken hata oluştu: {ex.Message}";
                    IsActionSuccessful = false;
                }
            }
        }

        /// <summary>
        /// Excel'den ürün içe aktar (tek atomik transaction + gerekçeli StockTransaction + xmin uyumlu)
        /// Excel formatı: SKU | Ürün Adı | Kategori | Alış Fiyatı | Satış Fiyatı | Stok Miktarı
        /// </summary>
        [RelayCommand]
        private async Task ImportExcel()
        {
            if (_authorizationService != null)
            {
                var auth = _authorizationService.Authorize(ApplicationPermission.AdjustInventory);
                if (auth.IsFailure)
                {
                    StatusMessage = auth.Error;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning("Yetki Gerekli", auth.Error);
                    return;
                }
            }

            var openDialog = new OpenFileDialog
            {
                Filter = "Excel Dosyası (*.xlsx)|*.xlsx|Tüm Dosyalar (*.*)|*.*",
                Title = "Ürün Listesi İçe Aktar"
            };

            if (openDialog.ShowDialog() != true) return;

            try
            {
                using var workbook = new XLWorkbook(openDialog.FileName);
                var worksheet = workbook.Worksheet(1);
                var rows = worksheet.RangeUsed()?.RowsUsed().Skip(1).ToList();

                if (rows == null || rows.Count == 0)
                {
                    StatusMessage = "Excel dosyasında veri bulunamadı.";
                    IsActionSuccessful = false;
                    return;
                }

                int addedCount = 0;
                int updatedCount = 0;
                int skippedCount = 0;
                var notFoundCategories = new List<string>();
                var nowUtc = DateTime.UtcNow;

                await using var context = await _dbContextFactory.CreateDbContextAsync();
                await context.ExecuteInTransactionAsync(async transaction =>
                {
                    var mainWarehouse = await context.Warehouses.FirstOrDefaultAsync(w => w.IsActive && !w.IsQuarantine);
                    if (mainWarehouse == null)
                    {
                        mainWarehouse = new Warehouse
                        {
                            Name = "Ana Depo",
                            Type = WarehouseType.MainWarehouse,
                            IsActive = true
                        };
                        context.Warehouses.Add(mainWarehouse);
                        await context.SaveChangesAsync();
                    }

                    var categoriesByLower = await context.Categories
                        .ToDictionaryAsync(c => c.Name.ToLower(), c => c);

                    var parsedRows = new List<(string? Sku, string? Name, string? Category, decimal PurchasePrice, decimal SalePrice, int StockQty)>();
                    var skusToLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var row in rows)
                    {
                        try
                        {
                            var sku = row.Cell(1).GetValue<string>()?.Trim();
                            var productName = row.Cell(2).GetValue<string>()?.Trim();
                            var categoryName = row.Cell(3).GetValue<string>()?.Trim();
                            var purchasePriceStr = row.Cell(4).GetValue<string>();
                            var salePriceStr = row.Cell(5).GetValue<string>();
                            var stockQtyStr = row.Cell(6).GetValue<string>();

                            if (string.IsNullOrEmpty(sku) && string.IsNullOrEmpty(productName))
                                continue;

                            decimal.TryParse(purchasePriceStr, out decimal purchasePrice);
                            decimal.TryParse(salePriceStr, out decimal salePrice);
                            int.TryParse(stockQtyStr, out int stockQty);

                            if (!string.IsNullOrEmpty(sku))
                                skusToLookup.Add(sku.ToLower());

                            parsedRows.Add((sku, productName, categoryName, Math.Max(0, purchasePrice), Math.Max(0, salePrice), Math.Max(0, stockQty)));
                        }
                        catch
                        {
                            skippedCount++;
                        }
                    }

                    var existingBySku = skusToLookup.Count > 0
                        ? await context.Products
                            .Where(p => p.SKU != null && skusToLookup.Contains(p.SKU.ToLower()))
                            .ToDictionaryAsync(p => p.SKU!.ToLower(), p => p)
                        : new Dictionary<string, Product>();

                    var pendingOpeningStocks = new List<(Product Product, int StockQty, decimal PurchasePrice)>();

                    foreach (var r in parsedRows)
                    {
                        Category? category = null;
                        if (!string.IsNullOrEmpty(r.Category))
                        {
                            var catKey = r.Category.ToLower();
                            if (!categoriesByLower.TryGetValue(catKey, out category))
                            {
                                category = new Category { Name = r.Category };
                                context.Categories.Add(category);
                                categoriesByLower[catKey] = category;
                                notFoundCategories.Add(r.Category);
                            }
                        }

                        if (!string.IsNullOrEmpty(r.Sku) && existingBySku.TryGetValue(r.Sku.ToLower(), out var existingProduct))
                        {
                            // Tracked entity üzerinde doğrudan güncelleme (detached Update yok)
                            existingProduct.ProductName = r.Name ?? existingProduct.ProductName;
                            existingProduct.PurchasePrice = r.PurchasePrice;
                            existingProduct.SalePrice = r.SalePrice;
                            if (category != null) existingProduct.Category = category;
                            updatedCount++;
                        }
                        else
                        {
                            var newProduct = new Product
                            {
                                SKU = r.Sku ?? $"IMP-{nowUtc:yyyyMMdd}-{Guid.NewGuid().ToString()[..6].ToUpper()}",
                                ProductName = r.Name ?? "İsimsiz Ürün",
                                PurchasePrice = r.PurchasePrice,
                                AverageCost = r.PurchasePrice,
                                SalePrice = r.SalePrice,
                                Category = category,
                                Unit = "Adet",
                                VatRate = 20,
                                Currency = "TRY",
                                TotalStockQuantity = r.StockQty
                            };

                            context.Products.Add(newProduct);
                            if (!string.IsNullOrEmpty(newProduct.SKU))
                                existingBySku[newProduct.SKU.ToLower()] = newProduct;

                            if (r.StockQty > 0)
                                pendingOpeningStocks.Add((newProduct, r.StockQty, r.PurchasePrice));

                            addedCount++;
                        }
                    }

                    // Ürün ve kategorileri transaction içinde flush et (ID üretimi)
                    await context.SaveChangesAsync();

                    foreach (var entry in pendingOpeningStocks)
                    {
                        context.Inventories.Add(new Inventory
                        {
                            ProductId = entry.Product.Id,
                            WarehouseId = mainWarehouse.Id,
                            Quantity = entry.StockQty,
                            AverageCost = entry.PurchasePrice
                        });

                        context.StockTransactions.Add(new StockTransaction
                        {
                            ProductId = entry.Product.Id,
                            TargetWarehouseId = mainWarehouse.Id,
                            Quantity = entry.StockQty,
                            TransactionType = StockTransactionType.OpeningStock,
                            UnitCost = entry.PurchasePrice,
                            Date = nowUtc,
                            Description = "Excel Açılış / İçe Aktarım Stoğu",
                            ReferenceId = $"IMP-{nowUtc:yyyyMMddHHmmss}"
                        });
                    }

                    await context.SaveChangesAsync();
                    if (transaction is not null)
                        await transaction.CommitAsync();
                    return true;
                });

                var message = $"İçe aktarım tamamlandı.\n\n" +
                              $"Eklenen: {addedCount} ürün\n" +
                              $"Güncellenen: {updatedCount} ürün\n" +
                              $"Atlanan: {skippedCount} satır";

                if (notFoundCategories.Count > 0)
                {
                    message += $"\n\nOluşturulan yeni kategoriler:\n{string.Join(", ", notFoundCategories.Distinct())}";
                }

                if (_dialogService != null)
                {
                    await _dialogService.ShowMessageAsync(message, "İçe Aktarım Sonucu");
                }
                else
                {
                    _toastService?.ShowSuccess("İçe Aktarım Sonucu", message);
                }

                StatusMessage = $"{addedCount} ürün eklendi, {updatedCount} ürün güncellendi.";
                IsActionSuccessful = true;

                RefreshProductList();
            }
            catch (DbUpdateConcurrencyException)
            {
                StatusMessage = "İçe aktarım sırasında eşzamanlı güncelleme çakışması oluştu. Lütfen tekrar deneyin.";
                IsActionSuccessful = false;
                _toastService?.ShowWarning("Eşzamanlılık Çakışması", StatusMessage);
            }
            catch (Exception ex)
            {
                StatusMessage = $"İçe aktarım hatası: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError("Hata", $"Excel okuma hatası: {ex.Message}");
            }
        }

        /// <summary>
        /// Stok transfer penceresini aç
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsProductSelected))]
        private void TransferStock()
        {
            if (SelectedProduct == null) return;

            var vm = new StockTransferViewModel(_inventoryDomainService, _dbContextFactory);
            var window = new Views.StockTransferView(vm);

            // ViewModel'deki SelectedProduct'ı set et
            vm.SelectedProduct = SelectedProduct;

            WpfDialogService.ShowModalWindow(window);

            // Transfer sonrası ana listedeki stok miktarını güncelle
            RefreshProductList();
        }

        /// <summary>
        /// Ürün listesini yenile
        /// </summary>
        private void RefreshProductList()
        {
            LoadProductsAsync().SafeFireAndForget("ProductViewModel.RefreshProductList");
        }

        #region Product Photo Management

        /// <summary>
        /// Dosya seçici açar, seçilen görseli ProductImageService ile sıkıştırıp kaydeder
        /// ve Product.ImagePath'i günceller.
        /// </summary>
        [RelayCommand(CanExecute = nameof(IsProductSelected))]
        private async Task UploadProductPhoto()
        {
            if (SelectedProduct == null) return;

            var dialog = new OpenFileDialog
            {
                Title = "Ürün Fotoğrafı Seç",
                Filter = "Resim Dosyaları (*.jpg;*.jpeg;*.png;*.webp;*.bmp)|*.jpg;*.jpeg;*.png;*.webp;*.bmp",
                Multiselect = false
            };

            if (dialog.ShowDialog() != true) return;

            try
            {
                // Eski görseli sil
                _imageService.DeleteProductImage(SelectedProduct.ImagePath);

                // Yeni görseli sıkıştırıp kaydet (relative path döner)
                var relativePath = await _imageService.SaveProductImageAsync(dialog.FileName);

                // DB güncelle
                await using var context = await _dbContextFactory.CreateDbContextAsync();
                var dbProduct = await context.Products.FindAsync(SelectedProduct.Id);
                if (dbProduct != null)
                {
                    dbProduct.ImagePath = relativePath;
                    await context.SaveChangesAsync();
                }

                SelectedProduct.ImagePath = relativePath;

                var fileName = Path.GetFileName(relativePath);
                StatusMessage = $"✅ Fotoğraf güncellendi: {fileName}";
                IsActionSuccessful = true;

                RefreshProductList();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Fotoğraf yükleme hatası: {ex.Message}";
                IsActionSuccessful = false;
            }
        }

        /// <summary>
        /// Ürün fotoğrafını siler ve ImagePath'i temizler.
        /// </summary>
        [RelayCommand(CanExecute = nameof(HasProductPhoto))]
        private async Task DeleteProductPhoto()
        {
            if (SelectedProduct?.ImagePath == null) return;

            if (_authorizationService != null)
            {
                var auth = _authorizationService.Authorize(ApplicationPermission.DeleteRecords);
                if (auth.IsFailure)
                {
                    StatusMessage = auth.Error;
                    IsActionSuccessful = false;
                    _toastService?.ShowWarning("Yetki Gerekli", auth.Error);
                    return;
                }
            }

            bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                $"'{SelectedProduct.ProductName}' ürününün fotoğrafını silmek istediğinizden emin misiniz?",
                "Fotoğrafı Sil");

            if (!confirmed) return;

            try
            {
                // ProductImageService ile sil (relative path destekli)
                _imageService.DeleteProductImage(SelectedProduct.ImagePath);

                await using var context = await _dbContextFactory.CreateDbContextAsync();
                var dbProduct = await context.Products.FindAsync(SelectedProduct.Id);
                if (dbProduct != null)
                {
                    dbProduct.ImagePath = null;
                    await context.SaveChangesAsync();
                }

                SelectedProduct.ImagePath = null;
                StatusMessage = "Fotoğraf silindi.";
                IsActionSuccessful = true;

                RefreshProductList();
            }
            catch (DbUpdateConcurrencyException)
            {
                StatusMessage = "Ürün başka bir kullanıcı tarafından değiştirilmiş. Listeyi yenileyip tekrar deneyin.";
                IsActionSuccessful = false;
                _toastService?.ShowWarning("Eşzamanlılık Çakışması", StatusMessage);
                RefreshProductList();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Fotoğraf silme hatası: {ex.Message}";
                IsActionSuccessful = false;
            }
        }

        // ======================== S3: HIZLI STOK ÇEKMECESİ & SERİ NO İZLEME ========================

        private bool _isQuickStockDrawerOpen;
        public bool IsQuickStockDrawerOpen
        {
            get => _isQuickStockDrawerOpen;
            set => SetProperty(ref _isQuickStockDrawerOpen, value);
        }

        private Product? _quickStockProduct;
        public Product? QuickStockProduct
        {
            get => _quickStockProduct;
            set => SetProperty(ref _quickStockProduct, value);
        }

        private int _quickStockDelta = 1;
        public int QuickStockDelta
        {
            get => _quickStockDelta;
            set => SetProperty(ref _quickStockDelta, value);
        }

        private string _quickStockReason = string.Empty;
        public string QuickStockReason
        {
            get => _quickStockReason;
            set => SetProperty(ref _quickStockReason, value);
        }

        public ObservableCollection<Warehouse> QuickStockWarehouses { get; } = new();

        private Warehouse? _selectedQuickStockWarehouse;
        public Warehouse? SelectedQuickStockWarehouse
        {
            get => _selectedQuickStockWarehouse;
            set => SetProperty(ref _selectedQuickStockWarehouse, value);
        }

        [RelayCommand]
        private async Task QuickAdjustStock(Product? product)
        {
            var target = product ?? SelectedProduct;
            if (target == null) return;

            QuickStockProduct = target;
            QuickStockDelta = 1;
            QuickStockReason = string.Empty;
            IsQuickStockDrawerOpen = true;

            if (QuickStockWarehouses.Count == 0)
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var warehouses = await ctx.Warehouses.AsNoTracking()
                    .Where(w => w.IsActive && !w.IsQuarantine)
                    .OrderBy(w => w.Name)
                    .Take(50)
                    .ToListAsync();
                foreach (var w in warehouses) QuickStockWarehouses.Add(w);
                SelectedQuickStockWarehouse = QuickStockWarehouses.FirstOrDefault();
            }
        }

        [RelayCommand]
        private void CloseQuickStockDrawer() => IsQuickStockDrawerOpen = false;

        [RelayCommand]
        private async Task ApplyQuickStockAdjustment()
        {
            if (QuickStockProduct == null || SelectedQuickStockWarehouse == null)
            {
                _toastService?.ShowWarning("Ürün ve depo seçilmelidir.");
                return;
            }
            if (QuickStockDelta == 0)
            {
                _toastService?.ShowWarning("Stok değişim miktarı 0 olamaz.");
                return;
            }
            if (string.IsNullOrWhiteSpace(QuickStockReason))
            {
                _toastService?.ShowWarning("Hızlı stok giriş/çıkış için gerekçe zorunludur.");
                return;
            }

            try
            {
                await _inventoryDomainService.AdjustStockAsync(new StockAdjustmentRequest
                {
                    ProductId = QuickStockProduct.Id,
                    WarehouseId = SelectedQuickStockWarehouse.Id,
                    QuantityChange = QuickStockDelta,
                    Reason = QuickStockReason.Trim(),
                    ReferenceId = $"QADJ-{DateTime.UtcNow:yyyyMMddHHmmss}"
                });

                IsQuickStockDrawerOpen = false;
                StatusMessage = $"Hızlı stok hareketi işlendi ({QuickStockProduct.ProductName}: {QuickStockDelta:+#;-#;0}).";
                IsActionSuccessful = true;
                _toastService?.ShowSuccess("Stok Güncellendi", StatusMessage);
                RefreshProductList();
            }
            catch (Exception ex)
            {
                StatusMessage = $"Stok hareketi başarısız: {ex.Message}";
                IsActionSuccessful = false;
                _toastService?.ShowError("Hata", ex.Message);
            }
        }

        private bool _isSerialTraceOpen;
        public bool IsSerialTraceOpen
        {
            get => _isSerialTraceOpen;
            set => SetProperty(ref _isSerialTraceOpen, value);
        }

        private string _serialTraceQuery = string.Empty;
        public string SerialTraceQuery
        {
            get => _serialTraceQuery;
            set => SetProperty(ref _serialTraceQuery, value);
        }

        private SerialTraceResult? _serialTraceResult;
        public SerialTraceResult? SerialTraceResult
        {
            get => _serialTraceResult;
            set
            {
                if (SetProperty(ref _serialTraceResult, value))
                    OnPropertyChanged(nameof(HasSerialTraceResult));
            }
        }

        public bool HasSerialTraceResult => SerialTraceResult != null;

        [RelayCommand]
        private void OpenSerialTraceDrawer()
        {
            SerialTraceQuery = string.Empty;
            SerialTraceResult = null;
            IsSerialTraceOpen = true;
        }

        [RelayCommand]
        private void CloseSerialTraceDrawer() => IsSerialTraceOpen = false;

        [RelayCommand]
        private async Task SearchSerialTrace()
        {
            if (string.IsNullOrWhiteSpace(SerialTraceQuery))
            {
                _toastService?.ShowWarning("Sorgulanacak seri numarasını girin.");
                return;
            }

            try
            {
                var result = await _inventoryDomainService.TraceSerialNumberAsync(SerialTraceQuery.Trim());
                SerialTraceResult = result;
                if (result == null)
                {
                    _toastService?.ShowWarning("Kayıt Bulunamadı", $"'{SerialTraceQuery.Trim()}' seri numarası sistemde bulunamadı.");
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Seri No Sorgu Hatası", ex.Message);
            }
        }

        #endregion
    }
}
