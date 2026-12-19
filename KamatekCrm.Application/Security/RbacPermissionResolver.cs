using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Security;

/// <summary>
/// Tek merkezli RBAC & Operasyonel Korkuluk çözümleyicisi (WPF = Web API %100 ortak).
/// Öncelik sırası: Explicit Deny > Explicit Allow > Role Template > Legacy Boolean.
/// </summary>
public static class RbacPermissionResolver
{
    public const decimal DefaultNonAdminMaxDiscountPercent = 15m;

    // @anchor: iam360-unified-rbac-evaluator
    public static bool EvaluatePermission(
        User? user,
        ApplicationPermission permission,
        IReadOnlyDictionary<ApplicationPermission, bool>? overrides = null,
        bool isDeveloperAccount = false)
    {
        if (user is null || !user.IsActive)
            return false;

        if (permission == ApplicationPermission.AccessDiagnostics)
            return isDeveloperAccount;

        // 1 & 2. Explicit Deny > Explicit Allow
        if (overrides is not null && overrides.TryGetValue(permission, out var explicitAllowed))
            return explicitAllowed;

        // 3. Role Template
        if (RolePermissionTemplates.HasRoleDefault(user.Role, permission))
            return true;

        // 4. Legacy Boolean Fallback (geriye dönük uyumluluk)
        return EvaluateLegacyBoolean(user, permission);
    }

    public static bool EvaluatePermissionByRoleAndOverrides(
        string? role,
        ApplicationPermission permission,
        IReadOnlyDictionary<ApplicationPermission, bool>? overrides = null,
        bool isDeveloperAccount = false)
    {
        if (permission == ApplicationPermission.AccessDiagnostics)
            return isDeveloperAccount;

        if (overrides is not null && overrides.TryGetValue(permission, out var explicitAllowed))
            return explicitAllowed;

        return RolePermissionTemplates.HasRoleDefault(role, permission);
    }

    public static decimal? GetEffectiveMaxDiscountPercent(User? user)
    {
        if (user is null)
            return 0m;

        if (RolePermissionTemplates.IsAdminRole(user.Role))
            return user.MaxDiscountPercent ?? 100m;

        return user.MaxDiscountPercent;
    }

    public static bool EvaluateDiscountAllowed(
        User? user,
        decimal requestedPercent,
        decimal fallbackNonAdminCap = DefaultNonAdminMaxDiscountPercent)
    {
        if (requestedPercent <= 0m)
            return true;

        if (user is null || !user.IsActive)
            return false;

        if (RolePermissionTemplates.IsAdminRole(user.Role))
        {
            var adminCap = user.MaxDiscountPercent ?? 100m;
            return requestedPercent <= adminCap;
        }

        var cap = user.MaxDiscountPercent ?? fallbackNonAdminCap;
        return requestedPercent <= cap;
    }

    public static bool EvaluateSellBelowCostAllowed(User? user)
    {
        if (user is null || !user.IsActive)
            return false;

        return RolePermissionTemplates.IsAdminRole(user.Role) || user.CanSellBelowCost;
    }

    public static IReadOnlyCollection<int>? ParseAllowedWarehouseIds(string? allowedWarehouseIdsJson)
    {
        if (string.IsNullOrWhiteSpace(allowedWarehouseIdsJson))
            return null;

        try
        {
            var ids = JsonSerializer.Deserialize<int[]>(allowedWarehouseIdsJson);
            if (ids is null || ids.Length == 0)
                return null;

            return ids.Where(id => id > 0).Distinct().ToArray();
        }
        catch
        {
            return null;
        }
    }

    public static bool EvaluateWarehouseAllowed(User? user, int warehouseId)
    {
        if (warehouseId <= 0)
            return true;

        if (user is null || !user.IsActive)
            return false;

        if (RolePermissionTemplates.IsAdminRole(user.Role))
            return true;

        var allowed = ParseAllowedWarehouseIds(user.AllowedWarehouseIdsJson);
        return allowed is null || allowed.Contains(warehouseId);
    }

    private static bool EvaluateLegacyBoolean(User user, ApplicationPermission permission) => permission switch
    {
        ApplicationPermission.ViewFinance => user.CanViewFinance,
        ApplicationPermission.ViewCustomerIdentityData => user.CanViewFinance,
        ApplicationPermission.ViewCosts => user.CanViewFinance || user.CanApprovePurchase,
        ApplicationPermission.ApprovePurchase => user.CanApprovePurchase,
        ApplicationPermission.DeleteRecords => user.CanDeleteRecords,
        ApplicationPermission.AdjustInventory => user.CanDeleteRecords,
        ApplicationPermission.ProcessReturns => user.CanDeleteRecords,
        ApplicationPermission.AccessSettings => user.CanAccessSettings,
        _ => false
    };
}
