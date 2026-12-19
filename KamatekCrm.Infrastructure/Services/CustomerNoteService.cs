using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: customer-note-service-core
public sealed class CustomerNoteService : ICustomerNoteService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ICustomerDocumentService? _customerDocumentService;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;
    private readonly ILogger<CustomerNoteService>? _logger;

    public CustomerNoteService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ICustomerDocumentService? customerDocumentService = null,
        IWorkstationDataChangeNotifier? workstationNotifier = null,
        ILogger<CustomerNoteService>? logger = null)
    {
        _dbContextFactory = dbContextFactory;
        _customerDocumentService = customerDocumentService;
        _workstationNotifier = workstationNotifier;
        _logger = logger;
    }

    public async Task<Result<IReadOnlyList<CustomerNoteDto>>> GetNotesAsync(
        int customerId,
        CustomerNoteFilter? filter,
        bool canViewPrivate,
        CancellationToken cancellationToken = default)
    {
        if (customerId <= 0)
        {
            return Result.Failure<IReadOnlyList<CustomerNoteDto>>("Geçerli bir müşteri seçilmelidir.");
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var query = context.CustomerNotes
                .AsNoTracking()
                .Where(n => n.CustomerId == customerId);

            if (!canViewPrivate)
            {
                query = query.Where(n => !n.IsPrivate);
            }

            if (filter is not null)
            {
                if (filter.Category.HasValue)
                {
                    var cat = filter.Category.Value;
                    query = query.Where(n => n.Category == cat);
                }

                if (filter.PinnedOnly)
                {
                    query = query.Where(n => n.IsPinned);
                }

                if (filter.OpenFollowUpsOnly)
                {
                    query = query.Where(n => n.FollowUpAtUtc != null && !n.IsFollowUpCompleted);
                }

                if (!string.IsNullOrWhiteSpace(filter.SearchText))
                {
                    var folded = CustomerValidationHelper.FoldForSearch(filter.SearchText);
                    if (!string.IsNullOrWhiteSpace(folded))
                    {
                        var pattern = $"%{folded}%";
                        query = query.Where(n => EF.Functions.ILike(n.SearchText, pattern));
                    }
                }
            }

            var notes = await query
                .OrderByDescending(n => n.IsPinned)
                .ThenByDescending(n => n.CreatedAtUtc)
                .ToListAsync(cancellationToken);

            var dtos = await HydrateDtosAsync(context, notes, cancellationToken);
            return Result.Success<IReadOnlyList<CustomerNoteDto>>(dtos);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri notları yüklenemedi (CustomerId={CustomerId}).", customerId);
            return Result.Failure<IReadOnlyList<CustomerNoteDto>>($"Müşteri notları yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerNoteDto>> CreateNoteAsync(
        CustomerNoteCreateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.CustomerId <= 0)
        {
            return Result.Failure<CustomerNoteDto>("Geçerli bir müşteri seçilmelidir.");
        }

        var cleanContent = (request.Content ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanContent))
        {
            return Result.Failure<CustomerNoteDto>("Not içeriği boş olamaz.");
        }

        if (cleanContent.Length > 4000)
        {
            cleanContent = cleanContent[..4000];
        }

        var cleanTitle = TrimOrNull(request.Title, 160);
        var cleanTags = NormalizeTags(request.Tags);
        var actor = NormalizeActor(request.CreatedBy);
        var nowUtc = DateTime.UtcNow;
        var followUpUtc = NormalizeUtc(request.FollowUpAtUtc);
        var attachmentIds = NormalizeDocIds(request.AttachedDocumentIds);

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var customer = await context.Customers.FirstOrDefaultAsync(c => c.Id == request.CustomerId, cancellationToken);
            if (customer is null)
            {
                return Result.Failure<CustomerNoteDto>($"Müşteri bulunamadı (ID: {request.CustomerId}).");
            }

            var entity = new CustomerNote
            {
                CustomerId = request.CustomerId,
                Category = request.Category,
                Title = cleanTitle,
                Content = cleanContent,
                Tags = cleanTags,
                SearchText = CustomerNote.BuildSearchText(cleanTitle, cleanContent, cleanTags, request.Category),
                IsPinned = request.IsPinned,
                IsPrivate = request.IsPrivate,
                FollowUpAtUtc = followUpUtc,
                IsFollowUpCompleted = false,
                LinkedServiceJobId = request.LinkedServiceJobId,
                LinkedQuoteId = request.LinkedQuoteId,
                AttachedDocumentIdsJson = SerializeDocIds(attachmentIds),
                CreatedAtUtc = nowUtc,
                CreatedBy = actor,
                IsDeleted = false
            };

            context.CustomerNotes.Add(entity);
            customer.LastInteractionDate = nowUtc;
            await context.SaveChangesAsync(cancellationToken);

            _workstationNotifier?.NotifyChanged("Customer", request.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", request.CustomerId);

            var hydrated = await HydrateDtosAsync(context, new[] { entity }, cancellationToken);
            return Result.Success(hydrated[0]);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri notu oluşturulamadı (CustomerId={CustomerId}).", request.CustomerId);
            return Result.Failure<CustomerNoteDto>($"Not kaydedilemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerNoteDto>> UpdateNoteAsync(
        CustomerNoteUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request is null || request.NoteId <= 0)
        {
            return Result.Failure<CustomerNoteDto>("Geçerli bir not seçilmelidir.");
        }

        var cleanContent = (request.Content ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(cleanContent))
        {
            return Result.Failure<CustomerNoteDto>("Not içeriği boş olamaz.");
        }

        if (cleanContent.Length > 4000)
        {
            cleanContent = cleanContent[..4000];
        }

        var cleanTitle = TrimOrNull(request.Title, 160);
        var cleanTags = NormalizeTags(request.Tags);
        var actor = NormalizeActor(request.UpdatedBy);
        var nowUtc = DateTime.UtcNow;
        var followUpUtc = NormalizeUtc(request.FollowUpAtUtc);
        var attachmentIds = NormalizeDocIds(request.AttachedDocumentIds);

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == request.NoteId, cancellationToken);
            if (entity is null)
            {
                return Result.Failure<CustomerNoteDto>("Güncellenecek not bulunamadı.");
            }

            entity.Category = request.Category;
            entity.Title = cleanTitle;
            entity.Content = cleanContent;
            entity.Tags = cleanTags;
            entity.SearchText = CustomerNote.BuildSearchText(cleanTitle, cleanContent, cleanTags, request.Category);
            entity.IsPinned = request.IsPinned;
            entity.IsPrivate = request.IsPrivate;
            entity.FollowUpAtUtc = followUpUtc;
            if (!followUpUtc.HasValue)
            {
                entity.IsFollowUpCompleted = false;
                entity.FollowUpCompletedAtUtc = null;
            }
            entity.LinkedServiceJobId = request.LinkedServiceJobId;
            entity.LinkedQuoteId = request.LinkedQuoteId;
            if (request.AttachedDocumentIds is not null)
            {
                entity.AttachedDocumentIdsJson = SerializeDocIds(attachmentIds);
            }
            entity.UpdatedAtUtc = nowUtc;
            entity.UpdatedBy = actor;

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customer", entity.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", entity.CustomerId);

            var hydrated = await HydrateDtosAsync(context, new[] { entity }, cancellationToken);
            return Result.Success(hydrated[0]);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri notu güncellenemedi (NoteId={NoteId}).", request.NoteId);
            return Result.Failure<CustomerNoteDto>($"Not güncellenemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerNoteDto>> TogglePinAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (noteId <= 0)
        {
            return Result.Failure<CustomerNoteDto>("Geçerli bir not seçilmelidir.");
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == noteId, cancellationToken);
            if (entity is null)
            {
                return Result.Failure<CustomerNoteDto>("Not bulunamadı.");
            }

            entity.IsPinned = !entity.IsPinned;
            entity.UpdatedAtUtc = DateTime.UtcNow;
            entity.UpdatedBy = NormalizeActor(actor);

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customer", entity.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", entity.CustomerId);

            var hydrated = await HydrateDtosAsync(context, new[] { entity }, cancellationToken);
            return Result.Success(hydrated[0]);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Not sabitleme güncellenemedi (NoteId={NoteId}).", noteId);
            return Result.Failure<CustomerNoteDto>($"Sabitleme güncellenemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerNoteDto>> ToggleFollowUpCompletedAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (noteId <= 0)
        {
            return Result.Failure<CustomerNoteDto>("Geçerli bir not seçilmelidir.");
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == noteId, cancellationToken);
            if (entity is null)
            {
                return Result.Failure<CustomerNoteDto>("Not bulunamadı.");
            }

            var nowUtc = DateTime.UtcNow;
            entity.IsFollowUpCompleted = !entity.IsFollowUpCompleted;
            entity.FollowUpCompletedAtUtc = entity.IsFollowUpCompleted ? nowUtc : null;
            entity.UpdatedAtUtc = nowUtc;
            entity.UpdatedBy = NormalizeActor(actor);

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customer", entity.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", entity.CustomerId);

            var hydrated = await HydrateDtosAsync(context, new[] { entity }, cancellationToken);
            return Result.Success(hydrated[0]);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Not hatırlatma durumu güncellenemedi (NoteId={NoteId}).", noteId);
            return Result.Failure<CustomerNoteDto>($"Hatırlatma durumu güncellenemedi: {ex.Message}");
        }
    }

    public async Task<Result> SoftDeleteNoteAsync(
        long noteId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (noteId <= 0)
        {
            return Result.Failure("Geçerli bir not seçilmelidir.");
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == noteId, cancellationToken);
            if (entity is null)
            {
                return Result.Failure("Silinecek not bulunamadı.");
            }

            var nowUtc = DateTime.UtcNow;
            entity.IsDeleted = true;
            entity.DeletedAtUtc = nowUtc;
            entity.DeletedBy = NormalizeActor(actor);

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customer", entity.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", entity.CustomerId);
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri notu silinemedi (NoteId={NoteId}).", noteId);
            return Result.Failure($"Not silinemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentUploadResult>> UploadNoteAttachmentAsync(
        int customerId,
        long? noteId,
        byte[] content,
        string originalFileName,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (_customerDocumentService is null)
        {
            return Result.Failure<CustomerDocumentUploadResult>("Müşteri belge servisi (DMS) yapılandırılmamış.");
        }

        if (customerId <= 0 || content is null || content.Length == 0)
        {
            return Result.Failure<CustomerDocumentUploadResult>("Geçerli müşteri ve dosya içeriği gereklidir.");
        }

        var safeFileName = string.IsNullOrWhiteSpace(originalFileName) ? "not_eki.png" : originalFileName.Trim();
        var tags = noteId.HasValue ? $"#not,#not-{noteId.Value}" : "#not";
        var uploadResult = await _customerDocumentService.UploadBytesAsync(
            new CustomerDocumentUploadRequest
            {
                CustomerId = customerId,
                Category = CustomerDocumentCategory.Other,
                Title = Path.GetFileNameWithoutExtension(safeFileName),
                Tags = tags,
                SourceModule = "CustomerNote",
                SourceEntityType = "CustomerNote",
                SourceEntityId = noteId.HasValue && noteId.Value <= int.MaxValue ? (int)noteId.Value : null,
                CapturedByOverride = NormalizeActor(actor)
            },
            content,
            safeFileName,
            cancellationToken);

        if (uploadResult.IsFailure || uploadResult.Value is null)
        {
            return uploadResult;
        }

        // Not zaten kayıtlıysa AttachedDocumentIdsJson içine ekle
        if (noteId.HasValue && noteId.Value > 0)
        {
            try
            {
                await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                var note = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == noteId.Value, cancellationToken);
                if (note is not null)
                {
                    var ids = ParseDocIds(note.AttachedDocumentIdsJson).ToList();
                    var newDocId = uploadResult.Value.Document.Id;
                    if (!ids.Contains(newDocId))
                    {
                        ids.Add(newDocId);
                        note.AttachedDocumentIdsJson = SerializeDocIds(ids);
                        note.UpdatedAtUtc = DateTime.UtcNow;
                        note.UpdatedBy = NormalizeActor(actor);
                        await context.SaveChangesAsync(cancellationToken);
                        _workstationNotifier?.NotifyChanged("Customer", customerId);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Not DMS eki bağlantısı güncellenemedi (NoteId={NoteId}).", noteId.Value);
            }
        }

        return uploadResult;
    }

    // @anchor: customer-notes-open-followup-reminders
    public async Task<Result<IReadOnlyList<CustomerNoteReminderDto>>> GetUpcomingFollowUpsAsync(
        DateTime? upToUtc,
        bool includeOverdue,
        bool canViewPrivate,
        int maxResults = 50,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var cap = Math.Clamp(maxResults, 1, 200);
            var nowUtc = DateTime.UtcNow;
            DateTime? normalizedUpTo = upToUtc.HasValue
                ? (upToUtc.Value.Kind == DateTimeKind.Utc ? upToUtc.Value : upToUtc.Value.ToUniversalTime())
                : null;

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var query =
                from n in context.CustomerNotes.AsNoTracking()
                join c in context.Customers.AsNoTracking() on n.CustomerId equals c.Id
                where !n.IsDeleted
                      && !c.IsDeleted
                      && n.FollowUpAtUtc != null
                      && !n.IsFollowUpCompleted
                      && (canViewPrivate || !n.IsPrivate)
                select new
                {
                    n.Id,
                    n.CustomerId,
                    CustomerName = !string.IsNullOrWhiteSpace(c.FullName) ? c.FullName : (c.CompanyName ?? $"Müşteri #{c.Id}"),
                    CustomerPhone = c.PhoneNumber ?? string.Empty,
                    n.Category,
                    n.Title,
                    n.Content,
                    FollowUpAtUtc = n.FollowUpAtUtc!.Value,
                    n.IsPrivate,
                    n.LinkedServiceJobId
                };

            if (!includeOverdue)
            {
                query = query.Where(x => x.FollowUpAtUtc >= nowUtc);
            }

            if (normalizedUpTo.HasValue)
            {
                var limit = normalizedUpTo.Value;
                query = query.Where(x => x.FollowUpAtUtc <= limit);
            }

            var rows = await query
                .OrderBy(x => x.FollowUpAtUtc)
                .Take(cap)
                .ToListAsync(cancellationToken);

            var list = new List<CustomerNoteReminderDto>(rows.Count);
            foreach (var r in rows)
            {
                var utc = r.FollowUpAtUtc.Kind == DateTimeKind.Utc
                    ? r.FollowUpAtUtc
                    : DateTime.SpecifyKind(r.FollowUpAtUtc, DateTimeKind.Utc);
                var preview = r.Content.Length > 120 ? r.Content[..120] + "..." : r.Content;
                list.Add(new CustomerNoteReminderDto(
                    NoteId: r.Id,
                    CustomerId: r.CustomerId,
                    CustomerName: r.CustomerName,
                    CustomerPhone: r.CustomerPhone,
                    Category: r.Category,
                    CategoryDisplay: CustomerNoteCategoryHelper.GetDisplayName(r.Category),
                    Title: r.Title,
                    ContentPreview: preview,
                    FollowUpAtUtc: utc,
                    IsOverdue: utc < nowUtc,
                    IsPrivate: r.IsPrivate,
                    LinkedServiceJobId: r.LinkedServiceJobId));
            }

            return Result.Success<IReadOnlyList<CustomerNoteReminderDto>>(list);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Yaklaşan müşteri notu hatırlatmaları yüklenemedi.");
            return Result.Failure<IReadOnlyList<CustomerNoteReminderDto>>($"Hatırlatmalar yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<CustomerNoteDto>> SnoozeFollowUpAsync(
        long noteId,
        DateTime newFollowUpUtc,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (noteId <= 0)
        {
            return Result.Failure<CustomerNoteDto>("Geçerli bir not seçilmelidir.");
        }

        try
        {
            var utc = newFollowUpUtc.Kind == DateTimeKind.Utc
                ? newFollowUpUtc
                : newFollowUpUtc.ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
            var entity = await context.CustomerNotes.FirstOrDefaultAsync(n => n.Id == noteId, cancellationToken);
            if (entity is null)
            {
                return Result.Failure<CustomerNoteDto>("Not bulunamadı.");
            }

            var nowUtc = DateTime.UtcNow;
            entity.FollowUpAtUtc = utc;
            entity.IsFollowUpCompleted = false;
            entity.FollowUpCompletedAtUtc = null;
            entity.UpdatedAtUtc = nowUtc;
            entity.UpdatedBy = NormalizeActor(actor);

            await context.SaveChangesAsync(cancellationToken);
            _workstationNotifier?.NotifyChanged("Customer", entity.CustomerId);
            _workstationNotifier?.NotifyChanged("CustomerNote", entity.CustomerId);

            var hydrated = await HydrateDtosAsync(context, new[] { entity }, cancellationToken);
            return Result.Success(hydrated[0]);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Not hatırlatması ertelenemedi (NoteId={NoteId}).", noteId);
            return Result.Failure<CustomerNoteDto>($"Hatırlatma ertelenemedi: {ex.Message}");
        }
    }

    private static async Task<List<CustomerNoteDto>> HydrateDtosAsync(
        AppDbContext context,
        IReadOnlyList<CustomerNote> notes,
        CancellationToken cancellationToken)
    {
        if (notes.Count == 0)
            return new List<CustomerNoteDto>();

        var docIdsByNote = new Dictionary<long, IReadOnlyList<long>>(notes.Count);
        var allDocIds = new HashSet<long>();
        var allJobIds = new HashSet<int>();

        foreach (var note in notes)
        {
            var ids = ParseDocIds(note.AttachedDocumentIdsJson);
            docIdsByNote[note.Id] = ids;
            foreach (var id in ids) allDocIds.Add(id);
            if (note.LinkedServiceJobId.HasValue && note.LinkedServiceJobId.Value > 0)
                allJobIds.Add(note.LinkedServiceJobId.Value);
        }

        var docMap = new Dictionary<long, CustomerNoteAttachmentPreview>();
        if (allDocIds.Count > 0)
        {
            var docs = await context.CustomerDocuments.AsNoTracking()
                .Where(d => allDocIds.Contains(d.Id))
                .Select(d => new CustomerNoteAttachmentPreview(
                    d.Id,
                    d.Title,
                    d.OriginalFileName,
                    d.RelativePath,
                    d.MimeType))
                .ToListAsync(cancellationToken);
            foreach (var doc in docs) docMap[doc.DocumentId] = doc;
        }

        var jobMap = new Dictionary<int, string>();
        if (allJobIds.Count > 0)
        {
            var jobs = await context.ServiceJobs.AsNoTracking()
                .Where(j => allJobIds.Contains(j.Id))
                .Select(j => new { j.Id, j.Title, j.DeviceBrand, j.DeviceModel })
                .ToListAsync(cancellationToken);
            foreach (var j in jobs)
            {
                var summary = !string.IsNullOrWhiteSpace(j.Title)
                    ? j.Title
                    : $"{j.DeviceBrand} {j.DeviceModel}".Trim();
                jobMap[j.Id] = string.IsNullOrWhiteSpace(summary)
                    ? $"#TK-{j.Id:D4}"
                    : $"#TK-{j.Id:D4} · {summary}";
            }
        }

        var result = new List<CustomerNoteDto>(notes.Count);
        foreach (var note in notes)
        {
            var ids = docIdsByNote[note.Id];
            var previews = new List<CustomerNoteAttachmentPreview>(ids.Count);
            foreach (var id in ids)
            {
                if (docMap.TryGetValue(id, out var preview))
                    previews.Add(preview);
            }

            string? jobLabel = null;
            if (note.LinkedServiceJobId.HasValue && jobMap.TryGetValue(note.LinkedServiceJobId.Value, out var lbl))
                jobLabel = lbl;

            result.Add(new CustomerNoteDto(
                Id: note.Id,
                CustomerId: note.CustomerId,
                Category: note.Category,
                CategoryDisplay: CustomerNoteCategoryHelper.GetDisplayName(note.Category),
                Title: note.Title,
                Content: note.Content,
                Tags: note.Tags,
                IsPinned: note.IsPinned,
                IsPrivate: note.IsPrivate,
                FollowUpAtUtc: note.FollowUpAtUtc,
                IsFollowUpCompleted: note.IsFollowUpCompleted,
                FollowUpCompletedAtUtc: note.FollowUpCompletedAtUtc,
                LinkedServiceJobId: note.LinkedServiceJobId,
                LinkedServiceJobLabel: jobLabel,
                LinkedQuoteId: note.LinkedQuoteId,
                AttachedDocumentIds: ids,
                Attachments: previews,
                CreatedAtUtc: note.CreatedAtUtc,
                CreatedBy: note.CreatedBy,
                UpdatedAtUtc: note.UpdatedAtUtc,
                UpdatedBy: note.UpdatedBy));
        }

        return result;
    }

    private static IReadOnlyList<long> ParseDocIds(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<long>();

        try
        {
            var parsed = JsonSerializer.Deserialize<List<long>>(json);
            return parsed is { Count: > 0 }
                ? parsed.Where(id => id > 0).Distinct().ToList()
                : Array.Empty<long>();
        }
        catch
        {
            return Array.Empty<long>();
        }
    }

    private static IReadOnlyList<long> NormalizeDocIds(IReadOnlyList<long>? ids) =>
        ids is { Count: > 0 }
            ? ids.Where(id => id > 0).Distinct().ToList()
            : Array.Empty<long>();

    private static string? SerializeDocIds(IReadOnlyList<long> ids) =>
        ids.Count == 0 ? null : JsonSerializer.Serialize(ids);

    private static string? TrimOrNull(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length > maxLen ? trimmed[..maxLen] : trimmed;
    }

    private static string NormalizeTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags)) return string.Empty;
        var trimmed = tags.Trim();
        return trimmed.Length > 400 ? trimmed[..400] : trimmed;
    }

    private static string NormalizeActor(string? actor)
    {
        var clean = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();
        return clean.Length > 100 ? clean[..100] : clean;
    }

    private static DateTime? NormalizeUtc(DateTime? dt)
    {
        if (!dt.HasValue) return null;
        return dt.Value.Kind == DateTimeKind.Utc
            ? dt.Value
            : dt.Value.ToUniversalTime();
    }
}
