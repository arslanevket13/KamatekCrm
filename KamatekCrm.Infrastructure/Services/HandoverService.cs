using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Common;
using KamatekCrm.Shared.Models.WorkOrders;
using KamatekCrm.Shared.Repositories;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Unit of Work + Result + IDomainEventBus tabanlı Personel Görev Devri servisi.
/// İstifa veya izin durumunda tüm açık talep, keşif/iş emri ve montajları geçmişi bozmadan devreder.
/// </summary>
public sealed class HandoverService : IHandoverService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly IDomainEventBus _eventBus;
    private readonly ILogger<HandoverService> _logger;

    public HandoverService(
        IUnitOfWork unitOfWork,
        IDomainEventBus eventBus,
        ILogger<HandoverService> logger)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<HandoverSummaryDto>> GetOpenWorkloadPreviewAsync(
        int fromUserId,
        CancellationToken cancellationToken = default)
    {
        if (fromUserId <= 0)
            return Result.Failure<HandoverSummaryDto>("Geçerli bir kaynak personel seçilmelidir.");

        try
        {
            var userRepo = _unitOfWork.Repository<User>();
            var fromUser = await userRepo.GetByIdAsync(fromUserId);
            if (fromUser is null)
                return Result.Failure<HandoverSummaryDto>("Kaynak personel bulunamadı.");

            var openJobs = await _unitOfWork.Repository<ServiceJob>().FindAsync(j =>
                !j.IsDeleted &&
                (j.AssignedTechnicianId == fromUserId || j.AssignedUserId == fromUserId) &&
                j.Status != JobStatus.Completed &&
                j.Status != JobStatus.Delivered &&
                j.Status != JobStatus.Cancelled &&
                j.Status != JobStatus.Rejected);

            var openInteractions = await _unitOfWork.Repository<CustomerInteraction>().FindAsync(ci =>
                ci.IsActive &&
                ci.AssignedToUserId == fromUserId &&
                ci.Status != InteractionStatus.Completed &&
                ci.Status != InteractionStatus.Cancelled);

            var openInstallations = await _unitOfWork.Repository<InstallationOrder>().FindAsync(i =>
                i.TechnicianId == fromUserId && i.CompletedAt == null);

            string fromName = string.IsNullOrWhiteSpace(fromUser.AdSoyad) ? fromUser.Username : fromUser.AdSoyad;

            return Result.Success(new HandoverSummaryDto(
                fromUserId, fromName, 0, string.Empty,
                openJobs.Count(), openInteractions.Count(), openInstallations.Count(),
                string.Empty));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Görev devri önizlemesi alınamadı. FromUserId={FromUserId}", fromUserId);
            return Result.Failure<HandoverSummaryDto>("Personel iş yükü önizlemesi alınamadı.");
        }
    }

    public async Task<Result<IReadOnlyList<string>>> GetConflictWarningsAsync(
        int fromUserId,
        int primaryToUserId,
        int? secondaryToUserId = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var warnings = new List<string>();
            if (fromUserId <= 0 || primaryToUserId <= 0)
                return Result.Success<IReadOnlyList<string>>(warnings);

            var jobRepo = _unitOfWork.Repository<ServiceJob>();
            var userRepo = _unitOfWork.Repository<User>();

            var sourceJobs = (await jobRepo.FindAsync(j =>
                !j.IsDeleted &&
                (j.AssignedTechnicianId == fromUserId || j.AssignedUserId == fromUserId) &&
                j.Status != JobStatus.Completed &&
                j.Status != JobStatus.Delivered &&
                j.Status != JobStatus.Cancelled &&
                j.Status != JobStatus.Rejected)).ToList();

            var targetIds = new List<int> { primaryToUserId };
            if (secondaryToUserId.HasValue && secondaryToUserId.Value > 0 && secondaryToUserId.Value != primaryToUserId)
            {
                targetIds.Add(secondaryToUserId.Value);
            }

            foreach (var targetId in targetIds)
            {
                var targetUser = await userRepo.GetByIdAsync(targetId);
                var targetName = targetUser is null
                    ? $"Personel #{targetId}"
                    : (string.IsNullOrWhiteSpace(targetUser.AdSoyad) ? targetUser.Username : targetUser.AdSoyad);

                var targetOpenJobs = (await jobRepo.FindAsync(j =>
                    !j.IsDeleted &&
                    (j.AssignedTechnicianId == targetId || j.AssignedUserId == targetId) &&
                    j.Status != JobStatus.Completed &&
                    j.Status != JobStatus.Delivered &&
                    j.Status != JobStatus.Cancelled &&
                    j.Status != JobStatus.Rejected)).ToList();

                int projectedTotal = targetOpenJobs.Count + (int)Math.Ceiling(sourceJobs.Count / (double)targetIds.Count);
                if (projectedTotal >= 12)
                {
                    warnings.Add($"{targetName}: Devir sonrası açık iş yükü {projectedTotal} kayda ulaşacak (yüksek yoğunluk).");
                }

                var targetDates = targetOpenJobs
                    .Where(j => j.ScheduledDate.HasValue)
                    .Select(j => j.ScheduledDate!.Value.Date)
                    .ToHashSet();

                int sameDayConflicts = sourceJobs.Count(j => j.ScheduledDate.HasValue && targetDates.Contains(j.ScheduledDate.Value.Date));
                if (sameDayConflicts > 0)
                {
                    warnings.Add($"{targetName}: Planlı keşif/montaj günlerinde {sameDayConflicts} adet aynı gün randevu çakışması tespit edildi.");
                }
            }

            return Result.Success<IReadOnlyList<string>>(warnings);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Görev devri çakışma kontrolü yapılamadı.");
            return Result.Failure<IReadOnlyList<string>>("Çakışma analizi yapılamadı.");
        }
    }

    public async Task<Result<HandoverSummaryDto>> ExecuteHandoverAsync(
        HandoverRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.FromUserId <= 0 || request.ToUserId <= 0)
            return Result.Failure<HandoverSummaryDto>("Devreden ve devralan personel seçilmelidir.");
        if (request.FromUserId == request.ToUserId)
            return Result.Failure<HandoverSummaryDto>("Devreden ve devralan personel aynı kişi olamaz.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result.Failure<HandoverSummaryDto>("Görev devri gerekçesi zorunludur.");

        try
        {
            var userRepo = _unitOfWork.Repository<User>();
            var fromUser = await userRepo.GetByIdAsync(request.FromUserId);
            var toUser = await userRepo.GetByIdAsync(request.ToUserId);
            User? secondaryUser = request.SecondaryToUserId.HasValue && request.SecondaryToUserId.Value > 0
                ? await userRepo.GetByIdAsync(request.SecondaryToUserId.Value)
                : null;

            if (fromUser is null) return Result.Failure<HandoverSummaryDto>("Devreden personel bulunamadı.");
            if (toUser is null) return Result.Failure<HandoverSummaryDto>("Devralan personel bulunamadı.");
            if (secondaryUser is not null && (secondaryUser.Id == fromUser.Id || secondaryUser.Id == toUser.Id))
                secondaryUser = null;

            string fromName = string.IsNullOrWhiteSpace(fromUser.AdSoyad) ? fromUser.Username : fromUser.AdSoyad;
            string primaryName = string.IsNullOrWhiteSpace(toUser.AdSoyad) ? toUser.Username : toUser.AdSoyad;
            string? secondaryName = secondaryUser is null
                ? null
                : (string.IsNullOrWhiteSpace(secondaryUser.AdSoyad) ? secondaryUser.Username : secondaryUser.AdSoyad);
            string toName = secondaryName is null ? primaryName : $"{primaryName} & {secondaryName}";
            string actor = string.IsNullOrWhiteSpace(request.ActorUsername) ? "Sistem" : request.ActorUsername.Trim();
            string reason = request.Reason.Trim();
            string correlationId = $"handover-{Guid.NewGuid():N}"[..24];
            var nowUtc = DateTime.UtcNow;

            User PickTarget(int index) => (secondaryUser is not null && index % 2 == 1) ? secondaryUser : toUser;
            string PickTargetName(User u) => string.IsNullOrWhiteSpace(u.AdSoyad) ? u.Username : u.AdSoyad;

            var jobRepo = _unitOfWork.Repository<ServiceJob>();
            var interactionRepo = _unitOfWork.Repository<CustomerInteraction>();
            var installationRepo = _unitOfWork.Repository<InstallationOrder>();
            var timelineRepo = _unitOfWork.Repository<ActivityTimelineEntry>();

            var openJobs = (await jobRepo.FindAsync(j =>
                !j.IsDeleted &&
                (j.AssignedTechnicianId == request.FromUserId || j.AssignedUserId == request.FromUserId) &&
                j.Status != JobStatus.Completed &&
                j.Status != JobStatus.Delivered &&
                j.Status != JobStatus.Cancelled &&
                j.Status != JobStatus.Rejected)).ToList();

            for (int idx = 0; idx < openJobs.Count; idx++)
            {
                var job = openJobs[idx];
                var target = PickTarget(idx);
                var targetName = PickTargetName(target);
                job.AssignedTechnicianId = target.Id;
                job.AssignedUserId = target.Id;
                job.AssignedTechnician = targetName;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;
                jobRepo.Update(job);

                await timelineRepo.AddAsync(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Handover",
                    Summary = $"İş emri görevi devredildi: {fromName} → {targetName}",
                    Reason = reason,
                    RevisionDiffJson = JsonSerializer.Serialize(new { fromUserId = request.FromUserId, toUserId = target.Id, fromName, toName = targetName }),
                    CorrelationId = correlationId
                });
            }

            var openInteractions = (await interactionRepo.FindAsync(ci =>
                ci.IsActive &&
                ci.AssignedToUserId == request.FromUserId &&
                ci.Status != InteractionStatus.Completed &&
                ci.Status != InteractionStatus.Cancelled)).ToList();

            for (int idx = 0; idx < openInteractions.Count; idx++)
            {
                var ci = openInteractions[idx];
                var target = PickTarget(idx);
                var targetName = PickTargetName(target);
                ci.AssignedToUserId = target.Id;
                ci.AssignedToUsername = target.Username;
                ci.ModifiedDate = nowUtc;
                interactionRepo.Update(ci);

                await timelineRepo.AddAsync(new ActivityTimelineEntry
                {
                    EntityType = "CustomerInteraction",
                    EntityId = ci.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Handover",
                    Summary = $"Müşteri talebi devredildi: {fromName} → {targetName}",
                    Reason = reason,
                    RevisionDiffJson = JsonSerializer.Serialize(new { fromUserId = request.FromUserId, toUserId = target.Id }),
                    CorrelationId = correlationId
                });
            }

            var openInstallations = (await installationRepo.FindAsync(i =>
                i.TechnicianId == request.FromUserId && i.CompletedAt == null)).ToList();

            for (int idx = 0; idx < openInstallations.Count; idx++)
            {
                var inst = openInstallations[idx];
                var target = PickTarget(idx);
                var targetName = PickTargetName(target);
                inst.TechnicianId = target.Id;
                inst.TechnicianName = targetName;
                installationRepo.Update(inst);

                await timelineRepo.AddAsync(new ActivityTimelineEntry
                {
                    EntityType = "InstallationOrder",
                    EntityId = inst.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Handover",
                    Summary = $"Montaj görevi devredildi: {fromName} → {targetName}",
                    Reason = reason,
                    CorrelationId = correlationId
                });
            }

            await _unitOfWork.SaveChangesAsync();

            _eventBus.Publish(new WorkOrderHandoverEvent(
                request.FromUserId, fromName,
                request.ToUserId, toName,
                openJobs.Count, openInteractions.Count, openInstallations.Count,
                reason, actor, nowUtc));

            return Result.Success(new HandoverSummaryDto(
                request.FromUserId, fromName,
                request.ToUserId, toName,
                openJobs.Count, openInteractions.Count, openInstallations.Count,
                reason));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Personel görev devri başarısız. From={FromId}, To={ToId}", request.FromUserId, request.ToUserId);
            return Result.Failure<HandoverSummaryDto>($"Görev devri tamamlanamadı: {ex.GetBaseException().Message}");
        }
    }
}
