using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public sealed class MaterialKitEditorRow
    {
        public int ProductId { get; set; }
        public string ProductName { get; set; } = string.Empty;
        public int Quantity { get; set; } = 1;
        public decimal UnitPrice { get; set; }
        public int AvailableStock { get; set; }
    }

    /// <summary>
    /// Kullanıcı tanımlı Malzeme Paketi / Reçete Yönetimi ViewModel'i.
    /// Yalnızca stoktaki gerçek ürünlerden paket oluşturur, düzenler ve siler.
    /// </summary>
    public partial class MaterialKitManagerViewModel : ViewModelBase
    {
        private readonly IWorkOrderIntelligenceService _intelligenceService;
        private readonly IServiceJobReadService _serviceJobReadService;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;

        public ObservableCollection<QuickMaterialKitDto> Kits { get; } = new();
        public ObservableCollection<WorkCategoryDto> Categories { get; } = new();
        public ObservableCollection<ServiceJobProductLookupDto> AllProducts { get; } = new();
        public ObservableCollection<ServiceJobProductLookupDto> FilteredProducts { get; } = new();
        public ObservableCollection<MaterialKitEditorRow> KitItems { get; } = new();

        public bool HasNoKits => Kits.Count == 0;

        private QuickMaterialKitDto? _selectedKit;
        public QuickMaterialKitDto? SelectedKit
        {
            get => _selectedKit;
            set
            {
                if (SetProperty(ref _selectedKit, value))
                {
                    LoadKitIntoEditor(value);
                    DeleteKitCommand.NotifyCanExecuteChanged();
                }
            }
        }

        [ObservableProperty]
        private int? _editingKitId;

        private string _kitName = string.Empty;
        public string KitName
        {
            get => _kitName;
            set
            {
                if (SetProperty(ref _kitName, value))
                {
                    SaveKitCommand.NotifyCanExecuteChanged();
                }
            }
        }

        [ObservableProperty]
        private string _kitDescription = string.Empty;

        [ObservableProperty]
        private WorkCategoryDto? _selectedCategory;

        private string _productSearchText = string.Empty;
        public string ProductSearchText
        {
            get => _productSearchText;
            set
            {
                if (SetProperty(ref _productSearchText, value))
                {
                    ApplyProductFilter();
                }
            }
        }

        private ServiceJobProductLookupDto? _selectedProductToAdd;
        public ServiceJobProductLookupDto? SelectedProductToAdd
        {
            get => _selectedProductToAdd;
            set
            {
                if (SetProperty(ref _selectedProductToAdd, value))
                {
                    AddItemCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private int _addQuantity = 1;
        public int AddQuantity
        {
            get => _addQuantity;
            set
            {
                if (SetProperty(ref _addQuantity, Math.Max(1, value)))
                {
                    AddItemCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasChanges { get; private set; }

        public event Action? RequestClose;

        public MaterialKitManagerViewModel(
            IWorkOrderIntelligenceService intelligenceService,
            IServiceJobReadService serviceJobReadService,
            IDialogService dialogService,
            IToastService toastService)
        {
            _intelligenceService = intelligenceService ?? throw new ArgumentNullException(nameof(intelligenceService));
            _serviceJobReadService = serviceJobReadService ?? throw new ArgumentNullException(nameof(serviceJobReadService));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        }

        public async Task InitializeAsync()
        {
            try
            {
                var catRes = await _intelligenceService.GetWorkCategoriesAsync(includeArchived: false);
                Categories.Clear();
                if (catRes.IsSuccess && catRes.Value is not null)
                {
                    foreach (var c in catRes.Value) Categories.Add(c);
                }

                var wsRes = await _serviceJobReadService.GetWorkspaceAsync();
                AllProducts.Clear();
                if (wsRes.IsSuccess && wsRes.Value is not null)
                {
                    foreach (var p in wsRes.Value.Products) AllProducts.Add(p);
                }
                ApplyProductFilter();

                await LoadKitsAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Malzeme paketi yöneticisi başlatılamadı.");
                _toastService.ShowError("Paket yöneticisi yüklenemedi.");
            }
        }

        private async Task LoadKitsAsync()
        {
            var res = await _intelligenceService.GetQuickMaterialKitsAsync();
            Kits.Clear();
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var k in res.Value) Kits.Add(k);
            }
            OnPropertyChanged(nameof(HasNoKits));
        }

        private void ApplyProductFilter()
        {
            FilteredProducts.Clear();
            var q = (ProductSearchText ?? string.Empty).Trim();
            var matches = string.IsNullOrWhiteSpace(q)
                ? AllProducts.Take(100)
                : AllProducts.Where(p => p.ProductName.Contains(q, StringComparison.CurrentCultureIgnoreCase)).Take(100);
            foreach (var p in matches) FilteredProducts.Add(p);
        }

        private void LoadKitIntoEditor(QuickMaterialKitDto? kit)
        {
            KitItems.Clear();
            if (kit is null)
            {
                EditingKitId = null;
                KitName = string.Empty;
                KitDescription = string.Empty;
                SelectedCategory = null;
                SaveKitCommand.NotifyCanExecuteChanged();
                return;
            }

            EditingKitId = int.TryParse(kit.Key, out var parsedId) ? parsedId : null;
            KitName = kit.Name;
            KitDescription = kit.Description;
            SelectedCategory = Categories.FirstOrDefault(c => string.Equals(c.Name, kit.Category, StringComparison.OrdinalIgnoreCase));

            foreach (var item in kit.Items)
            {
                if (!item.ProductId.HasValue) continue;
                KitItems.Add(new MaterialKitEditorRow
                {
                    ProductId = item.ProductId.Value,
                    ProductName = item.ProductName,
                    Quantity = item.Quantity,
                    UnitPrice = item.UnitPrice,
                    AvailableStock = item.AvailableStock
                });
            }
            SaveKitCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand]
        private void NewKit()
        {
            SelectedKit = null;
            LoadKitIntoEditor(null);
        }

        private bool CanAddItem() => SelectedProductToAdd is not null && AddQuantity > 0;

        [RelayCommand(CanExecute = nameof(CanAddItem))]
        private void AddItem()
        {
            if (SelectedProductToAdd is null) return;
            var existing = KitItems.FirstOrDefault(i => i.ProductId == SelectedProductToAdd.Id);
            if (existing is not null)
            {
                existing.Quantity += AddQuantity;
                int idx = KitItems.IndexOf(existing);
                KitItems[idx] = existing;
            }
            else
            {
                KitItems.Add(new MaterialKitEditorRow
                {
                    ProductId = SelectedProductToAdd.Id,
                    ProductName = SelectedProductToAdd.ProductName,
                    Quantity = AddQuantity,
                    UnitPrice = SelectedProductToAdd.SalePrice
                });
            }

            AddQuantity = 1;
            SaveKitCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand]
        private void RemoveItem(MaterialKitEditorRow? row)
        {
            if (row is null) return;
            KitItems.Remove(row);
            SaveKitCommand.NotifyCanExecuteChanged();
        }

        private bool CanSaveKit() => !string.IsNullOrWhiteSpace(KitName) && KitItems.Count > 0;

        [RelayCommand(CanExecute = nameof(CanSaveKit))]
        private async Task SaveKitAsync()
        {
            var items = KitItems
                .Select((row, idx) => new MaterialKitItemInput(row.ProductId, row.Quantity, idx + 1))
                .ToList();

            var res = await _intelligenceService.SaveMaterialKitAsync(new SaveMaterialKitRequest(
                EditingKitId,
                KitName.Trim(),
                KitDescription.Trim(),
                SelectedCategory?.Id,
                true,
                items));

            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            HasChanges = true;
            _toastService.ShowSuccess(EditingKitId.HasValue ? "Malzeme paketi güncellendi." : "Yeni malzeme paketi oluşturuldu.");
            await LoadKitsAsync();
            NewKit();
        }

        private bool CanDeleteKit() => SelectedKit is not null && EditingKitId.HasValue;

        [RelayCommand(CanExecute = nameof(CanDeleteKit))]
        private async Task DeleteKitAsync()
        {
            if (SelectedKit is null || !EditingKitId.HasValue) return;
            if (!await _dialogService.ShowConfirmationAsync(
                    $"'{SelectedKit.Name}' paketi silinsin mi?", "Paketi Sil")) return;

            var res = await _intelligenceService.DeleteMaterialKitAsync(EditingKitId.Value);
            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            HasChanges = true;
            _toastService.ShowSuccess("Malzeme paketi silindi.");
            await LoadKitsAsync();
            NewKit();
        }

        [RelayCommand]
        private void Close()
        {
            RequestClose?.Invoke();
        }
    }
}
