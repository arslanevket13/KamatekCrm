using System;
using System.Collections.Generic;
using System.Linq;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Configuration;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services;

/// <summary>
/// WPF oturumunu Application katmanının tek merkezli RBAC & Korkuluk motoruna (RbacPermissionResolver) uyarlar.
/// </summary>
public sealed class DesktopCurrentUserContext : ICurrentUserContext
{
    private readonly IAuthService _authService;
    private readonly DiagnosticOptions? _diagnosticOptions;
    private readonly IDbContextFactory<AppDbContext>? _dbContextFactory;
    private readonly object _cacheLock = new();
    private int _cachedOverridesUserId;
    private IReadOnlyDictionary<ApplicationPermission, bool>? _cachedOverrides;

    public DesktopCurrentUserContext(
        IAuthService authService,
        DiagnosticOptions? diagnosticOptions = null,
        IDbContextFactory<AppDbContext>? dbContextFactory = null)
    {
        _authService = authService;
        _diagnosticOptions = diagnosticOptions;
        _dbContextFactory = dbContextFactory;

        EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
    }

    public bool IsAuthenticated => _authService.IsLoggedIn;
    public int? UserId => _authService.CurrentUser?.Id;
    public string Username => _authService.CurrentUser?.Username ?? "Sistem";
    public string Role => _authService.CurrentUser?.Role ?? string.Empty;

    public decimal? MaxDiscountPercent =>
        RbacPermissionResolver.GetEffectiveMaxDiscountPercent(_authService.CurrentUser);

    public bool CanSellBelowCost =>
        RbacPermissionResolver.EvaluateSellBelowCostAllowed(_authService.CurrentUser);

    public IReadOnlyCollection<int>? AllowedWarehouseIds =>
        RbacPermissionResolver.ParseAllowedWarehouseIds(_authService.CurrentUser?.AllowedWarehouseIdsJson);

    public bool HasPermission(ApplicationPermission permission)
    {
        if (permission == ApplicationPermission.AccessDiagnostics)
            return IsListedDeveloperAccount();

        var user = _authService.CurrentUser;
        if (user is null)
            return false;

        var overrides = GetOrLoadOverrides(user.Id);
        return RbacPermissionResolver.EvaluatePermission(user, permission, overrides, IsListedDeveloperAccount());
    }

    private IReadOnlyDictionary<ApplicationPermission, bool>? GetOrLoadOverrides(int userId)
    {
        if (_dbContextFactory is null || userId <= 0)
            return null;

        lock (_cacheLock)
        {
            if (_cachedOverridesUserId == userId && _cachedOverrides is not null)
                return _cachedOverrides;
        }

        try
        {
            using var ctx = _dbContextFactory.CreateDbContext();
            var rows = ctx.UserPermissionOverrides.AsNoTracking()
                .Where(o => o.UserId == userId)
                .ToList();

            var map = new Dictionary<ApplicationPermission, bool>();
            foreach (var row in rows)
            {
                if (Enum.TryParse<ApplicationPermission>(row.Permission, ignoreCase: true, out var perm))
                    map[perm] = row.IsAllowed;
            }

            lock (_cacheLock)
            {
                _cachedOverridesUserId = userId;
                _cachedOverrides = map;
            }

            return map;
        }
        catch
        {
            return null;
        }
    }

    private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
    {
        if (!string.Equals(evt.Scope, "Users", StringComparison.OrdinalIgnoreCase))
            return;

        lock (_cacheLock)
        {
            _cachedOverridesUserId = 0;
            _cachedOverrides = null;
        }
    }

    private bool IsListedDeveloperAccount()
    {
        var username = _authService.CurrentUser?.Username;
        if (string.IsNullOrWhiteSpace(username))
            return false;

        var accounts = _diagnosticOptions?.DeveloperAccounts;
        return accounts is { Count: > 0 } &&
               accounts.Any(account => string.Equals(account, username, StringComparison.OrdinalIgnoreCase));
    }

    public bool HasRole(string role) =>
        RolePermissionTemplates.IsAdminRole(Role) ||
        string.Equals(RolePermissionTemplates.NormalizeRole(Role), RolePermissionTemplates.NormalizeRole(role), StringComparison.OrdinalIgnoreCase);

    public void EnsureAuthorized(ApplicationPermission permission)
    {
        if (!IsAuthenticated)
            throw new UnauthorizedAccessException("Bu işlem için oturum açılmalıdır.");

        if (!HasPermission(permission))
            throw new UnauthorizedAccessException($"Bu işlem için yetkiniz bulunmuyor ({permission}).");
    }

    public void EnsureRole(params string[] allowedRoles)
    {
        if (!IsAuthenticated)
            throw new UnauthorizedAccessException("Bu işlem için oturum açılmalıdır.");

        if (RolePermissionTemplates.IsAdminRole(Role))
            return;

        var normalizedCurrent = RolePermissionTemplates.NormalizeRole(Role);
        if (allowedRoles.Any(r => string.Equals(normalizedCurrent, RolePermissionTemplates.NormalizeRole(r), StringComparison.OrdinalIgnoreCase)))
            return;

        throw new UnauthorizedAccessException("Bu işlem için yetkiniz bulunmuyor.");
    }
}
