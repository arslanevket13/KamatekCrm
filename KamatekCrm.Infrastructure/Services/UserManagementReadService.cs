using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class UserManagementReadService : IUserManagementReadService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public UserManagementReadService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    // @anchor: iam360-users-paged-read
    public async Task<Result<UserDirectoryPageDto>> GetUsersPagedAsync(
        string? search = null,
        string? roleFilter = null,
        string? statusFilter = null,
        int page = 1,
        int pageSize = 40,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);
        var nowUtc = DateTime.UtcNow;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var baseQuery = ctx.Users.AsNoTracking().Where(u => !u.IsDeleted);

        // KPI sayıları (tamamı SQL aggregate)
        var totalAll = await baseQuery.CountAsync(ct);
        var activeAll = await baseQuery.CountAsync(u => u.IsActive, ct);
        var lockedAll = await baseQuery.CountAsync(u => u.LockoutEndUtc != null && u.LockoutEndUtc > nowUtc, ct);
        var adminsAll = await baseQuery.CountAsync(u => u.IsActive && u.Role.ToLower() == "admin", ct);
        var techsAll = await baseQuery.CountAsync(u => u.IsActive && (u.IsTechnician || u.Role.ToLower() == "technician"), ct);
        var kpi = new UserDirectoryKpiDto(totalAll, activeAll, lockedAll, adminsAll, techsAll);

        var query = baseQuery;

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(u =>
                u.Username.ToLower().Contains(term) ||
                u.Ad.ToLower().Contains(term) ||
                u.Soyad.ToLower().Contains(term) ||
                (u.Phone != null && u.Phone.ToLower().Contains(term)));
        }

        if (!string.IsNullOrWhiteSpace(roleFilter) &&
            !roleFilter.Equals("Tümü", StringComparison.OrdinalIgnoreCase) &&
            !roleFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var roleLower = roleFilter.Trim().ToLowerInvariant();
            query = query.Where(u => u.Role.ToLower() == roleLower);
        }

        if (!string.IsNullOrWhiteSpace(statusFilter) &&
            !statusFilter.Equals("Tümü", StringComparison.OrdinalIgnoreCase) &&
            !statusFilter.Equals("All", StringComparison.OrdinalIgnoreCase))
        {
            var st = statusFilter.Trim();
            if (st.Equals("Active", StringComparison.OrdinalIgnoreCase) || st.Equals("Aktif", StringComparison.OrdinalIgnoreCase))
                query = query.Where(u => u.IsActive && (u.LockoutEndUtc == null || u.LockoutEndUtc <= nowUtc));
            else if (st.Equals("Locked", StringComparison.OrdinalIgnoreCase) || st.Equals("Kilitli", StringComparison.OrdinalIgnoreCase))
                query = query.Where(u => u.LockoutEndUtc != null && u.LockoutEndUtc > nowUtc);
            else if (st.Equals("Inactive", StringComparison.OrdinalIgnoreCase) || st.Equals("Pasif", StringComparison.OrdinalIgnoreCase))
                query = query.Where(u => !u.IsActive);
        }

        var filteredTotal = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(u => u.IsActive)
            .ThenBy(u => u.Ad)
            .ThenBy(u => u.Soyad)
            .ThenBy(u => u.Id)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Select(u => new UserDirectoryItemDto(
                u.Id,
                u.Username,
                u.Ad,
                u.Soyad,
                (u.Ad + " " + u.Soyad).Trim(),
                u.Role,
                u.IsActive,
                u.IsTechnician,
                u.LockoutEndUtc != null && u.LockoutEndUtc > nowUtc,
                u.LockoutEndUtc,
                u.FailedLoginCount,
                u.MustChangePassword,
                u.LastLoginDate,
                u.CreatedDate,
                u.Phone,
                u.AvatarPath,
                u.MaxDiscountPercent,
                u.CanSellBelowCost,
                u.CanViewFinance,
                u.CanViewAnalytics,
                u.CanDeleteRecords,
                u.CanApprovePurchase,
                u.CanAccessSettings))
            .ToListAsync(ct);

        return Result.Success(new UserDirectoryPageDto(items, filteredTotal, safePage, safePageSize, kpi));
    }

    public async Task<Result<UserDetail360Dto>> GetUserDetailAsync(
        int userId,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Failure<UserDetail360Dto>("Geçerli bir kullanıcı kimliği gereklidir.");

        var nowUtc = DateTime.UtcNow;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var user = await ctx.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId && !u.IsDeleted, ct);

        if (user is null)
            return Result.Failure<UserDetail360Dto>($"Kullanıcı bulunamadı (ID: {userId}).");

        var activeSessionCount = await ctx.UserSessions.AsNoTracking()
            .CountAsync(s => s.UserId == userId && s.RevokedAtUtc == null, ct);

        var overrideCount = await ctx.UserPermissionOverrides.AsNoTracking()
            .CountAsync(o => o.UserId == userId, ct);

        var profile = new UserDirectoryItemDto(
            user.Id,
            user.Username,
            user.Ad,
            user.Soyad,
            user.FullName,
            user.Role,
            user.IsActive,
            user.IsTechnician,
            user.LockoutEndUtc.HasValue && user.LockoutEndUtc.Value > nowUtc,
            user.LockoutEndUtc,
            user.FailedLoginCount,
            user.MustChangePassword,
            user.LastLoginDate,
            user.CreatedDate,
            user.Phone,
            user.AvatarPath,
            user.MaxDiscountPercent,
            user.CanSellBelowCost,
            user.CanViewFinance,
            user.CanViewAnalytics,
            user.CanDeleteRecords,
            user.CanApprovePurchase,
            user.CanAccessSettings);

        return Result.Success(new UserDetail360Dto(
            profile,
            user.ServiceArea,
            user.ExpertiseAreas,
            user.VehiclePlate,
            user.AllowedWarehouseIdsJson,
            activeSessionCount,
            overrideCount));
    }

    public async Task<Result<UserPermissionMatrixDto>> GetUserPermissionMatrixAsync(
        int userId,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Failure<UserPermissionMatrixDto>("Geçerli bir kullanıcı kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var user = await ctx.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure<UserPermissionMatrixDto>($"Kullanıcı bulunamadı (ID: {userId}).");

        var overrideRows = await ctx.UserPermissionOverrides.AsNoTracking()
            .Where(o => o.UserId == userId)
            .ToListAsync(ct);

        var overrideMap = new Dictionary<ApplicationPermission, bool>();
        foreach (var row in overrideRows)
        {
            if (Enum.TryParse<ApplicationPermission>(row.Permission, ignoreCase: true, out var perm))
                overrideMap[perm] = row.IsAllowed;
        }

        var items = RolePermissionTemplates.AllPermissions
            .Select(desc =>
            {
                var roleDefault = RolePermissionTemplates.HasRoleDefault(user.Role, desc.Permission);
                var overrideState = overrideMap.TryGetValue(desc.Permission, out var isAllowed)
                    ? (isAllowed ? PermissionOverrideState.Allow : PermissionOverrideState.Deny)
                    : PermissionOverrideState.Default;
                var effective = RbacPermissionResolver.EvaluatePermission(user, desc.Permission, overrideMap);

                return new PermissionMatrixItemDto(
                    desc.Permission,
                    desc.GroupName,
                    desc.DisplayName,
                    desc.Description,
                    roleDefault,
                    overrideState,
                    effective);
            })
            .ToList();

        var allowedIds = (RbacPermissionResolver.ParseAllowedWarehouseIds(user.AllowedWarehouseIdsJson) ?? Array.Empty<int>()).ToList();
        var allowedSet = new HashSet<int>(allowedIds);

        var warehouses = await ctx.Warehouses.AsNoTracking()
            .Where(w => w.IsActive)
            .OrderBy(w => w.Name)
            .Take(200)
            .Select(w => new WarehouseScopeItemDto(
                w.Id,
                w.Name,
                allowedSet.Contains(w.Id)))
            .ToListAsync(ct);

        return Result.Success(new UserPermissionMatrixDto(
            user.Id,
            user.Username,
            user.FullName,
            user.Role,
            items,
            user.MaxDiscountPercent,
            user.CanSellBelowCost,
            allowedIds,
            warehouses));
    }

    public async Task<Result<IReadOnlyList<UserSessionDto>>> GetUserSessionsAsync(
        int userId,
        int take = 30,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Success<IReadOnlyList<UserSessionDto>>(Array.Empty<UserSessionDto>());

        var safeTake = Math.Clamp(take, 1, 100);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var rows = await ctx.UserSessions.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.RevokedAtUtc != null)
            .ThenByDescending(s => s.LastSeenAtUtc)
            .Take(safeTake)
            .Select(s => new UserSessionDto(
                s.Id,
                s.UserId,
                s.ClientType,
                s.DeviceName,
                s.IpAddress,
                s.CreatedAtUtc,
                s.LastSeenAtUtc,
                s.RevokedAtUtc,
                s.RevokedBy))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<UserSessionDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<UserActivityItemDto>>> GetUserActivityTimelineAsync(
        int userId,
        string? search = null,
        int take = 50,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Success<IReadOnlyList<UserActivityItemDto>>(Array.Empty<UserActivityItemDto>());

        var safeTake = Math.Clamp(take, 1, 100);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var username = await ctx.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Username)
            .FirstOrDefaultAsync(ct);

        if (string.IsNullOrWhiteSpace(username))
            return Result.Success<IReadOnlyList<UserActivityItemDto>>(Array.Empty<UserActivityItemDto>());

        var userIdStr = userId.ToString();
        var userLower = username.ToLowerInvariant();

        var query = ctx.ActivityLogs.AsNoTracking()
            .Where(a =>
                (a.Username != null && a.Username.ToLower() == userLower) ||
                (a.EntityName == "User" && a.RecordId == userIdStr));

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(a =>
                a.Action.ToLower().Contains(term) ||
                (a.EntityName != null && a.EntityName.ToLower().Contains(term)) ||
                (a.Description != null && a.Description.ToLower().Contains(term)));
        }

        var list = await query
            .OrderByDescending(a => a.Timestamp)
            .Take(safeTake)
            .Select(a => new UserActivityItemDto(
                a.Id,
                a.Action,
                a.EntityName ?? string.Empty,
                a.Description ?? string.Empty,
                a.Timestamp,
                a.Username ?? string.Empty))
            .ToListAsync(ct);

        return Result.Success<IReadOnlyList<UserActivityItemDto>>(list);
    }

    public async Task<Result<SecurityAuditExportDto>> GetSecurityAuditExportAsync(
        string generatedBy = "Sistem",
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var users = await ctx.Users.AsNoTracking()
            .Where(u => !u.IsDeleted)
            .OrderByDescending(u => u.IsActive)
            .ThenBy(u => u.Ad)
            .ThenBy(u => u.Soyad)
            .Take(500)
            .Select(u => new
            {
                u.Id,
                u.Username,
                FullName = (u.Ad + " " + u.Soyad).Trim(),
                u.Role,
                u.IsActive,
                IsLockedOut = u.LockoutEndUtc != null && u.LockoutEndUtc > nowUtc,
                u.LastLoginDate,
                u.MaxDiscountPercent,
                u.CanSellBelowCost,
                u.AllowedWarehouseIdsJson
            })
            .ToListAsync(ct);

        var overrideCounts = await ctx.UserPermissionOverrides.AsNoTracking()
            .GroupBy(o => o.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

        var activeSessionCounts = await ctx.UserSessions.AsNoTracking()
            .Where(s => s.RevokedAtUtc == null)
            .GroupBy(s => s.UserId)
            .Select(g => new { UserId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.UserId, x => x.Count, ct);

        var rows = users.Select(u =>
        {
            overrideCounts.TryGetValue(u.Id, out var ovCount);
            activeSessionCounts.TryGetValue(u.Id, out var sessCount);
            var whCount = RbacPermissionResolver.ParseAllowedWarehouseIds(u.AllowedWarehouseIdsJson)?.Count ?? 0;

            return new SecurityAuditUserRowDto(
                u.Id,
                u.Username,
                string.IsNullOrWhiteSpace(u.FullName) ? u.Username : u.FullName,
                u.Role,
                u.IsActive,
                u.IsLockedOut,
                u.LastLoginDate,
                ovCount,
                u.MaxDiscountPercent,
                u.CanSellBelowCost,
                whCount,
                sessCount);
        }).ToList();

        var totalUsers = rows.Count;
        var activeUsers = rows.Count(r => r.IsActive);
        var lockedUsers = rows.Count(r => r.IsLockedOut);
        var activeSessionsTotal = rows.Sum(r => r.ActiveSessionCount);

        return Result.Success(new SecurityAuditExportDto(
            nowUtc,
            string.IsNullOrWhiteSpace(generatedBy) ? "Sistem" : generatedBy.Trim(),
            totalUsers,
            activeUsers,
            lockedUsers,
            activeSessionsTotal,
            rows));
    }
}
