using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Users;

public sealed record UserDirectoryKpiDto(
    int Total,
    int Active,
    int Locked,
    int Admins,
    int Technicians);

public sealed record UserDirectoryItemDto(
    int Id,
    string Username,
    string Ad,
    string Soyad,
    string FullName,
    string Role,
    bool IsActive,
    bool IsTechnician,
    bool IsLockedOut,
    DateTime? LockoutEndUtc,
    int FailedLoginCount,
    bool MustChangePassword,
    DateTime? LastLoginDate,
    DateTime CreatedDate,
    string? Phone,
    string? AvatarPath,
    decimal? MaxDiscountPercent,
    bool CanSellBelowCost,
    bool CanViewFinance,
    bool CanViewAnalytics,
    bool CanDeleteRecords,
    bool CanApprovePurchase,
    bool CanAccessSettings)
{
    public string LastLoginLocalDisplay => LastLoginDate.HasValue
        ? LastLoginDate.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
        : "Hiç giriş yapmadı";

    public string RoleDisplay => Role?.ToLowerInvariant() switch
    {
        "admin" => "Patron / Yönetici",
        "accounting" => "Muhasebe",
        "cashier" => "Kasiyer",
        "technician" => "Teknisyen",
        "warehouse" => "Depo",
        "sales" => "Satış",
        "viewer" => "İzleyici",
        _ => Role ?? string.Empty
    };
}

public sealed record UserDirectoryPageDto(
    IReadOnlyList<UserDirectoryItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize,
    UserDirectoryKpiDto Kpi);

public sealed record UserDetail360Dto(
    UserDirectoryItemDto Profile,
    string? ServiceArea,
    string? ExpertiseAreas,
    string? VehiclePlate,
    string? AllowedWarehouseIdsJson,
    int ActiveSessionCount,
    int PermissionOverrideCount);

public sealed record CreateUserCommandRequest(
    string Username,
    string Password,
    string Ad,
    string Soyad,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    bool IsTechnician,
    string? Phone,
    string? ServiceArea,
    string? ExpertiseAreas,
    string? VehiclePlate,
    decimal? MaxDiscountPercent,
    bool CanSellBelowCost,
    bool CanViewFinance,
    bool CanViewAnalytics,
    bool CanDeleteRecords,
    bool CanApprovePurchase,
    bool CanAccessSettings,
    string ActorName);

public sealed record UpdateUserProfileRequest(
    int UserId,
    string Ad,
    string Soyad,
    string Role,
    bool IsActive,
    bool IsTechnician,
    string? Phone,
    string? ServiceArea,
    string? ExpertiseAreas,
    string? VehiclePlate,
    decimal? MaxDiscountPercent,
    bool CanSellBelowCost,
    bool CanViewFinance,
    bool CanViewAnalytics,
    bool CanDeleteRecords,
    bool CanApprovePurchase,
    bool CanAccessSettings,
    int? ActorUserId,
    string ActorName);

public enum PermissionOverrideState
{
    Default = 0,
    Allow = 1,
    Deny = 2
}

public sealed record PermissionMatrixItemDto(
    KamatekCrm.ApplicationCore.Security.ApplicationPermission Permission,
    string GroupName,
    string DisplayName,
    string Description,
    bool RoleDefault,
    PermissionOverrideState OverrideState,
    bool EffectiveAllowed);

public sealed record WarehouseScopeItemDto(
    int WarehouseId,
    string Name,
    bool IsSelected);

public sealed record UserPermissionMatrixDto(
    int UserId,
    string Username,
    string FullName,
    string Role,
    IReadOnlyList<PermissionMatrixItemDto> Permissions,
    decimal? MaxDiscountPercent,
    bool CanSellBelowCost,
    IReadOnlyList<int> AllowedWarehouseIds,
    IReadOnlyList<WarehouseScopeItemDto> Warehouses);

public sealed record PermissionOverrideInput(
    KamatekCrm.ApplicationCore.Security.ApplicationPermission Permission,
    PermissionOverrideState OverrideState);

public sealed record UserSessionDto(
    long Id,
    int UserId,
    string ClientType,
    string? DeviceName,
    string? IpAddress,
    DateTime CreatedAtUtc,
    DateTime LastSeenAtUtc,
    DateTime? RevokedAtUtc,
    string? RevokedBy)
{
    public bool IsActive => !RevokedAtUtc.HasValue;
    public string StatusLabel => IsActive ? "Aktif" : "Sonlandırıldı";
    public string CreatedLocalDisplay => CreatedAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
    public string LastSeenLocalDisplay => LastSeenAtUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

public sealed record UserActivityItemDto(
    int Id,
    string Action,
    string EntityName,
    string Description,
    DateTime TimestampUtc,
    string Username)
{
    public string TimestampLocalDisplay => TimestampUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

public sealed record SecurityAuditUserRowDto(
    int UserId,
    string Username,
    string FullName,
    string Role,
    bool IsActive,
    bool IsLockedOut,
    DateTime? LastLoginDateUtc,
    int OverrideCount,
    decimal? MaxDiscountPercent,
    bool CanSellBelowCost,
    int AllowedWarehouseCount,
    int ActiveSessionCount);

public sealed record SecurityAuditExportDto(
    DateTime GeneratedAtUtc,
    string GeneratedBy,
    int TotalUsers,
    int ActiveUsers,
    int LockedUsers,
    int ActiveSessionsTotal,
    IReadOnlyList<SecurityAuditUserRowDto> Rows);
