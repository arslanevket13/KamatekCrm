using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record ActivityTimelineEntryDto(
    int Id,
    string EntityType,
    int EntityId,
    DateTime OccurredAtUtc,
    int? ActorUserId,
    string ActorUsername,
    string ActionType,
    string Summary,
    string? Reason,
    string? RevisionDiffJson,
    string? AttachmentPath,
    string? CorrelationId);

public sealed record AppendTimelineEntryRequest(
    string EntityType,
    int EntityId,
    string ActorUsername,
    string ActionType,
    string Summary,
    int? ActorUserId = null,
    string? Reason = null,
    string? RevisionDiffJson = null,
    string? AttachmentPath = null,
    string? CorrelationId = null);

public interface IActivityTimelineService
{
    Task<Result<ActivityTimelineEntryDto>> AppendAsync(
        AppendTimelineEntryRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<ActivityTimelineEntryDto>>> GetTimelineAsync(
        string entityType,
        int entityId,
        int limit = 100,
        CancellationToken cancellationToken = default);
}
