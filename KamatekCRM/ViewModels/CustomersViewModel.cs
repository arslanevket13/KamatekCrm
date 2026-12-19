using KamatekCrm.Helpers;
using System;
using System.Collections.Generic; // List i�in gerekli
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Net; // UrlEncode için System.Net kullanlmalı
using System.Text; // UTF8 encoding için gerekli
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Customers;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Mteri ynetimi ViewModel
    /// </summary>
    // DZELTME 1: Snf ad 'CustomersViewModel' yapld (Sonunda 's' var)
    public partial class CustomersViewModel : KamatekCrm.ViewModels.Common.PaginationViewModel, IDisposable
    {
        private bool _isSubscribed;
        private System.Threading.CancellationTokenSource? _liveSyncCts;
        private Customer? _selectedCustomer;
        private string _fullName = string.Empty;
        private string _phoneNumber = string.Empty;
        private string? _email;

        // Yap�sal adres alanlar�
        private string _city = string.Empty;
        private string? _district;
        private string? _neighborhood;
        private string? _street;
        private string? _buildingNo;
        private string? _apartmentNo;

        // Filtreleme i�in
        private string _searchText = string.Empty;
        private readonly Helpers.DebouncedSearchController _debouncedSearch = new(220);
        private ICollectionView? _customersView;

        // Müşteri tipi filtreleme
        private CustomerType? _selectedTypeFilter;
        private int _totalCustomers;
        private int _individualCount;
        private int _corporateCount;
        private int _walkInCount;
        private readonly List<string?> _pageCursors = new() { null };
        private (string Search, CustomerType? Type, int PageSize) _lastCursorKey = (string.Empty, null, 0);

        // Müşteri tipi ve ilgili alanlar (Yeni müşteri eklerken kullanılacak)
        private CustomerType _newCustomerType = CustomerType.Individual;
        private string? _newTcKimlikNo;
        private string? _newCompanyName;
        private string? _newTaxNumber;
        private string? _newTaxOffice;

        // Cascading Dropdown i�in
        private City? _selectedCity;
        private District? _selectedDistrict;
        private Neighborhood? _selectedNeighborhood;
        private bool _isAddressLoading;

        // D�ZELTME 2: Ba�lang�� de�eri bo� sayfa atandı
        private string _mapUrl = "about:blank";

        public ObservableCollection<Customer> Customers { get; set; }
        public ObservableCollection<City> Cities { get; set; }
        public ObservableCollection<District> Districts { get; set; }
        public ObservableCollection<Neighborhood> Neighborhoods { get; set; }

        public ICollectionView CustomersView => _customersView!;

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                {
                    _debouncedSearch.TriggerAsync(async token =>
                    {
                        if (token.IsCancellationRequested) return;
                        ResetKeysetCursors();
                        ResetPageWithoutRefresh();
                        await RefreshDataAsync();
                    }).SafeFireAndForget("CustomersViewModel.DebouncedSearch220ms");
                }
            }
        }

        public CustomerType? SelectedTypeFilter
        {
            get => _selectedTypeFilter;
            set
            {
                if (SetProperty(ref _selectedTypeFilter, value))
                {
                    ResetKeysetCursors();
                    ResetPageWithoutRefresh();
                    RefreshDataAsync().SafeFireAndForget("CustomersViewModel.RefreshDataAsync");
                }
            }
        }

        public bool ShowPager => TotalPages > 1;

        private void ResetKeysetCursors()
        {
            _pageCursors.Clear();
            _pageCursors.Add(null);
        }

        public int TotalCustomers
        {
            get => _totalCustomers;
            set => SetProperty(ref _totalCustomers, value);
        }

        public int IndividualCount
        {
            get => _individualCount;
            set => SetProperty(ref _individualCount, value);
        }

        public int CorporateCount
        {
            get => _corporateCount;
            set => SetProperty(ref _corporateCount, value);
        }

        public int WalkInCount
        {
            get => _walkInCount;
            set => SetProperty(ref _walkInCount, value);
        }

        public Customer? SelectedCustomer
        {
            get => _selectedCustomer;
            set
            {
                if (SetProperty(ref _selectedCustomer, value))
                {
                    IsInspectorOpen = value != null;
                    OnPropertyChanged(nameof(HasSelectedCustomer));
                    OnPropertyChanged(nameof(InspectorTitle));
                    OnPropertyChanged(nameof(InspectorSubtitle));
                    OpenCustomerProfileCommand?.NotifyCanExecuteChanged();
                    DeleteCustomerCommand?.NotifyCanExecuteChanged();
                    CreateQuoteForCustomerCommand?.NotifyCanExecuteChanged();
                    MergeWithTargetCustomerCommand?.NotifyCanExecuteChanged();
                    ViewProfileCommand?.NotifyCanExecuteChanged();

                    if (value != null)
                    {
                        // Seçili müşteriyi forma yükle
                        FullName = value.FullName;
                        PhoneNumber = value.PhoneNumber;
                        Email = value.Email;

                        // Adres hiyerarşisini yarış durumu (race condition) olmadan yükle
                        SetAddress(value.City, value.District, value.Neighborhood);

                        Street = value.Street;
                        BuildingNo = value.BuildingNo;
                        ApartmentNo = value.ApartmentNo;

                        // Haritayı güncelle (Mevcut müşteri yüklendiğinde)
                        UpdateMapUrl();
                    }
                }
            }
        }

        public bool HasSelectedCustomer => SelectedCustomer != null;

        public string FullName { get => _fullName; set => SetProperty(ref _fullName, value); }
        public string PhoneNumber { get => _phoneNumber; set => SetProperty(ref _phoneNumber, value); }
        public string? Email { get => _email; set => SetProperty(ref _email, value); }
        public string City { get => _city; set => SetProperty(ref _city, value); }
        public string? District { get => _district; set => SetProperty(ref _district, value); }
        public string? Neighborhood { get => _neighborhood; set => SetProperty(ref _neighborhood, value); }
        public string? Street { get => _street; set => SetProperty(ref _street, value); }
        public string? BuildingNo { get => _buildingNo; set => SetProperty(ref _buildingNo, value); }

        public string? ApartmentNo
        {
            get => _apartmentNo;
            set
            {
                if (SetProperty(ref _apartmentNo, value))
                    UpdateMapUrl();
            }
        }

        public void SetAddress(string? cityName, string? districtName, string? neighborhoodName)
        {
            _isAddressLoading = true;
            try
            {
                Districts.Clear();
                Neighborhoods.Clear();

                if (string.IsNullOrWhiteSpace(cityName))
                {
                    _selectedCity = null;
                    _selectedDistrict = null;
                    _selectedNeighborhood = null;
                    City = string.Empty;
                    District = null;
                    Neighborhood = null;
                    OnPropertyChanged(nameof(SelectedCity));
                    OnPropertyChanged(nameof(SelectedDistrict));
                    OnPropertyChanged(nameof(SelectedNeighborhood));
                    return;
                }

                var city = Cities.FirstOrDefault(c => AddressService.TurkishEquals(c.Name, cityName)) ?? AddressService.FindCity(cityName);
                _selectedCity = city;
                City = city?.Name ?? cityName;
                OnPropertyChanged(nameof(SelectedCity));

                if (city != null)
                {
                    var districts = AddressService.GetDistricts(city.Name);
                    foreach (var d in districts) Districts.Add(d);

                    var district = Districts.FirstOrDefault(d => AddressService.TurkishEquals(d.Name, districtName));
                    _selectedDistrict = district;
                    District = district?.Name ?? districtName;
                    OnPropertyChanged(nameof(SelectedDistrict));

                    if (district != null)
                    {
                        var neighborhoods = AddressService.GetNeighborhoods(city.Name, district.Name);
                        foreach (var n in neighborhoods) Neighborhoods.Add(n);

                        var neighborhood = Neighborhoods.FirstOrDefault(n => AddressService.TurkishEquals(n.Name, neighborhoodName));
                        _selectedNeighborhood = neighborhood;
                        Neighborhood = neighborhood?.Name ?? neighborhoodName;
                        OnPropertyChanged(nameof(SelectedNeighborhood));
                    }
                    else
                    {
                        _selectedNeighborhood = null;
                        Neighborhood = neighborhoodName;
                        OnPropertyChanged(nameof(SelectedNeighborhood));
                    }
                }
                else
                {
                    _selectedDistrict = null;
                    _selectedNeighborhood = null;
                    District = districtName;
                    Neighborhood = neighborhoodName;
                    OnPropertyChanged(nameof(SelectedDistrict));
                    OnPropertyChanged(nameof(SelectedNeighborhood));
                }
            }
            finally
            {
                _isAddressLoading = false;
                UpdateMapUrl();
            }
        }

        public City? SelectedCity
        {
            get => _selectedCity;
            set
            {
                if (SetProperty(ref _selectedCity, value))
                {
                    if (_isAddressLoading) return;

                    Districts.Clear();
                    Neighborhoods.Clear();
                    SelectedDistrict = null;
                    SelectedNeighborhood = null;

                    if (value != null)
                    {
                        City = value.Name;
                        var districts = AddressService.GetDistricts(value.Name);
                        foreach (var d in districts) Districts.Add(d);
                    }
                    else City = string.Empty;

                    UpdateMapUrl();
                }
            }
        }

        public District? SelectedDistrict
        {
            get => _selectedDistrict;
            set
            {
                if (SetProperty(ref _selectedDistrict, value))
                {
                    if (_isAddressLoading) return;

                    Neighborhoods.Clear();
                    SelectedNeighborhood = null;

                    if (value != null && SelectedCity != null)
                    {
                        District = value.Name;
                        var neighborhoods = AddressService.GetNeighborhoods(SelectedCity.Name, value.Name);
                        foreach (var n in neighborhoods) Neighborhoods.Add(n);
                    }
                    else District = null;

                    UpdateMapUrl();
                }
            }
        }

        public Neighborhood? SelectedNeighborhood
        {
            get => _selectedNeighborhood;
            set
            {
                if (SetProperty(ref _selectedNeighborhood, value))
                {
                    if (value != null) Neighborhood = value.Name;
                    else Neighborhood = null;

                    UpdateMapUrl();
                }
            }
        }

        public string MapUrl
        {
            get => _mapUrl;
            set
            {
                // WebView2 null değer kabul etmez, güvenli varsayılan değer kullan
                var safeValue = string.IsNullOrWhiteSpace(value) ? "about:blank" : value;
                SetProperty(ref _mapUrl, safeValue);
            }
        }

        public CustomerType NewCustomerType
        {
            get => _newCustomerType;
            set => SetProperty(ref _newCustomerType, value);
        }

        public string? NewTcKimlikNo
        {
            get => _newTcKimlikNo;
            set => SetProperty(ref _newTcKimlikNo, value);
        }

        public string? NewCompanyName
        {
            get => _newCompanyName;
            set => SetProperty(ref _newCompanyName, value);
        }

        public string? NewTaxNumber
        {
            get => _newTaxNumber;
            set => SetProperty(ref _newTaxNumber, value);
        }

        public string? NewTaxOffice
        {
            get => _newTaxOffice;
            set => SetProperty(ref _newTaxOffice, value);
        }

        private bool IsCustomerSelected() => SelectedCustomer != null;

        [RelayCommand]
        private void ClearTypeFilter()
        {
            SelectedTypeFilter = null;
        }

        [RelayCommand]
        private void SetTypeFilter(object? param)
        {
            if (param is CustomerType type)
                SelectedTypeFilter = type;
        }
        private readonly NavigationService _navigationService;
        private readonly ILogger<CustomersViewModel> _logger;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly ICustomerAppService _customerAppService;
        private readonly ICustomerReadService _customerReadService;
        private readonly IQuotationLauncher _quotationLauncher;
        private readonly IWorkspaceTabLauncher? _tabLauncher;
        private readonly KamatekCrm.Shared.Services.IDialogService _dialogService;
        private readonly ISavedViewService? _savedViewService;
        private readonly ICustomerDocumentService? _customerDocumentService;
        private readonly Helpers.DebouncedSearchController _globalFileDebouncedSearch = new(250);
        private bool _isGlobalFileFinderOpen;
        private string _globalFileSearchText = string.Empty;
        private bool _isGlobalFileSearching;
        private int _globalFileTotalCount;
        private CustomerDocumentRowViewModel? _selectedGlobalFile;

        public ObservableCollection<CustomerDocumentRowViewModel> GlobalFileResults { get; } = new();

        public bool IsGlobalFileFinderOpen
        {
            get => _isGlobalFileFinderOpen;
            set => SetProperty(ref _isGlobalFileFinderOpen, value);
        }

        public string GlobalFileSearchText
        {
            get => _globalFileSearchText;
            set
            {
                if (SetProperty(ref _globalFileSearchText, value))
                {
                    _globalFileDebouncedSearch.TriggerAsync(async token =>
                    {
                        await SearchGlobalFilesAsync(token);
                    }).SafeFireAndForget("CustomersViewModel.GlobalFileSearch");
                }
            }
        }

        public bool IsGlobalFileSearching
        {
            get => _isGlobalFileSearching;
            private set => SetProperty(ref _isGlobalFileSearching, value);
        }

        public int GlobalFileTotalCount
        {
            get => _globalFileTotalCount;
            private set => SetProperty(ref _globalFileTotalCount, value);
        }

        public CustomerDocumentRowViewModel? SelectedGlobalFile
        {
            get => _selectedGlobalFile;
            set => SetProperty(ref _selectedGlobalFile, value);
        }

        public ObservableCollection<SavedViewDto> SavedViews { get; } = new();

        private SavedViewDto? _selectedSavedView;
        public SavedViewDto? SelectedSavedView
        {
            get => _selectedSavedView;
            set
            {
                if (SetProperty(ref _selectedSavedView, value) && value is not null)
                {
                    ApplySavedView(value);
                }
            }
        }

        private bool _isInspectorOpen;
        public bool IsInspectorOpen
        {
            get => _isInspectorOpen;
            set => SetProperty(ref _isInspectorOpen, value);
        }

        public string InspectorTitle => SelectedCustomer?.FullName ?? "Müşteri Önizleme";
        public string InspectorSubtitle => SelectedCustomer is null
            ? string.Empty
            : $"{SelectedCustomer.CustomerCode} • {SelectedCustomer.PhoneNumber}";

        public CustomersViewModel(
            NavigationService navigationService,
            ILogger<CustomersViewModel> logger,
            IToastService toastService,
            ILoadingService loadingService,
            ICustomerAppService customerAppService,
            ICustomerReadService customerReadService,
            IQuotationLauncher quotationLauncher,
            KamatekCrm.Shared.Services.IDialogService dialogService,
            ISavedViewService? savedViewService = null,
            IWorkspaceTabLauncher? tabLauncher = null,
            ICustomerDocumentService? customerDocumentService = null)
        {
            _navigationService = navigationService;
            _logger = logger;
            _toastService = toastService;
            _loadingService = loadingService;
            _tabLauncher = tabLauncher;
            _customerAppService = customerAppService;
            _customerReadService = customerReadService;
            _quotationLauncher = quotationLauncher;
            _dialogService = dialogService;
            _savedViewService = savedViewService;
            _customerDocumentService = customerDocumentService;
            Customers = new ObservableCollection<Customer>();
            Cities = new ObservableCollection<City>();
            Districts = new ObservableCollection<District>();
            Neighborhoods = new ObservableCollection<Neighborhood>();

            _customersView = CollectionViewSource.GetDefaultView(Customers);

            _logger.LogInformation("CustomersViewModel initialized");

            if (!_isSubscribed)
            {
                EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
                _isSubscribed = true;
            }

            LoadCities();
            LoadSavedViewsAsync().SafeFireAndForget("CustomersViewModel.LoadSavedViewsAsync");
            RefreshDataAsync().SafeFireAndForget("CustomersViewModel.RefreshDataAsync");
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (evt.Scope is not ("Customer" or "Interaction")) return;
            DebounceLiveSyncRefreshAsync().SafeFireAndForget("CustomersViewModel.DebounceLiveSyncRefreshAsync");
        }

        private async Task DebounceLiveSyncRefreshAsync()
        {
            _liveSyncCts?.Cancel();
            _liveSyncCts?.Dispose();
            _liveSyncCts = new System.Threading.CancellationTokenSource();
            var ct = _liveSyncCts.Token;

            try
            {
                await Task.Delay(200, ct);
                if (ct.IsCancellationRequested) return;
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher != null)
                {
                    await dispatcher.InvokeAsync(async () =>
                    {
                        if (!ct.IsCancellationRequested)
                            await RefreshDataAsync();
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Ardışık olaylar 200ms içinde birleştirildi.
            }
        }

        public void Dispose()
        {
            if (_isSubscribed)
            {
                EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
                _isSubscribed = false;
            }
            _liveSyncCts?.Cancel();
            _liveSyncCts?.Dispose();
            _liveSyncCts = null;
            _globalFileDebouncedSearch.Dispose();
        }

        private async Task LoadSavedViewsAsync()
        {
            if (_savedViewService is null) return;
            var res = await _savedViewService.GetByModuleAsync("Customers", App.CurrentUser?.Username);
            if (res.IsSuccess && res.Value is not null)
            {
                SavedViews.Clear();
                foreach (var v in res.Value) SavedViews.Add(v);
            }
        }

        private void ApplySavedView(SavedViewDto view)
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(string.IsNullOrWhiteSpace(view.FilterJson) ? "{}" : view.FilterJson);
                if (doc.RootElement.TryGetProperty("search", out var s)) SearchText = s.GetString() ?? string.Empty;
                if (doc.RootElement.TryGetProperty("type", out var t) && t.ValueKind == System.Text.Json.JsonValueKind.Number)
                {
                    SelectedTypeFilter = (CustomerType)t.GetInt32();
                }
                else
                {
                    SelectedTypeFilter = null;
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "SavedView filtresi ayrıştırılamadı. ViewId={ViewId}", view.Id);
            }
        }

        [RelayCommand]
        private async Task SaveCurrentViewAsync()
        {
            if (_savedViewService is null) return;
            var name = await _dialogService.ShowInputAsync("Bu filtre görünümü için bir ad girin:", "Görünümü Kaydet");
            if (string.IsNullOrWhiteSpace(name)) return;

            var filterJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                search = SearchText,
                type = SelectedTypeFilter.HasValue ? (int?)SelectedTypeFilter.Value : null
            });

            var res = await _savedViewService.SaveAsync(new SaveViewRequest(
                null, "Customers", name.Trim(), App.CurrentUser?.Username ?? "Sistem",
                filterJson, "Id", true, "[]", false, true));

            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error);
                return;
            }

            _toastService.ShowSuccess($"Görünüm kaydedildi: {name.Trim()}");
            await LoadSavedViewsAsync();
        }

        [RelayCommand]
        private void CloseInspector()
        {
            IsInspectorOpen = false;
        }

        [RelayCommand]
        private Task RefreshCustomersAsync()
        {
            return RefreshDataAsync();
        }

        [RelayCommand(CanExecute = nameof(IsCustomerSelected))]
        private async Task ExpandSelectedCustomerToTabAsync()
        {
            if (SelectedCustomer is null) return;
            IsInspectorOpen = false;
            await OpenCustomerProfile(SelectedCustomer);
        }

        protected override async Task RefreshDataAsync()
        {
            try
            {
                _loadingService.Show("Müşteriler yükleniyor...");

                var cursorKey = (SearchText ?? string.Empty, SelectedTypeFilter, PageSize);
                if (cursorKey != _lastCursorKey)
                {
                    _lastCursorKey = cursorKey;
                    ResetKeysetCursors();
                    if (CurrentPage != 1)
                        ResetPageWithoutRefresh();
                }

                var pageIndex = Math.Max(0, CurrentPage - 1);
                if (pageIndex >= _pageCursors.Count)
                {
                    ResetPageWithoutRefresh();
                    pageIndex = 0;
                }

                var afterCursor = _pageCursors[pageIndex];
                var result = await _customerReadService.GetKeysetPageAsync(
                    SearchText,
                    SelectedTypeFilter,
                    afterCursor,
                    PageSize);

                if (result.IsSuccess && result.Value != null &&
                    result.Value.Items.Count == 0 && CurrentPage > 1 && result.Value.FilteredCount > 0)
                {
                    ResetKeysetCursors();
                    ResetPageWithoutRefresh();
                    pageIndex = 0;
                    result = await _customerReadService.GetKeysetPageAsync(
                        SearchText,
                        SelectedTypeFilter,
                        null,
                        PageSize);
                }

                if (result.IsSuccess && result.Value != null)
                {
                    var pageData = result.Value;

                    var nextIndex = pageIndex + 1;
                    if (pageData.HasMore && !string.IsNullOrEmpty(pageData.NextCursor))
                    {
                        if (nextIndex < _pageCursors.Count)
                            _pageCursors[nextIndex] = pageData.NextCursor;
                        else if (nextIndex == _pageCursors.Count)
                            _pageCursors.Add(pageData.NextCursor);
                    }
                    else if (_pageCursors.Count > nextIndex)
                    {
                        _pageCursors.RemoveRange(nextIndex, _pageCursors.Count - nextIndex);
                    }

                    TotalCustomers = pageData.TotalCustomers;
                    IndividualCount = pageData.IndividualCount;
                    CorporateCount = pageData.CorporateCount;
                    WalkInCount = pageData.WalkInCount;
                    TotalCount = pageData.FilteredCount;
                    OnPropertyChanged(nameof(ShowPager));

                    Customers.Clear();
                    foreach (var item in pageData.Items)
                    {
                        Customers.Add(new Customer
                        {
                            Id = item.Id,
                            CustomerCode = item.CustomerCode,
                            FullName = item.FullName,
                            CompanyName = item.CompanyName,
                            PhoneNumber = item.PhoneNumber,
                            Email = item.Email,
                            City = item.City,
                            District = item.District,
                            Type = item.Type,
                            Segment = item.Segment,
                            TotalSpent = item.TotalSpent,
                            CreatedDate = item.CreatedDate
                        });
                    }
                }
                else
                {
                    _toastService.ShowError("Hata", result.Error ?? "Müşteriler yüklenemedi.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error refreshing customer data");
                _toastService.ShowError($"Veriler yenilenirken hata oluştu: {ex.Message}");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        // Eski metodların yerine RefreshDataAsync kullanılıyor
        // private bool FilterCustomers... (Kaldırıldı)
        // private void LoadCustomers... (Kaldırıldı)

        [RelayCommand]
        private async Task DeleteCustomer(object? parameter = null)
        {
            var customer = parameter switch
            {
                Customer c => c,
                CustomerListItemDto dto => Customers.FirstOrDefault(c => c.Id == dto.Id),
                _ => SelectedCustomer
            };

            if (customer == null)
            {
                _toastService?.ShowWarning("Lütfen silmek istediğiniz müşteriyi seçin.");
                return;
            }

            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"{customer.FullName} adlı müşteriyi silmek / arşive almak istediğinize emin misiniz?",
                "Silme Onayı");

            if (confirmed)
            {
                try
                {
                    _loadingService.Show("Müşteri siliniyor / arşive alınıyor...");
                    var res = await _customerAppService.DeleteAsync(customer.Id);
                    if (res.IsSuccess)
                    {
                        if (SelectedCustomer?.Id == customer.Id)
                        {
                            ClearForm();
                        }
                        await RefreshDataAsync();
                        _toastService.ShowSuccess("Müşteri başarıyla silindi / arşive alındı!");
                    }
                    else
                    {
                        _toastService.ShowError($"Hata: {res.Error}");
                    }
                }
                catch (Exception ex)
                {
                    _toastService.ShowError($"Hata: {ex.Message}");
                }
                finally
                {
                    _loadingService.Hide();
                }
            }
        }

        [RelayCommand]
        private void ClearForm()
        {
            SelectedCustomer = null;
            FullName = string.Empty;
            PhoneNumber = string.Empty;
            Email = null;

            // Dropdownları temizlerken tetiklemeyi önlemek için
            SelectedCity = null;

            City = string.Empty;
            District = null;
            Neighborhood = null;
            Street = null;
            BuildingNo = null;
            ApartmentNo = null;
            MapUrl = "about:blank";
            
            // Yeni müşteri tipi alanlarını temizle
            NewCustomerType = CustomerType.Individual;
            NewTcKimlikNo = null;
            NewCompanyName = null;
            NewTaxNumber = null;
            NewTaxOffice = null;
        }

        private void LoadCities()
        {
            Cities.Clear();
            var cities = AddressService.GetCities();
            foreach (var city in cities) Cities.Add(city);
        }

        private void UpdateMapUrl()
        {
            var addressParts = new List<string>();

            // Adres parçalarını topla
            if (!string.IsNullOrWhiteSpace(Street)) addressParts.Add(Street);
            if (!string.IsNullOrWhiteSpace(Neighborhood)) addressParts.Add(Neighborhood);
            if (!string.IsNullOrWhiteSpace(District)) addressParts.Add(District);
            if (!string.IsNullOrWhiteSpace(City)) addressParts.Add(City);

            if (addressParts.Count > 0)
            {
                // 1. Adresi tek bir metin haline getir
                string fullAddress = string.Join(" ", addressParts);

                // 2. URL için güvenli hale getir (Türkçe karakterleri vb. kodlar)
                string query = WebUtility.UrlEncode(fullAddress);

                // 3. Google Maps Embed URL'ini oluştur
                string embedUrl = $"https://www.google.com/maps?q={query}&output=embed&hl=tr&z=15";

                // 4. iframe içeren HTML oluştur
                string htmlContent = $@"
<!DOCTYPE html>
<html>
<head>
    <style>
        body, html {{
            margin: 0;
            padding: 0;
            width: 100%;
            height: 100%;
            overflow: hidden;
        }}
        iframe {{
            width: 100%;
            height: 100%;
            border: none;
        }}
    </style>
</head>
<body>
    <iframe src=""{embedUrl}"" allowfullscreen></iframe>
</body>
</html>";

                // 5. HTML'i Base64'e çevir
                byte[] htmlBytes = Encoding.UTF8.GetBytes(htmlContent);
                string base64Html = Convert.ToBase64String(htmlBytes);

                // 6. Data URI formatında MapUrl'e ata
                MapUrl = $"data:text/html;base64,{base64Html}";
            }
            else
            {
                // Adres yoksa boş sayfa göster
                MapUrl = "about:blank";
            }
        }

        [RelayCommand(CanExecute = nameof(IsCustomerSelected))]
        private async Task ViewProfile()
        {
            if (SelectedCustomer == null) return;
            await OpenCustomerProfile(SelectedCustomer);
        }

        [RelayCommand]
        private void OpenAddCustomerWindow()
        {
            _tabLauncher?.OpenAddCustomerTab(onSaved: () =>
                RefreshDataAsync().SafeFireAndForget("CustomersViewModel.RefreshDataAsync"));
        }

        [RelayCommand]
        private async Task OpenCustomerProfile(object? parameter = null)
        {
            var customer = parameter switch
            {
                Customer c => c,
                CustomerListItemDto dto => Customers.FirstOrDefault(c => c.Id == dto.Id),
                _ => SelectedCustomer
            };

            if (customer == null)
            {
                _toastService?.ShowWarning("Lütfen profilini açmak istediğiniz müşteriyi seçin.");
                return;
            }

            try
            {
                var detailVm = _navigationService.NavigateTo<CustomerDetailViewModel>();
                await detailVm.InitializeAsync(customer.Id);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Müşteri detayına geçilirken hata oluştu");
                _toastService?.ShowError($"Müşteri profili açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task CreateQuoteForCustomer(object? parameter)
        {
            var customer = parameter switch
            {
                Customer c => c,
                CustomerListItemDto dto => Customers.FirstOrDefault(c => c.Id == dto.Id),
                _ => SelectedCustomer
            };

            if (customer == null)
            {
                _toastService?.ShowWarning("Lütfen teklif oluşturulacak müşteriyi seçin.");
                return;
            }

            try
            {
                await _quotationLauncher.ShowAsync(customer.Id);
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Teklif penceresi açılamadı: {ex.Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(IsCustomerSelected))]
        private async Task MergeWithTargetCustomerAsync(object? targetCustomerIdParam)
        {
            if (SelectedCustomer == null) return;

            int targetCustomerId = 0;
            if (targetCustomerIdParam is int intId)
            {
                targetCustomerId = intId;
            }
            else if (targetCustomerIdParam is string strId && int.TryParse(strId, out int parsed))
            {
                targetCustomerId = parsed;
            }
            else if (targetCustomerIdParam is Customer targetCust)
            {
                targetCustomerId = targetCust.Id;
            }

            if (targetCustomerId <= 0 || targetCustomerId == SelectedCustomer.Id)
            {
                _toastService.ShowWarning("Lütfen birleştirilecek geçerli bir hedef müşteri seçin.");
                return;
            }

            try
            {
                _loadingService.Show("Müşteri kayıtları birleştiriliyor...");
                var result = await _customerAppService.MergeCustomersAsync(SelectedCustomer.Id, targetCustomerId);
                if (result.IsSuccess)
                {
                    _toastService.ShowSuccess("Müşteri kayıtları başarıyla birleştirildi.");
                    SelectedCustomer = null;
                    await RefreshDataAsync();
                }
                else
                {
                    _toastService.ShowError("Birleştirme Hatası", result.Error ?? "İşlem tamamlanamadı.");
                }
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        [RelayCommand]
        private async Task ToggleGlobalFileFinderAsync()
        {
            IsGlobalFileFinderOpen = !IsGlobalFileFinderOpen;
            if (IsGlobalFileFinderOpen)
            {
                await SearchGlobalFilesAsync(System.Threading.CancellationToken.None);
            }
        }

        [RelayCommand]
        private void CloseGlobalFileFinder()
        {
            IsGlobalFileFinderOpen = false;
        }

        [RelayCommand]
        private void OpenGlobalFileDocument(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedGlobalFile;
            if (target is null || _customerDocumentService is null) return;

            try
            {
                var fullPath = _customerDocumentService.ResolveFullPath(target.RelativePath);
                if (string.IsNullOrWhiteSpace(fullPath) || !System.IO.File.Exists(fullPath))
                {
                    _toastService?.ShowWarning("Dosya diskte bulunamadı.");
                    return;
                }

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath)
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Dosya açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task JumpToCustomerDocumentsAsync(CustomerDocumentRowViewModel? row)
        {
            var target = row ?? SelectedGlobalFile;
            if (target is null || target.CustomerId <= 0) return;

            try
            {
                var detailVm = _navigationService.NavigateTo<CustomerDetailViewModel>();
                await detailVm.InitializeAsync(target.CustomerId, initialTabIndex: 5, focusDocumentId: target.Id);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Müşteri belgeler sekmesine geçilemedi. CustomerId={CustomerId}", target.CustomerId);
                _toastService?.ShowError($"Belgeler sekmesi açılamadı: {ex.Message}");
            }
        }

        private async Task SearchGlobalFilesAsync(System.Threading.CancellationToken cancellationToken)
        {
            if (_customerDocumentService is null)
                return;

            try
            {
                IsGlobalFileSearching = true;
                var result = await _customerDocumentService.SearchAsync(new CustomerDocumentSearchQuery
                {
                    CustomerId = null,
                    QueryText = GlobalFileSearchText,
                    Page = 1,
                    PageSize = 50
                }, cancellationToken);

                if (cancellationToken.IsCancellationRequested)
                    return;

                if (!result.IsSuccess || result.Value is null)
                {
                    _toastService?.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Global dosya araması başarısız." : result.Error);
                    return;
                }

                GlobalFileTotalCount = result.Value.TotalCount;
                GlobalFileResults.Clear();
                foreach (var dto in result.Value.Items)
                    GlobalFileResults.Add(new CustomerDocumentRowViewModel(dto));

                SelectedGlobalFile = GlobalFileResults.FirstOrDefault();
            }
            catch (OperationCanceledException)
            {
                // Debounce iptali
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Global dosya araması sırasında hata oluştu.");
            }
            finally
            {
                IsGlobalFileSearching = false;
            }
        }
    }
}
