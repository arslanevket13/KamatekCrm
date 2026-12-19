using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.API.Services;

/// <summary>
/// ASP.NET Core HttpContext ClaimsPrincipal üzerinden tek merkezli RbacPermissionResolver köprüsü (WPF = API).
/// </summary>
public sealed class ApiCurrentUserContext : ICurrentUserContext
{
    private const string SnapshotCacheKey = "__Kamatek_ApiCurrentUserSnapshot";
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly IDbContextFactory<AppDbContext>? _dbContextFactory;

    private sealed record UserRbacSnapshot(
        User? User,
        IReadOnlyDictionary<ApplicationPermission, bool>? Overrides);

    public ApiCurrentUserContext(
        IHttpContextAccessor httpContextAccessor,
        IDbContextFactory<AppDbContext>? dbContextFactory = null)
    {
        _httpContextAccessor = httpContextAccessor;
        _dbContextFactory = dbContextFactory;
    }

    private ClaimsPrincipal? Principal => _httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public int? UserId
    {
        get
        {
            var raw = Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                      ?? Principal?.FindFirstValue("sub");
            return int.TryParse(raw, out var id) ? id : null;
        }
    }

    public string Username => Principal?.Identity?.Name ?? "API";

    public string Role => Principal?.FindFirstValue(ClaimTypes.Role) ?? "Viewer";

    public decimal? MaxDiscountPercent =>
        RbacPermissionResolver.GetEffectiveMaxDiscountPercent(GetRequestSnapshot()?.User);

    public bool CanSellBelowCost
    {
        get
        {
            var user = GetRequestSnapshot()?.User;
            return user is not null
                ? RbacPermissionResolver.EvaluateSellBelowCostAllowed(user)
                : RolePermissionTemplates.IsAdminRole(Role);
        }
    }

    public IReadOnlyCollection<int>? AllowedWarehouseIds =>
        RbacPermissionResolver.ParseAllowedWarehouseIds(GetRequestSnapshot()?.User?.AllowedWarehouseIdsJson);

    public bool HasPermission(ApplicationPermission permission)
    {
        if (!IsAuthenticated) return false;

        var snapshot = GetRequestSnapshot();
        if (snapshot?.User is not null)
        {
            return RbacPermissionResolver.EvaluatePermission(snapshot.User, permission, snapshot.Overrides);
        }

        // DB snapshot yoksa JWT claim + standart rol şablonu
        Dictionary<ApplicationPermission, bool>? claimOverrides = null;
        if (Principal?.HasClaim("permission", permission.ToString()) == true)
        {
            claimOverrides = new Dictionary<ApplicationPermission, bool> { [permission] = true };
        }

        return RbacPermissionResolver.EvaluatePermissionByRoleAndOverrides(Role, permission, claimOverrides);
    }

    private UserRbacSnapshot? GetRequestSnapshot()
    {
        var httpContext = _httpContextAccessor.HttpContext;
        if (httpContext is null || _dbContextFactory is null || UserId is not int userId || userId <= 0)
            return null;

        if (httpContext.Items.TryGetValue(SnapshotCacheKey, out var cached) && cached is UserRbacSnapshot snap)
            return snap;

        try
        {
            using var ctx = _dbContextFactory.CreateDbContext();
            var user = ctx.Users.AsNoTracking().FirstOrDefault(u => u.Id == userId && !u.IsDeleted);
            if (user is null)
                return null;

            var rows = ctx.UserPermissionOverrides.AsNoTracking()
                .Where(o => o.UserId == userId)
                .ToList();

            var map = new Dictionary<ApplicationPermission, bool>();
            foreach (var row in rows)
            {
                if (Enum.TryParse<ApplicationPermission>(row.Permission, ignoreCase: true, out var perm))
                    map[perm] = row.IsAllowed;
            }

            var created = new UserRbacSnapshot(user, map);
            httpContext.Items[SnapshotCacheKey] = created;
            return created;
        }
        catch
        {
            return null;
        }
    }
}
