using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class UserManagementCommandService : IUserManagementCommandService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;

    public UserManagementCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? workstationNotifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _workstationNotifier = workstationNotifier;
    }

    // @anchor: iam360-create-user
    public async Task<Result<int>> CreateUserAsync(
        CreateUserCommandRequest request,
        CancellationToken ct = default)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(username))
            return Result.Failure<int>("Kullanıcı adı boş olamaz.");

        if (string.IsNullOrWhiteSpace(request.Ad) || string.IsNullOrWhiteSpace(request.Soyad))
            return Result.Failure<int>("Ad ve soyad alanları zorunludur.");

        var passwordError = UserPasswordPolicy.Validate(request.Password);
        if (passwordError is not null)
            return Result.Failure<int>(passwordError);

        var normalizedUsername = username.ToLowerInvariant();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var exists = await ctx.Users.AsNoTracking()
            .AnyAsync(u => u.Username.ToLower() == normalizedUsername, ct);
        if (exists)
            return Result.Failure<int>($"'{username}' kullanıcı adı zaten kayıtlı.");

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim();
        var role = string.IsNullOrWhiteSpace(request.Role) ? "Viewer" : request.Role.Trim();

        var user = new User
        {
            Username = username,
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password),
            SecurityStamp = Guid.NewGuid().ToString("N"),
            Ad = request.Ad.Trim(),
            Soyad = request.Soyad.Trim(),
            Role = role,
            IsActive = request.IsActive,
            MustChangePassword = request.MustChangePassword,
            IsTechnician = request.IsTechnician || role.Equals("Technician", StringComparison.OrdinalIgnoreCase),
            Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
            ServiceArea = string.IsNullOrWhiteSpace(request.ServiceArea) ? null : request.ServiceArea.Trim(),
            ExpertiseAreas = string.IsNullOrWhiteSpace(request.ExpertiseAreas) ? null : request.ExpertiseAreas.Trim(),
            VehiclePlate = string.IsNullOrWhiteSpace(request.VehiclePlate) ? null : request.VehiclePlate.Trim(),
            MaxDiscountPercent = request.MaxDiscountPercent,
            CanSellBelowCost = request.CanSellBelowCost,
            CanViewFinance = request.CanViewFinance,
            CanViewAnalytics = request.CanViewAnalytics,
            CanDeleteRecords = request.CanDeleteRecords,
            CanApprovePurchase = request.CanApprovePurchase,
            CanAccessSettings = request.CanAccessSettings,
            CreatedDate = nowUtc,
            CreatedBy = safeActor,
            IsDeleted = false
        };

        ctx.Users.Add(user);
        await ctx.SaveChangesAsync(ct);

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Create",
            ActionType = "Create",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = $"Yeni kullanıcı oluşturuldu: {user.Username} (Rol: {user.Role}).",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });
        await ctx.SaveChangesAsync(ct);

        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success(user.Id);
    }

    // @anchor: iam360-last-admin-and-self-demotion-guard
    public async Task<Result> UpdateUserProfileAsync(
        UpdateUserProfileRequest request,
        CancellationToken ct = default)
    {
        if (request.UserId <= 0)
            return Result.Failure("Geçerli bir kullanıcı kimliği gereklidir.");

        if (string.IsNullOrWhiteSpace(request.Ad) || string.IsNullOrWhiteSpace(request.Soyad))
            return Result.Failure("Ad ve soyad alanları zorunludur.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == request.UserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {request.UserId}).");

        var newRole = string.IsNullOrWhiteSpace(request.Role) ? user.Role : request.Role.Trim();
        var wasActiveAdmin = user.IsActive && IsAdminRole(user.Role);
        var willBeActiveAdmin = request.IsActive && IsAdminRole(newRole);

        if (request.ActorUserId.HasValue && request.ActorUserId.Value == user.Id && wasActiveAdmin && !willBeActiveAdmin)
            return Result.Failure("Kendi yönetici yetkinizi düşüremez veya kendi hesabınızı pasife alamazsınız.");

        if (wasActiveAdmin && !willBeActiveAdmin)
        {
            var otherActiveAdminCount = await ctx.Users.AsNoTracking()
                .CountAsync(u => !u.IsDeleted && u.IsActive && u.Id != user.Id && u.Role.ToLower() == "admin", ct);
            if (otherActiveAdminCount == 0)
                return Result.Failure("Sistemdeki son aktif yönetici (Admin) hesabı pasife alınamaz veya rolü düşürülemez.");
        }

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim();
        var roleOrStatusChanged = !string.Equals(user.Role, newRole, StringComparison.OrdinalIgnoreCase) || user.IsActive != request.IsActive;

        user.Ad = request.Ad.Trim();
        user.Soyad = request.Soyad.Trim();
        user.Role = newRole;
        user.IsActive = request.IsActive;
        user.IsTechnician = request.IsTechnician || newRole.Equals("Technician", StringComparison.OrdinalIgnoreCase);
        user.Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim();
        user.ServiceArea = string.IsNullOrWhiteSpace(request.ServiceArea) ? null : request.ServiceArea.Trim();
        user.ExpertiseAreas = string.IsNullOrWhiteSpace(request.ExpertiseAreas) ? null : request.ExpertiseAreas.Trim();
        user.VehiclePlate = string.IsNullOrWhiteSpace(request.VehiclePlate) ? null : request.VehiclePlate.Trim();
        user.MaxDiscountPercent = request.MaxDiscountPercent;
        user.CanSellBelowCost = request.CanSellBelowCost;
        user.CanViewFinance = request.CanViewFinance;
        user.CanViewAnalytics = request.CanViewAnalytics;
        user.CanDeleteRecords = request.CanDeleteRecords;
        user.CanApprovePurchase = request.CanApprovePurchase;
        user.CanAccessSettings = request.CanAccessSettings;
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        if (roleOrStatusChanged || string.IsNullOrWhiteSpace(user.SecurityStamp))
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Update",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = $"Kullanıcı profili güncellendi: {user.Username} (Rol: {user.Role}, Aktif: {user.IsActive}).",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    public async Task<Result> SetUserActiveStatusAsync(
        int targetUserId,
        bool isActive,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (targetUserId <= 0)
            return Result.Failure("Geçerli bir kullanıcı kimliği gereklidir.");

        if (!isActive && actorUserId.HasValue && actorUserId.Value == targetUserId)
            return Result.Failure("Kendi hesabınızı pasife alamazsınız.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {targetUserId}).");

        if (!isActive && user.IsActive && IsAdminRole(user.Role))
        {
            var otherActiveAdminCount = await ctx.Users.AsNoTracking()
                .CountAsync(u => !u.IsDeleted && u.IsActive && u.Id != user.Id && u.Role.ToLower() == "admin", ct);
            if (otherActiveAdminCount == 0)
                return Result.Failure("Sistemdeki son aktif yönetici (Admin) hesabı pasife alınamaz.");
        }

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        user.IsActive = isActive;
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;
        if (!isActive)
        {
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = isActive ? "Activate" : "Deactivate",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = isActive
                ? $"Kullanıcı hesabı tekrar aktifleştirildi: {user.Username}."
                : $"Kullanıcı hesabı pasife alındı ve oturum damgası yenilendi: {user.Username}.",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    public async Task<Result> ResetPasswordAsync(
        int targetUserId,
        string newPassword,
        bool mustChangePassword,
        string actorName,
        bool disallowSameAsCurrent = false,
        CancellationToken ct = default)
    {
        if (targetUserId <= 0)
            return Result.Failure("Geçerli bir kullanıcı kimliği gereklidir.");

        var policyError = UserPasswordPolicy.Validate(newPassword);
        if (policyError is not null)
            return Result.Failure(policyError);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {targetUserId}).");

        if (disallowSameAsCurrent && VerifyExistingPassword(newPassword, user.PasswordHash))
            return Result.Failure("Yeni şifre mevcut (geçici) şifrenizle aynı olamaz. Lütfen farklı bir şifre belirleyin.");

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword);
        user.MustChangePassword = mustChangePassword;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "PasswordReset",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = mustChangePassword
                ? $"Kullanıcı parolası sıfırlandı (ilk girişte değişiklik zorunlu): {user.Username}."
                : $"Kullanıcı parolası güncellendi: {user.Username}.",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    public async Task<Result> UnlockUserAsync(
        int targetUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (targetUserId <= 0)
            return Result.Failure("Geçerli bir kullanıcı kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {targetUserId}).");

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        user.FailedLoginCount = 0;
        user.LockoutEndUtc = null;
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Unlock",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = $"Kullanıcı hesap kilidi açıldı: {user.Username}.",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    // @anchor: iam360-save-permissions-and-guardrails
    public async Task<Result> SaveUserPermissionsAndGuardrailsAsync(
        int userId,
        IReadOnlyList<PermissionOverrideInput> overrides,
        decimal? maxDiscountPercent,
        bool canSellBelowCost,
        IReadOnlyList<int>? allowedWarehouseIds,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Failure("Geçerli bir kullanıcı kimliği gereklidir.");

        if (maxDiscountPercent.HasValue && (maxDiscountPercent.Value < 0m || maxDiscountPercent.Value > 100m))
            return Result.Failure("Maksimum iskonto yüzdesi 0 ile 100 arasında olmalıdır.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == userId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {userId}).");

        var denyManageUsers = overrides?.Any(o =>
            o.Permission == ApplicationPermission.ManageUsers &&
            o.OverrideState == PermissionOverrideState.Deny) == true;

        if (denyManageUsers)
        {
            if (actorUserId.HasValue && actorUserId.Value == user.Id)
                return Result.Failure("Kendi kullanıcı yönetimi (ManageUsers) yetkinizi yasaklayamazsınız.");

            if (user.IsActive && RolePermissionTemplates.IsAdminRole(user.Role))
            {
                var otherActiveAdmins = await ctx.Users.AsNoTracking()
                    .CountAsync(u => !u.IsDeleted && u.IsActive && u.Id != user.Id && u.Role.ToLower() == "admin", ct);
                if (otherActiveAdmins == 0)
                    return Result.Failure("Sistemdeki son aktif yöneticinin kullanıcı yönetimi yetkisi yasaklanamaz.");
            }
        }

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        var existingOverrides = await ctx.UserPermissionOverrides
            .Where(o => o.UserId == userId)
            .ToListAsync(ct);

        var inputMap = (overrides ?? Array.Empty<PermissionOverrideInput>())
            .GroupBy(o => o.Permission)
            .ToDictionary(g => g.Key, g => g.Last().OverrideState);

        foreach (var existing in existingOverrides)
        {
            if (!Enum.TryParse<ApplicationPermission>(existing.Permission, ignoreCase: true, out var perm) ||
                !inputMap.TryGetValue(perm, out var state) ||
                state == PermissionOverrideState.Default)
            {
                ctx.UserPermissionOverrides.Remove(existing);
            }
            else
            {
                existing.IsAllowed = state == PermissionOverrideState.Allow;
                existing.UpdatedBy = safeActor;
                existing.UpdatedAtUtc = nowUtc;
                inputMap.Remove(perm);
            }
        }

        foreach (var kv in inputMap.Where(kv => kv.Value != PermissionOverrideState.Default))
        {
            ctx.UserPermissionOverrides.Add(new UserPermissionOverride
            {
                UserId = userId,
                Permission = kv.Key.ToString(),
                IsAllowed = kv.Value == PermissionOverrideState.Allow,
                UpdatedBy = safeActor,
                UpdatedAtUtc = nowUtc
            });
        }

        var cleanedWarehouses = (allowedWarehouseIds ?? Array.Empty<int>())
            .Where(id => id > 0)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();

        user.MaxDiscountPercent = maxDiscountPercent;
        user.CanSellBelowCost = canSellBelowCost;
        user.AllowedWarehouseIdsJson = cleanedWarehouses.Length > 0
            ? JsonSerializer.Serialize(cleanedWarehouses)
            : null;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "UpdatePermissions",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = $"Yetki matrisi ve operasyonel limitler güncellendi: {user.Username} (İskonto: {(maxDiscountPercent.HasValue ? "%" + maxDiscountPercent.Value : "Varsayılan")}, MaliyetAltı: {canSellBelowCost}, DepoSayısı: {(cleanedWarehouses.Length == 0 ? "Tümü" : cleanedWarehouses.Length.ToString())}).",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    public async Task<Result> ClonePermissionsFromUserAsync(
        int sourceUserId,
        int targetUserId,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (sourceUserId <= 0 || targetUserId <= 0)
            return Result.Failure("Geçerli kaynak ve hedef kullanıcı seçilmelidir.");

        if (sourceUserId == targetUserId)
            return Result.Failure("Kaynak ve hedef kullanıcı aynı olamaz.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var source = await ctx.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == sourceUserId && !u.IsDeleted, ct);
        if (source is null)
            return Result.Failure($"Kaynak kullanıcı bulunamadı (ID: {sourceUserId}).");

        var sourceOverrides = await ctx.UserPermissionOverrides.AsNoTracking()
            .Where(o => o.UserId == sourceUserId)
            .ToListAsync(ct);

        var overrideInputs = sourceOverrides
            .Select(o => Enum.TryParse<ApplicationPermission>(o.Permission, ignoreCase: true, out var perm)
                ? new PermissionOverrideInput(perm, o.IsAllowed ? PermissionOverrideState.Allow : PermissionOverrideState.Deny)
                : null)
            .Where(x => x is not null)
            .Cast<PermissionOverrideInput>()
            .ToList();

        var sourceWarehouses = (RbacPermissionResolver.ParseAllowedWarehouseIds(source.AllowedWarehouseIdsJson) ?? Array.Empty<int>()).ToList();

        var saveResult = await SaveUserPermissionsAndGuardrailsAsync(
            targetUserId,
            overrideInputs,
            source.MaxDiscountPercent,
            source.CanSellBelowCost,
            sourceWarehouses,
            actorUserId,
            actorName,
            ct);

        if (!saveResult.IsSuccess)
            return saveResult;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "ClonePermissions",
            ActionType = "Update",
            EntityName = "User",
            RecordId = targetUserId.ToString(),
            ReferenceId = source.Username,
            Description = $"Yetki istisnaları ve operasyonel limitler '{source.Username}' kullanıcısından kopyalandı.",
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
            Timestamp = DateTime.UtcNow,
            UserAgent = "IAM360"
        });
        await ctx.SaveChangesAsync(ct);

        return Result.Success();
    }

    public async Task<Result<long>> RecordSessionLoginAsync(
        int userId,
        string clientType,
        string? deviceName,
        string? ipAddress,
        string sessionTokenHash,
        CancellationToken ct = default)
    {
        if (userId <= 0)
            return Result.Failure<long>("Geçerli kullanıcı kimliği gereklidir.");

        var nowUtc = DateTime.UtcNow;
        var normalizedHash = string.IsNullOrWhiteSpace(sessionTokenHash)
            ? Convert.ToHexString(SHA256.HashData(Guid.NewGuid().ToByteArray())).ToLowerInvariant()
            : sessionTokenHash.Trim();
        if (normalizedHash.Length > 64)
            normalizedHash = normalizedHash[..64];

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var session = new UserSession
        {
            UserId = userId,
            SessionTokenHash = normalizedHash,
            ClientType = string.IsNullOrWhiteSpace(clientType) ? "WPF" : clientType.Trim(),
            DeviceName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim(),
            IpAddress = string.IsNullOrWhiteSpace(ipAddress) ? null : ipAddress.Trim(),
            CreatedAtUtc = nowUtc,
            LastSeenAtUtc = nowUtc
        };

        ctx.UserSessions.Add(session);
        await ctx.SaveChangesAsync(ct);
        return Result.Success(session.Id);
    }

    public async Task<Result> RevokeSessionAsync(
        long sessionId,
        string actorName,
        CancellationToken ct = default)
    {
        if (sessionId <= 0)
            return Result.Failure("Geçerli oturum kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var session = await ctx.UserSessions.FirstOrDefaultAsync(s => s.Id == sessionId, ct);
        if (session is null)
            return Result.Failure("Oturum bulunamadı.");

        if (session.RevokedAtUtc.HasValue)
            return Result.Success();

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        session.RevokedAtUtc = nowUtc;
        session.RevokedBy = safeActor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "RevokeSession",
            ActionType = "Update",
            EntityName = "User",
            RecordId = session.UserId.ToString(),
            ReferenceId = session.Id.ToString(),
            Description = $"Oturum sonlandırıldı (#{session.Id}, {session.ClientType}, {session.DeviceName ?? session.IpAddress ?? "-"}).",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", session.UserId);
        return Result.Success();
    }

    // @anchor: iam360-force-logout-all-sessions
    public async Task<Result> ForceLogoutAllSessionsAsync(
        int targetUserId,
        string actorName,
        CancellationToken ct = default)
    {
        if (targetUserId <= 0)
            return Result.Failure("Geçerli kullanıcı kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure($"Kullanıcı bulunamadı (ID: {targetUserId}).");

        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        var activeSessions = await ctx.UserSessions
            .Where(s => s.UserId == targetUserId && s.RevokedAtUtc == null)
            .ToListAsync(ct);

        foreach (var s in activeSessions)
        {
            s.RevokedAtUtc = nowUtc;
            s.RevokedBy = safeActor;
        }

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "ForceLogoutAll",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = $"Tüm aktif oturumlar sonlandırıldı ({activeSessions.Count} oturum) ve SecurityStamp yenilendi: {user.Username}.",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success();
    }

    public async Task<Result<string?>> UpdateUserAvatarAsync(
        int targetUserId,
        string? sourceFilePath,
        string actorName,
        CancellationToken ct = default)
    {
        if (targetUserId <= 0)
            return Result.Failure<string?>("Geçerli kullanıcı kimliği gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var user = await ctx.Users.FirstOrDefaultAsync(u => u.Id == targetUserId && !u.IsDeleted, ct);
        if (user is null)
            return Result.Failure<string?>($"Kullanıcı bulunamadı (ID: {targetUserId}).");

        var mediaRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KamatekCRM");
        var avatarDir = Path.Combine(mediaRoot, "Media", "Avatars");
        var nowUtc = DateTime.UtcNow;
        var safeActor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        string? storedRelativePath = null;

        if (!string.IsNullOrWhiteSpace(sourceFilePath))
        {
            if (!File.Exists(sourceFilePath))
                return Result.Failure<string?>("Seçilen profil fotoğrafı bulunamadı.");

            var ext = Path.GetExtension(sourceFilePath);
            if (!ext.Equals(".png", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".webp", StringComparison.OrdinalIgnoreCase))
            {
                return Result.Failure<string?>("Yalnızca .png, .jpg, .jpeg veya .webp dosyaları desteklenir.");
            }

            var info = new FileInfo(sourceFilePath);
            if (info.Length <= 0 || info.Length > 5L * 1024L * 1024L)
                return Result.Failure<string?>("Profil fotoğrafı en fazla 5 MB olabilir.");

            var bytes = await File.ReadAllBytesAsync(sourceFilePath, ct);
            var sha12 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant()[..12];

            Directory.CreateDirectory(avatarDir);
            DeleteOldAvatarFilesSafe(avatarDir, targetUserId);

            var fileName = $"user_{targetUserId}_{sha12}{ext.ToLowerInvariant()}";
            var destPath = Path.Combine(avatarDir, fileName);
            await File.WriteAllBytesAsync(destPath, bytes, ct);
            storedRelativePath = $"Media/Avatars/{fileName}";
        }
        else
        {
            DeleteOldAvatarFilesSafe(avatarDir, targetUserId);
        }

        user.AvatarPath = storedRelativePath;
        user.ModifiedDate = nowUtc;
        user.ModifiedBy = safeActor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = storedRelativePath is null ? "RemoveAvatar" : "UpdateAvatar",
            ActionType = "Update",
            EntityName = "User",
            RecordId = user.Id.ToString(),
            ReferenceId = user.Username,
            Description = storedRelativePath is null
                ? $"Kullanıcı profil fotoğrafı kaldırıldı: {user.Username}."
                : $"Kullanıcı profil fotoğrafı güncellendi: {user.Username}.",
            Username = safeActor,
            Timestamp = nowUtc,
            UserAgent = "IAM360"
        });

        await ctx.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged("Users", user.Id);
        return Result.Success(storedRelativePath);
    }

    private static void DeleteOldAvatarFilesSafe(string avatarDir, int userId)
    {
        if (!Directory.Exists(avatarDir))
            return;

        try
        {
            foreach (var f in Directory.GetFiles(avatarDir, $"user_{userId}_*"))
            {
                try { File.Delete(f); }
                catch { /* Açık dosya sonraki yüklemede yeni hash ile yazılır. */ }
            }
        }
        catch { /* Dizin erişim hatası akışı kesmez. */ }
    }

    private static bool IsAdminRole(string? role) =>
        RolePermissionTemplates.IsAdminRole(role);

    private static bool VerifyExistingPassword(string password, string? storedHash)
    {
        if (string.IsNullOrWhiteSpace(storedHash))
            return false;

        if (storedHash.StartsWith("$2a$", StringComparison.Ordinal) ||
            storedHash.StartsWith("$2b$", StringComparison.Ordinal) ||
            storedHash.StartsWith("$2y$", StringComparison.Ordinal))
        {
            try
            {
                return BCrypt.Net.BCrypt.Verify(password, storedHash);
            }
            catch
            {
                return false;
            }
        }

        try
        {
            var hashBytes = Convert.FromBase64String(storedHash);
            if (hashBytes.Length != 48)
                return false;

            var salt = new byte[16];
            Array.Copy(hashBytes, 0, salt, 0, 16);
            using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, 100000, HashAlgorithmName.SHA256);
            var computed = pbkdf2.GetBytes(32);
            return CryptographicOperations.FixedTimeEquals(computed, hashBytes.AsSpan(16, 32));
        }
        catch
        {
            return false;
        }
    }
}
