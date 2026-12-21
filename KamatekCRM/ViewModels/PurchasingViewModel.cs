using KamatekCrm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace KamatekCrm.ViewModels
{
    public class PurchasingLineItem : ObservableObject
    {
        public int? ProductId { get; set; }
        public bool IsNewProduct { get; set; }

        private string _productName = "";
        public string ProductName
        {
            get => _productName;
            set => SetProperty(ref _productName, value);
        }

        private string _sku = "";
        public string Sku
        {
            get => _sku;
            set => SetProperty(ref _sku, value);
        }

        private string _barcode = "";
        public string Barcode
        {
            get => _barcode;
            set => SetProperty(ref _barcode, value);
        }

        private string _unit = "Adet";
        public string Unit
        {
            get => _unit;
            set => SetProperty(ref _unit, value);
        }

        private int _quantity = 1;
        public int Quantity
        {
            get => _quantity;
            set
            {
                if (SetProperty(ref _quantity, value))
                    UpdateTotal();
            }
        }

        private decimal _unitPrice;
        public decimal UnitPrice
        {
            get => _unitPrice;
            set
            {
                if (SetProperty(ref _unitPrice, value))
                    UpdateTotal();
            }
        }

        private int _vatRate = 20;
        public int VatRate
        {
            get => _vatRate;
            set
            {
                if (SetProperty(ref _vatRate, value))
                    UpdateTotal();
            }
        }

        private decimal _lineTotal;
        public decimal LineTotal
        {
            get => _lineTotal;
            set => SetProperty(ref _lineTotal, value);
        }

        public void UpdateTotal()
        {
            var baseTotal = FinancialCalculator.RoundMoney(Quantity * UnitPrice);
            LineTotal = FinancialCalculator.RoundMoney(baseTotal + (baseTotal * VatRate / 100m));
        }
    }

    public partial class PurchasingViewModel : ViewModelBase
    {
        private readonly IPurchasingCommandService _purchasingCommands;
        private readonly ITransactionReadService _transactionReads;
        private readonly PurchaseReturnViewModel _purchaseReturnViewModel;
        private readonly IToastService _toastService;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly IDbContextFactory<AppDbContext>? _dbContextFactory;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private readonly IDialogService? _dialogService;
        private Guid _purchaseAttemptId = Guid.NewGuid();
        private Guid _partialReceiptAttemptId = Guid.NewGuid();
        private bool _isEditingExistingItem;

        public bool CanViewCost => _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

        public PurchasingViewModel(
            IPurchasingCommandService purchasingCommands,
            ITransactionReadService transactionReads,
            PurchaseReturnViewModel purchaseReturnViewModel,
            IToastService toastService,
            IApplicationAuthorizationService? authorizationService = null,
            IDbContextFactory<AppDbContext>? dbContextFactory = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            IDialogService? dialogService = null)
        {
            _purchasingCommands = purchasingCommands;
            _transactionReads = transactionReads;
            _purchaseReturnViewModel = purchaseReturnViewModel;
            _toastService = toastService;
            _authorizationService = authorizationService;
            _dbContextFactory = dbContextFactory;
            _tabLauncher = tabLauncher;
            _dialogService = dialogService;

            OrderItems = new ObservableCollection<PurchasingLineItem>();
            OrderItems.CollectionChanged += OnOrderItemsCollectionChanged;

            SidebarItem = new PurchasingLineItem();
            SidebarSearchResults = new ObservableCollection<PurchaseProductLookupDto>();

            // Commands

            
                // Init
            InitializeAsync().SafeFireAndForget("PurchasingViewModel.InitializeAsync");
        }

        #region Properties
        
        private bool _isBusy;
        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    OnPropertyChanged(nameof(IsNotBusy));
                }
            }
        }

        public bool IsNotBusy => !IsBusy;

        // Header Properties
        private ObservableCollection<SupplierLookupDto> _suppliers = new();
        public ObservableCollection<SupplierLookupDto> Suppliers
        {
            get => _suppliers;
            set => SetProperty(ref _suppliers, value);
        }

        private SupplierLookupDto? _selectedSupplier;
        public SupplierLookupDto? SelectedSupplier
        {
            get => _selectedSupplier;
            set => SetProperty(ref _selectedSupplier, value);
        }

        private ObservableCollection<WarehouseLookupDto> _warehouses = new();
        public ObservableCollection<WarehouseLookupDto> Warehouses
        {
            get => _warehouses;
            set => SetProperty(ref _warehouses, value);
        }

        private WarehouseLookupDto? _selectedWarehouse;
        public WarehouseLookupDto? SelectedWarehouse
        {
            get => _selectedWarehouse;
            set => SetProperty(ref _selectedWarehouse, value);
        }

        public string[] PaymentMethods { get; } = new[]
        {
            "Cari Borç (Vadeli)",
            "Nakit Peşin",
            "Kredi Kartı",
            "Banka Havalesi"
        };

        private string _selectedPaymentMethod = "Cari Borç (Vadeli)";
        public string SelectedPaymentMethod
        {
            get => _selectedPaymentMethod;
            set => SetProperty(ref _selectedPaymentMethod, value);
        }

        private string _invoiceNumber = "";
        public string InvoiceNumber
        {
            get => _invoiceNumber;
            set => SetProperty(ref _invoiceNumber, value);
        }

        private DateTime _invoiceDate = DateTime.Today;
        public DateTime InvoiceDate
        {
            get => _invoiceDate;
            set => SetProperty(ref _invoiceDate, value);
        }

        // Main List
        public ObservableCollection<PurchasingLineItem> OrderItems { get; }

        public decimal GrandTotal => FinancialCalculator.RoundMoney(OrderItems.Sum(x => x.LineTotal));

        // Sidebar Properties
        private bool _isSidebarOpen;
        public bool IsSidebarOpen
        {
            get => _isSidebarOpen;
            set => SetProperty(ref _isSidebarOpen, value);
        }

        private string _sidebarSearchQuery = "";
        private CancellationTokenSource? _searchCts;
        public string SidebarSearchQuery
        {
            get => _sidebarSearchQuery;
            set
            {
                if (SetProperty(ref _sidebarSearchQuery, value))
                {
                    _ = PerformSearchDebounced(value);
                }
            }
        }

        private bool _isShowingSearchResults;
        public bool IsShowingSearchResults
        {
            get => _isShowingSearchResults;
            set => SetProperty(ref _isShowingSearchResults, value);
        }

        private ObservableCollection<PurchaseProductLookupDto>? _sidebarSearchResults;
        public ObservableCollection<PurchaseProductLookupDto>? SidebarSearchResults
        {
            get => _sidebarSearchResults;
            set => SetProperty(ref _sidebarSearchResults, value);
        }

        private PurchasingLineItem? _sidebarItem;
        public PurchasingLineItem? SidebarItem
        {
            get => _sidebarItem;
            set => SetProperty(ref _sidebarItem, value);
        }

        // History
        private bool _isHistoryOpen;
        public bool IsHistoryOpen
        {
            get => _isHistoryOpen;
            set
            {
                if (SetProperty(ref _isHistoryOpen, value) && value)
                {
                    LoadHistoryAsync().SafeFireAndForget("PurchasingViewModel.LoadHistoryAsync");
                }
            }
        }

        private ObservableCollection<PurchaseHistoryDto> _historyOrders = new();
        public ObservableCollection<PurchaseHistoryDto> HistoryOrders
        {
            get => _historyOrders;
            set => SetProperty(ref _historyOrders, value);
        }

        #endregion


        #region Commands

        
        
        
        
        
        
        
        

        #endregion


        #region Methods

        private async Task InitializeAsync()
        {
            IsBusy = true;
            try
            {
                var result = await _transactionReads.GetPurchasingWorkspaceAsync(historyTake: 0);
                if (result.IsFailure || result.Value is null) throw new InvalidOperationException(result.Error);
                Suppliers = new ObservableCollection<SupplierLookupDto>(result.Value.Suppliers);
                Warehouses = new ObservableCollection<WarehouseLookupDto>(result.Value.Warehouses);
                SelectedWarehouse = Warehouses.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Veriler yüklenirken hata oluştu: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private void OnOrderItemsCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.OldItems != null)
            {
                foreach (var oldItem in e.OldItems.OfType<PurchasingLineItem>())
                {
                    oldItem.PropertyChanged -= OnLineItemPropertyChanged;
                }
            }

            if (e.NewItems != null)
            {
                foreach (var newItem in e.NewItems.OfType<PurchasingLineItem>())
                {
                    newItem.PropertyChanged -= OnLineItemPropertyChanged;
                    newItem.PropertyChanged += OnLineItemPropertyChanged;
                }
            }

            OnPropertyChanged(nameof(GrandTotal));
        }

        private void OnLineItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(PurchasingLineItem.LineTotal)
                or nameof(PurchasingLineItem.Quantity)
                or nameof(PurchasingLineItem.UnitPrice)
                or nameof(PurchasingLineItem.VatRate))
            {
                OnPropertyChanged(nameof(GrandTotal));
            }
        }

        private void ResetSidebar()
        {
            _isEditingExistingItem = false;
            SidebarSearchQuery = "";
            SidebarSearchResults?.Clear();
            IsShowingSearchResults = false;
            SidebarItem = new PurchasingLineItem { IsNewProduct = true };
        }

        [RelayCommand]
        private void OpenSidebar(PurchasingLineItem? item = null)
        {
            if (item != null)
            {
                _isEditingExistingItem = true;
                SidebarItem = item;
                IsSidebarOpen = true;
            }
            else
            {
                ResetSidebar();
                IsSidebarOpen = true;
            }
        }

        [RelayCommand]
        private void CloseSidebar()
        {
            IsSidebarOpen = false;
        }

        [RelayCommand]
        private void OpenHistory()
        {
            var window = new Views.PurchaseReturnWindow
            {
                DataContext = _purchaseReturnViewModel
            };
            WpfDialogService.ShowModalWindow(window);
        }

        [RelayCommand]
        private void UploadPdf()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "PDF Dosyaları (*.pdf)|*.pdf",
                Title = "Fatura Yükle (PDF)"
            };

            if (dialog.ShowDialog() == true)
            {
                IsBusy = true;
                try
                {
                    var parser = new Services.PdfInvoiceParserService();
                    var items = parser.Parse(dialog.FileName);

                    if (items.Count == 0)
                    {
                        _toastService.ShowWarning("PDF'ten okunabilen uygun kalem bulunamadı.");
                        return;
                    }

                    var vm = new PdfImportPreviewViewModel(items);
                    var window = new Views.PdfImportPreviewWindow
                    {
                        DataContext = vm
                    };

                    WpfDialogService.ShowModalWindow(window);

                    if (vm.IsConfirmed)
                    {
                        foreach (var item in vm.ParsedItems)
                        {
                            OrderItems.Add(new PurchasingLineItem
                            {
                                ProductName = item.ProductName,
                                Quantity = item.Quantity,
                                UnitPrice = item.UnitPrice,
                                VatRate = (int)item.TaxRate,
                                LineTotal = item.LineTotal,
                                IsNewProduct = true
                            });
                        }
                        OnPropertyChanged(nameof(GrandTotal));
                        _toastService.ShowSuccess($"{vm.ParsedItems.Count} kalem PDF faturadan başarıyla eklendi.");
                    }
                }
                catch (Exception ex)
                {
                    _toastService.ShowError($"PDF Okuma Hatası: {ex.Message}");
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        private async Task PerformSearchDebounced(string query)
        {
            _searchCts?.Cancel();
            _searchCts = new CancellationTokenSource();
            var token = _searchCts.Token;

            try
            {
                if (string.IsNullOrWhiteSpace(query) || query.Length < 2)
                {
                    SidebarSearchResults?.Clear();
                    IsShowingSearchResults = false;
                    if (SidebarItem != null) SidebarItem.IsNewProduct = true;
                    return;
                }

                await Task.Delay(300, token); // Debounce

                var result = await _transactionReads.SearchPurchaseProductsAsync(query, 10, token);
                if (result.IsFailure || result.Value is null) throw new InvalidOperationException(result.Error);
                SidebarSearchResults = new ObservableCollection<PurchaseProductLookupDto>(result.Value);
                IsShowingSearchResults = result.Value.Any();
            }
            catch (TaskCanceledException catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "PurchasingViewModel.cs"); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Search error: {ex.Message}");
            }
        }

        [RelayCommand]
        private void SelectSearchResult(PurchaseProductLookupDto? product)
        {
            if (product == null) return;
            
            SidebarItem!.ProductId = product.Id;
            SidebarItem.IsNewProduct = false;
            SidebarItem.ProductName = product.ProductName;
            SidebarItem.Sku = product.Sku;
            SidebarItem.Barcode = product.Barcode;
            SidebarItem.Unit = product.Unit;
            SidebarItem.UnitPrice = product.PurchasePrice;
            SidebarItem.VatRate = product.VatRate;
            SidebarItem.Quantity = 1;
            SidebarItem.UpdateTotal();

            IsShowingSearchResults = false;
        }

        [RelayCommand]
        private void CreateNewProduct()
        {
            if (SidebarItem == null) return;
            SidebarItem.IsNewProduct = true;
            IsShowingSearchResults = false;
            SidebarItem.ProductName = SidebarSearchQuery;
        }

        [RelayCommand]
        private void AddLineItem()
        {
            if (SidebarItem == null) return;

            if (string.IsNullOrWhiteSpace(SidebarItem.ProductName))
            {
                _toastService.ShowWarning("Ürün adı girilmelidir.");
                return;
            }
            if (SidebarItem.Quantity <= 0)
            {
                _toastService.ShowWarning("Miktar 0'dan büyük olmalıdır.");
                return;
            }

            SidebarItem.UpdateTotal();
            if (!_isEditingExistingItem && !OrderItems.Contains(SidebarItem))
            {
                OrderItems.Add(SidebarItem);
            }
            OnPropertyChanged(nameof(GrandTotal));
            ResetSidebar();
            IsSidebarOpen = false;
        }

        [RelayCommand]
        private void RemoveLineItem(PurchasingLineItem? item)
        {
            if (item != null)
            {
                OrderItems.Remove(item);
                OnPropertyChanged(nameof(GrandTotal));
            }
        }

        [RelayCommand]
        private async Task SaveAndReceive()
        {
            if (SelectedSupplier is null || SelectedWarehouse is null)
            {
                _toastService.ShowWarning("Tedarikçi ve teslim deposu seçilmelidir.");
                return;
            }
            if (OrderItems.Count == 0)
            {
                _toastService.ShowWarning("En az bir satın alma kalemi ekleyin.");
                return;
            }

            IsBusy = true;
            try
            {
                var paymentMethod = ParsePaymentMethod(SelectedPaymentMethod);
                var command = new CreatePurchaseCommand(
                    SelectedSupplier.Id,
                    string.IsNullOrWhiteSpace(InvoiceNumber) ? $"INV-{DateTime.UtcNow:yyyyMMddHHmmss}" : InvoiceNumber,
                    InvoiceDate,
                    OrderItems.Select(item => new PurchaseLineInput(
                        item.ProductId,
                        item.ProductName,
                        item.Quantity,
                        item.UnitPrice,
                        0,
                        item.VatRate,
                        item.LineTotal,
                        item.Sku,
                        item.Barcode,
                        item.Unit)).ToList(),
                    null,
                    App.CurrentUser?.AdSoyad ?? "Sistem",
                    _purchaseAttemptId.ToString(),
                    true,
                    SelectedWarehouse.Id,
                    new[] { new PaymentAllocationInput(paymentMethod, GrandTotal) });
                var result = await _purchasingCommands.CreatePurchaseAsync(command);
                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                _toastService.ShowSuccess("Sipariş, stok, cari ve kasa kayıtları tek işlemde tamamlandı.");
                ApplyWaitingRepairsFromResult(result.Value);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing", result.Value?.PurchaseOrderId));
                if (result.Value?.WaitingRepairs is { Count: > 0 })
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
                OrderItems.Clear();
                _purchaseAttemptId = Guid.NewGuid();
                SelectedSupplier = null;
                InvoiceNumber = string.Empty;
                InvoiceDate = DateTime.Today;
                OnPropertyChanged(nameof(GrandTotal));
                await LoadHistoryAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ======================== S2B: KISMİ MAL KABUL, CTRL+V İRSALİYE & WAITING-FOR-PARTS ========================

        public sealed record OpenPurchaseOrderOption(
            int Id,
            string InvoiceNumber,
            string SupplierName,
            int SupplierPaymentTermDays,
            PurchaseStatus Status,
            DateTime OrderDate,
            string DisplayLabel);

        public sealed class PartialReceiptLineVm : ObservableObject
        {
            private int _quantityToReceive;
            private decimal _unitCost;
            private decimal _vatRate;

            public int PurchaseOrderItemId { get; init; }
            public int ProductId { get; init; }
            public string ProductName { get; init; } = string.Empty;
            public int OrderedQuantity { get; init; }
            public int AlreadyReceived { get; init; }
            public int RemainingQuantity => Math.Max(0, OrderedQuantity - AlreadyReceived);
            public decimal PreviousAverageCost { get; init; }

            public int QuantityToReceive
            {
                get => _quantityToReceive;
                set
                {
                    var clamped = Math.Max(0, Math.Min(value, RemainingQuantity));
                    if (SetProperty(ref _quantityToReceive, clamped))
                    {
                        OnPropertyChanged(nameof(LineGrossTotal));
                        Changed?.Invoke();
                    }
                }
            }

            public decimal UnitCost
            {
                get => _unitCost;
                set
                {
                    var safe = Math.Max(0m, value);
                    if (SetProperty(ref _unitCost, safe))
                    {
                        OnPropertyChanged(nameof(PriceSpikePercent));
                        OnPropertyChanged(nameof(HasPriceSpike));
                        OnPropertyChanged(nameof(PriceSpikeLabel));
                        OnPropertyChanged(nameof(LineGrossTotal));
                        Changed?.Invoke();
                    }
                }
            }

            public decimal VatRate
            {
                get => _vatRate;
                set
                {
                    var safe = Math.Clamp(value, 0m, 100m);
                    if (SetProperty(ref _vatRate, safe))
                    {
                        OnPropertyChanged(nameof(LineGrossTotal));
                        Changed?.Invoke();
                    }
                }
            }

            public decimal PriceSpikePercent => PreviousAverageCost > 0m && UnitCost > PreviousAverageCost
                ? Math.Round(((UnitCost - PreviousAverageCost) / PreviousAverageCost) * 100m, 1)
                : 0m;

            public bool HasPriceSpike => PriceSpikePercent >= 15m;
            public string PriceSpikeLabel => HasPriceSpike ? $"+%{PriceSpikePercent:N1} maliyet artışı" : string.Empty;
            public decimal LineGrossTotal => Math.Round((QuantityToReceive * UnitCost) * (1m + (VatRate / 100m)), 2);

            public Action? Changed { get; set; }
        }

        private bool _isPartialReceiptOpen;
        public bool IsPartialReceiptOpen
        {
            get => _isPartialReceiptOpen;
            set => SetProperty(ref _isPartialReceiptOpen, value);
        }

        public ObservableCollection<OpenPurchaseOrderOption> OpenOrders { get; } = new();
        public ObservableCollection<PartialReceiptLineVm> PartialReceiptLines { get; } = new();
        public ObservableCollection<PurchaseOrderDocumentDto> AttachedOrderDocuments { get; } = new();
        public ObservableCollection<WaitingRepairMatchDto> WaitingRepairs { get; } = new();

        public bool HasWaitingRepairs => WaitingRepairs.Count > 0;
        public string WaitingRepairsSummary => WaitingRepairs.Count == 0
            ? string.Empty
            : $"Teslim alınan parçaları bekleyen {WaitingRepairs.Count} tamir kaydı var.";

        private OpenPurchaseOrderOption? _selectedOpenOrder;
        public OpenPurchaseOrderOption? SelectedOpenOrder
        {
            get => _selectedOpenOrder;
            set
            {
                if (SetProperty(ref _selectedOpenOrder, value))
                {
                    OnPropertyChanged(nameof(HasSelectedOpenOrder));
                    if (value != null)
                        LoadSelectedOpenOrderDetailsAsync(value).SafeFireAndForget("PurchasingViewModel.LoadSelectedOpenOrderDetailsAsync");
                    else
                    {
                        PartialReceiptLines.Clear();
                        AttachedOrderDocuments.Clear();
                        OnPropertyChanged(nameof(PartialReceiptTotal));
                    }
                }
            }
        }

        public bool HasSelectedOpenOrder => SelectedOpenOrder != null;

        private string _partialWaybillNumber = string.Empty;
        public string PartialWaybillNumber
        {
            get => _partialWaybillNumber;
            set => SetProperty(ref _partialWaybillNumber, value);
        }

        private string _partialInvoiceNumber = string.Empty;
        public string PartialInvoiceNumber
        {
            get => _partialInvoiceNumber;
            set => SetProperty(ref _partialInvoiceNumber, value);
        }

        private DateTime? _partialDueDate;
        public DateTime? PartialDueDate
        {
            get => _partialDueDate;
            set => SetProperty(ref _partialDueDate, value);
        }

        private decimal _partialImmediatePaymentAmount;
        public decimal PartialImmediatePaymentAmount
        {
            get => _partialImmediatePaymentAmount;
            set => SetProperty(ref _partialImmediatePaymentAmount, Math.Max(0m, value));
        }

        private string _partialPaymentMethod = "Cari (Vadeli)";
        public string PartialPaymentMethod
        {
            get => _partialPaymentMethod;
            set => SetProperty(ref _partialPaymentMethod, value);
        }

        private string _partialNotes = string.Empty;
        public string PartialNotes
        {
            get => _partialNotes;
            set => SetProperty(ref _partialNotes, value);
        }

        public decimal PartialReceiptTotal => PartialReceiptLines.Sum(l => l.LineGrossTotal);
        public bool HasAnyPriceSpike => PartialReceiptLines.Any(l => l.QuantityToReceive > 0 && l.HasPriceSpike);

        [RelayCommand]
        private async Task OpenPartialReceiptDrawer()
        {
            IsPartialReceiptOpen = true;
            await LoadOpenOrdersAsync();
        }

        [RelayCommand]
        private void ClosePartialReceiptDrawer()
        {
            IsPartialReceiptOpen = false;
        }

        private async Task LoadOpenOrdersAsync()
        {
            if (_dbContextFactory is null) return;
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var rows = await ctx.PurchaseOrders.AsNoTracking()
                    .Include(po => po.Supplier)
                    .Where(po => po.Status == PurchaseStatus.Pending ||
                                 po.Status == PurchaseStatus.Ordered ||
                                 po.Status == PurchaseStatus.Shipped ||
                                 po.Status == PurchaseStatus.PartiallyReceived)
                    .OrderByDescending(po => po.OrderDate)
                    .Take(50)
                    .Select(po => new
                    {
                        po.Id,
                        po.InvoiceNumber,
                        SupplierName = string.IsNullOrWhiteSpace(po.Supplier.CompanyName) ? po.Supplier.Name : po.Supplier.CompanyName,
                        po.Supplier.PaymentTermDays,
                        po.Status,
                        po.OrderDate
                    })
                    .ToListAsync();

                OpenOrders.Clear();
                foreach (var r in rows)
                {
                    var label = $"#{r.Id} • {r.InvoiceNumber} • {r.SupplierName} ({r.Status})";
                    OpenOrders.Add(new OpenPurchaseOrderOption(r.Id, r.InvoiceNumber, r.SupplierName, r.PaymentTermDays, r.Status, r.OrderDate, label));
                }

                if (OpenOrders.Count > 0 && SelectedOpenOrder == null)
                    SelectedOpenOrder = OpenOrders[0];
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Açık siparişler yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadSelectedOpenOrderDetailsAsync(OpenPurchaseOrderOption option)
        {
            if (_dbContextFactory is null) return;
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                var order = await ctx.PurchaseOrders.AsNoTracking()
                    .Include(po => po.Items)
                    .SingleOrDefaultAsync(po => po.Id == option.Id);

                PartialReceiptLines.Clear();
                if (order != null)
                {
                    var productIds = order.Items.Where(i => i.ProductId.HasValue).Select(i => i.ProductId!.Value).Distinct().ToList();
                    var avgCosts = productIds.Count > 0
                        ? await ctx.Products.AsNoTracking()
                            .Where(p => productIds.Contains(p.Id))
                            .ToDictionaryAsync(p => p.Id, p => p.AverageCost > 0 ? p.AverageCost : p.PurchasePrice)
                        : new Dictionary<int, decimal>();

                    foreach (var item in order.Items)
                    {
                        var remaining = Math.Max(0, item.Quantity - item.ReceivedQuantity);
                        if (remaining <= 0 || !item.ProductId.HasValue) continue;
                        var prevCost = avgCosts.TryGetValue(item.ProductId.Value, out var c) ? c : item.UnitPrice;
                        var lineVm = new PartialReceiptLineVm
                        {
                            PurchaseOrderItemId = item.Id,
                            ProductId = item.ProductId.Value,
                            ProductName = item.ProductName,
                            OrderedQuantity = item.Quantity,
                            AlreadyReceived = item.ReceivedQuantity,
                            PreviousAverageCost = prevCost,
                            QuantityToReceive = remaining,
                            UnitCost = item.UnitPrice,
                            VatRate = item.TaxRate,
                            Changed = () =>
                            {
                                OnPropertyChanged(nameof(PartialReceiptTotal));
                                OnPropertyChanged(nameof(HasAnyPriceSpike));
                            }
                        };
                        PartialReceiptLines.Add(lineVm);
                    }

                    PartialInvoiceNumber = order.InvoiceNumber;
                    PartialWaybillNumber = order.WaybillNumber ?? string.Empty;
                    PartialDueDate = (order.PaymentDueDateUtc ?? DateTime.UtcNow.AddDays(Math.Max(0, option.SupplierPaymentTermDays))).ToLocalTime().Date;
                    PartialImmediatePaymentAmount = 0m;
                    PartialNotes = string.Empty;
                    _partialReceiptAttemptId = Guid.NewGuid();
                }

                await LoadAttachedDocumentsAsync(option.Id);
                OnPropertyChanged(nameof(PartialReceiptTotal));
                OnPropertyChanged(nameof(HasAnyPriceSpike));
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Sipariş detayları yüklenemedi: {ex.Message}");
            }
        }

        private async Task LoadAttachedDocumentsAsync(int purchaseOrderId)
        {
            var res = await _purchasingCommands.GetPurchaseOrderDocumentsAsync(purchaseOrderId);
            AttachedOrderDocuments.Clear();
            if (res.IsSuccess && res.Value != null)
            {
                foreach (var doc in res.Value) AttachedOrderDocuments.Add(doc);
            }
        }

        [RelayCommand]
        private async Task ConfirmPartialReceipt()
        {
            if (SelectedOpenOrder is null)
            {
                _toastService.ShowWarning("Kısmi mal kabul için açık bir sipariş seçin.");
                return;
            }
            if (SelectedWarehouse is null)
            {
                _toastService.ShowWarning("Teslim deposu seçilmelidir.");
                return;
            }

            var lines = PartialReceiptLines
                .Where(l => l.QuantityToReceive > 0)
                .Select(l => new PartialReceiptLineInput(l.PurchaseOrderItemId, l.QuantityToReceive, l.UnitCost, l.VatRate))
                .ToList();

            if (lines.Count == 0)
            {
                _toastService.ShowWarning("En az bir kalem için teslim miktarı girin.");
                return;
            }

            var settlements = new List<PaymentAllocationInput>();
            var method = ParsePaymentMethod(PartialPaymentMethod);
            if (PartialImmediatePaymentAmount > 0 && method != PaymentMethod.OnAccount)
            {
                settlements.Add(new PaymentAllocationInput(method, PartialImmediatePaymentAmount, PartialWaybillNumber));
            }

            IsBusy = true;
            try
            {
                var dueUtc = PartialDueDate.HasValue
                    ? DateTime.SpecifyKind(PartialDueDate.Value.Date, DateTimeKind.Local).ToUniversalTime()
                    : (DateTime?)null;

                var request = new PartialReceiptRequest(
                    SelectedOpenOrder.Id,
                    SelectedWarehouse.Id,
                    lines,
                    settlements,
                    PartialWaybillNumber,
                    PartialInvoiceNumber,
                    dueUtc,
                    PartialNotes,
                    App.CurrentUser?.AdSoyad ?? "Sistem",
                    _partialReceiptAttemptId.ToString());

                var result = await _purchasingCommands.ReceivePurchasePartialAsync(request);
                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                _partialReceiptAttemptId = Guid.NewGuid();
                if (result.Value?.PriceSpikeWarnings is { Count: > 0 } spikes)
                {
                    _toastService.ShowWarning("Maliyet Artış Uyarısı",
                        $"{spikes.Count} üründe %15+ maliyet artışı tespit edildi (örn: {spikes[0].ProductName} +%{spikes[0].SpikePercent:N1}).");
                }
                else
                {
                    _toastService.ShowSuccess("Kısmi mal kabul ve stok/cari güncellemesi tamamlandı.");
                }

                ApplyWaitingRepairsFromResult(result.Value);
                ApplyPriceProtectionFromResult(result.Value);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing", SelectedOpenOrder.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance"));
                if (result.Value?.WaitingRepairs is { Count: > 0 })
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));

                IsPartialReceiptOpen = false;
                await LoadOpenOrdersAsync();
                await LoadHistoryAsync();
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task AttachWaybillFromFile()
        {
            if (SelectedOpenOrder is null)
            {
                _toastService.ShowWarning("İrsaliye eklemek için önce açık sipariş seçin.");
                return;
            }
            if (_dialogService is null) return;

            var path = await _dialogService.ShowOpenFileDialogAsync(
                "İrsaliye / Fatura Seç",
                "Belgeler (*.pdf;*.png;*.jpg;*.jpeg)|*.pdf;*.png;*.jpg;*.jpeg|Tüm Dosyalar (*.*)|*.*");
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;

            var bytes = await File.ReadAllBytesAsync(path);
            var ext = Path.GetExtension(path).ToLowerInvariant();
            var mime = ext switch
            {
                ".pdf" => "application/pdf",
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                _ => "application/octet-stream"
            };
            await SaveWaybillBytesAsync(SelectedOpenOrder.Id, Path.GetFileName(path), mime, bytes);
        }

        public async Task AttachWaybillImageBytesAsync(byte[] pngBytes)
        {
            if (SelectedOpenOrder is null)
            {
                _toastService.ShowWarning("Pano görselini kaydetmek için Kısmi Mal Kabul çekmecesinde bir sipariş seçin.");
                return;
            }
            var fileName = $"irsaliye-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png";
            await SaveWaybillBytesAsync(SelectedOpenOrder.Id, fileName, "image/png", pngBytes);
        }

        private async Task SaveWaybillBytesAsync(int purchaseOrderId, string fileName, string mimeType, byte[] bytes)
        {
            try
            {
                var baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KamatekCrm", "uploads", "purchasing", $"po-{purchaseOrderId}");
                Directory.CreateDirectory(baseDir);

                var safeName = $"{DateTime.UtcNow:yyyyMMddHHmmss}_{Path.GetFileName(fileName)}";
                var fullPath = Path.Combine(baseDir, safeName);
                await File.WriteAllBytesAsync(fullPath, bytes);

                var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
                var relativePath = Path.Combine("uploads", "purchasing", $"po-{purchaseOrderId}", safeName);

                var res = await _purchasingCommands.SavePurchaseOrderDocumentAsync(new SavePurchaseOrderDocumentCommand(
                    purchaseOrderId,
                    null,
                    fileName,
                    relativePath,
                    mimeType,
                    bytes.LongLength,
                    sha256,
                    App.CurrentUser?.AdSoyad ?? "Sistem"));

                if (res.IsFailure)
                {
                    _toastService.ShowError(res.Error);
                    return;
                }

                await LoadAttachedDocumentsAsync(purchaseOrderId);
                _toastService.ShowSuccess("İrsaliye / fatura arşivlendi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Belge kaydedilemedi: {ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenAttachedDocument(PurchaseOrderDocumentDto? doc)
        {
            if (doc == null || string.IsNullOrWhiteSpace(doc.RelativePath)) return;
            try
            {
                var fullPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KamatekCrm",
                    doc.RelativePath);
                if (!File.Exists(fullPath))
                {
                    _toastService.ShowWarning("Belge dosyası diskte bulunamadı.");
                    return;
                }
                Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Belge açılamadı: {ex.Message}");
            }
        }

        private void ApplyWaitingRepairsFromResult(PurchaseCommandResult? result)
        {
            WaitingRepairs.Clear();
            if (result?.WaitingRepairs != null)
            {
                foreach (var match in result.WaitingRepairs)
                    WaitingRepairs.Add(match);
            }
            OnPropertyChanged(nameof(HasWaitingRepairs));
            OnPropertyChanged(nameof(WaitingRepairsSummary));
        }

        [RelayCommand]
        private void OpenWaitingRepair(WaitingRepairMatchDto? match)
        {
            if (match == null) return;
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", match.JobId));
            _toastService.ShowInfo("Tamir Kaydı", $"{match.JobCode} ({match.CustomerName} - {match.DeviceSummary}) tamir listesinde vurgulanmak üzere işaretlendi.");
        }

        [RelayCommand]
        private void DismissWaitingRepairs()
        {
            WaitingRepairs.Clear();
            OnPropertyChanged(nameof(HasWaitingRepairs));
            OnPropertyChanged(nameof(WaitingRepairsSummary));
        }

        private static PaymentMethod ParsePaymentMethod(string value) =>
            value.Contains("Cari", StringComparison.OrdinalIgnoreCase) ? PaymentMethod.OnAccount :
            value.Contains("Kart", StringComparison.OrdinalIgnoreCase) ? PaymentMethod.CreditCard :
            value.Contains("Havale", StringComparison.OrdinalIgnoreCase) ? PaymentMethod.BankTransfer :
            PaymentMethod.Cash;

        private async Task LoadHistoryAsync()
        {
            try
            {
                var result = await _transactionReads.GetPurchaseHistoryAsync(20);
                if (result.IsFailure || result.Value is null) throw new InvalidOperationException(result.Error);
                HistoryOrders = new ObservableCollection<PurchaseHistoryDto>(result.Value);
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Geçmiş yüklenemedi: {ex.Message}");
            }
        }

        #endregion

    }
}




