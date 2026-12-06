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
    public partial class CustomerDetailViewModel : ViewModelBase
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

        private int _customerId;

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
            IWorkOrderIntelligenceService? intelligenceService = null)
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

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_customerId > 0 && evt.Scope is "ServiceJob" or "CustomerLedger")
            {
                Application.Current?.Dispatcher.InvokeAsync(async () =>
                {
                    await LoadCustomerDataAsync();
                });
            }
        }

        private void OnInteractionChanged(CustomerInteractionChangedEvent evt)
        {
            if (_customerId > 0 && evt.CustomerId == _customerId)
            {
                Application.Current?.Dispatcher.InvokeAsync(async () =>
                {
                    await LoadCustomerDataAsync();
                });
            }
        }

        public void Initialize(int customerId)
        {
            InitializeAsync(customerId).SafeFireAndForget("CustomerDetailViewModel.InitializeAsync");
        }

        public async Task InitializeAsync(int customerId)
        {
            _customerId = customerId;
            await LoadCustomerDataAsync();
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
            try
            {
                _loadingService.Show("Müşteri profili yükleniyor...");

                Customer? customer = null;
                List<SalesOrder> salesOrders = new();
                List<CustomerActivity> manualActivities = new();
                List<CustomerInteraction> interactions = new();
                List<Quote> quotes = new();

                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                await using (context.ConfigureAwait(false))
                {
                    // EF Core AsSplitQuery ile ilişkili verileri thread-safe asenkron yükle
                    customer = await context.Customers.AsNoTracking()
                        .Include(c => c.ServiceJobs)
                        .Include(c => c.Transactions)
                            .ThenInclude(t => t.ServiceJob)
                        .AsSplitQuery()
                        .FirstOrDefaultAsync(c => c.Id == _customerId).ConfigureAwait(false);

                    if (customer == null)
                    {
                        await Application.Current.Dispatcher.InvokeAsync(() =>
                        {
                            _toastService.ShowError("Hata", "Müşteri bulunamadı!");
                        });
                        return;
                    }

                    if (CanViewContactData || CanViewIdentityData)
                    {
                        var auditResult = await _auditTrail.WriteAsync(
                            AuditActionType.View,
                            "CustomerPersonalData",
                            _customerId.ToString(),
                            "Müşteri kişisel veri detayları görüntülendi.").ConfigureAwait(false);
                        if (auditResult.IsFailure)
                            System.Diagnostics.Debug.WriteLine(auditResult.Error);
                    }

                    salesOrders = await context.SalesOrders.AsNoTracking()
                        .Where(s => s.CustomerId == _customerId)
                        .ToListAsync().ConfigureAwait(false);

                    manualActivities = await context.CustomerActivities.AsNoTracking()
                        .Where(a => a.CustomerId == _customerId)
                        .OrderByDescending(a => a.CreatedDate)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);

                    interactions = await context.CustomerInteractions.AsNoTracking()
                        .Where(i => i.CustomerId == _customerId)
                        .OrderByDescending(i => i.InteractionDate)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);

                    quotes = await context.Quotes.AsNoTracking()
                        .Where(q => q.CustomerId == _customerId)
                        .OrderByDescending(q => q.Date)
                        .Take(50)
                        .ToListAsync().ConfigureAwait(false);
                }

                // UI koleksiyonlarını Dispatcher üzerinde sorunsuz doldur
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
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
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    _loadingService.Hide();
                });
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

            // Reconcile Ledger: TotalDebt, TotalCredit, NetBalance
            TotalDebt = Transactions.Where(t => t.Type == TransactionType.Debt || t.Type == TransactionType.Refund).Sum(t => t.Amount);
            TotalCredit = Transactions.Where(t => t.Type == TransactionType.Payment || t.Type == TransactionType.CreditNote).Sum(t => t.Amount);
            NetBalance = TotalDebt - TotalCredit;
            TotalBalance = NetBalance;

            var nowUtc = DateTime.UtcNow;
            decimal upcoming = 0m, overdue1To30 = 0m, overdue30Plus = 0m;
            foreach (var t in Transactions.Where(x => x.Type == TransactionType.Debt))
            {
                decimal openAmt = t.RemainingAmount > 0m ? t.RemainingAmount : t.Amount;
                if (openAmt <= 0m) continue;
                var due = t.DueDateUtc ?? t.Date.AddDays(15);
                var overdueDays = (nowUtc - due).TotalDays;
                if (overdueDays > 30) overdue30Plus += openAmt;
                else if (overdueDays > 0) overdue1To30 += openAmt;
                else if ((due - nowUtc).TotalDays <= 7) upcoming += openAmt;
            }

            UpcomingDueAmount = FinancialCalculator.RoundMoney(upcoming);
            Overdue1To30Amount = FinancialCalculator.RoundMoney(overdue1To30);
            Overdue30PlusAmount = FinancialCalculator.RoundMoney(overdue30Plus);

            var lastPayment = Transactions
                .Where(t => t.Type == TransactionType.Payment)
                .OrderByDescending(t => t.Date)
                .FirstOrDefault();
            LastPaymentDateDisplay = lastPayment is not null
                ? lastPayment.Date.ToLocalTime().ToString("dd.MM.yyyy")
                : "Henüz yok";
        }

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
        private async Task RecordPartialPaymentAsync(Transaction? debtTx)
        {
            if (debtTx is null || debtTx.Type != TransactionType.Debt || _dialogService is null) return;
            decimal suggested = debtTx.RemainingAmount > 0m ? debtTx.RemainingAmount : debtTx.Amount;
            var input = await _dialogService.ShowInputAsync(
                $"'{debtTx.Description}' kaydı için tahsil edilecek tutarı girin (Kalan: {suggested:N2} ₺):",
                "Kısmi / Tam Tahsilat",
                suggested.ToString("N2"));
            if (string.IsNullOrWhiteSpace(input)) return;

            if (!decimal.TryParse(input.Replace("₺", "").Trim(), out var amount) || amount <= 0)
            {
                _toastService.ShowWarning("Geçerli bir pozitif tutar giriniz.");
                return;
            }

            amount = FinancialCalculator.RoundMoney(amount);
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync();
                await context.ExecuteInTransactionAsync(async _ =>
                {
                    var trackedDebt = await context.Transactions.FirstOrDefaultAsync(t => t.Id == debtTx.Id);
                    if (trackedDebt is not null)
                    {
                        decimal currentRemaining = trackedDebt.RemainingAmount > 0m ? trackedDebt.RemainingAmount : trackedDebt.Amount;
                        trackedDebt.RemainingAmount = FinancialCalculator.RoundMoney(Math.Max(0m, currentRemaining - amount));
                    }

                    var payment = new Transaction
                    {
                        CustomerId = _customerId,
                        ServiceJobId = debtTx.ServiceJobId,
                        QuoteId = debtTx.QuoteId,
                        InvoiceNo = debtTx.InvoiceNo,
                        Amount = amount,
                        RemainingAmount = 0m,
                        Date = DateTime.UtcNow,
                        PaymentMethod = PaymentMethod.Cash,
                        Type = TransactionType.Payment,
                        Description = debtTx.ServiceJobId.HasValue
                            ? $"İş Emri #{debtTx.ServiceJobId} Kısmi Tahsilat"
                            : $"Kısmi Tahsilat — {debtTx.Description}",
                        RecordedByUser = App.CurrentUser?.Username ?? "Sistem"
                    };
                    context.Transactions.Add(payment);
                    await context.SaveChangesAsync();
                    return true;
                });

                _toastService.ShowSuccess($"{amount:N2} ₺ tahsilat kaydedildi.");
                await LoadCustomerDataAsync();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Kısmi tahsilat kaydedilemedi. DebtId={DebtId}", debtTx.Id);
                _toastService.ShowError($"Tahsilat kaydedilemedi: {ex.GetBaseException().Message}");
            }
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
        private async Task AddPayment() => await AddTransactionAsync(TransactionType.Payment);

        [RelayCommand]
        private async Task AddDebt() => await AddTransactionAsync(TransactionType.Debt);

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

            try
            {
                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var transaction = new Transaction
                {
                    CustomerId = _customerId,
                    Type = type,
                    Amount = FinancialCalculator.RoundMoney(amount),
                    Date = DateTime.UtcNow,
                    Description = description
                };

                await using (context.ConfigureAwait(false))
                {
                    context.Transactions.Add(transaction);
                    await context.SaveChangesAsync().ConfigureAwait(false);
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Transactions.Insert(0, transaction);
                    CalculateTotals();
                    _toastService.ShowSuccess(
                        title,
                        $"{transaction.Amount:N2} ₺ tutarında {(type == TransactionType.Payment ? "tahsilat" : "borç")} kaydedildi.");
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
                await using var context = await _dbContextFactory.CreateDbContextAsync();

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

                // Mükerrer Kontrolü (Formatlı ve normalize edilmiş telefonlar dahil)
                string phoneLast10 = normPhone.Length >= 10 ? normPhone.Substring(normPhone.Length - 10) : normPhone;
                var duplicate = await context.Customers.AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id != _customerId && !c.IsDeleted && (
                        (!string.IsNullOrEmpty(normPhone) && (
                            c.PhoneNumber == normPhone ||
                            (phoneLast10.Length >= 10 && c.PhoneNumber != null &&
                             c.PhoneNumber.Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").EndsWith(phoneLast10)))) ||
                        (!string.IsNullOrEmpty(cleanTc) && c.TcKimlikNo == cleanTc) ||
                        (!string.IsNullOrEmpty(cleanTax) && c.TaxNumber == cleanTax)
                    ));

                if (duplicate != null)
                {
                    _toastService.ShowError("Mükerrer Kayıt", $"Bu telefon veya kimlik numarası başka bir müşteride ({duplicate.FullName} - {duplicate.CustomerCode}) kayıtlıdır!");
                    return;
                }
                var existingCustomer = await context.Customers.FindAsync(_customerId);

                if (existingCustomer != null)
                {
                    existingCustomer.FullName = FullName;
                    existingCustomer.PhoneNumber = normPhone;
                    _phoneNumber = normPhone;
                    existingCustomer.Email = _email;
                    existingCustomer.City = _city;
                    existingCustomer.District = _district;
                    existingCustomer.Neighborhood = _neighborhood;
                    existingCustomer.Street = _street;
                    existingCustomer.BuildingNo = _buildingNo;
                    existingCustomer.ApartmentNo = _apartmentNo;
                    existingCustomer.Notes = CustomerNotes;
                    existingCustomer.Type = CustomerType;
                    existingCustomer.TcKimlikNo = cleanTc;
                    existingCustomer.CompanyName = CompanyName;
                    existingCustomer.TaxNumber = cleanTax;
                    existingCustomer.TaxOffice = TaxOffice;

                    await context.SaveChangesAsync();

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
                    }

                    _toastService.ShowSuccess("Müşteri bilgileri başarıyla güncellendi!");
                }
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

            try
            {
                var context = await _dbContextFactory.CreateDbContextAsync().ConfigureAwait(false);
                var activity = new CustomerActivity
                {
                    CustomerId = _customerId,
                    Type = ActivityType.NoteAdded,
                    Description = note,
                    CreatedDate = DateTime.UtcNow,
                    CreatedBy = App.CurrentUser?.Username ?? "Kullanıcı"
                };

                await using (context.ConfigureAwait(false))
                {
                    context.CustomerActivities.Add(activity);

                    var customerInDb = await context.Customers.FindAsync(_customerId).ConfigureAwait(false);
                    if (customerInDb != null)
                    {
                        customerInDb.LastInteractionDate = DateTime.UtcNow;
                    }

                    await context.SaveChangesAsync().ConfigureAwait(false);
                }

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    Activities.Insert(0, activity);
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
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "Cari Hesap Ekstresini Kaydet",
                    Filter = "PDF Dosyası (*.pdf)|*.pdf",
                    FileName = $"CariEkstre_{cleanName}_{DateTime.Now:yyyyMMdd}.pdf"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    await Task.Run(() =>
                    {
                        _pdfService.GenerateCustomerStatement(_customer, Transactions.ToList(), TotalBalance, saveDialog.FileName);
                    });

                    _toastService.ShowSuccess("Cari ekstre PDF olarak oluşturuldu.");

                    try
                    {
                        new System.Diagnostics.Process
                        {
                            StartInfo = new System.Diagnostics.ProcessStartInfo(saveDialog.FileName) { UseShellExecute = true }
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
