using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: supplier360-timeline-reminders-pulse
public sealed partial class Supplier360Service
{
    public async Task<Result<IReadOnlyList<SupplierTimelineItemDto>>> GetSupplierUnifiedTimelineAsync(
        int supplierId,
        string? typeFilter = null,
        string? search = null,
        int take = 60,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierTimelineItemDto>>(Array.Empty<SupplierTimelineItemDto>());

        var safeTake = Math.Clamp(take, 10, 200);
        var filter = string.IsNullOrWhiteSpace(typeFilter) ? "All" : typeFilter.Trim();
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var items = new List<SupplierTimelineItemDto>(safeTake * 2);

        if (filter is "All" or "Order")
        {
            var orders = await ctx.PurchaseOrders.AsNoTracking()
                .Where(po => po.SupplierId == supplierId && !po.IsDeleted)
                .OrderByDescending(po => po.OrderDate)
                .Take(safeTake)
                .Select(po => new
                {
                    po.Id,
                    po.OrderDate,
                    po.InvoiceNumber,
                    po.WaybillNumber,
                    po.TotalAmount,
                    po.Status,
                    po.Notes
                })
                .ToListAsync(cancellationToken);

            foreach (var po in orders)
            {
                var docNo = !string.IsNullOrWhiteSpace(po.InvoiceNumber) ? po.InvoiceNumber : $"PO-{po.Id}";
                var sub = !string.IsNullOrWhiteSpace(po.WaybillNumber)
                    ? $"İrsaliye: {po.WaybillNumber}"
                    : (string.IsNullOrWhiteSpace(po.Notes) ? "Satın alma siparişi" : po.Notes);
                items.Add(new SupplierTimelineItemDto(
                    "Order",
                    EnsureUtc(po.OrderDate),
                    $"Sipariş {docNo}",
                    sub,
                    po.TotalAmount,
                    po.Status.ToString(),
                    "Sistem",
                    "PurchaseOrder",
                    po.Id));
            }
        }

        if (filter is "All" or "Finance")
        {
            var txList = await ctx.SupplierTransactions.AsNoTracking()
                .Where(t => t.SupplierId == supplierId && !t.IsReversed)
                .OrderByDescending(t => t.CreatedAtUtc)
                .Take(safeTake)
                .Select(t => new
                {
                    t.Id,
                    t.Type,
                    t.Amount,
                    t.ReferenceNo,
                    t.Description,
                    t.CreatedAtUtc,
                    t.CreatedBy
                })
                .ToListAsync(cancellationToken);

            foreach (var t in txList)
            {
                var signedAmount = t.Type is SupplierTransactionType.Payment or SupplierTransactionType.Return
                    ? -Math.Abs(t.Amount)
                    : Math.Abs(t.Amount);
                var title = t.Type switch
                {
                    SupplierTransactionType.Payment => "Ödeme Çıkışı",
                    SupplierTransactionType.Return => "İade / Mahsup",
                    SupplierTransactionType.Adjustment => "Cari Düzeltme",
                    _ => "Borç / Fatura Kaydı"
                };
                var subtitle = string.IsNullOrWhiteSpace(t.ReferenceNo)
                    ? t.Description
                    : $"{t.ReferenceNo} — {t.Description}".Trim(' ', '—');
                items.Add(new SupplierTimelineItemDto(
                    "Finance",
                    EnsureUtc(t.CreatedAtUtc),
                    title,
                    string.IsNullOrWhiteSpace(subtitle) ? "Cari hareket" : subtitle,
                    signedAmount,
                    t.Type.ToString(),
                    string.IsNullOrWhiteSpace(t.CreatedBy) ? "Sistem" : t.CreatedBy,
                    "SupplierTransaction",
                    t.Id));
            }
        }

        if (filter is "All" or "Document")
        {
            var docs = await ctx.SupplierDocuments.AsNoTracking()
                .Where(d => d.SupplierId == supplierId && !d.IsDeleted)
                .OrderByDescending(d => d.UploadedAtUtc)
                .Take(safeTake)
                .Select(d => new
                {
                    d.Id,
                    d.Category,
                    d.FileName,
                    d.DocumentNumber,
                    d.UploadedAtUtc,
                    d.UploadedBy
                })
                .ToListAsync(cancellationToken);

            foreach (var d in docs)
            {
                var sub = string.IsNullOrWhiteSpace(d.DocumentNumber)
                    ? d.Category
                    : $"{d.Category} · No: {d.DocumentNumber}";
                items.Add(new SupplierTimelineItemDto(
                    "Document",
                    EnsureUtc(d.UploadedAtUtc),
                    $"Evrak: {d.FileName}",
                    sub,
                    null,
                    d.Category,
                    string.IsNullOrWhiteSpace(d.UploadedBy) ? "Sistem" : d.UploadedBy,
                    "SupplierDocument",
                    d.Id));
            }
        }

        if (filter is "All" or "Interaction")
        {
            var interactions = await ctx.SupplierInteractions.AsNoTracking()
                .Where(i => i.SupplierId == supplierId)
                .OrderByDescending(i => i.CreatedAtUtc)
                .Take(safeTake)
                .Select(i => new
                {
                    i.Id,
                    i.Channel,
                    i.Direction,
                    i.Outcome,
                    i.Subject,
                    i.Summary,
                    i.CreatedAtUtc,
                    i.CreatedBy
                })
                .ToListAsync(cancellationToken);

            foreach (var i in interactions)
            {
                var title = string.IsNullOrWhiteSpace(i.Subject) ? $"{i.Channel} Görüşmesi" : i.Subject;
                var subtitle = string.IsNullOrWhiteSpace(i.Summary) ? $"{i.Channel} · {i.Direction}" : i.Summary;
                items.Add(new SupplierTimelineItemDto(
                    "Interaction",
                    EnsureUtc(i.CreatedAtUtc),
                    title,
                    subtitle,
                    null,
                    i.Outcome,
                    string.IsNullOrWhiteSpace(i.CreatedBy) ? "Sistem" : i.CreatedBy,
                    "SupplierInteraction",
                    i.Id));
            }
        }

        if (filter is "All" or "Rma")
        {
            var rmas = await ctx.SupplierRmas.AsNoTracking()
                .Where(r => r.SupplierId == supplierId)
                .OrderByDescending(r => r.SentAtUtc)
                .Take(safeTake)
                .Select(r => new
                {
                    r.Id,
                    r.RmaNumber,
                    r.Reason,
                    r.Quantity,
                    r.Status,
                    r.CreditNoteAmount,
                    r.SentAtUtc,
                    r.CreatedBy
                })
                .ToListAsync(cancellationToken);

            foreach (var r in rmas)
            {
                items.Add(new SupplierTimelineItemDto(
                    "Rma",
                    EnsureUtc(r.SentAtUtc),
                    $"RMA {r.RmaNumber} (x{r.Quantity})",
                    string.IsNullOrWhiteSpace(r.Reason) ? "Arıza / iade süreci" : r.Reason,
                    r.CreditNoteAmount > 0m ? -r.CreditNoteAmount : null,
                    r.Status.ToString(),
                    string.IsNullOrWhiteSpace(r.CreatedBy) ? "Sistem" : r.CreatedBy,
                    "SupplierRma",
                    r.Id));
            }
        }

        IEnumerable<SupplierTimelineItemDto> query = items;
        if (term is not null)
        {
            query = query.Where(x =>
                x.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.Subtitle.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                x.StatusBadge.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var result = query
            .OrderByDescending(x => x.OccurredAtUtc)
            .Take(safeTake)
            .ToList();

        return Result.Success<IReadOnlyList<SupplierTimelineItemDto>>(result);
    }

    public async Task<Result<SupplierScorecard360Dto>> GetSupplierScorecardAsync(
        int supplierId,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Failure<SupplierScorecard360Dto>("Geçersiz tedarikçi ID.");

        var nowUtc = DateTime.UtcNow;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var totalOrders = await ctx.PurchaseOrders.AsNoTracking()
            .CountAsync(po => po.SupplierId == supplierId && !po.IsDeleted, cancellationToken);

        var completedOrders = await ctx.PurchaseOrders.AsNoTracking()
            .CountAsync(po => po.SupplierId == supplierId && !po.IsDeleted &&
                              (po.Status == PurchaseStatus.Received || po.Status == PurchaseStatus.Completed),
                cancellationToken);

        decimal? onTimePct = totalOrders > 0
            ? Math.Round((decimal)completedOrders / totalOrders * 100m, 1)
            : null;

        var totalRma = await ctx.SupplierRmas.AsNoTracking()
            .CountAsync(r => r.SupplierId == supplierId, cancellationToken);

        var openRma = await ctx.SupplierRmas.AsNoTracking()
            .CountAsync(r => r.SupplierId == supplierId &&
                             (r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting),
                cancellationToken);

        var debtSum = await ctx.SupplierTransactions.AsNoTracking()
            .Where(t => t.SupplierId == supplierId && !t.IsReversed && t.Type == SupplierTransactionType.Debt)
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0m;

        var creditSum = await ctx.SupplierTransactions.AsNoTracking()
            .Where(t => t.SupplierId == supplierId && !t.IsReversed &&
                        (t.Type == SupplierTransactionType.Payment || t.Type == SupplierTransactionType.Return))
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0m;

        var openBalance = Math.Max(0m, debtSum - creditSum);

        var overdueDebtSum = await ctx.SupplierTransactions.AsNoTracking()
            .Where(t => t.SupplierId == supplierId && !t.IsReversed &&
                        t.Type == SupplierTransactionType.Debt &&
                        t.DueDateUtc.HasValue && t.DueDateUtc.Value < nowUtc)
            .SumAsync(t => (decimal?)t.Amount, cancellationToken) ?? 0m;

        var overdueBalance = Math.Min(openBalance, overdueDebtSum);

        var lastInteraction = await ctx.SupplierInteractions.AsNoTracking()
            .Where(i => i.SupplierId == supplierId)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Select(i => (DateTime?)i.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var upcomingReminders = await ctx.SupplierReminders.AsNoTracking()
            .CountAsync(r => r.SupplierId == supplierId && !r.IsCompleted, cancellationToken);

        // Deterministik 0-LLM karne puanı (0..100)
        decimal score = 100m;
        if (onTimePct.HasValue)
            score -= (100m - onTimePct.Value) * 0.35m;
        score -= Math.Min(25m, openRma * 5m);
        if (overdueBalance > 0m)
            score -= 20m;
        else if (openBalance > 0m && debtSum > 0m && (openBalance / debtSum) > 0.7m)
            score -= 8m;

        var finalScore = (int)Math.Clamp(Math.Round(score, 0), 0m, 100m);

        return Result.Success(new SupplierScorecard360Dto(
            supplierId,
            totalOrders,
            onTimePct,
            openRma,
            totalRma,
            openBalance,
            overdueBalance,
            lastInteraction,
            upcomingReminders,
            finalScore));
    }

    public async Task<Result<IReadOnlyList<SupplierReminderDto>>> GetSupplierRemindersAsync(
        int supplierId,
        bool includeCompleted = false,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierReminderDto>>(Array.Empty<SupplierReminderDto>());

        var nowUtc = DateTime.UtcNow;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = ctx.SupplierReminders.AsNoTracking()
            .Include(r => r.Supplier)
            .Include(r => r.Contact)
            .Where(r => r.SupplierId == supplierId);

        if (!includeCompleted)
            query = query.Where(r => !r.IsCompleted);

        var rows = await query
            .OrderBy(r => r.IsCompleted)
            .ThenBy(r => r.DueAtUtc)
            .Take(100)
            .Select(r => new SupplierReminderDto(
                r.Id,
                r.SupplierId,
                string.IsNullOrWhiteSpace(r.Supplier.CompanyName) ? r.Supplier.Name : r.Supplier.CompanyName,
                r.ContactId,
                r.Contact != null ? r.Contact.FullName : null,
                r.Title,
                r.ReminderType,
                r.DueAtUtc,
                r.Priority,
                r.Notes,
                r.IsCompleted,
                r.CompletedAtUtc,
                r.CompletedBy,
                r.CreatedBy,
                r.CreatedAtUtc,
                !r.IsCompleted && r.DueAtUtc < nowUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<SupplierReminderDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<SupplierInteractionDto>>> GetSupplierInteractionsAsync(
        int supplierId,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierInteractionDto>>(Array.Empty<SupplierInteractionDto>());

        var safeTake = Math.Clamp(take, 10, 200);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await ctx.SupplierInteractions.AsNoTracking()
            .Include(i => i.Contact)
            .Where(i => i.SupplierId == supplierId)
            .OrderByDescending(i => i.CreatedAtUtc)
            .Take(safeTake)
            .Select(i => new SupplierInteractionDto(
                i.Id,
                i.SupplierId,
                i.ContactId,
                i.Contact != null ? i.Contact.FullName : null,
                i.Channel,
                i.Direction,
                i.Outcome,
                i.Subject,
                i.Summary,
                i.PromisedDateUtc,
                i.RelatedEntityType,
                i.RelatedEntityId,
                i.CreatedBy,
                i.CreatedAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<SupplierInteractionDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<SupplierCategorizedDocumentDto>>> GetSupplierDocumentsByCategoryAsync(
        int supplierId,
        string? docCategory = null,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierCategorizedDocumentDto>>(Array.Empty<SupplierCategorizedDocumentDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = ctx.SupplierDocuments.AsNoTracking()
            .Where(d => d.SupplierId == supplierId && !d.IsDeleted);

        if (!string.IsNullOrWhiteSpace(docCategory) && !string.Equals(docCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            var cat = docCategory.Trim();
            query = query.Where(d => d.Category == cat);
        }

        var rows = await query
            .OrderByDescending(d => d.UploadedAtUtc)
            .Take(150)
            .Select(d => new SupplierCategorizedDocumentDto(
                d.Id,
                d.SupplierId,
                d.SupplierTransactionId,
                d.Category,
                d.FileName,
                d.RelativePath,
                d.MimeType,
                d.SizeBytes,
                d.Sha256,
                d.DocumentNumber,
                d.DocumentDateUtc,
                d.RelatedEntityType,
                d.RelatedEntityId,
                d.UploadedAtUtc,
                d.UploadedBy))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<SupplierCategorizedDocumentDto>>(rows);
    }

    public async Task<Result<SupplierInteractionDto>> AddSupplierInteractionAsync(
        CreateSupplierInteractionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SupplierId <= 0 || string.IsNullOrWhiteSpace(request.Subject))
            return Result.Failure<SupplierInteractionDto>("Tedarikçi ve görüşme konusu zorunludur.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            var entity = new SupplierInteraction
            {
                SupplierId = request.SupplierId,
                ContactId = request.ContactId,
                Channel = string.IsNullOrWhiteSpace(request.Channel) ? "Phone" : request.Channel.Trim(),
                Direction = string.IsNullOrWhiteSpace(request.Direction) ? "Outbound" : request.Direction.Trim(),
                Outcome = string.IsNullOrWhiteSpace(request.Outcome) ? "Info" : request.Outcome.Trim(),
                Subject = request.Subject.Trim(),
                Summary = request.Summary?.Trim() ?? string.Empty,
                PromisedDateUtc = request.PromisedDateUtc.HasValue ? EnsureUtc(request.PromisedDateUtc.Value) : null,
                RelatedEntityType = request.RelatedEntityType,
                RelatedEntityId = request.RelatedEntityId,
                CreatedBy = actor,
                CreatedAtUtc = nowUtc
            };

            ctx.SupplierInteractions.Add(entity);

            // Söz verilen tarih girildiyse aynı transaction içinde otomatik takip hatırlatıcısı aç.
            if (entity.PromisedDateUtc.HasValue && request.AutoCreateReminder)
            {
                var reminderType = entity.Outcome == "DeliveryConfirm" ? "DeliveryCheck" : "CallBack";
                ctx.SupplierReminders.Add(new SupplierReminder
                {
                    SupplierId = entity.SupplierId,
                    ContactId = entity.ContactId,
                    Title = $"Takip: {entity.Subject}",
                    ReminderType = reminderType,
                    DueAtUtc = entity.PromisedDateUtc.Value,
                    Priority = entity.Outcome == "Dispute" ? "High" : "Normal",
                    Notes = entity.Summary,
                    IsCompleted = false,
                    CreatedBy = actor,
                    CreatedAtUtc = nowUtc
                });
            }

            ctx.ActivityLogs.Add(new ActivityLog
            {
                Action = "Create",
                ActionType = "Create",
                EntityName = "SupplierInteraction",
                RecordId = entity.SupplierId.ToString(),
                ReferenceId = entity.Channel,
                Description = $"Tedarikçi görüşmesi eklendi: {entity.Subject}",
                Username = actor,
                Timestamp = nowUtc,
                UserAgent = "WPF Client"
            });

            await ctx.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);

            _workstationNotifier?.NotifyChanged("Suppliers");

            return Result.Success(new SupplierInteractionDto(
                entity.Id,
                entity.SupplierId,
                entity.ContactId,
                null,
                entity.Channel,
                entity.Direction,
                entity.Outcome,
                entity.Subject,
                entity.Summary,
                entity.PromisedDateUtc,
                entity.RelatedEntityType,
                entity.RelatedEntityId,
                entity.CreatedBy,
                entity.CreatedAtUtc));
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<SupplierReminderDto>> SaveSupplierReminderAsync(
        SaveSupplierReminderRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SupplierId <= 0 || string.IsNullOrWhiteSpace(request.Title))
            return Result.Failure<SupplierReminderDto>("Tedarikçi ve hatırlatıcı başlığı zorunludur.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim();
        var dueUtc = EnsureUtc(request.DueAtUtc);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            SupplierReminder entity;
            if (request.Id > 0)
            {
                entity = await ctx.SupplierReminders.SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken)
                    ?? throw new InvalidOperationException("Hatırlatıcı bulunamadı.");
            }
            else
            {
                entity = new SupplierReminder
                {
                    SupplierId = request.SupplierId,
                    CreatedBy = actor,
                    CreatedAtUtc = nowUtc
                };
                ctx.SupplierReminders.Add(entity);
            }

            entity.ContactId = request.ContactId;
            entity.Title = request.Title.Trim();
            entity.ReminderType = string.IsNullOrWhiteSpace(request.ReminderType) ? "CallBack" : request.ReminderType.Trim();
            entity.DueAtUtc = dueUtc;
            entity.Priority = string.IsNullOrWhiteSpace(request.Priority) ? "Normal" : request.Priority.Trim();
            entity.Notes = request.Notes?.Trim();

            ctx.ActivityLogs.Add(new ActivityLog
            {
                Action = request.Id > 0 ? "Update" : "Create",
                ActionType = request.Id > 0 ? "Update" : "Create",
                EntityName = "SupplierReminder",
                RecordId = entity.SupplierId.ToString(),
                ReferenceId = entity.ReminderType,
                Description = $"Tedarikçi hatırlatıcısı kaydedildi: {entity.Title}",
                Username = actor,
                Timestamp = nowUtc,
                UserAgent = "WPF Client"
            });

            await ctx.SaveChangesAsync(cancellationToken);
            if (tx is not null) await tx.CommitAsync(cancellationToken);

            _workstationNotifier?.NotifyChanged("Suppliers");

            return Result.Success(new SupplierReminderDto(
                entity.Id,
                entity.SupplierId,
                string.Empty,
                entity.ContactId,
                null,
                entity.Title,
                entity.ReminderType,
                entity.DueAtUtc,
                entity.Priority,
                entity.Notes,
                entity.IsCompleted,
                entity.CompletedAtUtc,
                entity.CompletedBy,
                entity.CreatedBy,
                entity.CreatedAtUtc,
                !entity.IsCompleted && entity.DueAtUtc < nowUtc));
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result> CompleteSupplierReminderAsync(
        int reminderId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (reminderId <= 0)
            return Result.Failure("Geçersiz hatırlatıcı ID.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await ctx.SupplierReminders.SingleOrDefaultAsync(r => r.Id == reminderId, cancellationToken);
        if (entity is null)
            return Result.Failure("Hatırlatıcı bulunamadı.");

        entity.IsCompleted = true;
        entity.CompletedAtUtc = nowUtc;
        entity.CompletedBy = actor;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Update",
            ActionType = "Update",
            EntityName = "SupplierReminder",
            RecordId = entity.Id.ToString(),
            ReferenceId = "Completed",
            Description = $"Tedarikçi hatırlatıcısı tamamlandı: {entity.Title}",
            Username = actor,
            Timestamp = nowUtc,
            UserAgent = "WPF Client"
        });

        await ctx.SaveChangesAsync(cancellationToken);
        _workstationNotifier?.NotifyChanged("Suppliers");
        return Result.Success();
    }

    public async Task<Result> SnoozeSupplierReminderAsync(
        int reminderId,
        DateTime newDueAtUtc,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (reminderId <= 0)
            return Result.Failure("Geçersiz hatırlatıcı ID.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await ctx.SupplierReminders.SingleOrDefaultAsync(r => r.Id == reminderId, cancellationToken);
        if (entity is null)
            return Result.Failure("Hatırlatıcı bulunamadı.");

        entity.DueAtUtc = EnsureUtc(newDueAtUtc);
        entity.IsCompleted = false;

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Update",
            ActionType = "Update",
            EntityName = "SupplierReminder",
            RecordId = entity.Id.ToString(),
            ReferenceId = "Snoozed",
            Description = $"Tedarikçi hatırlatıcısı ertelendi: {entity.Title}",
            Username = actor,
            Timestamp = nowUtc,
            UserAgent = "WPF Client"
        });

        await ctx.SaveChangesAsync(cancellationToken);
        _workstationNotifier?.NotifyChanged("Suppliers");
        return Result.Success();
    }

    public async Task<Result<SupplierCategorizedDocumentDto>> UploadCategorizedSupplierDocumentAsync(
        int supplierId,
        string sourceFilePath,
        string docCategory,
        string? docNumber = null,
        DateTime? docDateUtc = null,
        string? relatedEntityType = null,
        int? relatedEntityId = null,
        string actorName = "Sistem",
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0 || string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return Result.Failure<SupplierCategorizedDocumentDto>("Geçerli tedarikçi ve mevcut dosya yolu gereklidir.");

        var bytes = await File.ReadAllBytesAsync(sourceFilePath, cancellationToken);
        if (bytes.Length == 0)
            return Result.Failure<SupplierCategorizedDocumentDto>("Dosya içeriği boş.");

        var fileName = Path.GetFileName(sourceFilePath);
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var mimeType = ext switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".csv" => "text/csv",
            _ => "application/octet-stream"
        };

        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var safeCategory = string.IsNullOrWhiteSpace(docCategory) ? "Other" : docCategory.Trim();
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var duplicate = await ctx.SupplierDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.SupplierId == supplierId && !d.IsDeleted && d.Sha256 == sha256, cancellationToken);

        if (duplicate is not null)
        {
            return Result.Success(new SupplierCategorizedDocumentDto(
                duplicate.Id, duplicate.SupplierId, duplicate.SupplierTransactionId, duplicate.Category,
                duplicate.FileName, duplicate.RelativePath, duplicate.MimeType, duplicate.SizeBytes,
                duplicate.Sha256, duplicate.DocumentNumber, duplicate.DocumentDateUtc,
                duplicate.RelatedEntityType, duplicate.RelatedEntityId, duplicate.UploadedAtUtc, duplicate.UploadedBy));
        }

        var rootDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KamatekCrm", "dms", "suppliers", supplierId.ToString());
        Directory.CreateDirectory(rootDir);

        var storedName = $"{DateTime.UtcNow:yyyyMMddHHmmss}_{sha256[..8]}_{fileName}";
        var fullPath = Path.Combine(rootDir, storedName);
        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

        var doc = new SupplierDocument
        {
            SupplierId = supplierId,
            Category = safeCategory,
            FileName = fileName,
            RelativePath = Path.Combine("suppliers", supplierId.ToString(), storedName),
            MimeType = mimeType,
            SizeBytes = bytes.LongLength,
            Sha256 = sha256,
            DocumentNumber = string.IsNullOrWhiteSpace(docNumber) ? null : docNumber.Trim(),
            DocumentDateUtc = docDateUtc.HasValue ? EnsureUtc(docDateUtc.Value) : null,
            RelatedEntityType = relatedEntityType,
            RelatedEntityId = relatedEntityId,
            UploadedAtUtc = DateTime.UtcNow,
            UploadedBy = actor,
            IsDeleted = false
        };

        ctx.SupplierDocuments.Add(doc);
        await ctx.SaveChangesAsync(cancellationToken);
        _workstationNotifier?.NotifyChanged("Suppliers");

        return Result.Success(new SupplierCategorizedDocumentDto(
            doc.Id, doc.SupplierId, doc.SupplierTransactionId, doc.Category,
            doc.FileName, doc.RelativePath, doc.MimeType, doc.SizeBytes,
            doc.Sha256, doc.DocumentNumber, doc.DocumentDateUtc,
            doc.RelatedEntityType, doc.RelatedEntityId, doc.UploadedAtUtc, doc.UploadedBy));
    }

    public async Task<Result<SupplierAgendaPulseDto>> GetSupplierPulseForAgendaAsync(
        int upcomingDays = 7,
        int topTake = 8,
        CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTime.UtcNow;
        var horizonUtc = nowUtc.AddDays(Math.Clamp(upcomingDays, 1, 60));
        var staleRmaCutoffUtc = nowUtc.AddDays(-7);
        var safeTake = Math.Clamp(topTake, 1, 30);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var overdueRemindersCount = await ctx.SupplierReminders.AsNoTracking()
            .CountAsync(r => !r.IsCompleted && r.DueAtUtc < nowUtc, cancellationToken);

        var upcomingRemindersCount = await ctx.SupplierReminders.AsNoTracking()
            .CountAsync(r => !r.IsCompleted && r.DueAtUtc >= nowUtc && r.DueAtUtc <= horizonUtc, cancellationToken);

        var staleRmaCount = await ctx.SupplierRmas.AsNoTracking()
            .CountAsync(r => (r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting) &&
                             r.SentAtUtc < staleRmaCutoffUtc, cancellationToken);

        var overdueInvoicesCount = await ctx.SupplierTransactions.AsNoTracking()
            .CountAsync(t => !t.IsReversed && t.Type == SupplierTransactionType.Debt &&
                             t.DueDateUtc.HasValue && t.DueDateUtc.Value < nowUtc, cancellationToken);

        var reminderAlerts = await ctx.SupplierReminders.AsNoTracking()
            .Include(r => r.Supplier)
            .Where(r => !r.IsCompleted && r.DueAtUtc <= horizonUtc)
            .OrderBy(r => r.DueAtUtc)
            .Take(safeTake)
            .Select(r => new SupplierPulseAlertDto(
                r.SupplierId,
                string.IsNullOrWhiteSpace(r.Supplier.CompanyName) ? r.Supplier.Name : r.Supplier.CompanyName,
                r.ReminderType,
                r.Title,
                r.DueAtUtc,
                r.DueAtUtc < nowUtc,
                "Reminders"))
            .ToListAsync(cancellationToken);

        var rmaAlerts = await ctx.SupplierRmas.AsNoTracking()
            .Include(r => r.Supplier)
            .Where(r => (r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting) &&
                        r.SentAtUtc < staleRmaCutoffUtc)
            .OrderBy(r => r.SentAtUtc)
            .Take(safeTake)
            .Select(r => new SupplierPulseAlertDto(
                r.SupplierId,
                string.IsNullOrWhiteSpace(r.Supplier.CompanyName) ? r.Supplier.Name : r.Supplier.CompanyName,
                "StaleRma",
                $"Bekleyen RMA: {r.RmaNumber}",
                r.SentAtUtc,
                true,
                "Rma"))
            .ToListAsync(cancellationToken);

        var topAlerts = reminderAlerts
            .Concat(rmaAlerts)
            .OrderByDescending(a => a.IsOverdue)
            .ThenBy(a => a.DueAtUtc)
            .Take(safeTake)
            .ToList();

        return Result.Success(new SupplierAgendaPulseDto(
            overdueRemindersCount,
            upcomingRemindersCount,
            staleRmaCount,
            overdueInvoicesCount,
            topAlerts));
    }

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
}
