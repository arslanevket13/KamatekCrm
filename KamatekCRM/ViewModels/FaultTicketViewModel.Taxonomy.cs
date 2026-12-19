using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Dinamik teknik alan giriş satırı (Text | Choice | Bool).
    /// </summary>
    public sealed partial class DynamicSpecFieldVm : ViewModelBase
    {
        private string _textValue = string.Empty;
        private bool _boolValue;
        private string? _selectedOption;

        public DynamicSpecFieldVm(RepairCustomFieldSchema schema)
        {
            Key = schema.Key;
            Label = schema.Label;
            FieldType = string.IsNullOrWhiteSpace(schema.FieldType) ? "Text" : schema.FieldType;
            Options = schema.Options ?? Array.Empty<string>();
            Placeholder = schema.Placeholder ?? string.Empty;
            IsRequired = schema.IsRequired;
        }

        public string Key { get; }
        public string Label { get; }
        public string FieldType { get; }
        public IReadOnlyList<string> Options { get; }
        public string Placeholder { get; }
        public bool IsRequired { get; }

        public string TextValue
        {
            get => _textValue;
            set => SetProperty(ref _textValue, value);
        }

        public bool BoolValue
        {
            get => _boolValue;
            set => SetProperty(ref _boolValue, value);
        }

        public string? SelectedOption
        {
            get => _selectedOption;
            set => SetProperty(ref _selectedOption, value);
        }

        [RelayCommand]
        private void SelectOption(string? option)
        {
            if (string.IsNullOrWhiteSpace(option)) return;
            SelectedOption = string.Equals(SelectedOption, option, StringComparison.Ordinal) ? null : option;
        }

        public string? GetSerializedValue()
        {
            if (string.Equals(FieldType, "Bool", StringComparison.OrdinalIgnoreCase))
            {
                return BoolValue ? "Evet" : null;
            }

            if (string.Equals(FieldType, "Choice", StringComparison.OrdinalIgnoreCase))
            {
                return string.IsNullOrWhiteSpace(SelectedOption) ? null : SelectedOption.Trim();
            }

            return string.IsNullOrWhiteSpace(TextValue) ? null : TextValue.Trim();
        }
    }

    public sealed class AccessoryChipVm : ViewModelBase
    {
        private bool _isSelected;

        public AccessoryChipVm(string name, bool isSelected = false)
        {
            Name = name;
            _isSelected = isSelected;
        }

        public string Name { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }
    }

    public sealed class SectorPackToggleVm : ViewModelBase
    {
        private bool _isActive;

        public SectorPackToggleVm(string sectorPack, string displayName, int categoryCount, bool isActive)
        {
            SectorPack = sectorPack;
            DisplayName = displayName;
            CategoryCount = categoryCount;
            _isActive = isActive;
        }

        public string SectorPack { get; }
        public string DisplayName { get; }
        public int CategoryCount { get; }

        public bool IsActive
        {
            get => _isActive;
            set => SetProperty(ref _isActive, value);
        }
    }

    // @anchor: fault-ticket-taxonomy-partial
    public partial class FaultTicketViewModel
    {
        private static readonly (string Key, string Label)[] UniversalSectorPacks =
        {
            ("Guvenlik", "Güvenlik & Kamera"),
            ("TvSes", "TV & Ses"),
            ("Bilgisayar", "Bilgisayar & Sunucu"),
            ("Telefon", "Telefon & Tablet"),
            ("KombiIklim", "Kombi & İklimlendirme"),
            ("BeyazEsya", "Beyaz Eşya"),
            ("ElektronikKart", "Elektronik Kart & Endüstriyel"),
            ("Ozel", "Özel Kategoriler")
        };

        private IRepairTaxonomyService? _taxonomyService;
        private IDisposable? _taxonomyEventSubscription;

        private string _categorySearchText = string.Empty;
        private RepairDeviceCategoryDto? _selectedDynamicCategory;
        private RepairDeviceTypeDto? _selectedDynamicDeviceType;

        private bool _isTaxonomyBusy;
        private bool _isInlineAddCategoryOpen;
        private string _inlineNewCategoryName = string.Empty;
        private bool _isInlineAddDeviceTypeOpen;
        private string _inlineNewDeviceTypeName = string.Empty;

        private bool _isTaxonomyDrawerOpen;
        private RepairDeviceCategoryDto? _selectedAdminCategory;
        private string _adminCategoryName = string.Empty;
        private string _adminSectorPack = "Ozel";
        private string _adminCommonFaultsCsv = string.Empty;
        private string _adminAccessoriesCsv = string.Empty;
        private string _adminCustomFieldsCsv = string.Empty;
        private string _adminNewDeviceTypeName = string.Empty;

        public ObservableCollection<RepairDeviceCategoryDto> ActiveCategories { get; } = new();
        public ObservableCollection<RepairDeviceCategoryDto> FilteredCategories { get; } = new();
        public ObservableCollection<RepairDeviceTypeDto> FilteredDeviceTypes { get; } = new();
        public ObservableCollection<DynamicSpecFieldVm> DynamicSpecInputs { get; } = new();
        public ObservableCollection<string> SuggestedFaultChips { get; } = new();
        public ObservableCollection<AccessoryChipVm> AccessoryToggleChips { get; } = new();

        public ObservableCollection<SectorPackToggleVm> SectorPackToggles { get; } = new();
        public ObservableCollection<RepairDeviceCategoryDto> AdminCategories { get; } = new();
        public IReadOnlyList<string> AvailableSectorPackKeys { get; } = UniversalSectorPacks.Select(p => p.Key).ToList();

        public bool HasDynamicSpecInputs => DynamicSpecInputs.Count > 0;
        public bool HasSuggestedFaultChips => SuggestedFaultChips.Count > 0;
        public bool HasAccessoryToggleChips => AccessoryToggleChips.Count > 0;

        public bool IsTaxonomyBusy
        {
            get => _isTaxonomyBusy;
            private set
            {
                if (SetProperty(ref _isTaxonomyBusy, value))
                {
                    InlineAddCategoryCommand.NotifyCanExecuteChanged();
                    InlineAddDeviceTypeCommand.NotifyCanExecuteChanged();
                    SaveAdminCategoryCommand.NotifyCanExecuteChanged();
                    AddAdminDeviceTypeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string CategorySearchText
        {
            get => _categorySearchText;
            set
            {
                if (SetProperty(ref _categorySearchText, value))
                {
                    RebuildFilteredCategories();
                }
            }
        }

        public RepairDeviceCategoryDto? SelectedDynamicCategory
        {
            get => _selectedDynamicCategory;
            set
            {
                if (SetProperty(ref _selectedDynamicCategory, value))
                {
                    OnDynamicCategoryChanged(value);
                    InlineAddDeviceTypeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public RepairDeviceTypeDto? SelectedDynamicDeviceType
        {
            get => _selectedDynamicDeviceType;
            set
            {
                if (SetProperty(ref _selectedDynamicDeviceType, value))
                {
                    OnDynamicDeviceTypeChanged(value);
                }
            }
        }

        public bool IsInlineAddCategoryOpen
        {
            get => _isInlineAddCategoryOpen;
            set => SetProperty(ref _isInlineAddCategoryOpen, value);
        }

        public string InlineNewCategoryName
        {
            get => _inlineNewCategoryName;
            set
            {
                if (SetProperty(ref _inlineNewCategoryName, value))
                {
                    InlineAddCategoryCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsInlineAddDeviceTypeOpen
        {
            get => _isInlineAddDeviceTypeOpen;
            set => SetProperty(ref _isInlineAddDeviceTypeOpen, value);
        }

        public string InlineNewDeviceTypeName
        {
            get => _inlineNewDeviceTypeName;
            set
            {
                if (SetProperty(ref _inlineNewDeviceTypeName, value))
                {
                    InlineAddDeviceTypeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsTaxonomyDrawerOpen
        {
            get => _isTaxonomyDrawerOpen;
            set => SetProperty(ref _isTaxonomyDrawerOpen, value);
        }

        public RepairDeviceCategoryDto? SelectedAdminCategory
        {
            get => _selectedAdminCategory;
            set
            {
                if (SetProperty(ref _selectedAdminCategory, value))
                {
                    PopulateAdminEditor(value);
                    AddAdminDeviceTypeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string AdminCategoryName
        {
            get => _adminCategoryName;
            set
            {
                if (SetProperty(ref _adminCategoryName, value))
                {
                    SaveAdminCategoryCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string AdminSectorPack
        {
            get => _adminSectorPack;
            set => SetProperty(ref _adminSectorPack, value);
        }

        public string AdminCommonFaultsCsv
        {
            get => _adminCommonFaultsCsv;
            set => SetProperty(ref _adminCommonFaultsCsv, value);
        }

        public string AdminAccessoriesCsv
        {
            get => _adminAccessoriesCsv;
            set => SetProperty(ref _adminAccessoriesCsv, value);
        }

        public string AdminCustomFieldsCsv
        {
            get => _adminCustomFieldsCsv;
            set => SetProperty(ref _adminCustomFieldsCsv, value);
        }

        public string AdminNewDeviceTypeName
        {
            get => _adminNewDeviceTypeName;
            set
            {
                if (SetProperty(ref _adminNewDeviceTypeName, value))
                {
                    AddAdminDeviceTypeCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private void InitializeTaxonomy()
        {
            _taxonomyService = _serviceProvider.GetService<IRepairTaxonomyService>();
            _taxonomyEventSubscription = EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(ev =>
            {
                if (string.Equals(ev.Scope, "RepairTaxonomy", StringComparison.OrdinalIgnoreCase))
                {
                    Application.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                    {
                        LoadActiveTaxonomyAsync().SafeFireAndForget("FaultTicketViewModel.ReloadTaxonomy");
                    }));
                }
            });

            LoadActiveTaxonomyAsync().SafeFireAndForget("FaultTicketViewModel.InitialTaxonomy");
        }

        private async Task LoadActiveTaxonomyAsync(int? selectCategoryId = null, int? selectDeviceTypeId = null)
        {
            if (_taxonomyService is null) return;

            try
            {
                var categories = await _taxonomyService.GetActiveTaxonomyAsync();
                var prevCatId = selectCategoryId ?? SelectedDynamicCategory?.Id;
                var prevTypeId = selectDeviceTypeId ?? SelectedDynamicDeviceType?.Id;

                ActiveCategories.Clear();
                foreach (var cat in categories)
                {
                    ActiveCategories.Add(cat);
                }

                RebuildFilteredCategories();

                var targetCat = prevCatId.HasValue
                    ? ActiveCategories.FirstOrDefault(c => c.Id == prevCatId.Value)
                    : ActiveCategories.FirstOrDefault();

                SelectedDynamicCategory = targetCat;

                if (prevTypeId.HasValue && targetCat is not null)
                {
                    var targetType = FilteredDeviceTypes.FirstOrDefault(t => t.Id == prevTypeId.Value);
                    if (targetType is not null)
                    {
                        SelectedDynamicDeviceType = targetType;
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FaultTicketViewModel.LoadActiveTaxonomyAsync failed: {ex.Message}");
            }
        }

        private void RebuildFilteredCategories()
        {
            var query = CategorySearchText?.Trim();
            FilteredCategories.Clear();

            foreach (var cat in ActiveCategories)
            {
                if (string.IsNullOrEmpty(query) ||
                    cat.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    cat.SectorPack.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                    cat.DeviceTypes.Any(t => t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)))
                {
                    FilteredCategories.Add(cat);
                }
            }
        }

        private void OnDynamicCategoryChanged(RepairDeviceCategoryDto? category)
        {
            FilteredDeviceTypes.Clear();
            DynamicSpecInputs.Clear();
            SuggestedFaultChips.Clear();
            AccessoryToggleChips.Clear();

            if (category is null)
            {
                OnPropertyChanged(nameof(HasDynamicSpecInputs));
                OnPropertyChanged(nameof(HasSuggestedFaultChips));
                OnPropertyChanged(nameof(HasAccessoryToggleChips));
                return;
            }

            // Legacy JobCategory senkronizasyonu (eski kayıt ve filtre uyumu)
            SelectedCategory = MapSectorPackToLegacyCategory(category.SectorPack);

            foreach (var dt in category.DeviceTypes)
            {
                FilteredDeviceTypes.Add(dt);
            }

            foreach (var field in category.CustomFields)
            {
                DynamicSpecInputs.Add(new DynamicSpecFieldVm(field));
            }

            foreach (var fault in category.CommonFaults)
            {
                if (!string.IsNullOrWhiteSpace(fault))
                {
                    SuggestedFaultChips.Add(fault);
                }
            }

            foreach (var acc in category.DefaultAccessories)
            {
                if (!string.IsNullOrWhiteSpace(acc))
                {
                    AccessoryToggleChips.Add(new AccessoryChipVm(acc));
                }
            }

            SelectedDynamicDeviceType = FilteredDeviceTypes.FirstOrDefault();

            OnPropertyChanged(nameof(HasDynamicSpecInputs));
            OnPropertyChanged(nameof(HasSuggestedFaultChips));
            OnPropertyChanged(nameof(HasAccessoryToggleChips));
        }

        private void OnDynamicDeviceTypeChanged(RepairDeviceTypeDto? deviceType)
        {
            if (deviceType is null) return;

            SelectedDeviceTypeName = deviceType.Name;

            // Cihaz tipine özel ek alanlar varsa ekle
            if (deviceType.ExtraFields.Count > 0)
            {
                foreach (var extra in deviceType.ExtraFields)
                {
                    if (!DynamicSpecInputs.Any(f => string.Equals(f.Key, extra.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        DynamicSpecInputs.Add(new DynamicSpecFieldVm(extra));
                    }
                }
                OnPropertyChanged(nameof(HasDynamicSpecInputs));
            }

            if (deviceType.CommonFaults.Count > 0)
            {
                foreach (var fault in deviceType.CommonFaults)
                {
                    if (!string.IsNullOrWhiteSpace(fault) &&
                        !SuggestedFaultChips.Any(f => string.Equals(f, fault, StringComparison.OrdinalIgnoreCase)))
                    {
                        SuggestedFaultChips.Add(fault);
                    }
                }
                OnPropertyChanged(nameof(HasSuggestedFaultChips));
            }
        }

        private string? BuildDynamicSpecsJson()
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var field in DynamicSpecInputs)
            {
                var val = field.GetSerializedValue();
                if (!string.IsNullOrWhiteSpace(val))
                {
                    map[field.Label] = val;
                }
            }

            return map.Count > 0 ? JsonSerializer.Serialize(map) : null;
        }

        private List<string> CollectReceivedAccessories(List<string> legacyAccessories)
        {
            var merged = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var chip in AccessoryToggleChips)
            {
                if (chip.IsSelected && seen.Add(chip.Name))
                {
                    merged.Add(chip.Name);
                }
            }

            foreach (var item in legacyAccessories)
            {
                if (!string.IsNullOrWhiteSpace(item) && seen.Add(item.Trim()))
                {
                    merged.Add(item.Trim());
                }
            }

            return merged;
        }

        [RelayCommand]
        private void SelectDynamicCategory(RepairDeviceCategoryDto? category)
        {
            if (category is null) return;
            SelectedDynamicCategory = category;
            IsDirty = true;
        }

        [RelayCommand]
        private void SelectDynamicDeviceType(RepairDeviceTypeDto? deviceType)
        {
            if (deviceType is null) return;
            SelectedDynamicDeviceType = deviceType;
            IsDirty = true;
        }

        [RelayCommand]
        private void ApplySuggestedFault(string? fault)
        {
            if (string.IsNullOrWhiteSpace(fault)) return;
            var clean = fault.Trim();
            if (string.IsNullOrWhiteSpace(FaultSymptom))
            {
                FaultSymptom = clean;
            }
            else if (!FaultSymptom.Contains(clean, StringComparison.OrdinalIgnoreCase))
            {
                FaultSymptom = $"{FaultSymptom.Trim().TrimEnd(',')}, {clean}";
            }
            IsDirty = true;
        }

        [RelayCommand]
        private void ToggleInlineAddCategory()
        {
            IsInlineAddCategoryOpen = !IsInlineAddCategoryOpen;
            if (!IsInlineAddCategoryOpen) InlineNewCategoryName = string.Empty;
        }

        private bool CanInlineAddCategory() => !IsTaxonomyBusy && !string.IsNullOrWhiteSpace(InlineNewCategoryName);

        [RelayCommand(CanExecute = nameof(CanInlineAddCategory))]
        private async Task InlineAddCategoryAsync()
        {
            if (_taxonomyService is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var res = await _taxonomyService.QuickCreateCategoryAsync(InlineNewCategoryName.Trim(), "Ozel");
                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Kategori eklenemedi.");
                    return;
                }

                InlineNewCategoryName = string.Empty;
                IsInlineAddCategoryOpen = false;
                await LoadActiveTaxonomyAsync(selectCategoryId: res.Value.Id);
                _toastService.ShowSuccess($"'{res.Value.Name}' kategorisi eklendi ve seçildi.");
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        [RelayCommand]
        private void ToggleInlineAddDeviceType()
        {
            IsInlineAddDeviceTypeOpen = !IsInlineAddDeviceTypeOpen;
            if (!IsInlineAddDeviceTypeOpen) InlineNewDeviceTypeName = string.Empty;
        }

        private bool CanInlineAddDeviceType() =>
            !IsTaxonomyBusy && SelectedDynamicCategory is not null && !string.IsNullOrWhiteSpace(InlineNewDeviceTypeName);

        [RelayCommand(CanExecute = nameof(CanInlineAddDeviceType))]
        private async Task InlineAddDeviceTypeAsync()
        {
            if (_taxonomyService is null || SelectedDynamicCategory is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var catId = SelectedDynamicCategory.Id;
                var res = await _taxonomyService.QuickCreateDeviceTypeAsync(catId, InlineNewDeviceTypeName.Trim());
                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Cihaz tipi eklenemedi.");
                    return;
                }

                InlineNewDeviceTypeName = string.Empty;
                IsInlineAddDeviceTypeOpen = false;
                await LoadActiveTaxonomyAsync(selectCategoryId: catId, selectDeviceTypeId: res.Value.Id);
                _toastService.ShowSuccess($"'{res.Value.Name}' cihaz tipi eklendi ve seçildi.");
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        [RelayCommand]
        private async Task OpenTaxonomyDrawerAsync()
        {
            IsTaxonomyDrawerOpen = true;
            await LoadAdminTaxonomyAsync();
        }

        [RelayCommand]
        private void CloseTaxonomyDrawer()
        {
            IsTaxonomyDrawerOpen = false;
        }

        private async Task LoadAdminTaxonomyAsync(int? selectCategoryId = null)
        {
            if (_taxonomyService is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var all = await _taxonomyService.GetAllTaxonomyForAdminAsync();
                AdminCategories.Clear();
                foreach (var cat in all)
                {
                    AdminCategories.Add(cat);
                }

                SectorPackToggles.Clear();
                foreach (var pack in UniversalSectorPacks)
                {
                    var matching = all.Where(c => string.Equals(c.SectorPack, pack.Key, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matching.Count == 0 && pack.Key == "Ozel") continue;
                    SectorPackToggles.Add(new SectorPackToggleVm(
                        pack.Key,
                        pack.Label,
                        matching.Count,
                        matching.Any(c => c.IsActive)));
                }

                var targetId = selectCategoryId ?? SelectedAdminCategory?.Id;
                SelectedAdminCategory = targetId.HasValue
                    ? AdminCategories.FirstOrDefault(c => c.Id == targetId.Value) ?? AdminCategories.FirstOrDefault()
                    : AdminCategories.FirstOrDefault();
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        private void PopulateAdminEditor(RepairDeviceCategoryDto? category)
        {
            if (category is null)
            {
                AdminCategoryName = string.Empty;
                AdminSectorPack = "Ozel";
                AdminCommonFaultsCsv = string.Empty;
                AdminAccessoriesCsv = string.Empty;
                AdminCustomFieldsCsv = string.Empty;
                return;
            }

            AdminCategoryName = category.Name;
            AdminSectorPack = category.SectorPack;
            AdminCommonFaultsCsv = string.Join(", ", category.CommonFaults);
            AdminAccessoriesCsv = string.Join(", ", category.DefaultAccessories);
            AdminCustomFieldsCsv = string.Join(", ", category.CustomFields.Select(f => f.Label));
        }

        [RelayCommand]
        private void StartNewAdminCategory()
        {
            SelectedAdminCategory = null;
            AdminCategoryName = string.Empty;
            AdminSectorPack = "Ozel";
            AdminCommonFaultsCsv = string.Empty;
            AdminAccessoriesCsv = "Adaptör, Güç Kablosu, Kutu";
            AdminCustomFieldsCsv = string.Empty;
        }

        [RelayCommand]
        private async Task ToggleSectorPackAsync(SectorPackToggleVm? pack)
        {
            if (_taxonomyService is null || pack is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var nextState = !pack.IsActive;
                var res = await _taxonomyService.ToggleSectorPackAsync(pack.SectorPack, nextState);
                if (res.IsFailure)
                {
                    _toastService.ShowError(res.Error ?? "Sektör paketi güncellenemedi.");
                    return;
                }

                pack.IsActive = nextState;
                await LoadAdminTaxonomyAsync();
                await LoadActiveTaxonomyAsync();
                _toastService.ShowSuccess($"{pack.DisplayName} paketi {(nextState ? "etkinleştirildi" : "gizlendi")}.");
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        private bool CanSaveAdminCategory() => !IsTaxonomyBusy && !string.IsNullOrWhiteSpace(AdminCategoryName);

        [RelayCommand(CanExecute = nameof(CanSaveAdminCategory))]
        private async Task SaveAdminCategoryAsync()
        {
            if (_taxonomyService is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var faults = SplitCsv(AdminCommonFaultsCsv);
                var accessories = SplitCsv(AdminAccessoriesCsv);
                var existingFields = SelectedAdminCategory?.CustomFields ?? Array.Empty<RepairCustomFieldSchema>();
                var fieldLabels = SplitCsv(AdminCustomFieldsCsv);
                var fields = fieldLabels.Select((label, idx) =>
                {
                    var match = existingFields.FirstOrDefault(f => string.Equals(f.Label, label, StringComparison.OrdinalIgnoreCase));
                    return match ?? new RepairCustomFieldSchema($"Custom_{idx + 1}", label, "Text");
                }).ToList();

                var req = new SaveRepairCategoryRequest(
                    Id: SelectedAdminCategory?.Id,
                    Name: AdminCategoryName.Trim(),
                    SectorPack: string.IsNullOrWhiteSpace(AdminSectorPack) ? "Ozel" : AdminSectorPack.Trim(),
                    IconKey: SelectedAdminCategory?.IconKey ?? "Wrench24",
                    SortOrder: SelectedAdminCategory?.SortOrder ?? ((AdminCategories.Count + 1) * 10),
                    IsActive: SelectedAdminCategory?.IsActive ?? true,
                    CustomFields: fields,
                    CommonFaults: faults,
                    DefaultAccessories: accessories);

                var res = await _taxonomyService.SaveCategoryAsync(req);
                if (res.IsFailure || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Kategori kaydedilemedi.");
                    return;
                }

                await LoadAdminTaxonomyAsync(res.Value.Id);
                await LoadActiveTaxonomyAsync(res.Value.Id);
                _toastService.ShowSuccess($"'{res.Value.Name}' kaydedildi.");
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        [RelayCommand]
        private async Task ToggleAdminCategoryActiveAsync(RepairDeviceCategoryDto? category)
        {
            if (_taxonomyService is null || category is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var res = await _taxonomyService.SetCategoryActiveAsync(category.Id, !category.IsActive);
                if (res.IsFailure)
                {
                    _toastService.ShowError(res.Error ?? "Kategori durumu değiştirilemedi.");
                    return;
                }

                await LoadAdminTaxonomyAsync(category.Id);
                await LoadActiveTaxonomyAsync();
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        private bool CanAddAdminDeviceType() =>
            !IsTaxonomyBusy && SelectedAdminCategory is not null && !string.IsNullOrWhiteSpace(AdminNewDeviceTypeName);

        [RelayCommand(CanExecute = nameof(CanAddAdminDeviceType))]
        private async Task AddAdminDeviceTypeAsync()
        {
            if (_taxonomyService is null || SelectedAdminCategory is null) return;
            IsTaxonomyBusy = true;
            try
            {
                var catId = SelectedAdminCategory.Id;
                var res = await _taxonomyService.QuickCreateDeviceTypeAsync(catId, AdminNewDeviceTypeName.Trim());
                if (res.IsFailure)
                {
                    _toastService.ShowError(res.Error ?? "Cihaz tipi eklenemedi.");
                    return;
                }

                AdminNewDeviceTypeName = string.Empty;
                await LoadAdminTaxonomyAsync(catId);
                await LoadActiveTaxonomyAsync(catId);
                _toastService.ShowSuccess("Cihaz tipi eklendi.");
            }
            finally
            {
                IsTaxonomyBusy = false;
            }
        }

        private static List<string> SplitCsv(string? input)
        {
            if (string.IsNullOrWhiteSpace(input)) return new List<string>();
            return input.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static JobCategory MapSectorPackToLegacyCategory(string? sectorPack) => sectorPack switch
        {
            "Guvenlik" => JobCategory.CCTV,
            "TvSes" => JobCategory.SatelliteSystem,
            "Bilgisayar" => JobCategory.FiberOptic,
            _ => JobCategory.Other
        };
    }
}
