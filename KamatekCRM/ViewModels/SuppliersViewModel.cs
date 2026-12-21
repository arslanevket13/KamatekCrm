using KamatekCrm.Helpers;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Repositories;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.IO;

namespace KamatekCrm.ViewModels
{
    public partial class SuppliersViewModel : ViewModelBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly Services.IToastService? _toastService;
        private readonly KamatekCrm.Shared.Services.IDialogService? _dialogService;
        private readonly IPurchasingCommandService? _purchasingCommands;
        private readonly IDbContextFactory<AppDbContext>? _dbContextFactory;
        private readonly IApplicationAuthorizationService? _authorizationService;
        private readonly ISupplier360Service? _supplier360Service;
        private readonly PdfService? _pdfService;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private CancellationTokenSource? _searchCts;
        private bool _isBusy;
        private int _currentPage = 1;
        private const int DefaultPageSize = 40;
        private int _totalFilteredCount;
        private int _selectedTabIndex;

        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set => SetProperty(ref _selectedTabIndex, value);
        }

        public bool CanViewCost => _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;
        public bool CanDeleteSupplierPermission => _authorizationService?.IsAuthorized(ApplicationPermission.DeleteRecords) ?? false;

        public SuppliersViewModel(
            IUnitOfWork unitOfWork,
            Services.IToastService? toastService = null,
            KamatekCrm.Shared.Services.IDialogService? dialogService = null,
            IPurchasingCommandService? purchasingCommands = null,
            IDbContextFactory<AppDbContext>? dbContextFactory = null,
            IApplicationAuthorizationService? authorizationService = null,
            ISupplier360Service? supplier360Service = null,
            PdfService? pdfService = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            ILogoMediaService? logoMediaService = null)
        {
            _unitOfWork = unitOfWork;
            _toastService = toastService;
            _dialogService = dialogService;
            _purchasingCommands = purchasingCommands;
            _dbContextFactory = dbContextFactory;
            _authorizationService = authorizationService;
            _supplier360Service = supplier360Service;
            _pdfService = pdfService;
            _tabLauncher = tabLauncher;
            _logoMediaService = logoMediaService;
            _ = Refresh();
        }

        public void FocusSupplier(int supplierId, int initialTabIndex = 0)
        {
            SelectedTabIndex = Math.Clamp(initialTabIndex, 0, 4);
            FocusSupplierAsync(supplierId).SafeFireAndForget("SuppliersViewModel.FocusSupplierAsync");
        }

        private async Task FocusSupplierAsync(int supplierId)
        {
            var inList = Suppliers.FirstOrDefault(s => s.Id == supplierId);
            if (inList != null)
            {
                SelectedSupplier = inList;
                return;
            }
            if (_dbContextFactory is null) return;
            await using var ctx = await _dbContextFactory.CreateDbContextAsync();
            var found = await ctx.Suppliers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == supplierId && !s.IsDeleted);
            if (found != null)
            {
                Suppliers.Insert(0, found);
                SelectedSupplier = found;
            }
        }

        #region Properties

        private ObservableCollection<Supplier> _suppliers = new ObservableCollection<Supplier>();
        public ObservableCollection<Supplier> Suppliers
        {
            get => _suppliers;
            set
            {
                if (SetProperty(ref _suppliers, value))
                {
                    OnPropertyChanged(nameof(FilteredSuppliers));
                }
            }
        }

        public ObservableCollection<Supplier> FilteredSuppliers => Suppliers;
        public ObservableCollection<Product> LinkedProducts { get; } = new();
        public ObservableCollection<SupplierLedgerEntryDto> LedgerEntries { get; } = new();
        public string LinkedProductsCountDisplay => $"Bağlı Ürünler ({LinkedProducts.Count})";
        public string LedgerCountDisplay => $"Cari Hareketler ({LedgerEntries.Count})";

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    SaveSupplierCommand.NotifyCanExecuteChanged();
                    DeleteSupplierCommand.NotifyCanExecuteChanged();
                    SubmitSupplierPaymentCommand.NotifyCanExecuteChanged();
                    ReverseLedgerEntryCommand.NotifyCanExecuteChanged();
                }
            }
        }

        // ===== 500k SAYFALAMA =====
        public int CurrentPage
        {
            get => _currentPage;
            set
            {
                var clamped = Math.Max(1, Math.Min(value, Math.Max(1, TotalPages)));
                if (SetProperty(ref _currentPage, clamped))
                {
                    NotifyPagingProperties();
                    LoadSuppliersAsync(CancellationToken.None).SafeFireAndForget("SuppliersViewModel.PageChange");
                }
            }
        }

        public int TotalFilteredCount => _totalFilteredCount;
        public int TotalPages => Math.Max(1, (int)Math.Ceiling(_totalFilteredCount / (double)DefaultPageSize));
        public bool HasPreviousPage => _currentPage > 1;
        public bool HasNextPage => _currentPage < TotalPages;
        public string PageDisplay => $"{_currentPage} / {TotalPages} ({_totalFilteredCount:N0})";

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

        // ===== 4 KOVA VADE YAŞLANDIRMA =====
        private SupplierAgingSummaryDto _agingSummary = new(0m, 0m, 0m, 0m, 0m, 0m);
        public SupplierAgingSummaryDto AgingSummary
        {
            get => _agingSummary;
            private set => SetProperty(ref _agingSummary, value);
        }

        private bool _isPaymentDrawerOpen;
        public bool IsPaymentDrawerOpen
        {
            get => _isPaymentDrawerOpen;
            set => SetProperty(ref _isPaymentDrawerOpen, value);
        }

        private decimal _paymentAmount;
        public decimal PaymentAmount
        {
            get => _paymentAmount;
            set
            {
                if (SetProperty(ref _paymentAmount, Math.Max(0m, value)))
                    SubmitSupplierPaymentCommand.NotifyCanExecuteChanged();
            }
        }

        public ObservableCollection<string> SupplierPaymentMethods { get; } = new() { "Nakit", "Havale/EFT", "Kredi Kartı", "Çek", "Senet" };

        private string _selectedPaymentMethod = "Havale/EFT";
        public string SelectedPaymentMethod
        {
            get => _selectedPaymentMethod;
            set
            {
                if (SetProperty(ref _selectedPaymentMethod, value))
                    OnPropertyChanged(nameof(IsCheckOrPromissorySelected));
            }
        }

        public bool IsCheckOrPromissorySelected => SelectedPaymentMethod is "Çek" or "Senet";

        private DateTime? _paymentDueDate;
        public DateTime? PaymentDueDate
        {
            get => _paymentDueDate;
            set => SetProperty(ref _paymentDueDate, value);
        }

        private string _paymentReferenceNo = string.Empty;
        public string PaymentReferenceNo
        {
            get => _paymentReferenceNo;
            set => SetProperty(ref _paymentReferenceNo, value);
        }

        private string _paymentDescription = string.Empty;
        public string PaymentDescription
        {
            get => _paymentDescription;
            set => SetProperty(ref _paymentDescription, value);
        }

        private Supplier? _selectedSupplier;
        public Supplier? SelectedSupplier
        {
            get => _selectedSupplier;
            set
            {
                if (SetProperty(ref _selectedSupplier, value))
                {
                    SaveSupplierCommand.NotifyCanExecuteChanged();
                    DeleteSupplierCommand.NotifyCanExecuteChanged();
                    OpenPaymentDrawerCommand.NotifyCanExecuteChanged();
                    CopyIbanCommand.NotifyCanExecuteChanged();
                    CopyTaxNumberCommand.NotifyCanExecuteChanged();
                    SubmitSupplierPaymentCommand.NotifyCanExecuteChanged();
                    ReverseLedgerEntryCommand.NotifyCanExecuteChanged();
                    LoadLinkedProductsAsync(value).SafeFireAndForget("SuppliersViewModel.LoadLinkedProductsAsync");
                    LoadLedgerAsync(value).SafeFireAndForget("SuppliersViewModel.LoadLedgerAsync");
                    LoadSupplier360DataAsync(value).SafeFireAndForget("SuppliersViewModel.LoadSupplier360DataAsync");
                    LoadProfile360Async(value).SafeFireAndForget("SuppliersViewModel.LoadProfile360Async");
                    SyncSelectedSupplierLogoAndCategories(value);
                    ExportStatementPdfCommand.NotifyCanExecuteChanged();
                    PrepareWhatsAppReconciliationCommand.NotifyCanExecuteChanged();
                    SaveContactCommand.NotifyCanExecuteChanged();
                    UploadDocumentFromFileCommand.NotifyCanExecuteChanged();
                    UpsertCatalogProductCommand.NotifyCanExecuteChanged();
                    CreateCriticalStockPoCommand.NotifyCanExecuteChanged();
                    OpenCreateRmaDrawerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        // ======================== T2: ÇOKLU YETKİLİ, KATALOG, DMS, PERFORMANS KARNESİ, PDF/WA ========================

        public ObservableCollection<SupplierContactDto> Contacts { get; } = new();
        public ObservableCollection<SupplierCatalogComparisonDto> CatalogItems { get; } = new();
        public ObservableCollection<SupplierDocumentDto> Documents { get; } = new();
        public ObservableCollection<SupplierDocumentDto> FilteredDocuments { get; } = new();
        public ObservableCollection<string> DocumentCategories { get; } = new() { "Tümü", "Contract", "PriceList", "TaxPlate", "PaymentReceipt", "General" };
        public ObservableCollection<string> ContactRoles { get; } = new() { "Satış", "Muhasebe", "Teknik", "Yönetim" };

        private string _selectedDocumentCategory = "Tümü";
        public string SelectedDocumentCategory
        {
            get => _selectedDocumentCategory;
            set
            {
                if (SetProperty(ref _selectedDocumentCategory, value))
                    ApplyDocumentCategoryFilter();
            }
        }

        private SupplierPerformanceScorecardDto _scorecard = new(0, null, null, null, null, null);
        public SupplierPerformanceScorecardDto Scorecard
        {
            get => _scorecard;
            private set => SetProperty(ref _scorecard, value);
        }

        private string _newContactFullName = string.Empty;
        public string NewContactFullName { get => _newContactFullName; set { if (SetProperty(ref _newContactFullName, value)) SaveContactCommand.NotifyCanExecuteChanged(); } }
        private string _newContactRoleTitle = "Satış";
        public string NewContactRoleTitle { get => _newContactRoleTitle; set => SetProperty(ref _newContactRoleTitle, value); }
        private string _newContactPhone = string.Empty;
        public string NewContactPhone { get => _newContactPhone; set => SetProperty(ref _newContactPhone, value); }
        private string _newContactEmail = string.Empty;
        public string NewContactEmail { get => _newContactEmail; set => SetProperty(ref _newContactEmail, value); }
        private bool _newContactIsPrimary;
        public bool NewContactIsPrimary { get => _newContactIsPrimary; set => SetProperty(ref _newContactIsPrimary, value); }

        private int _newCatalogProductId;
        public int NewCatalogProductId { get => _newCatalogProductId; set { if (SetProperty(ref _newCatalogProductId, value)) UpsertCatalogProductCommand.NotifyCanExecuteChanged(); } }
        private string _newCatalogSupplierSku = string.Empty;
        public string NewCatalogSupplierSku { get => _newCatalogSupplierSku; set => SetProperty(ref _newCatalogSupplierSku, value); }
        private decimal _newCatalogUnitCost;
        public decimal NewCatalogUnitCost { get => _newCatalogUnitCost; set => SetProperty(ref _newCatalogUnitCost, Math.Max(0m, value)); }
        private int _newCatalogLeadTimeDays = 3;
        public int NewCatalogLeadTimeDays { get => _newCatalogLeadTimeDays; set => SetProperty(ref _newCatalogLeadTimeDays, Math.Max(0, value)); }
        private int _newCatalogMinOrderQty = 1;
        public int NewCatalogMinOrderQty { get => _newCatalogMinOrderQty; set => SetProperty(ref _newCatalogMinOrderQty, Math.Max(1, value)); }
        private bool _newCatalogIsPreferred;
        public bool NewCatalogIsPreferred { get => _newCatalogIsPreferred; set => SetProperty(ref _newCatalogIsPreferred, value); }

        private bool _isWhatsAppPreviewOpen;
        public bool IsWhatsAppPreviewOpen { get => _isWhatsAppPreviewOpen; set => SetProperty(ref _isWhatsAppPreviewOpen, value); }
        private string _whatsAppReconciliationText = string.Empty;
        public string WhatsAppReconciliationText { get => _whatsAppReconciliationText; set => SetProperty(ref _whatsAppReconciliationText, value); }

        private async Task LoadSupplier360DataAsync(Supplier? supplier)
        {
            Contacts.Clear();
            CatalogItems.Clear();
            Documents.Clear();
            FilteredDocuments.Clear();
            Scorecard = new SupplierPerformanceScorecardDto(0, null, null, null, null, null);
            if (supplier is null || supplier.Id <= 0 || _supplier360Service is null) return;

            try
            {
                var contactsRes = await _supplier360Service.GetContactsAsync(supplier.Id);
                if (contactsRes.IsSuccess && contactsRes.Value != null)
                    foreach (var c in contactsRes.Value) Contacts.Add(c);

                var catalogRes = await _supplier360Service.GetSupplierCatalogWithComparisonAsync(supplier.Id, CanViewCost, 150);
                if (catalogRes.IsSuccess && catalogRes.Value != null)
                    foreach (var item in catalogRes.Value) CatalogItems.Add(item);

                var docsRes = await _supplier360Service.GetDocumentsAsync(supplier.Id);
                if (docsRes.IsSuccess && docsRes.Value != null)
                {
                    foreach (var d in docsRes.Value) Documents.Add(d);
                    ApplyDocumentCategoryFilter();
                }

                var scoreRes = await _supplier360Service.GetSupplierPerformanceScorecardAsync(supplier.Id, CanViewCost);
                if (scoreRes.IsSuccess && scoreRes.Value != null)
                    Scorecard = scoreRes.Value;

                await LoadRmasAsync(supplier.Id);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Tedarikçi 360 verileri yüklenemedi. SupplierId={SupplierId}", supplier.Id);
            }
        }

        // ======================== T3: RMA / GARANTİ İADE & TEK TIK KRİTİK STOK PO ========================

        public ObservableCollection<SupplierRmaDto> Rmas { get; } = new();
        public ObservableCollection<Warehouse> WarehousesForRma { get; } = new();
        public ObservableCollection<string> RmaResolutionOptions { get; } = new() { "Değişim", "Alacak Dekontu", "Red" };

        private bool _showOnlyOpenRmas;
        public bool ShowOnlyOpenRmas
        {
            get => _showOnlyOpenRmas;
            set
            {
                if (SetProperty(ref _showOnlyOpenRmas, value) && SelectedSupplier != null)
                    LoadRmasAsync(SelectedSupplier.Id).SafeFireAndForget("SuppliersViewModel.FilterRmas");
            }
        }

        public int OpenRmasCount => Rmas.Count(r => r.IsOpen);
        public string RmaHeaderDisplay => $"RMA / Garanti İadeleri (Açık: {OpenRmasCount})";

        private bool _isCreateRmaDrawerOpen;
        public bool IsCreateRmaDrawerOpen { get => _isCreateRmaDrawerOpen; set => SetProperty(ref _isCreateRmaDrawerOpen, value); }
        private Product? _selectedRmaProduct;
        public Product? SelectedRmaProduct { get => _selectedRmaProduct; set => SetProperty(ref _selectedRmaProduct, value); }
        private int _newRmaQuantity = 1;
        public int NewRmaQuantity { get => _newRmaQuantity; set => SetProperty(ref _newRmaQuantity, Math.Max(1, value)); }
        private string _newRmaSerialNumber = string.Empty;
        public string NewRmaSerialNumber { get => _newRmaSerialNumber; set => SetProperty(ref _newRmaSerialNumber, value); }
        private string _newRmaReason = string.Empty;
        public string NewRmaReason { get => _newRmaReason; set => SetProperty(ref _newRmaReason, value); }
        private bool _newRmaDeductFromWarehouse;
        public bool NewRmaDeductFromWarehouse { get => _newRmaDeductFromWarehouse; set => SetProperty(ref _newRmaDeductFromWarehouse, value); }
        private Warehouse? _selectedRmaWarehouse;
        public Warehouse? SelectedRmaWarehouse { get => _selectedRmaWarehouse; set => SetProperty(ref _selectedRmaWarehouse, value); }

        private bool _isResolveRmaDrawerOpen;
        public bool IsResolveRmaDrawerOpen { get => _isResolveRmaDrawerOpen; set => SetProperty(ref _isResolveRmaDrawerOpen, value); }
        private SupplierRmaDto? _resolvingRma;
        public SupplierRmaDto? ResolvingRma { get => _resolvingRma; set => SetProperty(ref _resolvingRma, value); }
        private string _resolveRmaOption = "Alacak Dekontu";
        public string ResolveRmaOption
        {
            get => _resolveRmaOption;
            set
            {
                if (SetProperty(ref _resolveRmaOption, value))
                {
                    OnPropertyChanged(nameof(IsResolveCreditNote));
                    OnPropertyChanged(nameof(IsResolveReplaced));
                }
            }
        }
        public bool IsResolveCreditNote => ResolveRmaOption == "Alacak Dekontu";
        public bool IsResolveReplaced => ResolveRmaOption == "Değişim";
        private decimal _resolveRmaCreditAmount;
        public decimal ResolveRmaCreditAmount { get => _resolveRmaCreditAmount; set => SetProperty(ref _resolveRmaCreditAmount, Math.Max(0m, value)); }
        private string _resolveRmaReplacementSerial = string.Empty;
        public string ResolveRmaReplacementSerial { get => _resolveRmaReplacementSerial; set => SetProperty(ref _resolveRmaReplacementSerial, value); }
        private string _resolveRmaNote = string.Empty;
        public string ResolveRmaNote { get => _resolveRmaNote; set => SetProperty(ref _resolveRmaNote, value); }
        private Warehouse? _resolveRmaTargetWarehouse;
        public Warehouse? ResolveRmaTargetWarehouse { get => _resolveRmaTargetWarehouse; set => SetProperty(ref _resolveRmaTargetWarehouse, value); }

        private string _lastCreatedPoBanner = string.Empty;
        public string LastCreatedPoBanner
        {
            get => _lastCreatedPoBanner;
            set { if (SetProperty(ref _lastCreatedPoBanner, value)) OnPropertyChanged(nameof(HasLastCreatedPoBanner)); }
        }
        public bool HasLastCreatedPoBanner => !string.IsNullOrWhiteSpace(LastCreatedPoBanner);

        private async Task LoadRmasAsync(int supplierId)
        {
            Rmas.Clear();
            if (_supplier360Service != null && supplierId > 0)
            {
                var res = await _supplier360Service.GetSupplierRmasAsync(supplierId, !ShowOnlyOpenRmas, CanViewCost);
                if (res.IsSuccess && res.Value != null)
                    foreach (var r in res.Value) Rmas.Add(r);
            }
            OnPropertyChanged(nameof(OpenRmasCount));
            OnPropertyChanged(nameof(RmaHeaderDisplay));
        }

        private async Task EnsureRmaWarehousesLoadedAsync()
        {
            if (WarehousesForRma.Count > 0 || _dbContextFactory is null) return;
            await using var ctx = await _dbContextFactory.CreateDbContextAsync();
            var list = await ctx.Warehouses.AsNoTracking()
                .Where(w => w.IsActive && !w.IsQuarantine)
                .OrderBy(w => w.Name)
                .Take(50)
                .ToListAsync();
            foreach (var w in list) WarehousesForRma.Add(w);
            SelectedRmaWarehouse = WarehousesForRma.FirstOrDefault();
            ResolveRmaTargetWarehouse = WarehousesForRma.FirstOrDefault();
        }

        private bool CanOpenCreateRma() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && _supplier360Service != null;

        [RelayCommand(CanExecute = nameof(CanOpenCreateRma))]
        private async Task OpenCreateRmaDrawer()
        {
            await EnsureRmaWarehousesLoadedAsync();
            SelectedRmaProduct = LinkedProducts.FirstOrDefault();
            NewRmaQuantity = 1;
            NewRmaSerialNumber = string.Empty;
            NewRmaReason = string.Empty;
            NewRmaDeductFromWarehouse = false;
            IsCreateRmaDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseCreateRmaDrawer() => IsCreateRmaDrawerOpen = false;

        [RelayCommand]
        private async Task SubmitCreateRma()
        {
            if (SelectedSupplier is null || _supplier360Service is null || SelectedRmaProduct is null)
            {
                _toastService?.ShowWarning("RMA için tedarikçi ve ürün seçilmelidir.");
                return;
            }
            IsBusy = true;
            try
            {
                var res = await _supplier360Service.CreateSupplierRmaAsync(new CreateSupplierRmaRequest(
                    SelectedSupplier.Id,
                    SelectedRmaProduct.Id,
                    NewRmaQuantity,
                    NewRmaSerialNumber,
                    null,
                    null,
                    NewRmaDeductFromWarehouse,
                    NewRmaDeductFromWarehouse ? SelectedRmaWarehouse?.Id : null,
                    NewRmaReason,
                    App.CurrentUser?.AdSoyad ?? "Sistem"));

                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }

                IsCreateRmaDrawerOpen = false;
                await LoadRmasAsync(SelectedSupplier.Id);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("SupplierRma", res.Value?.Id));
                _toastService?.ShowSuccess("RMA Açıldı", $"{res.Value?.RmaNumber} kaydı oluşturuldu.");
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private async Task MarkRmaInspecting(SupplierRmaDto? rma)
        {
            if (rma is null || _supplier360Service is null || SelectedSupplier is null || rma.Status != SupplierRmaStatus.Sent) return;
            IsBusy = true;
            try
            {
                var res = await _supplier360Service.TransitionSupplierRmaStatusAsync(rma.Id, new SupplierRmaResolveRequest(
                    SupplierRmaStatus.Inspecting, 0m, null, null, "Tedarikçi incelemesine alındı.", App.CurrentUser?.AdSoyad ?? "Sistem"));
                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }

                await LoadRmasAsync(SelectedSupplier.Id);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("SupplierRma", rma.Id));
                _toastService?.ShowSuccess("RMA durumu 'İncelemede' olarak güncellendi.");
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private async Task OpenResolveRmaDrawer(SupplierRmaDto? rma)
        {
            if (rma is null || !rma.IsOpen) return;
            await EnsureRmaWarehousesLoadedAsync();
            ResolvingRma = rma;
            ResolveRmaOption = "Alacak Dekontu";
            ResolveRmaCreditAmount = Math.Round((rma.UnitCost ?? 0m) * rma.Quantity, 2);
            ResolveRmaReplacementSerial = rma.SerialNumber ?? string.Empty;
            ResolveRmaNote = string.Empty;
            IsResolveRmaDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseResolveRmaDrawer() => IsResolveRmaDrawerOpen = false;

        [RelayCommand]
        private async Task SubmitResolveRma()
        {
            if (ResolvingRma is null || _supplier360Service is null || SelectedSupplier is null) return;
            var status = ResolveRmaOption switch
            {
                "Değişim" => SupplierRmaStatus.Replaced,
                "Red" => SupplierRmaStatus.Rejected,
                _ => SupplierRmaStatus.CreditNote
            };

            IsBusy = true;
            try
            {
                var res = await _supplier360Service.TransitionSupplierRmaStatusAsync(ResolvingRma.Id, new SupplierRmaResolveRequest(
                    status,
                    ResolveRmaCreditAmount,
                    status == SupplierRmaStatus.Replaced ? ResolveRmaTargetWarehouse?.Id : null,
                    ResolveRmaReplacementSerial,
                    ResolveRmaNote,
                    App.CurrentUser?.AdSoyad ?? "Sistem"));

                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }

                IsResolveRmaDrawerOpen = false;
                await RefreshSelectedSupplierBalanceAsync(SelectedSupplier.Id);
                await LoadLedgerAsync(SelectedSupplier);
                await LoadRmasAsync(SelectedSupplier.Id);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("SupplierRma", ResolvingRma.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance"));
                _toastService?.ShowSuccess("RMA Sonuçlandırıldı", $"{ResolvingRma.RmaNumber} -> {res.Value?.StatusDisplay}");
            }
            finally { IsBusy = false; }
        }

        private bool CanCreateCriticalStockPo() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && _supplier360Service != null;

        [RelayCommand(CanExecute = nameof(CanCreateCriticalStockPo))]
        private async Task CreateCriticalStockPo()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            IsBusy = true;
            try
            {
                var res = await _supplier360Service.CreateCriticalStockDraftPoForSupplierAsync(
                    SelectedSupplier.Id,
                    App.CurrentUser?.AdSoyad ?? "Sistem");
                if (res.IsFailure || res.Value is null) { _toastService?.ShowError(res.Error); return; }

                if (res.Value.LineCount == 0)
                {
                    _toastService?.ShowInfo("Kritik Stok Yok", res.Value.Message);
                    return;
                }

                LastCreatedPoBanner = res.Value.Message;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Purchasing", res.Value.PurchaseOrderId));
                _toastService?.ShowSuccess("Taslak PO Oluşturuldu", res.Value.Message);
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private void OpenPurchasingFromPoBanner()
        {
            LastCreatedPoBanner = string.Empty;
            _tabLauncher?.OpenPurchasingTab();
        }

        [RelayCommand]
        private void DismissPoBanner() => LastCreatedPoBanner = string.Empty;

        private void ApplyDocumentCategoryFilter()
        {
            FilteredDocuments.Clear();
            var filtered = SelectedDocumentCategory == "Tümü"
                ? Documents
                : Documents.Where(d => string.Equals(d.Category, SelectedDocumentCategory, StringComparison.OrdinalIgnoreCase));
            foreach (var doc in filtered) FilteredDocuments.Add(doc);
        }

        private bool CanSaveContact() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && !string.IsNullOrWhiteSpace(NewContactFullName) && _supplier360Service != null;

        [RelayCommand(CanExecute = nameof(CanSaveContact))]
        private async Task SaveContact()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            IsBusy = true;
            try
            {
                var res = await _supplier360Service.SaveContactAsync(new SupplierContactRequest(
                    0, SelectedSupplier.Id, NewContactFullName, NewContactRoleTitle, NewContactPhone, NewContactEmail, NewContactIsPrimary, null));
                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }

                NewContactFullName = string.Empty;
                NewContactPhone = string.Empty;
                NewContactEmail = string.Empty;
                NewContactIsPrimary = false;
                await LoadSupplier360DataAsync(SelectedSupplier);
                _toastService?.ShowSuccess("Yetkili kişi eklendi.");
            }
            finally { IsBusy = false; }
        }

        [RelayCommand]
        private async Task DeleteContact(SupplierContactDto? contact)
        {
            if (contact is null || _supplier360Service is null || SelectedSupplier is null) return;
            var res = await _supplier360Service.SoftDeleteContactAsync(contact.Id);
            if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }
            await LoadSupplier360DataAsync(SelectedSupplier);
            _toastService?.ShowSuccess("Yetkili kişi kaldırıldı.");
        }

        [RelayCommand]
        private void CopyContactPhone(SupplierContactDto? contact)
        {
            if (string.IsNullOrWhiteSpace(contact?.Phone)) return;
            Clipboard.SetText(contact.Phone);
            _toastService?.ShowSuccess("Telefon panoya kopyalandı.");
        }

        private bool CanUploadDocument() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && _supplier360Service != null;

        [RelayCommand(CanExecute = nameof(CanUploadDocument))]
        private async Task UploadDocumentFromFile()
        {
            if (SelectedSupplier is null || _supplier360Service is null || _dialogService is null) return;
            var path = await _dialogService.ShowOpenFileDialogAsync("Tedarikçi Belgesi Seç", "Belgeler (*.pdf;*.png;*.jpg;*.jpeg;*.xlsx;*.docx)|*.pdf;*.png;*.jpg;*.jpeg;*.xlsx;*.docx|Tüm Dosyalar (*.*)|*.*");
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            var bytes = await File.ReadAllBytesAsync(path);
            var cat = SelectedDocumentCategory == "Tümü" ? "General" : SelectedDocumentCategory;
            await PasteDocumentBytesAsync(Path.GetFileName(path), bytes, GuessMimeType(path), cat);
        }

        public async Task PasteDocumentBytesAsync(string fileName, byte[] bytes, string mimeType, string? category = null)
        {
            if (SelectedSupplier is null || SelectedSupplier.Id <= 0 || _supplier360Service is null)
            {
                _toastService?.ShowWarning("Belge eklemek için önce kayıtlı bir tedarikçi seçin.");
                return;
            }
            var cat = string.IsNullOrWhiteSpace(category)
                ? (IsPaymentDrawerOpen ? "PaymentReceipt" : (SelectedDocumentCategory == "Tümü" ? "General" : SelectedDocumentCategory))
                : category;
            var res = await _supplier360Service.UploadDocumentBytesAsync(
                SelectedSupplier.Id, null, cat, fileName, bytes, mimeType, App.CurrentUser?.AdSoyad ?? "Sistem");
            if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }
            await LoadSupplier360DataAsync(SelectedSupplier);
            _toastService?.ShowSuccess("Tedarikçi belgesi SHA-256 ile arşivlendi.");
        }

        [RelayCommand]
        private void OpenSupplierDocument(SupplierDocumentDto? doc)
        {
            if (doc is null || string.IsNullOrWhiteSpace(doc.RelativePath)) return;
            var fullPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KamatekCrm", doc.RelativePath);
            if (!File.Exists(fullPath)) { _toastService?.ShowWarning("Belge dosyası diskte bulunamadı."); return; }
            Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        }

        [RelayCommand]
        private async Task DeleteSupplierDocument(SupplierDocumentDto? doc)
        {
            if (doc is null || _supplier360Service is null || SelectedSupplier is null) return;
            if (_dialogService != null && !await _dialogService.ShowConfirmationAsync($"'{doc.FileName}' belgesi silinsin mi?", "Belge Sil")) return;
            var res = await _supplier360Service.SoftDeleteDocumentAsync(doc.Id, App.CurrentUser?.AdSoyad ?? "Sistem");
            if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }
            await LoadSupplier360DataAsync(SelectedSupplier);
            _toastService?.ShowSuccess("Belge kaldırıldı.");
        }

        private bool CanUpsertCatalogProduct() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && NewCatalogProductId > 0 && _supplier360Service != null;

        [RelayCommand(CanExecute = nameof(CanUpsertCatalogProduct))]
        private async Task UpsertCatalogProduct()
        {
            if (SelectedSupplier is null || _supplier360Service is null) return;
            IsBusy = true;
            try
            {
                var res = await _supplier360Service.UpsertSupplierProductAsync(new SupplierProductUpsertRequest(
                    SelectedSupplier.Id, NewCatalogProductId, NewCatalogSupplierSku, NewCatalogUnitCost, "TRY",
                    NewCatalogLeadTimeDays, NewCatalogMinOrderQty, NewCatalogIsPreferred));
                if (res.IsFailure) { _toastService?.ShowError(res.Error); return; }
                NewCatalogProductId = 0;
                NewCatalogSupplierSku = string.Empty;
                NewCatalogUnitCost = 0m;
                await LoadSupplier360DataAsync(SelectedSupplier);
                _toastService?.ShowSuccess("Tedarikçi ürün-fiyat kataloğu güncellendi.");
            }
            finally { IsBusy = false; }
        }

        private bool CanExportStatement() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && CanViewCost;

        [RelayCommand(CanExecute = nameof(CanExportStatement))]
        private async Task ExportStatementPdf()
        {
            if (SelectedSupplier is null || _pdfService is null || _dialogService is null) return;
            var defaultName = $"Tedarikci-Ekstre-{SelectedSupplier.Id}-{DateTime.UtcNow:yyyyMMdd}.pdf";
            var path = await _dialogService.ShowSaveFileDialogAsync("Tedarikçi Cari Ekstresi Kaydet", "PDF Dosyası (*.pdf)|*.pdf", defaultName);
            if (string.IsNullOrWhiteSpace(path)) return;

            IsBusy = true;
            try
            {
                _pdfService.GenerateSupplierStatement(SelectedSupplier, LedgerEntries.ToList(), AgingSummary, path);
                _toastService?.ShowSuccess("Tedarikçi cari ekstresi PDF olarak oluşturuldu.");
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { _toastService?.ShowError($"PDF oluşturulamadı: {ex.Message}"); }
            finally { IsBusy = false; }
        }

        [RelayCommand(CanExecute = nameof(CanExportStatement))]
        private void PrepareWhatsAppReconciliation()
        {
            if (SelectedSupplier is null) return;
            var name = string.IsNullOrWhiteSpace(SelectedSupplier.CompanyName) ? SelectedSupplier.Name : SelectedSupplier.CompanyName;
            WhatsAppReconciliationText =
                $"Merhaba {name},\n" +
                $"{DateTime.UtcNow.ToLocalTime():dd.MM.yyyy} itibarıyla cari hesap mutabakat özetimiz:\n" +
                $"- Güncel Bakiye: {SelectedSupplier.Balance:N2} TL\n" +
                $"- Vadesi Gelmemiş: {AgingSummary.CurrentNotDue:N2} TL\n" +
                $"- Gecikmiş Toplam: {AgingSummary.OverdueTotal:N2} TL\n" +
                $"Mutabakat teyidinizi rica ederiz.";
            IsWhatsAppPreviewOpen = true;
        }

        [RelayCommand]
        private void CopyWhatsAppReconciliation()
        {
            if (string.IsNullOrWhiteSpace(WhatsAppReconciliationText)) return;
            Clipboard.SetText(WhatsAppReconciliationText);
            _toastService?.ShowSuccess("Mutabakat metni panoya kopyalandı.");
        }

        [RelayCommand]
        private void OpenWhatsAppReconciliation()
        {
            if (string.IsNullOrWhiteSpace(WhatsAppReconciliationText)) return;
            var digits = new string((SelectedSupplier?.Phone ?? string.Empty).Where(char.IsDigit).ToArray());
            var url = string.IsNullOrWhiteSpace(digits)
                ? $"https://wa.me/?text={Uri.EscapeDataString(WhatsAppReconciliationText)}"
                : $"https://wa.me/{digits}?text={Uri.EscapeDataString(WhatsAppReconciliationText)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }

        [RelayCommand]
        private void CloseWhatsAppPreview() => IsWhatsAppPreviewOpen = false;

        private static string GuessMimeType(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            _ => "application/octet-stream"
        };

        private async Task LoadLedgerAsync(Supplier? supplier)
        {
            LedgerEntries.Clear();
            AgingSummary = new SupplierAgingSummaryDto(0m, 0m, 0m, 0m, 0m, 0m);
            OnPropertyChanged(nameof(LedgerCountDisplay));
            if (supplier is null || supplier.Id <= 0 || _purchasingCommands is null) return;

            try
            {
                var res = await _purchasingCommands.GetSupplierLedgerAsync(supplier.Id, 100);
                if (res.IsSuccess && res.Value != null)
                {
                    foreach (var entry in res.Value) LedgerEntries.Add(entry);
                    OnPropertyChanged(nameof(LedgerCountDisplay));
                }

                var agingRes = await _purchasingCommands.GetSupplierAgingSummaryAsync(supplier.Id);
                if (agingRes.IsSuccess && agingRes.Value != null)
                {
                    AgingSummary = agingRes.Value;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Tedarikçi cari hareketleri yüklenemedi. SupplierId={SupplierId}", supplier.Id);
            }
        }

        private bool CanCopyIban() => !string.IsNullOrWhiteSpace(SelectedSupplier?.Iban);

        [RelayCommand(CanExecute = nameof(CanCopyIban))]
        private void CopyIban()
        {
            if (string.IsNullOrWhiteSpace(SelectedSupplier?.Iban)) return;
            Clipboard.SetText(SelectedSupplier.Iban);
            _toastService?.ShowSuccess("IBAN panoya kopyalandı.");
        }

        private bool CanCopyTaxNumber() => !string.IsNullOrWhiteSpace(SelectedSupplier?.TaxNumber);

        [RelayCommand(CanExecute = nameof(CanCopyTaxNumber))]
        private void CopyTaxNumber()
        {
            if (string.IsNullOrWhiteSpace(SelectedSupplier?.TaxNumber)) return;
            Clipboard.SetText(SelectedSupplier.TaxNumber);
            _toastService?.ShowSuccess("VKN / Vergi Numarası panoya kopyalandı.");
        }

        private bool CanReverseLedgerEntry(SupplierLedgerEntryDto? entry) =>
            !IsBusy && entry != null && !entry.IsReversed && !entry.ReversedTransactionId.HasValue && _purchasingCommands != null;

        [RelayCommand(CanExecute = nameof(CanReverseLedgerEntry))]
        private async Task ReverseLedgerEntry(SupplierLedgerEntryDto? entry)
        {
            if (entry is null || _purchasingCommands is null) return;

            var reason = _dialogService != null
                ? await _dialogService.ShowInputAsync($"#{entry.Id} ({entry.Amount:N2} ₺) hareketi için storno gerekçesi girin (en az 5 karakter):", "Cari Hareket Storno")
                : null;
            if (string.IsNullOrWhiteSpace(reason)) return;

            IsBusy = true;
            try
            {
                var res = await _purchasingCommands.ReverseSupplierTransactionAsync(
                    entry.Id,
                    reason,
                    App.CurrentUser?.AdSoyad ?? "Sistem");

                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error);
                    return;
                }

                _toastService?.ShowSuccess("Cari hareket storno edildi (append-only ters kayıt).");
                if (SelectedSupplier != null)
                {
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier.Id));
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance"));
                    await RefreshSelectedSupplierBalanceAsync(SelectedSupplier.Id);
                    await LoadLedgerAsync(SelectedSupplier);
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task RefreshSelectedSupplierBalanceAsync(int supplierId)
        {
            if (_dbContextFactory is null || SelectedSupplier is null || SelectedSupplier.Id != supplierId) return;
            await using var ctx = await _dbContextFactory.CreateDbContextAsync();
            var freshBalance = await ctx.Suppliers.AsNoTracking()
                .Where(s => s.Id == supplierId)
                .Select(s => (decimal?)s.Balance)
                .FirstOrDefaultAsync();
            if (freshBalance.HasValue)
            {
                SelectedSupplier.Balance = freshBalance.Value;
                OnPropertyChanged(nameof(SelectedSupplier));
            }
        }

        private bool CanOpenPaymentDrawer() => SelectedSupplier != null && SelectedSupplier.Id > 0;

        [RelayCommand(CanExecute = nameof(CanOpenPaymentDrawer))]
        private void OpenPaymentDrawer()
        {
            PaymentAmount = SelectedSupplier!.Balance > 0 ? SelectedSupplier.Balance : 0m;
            PaymentReferenceNo = string.Empty;
            PaymentDescription = $"Tedarikçi Ödemesi ({SelectedSupplier.CompanyName})";
            IsPaymentDrawerOpen = true;
        }

        [RelayCommand]
        private void ClosePaymentDrawer()
        {
            IsPaymentDrawerOpen = false;
        }

        private bool CanSubmitSupplierPayment() =>
            !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && PaymentAmount > 0m && _purchasingCommands != null;

        [RelayCommand(CanExecute = nameof(CanSubmitSupplierPayment))]
        private async Task SubmitSupplierPayment()
        {
            if (SelectedSupplier is null || _purchasingCommands is null) return;

            var method = SelectedPaymentMethod switch
            {
                "Nakit" => PaymentMethod.Cash,
                "Kredi Kartı" => PaymentMethod.CreditCard,
                "Çek" => PaymentMethod.Check,
                "Senet" => PaymentMethod.PromissoryNote,
                _ => PaymentMethod.BankTransfer
            };

            DateTime? dueUtc = PaymentDueDate.HasValue
                ? DateTime.SpecifyKind(PaymentDueDate.Value.Date, DateTimeKind.Local).ToUniversalTime()
                : null;

            IsBusy = true;
            try
            {
                var res = await _purchasingCommands.RecordSupplierPaymentAsync(new RecordSupplierPaymentCommand(
                    SelectedSupplier.Id,
                    PaymentAmount,
                    method,
                    PaymentReferenceNo,
                    PaymentDescription,
                    null,
                    App.CurrentUser?.AdSoyad ?? "Sistem",
                    dueUtc));

                if (res.IsFailure)
                {
                    _toastService?.ShowError(res.Error);
                    return;
                }

                SelectedSupplier.Balance = Math.Round(SelectedSupplier.Balance - PaymentAmount, 2);
                OnPropertyChanged(nameof(SelectedSupplier));
                IsPaymentDrawerOpen = false;
                _toastService?.ShowSuccess("Tedarikçi ödemesi kasa ve cari deftere işlendi.");
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier.Id));
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Finance"));
                await LoadLedgerAsync(SelectedSupplier);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private async Task LoadLinkedProductsAsync(Supplier? supplier)
        {
            LinkedProducts.Clear();
            OnPropertyChanged(nameof(LinkedProductsCountDisplay));
            if (supplier is null || supplier.Id <= 0) return;

            try
            {
                var company = (supplier.CompanyName ?? string.Empty).Trim();
                var name = (supplier.Name ?? string.Empty).Trim();

                if (_dbContextFactory != null)
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                    var products = await ctx.Products.AsNoTracking()
                        .Where(p => !p.IsDeleted &&
                                    (p.SupplierId == supplier.Id ||
                                     (!string.IsNullOrEmpty(company) && p.SupplierName == company) ||
                                     (!string.IsNullOrEmpty(name) && p.SupplierName == name)))
                        .OrderBy(p => p.ProductName)
                        .Take(100)
                        .ToListAsync();

                    foreach (var p in products) LinkedProducts.Add(p);
                }
                else
                {
                    var products = await _unitOfWork.Repository<Product>().FindAsync(p =>
                        !p.IsDeleted &&
                        (p.SupplierId == supplier.Id ||
                         (!string.IsNullOrEmpty(company) && p.SupplierName == company) ||
                         (!string.IsNullOrEmpty(name) && p.SupplierName == name)));

                    foreach (var p in products.OrderBy(x => x.ProductName).Take(100))
                        LinkedProducts.Add(p);
                }
                OnPropertyChanged(nameof(LinkedProductsCountDisplay));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Tedarikçiye bağlı ürünler yüklenemedi. SupplierId={SupplierId}", supplier.Id);
            }
        }

        private string _searchText = string.Empty;
        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    DebouncedRefreshAsync().SafeFireAndForget("SuppliersViewModel.DebouncedRefreshAsync");
                }
            }
        }

        #endregion

        private bool CanSaveSupplier() => !IsBusy && SelectedSupplier != null;
        private bool CanDeleteSupplier() => !IsBusy && SelectedSupplier != null && SelectedSupplier.Id > 0 && CanDeleteSupplierPermission;

        [RelayCommand]
        private void Clear()
        {
            SearchText = string.Empty;
        }

        [RelayCommand]
        private void ClearSearch()
        {
            SearchText = string.Empty;
        }

        #region Methods

        private async Task DebouncedRefreshAsync()
        {
            _searchCts?.Cancel();
            _searchCts?.Dispose();
            var cts = _searchCts = new CancellationTokenSource();
            try
            {
                await Task.Delay(200, cts.Token);
                await LoadSuppliersAsync(cts.Token);
            }
            catch (OperationCanceledException catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "SuppliersViewModel.cs"); }
        }

        [RelayCommand]
        private async Task Refresh()
        {
            _searchCts?.Cancel();
            await LoadSuppliersAsync(CancellationToken.None);
        }

        private async Task LoadSuppliersAsync(CancellationToken cancellationToken)
        {
            IsBusy = true;
            try
            {
                var search = SearchText?.Trim();
                if (_dbContextFactory != null)
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                    var query = ctx.Suppliers.AsNoTracking()
                        .Where(s => !s.IsDeleted && s.IsActive);

                    if (!string.IsNullOrWhiteSpace(search))
                    {
                        var term = search.ToLower();
                        query = query.Where(s =>
                            (s.CompanyName != null && s.CompanyName.ToLower().Contains(term)) ||
                            (s.Name != null && s.Name.ToLower().Contains(term)) ||
                            (s.ContactPerson != null && s.ContactPerson.ToLower().Contains(term)) ||
                            (s.TaxNumber != null && s.TaxNumber.ToLower().Contains(term)) ||
                            (s.Phone != null && s.Phone.ToLower().Contains(term)));
                    }

                    var total = await query.CountAsync(cancellationToken);
                    var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)DefaultPageSize));
                    var safePage = Math.Max(1, Math.Min(_currentPage, totalPages));

                    var pageItems = await query
                        .OrderBy(s => s.CompanyName)
                        .ThenBy(s => s.Id)
                        .Skip((safePage - 1) * DefaultPageSize)
                        .Take(DefaultPageSize)
                        .ToListAsync(cancellationToken);

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _currentPage = safePage;
                        _totalFilteredCount = total;
                        Suppliers = new ObservableCollection<Supplier>(pageItems);
                        OnPropertyChanged(nameof(CurrentPage));
                        NotifyPagingProperties();
                        LoadGroupedSuppliersAsync(cancellationToken).SafeFireAndForget("SuppliersViewModel.LoadGroupedSuppliersAsync");
                    }
                }
                else
                {
                    var repo = _unitOfWork.Repository<Supplier>();
                    var list = string.IsNullOrWhiteSpace(search)
                        ? await repo.FindAsync(x => !x.IsDeleted && x.IsActive, cancellationToken)
                        : await repo.FindAsync(
                            x => !x.IsDeleted && x.IsActive &&
                                 (x.CompanyName.ToLower().Contains(search.ToLower()) ||
                                  (x.ContactPerson != null && x.ContactPerson.ToLower().Contains(search.ToLower()))),
                            cancellationToken);

                    if (!cancellationToken.IsCancellationRequested)
                    {
                        var ordered = list.OrderBy(x => x.CompanyName).Take(DefaultPageSize).ToList();
                        _totalFilteredCount = ordered.Count;
                        Suppliers = new ObservableCollection<Supplier>(ordered);
                        NotifyPagingProperties();
                    }
                }
            }
            catch (OperationCanceledException catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "SuppliersViewModel.cs"); }
            catch (Exception ex)
            {
                _toastService?.ShowError("Hata", $"Veri yüklenirken hata oluştu: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void AddSupplier()
        {
            SelectedSupplier = new Supplier
            {
                CompanyName = "Yeni Tedarikçi",
                IsActive = true
            };
        }

        [RelayCommand(CanExecute = nameof(CanSaveSupplier))]
        private async Task SaveSupplier()
        {
            if (SelectedSupplier == null) return;

            if (string.IsNullOrWhiteSpace(SelectedSupplier.CompanyName))
            {
                _toastService?.ShowWarning("Uyarı", "Firma ünvanı boş olamaz.");
                return;
            }

            IsBusy = true;
            try
            {
                var actor = App.CurrentUser?.AdSoyad ?? "Sistem";
                var nowUtc = DateTime.UtcNow;

                if (_dbContextFactory != null)
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                    if (SelectedSupplier.Id == 0)
                    {
                        var created = new Supplier
                        {
                            Name = string.IsNullOrWhiteSpace(SelectedSupplier.Name) ? SelectedSupplier.CompanyName.Trim() : SelectedSupplier.Name.Trim(),
                            CompanyName = SelectedSupplier.CompanyName.Trim(),
                            ContactPerson = SelectedSupplier.ContactPerson?.Trim() ?? string.Empty,
                            Phone = SelectedSupplier.Phone?.Trim() ?? string.Empty,
                            Email = SelectedSupplier.Email?.Trim() ?? string.Empty,
                            Address = SelectedSupplier.Address?.Trim() ?? string.Empty,
                            TaxNumber = SelectedSupplier.TaxNumber?.Trim() ?? string.Empty,
                            PaymentTermDays = Math.Max(0, SelectedSupplier.PaymentTermDays),
                            CreditLimit = Math.Max(0m, SelectedSupplier.CreditLimit),
                            Iban = string.IsNullOrWhiteSpace(SelectedSupplier.Iban) ? null : SelectedSupplier.Iban.Trim(),
                            Balance = 0m,
                            IsActive = true,
                            CreatedDate = nowUtc,
                            CreatedBy = actor
                        };
                        ctx.Suppliers.Add(created);
                        await ctx.SaveChangesAsync();
                    }
                    else
                    {
                        // YALNIZ profil alanlarını güncelle — Balance ASLA formdan ezilmez!
                        var tracked = await ctx.Suppliers.FindAsync(SelectedSupplier.Id);
                        if (tracked == null)
                        {
                            _toastService?.ShowWarning("Uyarı", "Tedarikçi kaydı bulunamadı.");
                            return;
                        }
                        tracked.CompanyName = SelectedSupplier.CompanyName.Trim();
                        tracked.Name = string.IsNullOrWhiteSpace(SelectedSupplier.Name) ? tracked.CompanyName : SelectedSupplier.Name.Trim();
                        tracked.ContactPerson = SelectedSupplier.ContactPerson?.Trim() ?? string.Empty;
                        tracked.Phone = SelectedSupplier.Phone?.Trim() ?? string.Empty;
                        tracked.Email = SelectedSupplier.Email?.Trim() ?? string.Empty;
                        tracked.Address = SelectedSupplier.Address?.Trim() ?? string.Empty;
                        tracked.TaxNumber = SelectedSupplier.TaxNumber?.Trim() ?? string.Empty;
                        tracked.PaymentTermDays = Math.Max(0, SelectedSupplier.PaymentTermDays);
                        tracked.CreditLimit = Math.Max(0m, SelectedSupplier.CreditLimit);
                        tracked.Iban = string.IsNullOrWhiteSpace(SelectedSupplier.Iban) ? null : SelectedSupplier.Iban.Trim();
                        tracked.IsActive = SelectedSupplier.IsActive;
                        tracked.ModifiedDate = nowUtc;
                        tracked.ModifiedBy = actor;
                        await ctx.SaveChangesAsync();
                    }
                }
                else
                {
                    var repo = _unitOfWork.Repository<Supplier>();
                    if (SelectedSupplier.Id == 0)
                        await repo.AddAsync(SelectedSupplier);
                    else
                        repo.Update(SelectedSupplier);
                    await _unitOfWork.SaveChangesAsync();
                }

                await Refresh();
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier?.Id));
                _toastService?.ShowSuccess("Bilgi", "Tedarikçi kaydı güncellendi.");
            }
            catch (DbUpdateConcurrencyException)
            {
                _toastService?.ShowWarning("Eşzamanlılık Çakışması", "Bu tedarikçi başka bir kullanıcı tarafından değiştirilmiş. Liste yenileniyor.");
                await Refresh();
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Hata", $"Kaydetme hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanDeleteSupplier))]
        private async Task DeleteSupplier()
        {
            if (SelectedSupplier == null) return;

            if (_authorizationService != null)
            {
                var auth = _authorizationService.Authorize(ApplicationPermission.DeleteRecords);
                if (auth.IsFailure)
                {
                    _toastService?.ShowWarning("Yetki Gerekli", auth.Error);
                    return;
                }
            }

            if (SelectedSupplier.Balance != 0m)
            {
                _toastService?.ShowWarning("Silme Engellendi", $"Bakiyesi sıfır olmayan tedarikçi silinemez (Bakiye: {SelectedSupplier.Balance:N2} ₺).");
                return;
            }

            if (_dbContextFactory != null)
            {
                await using var checkCtx = await _dbContextFactory.CreateDbContextAsync();
                var hasOpenOrders = await checkCtx.PurchaseOrders.AsNoTracking()
                    .AnyAsync(po => po.SupplierId == SelectedSupplier.Id &&
                                    (po.Status == PurchaseStatus.Pending ||
                                     po.Status == PurchaseStatus.Ordered ||
                                     po.Status == PurchaseStatus.Shipped ||
                                     po.Status == PurchaseStatus.PartiallyReceived));
                if (hasOpenOrders)
                {
                    _toastService?.ShowWarning("Silme Engellendi", "Açık veya kısmi teslim bekleyen satın alma siparişi bulunan tedarikçi silinemez.");
                    return;
                }
            }

            bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                $"'{SelectedSupplier.CompanyName}' tedarikçisi pasife alınacak (soft-delete). Onaylıyor musunuz?",
                "Silme Onayı");
            if (confirmed)
            {
                IsBusy = true;
                try
                {
                    var nowUtc = DateTime.UtcNow;
                    var actor = App.CurrentUser?.AdSoyad ?? "Sistem";

                    if (_dbContextFactory != null)
                    {
                        await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                        var tracked = await ctx.Suppliers.FindAsync(SelectedSupplier.Id);
                        if (tracked != null)
                        {
                            tracked.IsActive = false;
                            tracked.IsDeleted = true;
                            tracked.DeletedAt = nowUtc;
                            tracked.DeletedBy = actor;
                            tracked.ModifiedDate = nowUtc;
                            tracked.ModifiedBy = actor;
                            await ctx.SaveChangesAsync();
                        }
                    }
                    else
                    {
                        SelectedSupplier.IsActive = false;
                        SelectedSupplier.IsDeleted = true;
                        SelectedSupplier.DeletedAt = nowUtc;
                        await _unitOfWork.SaveChangesAsync();
                    }

                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Supplier", SelectedSupplier.Id));
                    SelectedSupplier = null;
                    await Refresh();
                    _toastService?.ShowSuccess("Bilgi", "Tedarikçi pasife alındı.");
                }
                catch (DbUpdateConcurrencyException)
                {
                    _toastService?.ShowWarning("Eşzamanlılık Çakışması", "Tedarikçi başka bir kullanıcı tarafından değiştirilmiş. Liste yenileniyor.");
                    await Refresh();
                }
                catch (Exception ex)
                {
                    _toastService?.ShowError("Hata", $"Silme hatası: {ex.Message}");
                }
                finally
                {
                    IsBusy = false;
                }
            }
        }

        #endregion
    }
}
