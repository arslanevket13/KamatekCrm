using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Değiştirilemez (append-only) evrensel zaman çizelgesi servisi.
/// </summary>
public sealed class ActivityTimelineService : IActivityTimelineService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<ActivityTimelineService> _logger;

    public ActivityTimelineService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<ActivityTimelineService> logger)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<ActivityTimelineEntryDto>> AppendAsync(
        AppendTimelineEntryRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.EntityType) || request.EntityId <= 0)
            return Result.Failure<ActivityTimelineEntryDto>("Varlık türü ve kimliği zorunludur.");
        if (string.IsNullOrWhiteSpace(request.Summary))
            return Result.Failure<ActivityTimelineEntryDto>("Zaman çizelgesi özeti boş olamaz.");

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = new ActivityTimelineEntry
            {
                EntityType = request.EntityType.Trim(),
                EntityId = request.EntityId,
                OccurredAtUtc = DateTime.UtcNow,
                ActorUserId = request.ActorUserId,
                ActorUsername = string.IsNullOrWhiteSpace(request.ActorUsername) ? "Sistem" : request.ActorUsername.Trim(),
                ActionType = string.IsNullOrWhiteSpace(request.ActionType) ? "Note" : request.ActionType.Trim(),
                Summary = request.Summary.Trim(),
                Reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim(),
                RevisionDiffJson = request.RevisionDiffJson,
                AttachmentPath = string.IsNullOrWhiteSpace(request.AttachmentPath) ? null : request.AttachmentPath.Trim(),
                CorrelationId = request.CorrelationId
            };

            context.ActivityTimelineEntries.Add(entity);
            await context.SaveChangesAsync(cancellationToken);

            return Result.Success(Map(entity));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Zaman çizelgesi kaydı eklenemedi. Entity={Type}#{Id}", request.EntityType, request.EntityId);
            return Result.Failure<ActivityTimelineEntryDto>("Zaman çizelgesi kaydı eklenemedi.");
        }
    }

    public async Task<Result<IReadOnlyList<ActivityTimelineEntryDto>>> GetTimelineAsync(
        string entityType,
        int entityId,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(entityType) || entityId <= 0)
            return Result.Failure<IReadOnlyList<ActivityTimelineEntryDto>>("Geçersiz varlık sorgusu.");

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            int take = Math.Clamp(limit, 1, 500);
            var rows = await context.ActivityTimelineEntries
                .AsNoTracking()
                .Where(e => e.EntityType == entityType && e.EntityId == entityId)
                .OrderByDescending(e => e.OccurredAtUtc)
                .ThenByDescending(e => e.Id)
                .Take(take)
                .ToListAsync(cancellationToken);

            return Result.Success<IReadOnlyList<ActivityTimelineEntryDto>>(rows.Select(Map).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Zaman çizelgesi okunamadı. Entity={Type}#{Id}", entityType, entityId);
            return Result.Failure<IReadOnlyList<ActivityTimelineEntryDto>>("Zaman çizelgesi yüklenemedi.");
        }
    }

    private static ActivityTimelineEntryDto Map(ActivityTimelineEntry e) => new(
        e.Id, e.EntityType, e.EntityId, e.OccurredAtUtc,
        e.ActorUserId, e.ActorUsername, e.ActionType, e.Summary,
        e.Reason, e.RevisionDiffJson, e.AttachmentPath, e.CorrelationId);
}
