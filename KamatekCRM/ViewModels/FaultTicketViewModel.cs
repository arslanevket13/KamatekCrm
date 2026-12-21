using KamatekCrm.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Enums;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using KamatekCrm.Services;
using KamatekCrm.Views;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Arıza & Servis Kaydı ViewModel — DI + Async + Toast
    /// Hızlı arıza/servis kaydı için optimize edilmiş basit akış
    /// </summary>
    public partial class FaultTicketViewModel : ViewModelBase
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly IToastService _toastService;
        private readonly PdfService _pdfService;

        public int? CreatedJobId { get; private set; }

        #region Private Fields

        private Customer? _selectedCustomer;
        private CustomerAsset? _selectedAsset;
        private string _customerSearchText = string.Empty;
        private bool _isSyncingCustomerText;
        private bool _isSyncingCategory;
        private bool _isDirty;
        private bool _suppressDirtyTracking;
        private string _laborCostText = "0";
        private bool _isSyncingLaborText;
        private int _searchVersion;
        private DispatcherTimer? _customerSearchTimer;
        private DispatcherTimer? _serialCheckTimer;
        private CancellationTokenSource? _serialCheckCts;
        private string? _pendingSerialToCheck;
        private JobCategory _selectedCategory = JobCategory.CCTV;
        private JobPriority _selectedPriority = JobPriority.Normal;
        private string _description = string.Empty;
        private string _faultSymptom = string.Empty;

        // Yeni cihaz girişi
        private bool _isNewAsset;
        private string _newAssetBrand = string.Empty;
        private string _newAssetModel = string.Empty;
        private string _newAssetSerialNumber = string.Empty;
        private string _newAssetLocation = string.Empty;

        // Maliyet
        private decimal _laborCost;
        private decimal _estimatedPartsTotal;

        // Modern UI
        private bool _isCameraCategory = true;
        private bool _isDiafonCategory;
        private bool _isOtherCategory;
        private string _selectedDeviceTypeName = string.Empty;
        private string _physicalCondition = string.Empty;

        // Aksesuarlar
        private bool _accessoryAdapter;
        private bool _accessoryCable;
        private bool _accessoryRemote;



        // Save spinner
        private bool _isSaving;

        // Fotoğraflar
        public ObservableCollection<string> TempPhotoPaths { get; } = new();

        // Window close event
        public event Action<bool>? RequestClose;

        #endregion

        #region Collections

        public ObservableCollection<Customer> Customers { get; } = new();
        public ObservableCollection<CustomerAsset> CustomerAssets { get; } = new();
        public ObservableCollection<JobCategory> Categories { get; } = new(
            Enum.GetValues(typeof(JobCategory)).Cast<JobCategory>());
        public ObservableCollection<JobPriority> Priorities { get; } = new(
            Enum.GetValues(typeof(JobPriority)).Cast<JobPriority>());
        public ObservableCollection<string> DeviceTypeOptions { get; } = new();
        public ObservableCollection<string> QuickSymptoms { get; } = new()
        {
            "Görüntü Yok / Sinyal Yok",
            "Tetik Almıyor / Açılmıyor",
            "Besleme / Adaptör Arızası",
            "Su / Sıvı Teması Var",
            "Kayıt Yapmıyor / HDD Hatası",
            "Ses / Mikrofon Arızası"
        };

        private string _serialHistoryWarning = string.Empty;
        public string SerialHistoryWarning
        {
            get => _serialHistoryWarning;
            set
            {
                if (SetProperty(ref _serialHistoryWarning, value))
                    OnPropertyChanged(nameof(HasSerialHistoryWarning));
            }
        }

        public bool HasSerialHistoryWarning => !string.IsNullOrEmpty(SerialHistoryWarning);

        // Çok Sektörlü Cihaz Profili (B1)
        public ObservableCollection<string> SectorPresets { get; } = new(DeviceProfileData.SupportedSectors);

        private string _selectedSector = "Güvenlik Kamerası / NVR";
        public string SelectedSector
        {
            get => _selectedSector;
            set
            {
                if (SetProperty(ref _selectedSector, value))
                {
                    OnPropertyChanged(nameof(ProfileField1Label));
                    OnPropertyChanged(nameof(ProfileField2Label));
                    OnPropertyChanged(nameof(ProfileField3Label));
                    OnPropertyChanged(nameof(ProfileField4Label));
                }
            }
        }

        public string ProfileField1Label => DeviceProfileData.GetFieldKeysForSector(SelectedSector)[0];
        public string ProfileField2Label => DeviceProfileData.GetFieldKeysForSector(SelectedSector)[1];
        public string ProfileField3Label => DeviceProfileData.GetFieldKeysForSector(SelectedSector)[2];
        public string ProfileField4Label => DeviceProfileData.GetFieldKeysForSector(SelectedSector)[3];

        private string _profileField1Value = string.Empty;
        public string ProfileField1Value { get => _profileField1Value; set => SetProperty(ref _profileField1Value, value); }

        private string _profileField2Value = string.Empty;
        public string ProfileField2Value { get => _profileField2Value; set => SetProperty(ref _profileField2Value, value); }

        private string _profileField3Value = string.Empty;
        public string ProfileField3Value { get => _profileField3Value; set => SetProperty(ref _profileField3Value, value); }

        private string _profileField4Value = string.Empty;
        public string ProfileField4Value { get => _profileField4Value; set => SetProperty(ref _profileField4Value, value); }

        private bool _autoPrintReceipt = true;
        public bool AutoPrintReceipt
        {
            get => _autoPrintReceipt;
            set => SetProperty(ref _autoPrintReceipt, value);
        }

        private bool _autoPrintPdf;
        public bool AutoPrintPdf
        {
            get => _autoPrintPdf;
            set => SetProperty(ref _autoPrintPdf, value);
        }

        #endregion

        #region Properties

        public bool IsDirty
        {
            get => _isDirty;
            private set => SetProperty(ref _isDirty, value);
        }

        private void MarkDirty()
        {
            if (!_suppressDirtyTracking)
                IsDirty = true;
        }

        public async Task<bool> ConfirmCloseAsync()
        {
            if (!IsDirty)
                return true;

            var dialogService = _serviceProvider.GetService<IDialogService>();
            if (dialogService is null)
                return true;

            return await dialogService.ShowConfirmationAsync(
                "Kaydedilmemiş değişiklikler var. Değişikliklerden vazgeçip kapatmak istiyor musunuz?",
                "Kaydedilmemiş Değişiklikler");
        }

        public Customer? SelectedCustomer
        {
            get => _selectedCustomer;
            set
            {
                if (SetProperty(ref _selectedCustomer, value))
                {
                    MarkDirty();
                    if (!_isSyncingCustomerText)
                    {
                        _isSyncingCustomerText = true;
                        try
                        {
                            _customerSearchText = value?.FullName ?? string.Empty;
                            OnPropertyChanged(nameof(CustomerSearchText));
                        }
                        finally
                        {
                            _isSyncingCustomerText = false;
                        }
                    }

                    OnPropertyChanged(nameof(HasUnselectedCustomerText));
                    OnPropertyChanged(nameof(CustomerSelectionHint));
                    LoadCustomerAssetsAsync().SafeFireAndForget("FaultTicketViewModel.LoadCustomerAssetsAsync");
                    ScheduleSerialHistoryCheck(IsNewAsset ? NewAssetSerialNumber : SelectedAsset?.SerialNumber);
                    OnPropertyChanged(nameof(CustomerAddress));
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string CustomerSearchText
        {
            get => _customerSearchText;
            set
            {
                if (SetProperty(ref _customerSearchText, value))
                {
                    if (_isSyncingCustomerText)
                        return;

                    // Kullanıcı metni seçili müşteriden farklılaştırdıysa seçimi temizle ve uyar
                    if (_selectedCustomer != null &&
                        !string.Equals(value?.Trim(), _selectedCustomer.FullName?.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        _isSyncingCustomerText = true;
                        try
                        {
                            SelectedCustomer = null;
                        }
                        finally
                        {
                            _isSyncingCustomerText = false;
                        }
                    }

                    OnPropertyChanged(nameof(HasUnselectedCustomerText));
                    OnPropertyChanged(nameof(CustomerSelectionHint));
                    ScheduleCustomerSearch();
                }
            }
        }

        public bool HasUnselectedCustomerText =>
            SelectedCustomer == null && !string.IsNullOrWhiteSpace(CustomerSearchText);

        public string CustomerSelectionHint => HasUnselectedCustomerText
            ? "Listeden bir müşteri seçin veya F2 ile hızlı yeni müşteri ekleyin."
            : string.Empty;

        public bool HasWarrantyInfo => SelectedAsset != null;
        public bool IsWarrantyActive => SelectedAsset != null && DateTime.UtcNow <= SelectedAsset.CreatedDate.AddYears(2);
        public string WarrantyStatusText => SelectedAsset == null
            ? string.Empty
            : IsWarrantyActive
                ? $"Garanti Kapsamında (Bitiş: {SelectedAsset.CreatedDate.AddYears(2):dd.MM.yyyy})"
                : $"Garanti Süresi Dolmuş (Bitiş: {SelectedAsset.CreatedDate.AddYears(2):dd.MM.yyyy})";

        public CustomerAsset? SelectedAsset
        {
            get => _selectedAsset;
            set
            {
                if (SetProperty(ref _selectedAsset, value))
                {
                    MarkDirty();
                    OnPropertyChanged(nameof(HasWarrantyInfo));
                    OnPropertyChanged(nameof(IsWarrantyActive));
                    OnPropertyChanged(nameof(WarrantyStatusText));
                    if (value != null)
                    {
                        SetCategory(value.Category);
                        ScheduleSerialHistoryCheck(value.SerialNumber);
                        if (IsWarrantyActive)
                        {
                            _toastService?.ShowInfo($"Seçilen cihaz garanti kapsamında: {value.CreatedDate.AddYears(2):dd.MM.yyyy} tarihine kadar geçerlidir.");
                        }
                    }
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public JobCategory SelectedCategory
        {
            get => _selectedCategory;
            set => SetProperty(ref _selectedCategory, value);
        }

        public JobPriority SelectedPriority
        {
            get => _selectedPriority;
            set => SetProperty(ref _selectedPriority, value);
        }

        public string Description
        {
            get => _description;
            set { if (SetProperty(ref _description, value)) MarkDirty(); }
        }

        public string FaultSymptom
        {
            get => _faultSymptom;
            set
            {
                if (SetProperty(ref _faultSymptom, value))
                {
                    MarkDirty();
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string CustomerAddress => SelectedCustomer?.FullAddress ?? "Müşteri seçilmedi";

        #endregion

        #region New Asset Properties

        public bool IsNewAsset
        {
            get => _isNewAsset;
            set
            {
                if (SetProperty(ref _isNewAsset, value))
                {
                    OnPropertyChanged(nameof(IsExistingAsset));
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsExistingAsset => !IsNewAsset;

        public string NewAssetBrand
        {
            get => _newAssetBrand;
            set
            {
                if (SetProperty(ref _newAssetBrand, value))
                {
                    MarkDirty();
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string NewAssetModel
        {
            get => _newAssetModel;
            set
            {
                if (SetProperty(ref _newAssetModel, value))
                {
                    MarkDirty();
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string NewAssetSerialNumber
        {
            get => _newAssetSerialNumber;
            set
            {
                if (SetProperty(ref _newAssetSerialNumber, value))
                {
                    MarkDirty();
                    ScheduleSerialHistoryCheck(value);
                }
            }
        }

        public string NewAssetLocation { get => _newAssetLocation; set { if (SetProperty(ref _newAssetLocation, value)) MarkDirty(); } }

        #endregion

        #region Cost Properties

        public decimal LaborCost
        {
            get => _laborCost;
            set
            {
                if (SetProperty(ref _laborCost, value))
                {
                    MarkDirty();
                    if (!_isSyncingLaborText)
                    {
                        _isSyncingLaborText = true;
                        try
                        {
                            _laborCostText = value.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
                            OnPropertyChanged(nameof(LaborCostText));
                        }
                        finally
                        {
                            _isSyncingLaborText = false;
                        }
                    }
                    OnPropertyChanged(nameof(TotalEstimate));
                }
            }
        }

        public string LaborCostText
        {
            get => _laborCostText;
            set
            {
                if (SetProperty(ref _laborCostText, value) && !_isSyncingLaborText)
                {
                    if (TryParseFlexibleDecimal(value, out var parsed) && parsed >= 0m)
                    {
                        _isSyncingLaborText = true;
                        try
                        {
                            LaborCost = parsed;
                        }
                        finally
                        {
                            _isSyncingLaborText = false;
                        }
                    }
                }
            }
        }

        public void CommitLaborCostInput()
        {
            if (TryParseFlexibleDecimal(LaborCostText, out var parsed) && parsed >= 0m)
            {
                _isSyncingLaborText = true;
                try
                {
                    LaborCost = parsed;
                    _laborCostText = parsed.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
                    OnPropertyChanged(nameof(LaborCostText));
                }
                finally
                {
                    _isSyncingLaborText = false;
                }
            }
            else
            {
                _isSyncingLaborText = true;
                try
                {
                    _laborCostText = LaborCost.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"));
                    OnPropertyChanged(nameof(LaborCostText));
                }
                finally
                {
                    _isSyncingLaborText = false;
                }
            }
        }

        private static bool TryParseFlexibleDecimal(string? input, out decimal value)
        {
            value = 0m;
            if (string.IsNullOrWhiteSpace(input))
                return true;

            var cleaned = input.Trim().Replace("₺", string.Empty).Replace(" ", string.Empty);
            if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.GetCultureInfo("tr-TR"), out value))
                return true;
            if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
                return true;

            // Hem '.' hem ',' yoksa veya tek ayraç varsa normalize et
            var normalized = cleaned.Replace(',', '.');
            return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
        }

        public decimal EstimatedPartsTotal
        {
            get => _estimatedPartsTotal;
            set { if (SetProperty(ref _estimatedPartsTotal, value)) OnPropertyChanged(nameof(TotalEstimate)); }
        }

        public decimal TotalEstimate => LaborCost + EstimatedPartsTotal;

        #endregion

        #region Modern UI Properties

        public bool IsCameraCategory
        {
            get => _isCameraCategory;
            set
            {
                if (SetProperty(ref _isCameraCategory, value) && !_isSyncingCategory && value)
                {
                    SetCategory(JobCategory.CCTV);
                }
            }
        }

        public bool IsDiafonCategory
        {
            get => _isDiafonCategory;
            set
            {
                if (SetProperty(ref _isDiafonCategory, value) && !_isSyncingCategory && value)
                {
                    SetCategory(JobCategory.VideoIntercom);
                }
            }
        }

        public bool IsOtherCategory
        {
            get => _isOtherCategory;
            set
            {
                if (SetProperty(ref _isOtherCategory, value) && !_isSyncingCategory && value)
                {
                    SetCategory(JobCategory.Other);
                }
            }
        }

        private void SetCategory(JobCategory category)
        {
            _isSyncingCategory = true;
            try
            {
                SelectedCategory = category;
                IsCameraCategory = category == JobCategory.CCTV;
                IsDiafonCategory = category == JobCategory.VideoIntercom;
                IsOtherCategory = category != JobCategory.CCTV && category != JobCategory.VideoIntercom;
                UpdateDeviceTypeOptions();
            }
            finally
            {
                _isSyncingCategory = false;
            }
        }

        public string SelectedDeviceTypeName { get => _selectedDeviceTypeName; set => SetProperty(ref _selectedDeviceTypeName, value); }
        public string PhysicalCondition { get => _physicalCondition; set => SetProperty(ref _physicalCondition, value); }
        public bool AccessoryAdapter { get => _accessoryAdapter; set => SetProperty(ref _accessoryAdapter, value); }
        public bool AccessoryCable { get => _accessoryCable; set => SetProperty(ref _accessoryCable, value); }
        private bool _accessoryBox;

        public bool AccessoryRemote { get => _accessoryRemote; set => SetProperty(ref _accessoryRemote, value); }
        public bool AccessoryBox { get => _accessoryBox; set => SetProperty(ref _accessoryBox, value); }

        public bool IsSaving
        {
            get => _isSaving;
            set
            {
                if (SetProperty(ref _isSaving, value))
                    SaveFaultTicketCommand.NotifyCanExecuteChanged();
            }
        }

        #endregion

        #region Commands

        #endregion

        #region Constructor

        public FaultTicketViewModel(IServiceProvider serviceProvider, IToastService toastService, PdfService pdfService)
        {
            _serviceProvider = serviceProvider;
            _toastService = toastService;
            _pdfService = pdfService;
            InitializeTimers();
            SearchCustomersAsync(string.Empty, Interlocked.Increment(ref _searchVersion))
                .SafeFireAndForget("FaultTicketViewModel.InitialCustomerLookup");
            UpdateDeviceTypeOptions();
            InitializeTaxonomy();
        }

        private void InitializeTimers()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null) return;

            _customerSearchTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(300)
            };
            _customerSearchTimer.Tick += (_, _) =>
            {
                _customerSearchTimer.Stop();
                var version = Interlocked.Increment(ref _searchVersion);
                SearchCustomersAsync(CustomerSearchText, version)
                    .SafeFireAndForget("FaultTicketViewModel.SearchCustomersAsync");
            };

            _serialCheckTimer = new DispatcherTimer(DispatcherPriority.Normal, dispatcher)
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _serialCheckTimer.Tick += (_, _) =>
            {
                _serialCheckTimer.Stop();
                CheckSerialHistoryAsync(_pendingSerialToCheck)
                    .SafeFireAndForget("FaultTicketViewModel.CheckSerialHistoryAsync");
            };
        }

        private void ScheduleCustomerSearch()
        {
            if (_customerSearchTimer is not null)
            {
                _customerSearchTimer.Stop();
                _customerSearchTimer.Start();
            }
            else
            {
                var version = Interlocked.Increment(ref _searchVersion);
                SearchCustomersAsync(CustomerSearchText, version)
                    .SafeFireAndForget("FaultTicketViewModel.SearchCustomersAsync");
            }
        }

        private void ScheduleSerialHistoryCheck(string? serial)
        {
            _pendingSerialToCheck = serial;
            var trimmed = serial?.Trim();
            bool hasSerial = !string.IsNullOrWhiteSpace(trimmed) && trimmed.Length >= 3;
            bool hasExistingAsset = !IsNewAsset && SelectedAsset != null && SelectedCustomer != null;

            if (!hasSerial && !hasExistingAsset)
            {
                _serialCheckTimer?.Stop();
                _serialCheckCts?.Cancel();
                SerialHistoryWarning = string.Empty;
                return;
            }

            if (_serialCheckTimer is not null)
            {
                _serialCheckTimer.Stop();
                _serialCheckTimer.Start();
            }
            else
            {
                CheckSerialHistoryAsync(serial)
                    .SafeFireAndForget("FaultTicketViewModel.CheckSerialHistoryAsync");
            }
        }

        /// <summary>
        /// Müşteri iletişim / talep ekranından aktarılan verileri önceden doldurur.
        /// </summary>
        public void SetInitialData(int? customerId, string? customerName, string? callerPhone, string? subject, string? description)
        {
            if (customerId.HasValue && customerId.Value > 0)
            {
                var existing = Customers.FirstOrDefault(c => c.Id == customerId.Value);
                if (existing != null)
                {
                    SelectedCustomer = existing;
                }
                else
                {
                    PreselectCustomerByIdAsync(customerId.Value)
                        .SafeFireAndForget("FaultTicketViewModel.PreselectCustomerByIdAsync");
                }
            }
            else if (!string.IsNullOrWhiteSpace(customerName))
            {
                IsNewAsset = true;
            }

            if (!string.IsNullOrWhiteSpace(subject))
            {
                FaultSymptom = subject.Trim();
            }
            if (!string.IsNullOrWhiteSpace(description))
            {
                Description = description.Trim();
            }
        }

        private async Task PreselectCustomerByIdAsync(int customerId)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var customerAppService = scope.ServiceProvider.GetService<ICustomerAppService>();
                if (customerAppService is null) return;

                var result = await customerAppService.GetByIdAsync(customerId);
                if (result.IsFailure || result.Value is null) return;

                var dto = result.Value;
                var mapped = new Customer
                {
                    Id = dto.Id,
                    CustomerCode = dto.CustomerCode,
                    FullName = dto.FullName,
                    CompanyName = dto.CompanyName,
                    PhoneNumber = dto.PhoneNumber,
                    Email = dto.Email,
                    City = dto.City,
                    District = dto.District,
                    Neighborhood = dto.Neighborhood,
                    Street = dto.Street,
                    BuildingNo = dto.BuildingNo,
                    ApartmentNo = dto.ApartmentNo,
                    Type = dto.Type
                };

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (!Customers.Any(c => c.Id == mapped.Id))
                        Customers.Insert(0, mapped);
                    SelectedCustomer = Customers.First(c => c.Id == mapped.Id);
                });
            }
            catch (Exception catchEx)
            {
                Serilog.Log.Debug(catchEx, "Ön seçili müşteri yüklenemedi. CustomerId={CustomerId}", customerId);
            }
        }

        #endregion

        #region Private Methods

        private async Task SearchCustomersAsync(string? searchText, int version)
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var customerReadService = scope.ServiceProvider.GetService<ICustomerReadService>();
                if (customerReadService is null) return;

                var result = await customerReadService.GetKeysetPageAsync(searchText, null, null, 30);
                if (version != Volatile.Read(ref _searchVersion))
                    return;

                if (result.IsFailure || result.Value is null)
                    return;

                var items = result.Value.Items.Select(dto => new Customer
                {
                    Id = dto.Id,
                    CustomerCode = dto.CustomerCode,
                    FullName = dto.FullName,
                    CompanyName = dto.CompanyName,
                    PhoneNumber = dto.PhoneNumber,
                    Email = dto.Email,
                    City = dto.City,
                    District = dto.District,
                    Type = dto.Type,
                    Segment = dto.Segment
                }).ToList();

                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (version != Volatile.Read(ref _searchVersion))
                        return;

                    var currentSelected = SelectedCustomer;
                    Customers.Clear();
                    if (currentSelected != null && !items.Any(c => c.Id == currentSelected.Id))
                    {
                        Customers.Add(currentSelected);
                    }
                    foreach (var c in items)
                        Customers.Add(c);
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Müşteri arama başarısız.");
            }
        }

        private async Task LoadCustomerAssetsAsync()
        {
            CustomerAssets.Clear();
            if (SelectedCustomer == null) return;

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var commandService = scope.ServiceProvider.GetRequiredService<IServiceJobCommandService>();
                var result = await commandService.GetCustomerAssetsAsync(SelectedCustomer.Id);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error) ? "Cihazlar yüklenemedi." : result.Error);
                    return;
                }

                Application.Current.Dispatcher.Invoke(() =>
                {
                    foreach (var asset in result.Value) CustomerAssets.Add(asset);
                    if (!CustomerAssets.Any())
                    {
                        IsNewAsset = true;
                    }
                });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Cihazlar yüklenemedi: {ex.Message}");
            }
        }

        private async Task CheckSerialHistoryAsync(string? serial)
        {
            var trimmedSerial = serial?.Trim();
            var custId = SelectedCustomer?.Id ?? 0;
            var brand = (IsNewAsset ? NewAssetBrand : SelectedAsset?.Brand)?.Trim();
            var model = (IsNewAsset ? NewAssetModel : SelectedAsset?.Model)?.Trim();

            bool hasSerial = !string.IsNullOrWhiteSpace(trimmedSerial) && trimmedSerial.Length >= 3;
            bool hasCustomerModel = custId > 0 && !string.IsNullOrWhiteSpace(brand) && !string.IsNullOrWhiteSpace(model);

            if (!hasSerial && !hasCustomerModel)
            {
                SerialHistoryWarning = string.Empty;
                return;
            }

            _serialCheckCts?.Cancel();
            _serialCheckCts?.Dispose();
            var cts = new CancellationTokenSource();
            _serialCheckCts = cts;

            try
            {
                using var scope = _serviceProvider.CreateScope();
                var commandService = scope.ServiceProvider.GetRequiredService<IServiceJobCommandService>();
                var result = await commandService.FindRepeatRepairAsync(
                    custId,
                    trimmedSerial,
                    brand,
                    model,
                    cts.Token);

                if (cts.IsCancellationRequested)
                    return;

                var prior = result.IsSuccess ? result.Value : null;
                var nowUtc = DateTime.UtcNow;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (cts.IsCancellationRequested)
                        return;

                    if (prior != null)
                    {
                        int daysAgo = Math.Max(0, (nowUtc - prior.CreatedDateUtc).Days);
                        string warrantyInfo = prior.WarrantyEndDateUtc.HasValue && prior.WarrantyEndDateUtc.Value >= nowUtc
                            ? $"Parça garantisi aktif ({prior.WarrantyEndDateUtc.Value.ToLocalTime():dd.MM.yyyy}'e kadar{(string.IsNullOrWhiteSpace(prior.WarrantyScopeNote) ? "" : $": {prior.WarrantyScopeNote}")})"
                            : "Aktif parça garantisi yok";
                        SerialHistoryWarning = $"Tekrar Arıza Kalkanı: #TK-{prior.PreviousJobId:D4} kaydı {daysAgo} gün önce açılmış. {warrantyInfo}.";
                    }
                    else
                    {
                        SerialHistoryWarning = string.Empty;
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Yeni girişle iptal edildi
            }
            catch (Exception catchEx)
            {
                Serilog.Log.Debug(catchEx, "Seri geçmişi kontrolü atlandı.");
                SerialHistoryWarning = string.Empty;
            }
        }

        private void UpdateDeviceTypeOptions()
        {
            DeviceTypeOptions.Clear();

            if (IsCameraCategory)
            {
                DeviceTypeOptions.Add("DVR");
                DeviceTypeOptions.Add("NVR");
                DeviceTypeOptions.Add("IP Kamera");
                DeviceTypeOptions.Add("Analog Kamera");
                DeviceTypeOptions.Add("PTZ Kamera");
                DeviceTypeOptions.Add("Speed Dome");
                DeviceTypeOptions.Add("Monitor");
            }
            else if (IsDiafonCategory)
            {
                DeviceTypeOptions.Add("Diafon Paneli");
                DeviceTypeOptions.Add("Diafon Dairesi");
                DeviceTypeOptions.Add("Görüntülü Diafon");
                DeviceTypeOptions.Add("Zil Paneli");
                DeviceTypeOptions.Add("Santral");
            }
            else if (IsOtherCategory)
            {
                DeviceTypeOptions.Add("Hırsız Alarmı");
                DeviceTypeOptions.Add("Yangın Alarmı");
                DeviceTypeOptions.Add("Access Kontrol");
                DeviceTypeOptions.Add("Diğer (Lütfen Yazınız)");
            }
        }

        private bool CanSave()
        {
            if (SelectedCustomer == null || IsSaving) return false;
            if (string.IsNullOrWhiteSpace(FaultSymptom)) return false;

            if (IsNewAsset)
            {
                if (string.IsNullOrWhiteSpace(NewAssetBrand) || string.IsNullOrWhiteSpace(NewAssetModel))
                    return false;
            }
            else
            {
                if (SelectedAsset == null) return false;
            }

            return true;
        }

        [RelayCommand]
        private void AddQuickSymptom(string? symptom)
        {
            if (string.IsNullOrWhiteSpace(symptom)) return;
            if (string.IsNullOrWhiteSpace(FaultSymptom))
            {
                FaultSymptom = symptom;
            }
            else if (!FaultSymptom.Contains(symptom))
            {
                FaultSymptom = $"{FaultSymptom}, {symptom}";
            }
        }

        [RelayCommand]
        private void OpenQuickCustomerAdd()
        {
            try
            {
                var quickAddWindow = new QuickCustomerAddWindow
                {
                    Owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                };

                if (WpfDialogService.ShowModalWindow(quickAddWindow) == true)
                {
                    var vm = quickAddWindow.DataContext as QuickCustomerAddViewModel;
                    if (vm?.SavedCustomer != null)
                    {
                        // Yeni müşteriyi listeye ekle ve seç
                        Customers.Add(vm.SavedCustomer);
                        SelectedCustomer = vm.SavedCustomer;
                        _toastService.ShowSuccess($"Müşteri eklendi: {vm.SavedCustomer.FullName}");
                    }
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Müşteri eklenirken hata: {ex.Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(CanSave))]
        private async Task SaveFaultTicket()
        {
            if (IsSaving) return;
            IsSaving = true;

            try
            {
                if (SelectedCustomer == null)
                {
                    _toastService.ShowError("Müşteri seçilmedi!");
                    return;
                }

                if (IsNewAsset && (string.IsNullOrWhiteSpace(NewAssetBrand) || string.IsNullOrWhiteSpace(NewAssetModel)))
                {
                    _toastService.ShowError("Yeni cihaz için Marka ve Model zorunludur.");
                    return;
                }

                var accessories = new List<string>();
                if (AccessoryAdapter) accessories.Add("Adaptör");
                if (AccessoryCable) accessories.Add("Güç Kablosu");
                if (AccessoryRemote) accessories.Add("Kumanda");
                if (AccessoryBox) accessories.Add("Kutu/Ambalaj");

                var profile = new DeviceProfileData { Sector = SelectedSector };
                if (!string.IsNullOrWhiteSpace(ProfileField1Value)) profile.Fields[ProfileField1Label] = ProfileField1Value.Trim();
                if (!string.IsNullOrWhiteSpace(ProfileField2Value)) profile.Fields[ProfileField2Label] = ProfileField2Value.Trim();
                if (!string.IsNullOrWhiteSpace(ProfileField3Value)) profile.Fields[ProfileField3Label] = ProfileField3Value.Trim();
                if (!string.IsNullOrWhiteSpace(ProfileField4Value)) profile.Fields[ProfileField4Label] = ProfileField4Value.Trim();
                var deviceProfileJson = profile.Fields.Count > 0 || SelectedSector != "Genel Cihaz"
                    ? profile.ToJson()
                    : null;

                var mergedAccessories = CollectReceivedAccessories(accessories);
                var dynamicSpecsJson = BuildDynamicSpecsJson();
                var receivedAccessoriesJson = mergedAccessories.Count > 0
                    ? System.Text.Json.JsonSerializer.Serialize(mergedAccessories)
                    : null;

                var request = new RepairIntakeRequest(
                    CustomerId: SelectedCustomer.Id,
                    IsNewAsset: IsNewAsset,
                    ExistingAssetId: IsNewAsset ? null : SelectedAsset?.Id,
                    Category: SelectedCategory,
                    Priority: SelectedPriority,
                    DeviceTypeName: SelectedDynamicDeviceType?.Name ?? SelectedDeviceTypeName,
                    DeviceBrand: IsNewAsset ? NewAssetBrand.Trim() : SelectedAsset?.Brand,
                    DeviceModel: IsNewAsset ? NewAssetModel.Trim() : SelectedAsset?.Model,
                    SerialNumber: IsNewAsset ? NewAssetSerialNumber?.Trim() : SelectedAsset?.SerialNumber?.Trim(),
                    AssetLocation: IsNewAsset ? NewAssetLocation?.Trim() : SelectedAsset?.Location,
                    FaultSymptom: FaultSymptom,
                    Description: Description,
                    PhysicalCondition: PhysicalCondition,
                    Accessories: mergedAccessories,
                    DeviceProfileJson: deviceProfileJson,
                    LaborCost: LaborCost,
                    SourcePhotoPaths: TempPhotoPaths.ToList(),
                    CreatedBy: App.CurrentUser?.Username ?? "System",
                    RepairDeviceCategoryId: SelectedDynamicCategory?.Id,
                    RepairDeviceTypeId: SelectedDynamicDeviceType?.Id,
                    CustomCategoryName: SelectedDynamicCategory?.Name,
                    CustomDeviceTypeName: SelectedDynamicDeviceType?.Name ?? SelectedDeviceTypeName,
                    DynamicSpecsJson: dynamicSpecsJson,
                    ReceivedAccessoriesJson: receivedAccessoriesJson);

                using var scope = _serviceProvider.CreateScope();
                var commandService = scope.ServiceProvider.GetRequiredService<IServiceJobCommandService>();
                var result = await commandService.CreateRepairIntakeAsync(request);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(string.IsNullOrWhiteSpace(result.Error)
                        ? "Arıza kaydı oluşturulamadı."
                        : result.Error);
                    return;
                }

                var intake = result.Value;
                CreatedJobId = intake.JobId;
                IsDirty = false;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", intake.JobId));
                _toastService.ShowSuccess($"Arıza kaydı oluşturuldu: {intake.JobNumber}");

                var faultTicket = intake.CreatedJob;

                // Termal fiş yazdır
                if (AutoPrintReceipt && faultTicket is not null)
                {
                    try
                    {
                        var thermalPrinter = _serviceProvider.GetService<IThermalReceiptPrintService>();
                        if (thermalPrinter != null)
                        {
                            thermalPrinter.PrintServiceJobTicketAsync(faultTicket).SafeFireAndForget("FaultTicketViewModel.thermalPrinter.PrintServiceJobTicketAsync");
                        }
                    }
                    catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "FaultTicketViewModel.cs"); }
                }

                // PDF Formu Oluştur/Aç
                if (AutoPrintPdf && faultTicket is not null)
                {
                    try
                    {
                        string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                        string pdfPath = System.IO.Path.Combine(desktopPath, $"CihazKabul_{intake.JobId:D6}.pdf");
                        _pdfService.GenerateServiceForm(faultTicket, pdfPath);
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = pdfPath,
                            UseShellExecute = true
                        });
                    }
                    catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "FaultTicketViewModel.cs"); }
                }

                // Pencereyi kapat
                RequestClose?.Invoke(true);
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Arıza kaydı oluşturulurken hata oluştu.");
                _toastService.ShowError("Arıza kaydı oluşturulamadı. Lütfen tekrar deneyin.");
            }
            finally
            {
                IsSaving = false;
            }
        }

        [RelayCommand]
        private async Task CancelAsync()
        {
            if (!await ConfirmCloseAsync())
                return;

            ClearForm();
            RequestClose?.Invoke(false);
        }

        private void ClearForm()
        {
            _suppressDirtyTracking = true;
            try
            {
                SelectedCustomer = null;
                SelectedAsset = null;
                SetCategory(JobCategory.CCTV);
                SelectedPriority = JobPriority.Normal;
                Description = string.Empty;
                FaultSymptom = string.Empty;
                IsNewAsset = false;
                NewAssetBrand = string.Empty;
                NewAssetModel = string.Empty;
                NewAssetSerialNumber = string.Empty;
                NewAssetLocation = string.Empty;
                LaborCost = 0;
                EstimatedPartsTotal = 0;
                PhysicalCondition = string.Empty;
                AccessoryAdapter = false;
                AccessoryCable = false;
                AccessoryRemote = false;
                AccessoryBox = false;
                ProfileField1Value = string.Empty;
                ProfileField2Value = string.Empty;
                ProfileField3Value = string.Empty;
                ProfileField4Value = string.Empty;
                TempPhotoPaths.Clear();
                IsDirty = false;
            }
            finally
            {
                _suppressDirtyTracking = false;
            }
        }

        [RelayCommand]
        private async Task AddPhotoAsync()
        {
            var dialogService = _serviceProvider.GetService<IDialogService>();
            if (dialogService is not null)
            {
                var files = await dialogService.ShowOpenFilesDialogAsync(
                    "Cihaz Fotoğrafı Seç",
                    "Resim Dosyaları|*.jpg;*.jpeg;*.png;*.bmp;*.webp");
                if (files is { Count: > 0 })
                {
                    foreach (var file in files)
                    {
                        if (!TempPhotoPaths.Contains(file))
                        {
                            TempPhotoPaths.Add(file);
                            MarkDirty();
                        }
                    }
                }
                return;
            }
        }

        [RelayCommand]
        private void RemovePhoto(string? path)
        {
            if (path != null && TempPhotoPaths.Contains(path))
            {
                TempPhotoPaths.Remove(path);
                MarkDirty();
            }
        }

        #endregion
    }
}

