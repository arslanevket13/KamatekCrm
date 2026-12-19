using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Users;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Kullanıcı oluşturma, profil güncelleme, pasife alma, parola sıfırlama ve kilit açma komut servisi.
/// Last-Admin koruması, self-demotion engeli, SecurityStamp rotasyonu ve ActivityLog zorunludur.
/// </summary>
public interface IUserManagementCommandService
{
    Task<Result<int>> CreateUserAsync(
        CreateUserCommandRequest request,
        CancellationToken ct = default);

    Task<Result> UpdateUserProfileAsync(
        UpdateUserProfileRequest request,
        CancellationToken ct = default);

    Task<Result> SetUserActiveStatusAsync(
        int targetUserId,
        bool isActive,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default);

    Task<Result> ResetPasswordAsync(
        int targetUserId,
        string newPassword,
        bool mustChangePassword,
        string actorName,
        bool disallowSameAsCurrent = false,
        CancellationToken ct = default);

    Task<Result> UnlockUserAsync(
        int targetUserId,
        string actorName,
        CancellationToken ct = default);

    Task<Result> SaveUserPermissionsAndGuardrailsAsync(
        int userId,
        IReadOnlyList<PermissionOverrideInput> overrides,
        decimal? maxDiscountPercent,
        bool canSellBelowCost,
        IReadOnlyList<int>? allowedWarehouseIds,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default);

    Task<Result> ClonePermissionsFromUserAsync(
        int sourceUserId,
        int targetUserId,
        int? actorUserId,
        string actorName,
        CancellationToken ct = default);

    Task<Result<long>> RecordSessionLoginAsync(
        int userId,
        string clientType,
        string? deviceName,
        string? ipAddress,
        string sessionTokenHash,
        CancellationToken ct = default);

    Task<Result> RevokeSessionAsync(
        long sessionId,
        string actorName,
        CancellationToken ct = default);

    Task<Result> ForceLogoutAllSessionsAsync(
        int targetUserId,
        string actorName,
        CancellationToken ct = default);

    Task<Result<string?>> UpdateUserAvatarAsync(
        int targetUserId,
        string? sourceFilePath,
        string actorName,
        CancellationToken ct = default);
}
