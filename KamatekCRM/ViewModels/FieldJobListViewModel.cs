using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using KamatekCrm.Views;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Saha Operasyon & Montaj Listesi ViewModel
    /// </summary>
    public partial class FieldJobListViewModel : ViewModelBase
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly IServiceJobCommandService _serviceJobCommandService;
        private readonly IServiceJobReadService? _readService;
        private readonly IToastService? _toastService;
        private readonly PdfService? _pdfService;
        private readonly IDialogService? _dialogService;
        private string _searchText = string.Empty;
        private DateTime? _startDate;
        private DateTime? _endDate;

        public ObservableCollection<FieldJobDisplayItem> AllFieldJobs { get; set; }
        public ICollectionView FilteredFieldJobs { get; private set; }
        public ObservableCollection<CategoryFilterItem> CategoryFilters { get; set; }

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value))
                    FilteredFieldJobs?.Refresh();
            }
        }

        public DateTime? StartDate
        {
            get => _startDate;
            set
            {
                if (SetProperty(ref _startDate, value))
                    FilteredFieldJobs?.Refresh();
            }
        }

        public DateTime? EndDate
        {
            get => _endDate;
            set
            {
                if (SetProperty(ref _endDate, value))
                    FilteredFieldJobs?.Refresh();
            }
        }

        public int TotalCount => FilteredFieldJobs?.Cast<object>().Count() ?? 0;

        // Commands

        public FieldJobListViewModel(
            IDbContextFactory<AppDbContext> dbContextFactory,
            IServiceJobCommandService serviceJobCommandService,
            IServiceJobReadService? readService = null,
            IToastService? toastService = null,
            PdfService? pdfService = null,
            IDialogService? dialogService = null)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _serviceJobCommandService = serviceJobCommandService;
            _readService = readService;
            _toastService = toastService;
            _pdfService = pdfService;
            _dialogService = dialogService;
            AllFieldJobs = new ObservableCollection<FieldJobDisplayItem>();
            CategoryFilters = new ObservableCollection<CategoryFilterItem>();

            // Kategori filtrelerini başlat
            InitializeCategoryFilters();


            // CollectionView
            FilteredFieldJobs = CollectionViewSource.GetDefaultView(AllFieldJobs);
            FilteredFieldJobs.Filter = FilterFieldJobs;
            FilteredFieldJobs.CollectionChanged += (s, e) => OnPropertyChanged(nameof(TotalCount));

            // Veriyi yükle
            Refresh();
        }

        private void InitializeCategoryFilters()
        {
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.CCTV, DisplayName = "CCTV", Icon = "📹", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.FireAlarm, DisplayName = "Yangın", Icon = "🔥", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.BurglarAlarm, DisplayName = "Alarm", Icon = "🚨", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.VideoIntercom, DisplayName = "Diafon", Icon = "🚪", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.SatelliteSystem, DisplayName = "Uydu", Icon = "📡", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.AccessControl, DisplayName = "PDKS", Icon = "🔑", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.SmartHome, DisplayName = "Akıllı Ev", Icon = "🏠", IsSelected = false });
            CategoryFilters.Add(new CategoryFilterItem { Category = JobCategory.FiberOptic, DisplayName = "Fiber", Icon = "🌐", IsSelected = false });
        }

        [RelayCommand]
        private void Refresh()
        {
            AllFieldJobs.Clear();

            try
            {
                using var context = _dbContextFactory.CreateDbContext();
                var fieldJobs = context.ServiceJobs.AsNoTracking()
                    .Include(j => j.Customer)
                    .Where(j => j.WorkOrderType == WorkOrderType.Installation 
                             || j.WorkOrderType == WorkOrderType.Maintenance
                             || j.WorkOrderType == WorkOrderType.Inspection)
                    .OrderByDescending(j => j.ScheduledDate ?? j.CreatedDate)
                    .ToList();

                foreach (var job in fieldJobs)
                {
                    AllFieldJobs.Add(new FieldJobDisplayItem
                    {
                        Id = job.Id,
                        JobNo = $"#SJ-{job.Id:D4}",
                        CustomerName = job.Customer?.FullName ?? "Bilinmiyor",
                        Address = job.Customer?.FullAddress ?? "",
                        City = job.Customer?.City ?? "",
                        JobCategory = job.JobCategory,
                        WorkOrderType = job.WorkOrderType,
                        ScheduledDate = job.ScheduledDate,
                        AssignedTechnician = job.AssignedTechnician ?? "Atanmadı",
                        Status = job.Status,
                        Description = job.Description,
                        Priority = job.Priority,
                        HasCoordinates = KamatekCrm.Shared.Helpers.GeoDistanceCalculator.IsValidCoordinate(
                            job.Latitude ?? job.Customer?.Latitude ?? 0,
                            job.Longitude ?? job.Customer?.Longitude ?? 0)
                    });
                }

                OnPropertyChanged(nameof(TotalCount));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Hata", $"Veriler yüklenirken hata: {ex.Message}");
            }
        }

        private bool FilterFieldJobs(object obj)
        {
            if (obj is not FieldJobDisplayItem job)
                return false;

            // Kategori filtresi (herhangi biri seçiliyse)
            var selectedCategories = CategoryFilters.Where(c => c.IsSelected).Select(c => c.Category).ToList();
            if (selectedCategories.Count > 0 && !selectedCategories.Contains(job.JobCategory))
                return false;

            // Tarih filtresi
            var jobDate = job.ScheduledDate ?? DateTime.MinValue;
            if (StartDate.HasValue && jobDate.Date < StartDate.Value.Date)
                return false;
            if (EndDate.HasValue && jobDate.Date > EndDate.Value.Date)
                return false;

            // Metin araması (Adres, Müşteri, Job No)
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var search = SearchText.ToLower();
                return job.Address.ToLower().Contains(search)
                    || job.City.ToLower().Contains(search)
                    || job.CustomerName.ToLower().Contains(search)
                    || job.JobNo.ToLower().Contains(search);
            }

            return true;
        }

        [RelayCommand]
        private void ToggleCategory(object? parameter)
        {
            if (parameter is CategoryFilterItem)
            {
                // ToggleButton.IsChecked (Mode=TwoWay) zaten filter.IsSelected değerini güncelledi; tekrar tersine çevirme!
                FilteredFieldJobs?.Refresh();
                OnPropertyChanged(nameof(TotalCount));
            }
        }

        [RelayCommand]
        private void ClearFilters()
        {
            SearchText = string.Empty;
            StartDate = null;
            EndDate = null;
            foreach (var cat in CategoryFilters) cat.IsSelected = false;
            FilteredFieldJobs?.Refresh();
        }

        [RelayCommand]
        private void SendToRoute(object? parameter)
        {
            if (parameter is not FieldJobDisplayItem job) return;
            var nav = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions
                .GetService<Services.NavigationService>(App.ServiceProvider!);
            if (nav is null)
            {
                _toastService?.ShowWarning("Rota ekranı açılamadı.");
                return;
            }

            var vm = nav.NavigateTo<RoutePlanningViewModel>();
            if (vm != null)
                _ = vm.PreselectJobAsync(job.Id);
        }

        [RelayCommand]
        private void OpenMap(object? parameter)
        {
            if (parameter is FieldJobDisplayItem job)
            {
                if (string.IsNullOrEmpty(job.Address))
                {
                    _toastService?.ShowWarning("Harita", "Adres bilgisi bulunamadı.");
                    return;
                }

                var address = System.Uri.EscapeDataString($"{job.Address}, {job.City}, Türkiye");
                var url = $"https://www.google.com/maps/search/?api=1&query={address}";
                
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                catch
                {
                    _toastService?.ShowError("Hata", $"Harita açılamadı. Adres: {job.Address}");
                }
            }
        }

        [RelayCommand]
        private async Task ShowFieldPhotos(object? parameter)
        {
            if (parameter is not FieldJobDisplayItem job) return;

            if (_readService == null || _pdfService == null || _dialogService == null)
            {
                _toastService?.ShowWarning("Uyarı", "İş emri çalışma alanı servisleri bu oturumda yüklenemedi.");
                return;
            }

            try
            {
                var rowDto = new ServiceJobRowDto
                {
                    Id = job.Id,
                    CustomerFullName = job.CustomerName,
                    Description = job.Description,
                    Status = job.Status,
                    WorkOrderType = job.WorkOrderType,
                    AssignedTechnician = job.AssignedTechnician,
                    ScheduledDate = job.ScheduledDate,
                    CreatedDate = job.ScheduledDate ?? DateTime.UtcNow
                };

                var workspaceVm = new WorkOrderWorkspaceViewModel(
                    rowDto,
                    _readService,
                    _serviceJobCommandService,
                    _pdfService,
                    _dialogService,
                    _toastService ?? new ToastService());

                if (!await workspaceVm.InitializeAsync()) return;

                if (!workspaceVm.DocumentsTab.HasPhotos)
                {
                    _toastService?.ShowInfo("Belgeler & Fotoğraflar", $"{job.JobNo} için henüz yüklenmiş montaj fotoğrafı yok. Çalışma alanından fotoğraf ekleyebilirsiniz.");
                }

                // Belgeler & Fotoğraflar sekmesini aktif et (Tab Index = 5)
                workspaceVm.ActiveTabIndex = 5;

                var windowKey = $"WorkOrder:{job.Id}";
                if (WorkstationWindowRegistry.TryActivate(windowKey)) return;

                var window = new WorkOrderWorkspaceWindow(workspaceVm);
                WorkstationWindowRegistry.Register(windowKey, window);
                window.Closed += (_, _) =>
                {
                    Refresh();
                    FilteredFieldJobs?.Refresh();
                    OnPropertyChanged(nameof(TotalCount));
                };
                window.Show();
                if (Helpers.MonitorHelper.HasMultipleMonitors)
                {
                    Helpers.MonitorHelper.SendToNextMonitor(window, maximize: true);
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Hata", $"Fotoğraflar ve belgeler açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task CompleteFieldJob(object? parameter)
        {
            if (parameter is FieldJobDisplayItem job)
            {
                // Eğer iş montaj tamamlandı aşamasındaysa, doğrudan teslimat formunu aç
                if (job.Status == JobStatus.InstallationCompleted && _readService != null)
                {
                    var vm = new DeliveryEditorViewModel(job.Id, _readService, _serviceJobCommandService, _toastService ?? new ToastService());
                    if (await vm.InitializeAsync())
                    {
                        var window = new DeliveryEditorWindow(vm) { Owner = Application.Current.MainWindow };
                        if (WpfDialogService.ShowModalWindow(window) == true)
                        {
                            job.Status = JobStatus.Delivered;
                            FilteredFieldJobs?.Refresh();
                            return;
                        }
                        return;
                    }
                }

                bool confirmed = _dialogService != null && await _dialogService.ShowConfirmationAsync(
                    $"İşi tamamlamak istiyor musunuz?\n\n{job.JobNo} - {job.CustomerName}",
                    "İşi Tamamla");

                if (confirmed)
                {
                    try
                    {
                        var completion = await _serviceJobCommandService.ChangeStatusAsync(
                            job.Id,
                            JobStatus.Completed,
                            App.CurrentUser?.Username ?? "Sistem");
                        if (completion.IsFailure)
                        {
                            _toastService?.ShowWarning("İş tamamlanamadı", completion.Error);
                            return;
                        }

                        job.Status = JobStatus.Completed;
                        FilteredFieldJobs?.Refresh();
                        _toastService?.ShowSuccess("Başarılı", "İş başarıyla tamamlandı!");
                    }
                    catch (Exception ex)
                    {
                        _toastService?.ShowError("Hata", $"Hata: {ex.Message}");
                    }
                }
            }
        }

        [RelayCommand]
        private async Task OpenFieldJobDetail(object? parameter)
        {
            if (parameter is not FieldJobDisplayItem job) return;

            if (_readService == null || _pdfService == null || _dialogService == null)
            {
                _toastService?.ShowWarning("Uyarı", "İş emri çalışma alanı servisleri bu oturumda yüklenemedi.");
                return;
            }

            try
            {
                var rowDto = new ServiceJobRowDto
                {
                    Id = job.Id,
                    CustomerFullName = job.CustomerName,
                    Description = job.Description,
                    Status = job.Status,
                    WorkOrderType = job.WorkOrderType,
                    AssignedTechnician = job.AssignedTechnician,
                    ScheduledDate = job.ScheduledDate,
                    CreatedDate = job.ScheduledDate ?? DateTime.UtcNow
                };

                var workspaceVm = new WorkOrderWorkspaceViewModel(
                    rowDto,
                    _readService,
                    _serviceJobCommandService,
                    _pdfService,
                    _dialogService,
                    _toastService ?? new ToastService());

                if (!await workspaceVm.InitializeAsync()) return;

                var windowKey = $"WorkOrder:{job.Id}";
                if (WorkstationWindowRegistry.TryActivate(windowKey)) return;

                var window = new WorkOrderWorkspaceWindow(workspaceVm);
                WorkstationWindowRegistry.Register(windowKey, window);
                window.Closed += (_, _) =>
                {
                    Refresh();
                    FilteredFieldJobs?.Refresh();
                    OnPropertyChanged(nameof(TotalCount));
                };
                window.Show();
                if (Helpers.MonitorHelper.HasMultipleMonitors)
                {
                    Helpers.MonitorHelper.SendToNextMonitor(window, maximize: true);
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Hata", $"İş emri çalışma alanı açılamadı: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Saha işi görüntüleme modeli
    /// </summary>
    public class FieldJobDisplayItem : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
    {
        public int Id { get; set; }
        public string JobNo { get; set; } = string.Empty;
        public string CustomerName { get; set; } = string.Empty;

        private string _address = string.Empty;
        public string Address
        {
            get => _address;
            set
            {
                if (SetProperty(ref _address, value))
                    OnPropertyChanged(nameof(LocationDisplay));
            }
        }

        private string _city = string.Empty;
        public string City
        {
            get => _city;
            set
            {
                if (SetProperty(ref _city, value))
                    OnPropertyChanged(nameof(LocationDisplay));
            }
        }

        private JobCategory _jobCategory;
        public JobCategory JobCategory
        {
            get => _jobCategory;
            set
            {
                if (SetProperty(ref _jobCategory, value))
                {
                    OnPropertyChanged(nameof(CategoryIcon));
                    OnPropertyChanged(nameof(CategoryDisplay));
                    OnPropertyChanged(nameof(CategoryColor));
                }
            }
        }

        private WorkOrderType _workOrderType;
        public WorkOrderType WorkOrderType
        {
            get => _workOrderType;
            set => SetProperty(ref _workOrderType, value);
        }

        private DateTime? _scheduledDate;
        public DateTime? ScheduledDate
        {
            get => _scheduledDate;
            set
            {
                if (SetProperty(ref _scheduledDate, value))
                    OnPropertyChanged(nameof(ScheduleDisplay));
            }
        }

        private string _assignedTechnician = string.Empty;
        public string AssignedTechnician
        {
            get => _assignedTechnician;
            set => SetProperty(ref _assignedTechnician, value);
        }

        private JobStatus _status;
        public JobStatus Status
        {
            get => _status;
            set => SetProperty(ref _status, value);
        }

        private string _description = string.Empty;
        public string Description
        {
            get => _description;
            set => SetProperty(ref _description, value);
        }

        private JobPriority _priority;
        public JobPriority Priority
        {
            get => _priority;
            set => SetProperty(ref _priority, value);
        }

        // Computed
        public bool HasCoordinates { get; set; }
        public string CoordinateStatusDisplay => HasCoordinates ? "Konum OK" : "Harita Yedeği";
        public string LocationDisplay => !string.IsNullOrEmpty(City) ? $"{Address}, {City}" : Address;
        public string ScheduleDisplay => ScheduledDate?.ToString("dd MMM yyyy HH:mm") ?? "Planlanmadı";
        
        public string CategoryIcon => JobCategory switch
        {
            JobCategory.CCTV => "📹",
            JobCategory.FireAlarm => "🔥",
            JobCategory.BurglarAlarm => "🚨",
            JobCategory.VideoIntercom => "🚪",
            JobCategory.SatelliteSystem => "📡",
            JobCategory.AccessControl => "🔑",
            JobCategory.SmartHome => "🏠",
            JobCategory.FiberOptic => "🌐",
            _ => "📋"
        };

        public string CategoryDisplay => JobCategory switch
        {
            JobCategory.CCTV => "CCTV",
            JobCategory.FireAlarm => "Yangın",
            JobCategory.BurglarAlarm => "Alarm",
            JobCategory.VideoIntercom => "Diafon",
            JobCategory.SatelliteSystem => "Uydu",
            JobCategory.AccessControl => "PDKS",
            JobCategory.SmartHome => "Akıllı Ev",
            JobCategory.FiberOptic => "Fiber",
            _ => JobCategory.ToString()
        };

        public System.Windows.Media.Brush CategoryColor => JobCategory switch
        {
            JobCategory.CCTV => ThemeService.ResolveBrush("ThemePrimary"),
            JobCategory.FireAlarm => ThemeService.ResolveBrush("StatusErrorFg"),
            JobCategory.BurglarAlarm => ThemeService.ResolveBrush("StatusWarningFg"),
            JobCategory.VideoIntercom => ThemeService.ResolveBrush("AccentBrush"),
            JobCategory.SatelliteSystem => ThemeService.ResolveBrush("StatusInfoFg"),
            JobCategory.AccessControl => ThemeService.ResolveBrush("TextHeadingBrush"),
            JobCategory.SmartHome => ThemeService.ResolveBrush("ThemePrimaryDark"),
            JobCategory.FiberOptic => ThemeService.ResolveBrush("StatusSuccessFg"),
            _ => ThemeService.ResolveBrush("TextFillColorSecondaryBrush")
        };

        public string StatusDisplay => Status switch
        {
            JobStatus.Pending => "Bekliyor",
            JobStatus.InProgress => "Devam Ediyor",
            JobStatus.Completed => "Tamamlandı",
            JobStatus.Cancelled => "İptal",
            _ => Status.ToString()
        };

        public bool IsCompleted => Status == JobStatus.Completed;
    }

    /// <summary>
    /// Kategori filtre öğesi
    /// </summary>
    public class CategoryFilterItem : INotifyPropertyChanged
    {
        private bool _isSelected;

        public JobCategory Category { get; set; }
        public string DisplayName { get; set; } = string.Empty;
        public string Icon { get; set; } = string.Empty;
        
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        public string FullDisplay => $"{Icon} {DisplayName}";

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}

