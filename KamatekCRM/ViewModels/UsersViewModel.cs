using KamatekCrm.Helpers;
using System;
using Microsoft.EntityFrameworkCore;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using KamatekCrm.Services;
using KamatekCrm.Views;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.DTOs;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Interfaces;
using CommunityToolkit.Mvvm.Input;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Kullanıcı listesi ViewModel
    /// </summary>
    public partial class UsersViewModel : ViewModelBase
    {
        private readonly IUserAppService _userAppService;
        private readonly IAuthService _authService;
        private readonly IToastService _toastService;
        private readonly ILoadingService _loadingService;
        private readonly KamatekCrm.Shared.Services.IDialogService? _dialogService;
        
        private readonly IServiceProvider? _serviceProvider;
        
        private User? _selectedUser;
        private string _searchText = string.Empty;
        private List<User> _allUsers = new List<User>();

        /// <summary>
        /// Kullanıcılar listesi
        /// </summary>
        public ObservableCollection<User> Users { get; } = new ObservableCollection<User>();

        /// <summary>
        /// Seçili kullanıcı
        /// </summary>
        public User? SelectedUser
        {
            get => _selectedUser;
            set
            {
                if (SetProperty(ref _selectedUser, value))
                {
                    OnPropertyChanged(nameof(HasSelectedUser));
                    EditUserCommand.NotifyCanExecuteChanged();
                    SetPasswordCommand.NotifyCanExecuteChanged();
                    ResetPasswordCommand.NotifyCanExecuteChanged();
                    DeleteUserCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasSelectedUser => SelectedUser != null;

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
                    if (_userReadService is not null)
                        TriggerDebouncedDirectorySearch();
                    else
                        FilterUsers();
                }
            }
        }

        private string _selectedCategory = "Tümü";
        public string SelectedCategory
        {
            get => _selectedCategory;
            set { if (SetProperty(ref _selectedCategory, value)) FilterUsers(); }
        }

        private string _selectedStatus = "Tümü";
        public string SelectedStatus
        {
            get => _selectedStatus;
            set { if (SetProperty(ref _selectedStatus, value)) FilterUsers(); }
        }

        public ObservableCollection<string> CategoryItems { get; } = new ObservableCollection<string> { "Tümü", "Patron", "Personel", "İzleyici" };
        public ObservableCollection<string> StatusItems { get; } = new ObservableCollection<string> { "Tümü", "Aktif", "Pasif" };

        public User? CurrentUser => _authService.CurrentUser;
        public string CurrentUserName => _authService.CurrentUser?.AdSoyad ?? "Misafir";
        public string CurrentUserRole => GetDisplayRole(_authService.CurrentUser?.Role);
        public bool IsAdmin => _authService.IsAdmin;

        /// <summary>
        /// Constructor
        /// </summary>
        public UsersViewModel(
            IAuthService authService,
            IUserAppService userAppService,
            IToastService toastService,
            ILoadingService loadingService,
            IServiceProvider? serviceProvider = null,
            KamatekCrm.Shared.Services.IDialogService? dialogService = null,
            IUserManagementReadService? userReadService = null,
            IUserManagementCommandService? userCommandService = null,
            IIamAuditPdfService? iamAuditPdfService = null)
        {
            _authService = authService;
            _userAppService = userAppService;
            _toastService = toastService;
            _loadingService = loadingService;
            _serviceProvider = serviceProvider;
            _dialogService = dialogService;
            _userReadService = userReadService;
            _userCommandService = userCommandService;
            _iamAuditPdfService = iamAuditPdfService;

            if (_userReadService is not null)
                InitializeIam360();
            else
                LoadUsersAsync().SafeFireAndForget("UsersViewModel.LoadUsersAsync");
        }

        /// <summary>
        /// Kullanıcıları yükle
        /// </summary>
        private async Task LoadUsersAsync()
        {
            _loadingService.Show();
            try
            {
                var result = await _userAppService.GetAllAsync();
                if (result.IsSuccess && result.Value != null)
                {
                    _allUsers = result.Value.Select(u => new User
                    {
                        Id = u.Id,
                        Username = u.Username,
                        Ad = u.Ad,
                        Soyad = u.Soyad,
                        Role = u.Role,
                        Phone = u.Phone,
                        IsActive = u.IsActive,
                        IsTechnician = u.IsTechnician,
                        VehiclePlate = u.VehiclePlate,
                        ServiceArea = u.ServiceArea,
                        ExpertiseAreas = u.ExpertiseAreas,
                        CanViewFinance = u.CanViewFinance,
                        CanViewAnalytics = u.CanViewAnalytics,
                        CanDeleteRecords = u.CanDeleteRecords,
                        CanApprovePurchase = u.CanApprovePurchase,
                        CanAccessSettings = u.CanAccessSettings,
                        CreatedDate = u.CreatedDate
                    }).ToList();
                    FilterUsers();
                }
                else
                {
                    _toastService.ShowError("Hata", result.Error ?? "Kullanıcılar yüklenemedi.");
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Hata", ex.Message ?? "Hata");
            }
            finally
            {
                _loadingService.Hide();
            }
        }

        private int? _totalUsersCountOverride;
        private int? _activeTechniciansCountOverride;
        private int? _adminCountOverride;

        /// <summary>
        /// Toplam Kullanıcı Sayısı
        /// </summary>
        public int TotalUsersCount
        {
            get => _totalUsersCountOverride ?? Users.Count;
            private set
            {
                if (_totalUsersCountOverride != value)
                {
                    _totalUsersCountOverride = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Aktif Teknisyen Sayısı
        /// </summary>
        public int ActiveTechniciansCount
        {
            get => _activeTechniciansCountOverride ?? Users.Count(u => u.Role == "Technician" && u.IsActive);
            private set
            {
                if (_activeTechniciansCountOverride != value)
                {
                    _activeTechniciansCountOverride = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Yönetici Sayısı
        /// </summary>
        public int AdminCount
        {
            get => _adminCountOverride ?? Users.Count(u => u.Role == "Admin");
            private set
            {
                if (_adminCountOverride != value)
                {
                    _adminCountOverride = value;
                    OnPropertyChanged();
                }
            }
        }

        /// <summary>
        /// Kullanıcıları filtrele
        /// </summary>
        private void FilterUsers()
        {
            Users.Clear();
            var query = _allUsers.AsEnumerable();

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var search = SearchText.ToLower();
                query = query.Where(u =>
                    (u.Ad?.ToLower() ?? "").Contains(search) ||
                    (u.Soyad?.ToLower() ?? "").Contains(search) ||
                    (u.Username?.ToLower() ?? "").Contains(search));
            }

            if (SelectedCategory != "Tümü" && !string.IsNullOrEmpty(SelectedCategory))
            {
                string roleFilter = SelectedCategory switch
                {
                    "Patron" => "Admin",
                    "Personel" => "Technician",
                    "İzleyici" => "Viewer",
                    _ => ""
                };
                if (!string.IsNullOrEmpty(roleFilter))
                    query = query.Where(u => u.Role == roleFilter);
            }

            if (SelectedStatus != "Tümü" && !string.IsNullOrEmpty(SelectedStatus))
            {
                bool isActiveFilter = SelectedStatus == "Aktif";
                query = query.Where(u => u.IsActive == isActiveFilter);
            }

            foreach (var user in query.OrderBy(u => u.Ad).ThenBy(u => u.Soyad))
            {
                Users.Add(user);
            }

            OnPropertyChanged(nameof(TotalUsersCount));
            OnPropertyChanged(nameof(ActiveTechniciansCount));
            OnPropertyChanged(nameof(AdminCount));
        }

        [RelayCommand]
        private async Task Refresh()
        {
            if (_userReadService is not null)
                await LoadDirectoryUsersAsync(System.Threading.CancellationToken.None);
            else
                await LoadUsersAsync();
        }

        [RelayCommand]
        private void AddUser()
        {
            OpenCreateUserDrawer();
        }

        [RelayCommand(CanExecute = nameof(CanManageSelectedUser))]
        private void EditUser(User? user = null)
        {
            var targetId = user?.Id ?? SelectedUser?.Id ?? SelectedDirectoryUser?.Id;
            var dirItem = targetId.HasValue ? DirectoryUsers.FirstOrDefault(u => u.Id == targetId.Value) : SelectedDirectoryUser;
            if (dirItem != null)
                OpenEditProfileDrawerAsync(dirItem).SafeFireAndForget("UsersViewModel.EditUser");
        }

        [RelayCommand(CanExecute = nameof(CanManageSelectedUser))]
        private void SetPassword()
        {
            OpenResetPasswordDrawer(SelectedDirectoryUser);
        }

        private bool CanDeleteUser()
        {
            if (!IsAdmin || SelectedUser == null) return false;
            if (SelectedUser.Id == CurrentUser?.Id) return false;
            return true;
        }

        private bool CanManageSelectedUser() => IsAdmin && (SelectedUser != null || SelectedDirectoryUser != null);

        [RelayCommand(CanExecute = nameof(CanDeleteUser))]
        private Task DeleteUserAsync()
        {
            var dirItem = SelectedDirectoryUser ?? (SelectedUser != null ? DirectoryUsers.FirstOrDefault(u => u.Id == SelectedUser.Id) : null);
            if (dirItem != null)
                OpenConfirmDeactivateDrawer(dirItem);
            return Task.CompletedTask;
        }

        [RelayCommand(CanExecute = nameof(CanManageSelectedUser))]
        private Task ResetPasswordAsync()
        {
            OpenResetPasswordDrawer(SelectedDirectoryUser);
            return Task.CompletedTask;
        }

        /// <summary>
        /// Rol adını arayüz gösterimine dönüştür
        /// </summary>
        public static string GetDisplayRole(string? role)
        {
            return role?.ToLower() switch
            {
                "admin" => "Patron",
                "technician" => "Personel",
                "viewer" => "İzleyici",
                _ => role ?? ""
            };
        }
    }
}


