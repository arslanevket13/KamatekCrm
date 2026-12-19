using System.Collections.Generic;
using System.Linq;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;

namespace KamatekCrm.ApplicationCore.Services;

public sealed class ApplicationAuthorizationService : IApplicationAuthorizationService
{
    private readonly ICurrentUserContext _currentUser;

    public ApplicationAuthorizationService(ICurrentUserContext currentUser)
    {
        _currentUser = currentUser;
    }

    public bool IsAuthorized(ApplicationPermission permission) =>
        _currentUser.IsAuthenticated && _currentUser.HasPermission(permission);

    public Result Authorize(ApplicationPermission permission)
    {
        if (!_currentUser.IsAuthenticated)
        {
            return Result.Failure("Bu işlem için oturum açılmalıdır.");
        }

        return _currentUser.HasPermission(permission)
            ? Result.Success()
            : Result.Failure($"'{GetDisplayName(permission)}' işlemi için yetkiniz bulunmuyor.");
    }

    public decimal? GetMaxDiscountPercent()
    {
        if (!_currentUser.IsAuthenticated)
            return 0m;

        if (_currentUser.MaxDiscountPercent.HasValue)
            return _currentUser.MaxDiscountPercent.Value;

        return RolePermissionTemplates.IsAdminRole(_currentUser.Role) ? 100m : null;
    }

    public bool CanApplyDiscount(decimal percent)
    {
        if (percent <= 0m)
            return true;

        if (!_currentUser.IsAuthenticated)
            return false;

        var cap = GetMaxDiscountPercent() ?? RbacPermissionResolver.DefaultNonAdminMaxDiscountPercent;
        return percent <= cap;
    }

    public bool CanSellBelowCost() =>
        _currentUser.IsAuthenticated && _currentUser.CanSellBelowCost;

    public bool CanAccessWarehouse(int warehouseId)
    {
        if (warehouseId <= 0)
            return true;

        if (!_currentUser.IsAuthenticated)
            return false;

        if (RolePermissionTemplates.IsAdminRole(_currentUser.Role))
            return true;

        var allowed = _currentUser.AllowedWarehouseIds;
        return allowed is null || allowed.Count == 0 || allowed.Contains(warehouseId);
    }

    public IReadOnlyCollection<int>? GetAllowedWarehouseIds() =>
        _currentUser.IsAuthenticated ? _currentUser.AllowedWarehouseIds : null;

    private static string GetDisplayName(ApplicationPermission permission) => permission switch
    {
        ApplicationPermission.ManageServiceJobs => "Servis işi yönetimi",
        ApplicationPermission.ExecuteSales => "Satış tamamlama",
        ApplicationPermission.AdjustInventory => "Stok değiştirme",
        ApplicationPermission.ApprovePurchase => "Satın alma onayı",
        ApplicationPermission.ViewFinance => "Finans erişimi",
        ApplicationPermission.DeleteRecords => "Kayıt silme",
        ApplicationPermission.AccessSettings => "Sistem ayarları",
        ApplicationPermission.ManageUsers => "Kullanıcı yönetimi",
        ApplicationPermission.ViewCustomerContactData => "Müşteri iletişim bilgileri",
        ApplicationPermission.ViewCustomerIdentityData => "Müşteri kimlik ve vergi bilgileri",
        ApplicationPermission.ProcessReturns => "Satış ve satın alma iadesi",
        ApplicationPermission.ManageQuotes => "Proje teklifi yönetimi",
        ApplicationPermission.AccessDiagnostics => "Geliştirici tanılama merkezi",
        ApplicationPermission.ViewCosts => "Alış maliyeti ve kâr marjı görüntüleme",
        _ => permission.ToString()
    };
}
