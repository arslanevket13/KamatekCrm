using KamatekCrm.Helpers;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Services;
using KamatekCrm.Views;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Events;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Müşteri detay sayfası ViewModel - 360 Derece Görünüm
    /// </summary>
    public partial class CustomerDetailViewModel : ViewModelBase, IDisposable
    {
        private Customer? _customer;

        // Editable Properties
        private string _fullName = string.Empty;
        private string _phoneNumber = string.Empty;
        private string? _email;
        private string _city = string.Empty;
        private string? _district;
        private string? _neighborhood;
        private string? _street;
        private string? _buildingNo;
        private string? _apartmentNo;
        private string? _customerNotes;
        private string _newTimelineNote = string.Empty;
        private CustomerType _customerType = CustomerType.Individual;
        private string _customerCode = string.Empty;
        private string? _tcKimlikNo;
        private string? _companyName;
        private string? _taxNumber;
        private string? _taxOffice;

        private City? _selectedCity;
        private District? _selectedDistrict;
        private Neighborhood? _selectedNeighborhood;
        private bool _isAddressLoading;

        public ObservableCollection<City> Cities { get; set; }
        public ObservableCollection<District> Districts { get; set; }
        public ObservableCollection<Neighborhood> Neighborhoods { get; set; }

        // Collections
        public ObservableCollection<ServiceJob> ServiceJobs { get; set; }
        public ObservableCollection<ServiceJob> ActiveJobs { get; set; }
        public ObservableCollection<ServiceJob> PastJobs { get; set; }
        public ObservableCollection<Transaction> Transactions { get; set; }
        public ObservableCollection<SalesOrder> SalesOrders { get; set; }
        public ObservableCollection<CustomerActivity> Activities { get; set; }

        // Yeni Alanlar
        private string? _tags;
        private CustomerSegment _segment;
        private DateTime? _birthDate;
        private string? _loyaltyLevel;

        // Calculated Properties
        private decimal _totalSpent;
        private decimal _totalBalance;
        private decimal _totalDebt;
        private decimal _totalCredit;
        private decimal _netBalance;

        private readonly NavigationService _navigationService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IPersonalDataProtectionService _personalDataProtection;
        private readonly IAuditTrailService _auditTrail;
        private readonly PdfService? _pdfService;
        private readonly IDialogService? _dialogService;
        private readonly IServiceJobReadService? _serviceJobReadService;
        private readonly IServiceJobCommandService? _serviceJobCommandService;
        private readonly IWorkOrderIntelligenceService? _intelligenceService;
        private readonly ICustomerAppService? _customerAppService;
        private readonly ICustomerDocumentService? _customerDocumentService;
        private readonly ICustomerNoteService? _customerNoteService;
        private readonly ICustomerLedgerService? _customerLedgerService;

        private int _customerId;
        private int _selectedTabIndex;
        private uint _loadedRowVersion;
        private int _loadGeneration;
        private volatile bool _suppressSelfRefresh;
        private bool _isDisposed;

        public CustomerDocumentsViewModel? DocumentsTab { get; }
        public CustomerNotesViewModel? NotesTab { get; }
        public CustomerFinanceDrawerViewModel? FinanceDrawer { get; }

        public int SelectedTabIndex
        {
            get => _selectedTabIndex;
            set => SetProperty(ref _selectedTabIndex, value);
        }

        public CustomerDetailViewModel(
            NavigationService navigationService, 
            IToastService toastService, 
            ILoadingService loadingService,
            IDbContextFactory<AppDbContext> dbContextFactory,
            IPersonalDataProtectionService personalDataProtection,
            IAuditTrailService auditTrail,
            PdfService? pdfService = null,
            IDialogService? dialogService = null,
            IServiceJobReadService? serviceJobReadService = null,
            IServiceJobCommandService? serviceJobCommandService = null,
            IWorkOrderIntelligenceService? intelligenceService = null,
            ICustomerAppService? customerAppService = null,
            ICustomerDocumentService? customerDocumentService = null,
            ICustomerNoteService? customerNoteService = null,
            ICustomerLedgerService? customerLedgerService = null)
        {
            _navigationService = navigationService;
            _toastService = toastService;
            _loadingService = loadingService;
            _dbContextFactory = dbContextFactory;
            _personalDataProtection = personalDataProtection;
            _auditTrail = auditTrail;
            _pdfService = pdfService;
            _dialogService = dialogService;
            _serviceJobReadService = serviceJobReadService;
            _serviceJobCommandService = serviceJobCommandService;
            _intelligenceService = intelligenceService;
            _customerAppService = customerAppService;
            _customerDocumentService = customerDocumentService;
            _customerNoteService = customerNoteService;
            _customerLedgerService = customerLedgerService;

            if (_customerDocumentService is not null)
            {
                DocumentsTab = new CustomerDocumentsViewModel(_customerDocumentService, _toastService, _dialogService);
            }

            if (_customerNoteService is not null)
            {
                NotesTab = new CustomerNotesViewModel(
                    _customerNoteService,
                    _customerDocumentService,
                    _toastService,
                    _dialogService,
                    onJumpToNotesTab: () => SelectedTabIndex = 6,
                    onNotesMutated: () => LoadCustomerDataAsync().SafeFireAndForget("CustomerDetailViewModel.NotesMutated"));
            }

            if (_customerLedgerService is not null)
            {
                FinanceDrawer = new CustomerFinanceDrawerViewModel(
                    _customerLedgerService,
                    _customerDocumentService,
                    _pdfService,
                    _toastService,
                    _dialogService,
                    onLedgerMutatedAsync: async () =>
                    {
                        await LoadCustomerDataAsync();
                        await RefreshLedgerSummaryAsync();
                    },
                    snapshotProvider: () => (_customer, Transactions?.ToList() ?? new List<Transaction>(), TotalBalance));
            }
            
            Cities = new ObservableCollection<City>(AddressService.GetCities());
            Districts = new ObservableCollection<District>();
            Neighborhoods = new ObservableCollection<Neighborhood>();

            ServiceJobs = new ObservableCollection<ServiceJob>();
            ActiveJobs = new ObservableCollection<ServiceJob>();
            PastJobs = new ObservableCollection<ServiceJob>();
            Transactions = new ObservableCollection<Transaction>();
            SalesOrders = new ObservableCollection<SalesOrder>();
            Activities = new ObservableCollection<CustomerActivity>();

            EventAggregator.Instance.Subscribe<CustomerInteractionChangedEvent>(OnInteractionChanged);
            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
        }

        private bool HasUnsavedFormChanges()
        {
            if (_customer == null) return false;
            return !string.Equals(FullName ?? string.Empty, _customer.FullName ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_phoneNumber ?? string.Empty, _customer.PhoneNumber ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_email ?? string.Empty, _customer.Email ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_city ?? string.Empty, _customer.City ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_district ?? string.Empty, _customer.District ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_neighborhood ?? string.Empty, _customer.Neighborhood ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_street ?? string.Empty, _customer.Street ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_buildingNo ?? string.Empty, _customer.BuildingNo ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_apartmentNo ?? string.Empty, _customer.ApartmentNo ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(CustomerNotes ?? string.Empty, _customer.Notes ?? string.Empty, StringComparison.Ordinal) ||
                   CustomerType != _customer.Type ||
                   !string.Equals(_tcKimlikNo ?? string.Empty, _customer.TcKimlikNo ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(CompanyName ?? string.Empty, _customer.CompanyName ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(_taxNumber ?? string.Empty, _customer.TaxNumber ?? string.Empty, StringComparison.Ordinal) ||
                   !string.Equals(TaxOffice ?? string.Empty, _customer.TaxOffice ?? string.Empty, StringComparison.Ordinal);
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_isDisposed || _suppressSelfRefresh || _customerId <= 0) return;
            if (evt.Scope is not ("ServiceJob" or "CustomerLedger" or "Customer" or "Quote" or "Handover")) return;
            if (evt.Scope == "Customer" && evt.EntityId.HasValue && evt.EntityId.Value != _customerId) return;

            Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                if (_isDisposed || _suppressSelfRefresh) return;
                if (HasUnsavedFormChanges())
                {
                    _toastService.ShowWarning("Güncelleme Bildirimi", "Bu müşteri başka bir sekmede güncellendi. Kaydedilmemiş düzenlemeleriniz korundu.");
                    return;
                }
                await LoadCustomerDataAsync();
            });
        }

        private void OnInteractionChanged(CustomerInteractionChangedEvent evt)
        {
            if (_isDisposed || _suppressSelfRefresh) return;
            if (_customerId > 0 && evt.CustomerId == _customerId)
            {
                Application.Current?.Dispatcher.InvokeAsync(async () =>
                {
                    if (_isDisposed || _suppressSelfRefresh) return;
                    if (HasUnsavedFormChanges())
                    {
                        _toastService.ShowWarning("Güncelleme Bildirimi", "Müşteri etkileşimleri güncellendi. Kaydedilmemiş düzenlemeleriniz korundu.");
                        return;
                    }
                    await LoadCustomerDataAsync();
                });
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            EventAggregator.Instance.Unsubscribe<CustomerInteractionChangedEvent>(OnInteractionChanged);
            EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
            DocumentsTab?.Dispose();
            NotesTab?.Dispose();
        }

        public void Initialize(int customerId)
        {
            InitializeAsync(customerId).SafeFireAndForget("CustomerDetailViewModel.InitializeAsync");
        }

        public Task InitializeAsync(int customerId) =>
            InitializeAsync(customerId, initialTabIndex: 0, focusDocumentId: null);

        public async Task InitializeAsync(int customerId, int initialTabIndex, long? focusDocumentId = null)
        {
            _customerId = customerId;
            SelectedTabIndex = Math.Clamp(initialTabIndex, 0, 6);
            await LoadCustomerDataAsync();
            if (DocumentsTab is not null)
            {
                await DocumentsTab.InitializeAsync(customerId, focusDocumentId);
            }
            if (NotesTab is not null)
            {
                await NotesTab.InitializeAsync(customerId, ServiceJobs);
            }
            await RefreshLedgerSummaryAsync();
        }


        #region Properties

        public string FullName
        {
            get => _fullName;
            set
            {
                if (SetProperty(ref _fullName, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string PhoneNumber
        {
            get => _personalDataProtection.Protect(_phoneNumber, PersonalDataKind.Phone);
            set
            {
                if (CanViewContactData && SetProperty(ref _phoneNumber, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string? Email
        {
            get => _personalDataProtection.Protect(_email, PersonalDataKind.Email);
            set
            {
                if (CanViewContactData && SetProperty(ref _email, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string City
        {
            get => _personalDataProtection.Protect(_city, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData && SetProperty(ref _city, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string? District
        {
            get => _personalDataProtection.Protect(_district, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData) SetProperty(ref _district, value);
            }
        }

        public string? Neighborhood
        {
            get => _personalDataProtection.Protect(_neighborhood, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData) SetProperty(ref _neighborhood, value);
            }
        }

        public string? Street
        {
            get => _personalDataProtection.Protect(_street, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData) SetProperty(ref _street, value);
            }
        }

        public string? BuildingNo
        {
            get => _personalDataProtection.Protect(_buildingNo, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData) SetProperty(ref _buildingNo, value);
            }
        }

        public string? ApartmentNo
        {
            get => _personalDataProtection.Protect(_apartmentNo, PersonalDataKind.Address);
            set
            {
                if (CanViewContactData) SetProperty(ref _apartmentNo, value);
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
                        _city = value.Name;
                        OnPropertyChanged(nameof(City));
                        SaveCustomerCommand.NotifyCanExecuteChanged();
                        var districts = AddressService.GetDistricts(value.Name);
                        foreach (var d in districts) Districts.Add(d);
                    }
                    else
                    {
                        _city = string.Empty;
                        OnPropertyChanged(nameof(City));
                        SaveCustomerCommand.NotifyCanExecuteChanged();
                    }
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
                        _district = value.Name;
                        OnPropertyChanged(nameof(District));
                        var neighborhoods = AddressService.GetNeighborhoods(SelectedCity.Name, value.Name);
                        foreach (var n in neighborhoods) Neighborhoods.Add(n);
                    }
                    else
                    {
                        _district = null;
                        OnPropertyChanged(nameof(District));
                    }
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
                    if (value != null)
                    {
                        _neighborhood = value.Name;
                        OnPropertyChanged(nameof(Neighborhood));
                    }
                }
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
                    _city = string.Empty;
                    _district = null;
                    _neighborhood = null;
                    OnPropertyChanged(nameof(SelectedCity));
                    OnPropertyChanged(nameof(SelectedDistrict));
                    OnPropertyChanged(nameof(SelectedNeighborhood));
                    OnPropertyChanged(nameof(City));
                    OnPropertyChanged(nameof(District));
                    OnPropertyChanged(nameof(Neighborhood));
                    return;
                }

                var city = Cities.FirstOrDefault(c => AddressService.TurkishEquals(c.Name, cityName)) ?? AddressService.FindCity(cityName);
                _selectedCity = city;
                _city = city?.Name ?? cityName;
                OnPropertyChanged(nameof(SelectedCity));
                OnPropertyChanged(nameof(City));

                if (city != null)
                {
                    var districts = AddressService.GetDistricts(city.Name);
                    foreach (var d in districts) Districts.Add(d);

                    var district = Districts.FirstOrDefault(d => AddressService.TurkishEquals(d.Name, districtName));
                    _selectedDistrict = district;
                    _district = district?.Name ?? districtName;
                    OnPropertyChanged(nameof(SelectedDistrict));
                    OnPropertyChanged(nameof(District));

                    if (district != null)
                    {
                        var neighborhoods = AddressService.GetNeighborhoods(city.Name, district.Name);
                        foreach (var n in neighborhoods) Neighborhoods.Add(n);

                        var neighborhood = Neighborhoods.FirstOrDefault(n => AddressService.TurkishEquals(n.Name, neighborhoodName));
                        _selectedNeighborhood = neighborhood;
                        _neighborhood = neighborhood?.Name ?? neighborhoodName;
                        OnPropertyChanged(nameof(SelectedNeighborhood));
                        OnPropertyChanged(nameof(Neighborhood));
                    }
                    else
                    {
                        _selectedNeighborhood = null;
                        _neighborhood = neighborhoodName;
                        OnPropertyChanged(nameof(SelectedNeighborhood));
                        OnPropertyChanged(nameof(Neighborhood));
                    }
                }
                else
                {
                    _selectedDistrict = null;
                    _selectedNeighborhood = null;
                    _district = districtName;
                    _neighborhood = neighborhoodName;
                    OnPropertyChanged(nameof(SelectedDistrict));
                    OnPropertyChanged(nameof(SelectedNeighborhood));
                    OnPropertyChanged(nameof(District));
                    OnPropertyChanged(nameof(Neighborhood));
                }
            }
            finally
            {
                _isAddressLoading = false;
                SaveCustomerCommand.NotifyCanExecuteChanged();
            }
        }

        public string? CustomerNotes
        {
            get => _customerNotes;
            set => SetProperty(ref _customerNotes, value);
        }

        public string NewTimelineNote
        {
            get => _newTimelineNote;
            set => SetProperty(ref _newTimelineNote, value);
        }

        public CustomerType CustomerType
        {
            get => _customerType;
            set
            {
                if (SetProperty(ref _customerType, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string CustomerCode
        {
            get => _customerCode;
            set => SetProperty(ref _customerCode, value);
        }

        public string? TcKimlikNo
        {
            get => _personalDataProtection.Protect(_tcKimlikNo, PersonalDataKind.NationalIdentity);
            set
            {
                if (CanViewIdentityData && SetProperty(ref _tcKimlikNo, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string? CompanyName
        {
            get => _companyName;
            set
            {
                if (SetProperty(ref _companyName, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public string? TaxNumber
        {
            get => _personalDataProtection.Protect(_taxNumber, PersonalDataKind.TaxNumber);
            set
            {
                if (CanViewIdentityData && SetProperty(ref _taxNumber, value))
                {
                    SaveCustomerCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool CanViewIdentityData =>
            _personalDataProtection.CanView(PersonalDataKind.NationalIdentity);

        public bool CanViewContactData =>
            _personalDataProtection.CanView(PersonalDataKind.Phone);

        public string? TaxOffice
        {
            get => _taxOffice;
            set => SetProperty(ref _taxOffice, value);
        }

        public decimal TotalSpent
        {
            get => _totalSpent;
            private set => SetProperty(ref _totalSpent, value);
        }

        public decimal TotalBalance
        {
            get => _totalBalance;
            private set 
            {
               if(SetProperty(ref _totalBalance, value))
               {
                   OnPropertyChanged(nameof(BalanceColor));
               }
            }
        }

        public decimal TotalDebt
        {
            get => _totalDebt;
            private set => SetProperty(ref _totalDebt, value);
        }

        public decimal TotalCredit
        {
            get => _totalCredit;
            private set => SetProperty(ref _totalCredit, value);
        }

        public decimal NetBalance
        {
            get => _netBalance;
            private set => SetProperty(ref _netBalance, value);
        }

        public System.Windows.Media.Brush BalanceColor => TotalBalance > 0
            ? ThemeService.ResolveBrush("StatusErrorFg", System.Windows.Media.Brushes.IndianRed)
            : (TotalBalance < 0
                ? ThemeService.ResolveBrush("StatusSuccessFg", System.Windows.Media.Brushes.SeaGreen)
                : ThemeService.ResolveBrush("TextFillColorSecondaryBrush", System.Windows.Media.Brushes.Gray));
        
        /// <summary>
        /// Aktif iş sayısı
        /// </summary>
        public int ActiveJobCount => ActiveJobs?.Count ?? 0;

        // Yeni Alanlar için Property'ler
        public string? Tags
        {
            get => _tags;
            set => SetProperty(ref _tags, value);
        }

        public CustomerSegment Segment
        {
            get => _segment;
            set => SetProperty(ref _segment, value);
        }

        public DateTime? BirthDate
        {
            get => _birthDate;
            set => SetProperty(ref _birthDate, value);
        }

        public string? LoyaltyLevel
        {
            get => _loyaltyLevel;
            private set => SetProperty(ref _loyaltyLevel, value);
        }

        /// <summary>
        /// Doğum günü yaklaşıyor mu?
        /// </summary>
        public bool HasUpcomingBirthday
        {
            get
            {
                if (!BirthDate.HasValue) return false;
                var today = DateTime.SpecifyKind(DateTime.UtcNow.Date, DateTimeKind.Utc);
                var bday = BirthDate.Value;
                var thisYearBirthday = new DateTime(today.Year, bday.Month, bday.Day, 0, 0, 0, DateTimeKind.Utc);
                var daysUntil = (thisYearBirthday - today).Days;
                return daysUntil >= 0 && daysUntil <= 30;
            }
        }

        public IRelayCommand BackCommand => NavigateBackCommand;
        public IRelayCommand NewServiceJobCommand => CreateNewServiceJobCommand;
        public IRelayCommand SaveCommand => SaveCustomerCommand;

        #endregion

        private bool CanSaveTags() => _customer != null;
        private bool CanSaveSegment() => _customer != null;

        #region Methods

        public async Task LoadCustomerDataAsync()
        {
            var generation = System.Threading.Interlocked.Increment(ref _loadGeneration);
            var targetCustomerId = _customerId;

            try
            {
                _loadingService.Show("Müşteri profili yükleniyor...");

                Customer? customer = null;
                List<SalesOrder> salesOrders = new();
                List<CustomerActivity> manualActivities = new();
                List<CustomerInteraction> interactions = new();
                List<Quote> quotes = new();
                uint loadedRowVersion = 0u;

                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                await using (context.ConfigureAwait(false))
                {
                    // EF Core AsSplitQuery ile ilişkili verileri thread-safe asenkron yükle
                    customer = await context.Customers.AsNoTracking()
                        .Include(c => c.ServiceJobs)
                        .Include(c => c.Transactions)
                            .ThenInclude(t => t.ServiceJob)
                        .AsSplitQuery()
                        .FirstOrDefaultAsync(c => c.Id == targetCustomerId).ConfigureAwait(false);

                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                    if (customer == null)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                            _toastService.ShowError("Hata", "Müşteri bulunamadı!");
                        });
                        return;
                    }

                    // PostgreSQL xmin token'ını doğrudan EF LINQ sorgusu içinde oku (detached entity'den değil)
                    if (context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        loadedRowVersion = await context.Customers
                            .AsNoTracking()
                            .Where(c => c.Id == targetCustomerId)
                            .Select(c => EF.Property<uint>(c, "xmin"))
                            .FirstOrDefaultAsync().ConfigureAwait(false);
                        if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                    }

                    if (CanViewContactData || CanViewIdentityData)
                    {
                        var auditResult = await _auditTrail.WriteAsync(
                            AuditActionType.View,
                            "CustomerPersonalData",
                            targetCustomerId.ToString(),
                            "Müşteri kişisel veri detayları görüntülendi.").ConfigureAwait(false);
                        if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                        if (auditResult.IsFailure)
                            System.Diagnostics.Debug.WriteLine(auditResult.Error);
                    }

                    salesOrders = await context.SalesOrders.AsNoTracking()
                        .Where(s => s.CustomerId == targetCustomerId)
                        .ToListAsync().ConfigureAwait(false);
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                    manualActivities = await context.CustomerActivities.AsNoTracking()
                        .Where(a => a.CustomerId == targetCustomerId && a.Type != ActivityType.NoteAdded)
                        .OrderByDescending(a => a.CreatedDate)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                    var canViewPrivateNotes =
                        string.Equals(App.CurrentUser?.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(App.CurrentUser?.Role, "Manager", StringComparison.OrdinalIgnoreCase);

                    var noteTimelineRows = await context.CustomerNotes.AsNoTracking()
                        .Where(n => n.CustomerId == targetCustomerId && (canViewPrivateNotes || !n.IsPrivate))
                        .OrderByDescending(n => n.CreatedAtUtc)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                    foreach (var n in noteTimelineRows)
                    {
                        var catLabel = CustomerNoteCategoryHelper.GetDisplayName(n.Category);
                        var titlePrefix = string.IsNullOrWhiteSpace(n.Title) ? string.Empty : $"{n.Title}: ";
                        manualActivities.Add(new CustomerActivity
                        {
                            CustomerId = targetCustomerId,
                            Type = ActivityType.NoteAdded,
                            Description = $"[{catLabel}] {titlePrefix}{n.Content}",
                            CreatedDate = n.CreatedAtUtc,
                            CreatedBy = string.IsNullOrWhiteSpace(n.CreatedBy) ? "Not" : n.CreatedBy,
                            RelatedType = "CustomerNote"
                        });
                    }

                    interactions = await context.CustomerInteractions.AsNoTracking()
                        .Where(i => i.CustomerId == targetCustomerId)
                        .OrderByDescending(i => i.InteractionDate)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;

                    quotes = await context.Quotes.AsNoTracking()
                        .Where(q => q.CustomerId == targetCustomerId)
                        .OrderByDescending(q => q.Date)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                }

                // UI koleksiyonlarını Dispatcher üzerinde sorunsuz doldur
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (generation != System.Threading.Volatile.Read(ref _loadGeneration)) return;
                    _loadedRowVersion = loadedRowVersion;
                    _customer = customer;

                    // Editable alanları doldur
                    FullName = _customer.FullName;
                    _phoneNumber = _customer.PhoneNumber;
                    _email = _customer.Email;
                    SetAddress(_customer.City, _customer.District, _customer.Neighborhood);
                    _street = _customer.Street;
                    _buildingNo = _customer.BuildingNo;
                    _apartmentNo = _customer.ApartmentNo;
                    OnPropertyChanged(nameof(PhoneNumber));
                    OnPropertyChanged(nameof(Email));
                    OnPropertyChanged(nameof(Street));
                    OnPropertyChanged(nameof(BuildingNo));
                    OnPropertyChanged(nameof(ApartmentNo));
                    CustomerNotes = _customer.Notes;
                    NewTimelineNote = string.Empty;
                    CustomerType = _customer.Type;
                    CustomerCode = _customer.CustomerCode;
                    _tcKimlikNo = _customer.TcKimlikNo;
                    OnPropertyChanged(nameof(TcKimlikNo));
                    CompanyName = _customer.CompanyName;
                    _taxNumber = _customer.TaxNumber;
                    OnPropertyChanged(nameof(TaxNumber));
                    TaxOffice = _customer.TaxOffice;
                    SaveCustomerCommand.NotifyCanExecuteChanged();

                    // Yeni alanları doldur
                    Tags = _customer.Tags;
                    Segment = _customer.Segment;
                    BirthDate = _customer.BirthDate;
                    LoyaltyLevel = _customer.LoyaltyLevel;

                    // ServiceJobs koleksiyonlarını doldur
                    ServiceJobs.Clear();
                    ActiveJobs.Clear();
                    PastJobs.Clear();

                    if (_customer.ServiceJobs != null)
                    {
                        foreach (var job in _customer.ServiceJobs.OrderByDescending(j => j.CreatedDate))
                        {
                            ServiceJobs.Add(job);
                            if (job.Status == JobStatus.Completed)
                            {
                                PastJobs.Add(job);
                            }
                            else
                            {
                                ActiveJobs.Add(job);
                            }
                        }
                    }

                    OnPropertyChanged(nameof(ActiveJobCount));

                    // Transactions koleksiyonunu doldur
                    Transactions.Clear();
                    if (_customer.Transactions != null)
                    {
                        foreach (var transaction in _customer.Transactions.OrderByDescending(t => t.Date))
                        {
                            Transactions.Add(transaction);
                        }
                    }

                    // SalesOrders koleksiyonunu doldur
                    SalesOrders.Clear();
                    foreach (var order in salesOrders.OrderByDescending(o => o.Date))
                    {
                        SalesOrders.Add(order);
                    }

                    // 360° Müşteri Zaman Çizelgesi (Timeline)
                    var allActivities = new System.Collections.Generic.List<CustomerActivity>();
                    allActivities.AddRange(manualActivities);

                    foreach (var i in interactions)
                    {
                        allActivities.Add(new CustomerActivity
                        {
                            CustomerId = _customerId,
                            Type = i.Channel == InteractionChannel.Email ? ActivityType.EmailSent : (i.Channel == InteractionChannel.InPerson ? ActivityType.VisitMade : ActivityType.CallMade),
                            Description = $"Görüşme ({i.Channel}): {i.Subject} - {i.Summary}",
                            CreatedDate = i.InteractionDate,
                            CreatedBy = string.IsNullOrWhiteSpace(i.CreatedByUserId) ? "İletişim Merkezi" : i.CreatedByUserId,
                            RelatedId = i.Id,
                            RelatedType = "CustomerInteraction"
                        });
                    }

                    if (_customer.ServiceJobs != null)
                    {
                        foreach (var job in _customer.ServiceJobs)
                        {
                            allActivities.Add(new CustomerActivity
                            {
                                CustomerId = _customerId,
                                Type = job.Status == JobStatus.Completed ? ActivityType.ServiceJobCompleted : ActivityType.ServiceJobCreated,
                                Description = $"Servis İşi #{job.Id} ({job.JobCategory}): {job.Description} - {job.Price:C2} [{job.Status}]",
                                CreatedDate = job.CreatedDate,
                                CreatedBy = "Teknik Servis",
                                RelatedId = job.Id,
                                RelatedType = "ServiceJob"
                            });
                        }
                    }

                    foreach (var order in salesOrders)
                    {
                        allActivities.Add(new CustomerActivity
                        {
                            CustomerId = _customerId,
                            Type = ActivityType.Sale,
                            Description = $"Satış #{order.OrderNumber}: {order.TotalAmount:C2} ({order.PaymentMethod}) [{order.Status}]",
                            CreatedDate = order.Date,
                            CreatedBy = "Satış",
                            RelatedId = order.Id,
                            RelatedType = "SalesOrder"
                        });
                    }

                    foreach (var quote in quotes)
                    {
                        allActivities.Add(new CustomerActivity
                        {
                            CustomerId = _customerId,
                            Type = ActivityType.Created,
                            Description = $"Teklif #{quote.QuoteNumber} ({quote.QuoteTitle}): {quote.GrandTotal:C2} [{quote.Status}]",
                            CreatedDate = quote.Date,
                            CreatedBy = "Teklif",
                            RelatedId = quote.Id,
                            RelatedType = "Quote"
                        });
                    }

                    Activities.Clear();
                    foreach (var activity in allActivities.OrderByDescending(a => a.CreatedDate).Take(100))
                    {
                        Activities.Add(activity);
                    }

                    // Hesaplamaları yap
                    CalculateTotals();
                });
            }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowError("Hata", $"Veri yükleme hatası: {ex.Message}");
                });
            }
            finally
            {
                if (generation == System.Threading.Volatile.Read(ref _loadGeneration))
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        _loadingService.Hide();
                    });
                }
            }
        }

        private void CalculateTotals()
        {
            // İşlem servisleri satış ve iadelerde bu alanı atomik olarak günceller.
            TotalSpent = _customer?.TotalSpent ?? 0m;

            // Pozitif bakiye = Müşteri Borçlu (Kırmızı)
            // Negatif bakiye = Müşteri Alacaklı (Yeşil)
            // Reconcile TotalSpent: sum of completed sales + completed service jobs
            decimal salesTotal = SalesOrders?.Where(s => s.Status != SalesOrderStatus.Cancelled).Sum(s => s.TotalAmount) ?? 0m;
            decimal jobsTotal = ServiceJobs?.Where(j => j.Status == JobStatus.Completed).Sum(j => j.TotalAmount) ?? 0m;
            decimal calculatedSpent = salesTotal + jobsTotal;
            if (calculatedSpent > 0) TotalSpent = calculatedSpent;

            // Reconcile Ledger: TotalDebt, TotalCredit, NetBalance (ters kayıtlar hariç)
            var activeTransactions = Transactions.Where(t => !t.IsReversed).ToList();
            TotalDebt = activeTransactions.Where(t => t.Type == TransactionType.Debt || t.Type == TransactionType.Refund).Sum(t => t.Amount);
            TotalCredit = activeTransactions.Where(t => t.Type == TransactionType.Payment || t.Type == TransactionType.CreditNote).Sum(t => t.Amount + t.DiscountAmount);
            NetBalance = FinancialCalculator.RoundMoney(TotalDebt - TotalCredit);
            TotalBalance = NetBalance;

            var nowUtc = DateTime.UtcNow;
            decimal notDue = 0m, ov0To30 = 0m, ov31To60 = 0m, ov61To90 = 0m, ov90Plus = 0m;
            foreach (var t in activeTransactions.Where(x => x.Type == TransactionType.Debt && x.RemainingAmount > 0m))
            {
                decimal openAmt = t.RemainingAmount;
                var due = t.DueDateUtc ?? t.Date;
                var overdueDays = (int)Math.Floor((nowUtc - due).TotalDays);
                if (overdueDays <= 0) notDue += openAmt;
                else if (overdueDays <= 30) ov0To30 += openAmt;
                else if (overdueDays <= 60) ov31To60 += openAmt;
                else if (overdueDays <= 90) ov61To90 += openAmt;
                else ov90Plus += openAmt;
            }

            NotDueYetAmount = FinancialCalculator.RoundMoney(notDue);
            Overdue0To30Amount = FinancialCalculator.RoundMoney(ov0To30);
            Overdue31To60Amount = FinancialCalculator.RoundMoney(ov31To60);
            Overdue61To90Amount = FinancialCalculator.RoundMoney(ov61To90);
            Overdue90PlusAmount = FinancialCalculator.RoundMoney(ov90Plus);

            UpcomingDueAmount = NotDueYetAmount;
            Overdue1To30Amount = Overdue0To30Amount;
            Overdue30PlusAmount = FinancialCalculator.RoundMoney(Overdue31To60Amount + Overdue61To90Amount + Overdue90PlusAmount);

            var lastPayment = activeTransactions
                .Where(t => t.Type == TransactionType.Payment)
                .OrderByDescending(t => t.Date)
                .FirstOrDefault();
            LastPaymentDateDisplay = lastPayment is not null
                ? lastPayment.Date.ToLocalTime().ToString("dd.MM.yyyy")
                : "Henüz yok";
        }

        public async Task RefreshLedgerSummaryAsync()
        {
            if (_customerLedgerService is null || _customerId <= 0) return;

            var res = await _customerLedgerService.GetCustomerLedgerSummaryAsync(_customerId).ConfigureAwait(false);
            if (res.IsFailure || res.Value is null) return;

            var summary = res.Value;
            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                NotDueYetAmount = summary.NotDueYetAmount;
                Overdue0To30Amount = summary.Overdue0To30Amount;
                Overdue31To60Amount = summary.Overdue31To60Amount;
                Overdue61To90Amount = summary.Overdue61To90Amount;
                Overdue90PlusAmount = summary.Overdue90PlusAmount;
                PortfolioInstrumentTotal = summary.PortfolioInstrumentTotal;
                TotalRiskExposure = summary.TotalRiskExposure;
                AdvanceCreditBalance = summary.AdvanceCreditBalance;

                UpcomingDueAmount = summary.NotDueYetAmount;
                Overdue1To30Amount = summary.Overdue0To30Amount;
                Overdue30PlusAmount = FinancialCalculator.RoundMoney(
                    summary.Overdue31To60Amount + summary.Overdue61To90Amount + summary.Overdue90PlusAmount);

                LastPaymentDateDisplay = summary.LastPaymentDateUtc.HasValue
                    ? summary.LastPaymentDateUtc.Value.ToLocalTime().ToString("dd.MM.yyyy")
                    : "Henüz yok";

                _latestOpenDebts = summary.OpenDebts;
                ActiveInstruments.Clear();
                foreach (var inst in summary.ActiveInstruments) ActiveInstruments.Add(inst);
                OnPropertyChanged(nameof(ActiveInstrumentsCount));
                OnPropertyChanged(nameof(HasNoActiveInstruments));
            });
        }

        private IReadOnlyList<OpenDebtSummaryDto> _latestOpenDebts = Array.Empty<OpenDebtSummaryDto>();
        public ObservableCollection<CustomerInstrumentDto> ActiveInstruments { get; } = new();
        public int ActiveInstrumentsCount => ActiveInstruments.Count;
        public bool HasNoActiveInstruments => ActiveInstruments.Count == 0;

        public bool CanReverseLedgerTransactions =>
            string.Equals(App.CurrentUser?.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(App.CurrentUser?.Role, "Manager", StringComparison.OrdinalIgnoreCase);

        private bool _isInstrumentsViewActive;
        public bool IsInstrumentsViewActive
        {
            get => _isInstrumentsViewActive;
            set
            {
                if (SetProperty(ref _isInstrumentsViewActive, value))
                    OnPropertyChanged(nameof(IsLedgerViewActive));
            }
        }
        public bool IsLedgerViewActive => !IsInstrumentsViewActive;

        [RelayCommand]
        private void ShowLedgerSubTab() => IsInstrumentsViewActive = false;

        [RelayCommand]
        private void ShowInstrumentsSubTab() => IsInstrumentsViewActive = true;

        // Satır İçi Storno (Ters Kayıt) Popover (0 Modal)
        [ObservableProperty] private bool _isStornoPopoverOpen;
        [ObservableProperty] private Transaction? _stornoTargetTransaction;
        [ObservableProperty] private string _stornoReason = string.Empty;

        [RelayCommand]
        private void OpenStornoPopover(Transaction? tx)
        {
            if (tx is null || tx.IsReversed) return;
            if (!CanReverseLedgerTransactions)
            {
                _toastService.ShowWarning("Yetki", "Ters kayıt (storno) işlemi yalnızca Yönetici yetkisiyle yapılabilir.");
                return;
            }
            StornoTargetTransaction = tx;
            StornoReason = string.Empty;
            IsStornoPopoverOpen = true;
        }

        [RelayCommand]
        private void CancelStornoPopover()
        {
            IsStornoPopoverOpen = false;
            StornoTargetTransaction = null;
            StornoReason = string.Empty;
        }

        [RelayCommand]
        private async Task ConfirmStornoAsync()
        {
            if (_customerLedgerService is null || StornoTargetTransaction is null) return;
            if (string.IsNullOrWhiteSpace(StornoReason) || StornoReason.Trim().Length < 5)
            {
                _toastService.ShowWarning("Uyarı", "Ters kayıt gerekçesi en az 5 karakter olmalıdır.");
                return;
            }

            var res = await _customerLedgerService.ReverseTransactionAsync(
                StornoTargetTransaction.Id,
                StornoReason.Trim(),
                App.CurrentUser?.Username ?? "Sistem");

            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            IsStornoPopoverOpen = false;
            StornoTargetTransaction = null;
            StornoReason = string.Empty;
            await LoadCustomerDataAsync();
            await RefreshLedgerSummaryAsync();
            _toastService.ShowSuccess("Ters kayıt (storno) işlendi; cari bakiye ve mahsuplar güncellendi.");
        }

        // Çek / Senet Durum Geçişleri
        [RelayCommand]
        private async Task DepositInstrumentAsync(CustomerInstrumentDto? inst) =>
            await TransitionInstrumentCoreAsync(inst, PaymentInstrumentStatus.Deposited, "Bankaya tahsile verildi");

        [RelayCommand]
        private async Task ClearInstrumentAsync(CustomerInstrumentDto? inst) =>
            await TransitionInstrumentCoreAsync(inst, PaymentInstrumentStatus.Cleared, "Tahsil edildi ve kasaya aktarıldı");

        [RelayCommand]
        private async Task BounceInstrumentAsync(CustomerInstrumentDto? inst)
        {
            if (inst is null) return;
            if (_dialogService is not null)
            {
                var ok = await _dialogService.ShowConfirmationAsync(
                    $"{inst.InstrumentTypeDisplay} #{inst.DocumentNumber} ({inst.Amount:N2} ₺) karşılıksız olarak işaretlenecek ve müşteri borcu geri yüklenecek. Devam edilsin mi?",
                    "Karşılıksız Evrak Onayı");
                if (!ok) return;
            }
            await TransitionInstrumentCoreAsync(inst, PaymentInstrumentStatus.Bounced, "Karşılıksız çıktı");
        }

        private async Task TransitionInstrumentCoreAsync(CustomerInstrumentDto? inst, string newStatus, string note)
        {
            if (inst is null || _customerLedgerService is null) return;
            var res = await _customerLedgerService.TransitionInstrumentStatusAsync(
                inst.Id,
                newStatus,
                note,
                App.CurrentUser?.Username ?? "Sistem");
            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            await LoadCustomerDataAsync();
            await RefreshLedgerSummaryAsync();
            _toastService.ShowSuccess($"{inst.InstrumentTypeDisplay} #{inst.DocumentNumber}: {PaymentInstrumentStatus.GetDisplayName(newStatus)}");
        }

        // Dekont DMS 1-Tık Aç
        [RelayCommand]
        private async Task OpenTransactionReceiptAsync(Transaction? tx)
        {
            if (tx?.ReceiptDocumentId is null || _customerDocumentService is null)
            {
                _toastService.ShowInfo("Bu harekete bağlı dekont bulunmuyor.");
                return;
            }

            var docRes = await _customerDocumentService.GetByIdAsync(tx.ReceiptDocumentId.Value);
            if (docRes.IsFailure || docRes.Value is null)
            {
                _toastService.ShowWarning("Uyarı", "Dekont kaydı DMS'te bulunamadı.");
                return;
            }

            var fullPath = _customerDocumentService.ResolveFullPath(docRes.Value.RelativePath);
            if (string.IsNullOrWhiteSpace(fullPath) || !System.IO.File.Exists(fullPath))
            {
                _toastService.ShowWarning("Uyarı", "Dekont dosyası diskte bulunamadı.");
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(fullPath) { UseShellExecute = true });
        }

        // 1-Tık Ödeme Sözü Al (CustomerNotes -> Dashboard & Ajanda)
        [ObservableProperty] private bool _isPromiseToPayOpen;
        [ObservableProperty] private DateTime _promiseDate = DateTime.Today.AddDays(3);
        [ObservableProperty] private decimal _promiseAmount;
        [ObservableProperty] private string _promiseNote = string.Empty;

        [RelayCommand]
        private void TogglePromiseToPay()
        {
            if (!IsPromiseToPayOpen)
            {
                PromiseDate = DateTime.Today.AddDays(3);
                PromiseAmount = TotalBalance > 0m ? TotalBalance : 0m;
                PromiseNote = string.Empty;
            }
            IsPromiseToPayOpen = !IsPromiseToPayOpen;
        }

        [RelayCommand]
        private async Task SavePromiseToPayAsync()
        {
            if (_customerNoteService is null || _customerId <= 0)
            {
                _toastService.ShowError("Hata", "Müşteri not servisi başlatılamadı.");
                return;
            }

            var promisedUtc = DateTime.SpecifyKind(PromiseDate.Date.AddHours(10), DateTimeKind.Local).ToUniversalTime();
            var amountText = PromiseAmount > 0m ? $"{PromiseAmount:N2} ₺" : "Belirtilmedi";
            var content = string.IsNullOrWhiteSpace(PromiseNote)
                ? $"Müşteri {PromiseDate:dd.MM.yyyy} tarihinde {amountText} tutarında ödeme sözü verdi."
                : $"Ödeme sözü ({PromiseDate:dd.MM.yyyy} · {amountText}): {PromiseNote.Trim()}";

            var res = await _customerNoteService.CreateNoteAsync(new CustomerNoteCreateRequest
            {
                CustomerId = _customerId,
                Category = CustomerNoteCategory.Finance,
                Title = $"Ödeme Sözü ({amountText})",
                Content = content,
                Tags = "#odeme-sozu",
                IsPinned = false,
                FollowUpAtUtc = promisedUtc,
                CreatedBy = App.CurrentUser?.Username ?? "Sistem"
            });

            if (res.IsFailure)
            {
                _toastService.ShowError("Hata", res.Error);
                return;
            }

            IsPromiseToPayOpen = false;
            PromiseNote = string.Empty;
            if (NotesTab is not null)
                await NotesTab.ReloadNotesAsync();
            _toastService.ShowSuccess("Ödeme sözü kaydedildi ve Yönetici Ajandası / Dashboard hatırlatmalarına eklendi.");
        }

        [ObservableProperty] private decimal _notDueYetAmount;
        [ObservableProperty] private decimal _overdue0To30Amount;
        [ObservableProperty] private decimal _overdue31To60Amount;
        [ObservableProperty] private decimal _overdue61To90Amount;
        [ObservableProperty] private decimal _overdue90PlusAmount;
        [ObservableProperty] private decimal _portfolioInstrumentTotal;
        [ObservableProperty] private decimal _totalRiskExposure;
        [ObservableProperty] private decimal _advanceCreditBalance;

        [ObservableProperty]
        private decimal _upcomingDueAmount;

        [ObservableProperty]
        private decimal _overdue1To30Amount;

        [ObservableProperty]
        private decimal _overdue30PlusAmount;

        [ObservableProperty]
        private string _lastPaymentDateDisplay = "Henüz yok";

        [RelayCommand]
        private async Task OpenTransactionWorkOrderAsync(Transaction? tx)
        {
            if (tx is null) return;
            int? jobId = tx.ServiceJobId;
            if (!jobId.HasValue && !string.IsNullOrWhiteSpace(tx.Description))
            {
                var match = System.Text.RegularExpressions.Regex.Match(tx.Description, @"#(\d+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, out var parsed))
                {
                    jobId = parsed;
                }
            }

            if (!jobId.HasValue)
            {
                _toastService.ShowInfo("Bu cari hareket doğrudan bir iş emrine bağlı değil.");
                return;
            }

            if (_serviceJobReadService is null || _serviceJobCommandService is null || _pdfService is null || _dialogService is null)
            {
                _toastService.ShowWarning("İş emri çalışma alanı servisi hazır değil.");
                return;
            }

            var windowKey = $"WorkOrder:{jobId.Value}";
            if (WorkstationWindowRegistry.TryActivate(windowKey)) return;

            try
            {
                var rowRes = await _serviceJobReadService.GetRowByIdAsync(jobId.Value);
                if (rowRes.IsFailure || rowRes.Value is null)
                {
                    _toastService.ShowError(rowRes.IsFailure ? rowRes.Error : $"İş emri #{jobId.Value} bulunamadı.");
                    return;
                }

                var workspaceVm = new WorkOrderWorkspaceViewModel(
                    rowRes.Value,
                    _serviceJobReadService,
                    _serviceJobCommandService,
                    _pdfService,
                    _dialogService,
                    _toastService,
                    null,
                    _intelligenceService);

                if (!await workspaceVm.InitializeAsync())
                {
                    _toastService.ShowError("İş emri çalışma alanı yüklenemedi.");
                    return;
                }

                var win = new Views.WorkOrderWorkspaceWindow(workspaceVm);
                WorkstationWindowRegistry.Register(windowKey, win);
                win.Closed += (_, _) => LoadCustomerDataAsync().SafeFireAndForget("CustomerDetailViewModel.RefreshAfterWorkspaceClose");
                win.Show();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Cari hareketten iş emri çalışma alanı açılamadı. JobId={JobId}", jobId.Value);
                _toastService.ShowError($"İş emri açılamadı: {ex.GetBaseException().Message}");
            }
        }

        [RelayCommand]
        private Task RecordPartialPaymentAsync(Transaction? debtTx)
        {
            if (debtTx is null || debtTx.Type != TransactionType.Debt || debtTx.IsReversed)
                return Task.CompletedTask;

            if (FinanceDrawer is not null)
            {
                var criticalRisk = FinancialCalculator.RoundMoney(Overdue61To90Amount + Overdue90PlusAmount);
                FinanceDrawer.OpenForCollection(
                    _customerId,
                    FullName,
                    _customer?.PhoneNumber ?? PhoneNumber,
                    TotalBalance,
                    criticalRisk,
                    _latestOpenDebts,
                    preselectedDebtId: debtTx.Id);
            }
            return Task.CompletedTask;
        }

        [RelayCommand]
        private async Task SendWhatsAppStatement()
        {
            if (_customer is null) return;
            try
            {
                // İlişkili iş emri malzeme/hizmet ve satış kalemlerini tek sorguda yükle
                var orderedTx = Transactions.OrderBy(t => t.Date).ThenBy(t => t.Id).ToList();
                var jobIds = orderedTx.Where(t => t.ServiceJobId.HasValue).Select(t => t.ServiceJobId!.Value).Distinct().ToList();
                var saleIds = orderedTx.Where(t => t.SalesOrderId.HasValue).Select(t => t.SalesOrderId!.Value).Distinct().ToList();

                var jobLinesMap = new Dictionary<int, List<string>>();
                var saleLinesMap = new Dictionary<int, List<string>>();

                if (jobIds.Count > 0 || saleIds.Count > 0)
                {
                    await using var ctx = await _dbContextFactory.CreateDbContextAsync();
                    if (jobIds.Count > 0)
                    {
                        var jobItems = await ctx.ServiceJobItems
                            .AsNoTracking()
                            .Include(i => i.Product)
                            .Where(i => i.ServiceJobId.HasValue && jobIds.Contains(i.ServiceJobId.Value))
                            .ToListAsync();

                        foreach (var grp in jobItems.GroupBy(i => i.ServiceJobId!.Value))
                        {
                            jobLinesMap[grp.Key] = grp.Select(i =>
                            {
                                var name = i.Product?.ProductName ?? "Malzeme/Hizmet";
                                var lineTotal = FinancialCalculator.RoundMoney(i.QuantityUsed * i.UnitPrice);
                                return $"   - {name} x{i.QuantityUsed:N0} = {lineTotal:N2} ₺";
                            }).ToList();
                        }
                    }

                    if (saleIds.Count > 0)
                    {
                        var saleOrders = await ctx.SalesOrders
                            .AsNoTracking()
                            .Include(s => s.Items)
                            .Where(s => saleIds.Contains(s.Id))
                            .ToListAsync();

                        foreach (var so in saleOrders)
                        {
                            saleLinesMap[so.Id] = so.Items.Select(i =>
                                $"   - {i.ProductName} x{i.Quantity:N0} = {i.LineTotal:N2} ₺").ToList();
                        }
                    }
                }

                var companyName = string.IsNullOrWhiteSpace(Settings.AppSettings.CompanyName)
                    ? "KAMATEK GÜVENLİK & TEKNOLOJİ"
                    : Settings.AppSettings.CompanyName.Trim();

                var headerSb = new System.Text.StringBuilder();
                headerSb.AppendLine($"*{companyName} — CARİ HESAP EKSTRESİ*");
                headerSb.AppendLine($"Müşteri: {_customer.FullName}");
                headerSb.AppendLine($"Ekstre Tarihi: {DateTime.Now:dd.MM.yyyy}");
                headerSb.AppendLine("────────────────────────");
                headerSb.AppendLine($"Toplam Borç: {TotalDebt:N2} ₺");
                headerSb.AppendLine($"Toplam Tahsilat: {TotalCredit:N2} ₺");
                headerSb.AppendLine($"*KALAN GÜNCEL BAKİYE: {NetBalance:N2} ₺*");
                var totalOverdue = FinancialCalculator.RoundMoney(Overdue30PlusAmount + Overdue1To30Amount);
                if (totalOverdue > 0)
                {
                    headerSb.AppendLine($"Vadesi Geçen: {totalOverdue:N2} ₺");
                }
                headerSb.AppendLine("────────────────────────");

                // Kronolojik hareketler (eskiden yeniye) + yürüyen bakiye
                var txBlocks = new List<string>(orderedTx.Count);
                decimal runningBalance = 0m;
                foreach (var tx in orderedTx)
                {
                    bool isDebt = tx.Type == TransactionType.Debt || tx.Type == TransactionType.Refund;
                    runningBalance = FinancialCalculator.RoundMoney(runningBalance + (isDebt ? tx.Amount : -tx.Amount));

                    var block = new System.Text.StringBuilder();
                    var typeLabel = isDebt ? $"BORÇ (+{tx.Amount:N2} ₺)" : $"TAHSİLAT (-{tx.Amount:N2} ₺)";
                    var refText = tx.ServiceJobId.HasValue
                        ? $"İş Emri #{tx.ServiceJobId.Value}"
                        : tx.SalesOrderId.HasValue
                            ? $"Satış #{tx.SalesOrderId.Value}"
                            : !string.IsNullOrWhiteSpace(tx.InvoiceNo)
                                ? $"Belge {tx.InvoiceNo}"
                                : tx.Description;

                    block.AppendLine($"• {tx.Date.ToLocalTime():dd.MM.yyyy} | {typeLabel} | {refText}");

                    if (isDebt)
                    {
                        if (tx.ServiceJobId.HasValue && jobLinesMap.TryGetValue(tx.ServiceJobId.Value, out var jLines))
                        {
                            foreach (var l in jLines) block.AppendLine(l);
                        }
                        else if (tx.SalesOrderId.HasValue && saleLinesMap.TryGetValue(tx.SalesOrderId.Value, out var sLines))
                        {
                            foreach (var l in sLines) block.AppendLine(l);
                        }
                        else if (!string.IsNullOrWhiteSpace(tx.Description) && tx.Description != refText)
                        {
                            block.AppendLine($"   - {tx.Description}");
                        }

                        if (tx.DueDateUtc.HasValue)
                        {
                            block.AppendLine($"   Vade: {tx.DueDateUtc.Value.ToLocalTime():dd.MM.yyyy}");
                        }
                    }
                    else
                    {
                        var methodLabel = tx.PaymentMethod switch
                        {
                            PaymentMethod.Cash => "Nakit",
                            PaymentMethod.CreditCard => "Kredi Kartı",
                            PaymentMethod.BankTransfer => "Havale / EFT",
                            PaymentMethod.Check => "Çek",
                            _ => tx.PaymentMethod?.ToString() ?? "Tahsilat"
                        };
                        var notePart = !string.IsNullOrWhiteSpace(tx.DetailedNote) ? $" — {tx.DetailedNote.Trim()}" : string.Empty;
                        block.AppendLine($"   Ödeme: {methodLabel}{notePart}");
                    }

                    block.AppendLine($"   Bakiye: {runningBalance:N2} ₺");
                    txBlocks.Add(block.ToString().TrimEnd());
                }

                var fullSb = new System.Text.StringBuilder();
                fullSb.Append(headerSb);
                if (txBlocks.Count > 0)
                {
                    fullSb.AppendLine("*HESAP HAREKETLERİ*");
                    foreach (var b in txBlocks) fullSb.AppendLine(b);
                }
                else
                {
                    fullSb.AppendLine("Hesap hareketi bulunmamaktadır.");
                }
                fullSb.Append("Bilginize sunar, iyi çalışmalar dileriz.");

                var fullMessage = fullSb.ToString();
                Clipboard.SetText(fullMessage);

                var cleanPhone = new string((_customer.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
                if (cleanPhone.StartsWith("0") && cleanPhone.Length == 11)
                    cleanPhone = "90" + cleanPhone[1..];
                else if (cleanPhone.Length == 10 && cleanPhone.StartsWith("5"))
                    cleanPhone = "90" + cleanPhone;

                const int MaxEncodedUrlLength = 1800;
                bool wasTruncatedForUrl = false;
                string urlMessage = fullMessage;

                if (Uri.EscapeDataString(fullMessage).Length > MaxEncodedUrlLength)
                {
                    wasTruncatedForUrl = true;
                    const string clipNotice = "\n…\nTam döküm panoya kopyalandı, WhatsApp'ta Ctrl+V ile yapıştırabilirsiniz.";
                    var recentSelected = new List<string>();
                    for (int i = txBlocks.Count - 1; i >= 0; i--)
                    {
                        var candidateList = new List<string>(recentSelected.Count + 1) { txBlocks[i] };
                        candidateList.AddRange(recentSelected);
                        var candidate = headerSb + "*SON HAREKETLER*\n" + string.Join("\n", candidateList) + clipNotice;
                        if (Uri.EscapeDataString(candidate).Length <= MaxEncodedUrlLength)
                        {
                            recentSelected = candidateList;
                        }
                        else
                        {
                            break;
                        }
                    }

                    urlMessage = recentSelected.Count > 0
                        ? headerSb + "*SON HAREKETLER*\n" + string.Join("\n", recentSelected) + clipNotice
                        : headerSb + clipNotice.TrimStart();
                }

                var encoded = Uri.EscapeDataString(urlMessage);
                var url = string.IsNullOrEmpty(cleanPhone)
                    ? $"https://wa.me/?text={encoded}"
                    : $"https://wa.me/{cleanPhone}?text={encoded}";

                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });

                if (wasTruncatedForUrl)
                {
                    _toastService.ShowInfo("Tam döküm panoya kopyalandı, WhatsApp'ta Ctrl+V ile yapıştırabilirsiniz.");
                }
                else
                {
                    _toastService.ShowSuccess("Detaylı cari ekstre WhatsApp'a aktarıldı ve panoya kopyalandı.");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "WhatsApp ekstre gönderilemedi. CustomerId={CustomerId}", _customerId);
                _toastService.ShowError($"WhatsApp açılamadı: {ex.GetBaseException().Message}");
            }
        }

        [RelayCommand]
        private void AddPayment()
        {
            if (FinanceDrawer is null) return;
            var criticalRisk = FinancialCalculator.RoundMoney(Overdue61To90Amount + Overdue90PlusAmount);
            FinanceDrawer.OpenForCollection(
                _customerId,
                FullName,
                _customer?.PhoneNumber ?? PhoneNumber,
                TotalBalance,
                criticalRisk,
                _latestOpenDebts);
        }

        [RelayCommand]
        private void AddDebt()
        {
            if (FinanceDrawer is null) return;
            var criticalRisk = FinancialCalculator.RoundMoney(Overdue61To90Amount + Overdue90PlusAmount);
            FinanceDrawer.OpenForDebt(
                _customerId,
                FullName,
                _customer?.PhoneNumber ?? PhoneNumber,
                TotalBalance,
                criticalRisk,
                ServiceJobs);
        }

        private async Task AddTransactionAsync(TransactionType type)
        {
            if (_customerId <= 0) return;

            if (_dialogService == null)
            {
                _toastService.ShowError("Hata", "Diyalog servisi kullanılamıyor.");
                return;
            }

            string title = type == TransactionType.Payment ? "Tahsilat Al" : "Borç Ekle";
            string amountPrompt = type == TransactionType.Payment
                ? "Tahsilat tutarını giriniz (₺) (isteğe bağlı 'Tutar - Açıklama'):"
                : "Borç tutarını giriniz (₺) (isteğe bağlı 'Tutar - Açıklama'):";

            var input = await _dialogService.ShowInputAsync(amountPrompt, title);
            if (string.IsNullOrWhiteSpace(input)) return;

            decimal amount = 0m;
            string defaultDescription = type == TransactionType.Payment ? "Tahsilat" : "Borç Yansıtma";
            string description = defaultDescription;
            bool hasInlineDescription = false;

            string amountPart = input.Trim();
            if (input.Contains('-'))
            {
                var parts = input.Split('-', 2);
                amountPart = parts[0].Trim();
                if (!string.IsNullOrWhiteSpace(parts[1]))
                {
                    description = parts[1].Trim();
                    hasInlineDescription = true;
                }
            }

            var trCulture = new System.Globalization.CultureInfo("tr-TR");
            if (!decimal.TryParse(amountPart, System.Globalization.NumberStyles.Number, trCulture, out amount) &&
                !decimal.TryParse(amountPart, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out amount))
            {
                amount = 0m;
            }

            if (amount <= 0m)
            {
                _toastService.ShowWarning("Uyarı", "Geçerli ve sıfırdan büyük bir tutar giriniz.");
                return;
            }

            if (!hasInlineDescription)
            {
                var descInput = await _dialogService.ShowInputAsync(
                    "İşlem açıklaması giriniz:",
                    $"{title} — Açıklama",
                    defaultDescription);
                if (!string.IsNullOrWhiteSpace(descInput))
                {
                    description = descInput.Trim();
                }
            }

            if (_customerLedgerService is null)
            {
                _toastService.ShowError("Hata", "Cari hesap servisi başlatılamadı.");
                return;
            }

            try
            {
                var roundedAmount = FinancialCalculator.RoundMoney(amount);
                var actor = App.CurrentUser?.Username ?? "Sistem";

                if (type == TransactionType.Payment)
                {
                    var payRes = await _customerLedgerService.RecordCollectionAsync(new RecordCollectionRequest
                    {
                        CustomerId = _customerId,
                        Lines = new[]
                        {
                            new CollectionLineInput
                            {
                                PaymentMethodCode = "Cash",
                                Amount = roundedAmount
                            }
                        },
                        AllocationMode = LedgerAllocationMode.AutoFifo,
                        Description = description,
                        PerformedBy = actor
                    }).ConfigureAwait(false);

                    if (payRes.IsFailure)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                            _toastService.ShowError("Hata", payRes.Error));
                        return;
                    }
                }
                else
                {
                    var debtRes = await _customerLedgerService.AddDebtOrInstallmentPlanAsync(new CreateDebtRequest
                    {
                        CustomerId = _customerId,
                        TotalAmount = roundedAmount,
                        DueDateUtc = DateTime.UtcNow.AddDays(15),
                        Description = description,
                        InstallmentCount = 1,
                        PerformedBy = actor
                    }).ConfigureAwait(false);

                    if (debtRes.IsFailure)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                            _toastService.ShowError("Hata", debtRes.Error));
                        return;
                    }
                }

                await LoadCustomerDataAsync();
                await RefreshLedgerSummaryAsync();
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowSuccess(
                        title,
                        $"{roundedAmount:N2} ₺ tutarında {(type == TransactionType.Payment ? "tahsilat" : "borç")} kaydedildi.");
                });
            }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowError("Hata", $"İşlem eklenirken hata: {ex.Message}");
                });
            }
        }

        private bool CanSaveCustomer()
        {
            return !string.IsNullOrWhiteSpace(FullName) &&
                   !string.IsNullOrWhiteSpace(_phoneNumber) &&
                   (CustomerType != CustomerType.Corporate || !string.IsNullOrWhiteSpace(CompanyName));
        }

        [RelayCommand(CanExecute = nameof(CanSaveCustomer))]
        private async Task SaveCustomerAsync()
        {
            if (_customerId <= 0) return;

            try
            {
                string? cleanTc = CustomerType == CustomerType.Individual && !string.IsNullOrWhiteSpace(_tcKimlikNo) ? _tcKimlikNo.Trim() : null;
                string? cleanTax = CustomerType == CustomerType.Corporate && !string.IsNullOrWhiteSpace(_taxNumber) ? _taxNumber.Trim() : null;

                // Ortak Müşteri Doğrulayıcı (QuickCustomerAdd, CustomerAdd, CustomerDetail tek kuralda birleşik)
                string? validationError = CustomerValidationHelper.ValidateCustomerInput(
                    CustomerType,
                    FullName,
                    _phoneNumber,
                    _email,
                    CompanyName,
                    cleanTc,
                    cleanTax,
                    requirePhone: CanViewContactData);

                if (validationError != null)
                {
                    _toastService.ShowError("Hata", validationError);
                    return;
                }

                string normPhone = CustomerValidationHelper.NormalizePhoneNumber(_phoneNumber);

                if (_customerAppService == null)
                {
                    _toastService.ShowError("Hata", "Müşteri servisi başlatılamadı.");
                    return;
                }

                var dto = new KamatekCrm.ApplicationCore.DTOs.Customers.CustomerCreateUpdateDto
                {
                    Id = _customerId,
                    CustomerCode = _customer?.CustomerCode ?? string.Empty,
                    FullName = FullName,
                    PhoneNumber = normPhone,
                    Email = _email,
                    City = _city,
                    District = _district,
                    Neighborhood = _neighborhood,
                    Street = _street,
                    BuildingNo = _buildingNo,
                    ApartmentNo = _apartmentNo,
                    Notes = CustomerNotes,
                    Type = CustomerType,
                    TcKimlikNo = cleanTc,
                    CompanyName = CompanyName,
                    TaxNumber = cleanTax,
                    TaxOffice = TaxOffice,
                    Segment = Segment,
                    Tags = Tags,
                    BirthDate = _customer?.BirthDate,
                    Latitude = _customer?.Latitude,
                    Longitude = _customer?.Longitude,
                    ExpectedRowVersion = _loadedRowVersion,
                    PerformedBy = App.CurrentUser?.Username ?? "Sistem"
                };

                var updateResult = await _customerAppService.UpdateAsync(dto);
                if (updateResult.IsFailure)
                {
                    _toastService.ShowError("Kaydetme Engellendi", updateResult.Error);
                    return;
                }

                // İkinci ardışık kayıtta sahte eşzamanlılık hatasını önlemek için güncel xmin'i sakla
                _loadedRowVersion = updateResult.Value;
                _phoneNumber = normPhone;

                if (_customer != null)
                {
                    _customer.FullName = FullName;
                    _customer.PhoneNumber = _phoneNumber;
                    _customer.Email = _email;
                    _customer.City = _city;
                    _customer.District = _district;
                    _customer.Neighborhood = _neighborhood;
                    _customer.Street = _street;
                    _customer.BuildingNo = _buildingNo;
                    _customer.ApartmentNo = _apartmentNo;
                    _customer.Notes = CustomerNotes;
                    _customer.Type = CustomerType;
                    _customer.TcKimlikNo = cleanTc;
                    _customer.CompanyName = CompanyName;
                    _customer.TaxNumber = cleanTax;
                    _customer.TaxOffice = TaxOffice;
                    _customer.Segment = Segment;
                    _customer.Tags = Tags;
                }

                _suppressSelfRefresh = true;
                try
                {
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Customer", _customerId));
                }
                finally
                {
                    _suppressSelfRefresh = false;
                }

                _toastService.ShowSuccess("Müşteri bilgileri başarıyla güncellendi!");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Kaydetme hatası: {ex.Message}");
            }
        }

        [RelayCommand]
        private void NavigateBack()
        {
            // CustomersViewModel'e geri dön (DI üzerinden yeniden oluşturulur ve veri yüklenir)
            _navigationService.NavigateTo<CustomersViewModel>();
        }

        [RelayCommand]
        private async Task CreateNewServiceJobAsync()
        {
            if (_customer == null) return;

            var serviceJobVm = App.ServiceProvider.GetService<ServiceJobViewModel>();
            if (serviceJobVm == null) return;

            await serviceJobVm.InitializeForCreateAsync();
            serviceJobVm.SetInitialCustomer(_customer);

            var tabLauncher = App.ServiceProvider.GetService<IWorkspaceTabLauncher>();
            if (tabLauncher != null)
            {
                tabLauncher.OpenNewServiceJobTab(serviceJobVm, $"Yeni İş Emri — {_customer.FullName}", () =>
                    LoadCustomerDataAsync().SafeFireAndForget("CustomerDetailViewModel.RefreshAfterNewJob"));
                return;
            }

            var window = new NewServiceJobWindow(serviceJobVm)
            {
                Owner = null,
                Topmost = false,
                ShowInTaskbar = true
            };
            WorkstationWindowRegistry.Register($"NewServiceJob:{_customer.Id}:{Guid.NewGuid():N}", window);
            window.Closed += (_, _) =>
                LoadCustomerDataAsync().SafeFireAndForget("CustomerDetailViewModel.RefreshAfterNewJobWindow");
            window.Show();
        }

        [RelayCommand]
        private async Task AddNote()
        {
            var note = NewTimelineNote?.Trim();
            if (string.IsNullOrWhiteSpace(note))
            {
                _toastService.ShowWarning("Uyarı", "Lütfen bir not girin!");
                return;
            }

            if (_customerNoteService is null)
            {
                _toastService.ShowError("Hata", "Müşteri not servisi başlatılamadı.");
                return;
            }

            try
            {
                var actor = App.CurrentUser?.Username ?? "Kullanıcı";
                var result = await _customerNoteService.CreateNoteAsync(new CustomerNoteCreateRequest
                {
                    CustomerId = _customerId,
                    Category = CustomerNoteCategory.General,
                    Content = note,
                    CreatedBy = actor
                }).ConfigureAwait(false);

                if (result.IsFailure || result.Value is null)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        _toastService.ShowError("Hata", result.Error);
                    });
                    return;
                }

                var created = result.Value;
                var activityPreview = new CustomerActivity
                {
                    CustomerId = _customerId,
                    Type = ActivityType.NoteAdded,
                    Description = created.Content,
                    CreatedDate = created.CreatedAtUtc,
                    CreatedBy = created.CreatedBy
                };

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Activities.Insert(0, activityPreview);
                    NewTimelineNote = string.Empty;
                    _toastService.ShowSuccess("Not başarıyla eklendi!");
                });
            }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowError("Hata", $"Not ekleme hatası: {ex.Message}");
                });
            }
        }

        [RelayCommand(CanExecute = nameof(CanSaveTags))]
        private async Task SaveTags()
        {
            if (_customerId <= 0) return;

            try
            {
                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var activity = new CustomerActivity
                {
                    CustomerId = _customerId,
                    Type = ActivityType.TagAdded,
                    Description = $"Etiketler güncellendi: {Tags}",
                    CreatedDate = DateTime.UtcNow,
                    CreatedBy = "Kullanıcı"
                };

                await using (context.ConfigureAwait(false))
                {
                    var customerInDb = await context.Customers.FindAsync(_customerId).ConfigureAwait(false);
                    if (customerInDb != null)
                    {
                        customerInDb.Tags = Tags;
                        customerInDb.LastInteractionDate = DateTime.UtcNow;
                    }

                    context.CustomerActivities.Add(activity);
                    await context.SaveChangesAsync().ConfigureAwait(false);
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Activities.Insert(0, activity);
                    _toastService.ShowSuccess("Etiketler kaydedildi!");
                });
            }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowError("Hata", $"Etiket kaydetme hatası: {ex.Message}");
                });
            }
        }

        [RelayCommand(CanExecute = nameof(CanSaveSegment))]
        private async Task SaveSegment()
        {
            if (_customerId <= 0) return;

            try
            {
                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    var customerInDb = await context.Customers.FindAsync(_customerId).ConfigureAwait(false);
                    if (customerInDb != null)
                    {
                        customerInDb.Segment = Segment;
                        customerInDb.LastInteractionDate = DateTime.UtcNow;
                        await context.SaveChangesAsync().ConfigureAwait(false);
                    }
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowSuccess($"Müşteri segmenti '{Segment}' olarak güncellendi!");
                });
            }
            catch (Exception ex)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _toastService.ShowError("Hata", $"Segment güncelleme hatası: {ex.Message}");
                });
            }
        }

        [RelayCommand]
        private async Task ExportAccountStatementPdfAsync()
        {
            if (_customer == null)
            {
                _toastService.ShowError("Hata", "Müşteri verisi bulunamadı.");
                return;
            }

            if (_pdfService == null)
            {
                _toastService.ShowError("Hata", "PDF servisi başlatılamadı.");
                return;
            }

            try
            {
                var cleanName = string.Join("_", _customer.FullName.Split(System.IO.Path.GetInvalidFileNameChars()));
                var defaultFileName = $"CariEkstre_{cleanName}_{DateTime.Now:yyyyMMdd}.pdf";
                string? targetPath = _dialogService is not null
                    ? await _dialogService.ShowSaveFileDialogAsync(
                        "Cari Hesap Ekstresini Kaydet",
                        "PDF Dosyası (*.pdf)|*.pdf",
                        defaultFileName)
                    : System.IO.Path.Combine(System.IO.Path.GetTempPath(), defaultFileName);

                if (!string.IsNullOrWhiteSpace(targetPath))
                {
                    await Task.Run(() =>
                    {
                        _pdfService.GenerateCustomerStatement(_customer, Transactions.ToList(), TotalBalance, targetPath);
                    });

                    var archived = false;
                    if (_customerDocumentService is not null && _customer.Id > 0)
                    {
                        var archiveResult = await _customerDocumentService.UploadFromFileAsync(
                            new CustomerDocumentUploadRequest
                            {
                                CustomerId = _customer.Id,
                                Category = CustomerDocumentCategory.InvoiceReceipt,
                                Title = $"Cari Hesap Ekstresi ({DateTime.Now:dd.MM.yyyy})",
                                Tags = "#ekstre,#cari",
                                SourceModule = "CustomerDetail",
                                SourceEntityType = "Customer",
                                SourceEntityId = _customer.Id
                            },
                            targetPath);
                        archived = archiveResult.IsSuccess;
                    }

                    _toastService.ShowSuccess(archived
                        ? "PDF oluşturuldu ve müşteri belgelerine arşivlendi"
                        : "Cari ekstre PDF olarak oluşturuldu.");

                    try
                    {
                        new System.Diagnostics.Process
                        {
                            StartInfo = new System.Diagnostics.ProcessStartInfo(targetPath) { UseShellExecute = true }
                        }.Start();
                    }
                    catch (Exception catchEx) { Serilog.Log.Debug(catchEx, "İşlem sırasında beklenen/ikincil hata yakalandı: {Source}", "CustomerDetailViewModel.cs"); }
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError("PDF Hatası", $"Ekstre oluşturulurken hata: {ex.Message}");
            }
        }

        #endregion
    }
}
