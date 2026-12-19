using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Helpers;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    public sealed class RoleCardOption : ViewModelBase
    {
        public string RoleKey { get; }
        public string DisplayTitle { get; }
        public string Summary { get; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        public RoleCardOption(string roleKey, string displayTitle, string summary)
        {
            RoleKey = roleKey;
            DisplayTitle = displayTitle;
            Summary = summary;
        }
    }

    public partial class UsersViewModel : IDisposable
    {
        private readonly IUserManagementReadService? _userReadService;
        private readonly IUserManagementCommandService? _userCommandService;
        private CancellationTokenSource? _searchDebounceCts;
        private bool _isDisposed;
        private bool _isBusy;
        private int _currentPage = 1;
        private int _totalPages = 1;
        private int _totalFilteredCount;
        private const int DirectoryPageSize = 40;

        public ObservableCollection<UserDirectoryItemDto> DirectoryUsers { get; } = new();

        public ObservableCollection<string> RoleFilterChips { get; } = new()
        {
            "Tümü", "Admin", "Accounting", "Cashier", "Technician", "Warehouse", "Sales", "Viewer"
        };

        public ObservableCollection<string> StatusFilterChips { get; } = new()
        {
            "Tümü", "Aktif", "Kilitli", "Pasif"
        };

        public ObservableCollection<RoleCardOption> RoleCardOptions { get; } = new()
        {
            new RoleCardOption("Admin", "Patron / Yönetici", "Tüm modüller, finans, ayarlar ve kullanıcı yönetimi"),
            new RoleCardOption("Accounting", "Muhasebe", "Finans, kasa, cari, fatura ve maliyet raporları"),
            new RoleCardOption("Cashier", "Kasiyer / POS", "Hızlı perakende satış, tahsilat ve iade işlemleri"),
            new RoleCardOption("Technician", "Teknisyen / Saha", "Servis iş emirleri, keşif, montaj ve saha takibi"),
            new RoleCardOption("Warehouse", "Depo / Stok", "Mal kabul, stok sayım, transfer ve tedarikçi RMA"),
            new RoleCardOption("Sales", "Satış / Teklif", "Müşteri yönetimi, standart ve proje teklifleri"),
            new RoleCardOption("Viewer", "İzleyici", "Salt okunur genel görünüm, yazma yetkisi yok")
        };

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                if (SetProperty(ref _isBusy, value))
                {
                    SubmitDrawerCommand.NotifyCanExecuteChanged();
                    UnlockUserCommand.NotifyCanExecuteChanged();
                    ReactivateUserCommand.NotifyCanExecuteChanged();
                    PreviousPageCommand.NotifyCanExecuteChanged();
                    NextPageCommand.NotifyCanExecuteChanged();
                    ClonePermissionsFromSelectedUserCommand.NotifyCanExecuteChanged();
                    SavePermissionsAndGuardrailsCommand.NotifyCanExecuteChanged();
                    RevokeSessionCommand.NotifyCanExecuteChanged();
                    RequestForceLogoutAllCommand.NotifyCanExecuteChanged();
                    ConfirmForceLogoutAllCommand.NotifyCanExecuteChanged();
                    UnlockDrawerUserCommand.NotifyCanExecuteChanged();
                    ExportSecurityAuditPdfCommand.NotifyCanExecuteChanged();
                    ExportSecurityAuditCsvCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private UserDirectoryItemDto? _selectedDirectoryUser;
        public UserDirectoryItemDto? SelectedDirectoryUser
        {
            get => _selectedDirectoryUser;
            set
            {
                if (SetProperty(ref _selectedDirectoryUser, value))
                {
                    OnPropertyChanged(nameof(HasSelectedDirectoryUser));
                    OpenEditProfileDrawerCommand.NotifyCanExecuteChanged();
                    OpenResetPasswordDrawerCommand.NotifyCanExecuteChanged();
                    OpenConfirmDeactivateDrawerCommand.NotifyCanExecuteChanged();
                    UnlockUserCommand.NotifyCanExecuteChanged();
                    ReactivateUserCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasSelectedDirectoryUser => SelectedDirectoryUser != null;

        private string _selectedRoleFilterChip = "Tümü";
        public string SelectedRoleFilterChip
        {
            get => _selectedRoleFilterChip;
            set
            {
                if (SetProperty(ref _selectedRoleFilterChip, string.IsNullOrWhiteSpace(value) ? "Tümü" : value))
                {
                    _currentPage = 1;
                    LoadDirectoryUsersAsync(CancellationToken.None).SafeFireAndForget("UsersViewModel.LoadDirectoryUsersAsync");
                }
            }
        }

        private string _selectedStatusFilterChip = "Tümü";
        public string SelectedStatusFilterChip
        {
            get => _selectedStatusFilterChip;
            set
            {
                if (SetProperty(ref _selectedStatusFilterChip, string.IsNullOrWhiteSpace(value) ? "Tümü" : value))
                {
                    _currentPage = 1;
                    LoadDirectoryUsersAsync(CancellationToken.None).SafeFireAndForget("UsersViewModel.LoadDirectoryUsersAsync");
                }
            }
        }

        private int _activeUsersCount;
        public int ActiveUsersCount
        {
            get => _activeUsersCount;
            set => SetProperty(ref _activeUsersCount, value);
        }

        private int _lockedUsersCount;
        public int LockedUsersCount
        {
            get => _lockedUsersCount;
            set => SetProperty(ref _lockedUsersCount, value);
        }

        public string PageDisplay => $"Sayfa {_currentPage} / {_totalPages} ({_totalFilteredCount} kayıt)";
        public bool CanGoPreviousPage => !IsBusy && _currentPage > 1;
        public bool CanGoNextPage => !IsBusy && _currentPage < _totalPages;

        // ======================== SLIDE-OVER DRAWER STATE ========================

        private bool _isDrawerOpen;
        public bool IsDrawerOpen
        {
            get => _isDrawerOpen;
            set => SetProperty(ref _isDrawerOpen, value);
        }

        private string _drawerMode = string.Empty;
        public string DrawerMode
        {
            get => _drawerMode;
            set
            {
                if (SetProperty(ref _drawerMode, value))
                {
                    OnPropertyChanged(nameof(IsCreateMode));
                    OnPropertyChanged(nameof(IsCreateOrEditMode));
                    OnPropertyChanged(nameof(IsResetPasswordMode));
                    OnPropertyChanged(nameof(IsConfirmDeactivateMode));
                    OnPropertyChanged(nameof(ShowPasswordSection));
                    OnPropertyChanged(nameof(DrawerPrimaryButtonText));
                    OnPropertyChanged(nameof(ShowDrawerSubTabs));
                    OnPropertyChanged(nameof(IsProfileDrawerTab));
                    OnPropertyChanged(nameof(IsPermissionsDrawerTab));
                    OnPropertyChanged(nameof(IsSessionsDrawerTab));
                    OnPropertyChanged(nameof(IsActivityDrawerTab));
                }
            }
        }

        public bool IsCreateMode => DrawerMode == "CreateUser";
        public bool IsCreateOrEditMode => DrawerMode is "CreateUser" or "EditProfile";
        public bool IsResetPasswordMode => DrawerMode == "ResetPassword";
        public bool IsConfirmDeactivateMode => DrawerMode == "ConfirmDeactivate";
        public bool ShowPasswordSection => DrawerMode is "CreateUser" or "ResetPassword";

        public string DrawerPrimaryButtonText => DrawerMode switch
        {
            "CreateUser" => "Kullanıcıyı Oluştur",
            "EditProfile" => "Değişiklikleri Kaydet",
            "ResetPassword" => "Parolayı Güncelle",
            "ConfirmDeactivate" => "Hesabı Pasife Al",
            _ => "Kaydet"
        };

        private string _drawerTitle = string.Empty;
        public string DrawerTitle
        {
            get => _drawerTitle;
            set => SetProperty(ref _drawerTitle, value);
        }

        private string _drawerSubtitle = string.Empty;
        public string DrawerSubtitle
        {
            get => _drawerSubtitle;
            set => SetProperty(ref _drawerSubtitle, value);
        }

        private string _drawerStatusBanner = string.Empty;
        public string DrawerStatusBanner
        {
            get => _drawerStatusBanner;
            set
            {
                if (SetProperty(ref _drawerStatusBanner, value))
                    OnPropertyChanged(nameof(HasDrawerStatusBanner));
            }
        }

        public bool HasDrawerStatusBanner => !string.IsNullOrWhiteSpace(DrawerStatusBanner);

        private int _drawerTargetUserId;
        private string _drawerUsername = string.Empty;
        public string DrawerUsername
        {
            get => _drawerUsername;
            set => SetProperty(ref _drawerUsername, value);
        }

        private string _drawerAd = string.Empty;
        public string DrawerAd
        {
            get => _drawerAd;
            set => SetProperty(ref _drawerAd, value);
        }

        private string _drawerSoyad = string.Empty;
        public string DrawerSoyad
        {
            get => _drawerSoyad;
            set => SetProperty(ref _drawerSoyad, value);
        }

        private string _drawerPhone = string.Empty;
        public string DrawerPhone
        {
            get => _drawerPhone;
            set => SetProperty(ref _drawerPhone, value);
        }

        private string _drawerRole = "Technician";
        public string DrawerRole
        {
            get => _drawerRole;
            set
            {
                if (SetProperty(ref _drawerRole, value))
                {
                    foreach (var card in RoleCardOptions)
                        card.IsSelected = card.RoleKey.Equals(value, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        private bool _drawerIsActive = true;
        public bool DrawerIsActive
        {
            get => _drawerIsActive;
            set => SetProperty(ref _drawerIsActive, value);
        }

        private bool _drawerIsTechnician;
        public bool DrawerIsTechnician
        {
            get => _drawerIsTechnician;
            set => SetProperty(ref _drawerIsTechnician, value);
        }

        private string _drawerServiceArea = string.Empty;
        public string DrawerServiceArea
        {
            get => _drawerServiceArea;
            set => SetProperty(ref _drawerServiceArea, value);
        }

        private string _drawerVehiclePlate = string.Empty;
        public string DrawerVehiclePlate
        {
            get => _drawerVehiclePlate;
            set => SetProperty(ref _drawerVehiclePlate, value);
        }

        private decimal? _drawerMaxDiscountPercent;
        public decimal? DrawerMaxDiscountPercent
        {
            get => _drawerMaxDiscountPercent;
            set => SetProperty(ref _drawerMaxDiscountPercent, value);
        }

        private bool _drawerCanSellBelowCost;
        public bool DrawerCanSellBelowCost
        {
            get => _drawerCanSellBelowCost;
            set => SetProperty(ref _drawerCanSellBelowCost, value);
        }

        private bool _drawerCanViewFinance;
        public bool DrawerCanViewFinance
        {
            get => _drawerCanViewFinance;
            set => SetProperty(ref _drawerCanViewFinance, value);
        }

        private bool _drawerCanViewAnalytics;
        public bool DrawerCanViewAnalytics
        {
            get => _drawerCanViewAnalytics;
            set => SetProperty(ref _drawerCanViewAnalytics, value);
        }

        private bool _drawerCanDeleteRecords;
        public bool DrawerCanDeleteRecords
        {
            get => _drawerCanDeleteRecords;
            set => SetProperty(ref _drawerCanDeleteRecords, value);
        }

        private bool _drawerCanApprovePurchase;
        public bool DrawerCanApprovePurchase
        {
            get => _drawerCanApprovePurchase;
            set => SetProperty(ref _drawerCanApprovePurchase, value);
        }

        private bool _drawerCanAccessSettings;
        public bool DrawerCanAccessSettings
        {
            get => _drawerCanAccessSettings;
            set => SetProperty(ref _drawerCanAccessSettings, value);
        }

        // ======================== SMART PASSWORD HELPER ========================

        private string _drawerPassword = string.Empty;
        public string DrawerPassword
        {
            get => _drawerPassword;
            set
            {
                if (SetProperty(ref _drawerPassword, value))
                {
                    EvaluatePasswordStrength(value);
                }
            }
        }

        private bool _drawerMustChangePassword = true;
        public bool DrawerMustChangePassword
        {
            get => _drawerMustChangePassword;
            set => SetProperty(ref _drawerMustChangePassword, value);
        }

        private int _passwordStrengthScore;
        public int PasswordStrengthScore
        {
            get => _passwordStrengthScore;
            private set => SetProperty(ref _passwordStrengthScore, value);
        }

        private string _passwordStrengthLabel = "Zayıf";
        public string PasswordStrengthLabel
        {
            get => _passwordStrengthLabel;
            private set => SetProperty(ref _passwordStrengthLabel, value);
        }

        private string _passwordPolicyHint = "En az 8 karakter, büyük/küçük harf, rakam ve özel karakter.";
        public string PasswordPolicyHint
        {
            get => _passwordPolicyHint;
            private set => SetProperty(ref _passwordPolicyHint, value);
        }

        private void EvaluatePasswordStrength(string? password)
        {
            if (string.IsNullOrEmpty(password))
            {
                PasswordStrengthScore = 0;
                PasswordStrengthLabel = "Zayıf";
                PasswordPolicyHint = "En az 8 karakter, büyük/küçük harf, rakam ve özel karakter.";
                return;
            }

            int score = 0;
            if (password.Length >= UserPasswordPolicy.MinimumLength) score += 25;
            if (password.Length >= 12) score += 15;
            if (password.Any(char.IsUpper)) score += 15;
            if (password.Any(char.IsLower)) score += 15;
            if (password.Any(char.IsDigit)) score += 15;
            if (password.Any(c => !char.IsLetterOrDigit(c))) score += 15;

            PasswordStrengthScore = Math.Clamp(score, 0, 100);
            PasswordStrengthLabel = PasswordStrengthScore switch
            {
                >= 80 => "Güçlü",
                >= 50 => "Orta",
                _ => "Zayıf"
            };

            var policyError = UserPasswordPolicy.Validate(password);
            PasswordPolicyHint = policyError ?? "Parola güvenlik politikasına tam uyumlu.";
        }

        private void InitializeIam360()
        {
            EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
            LoadDirectoryUsersAsync(CancellationToken.None).SafeFireAndForget("UsersViewModel.LoadDirectoryUsersAsync");
        }

        private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
        {
            if (_isDisposed) return;
            if (!string.Equals(evt.Scope, "Users", StringComparison.OrdinalIgnoreCase)) return;

            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!_isDisposed)
                    LoadDirectoryUsersAsync(CancellationToken.None).SafeFireAndForget("UsersViewModel.OnWorkstationDataChanged");
            });
        }

        private void TriggerDebouncedDirectorySearch()
        {
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _searchDebounceCts = cts;
            _currentPage = 1;

            DebouncedSearchCoreAsync(cts.Token).SafeFireAndForget("UsersViewModel.DebouncedSearchCoreAsync");
        }

        private async Task DebouncedSearchCoreAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(250, ct);
                await LoadDirectoryUsersAsync(ct);
            }
            catch (OperationCanceledException)
            {
                // Yeni tuş vuruşunda iptal edildi.
            }
        }

        public async Task LoadDirectoryUsersAsync(CancellationToken ct)
        {
            if (_userReadService is null)
                return;

            IsBusy = true;
            try
            {
                var res = await _userReadService.GetUsersPagedAsync(
                    SearchText?.Trim(),
                    SelectedRoleFilterChip,
                    SelectedStatusFilterChip,
                    _currentPage,
                    DirectoryPageSize,
                    ct);

                if (ct.IsCancellationRequested || !res.IsSuccess || res.Value is null)
                    return;

                var page = res.Value;
                _totalFilteredCount = page.TotalCount;
                _totalPages = Math.Max(1, (int)Math.Ceiling(page.TotalCount / (double)page.PageSize));
                _currentPage = Math.Clamp(page.Page, 1, _totalPages);

                TotalUsersCount = page.Kpi.Total;
                ActiveUsersCount = page.Kpi.Active;
                LockedUsersCount = page.Kpi.Locked;
                AdminCount = page.Kpi.Admins;
                ActiveTechniciansCount = page.Kpi.Technicians;

                var selectedId = SelectedDirectoryUser?.Id;
                DirectoryUsers.Clear();
                foreach (var item in page.Items)
                    DirectoryUsers.Add(item);

                if (selectedId.HasValue)
                    SelectedDirectoryUser = DirectoryUsers.FirstOrDefault(u => u.Id == selectedId.Value);

                OnPropertyChanged(nameof(PageDisplay));
                OnPropertyChanged(nameof(CanGoPreviousPage));
                OnPropertyChanged(nameof(CanGoNextPage));
                PreviousPageCommand.NotifyCanExecuteChanged();
                NextPageCommand.NotifyCanExecuteChanged();
            }
            catch (OperationCanceledException)
            {
                // İptal edildi.
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Yükleme Hatası", $"Kullanıcı dizini yüklenemedi: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ======================== FILTER & PAGING COMMANDS ========================

        [RelayCommand]
        private void SelectRoleFilterChip(string? role) => SelectedRoleFilterChip = role ?? "Tümü";

        [RelayCommand]
        private void SelectStatusFilterChip(string? status) => SelectedStatusFilterChip = status ?? "Tümü";

        [RelayCommand]
        private void ClearFilters()
        {
            _searchText = string.Empty;
            OnPropertyChanged(nameof(SearchText));
            _selectedRoleFilterChip = "Tümü";
            OnPropertyChanged(nameof(SelectedRoleFilterChip));
            _selectedStatusFilterChip = "Tümü";
            OnPropertyChanged(nameof(SelectedStatusFilterChip));
            _currentPage = 1;
            LoadDirectoryUsersAsync(CancellationToken.None).SafeFireAndForget("UsersViewModel.ClearFilters");
        }

        [RelayCommand(CanExecute = nameof(CanGoPreviousPage))]
        private async Task PreviousPageAsync()
        {
            if (_currentPage <= 1) return;
            _currentPage--;
            await LoadDirectoryUsersAsync(CancellationToken.None);
        }

        [RelayCommand(CanExecute = nameof(CanGoNextPage))]
        private async Task NextPageAsync()
        {
            if (_currentPage >= _totalPages) return;
            _currentPage++;
            await LoadDirectoryUsersAsync(CancellationToken.None);
        }

        // ======================== SLIDE-OVER COMMANDS (0 ShowDialog) ========================

        [RelayCommand]
        private void OpenCreateUserDrawer()
        {
            if (!IsAdmin)
            {
                _toastService.ShowError("Yetkisiz İşlem", "Yeni kullanıcı oluşturmak için yönetici yetkisi gerekir.");
                return;
            }

            _drawerTargetUserId = 0;
            ActiveDrawerTabIndex = 0;
            DrawerMode = "CreateUser";
            DrawerTitle = "Yeni Kullanıcı Oluştur";
            DrawerSubtitle = "Rol kartı seçin, güçlü geçici parola üretin ve kaydedin.";
            DrawerStatusBanner = string.Empty;
            DrawerUsername = string.Empty;
            DrawerAd = string.Empty;
            DrawerSoyad = string.Empty;
            DrawerPhone = string.Empty;
            DrawerRole = "Technician";
            DrawerIsActive = true;
            DrawerIsTechnician = true;
            DrawerServiceArea = string.Empty;
            DrawerVehiclePlate = string.Empty;
            DrawerMaxDiscountPercent = null;
            DrawerCanSellBelowCost = false;
            DrawerCanViewFinance = false;
            DrawerCanViewAnalytics = false;
            DrawerCanDeleteRecords = false;
            DrawerCanApprovePurchase = false;
            DrawerCanAccessSettings = false;
            DrawerPassword = string.Empty;
            DrawerMustChangePassword = true;
            IsDrawerOpen = true;
        }

        [RelayCommand]
        private async Task OpenEditProfileDrawerAsync(UserDirectoryItemDto? item = null)
        {
            var target = item ?? SelectedDirectoryUser;
            if (!IsAdmin || target is null) return;

            SelectedDirectoryUser = target;
            _drawerTargetUserId = target.Id;
            ActiveDrawerTabIndex = 0;
            DrawerMode = "EditProfile";
            DrawerTitle = $"Profili Düzenle — {target.FullName}";
            DrawerSubtitle = $"@{target.Username} hesap bilgileri, rol ve operasyonel limitler";
            DrawerStatusBanner = string.Empty;
            DrawerUsername = target.Username;
            DrawerAd = target.Ad;
            DrawerSoyad = target.Soyad;
            DrawerPhone = target.Phone ?? string.Empty;
            DrawerRole = target.Role;
            DrawerIsActive = target.IsActive;
            DrawerIsTechnician = target.IsTechnician;
            DrawerMaxDiscountPercent = target.MaxDiscountPercent;
            DrawerCanSellBelowCost = target.CanSellBelowCost;
            DrawerCanViewFinance = target.CanViewFinance;
            DrawerCanViewAnalytics = target.CanViewAnalytics;
            DrawerCanDeleteRecords = target.CanDeleteRecords;
            DrawerCanApprovePurchase = target.CanApprovePurchase;
            DrawerCanAccessSettings = target.CanAccessSettings;
            DrawerServiceArea = string.Empty;
            DrawerVehiclePlate = string.Empty;
            DrawerAvatarPath = target.AvatarPath;
            DrawerIsLockedOut = target.IsLockedOut;
            _activitySearchText = string.Empty;
            OnPropertyChanged(nameof(ActivitySearchText));
            IsDrawerOpen = true;

            if (_userReadService is not null)
            {
                var detailRes = await _userReadService.GetUserDetailAsync(target.Id);
                if (detailRes.IsSuccess && detailRes.Value is not null)
                {
                    DrawerServiceArea = detailRes.Value.ServiceArea ?? string.Empty;
                    DrawerVehiclePlate = detailRes.Value.VehiclePlate ?? string.Empty;
                }
            }

            await LoadUserPermissionMatrixAsync(target.Id);
            await LoadUserSessionsAndActivityAsync(target.Id);
        }

        [RelayCommand]
        private void OpenResetPasswordDrawer(UserDirectoryItemDto? item = null)
        {
            var target = item ?? SelectedDirectoryUser;
            if (!IsAdmin || target is null) return;

            SelectedDirectoryUser = target;
            _drawerTargetUserId = target.Id;
            ActiveDrawerTabIndex = 0;
            DrawerMode = "ResetPassword";
            DrawerTitle = $"Parola Sıfırla — {target.FullName}";
            DrawerSubtitle = $"@{target.Username} için yeni parola belirleyin veya tek tıkla üretin.";
            DrawerStatusBanner = string.Empty;
            DrawerUsername = target.Username;
            DrawerPassword = string.Empty;
            DrawerMustChangePassword = true;
            IsDrawerOpen = true;
        }

        [RelayCommand]
        private void OpenConfirmDeactivateDrawer(UserDirectoryItemDto? item = null)
        {
            var target = item ?? SelectedDirectoryUser;
            if (!IsAdmin || target is null) return;

            if (target.Id == CurrentUser?.Id)
            {
                _toastService.ShowWarning("Engellendi", "Kendi hesabınızı pasife alamazsınız.");
                return;
            }

            SelectedDirectoryUser = target;
            _drawerTargetUserId = target.Id;
            ActiveDrawerTabIndex = 0;
            DrawerMode = "ConfirmDeactivate";
            DrawerTitle = "Hesabı Pasife Al";
            DrawerSubtitle = $"{target.FullName} (@{target.Username}) erişimi kapatılacak, kayıt geçmişi korunacaktır.";
            DrawerStatusBanner = "Bu işlem fiziksel silme yapmaz; aktif oturum damgası (SecurityStamp) yenilenir.";
            IsDrawerOpen = true;
        }

        [RelayCommand]
        private void CloseDrawer()
        {
            IsDrawerOpen = false;
            DrawerMode = string.Empty;
            DrawerPassword = string.Empty;
            DrawerStatusBanner = string.Empty;
        }

        [RelayCommand]
        private void SelectDrawerRoleCard(RoleCardOption? card)
        {
            if (card is null) return;
            DrawerRole = card.RoleKey;
            DrawerIsTechnician = card.RoleKey.Equals("Technician", StringComparison.OrdinalIgnoreCase);

            if (IsCreateMode)
            {
                DrawerCanViewFinance = card.RoleKey is "Admin" or "Accounting";
                DrawerCanViewAnalytics = card.RoleKey is "Admin" or "Accounting" or "Sales";
                DrawerCanApprovePurchase = card.RoleKey is "Admin" or "Warehouse";
                DrawerCanDeleteRecords = card.RoleKey is "Admin";
                DrawerCanAccessSettings = card.RoleKey is "Admin";
                DrawerCanSellBelowCost = card.RoleKey is "Admin";
            }
        }

        [RelayCommand]
        private void GenerateAndCopyTempPassword()
        {
            var tempPwd = PasswordPolicy.GenerateTemporaryPassword();
            DrawerPassword = tempPwd;
            DrawerMustChangePassword = true;
            try
            {
                Clipboard.SetText(tempPwd);
                DrawerStatusBanner = $"Geçici parola üretildi ve panoya kopyalandı: {tempPwd}";
                _toastService.ShowSuccess("Panoya Kopyalandı", "Güçlü geçici parola oluşturuldu ve panoya kopyalandı.");
            }
            catch
            {
                DrawerStatusBanner = $"Geçici parola üretildi: {tempPwd}";
            }
        }

        private bool CanSubmitDrawer() => !IsBusy && IsDrawerOpen && _userCommandService is not null;

        [RelayCommand(CanExecute = nameof(CanSubmitDrawer))]
        private async Task SubmitDrawerAsync()
        {
            if (_userCommandService is null)
            {
                _toastService.ShowError("Hata", "Kullanıcı komut servisi yapılandırılmamış.");
                return;
            }

            IsBusy = true;
            try
            {
                var actorName = CurrentUser?.Username ?? "Admin";
                var actorId = CurrentUser?.Id;

                if (DrawerMode == "CreateUser")
                {
                    var req = new CreateUserCommandRequest(
                        DrawerUsername,
                        DrawerPassword,
                        DrawerAd,
                        DrawerSoyad,
                        DrawerRole,
                        DrawerIsActive,
                        DrawerMustChangePassword,
                        DrawerIsTechnician,
                        DrawerPhone,
                        DrawerServiceArea,
                        null,
                        DrawerVehiclePlate,
                        DrawerMaxDiscountPercent,
                        DrawerCanSellBelowCost,
                        DrawerCanViewFinance,
                        DrawerCanViewAnalytics,
                        DrawerCanDeleteRecords,
                        DrawerCanApprovePurchase,
                        DrawerCanAccessSettings,
                        actorName);

                    var res = await _userCommandService.CreateUserAsync(req);
                    if (!res.IsSuccess)
                    {
                        DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Kullanıcı oluşturulamadı." : res.Error;
                        return;
                    }

                    _toastService.ShowSuccess("Kullanıcı Oluşturuldu", $"{DrawerAd} {DrawerSoyad} (@{DrawerUsername}) eklendi.");
                    CloseDrawer();
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
                else if (DrawerMode == "EditProfile")
                {
                    var req = new UpdateUserProfileRequest(
                        _drawerTargetUserId,
                        DrawerAd,
                        DrawerSoyad,
                        DrawerRole,
                        DrawerIsActive,
                        DrawerIsTechnician,
                        DrawerPhone,
                        DrawerServiceArea,
                        null,
                        DrawerVehiclePlate,
                        DrawerMaxDiscountPercent,
                        DrawerCanSellBelowCost,
                        DrawerCanViewFinance,
                        DrawerCanViewAnalytics,
                        DrawerCanDeleteRecords,
                        DrawerCanApprovePurchase,
                        DrawerCanAccessSettings,
                        actorId,
                        actorName);

                    var res = await _userCommandService.UpdateUserProfileAsync(req);
                    if (!res.IsSuccess)
                    {
                        DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Profil güncellenemedi." : res.Error;
                        return;
                    }

                    _toastService.ShowSuccess("Profil Güncellendi", $"{DrawerAd} {DrawerSoyad} bilgileri kaydedildi.");
                    CloseDrawer();
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
                else if (DrawerMode == "ResetPassword")
                {
                    var res = await _userCommandService.ResetPasswordAsync(
                        _drawerTargetUserId,
                        DrawerPassword,
                        DrawerMustChangePassword,
                        actorName);

                    if (!res.IsSuccess)
                    {
                        DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Parola sıfırlanamadı." : res.Error;
                        return;
                    }

                    _toastService.ShowSuccess("Parola Güncellendi", $"@{DrawerUsername} parolası güncellendi ve oturum damgası yenilendi.");
                    CloseDrawer();
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
                else if (DrawerMode == "ConfirmDeactivate")
                {
                    var res = await _userCommandService.SetUserActiveStatusAsync(
                        _drawerTargetUserId,
                        isActive: false,
                        actorUserId: actorId,
                        actorName: actorName);

                    if (!res.IsSuccess)
                    {
                        DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Hesap pasife alınamadı." : res.Error;
                        return;
                    }

                    _toastService.ShowSuccess("Pasife Alındı", "Kullanıcı hesabı güvenle pasife alındı.");
                    CloseDrawer();
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool CanRunRowAction(UserDirectoryItemDto? item) => !IsBusy && IsAdmin && (item ?? SelectedDirectoryUser) is not null;

        [RelayCommand(CanExecute = nameof(CanRunRowAction))]
        private async Task UnlockUserAsync(UserDirectoryItemDto? item = null)
        {
            var target = item ?? SelectedDirectoryUser;
            if (target is null || _userCommandService is null) return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.UnlockUserAsync(target.Id, CurrentUser?.Username ?? "Admin");
                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess("Kilit Açıldı", $"{target.FullName} hesap kilidi kaldırıldı.");
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
                else
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Kilit açılamadı." : res.Error);
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunRowAction))]
        private async Task ReactivateUserAsync(UserDirectoryItemDto? item = null)
        {
            var target = item ?? SelectedDirectoryUser;
            if (target is null || _userCommandService is null) return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.SetUserActiveStatusAsync(
                    target.Id,
                    isActive: true,
                    actorUserId: CurrentUser?.Id,
                    actorName: CurrentUser?.Username ?? "Admin");

                if (res.IsSuccess)
                {
                    _toastService.ShowSuccess("Aktifleştirildi", $"{target.FullName} hesabı tekrar aktifleştirildi.");
                    await LoadDirectoryUsersAsync(CancellationToken.None);
                }
                else
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Hesap aktifleştirilemedi." : res.Error);
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        public void Dispose()
        {
            if (_isDisposed) return;
            _isDisposed = true;
            EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
            _searchDebounceCts?.Cancel();
            _searchDebounceCts?.Dispose();
            _searchDebounceCts = null;
            _activityDebounceCts?.Cancel();
            _activityDebounceCts?.Dispose();
            _activityDebounceCts = null;
        }
    }
}
