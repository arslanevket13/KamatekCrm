using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Helpers;

namespace KamatekCrm.ViewModels
{
    public sealed class PermissionItemVm : ViewModelBase
    {
        private readonly Action _onChanged;
        private PermissionOverrideState _overrideState;
        private bool _roleDefault;

        public ApplicationPermission Permission { get; }
        public string GroupName { get; }
        public string DisplayName { get; }
        public string Description { get; }
        public PermissionOverrideState InitialOverrideState { get; private set; }

        public bool RoleDefault
        {
            get => _roleDefault;
            set
            {
                if (SetProperty(ref _roleDefault, value))
                {
                    OnPropertyChanged(nameof(RoleDefaultLabel));
                    OnPropertyChanged(nameof(EffectiveAllowed));
                    OnPropertyChanged(nameof(EffectiveStatusLabel));
                }
            }
        }

        public string RoleDefaultLabel => RoleDefault ? "Rol: Açık" : "Rol: Kapalı";

        public PermissionOverrideState OverrideState
        {
            get => _overrideState;
            set
            {
                if (SetProperty(ref _overrideState, value))
                {
                    OnPropertyChanged(nameof(IsDefaultState));
                    OnPropertyChanged(nameof(IsAllowState));
                    OnPropertyChanged(nameof(IsDenyState));
                    OnPropertyChanged(nameof(EffectiveAllowed));
                    OnPropertyChanged(nameof(EffectiveStatusLabel));
                    OnPropertyChanged(nameof(IsModified));
                    _onChanged();
                }
            }
        }

        public bool IsDefaultState => OverrideState == PermissionOverrideState.Default;
        public bool IsAllowState => OverrideState == PermissionOverrideState.Allow;
        public bool IsDenyState => OverrideState == PermissionOverrideState.Deny;

        public bool EffectiveAllowed => OverrideState switch
        {
            PermissionOverrideState.Allow => true,
            PermissionOverrideState.Deny => false,
            _ => RoleDefault
        };

        public string EffectiveStatusLabel => EffectiveAllowed ? "Aktif" : "Kapalı";
        public bool IsModified => OverrideState != InitialOverrideState;

        public PermissionItemVm(PermissionMatrixItemDto dto, Action onChanged)
        {
            _onChanged = onChanged;
            Permission = dto.Permission;
            GroupName = dto.GroupName;
            DisplayName = dto.DisplayName;
            Description = dto.Description;
            _roleDefault = dto.RoleDefault;
            _overrideState = dto.OverrideState;
            InitialOverrideState = dto.OverrideState;
        }

        public void MarkSaved()
        {
            InitialOverrideState = OverrideState;
            OnPropertyChanged(nameof(IsModified));
        }
    }

    public sealed class PermissionGroupVm
    {
        public string GroupName { get; }
        public ObservableCollection<PermissionItemVm> Items { get; }

        public PermissionGroupVm(string groupName, IEnumerable<PermissionItemVm> items)
        {
            GroupName = groupName;
            Items = new ObservableCollection<PermissionItemVm>(items);
        }
    }

    public sealed class WarehouseChipVm : ViewModelBase
    {
        private readonly Action _onChanged;
        private bool _isSelected;

        public int WarehouseId { get; }
        public string Name { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (SetProperty(ref _isSelected, value))
                    _onChanged();
            }
        }

        public WarehouseChipVm(int warehouseId, string name, bool isSelected, Action onChanged)
        {
            WarehouseId = warehouseId;
            Name = name;
            _isSelected = isSelected;
            _onChanged = onChanged;
        }
    }

    public partial class UsersViewModel
    {
        public ObservableCollection<PermissionGroupVm> PermissionGroups { get; } = new();
        public ObservableCollection<WarehouseChipVm> WarehouseScopeChips { get; } = new();
        public ObservableCollection<UserDirectoryItemDto> CloneSourceUsers { get; } = new();

        public ObservableCollection<string> QuickDiscountChips { get; } = new()
        {
            "%0", "%5", "%10", "%15", "%25", "Sınırsız"
        };

        private int _activeDrawerTabIndex;
        public int ActiveDrawerTabIndex
        {
            get => _activeDrawerTabIndex;
            set
            {
                if (SetProperty(ref _activeDrawerTabIndex, value))
                {
                    OnPropertyChanged(nameof(IsProfileDrawerTab));
                    OnPropertyChanged(nameof(IsPermissionsDrawerTab));
                    OnPropertyChanged(nameof(IsSessionsDrawerTab));
                    OnPropertyChanged(nameof(IsActivityDrawerTab));
                }
            }
        }

        public bool IsProfileDrawerTab => ActiveDrawerTabIndex == 0;
        public bool IsPermissionsDrawerTab => ActiveDrawerTabIndex == 1 && DrawerMode == "EditProfile";
        public bool ShowDrawerSubTabs => DrawerMode == "EditProfile";

        private decimal? _matrixMaxDiscountPercent;
        public decimal? MatrixMaxDiscountPercent
        {
            get => _matrixMaxDiscountPercent;
            set
            {
                if (SetProperty(ref _matrixMaxDiscountPercent, value))
                    RecalculatePermissionDirtyCount();
            }
        }

        private bool _matrixCanSellBelowCost;
        public bool MatrixCanSellBelowCost
        {
            get => _matrixCanSellBelowCost;
            set
            {
                if (SetProperty(ref _matrixCanSellBelowCost, value))
                    RecalculatePermissionDirtyCount();
            }
        }

        private bool _allWarehousesAllowed = true;
        public bool AllWarehousesAllowed
        {
            get => _allWarehousesAllowed;
            set
            {
                if (SetProperty(ref _allWarehousesAllowed, value))
                {
                    OnPropertyChanged(nameof(ShowWarehouseChipsGrid));
                    RecalculatePermissionDirtyCount();
                }
            }
        }

        public bool ShowWarehouseChipsGrid => !AllWarehousesAllowed;

        private UserDirectoryItemDto? _selectedCloneSourceUser;
        public UserDirectoryItemDto? SelectedCloneSourceUser
        {
            get => _selectedCloneSourceUser;
            set
            {
                if (SetProperty(ref _selectedCloneSourceUser, value))
                    ClonePermissionsFromSelectedUserCommand.NotifyCanExecuteChanged();
            }
        }

        private int _dirtyPermissionChangeCount;
        public int DirtyPermissionChangeCount
        {
            get => _dirtyPermissionChangeCount;
            private set
            {
                if (SetProperty(ref _dirtyPermissionChangeCount, value))
                {
                    OnPropertyChanged(nameof(HasDirtyPermissionChanges));
                    OnPropertyChanged(nameof(DirtyPermissionBadgeText));
                    SavePermissionsAndGuardrailsCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasDirtyPermissionChanges => DirtyPermissionChangeCount > 0;
        public string DirtyPermissionBadgeText => $"{DirtyPermissionChangeCount} değişiklik";

        private decimal? _initialMatrixMaxDiscount;
        private bool _initialMatrixSellBelowCost;
        private bool _initialAllWarehousesAllowed = true;
        private string _initialWarehouseSignature = string.Empty;

        private void RecalculatePermissionDirtyCount()
        {
            int count = PermissionGroups
                .SelectMany(g => g.Items)
                .Count(i => i.IsModified);

            if (MatrixMaxDiscountPercent != _initialMatrixMaxDiscount) count++;
            if (MatrixCanSellBelowCost != _initialMatrixSellBelowCost) count++;

            var currentWhSig = AllWarehousesAllowed
                ? "ALL"
                : string.Join(",", WarehouseScopeChips.Where(w => w.IsSelected).Select(w => w.WarehouseId).OrderBy(id => id));
            if (AllWarehousesAllowed != _initialAllWarehousesAllowed || currentWhSig != _initialWarehouseSignature)
                count++;

            DirtyPermissionChangeCount = count;
        }

        private async Task LoadUserPermissionMatrixAsync(int userId)
        {
            PermissionGroups.Clear();
            WarehouseScopeChips.Clear();
            CloneSourceUsers.Clear();
            SelectedCloneSourceUser = null;

            foreach (var u in DirectoryUsers.Where(x => x.Id != userId && x.IsActive))
                CloneSourceUsers.Add(u);

            if (_userReadService is null || userId <= 0)
                return;

            var res = await _userReadService.GetUserPermissionMatrixAsync(userId);
            if (!res.IsSuccess || res.Value is null)
            {
                DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Yetki matrisi yüklenemedi." : res.Error;
                return;
            }

            var matrix = res.Value;
            var grouped = matrix.Permissions
                .GroupBy(p => p.GroupName)
                .Select(g => new PermissionGroupVm(
                    g.Key,
                    g.Select(item => new PermissionItemVm(item, RecalculatePermissionDirtyCount))));

            foreach (var grp in grouped)
                PermissionGroups.Add(grp);

            _initialMatrixMaxDiscount = matrix.MaxDiscountPercent;
            _initialMatrixSellBelowCost = matrix.CanSellBelowCost;
            _initialAllWarehousesAllowed = matrix.AllowedWarehouseIds.Count == 0;
            _initialWarehouseSignature = _initialAllWarehousesAllowed
                ? "ALL"
                : string.Join(",", matrix.AllowedWarehouseIds.OrderBy(id => id));

            _matrixMaxDiscountPercent = matrix.MaxDiscountPercent;
            OnPropertyChanged(nameof(MatrixMaxDiscountPercent));
            _matrixCanSellBelowCost = matrix.CanSellBelowCost;
            OnPropertyChanged(nameof(MatrixCanSellBelowCost));
            _allWarehousesAllowed = _initialAllWarehousesAllowed;
            OnPropertyChanged(nameof(AllWarehousesAllowed));
            OnPropertyChanged(nameof(ShowWarehouseChipsGrid));

            foreach (var wh in matrix.Warehouses)
                WarehouseScopeChips.Add(new WarehouseChipVm(wh.WarehouseId, wh.Name, wh.IsSelected, RecalculatePermissionDirtyCount));

            RecalculatePermissionDirtyCount();
        }

        [RelayCommand]
        private void SwitchDrawerTab(string? tabIndexStr)
        {
            if (int.TryParse(tabIndexStr, out var idx))
                ActiveDrawerTabIndex = Math.Clamp(idx, 0, 3);
        }

        [RelayCommand]
        private async Task OpenPermissionsDrawerAsync(UserDirectoryItemDto? item = null)
        {
            await OpenEditProfileDrawerAsync(item);
            if (IsDrawerOpen)
                ActiveDrawerTabIndex = 1;
        }

        [RelayCommand]
        private void SetPermissionDefault(PermissionItemVm? item)
        {
            if (item is not null)
                item.OverrideState = PermissionOverrideState.Default;
        }

        [RelayCommand]
        private void SetPermissionAllow(PermissionItemVm? item)
        {
            if (item is not null)
                item.OverrideState = PermissionOverrideState.Allow;
        }

        [RelayCommand]
        private void SetPermissionDeny(PermissionItemVm? item)
        {
            if (item is not null)
                item.OverrideState = PermissionOverrideState.Deny;
        }

        [RelayCommand]
        private void SelectQuickDiscountChip(string? chip)
        {
            if (string.IsNullOrWhiteSpace(chip)) return;
            if (chip.Equals("Sınırsız", StringComparison.OrdinalIgnoreCase))
            {
                MatrixMaxDiscountPercent = null;
                return;
            }

            var numeric = chip.Replace("%", string.Empty).Trim();
            if (decimal.TryParse(numeric, out var val))
                MatrixMaxDiscountPercent = val;
        }

        [RelayCommand]
        private void ToggleWarehouseChip(WarehouseChipVm? chip)
        {
            if (chip is null) return;
            chip.IsSelected = !chip.IsSelected;
        }

        [RelayCommand]
        private void ApplyRoleTemplatePreview()
        {
            foreach (var item in PermissionGroups.SelectMany(g => g.Items))
                item.RoleDefault = RolePermissionTemplates.HasRoleDefault(DrawerRole, item.Permission);

            RecalculatePermissionDirtyCount();
        }

        [RelayCommand]
        private void ResetOverridesToRoleDefault()
        {
            foreach (var item in PermissionGroups.SelectMany(g => g.Items))
                item.OverrideState = PermissionOverrideState.Default;

            RecalculatePermissionDirtyCount();
            DrawerStatusBanner = "Tüm izin istisnaları rol varsayılanına sıfırlandı (kaydetmek için 'Yetkileri Kaydet' tıklayın).";
        }

        private bool CanClonePermissions() => !IsBusy && SelectedCloneSourceUser is not null && _drawerTargetUserId > 0 && _userCommandService is not null;

        [RelayCommand(CanExecute = nameof(CanClonePermissions))]
        private async Task ClonePermissionsFromSelectedUserAsync()
        {
            if (SelectedCloneSourceUser is null || _userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.ClonePermissionsFromUserAsync(
                    SelectedCloneSourceUser.Id,
                    _drawerTargetUserId,
                    CurrentUser?.Id,
                    CurrentUser?.Username ?? "Admin");

                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Yetkiler kopyalanamadı." : res.Error;
                    return;
                }

                _toastService.ShowSuccess("Yetkiler Kopyalandı", $"{SelectedCloneSourceUser.FullName} yetki ve limitleri aktarıldı.");
                DrawerStatusBanner = $"{SelectedCloneSourceUser.FullName} yetki ve limitleri başarıyla uygulandı.";
                await LoadUserPermissionMatrixAsync(_drawerTargetUserId);
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool CanSavePermissionsAndGuardrails() => !IsBusy && _drawerTargetUserId > 0 && _userCommandService is not null;

        [RelayCommand(CanExecute = nameof(CanSavePermissionsAndGuardrails))]
        private async Task SavePermissionsAndGuardrailsAsync()
        {
            if (_userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var overrides = PermissionGroups
                    .SelectMany(g => g.Items)
                    .Select(i => new PermissionOverrideInput(i.Permission, i.OverrideState))
                    .ToList();

                var allowedWarehouses = AllWarehousesAllowed
                    ? new List<int>()
                    : WarehouseScopeChips.Where(w => w.IsSelected).Select(w => w.WarehouseId).ToList();

                var res = await _userCommandService.SaveUserPermissionsAndGuardrailsAsync(
                    _drawerTargetUserId,
                    overrides,
                    MatrixMaxDiscountPercent,
                    MatrixCanSellBelowCost,
                    allowedWarehouses,
                    CurrentUser?.Id,
                    CurrentUser?.Username ?? "Admin");

                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Yetkiler kaydedilemedi." : res.Error;
                    return;
                }

                foreach (var item in PermissionGroups.SelectMany(g => g.Items))
                    item.MarkSaved();

                _initialMatrixMaxDiscount = MatrixMaxDiscountPercent;
                _initialMatrixSellBelowCost = MatrixCanSellBelowCost;
                _initialAllWarehousesAllowed = AllWarehousesAllowed;
                _initialWarehouseSignature = AllWarehousesAllowed
                    ? "ALL"
                    : string.Join(",", allowedWarehouses.OrderBy(id => id));
                RecalculatePermissionDirtyCount();

                _toastService.ShowSuccess("Yetkiler Kaydedildi", "Yetki matrisi ve operasyonel limitler güncellendi.");
                DrawerStatusBanner = "Yetki matrisi ve operasyonel limitler kaydedildi (oturum damgası yenilendi).";
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
