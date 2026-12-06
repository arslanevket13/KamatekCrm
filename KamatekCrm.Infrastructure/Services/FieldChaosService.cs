using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Common;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Planlama kuyruğu, tek tıkla saha kaos yönetimi ve stok kabulü sonrası
/// otomatik "Montaja Hazır" geçiş servisi. Tüm yazımlar ExecuteInTransactionAsync +
/// ActivityTimelineEntry + IDomainEventBus ile atomik çalışır.
/// </summary>
public sealed partial class FieldChaosService : IFieldChaosService
{
    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IDomainEventBus _eventBus;

    public FieldChaosService(
        IDbContextFactory<AppDbContext> contextFactory,
        IDomainEventBus eventBus)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
    }

    public async Task<Result<IReadOnlyList<PlanningQueueItemDto>>> GetApprovedPlanningQueueAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var acceptedQuotes = await context.WorkOrderQuotations
                .AsNoTracking()
                .Include(q => q.ServiceJob)
                    .ThenInclude(j => j!.Customer)
                .Include(q => q.Items)
                .Where(q => q.Status == QuotationStatus.Accepted
                    && q.ServiceJob != null
                    && !q.ServiceJob.IsDeleted
                    && q.ServiceJob.Status != JobStatus.Completed
                    && q.ServiceJob.Status != JobStatus.Cancelled
                    && q.ServiceJob.Status != JobStatus.Delivered
                    && q.ServiceJob.Status != JobStatus.InstallationCompleted)
                .OrderBy(q => q.IssuedDate)
                .Take(200)
                .ToListAsync(cancellationToken);

            var productIds = acceptedQuotes
                .SelectMany(q => q.Items)
                .Where(i => i.ProductId.HasValue)
                .Select(i => i.ProductId!.Value)
                .Distinct()
                .ToList();

            var stockMap = productIds.Count == 0
                ? new Dictionary<int, int>()
                : await context.Products
                    .AsNoTracking()
                    .Where(p => productIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, p => p.TotalStockQuantity, cancellationToken);

            var result = new List<PlanningQueueItemDto>(acceptedQuotes.Count);
            foreach (var quote in acceptedQuotes)
            {
                var job = quote.ServiceJob!;
                var missing = new List<string>();
                foreach (var item in quote.Items)
                {
                    if (!item.ProductId.HasValue) continue;
                    var available = stockMap.TryGetValue(item.ProductId.Value, out var qty) ? qty : 0;
                    if (available < (int)Math.Ceiling(item.Quantity))
                    {
                        missing.Add($"{item.ProductName} (Gerekli: {item.Quantity:N0}, Stok: {available})");
                    }
                }

                result.Add(new PlanningQueueItemDto(
                    ServiceJobId: job.Id,
                    CustomerName: job.Customer?.FullName ?? "Müşteri",
                    Description: job.Description,
                    QuotationNumber: quote.QuotationNumber,
                    ApprovedAmount: quote.TotalAmount,
                    ApprovedAtUtc: quote.IssuedDate,
                    HasStockShortage: missing.Count > 0,
                    StockShortageSummary: missing.Count > 0 ? string.Join(", ", missing) : "Stok hazır",
                    ScheduledDateUtc: job.ScheduledDate,
                    AssignedTechnician: job.AssignedTechnician));
            }

            return Result.Success<IReadOnlyList<PlanningQueueItemDto>>(result);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Planlama kuyruğu yüklenirken hata oluştu: {ex}");
            return Result.Failure<IReadOnlyList<PlanningQueueItemDto>>("Planlama kuyruğu yüklenemedi.");
        }
    }

    public async Task<Result<ChaosActionResult>> ReportCustomerAbsentAndRescheduleAsync(
        int jobId,
        DateTime newScheduledDateUtc,
        string actor,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        if (jobId <= 0) return Result.Failure<ChaosActionResult>("Geçersiz iş emri numarası.");

        try
        {
            var utcTarget = EnsureUtc(newScheduledDateUtc);
            var nowUtc = DateTime.UtcNow;
            DateTime? oldDate = null;
            int? techId = null;
            string? techName = null;

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var res = await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId && !j.IsDeleted, cancellationToken);
                if (job == null) return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                oldDate = job.ScheduledDate;
                techId = job.AssignedTechnicianId;
                techName = job.AssignedTechnician;
                job.ScheduledDate = utcTarget;
                job.Status = JobStatus.InstallationPlanned;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = string.IsNullOrWhiteSpace(note)
                    ? $"Müşteri evde yok — randevu {utcTarget.ToLocalTime():dd.MM.yyyy HH:mm} tarihine ertelendi."
                    : $"Müşteri evde yok — randevu {utcTarget.ToLocalTime():dd.MM.yyyy HH:mm} tarihine ertelendi. Not: {note.Trim()}";

                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor,
                    ActionType = "Chaos.CustomerAbsent",
                    Summary = summary,
                    Reason = "Müşteri Evde Yok / Ertele"
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id, "CustomerAbsent", "Montaj Planlandı (Ertelendi)", utcTarget, summary));
            });

            if (res.IsSuccess)
            {
                _eventBus.Publish(new AppointmentRescheduledEvent(
                    jobId, techId, techName, oldDate, utcTarget, "Müşteri Evde Yok / Ertele", actor, nowUtc));
            }
            return res;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Müşteri evde yok/ertele aksiyonu başarısız. JobId={jobId}: {ex}");
            return Result.Failure<ChaosActionResult>("Randevu ertelenemedi.");
        }
    }

    public async Task<Result<ChaosActionResult>> ReportMissingOrWrongMaterialAsync(
        int jobId,
        string materialDetail,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (jobId <= 0) return Result.Failure<ChaosActionResult>("Geçersiz iş emri numarası.");
        if (string.IsNullOrWhiteSpace(materialDetail))
            return Result.Failure<ChaosActionResult>("Eksik veya yanlış malzeme açıklaması zorunludur.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            DateTime? oldDate = null;
            int? techId = null;
            string? techName = null;

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var res = await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId && !j.IsDeleted, cancellationToken);
                if (job == null) return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                oldDate = job.ScheduledDate;
                techId = job.AssignedTechnicianId;
                techName = job.AssignedTechnician;
                job.Status = JobStatus.WaitingForParts;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = $"Eksik/yanlış malzeme bildirildi: {materialDetail.Trim()} (Durum: Parça Bekleniyor)";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor,
                    ActionType = "Chaos.MissingMaterial",
                    Summary = summary,
                    Reason = materialDetail.Trim()
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id, "MissingMaterial", "Parça Bekleniyor", job.ScheduledDate, summary));
            });

            if (res.IsSuccess)
            {
                _eventBus.Publish(new AppointmentRescheduledEvent(
                    jobId, techId, techName, oldDate, oldDate ?? nowUtc, "Eksik/Yanlış Malzeme", actor, nowUtc));
            }
            return res;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Eksik malzeme bildirimi başarısız. JobId={jobId}: {ex}");
            return Result.Failure<ChaosActionResult>("Eksik malzeme bildirilemedi.");
        }
    }

    public async Task<Result<ChaosActionResult>> ReportCustomerCancelledAsync(
        int jobId,
        string reason,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (jobId <= 0) return Result.Failure<ChaosActionResult>("Geçersiz iş emri numarası.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Müşteri caydı" : reason.Trim();
            DateTime? oldDate = null;
            int? techId = null;
            string? techName = null;

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var res = await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId && !j.IsDeleted, cancellationToken);
                if (job == null) return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                oldDate = job.ScheduledDate;
                techId = job.AssignedTechnicianId;
                techName = job.AssignedTechnician;
                job.Status = JobStatus.Cancelled;
                job.ScheduledDate = null;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = $"Müşteri caydı — iş emri iptal edildi ve takvim slotu serbest bırakıldı. Gerekçe: {cleanReason}";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor,
                    ActionType = "Chaos.CustomerCancelled",
                    Summary = summary,
                    Reason = cleanReason
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id, "CustomerCancelled", "İptal Edildi", null, summary));
            });

            if (res.IsSuccess)
            {
                _eventBus.Publish(new AppointmentRescheduledEvent(
                    jobId, techId, techName, oldDate, nowUtc, "Müşteri Caydı (İptal)", actor, nowUtc));
            }
            return res;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Müşteri iptal aksiyonu başarısız. JobId={jobId}: {ex}");
            return Result.Failure<ChaosActionResult>("İş emri iptal edilemedi.");
        }
    }

    public async Task<Result<ChaosActionResult>> ReassignToTeamAsync(
        int jobId,
        int targetTechnicianId,
        string actor,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (jobId <= 0 || targetTechnicianId <= 0)
            return Result.Failure<ChaosActionResult>("Geçerli iş emri ve hedef teknisyen seçilmelidir.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            var cleanReason = string.IsNullOrWhiteSpace(reason) ? "Saha ekip devri" : reason.Trim();
            int fromTechId = 0;
            string oldName = "Atanmamış";
            string newName = string.Empty;

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var res = await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId && !j.IsDeleted, cancellationToken);
                if (job == null) return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                var targetUser = await context.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == targetTechnicianId, cancellationToken);
                if (targetUser == null) return Result.Failure<ChaosActionResult>("Hedef teknisyen bulunamadı.");

                fromTechId = job.AssignedTechnicianId ?? 0;
                oldName = job.AssignedTechnician ?? "Atanmamış";
                newName = targetUser.AdSoyad;
                job.AssignedTechnicianId = targetUser.Id;
                job.AssignedTechnician = targetUser.AdSoyad;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = $"Ekibe devredildi: {oldName} → {targetUser.AdSoyad}. Gerekçe: {cleanReason}";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor,
                    ActionType = "Chaos.ReassignTeam",
                    Summary = summary,
                    Reason = cleanReason
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id, "ReassignTeam", $"Devredildi ({targetUser.AdSoyad})", job.ScheduledDate, summary));
            });

            if (res.IsSuccess)
            {
                _eventBus.Publish(new WorkOrderHandoverEvent(
                    FromUserId: fromTechId,
                    FromUserName: oldName,
                    ToUserId: targetTechnicianId,
                    ToUserName: newName,
                    TransferredJobsCount: 1,
                    TransferredInteractionsCount: 0,
                    TransferredInstallationsCount: 1,
                    Reason: cleanReason,
                    Actor: actor,
                    OccurredAtUtc: nowUtc));
            }
            return res;
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Ekibe devir aksiyonu başarısız. JobId={jobId}: {ex}");
            return Result.Failure<ChaosActionResult>("Ekibe devir yapılamadı.");
        }
    }

    public async Task<Result<IReadOnlyList<int>>> PromoteReadyInstallationsOnStockReceivedAsync(
        int productId,
        int receivedQuantity,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (productId <= 0 || receivedQuantity <= 0)
            return Result.Success<IReadOnlyList<int>>(Array.Empty<int>());

        try
        {
            var nowUtc = DateTime.UtcNow;
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var waitingJobs = await context.ServiceJobs
                .Include(j => j.ServiceJobItems)
                .Where(j => !j.IsDeleted
                    && ((j.Status == JobStatus.WaitingForParts && j.ServiceJobItems.Any(i => i.ProductId == productId))
                        || j.BlockedProductId == productId))
                .ToListAsync(cancellationToken);

            if (waitingJobs.Count == 0)
                return Result.Success<IReadOnlyList<int>>(Array.Empty<int>());

            var allNeededProductIds = waitingJobs
                .SelectMany(j => j.ServiceJobItems)
                .Where(i => i.ProductId.HasValue)
                .Select(i => i.ProductId!.Value)
                .Distinct()
                .ToList();

            var stockMap = await context.Products
                .AsNoTracking()
                .Where(p => allNeededProductIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.TotalStockQuantity, cancellationToken);

            var promotedIds = new List<int>();
            await context.ExecuteInTransactionAsync(async _ =>
            {
                foreach (var job in waitingJobs)
                {
                    bool wasExplicitlyBlockedOnProduct = job.BlockedProductId == productId;
                    var allAvailable = job.ServiceJobItems
                        .Where(item => item.ProductId.HasValue)
                        .All(item => stockMap.TryGetValue(item.ProductId!.Value, out var qty) && qty >= item.QuantityUsed);

                    if (!allAvailable && !wasExplicitlyBlockedOnProduct) continue;

                    job.Status = JobStatus.InstallationPlanned;
                    if (wasExplicitlyBlockedOnProduct)
                    {
                        job.BlockedProductId = null;
                        job.BlockedSupplierId = null;
                        job.BlockedStateCode = null;
                        job.BlockReason = null;
                    }
                    job.ModifiedDate = nowUtc;
                    job.ModifiedBy = actor;
                    promotedIds.Add(job.Id);

                    context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                    {
                        EntityType = "ServiceJob",
                        EntityId = job.Id,
                        OccurredAtUtc = nowUtc,
                        ActorUsername = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor,
                        ActionType = "StockReceived.AutoUnblock",
                        Summary = $"Beklenen malzeme depoya girdi (#{productId}, +{receivedQuantity}) → İş emri blokajı kaldırıldı ve Montaja Hazır durumuna alındı.",
                        Reason = "Beklenen malzeme depoya girdi"
                    });
                }

                if (promotedIds.Count > 0)
                {
                    await context.SaveChangesAsync(cancellationToken);
                }

                return true;
            });

            return Result.Success<IReadOnlyList<int>>(promotedIds);
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Stok kabulü sonrası otomatik Montaja Hazır geçişi başarısız. ProductId={productId}: {ex}");
            return Result.Failure<IReadOnlyList<int>>("Bekleyen montajlar güncellenemedi.");
        }
    }

    private static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime()
    };
}
