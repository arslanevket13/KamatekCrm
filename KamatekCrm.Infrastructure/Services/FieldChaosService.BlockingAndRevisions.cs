using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.Common;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed partial class FieldChaosService
{
    public static readonly IReadOnlySet<string> AllowedBlockStates = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Blokeli: Tedarikçi Bekleniyor",
        "Müşteri Revizyon İstedi",
        "Erişim Sağlanamadı",
        "Kısmi İptal / Tasfiye"
    };

    public async Task<Result<ChaosActionResult>> SetBlockingStateAsync(
        BlockJobRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ServiceJobId <= 0)
            return Result.Failure<ChaosActionResult>("Geçersiz iş emri numarası.");
        if (string.IsNullOrWhiteSpace(request.BlockedStateCode))
            return Result.Failure<ChaosActionResult>("Blokaj durumu seçilmelidir.");
        if (string.IsNullOrWhiteSpace(request.BlockReason))
            return Result.Failure<ChaosActionResult>("Blokaj gerekçesi zorunludur.");
        if (request.NextOwnerUserId <= 0)
            return Result.Failure<ChaosActionResult>("Sahipsiz iş bırakılamaz: Sonraki sorumlu personel zorunludur.");
        if (request.NextFollowUpUtc <= DateTime.UtcNow.AddMinutes(-5))
            return Result.Failure<ChaosActionResult>("Sahipsiz iş bırakılamaz: Gelecek bir takip tarih/saati (UTC) zorunludur.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            var followUpUtc = EnsureUtc(request.NextFollowUpUtc);
            var actor = string.IsNullOrWhiteSpace(request.ActorUsername) ? "Sistem" : request.ActorUsername.Trim();
            var stateCode = request.BlockedStateCode.Trim();
            var reason = request.BlockReason.Trim();

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(j => j.Id == request.ServiceJobId && !j.IsDeleted, cancellationToken);
                if (job is null)
                    return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                var nextOwner = await context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == request.NextOwnerUserId && u.IsActive, cancellationToken);
                if (nextOwner is null)
                    return Result.Failure<ChaosActionResult>("Seçilen sonraki sorumlu personel bulunamadı veya pasif.");

                job.BlockedStateCode = stateCode;
                job.BlockReason = reason;
                job.BlockedSupplierId = request.BlockedSupplierId;
                job.BlockedProductId = request.BlockedProductId;
                job.AssignedUserId = nextOwner.Id;
                job.AssignedTechnicianId = nextOwner.Id;
                job.AssignedTechnician = string.IsNullOrWhiteSpace(nextOwner.AdSoyad) ? nextOwner.Username : nextOwner.AdSoyad;
                job.NextFollowUpUtc = followUpUtc;
                job.FollowUpNote = $"{stateCode}: {reason}";
                job.Status = stateCode.Contains("Tedarikçi", StringComparison.OrdinalIgnoreCase)
                    ? JobStatus.WaitingForParts
                    : JobStatus.WaitingForApproval;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = $"{stateCode} — Sorumlu: {job.AssignedTechnician}, Takip: {followUpUtc.ToLocalTime():dd.MM.yyyy HH:mm}. Gerekçe: {reason}";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Chaos.Blocked",
                    Summary = summary,
                    Reason = reason,
                    RevisionDiffJson = JsonSerializer.Serialize(new
                    {
                        stateCode,
                        request.BlockedSupplierId,
                        request.BlockedProductId,
                        request.NextOwnerUserId,
                        followUpUtc
                    })
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id,
                    "SetBlockingState",
                    stateCode,
                    followUpUtc,
                    summary));
            });
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Blokaj durumu atanamadı (JobId={request.ServiceJobId}, State={request.BlockedStateCode}): {ex}");
            return Result.Failure<ChaosActionResult>("Blokaj durumu kaydedilirken hata oluştu.");
        }
    }

    public async Task<Result<QuoteRevisionResultDto>> CreateQuoteRevisionAsync(
        int sourceQuoteId,
        string actorUsername,
        string? revisionNote = null,
        CancellationToken cancellationToken = default)
    {
        if (sourceQuoteId <= 0)
            return Result.Failure<QuoteRevisionResultDto>("Geçersiz teklif numarası.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            var actor = string.IsNullOrWhiteSpace(actorUsername) ? "Sistem" : actorUsername.Trim();

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async _ =>
            {
                var source = await context.Quotes
                    .Include(q => q.Lines)
                    .FirstOrDefaultAsync(q => q.Id == sourceQuoteId, cancellationToken);
                if (source is null)
                    return Result.Failure<QuoteRevisionResultDto>("Kaynak teklif bulunamadı.");

                var rootId = source.ParentQuoteId ?? source.Id;
                var maxRev = await context.Quotes
                    .Where(q => q.Id == rootId || q.ParentQuoteId == rootId)
                    .MaxAsync(q => (int?)q.RevisionNumber, cancellationToken) ?? source.RevisionNumber;

                var nextRev = Math.Max(maxRev, source.RevisionNumber) + 1;
                var baseNumber = source.QuoteNumber.Contains("-R", StringComparison.OrdinalIgnoreCase)
                    ? source.QuoteNumber[..source.QuoteNumber.IndexOf("-R", StringComparison.OrdinalIgnoreCase)]
                    : source.QuoteNumber;

                var cloned = new Quote
                {
                    QuoteNumber = $"{baseNumber}-R{nextRev}",
                    CustomerId = source.CustomerId,
                    Date = nowUtc,
                    ValidUntil = nowUtc.AddDays(15),
                    Status = QuoteStatus.Draft,
                    QuoteTitle = source.QuoteTitle,
                    Currency = source.Currency,
                    SubTotal = source.SubTotal,
                    TotalDiscount = source.TotalDiscount,
                    TotalTax = source.TotalTax,
                    GrandTotal = source.GrandTotal,
                    TermsAndConditions = source.TermsAndConditions,
                    RevisionNumber = nextRev,
                    ParentQuoteId = rootId,
                    Lines = source.Lines.Select(l => new QuoteLine
                    {
                        ProductId = l.ProductId,
                        ProductName = l.ProductName,
                        ProductCode = l.ProductCode,
                        Quantity = l.Quantity,
                        Unit = l.Unit,
                        PurchasePrice = l.PurchasePrice,
                        UnitPrice = l.UnitPrice,
                        DiscountPercent = l.DiscountPercent,
                        TaxPercent = l.TaxPercent,
                        LineTotal = l.LineTotal
                    }).ToList()
                };

                context.Quotes.Add(cloned);
                await context.SaveChangesAsync(cancellationToken);

                var diffSummary = $"v{source.RevisionNumber} ({source.QuoteNumber}, {source.Lines.Count} kalem, {source.GrandTotal:N2} {source.Currency}) → v{nextRev} ({cloned.QuoteNumber})";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "Quote",
                    EntityId = cloned.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Quote.RevisionCreated",
                    Summary = string.IsNullOrWhiteSpace(revisionNote)
                        ? $"Teklif revizyonu oluşturuldu: {diffSummary}"
                        : $"Teklif revizyonu oluşturuldu: {diffSummary}. Not: {revisionNote.Trim()}",
                    Reason = revisionNote?.Trim() ?? "Revizyon zinciri"
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new QuoteRevisionResultDto(
                    cloned.Id,
                    rootId,
                    nextRev,
                    cloned.QuoteNumber,
                    source.GrandTotal,
                    cloned.GrandTotal,
                    diffSummary));
            });
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Teklif revizyonu oluşturulamadı (SourceQuoteId={sourceQuoteId}): {ex}");
            return Result.Failure<QuoteRevisionResultDto>("Teklif revizyonu oluşturulurken hata oluştu.");
        }
    }

    public async Task<Result<ChaosActionResult>> PartialCancelAndSettleAsync(
        PartialCancellationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ServiceJobId <= 0)
            return Result.Failure<ChaosActionResult>("Geçersiz iş emri numarası.");
        if (request.CompletedWorkBillableAmount < 0)
            return Result.Failure<ChaosActionResult>("Tasfiye/keşif tutarı negatif olamaz.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result.Failure<ChaosActionResult>("Kısmi iptal / tasfiye gerekçesi zorunludur.");

        try
        {
            var nowUtc = DateTime.UtcNow;
            var actor = string.IsNullOrWhiteSpace(request.ActorUsername) ? "Sistem" : request.ActorUsername.Trim();
            var reason = request.Reason.Trim();

            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            return await context.ExecuteInTransactionAsync(async _ =>
            {
                var job = await context.ServiceJobs
                    .Include(j => j.ServiceJobItems)
                    .FirstOrDefaultAsync(j => j.Id == request.ServiceJobId && !j.IsDeleted, cancellationToken);
                if (job is null)
                    return Result.Failure<ChaosActionResult>("İş emri bulunamadı.");

                int releasedUnits = 0;
                if (request.ReleaseUnusedReservedStock && job.ServiceJobItems.Count > 0)
                {
                    var productIds = job.ServiceJobItems
                        .Where(i => i.ProductId.HasValue && i.QuantityUsed > 0)
                        .Select(i => i.ProductId!.Value)
                        .Distinct()
                        .ToList();

                    if (productIds.Count > 0)
                    {
                        var products = await context.Products
                            .Where(p => productIds.Contains(p.Id))
                            .ToDictionaryAsync(p => p.Id, cancellationToken);

                        foreach (var item in job.ServiceJobItems)
                        {
                            if (!item.ProductId.HasValue || item.QuantityUsed <= 0) continue;
                            if (products.TryGetValue(item.ProductId.Value, out var product))
                            {
                                product.TotalStockQuantity += item.QuantityUsed;
                                releasedUnits += item.QuantityUsed;
                            }
                        }
                    }
                }

                job.Status = JobStatus.Cancelled;
                job.BlockedStateCode = "Kısmi İptal / Tasfiye";
                job.BlockReason = reason;
                job.BlockedProductId = null;
                job.BlockedSupplierId = null;
                job.TotalAmount = request.CompletedWorkBillableAmount;
                job.ScheduledDate = null;
                job.CompletedDate = nowUtc;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var summary = $"Kısmi İptal / Tasfiye uygulandı. Faturalanan kısmi tutar: {request.CompletedWorkBillableAmount:N2} ₺, iade edilen stok: {releasedUnits} adet. Gerekçe: {reason}";
                context.ActivityTimelineEntries.Add(new ActivityTimelineEntry
                {
                    EntityType = "ServiceJob",
                    EntityId = job.Id,
                    OccurredAtUtc = nowUtc,
                    ActorUsername = actor,
                    ActionType = "Chaos.PartialCancellation",
                    Summary = summary,
                    Reason = reason,
                    RevisionDiffJson = JsonSerializer.Serialize(new
                    {
                        billableAmount = request.CompletedWorkBillableAmount,
                        releasedUnits,
                        reason
                    })
                });

                await context.SaveChangesAsync(cancellationToken);
                return Result.Success(new ChaosActionResult(
                    job.Id,
                    "PartialCancelAndSettle",
                    "Kısmi İptal / Tasfiye",
                    null,
                    summary));
            });
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Kısmi iptal / tasfiye başarısız (JobId={request.ServiceJobId}): {ex}");
            return Result.Failure<ChaosActionResult>("Kısmi iptal / tasfiye işlemi tamamlanamadı.");
        }
    }
}
