using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Users;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// 500k ölçekli sunucu taraflı kullanıcı dizini ve 360 profil okuma servisi (AsNoTracking).
/// </summary>
public interface IUserManagementReadService
{
    Task<Result<UserDirectoryPageDto>> GetUsersPagedAsync(
        string? search = null,
        string? roleFilter = null,
        string? statusFilter = null,
        int page = 1,
        int pageSize = 40,
        CancellationToken ct = default);

    Task<Result<UserDetail360Dto>> GetUserDetailAsync(
        int userId,
        CancellationToken ct = default);

    Task<Result<UserPermissionMatrixDto>> GetUserPermissionMatrixAsync(
        int userId,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<UserSessionDto>>> GetUserSessionsAsync(
        int userId,
        int take = 30,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<UserActivityItemDto>>> GetUserActivityTimelineAsync(
        int userId,
        string? search = null,
        int take = 50,
        CancellationToken ct = default);

    Task<Result<SecurityAuditExportDto>> GetSecurityAuditExportAsync(
        string generatedBy = "Sistem",
        CancellationToken ct = default);
}
