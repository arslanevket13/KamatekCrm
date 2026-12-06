using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record SavedViewDto(
    int Id,
    string ModuleKey,
    string Name,
    string OwnerUser,
    string FilterJson,
    string? SortColumn,
    bool SortDescending,
    string ColumnsJson,
    bool IsDefault,
    bool IsShared);

public sealed record SaveViewRequest(
    int? Id,
    string ModuleKey,
    string Name,
    string OwnerUser,
    string FilterJson,
    string? SortColumn,
    bool SortDescending,
    string ColumnsJson,
    bool IsDefault,
    bool IsShared);

public interface ISavedViewService
{
    Task<Result<IReadOnlyList<SavedViewDto>>> GetByModuleAsync(
        string moduleKey,
        string? currentUser = null,
        CancellationToken cancellationToken = default);

    Task<Result<SavedViewDto>> SaveAsync(
        SaveViewRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> DeleteAsync(
        int savedViewId,
        CancellationToken cancellationToken = default);
}
