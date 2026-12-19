using System.Collections.Generic;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Security;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IApplicationAuthorizationService
{
    bool IsAuthorized(ApplicationPermission permission);
    Result Authorize(ApplicationPermission permission);

    decimal? GetMaxDiscountPercent();
    bool CanApplyDiscount(decimal percent);
    bool CanSellBelowCost();
    bool CanAccessWarehouse(int warehouseId);
    IReadOnlyCollection<int>? GetAllowedWarehouseIds();
}
