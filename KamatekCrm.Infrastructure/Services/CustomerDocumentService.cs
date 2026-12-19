using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Birleşik Müşteri Dosya Yönetim Sistemi (Unified Smart DMS) servisi.
/// SHA-256 tekilleştirme, göreli depolama yolu, yumuşak silme + çöp kutusu, RBAC, denetim izi ve çok boyutlu arama sağlar.
/// </summary>
public sealed class CustomerDocumentService : ICustomerDocumentService
{
    private const long MaxFileSizeBytes = 50L * 1024 * 1024; // 50 MB

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ICurrentUserContext _currentUser;
    private readonly IApplicationAuthorizationService _authorizationService;
    private readonly IAuditTrailService _auditTrailService;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;
    private readonly ILogger<CustomerDocumentService>? _logger;

    public CustomerDocumentService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ICurrentUserContext currentUser,
        IApplicationAuthorizationService authorizationService,
        IAuditTrailService auditTrailService,
        IWorkstationDataChangeNotifier? workstationNotifier = null,
        ILogger<CustomerDocumentService>? logger = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _currentUser = currentUser ?? throw new ArgumentNullException(nameof(currentUser));
        _authorizationService = authorizationService ?? throw new ArgumentNullException(nameof(authorizationService));
        _auditTrailService = auditTrailService ?? throw new ArgumentNullException(nameof(auditTrailService));
        _workstationNotifier = workstationNotifier;
        _logger = logger;
    }

    public async Task<Result<CustomerDocumentUploadResult>> UploadFromFileAsync(
        CustomerDocumentUploadRequest request,
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            return Result.Failure<CustomerDocumentUploadResult>("Kaynak dosya bulunamadı.");

        try
        {
            var info = new FileInfo(sourceFilePath);
            if (info.Length <= 0)
                return Result.Failure<CustomerDocumentUploadResult>("Boş dosya yüklenemez.");
            if (info.Length > MaxFileSizeBytes)
                return Result.Failure<CustomerDocumentUploadResult>("Dosya boyutu en fazla 50 MB olabilir.");

            var bytes = await File.ReadAllBytesAsync(sourceFilePath, cancellationToken).ConfigureAwait(false);
            return await UploadBytesAsync(request, bytes, info.Name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Dosya okunurken hata oluştu: {Path}", sourceFilePath);
            return Result.Failure<CustomerDocumentUploadResult>($"Dosya okunamadı: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentUploadResult>> UploadStreamAsync(
        CustomerDocumentUploadRequest request,
        Stream stream,
        string originalFileName,
        CancellationToken cancellationToken = default)
    {
        if (stream is null)
            return Result.Failure<CustomerDocumentUploadResult>("Dosya akışı boş olamaz.");

        try
        {
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            if (ms.Length <= 0)
                return Result.Failure<CustomerDocumentUploadResult>("Boş dosya yüklenemez.");
            if (ms.Length > MaxFileSizeBytes)
                return Result.Failure<CustomerDocumentUploadResult>("Dosya boyutu en fazla 50 MB olabilir.");

            return await UploadBytesAsync(request, ms.ToArray(), originalFileName, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Dosya akışı okunurken hata oluştu: {FileName}", originalFileName);
            return Result.Failure<CustomerDocumentUploadResult>($"Dosya akışı okunamadı: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentUploadResult>> UploadBytesAsync(
        CustomerDocumentUploadRequest request,
        byte[] content,
        string originalFileName,
        CancellationToken cancellationToken = default)
    {
        if (request is null)
            return Result.Failure<CustomerDocumentUploadResult>("Yükleme isteği boş olamaz.");
        if (request.CustomerId <= 0)
            return Result.Failure<CustomerDocumentUploadResult>("Geçerli bir müşteri seçilmelidir.");
        if (content is null || content.Length == 0)
            return Result.Failure<CustomerDocumentUploadResult>("Boş dosya yüklenemez.");
        if (content.Length > MaxFileSizeBytes)
            return Result.Failure<CustomerDocumentUploadResult>("Dosya boyutu en fazla 50 MB olabilir.");

        if (string.IsNullOrWhiteSpace(request.CapturedByOverride) && !_currentUser.IsAuthenticated)
            return Result.Failure<CustomerDocumentUploadResult>("Bu işlem için oturum açılmalıdır.");

        try
        {
            var safeFileName = SanitizeFileName(originalFileName);
            var ext = NormalizeExtension(Path.GetExtension(safeFileName));
            var sha256 = EvidenceStorageHelper.ComputeSha256Hex(content);
            var nowUtc = DateTime.UtcNow;
            var actor = !string.IsNullOrWhiteSpace(request.CapturedByOverride)
                ? Truncate(request.CapturedByOverride.Trim(), 100)
                : Truncate(_currentUser.Username, 100);

            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            // 1) Müşteri varlığını ve meta bilgilerini kontrol et
            var customerInfo = await context.Customers
                .AsNoTracking()
                .Where(c => c.Id == request.CustomerId)
                .Select(c => new { c.Id, c.FullName, c.CustomerCode, c.PhoneNumber })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            if (customerInfo is null)
                return Result.Failure<CustomerDocumentUploadResult>($"Müşteri bulunamadı (ID: {request.CustomerId}).");

            // 2) Aktif SHA-256 tekilleştirme kontrolü
            var existing = await context.CustomerDocuments
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    d => d.CustomerId == request.CustomerId && d.Sha256 == sha256,
                    cancellationToken)
                .ConfigureAwait(false);

            if (existing is not null)
            {
                var existingDto = MapToDto(existing, customerInfo.FullName, customerInfo.CustomerCode, customerInfo.PhoneNumber);
                return Result.Success(new CustomerDocumentUploadResult(existingDto, IsDuplicate: true));
            }

            // 3) Taşınabilir göreli depolama yoluna yaz (Storage/Customers/{CustomerId}/{yyyy}/{MM}/{sha[0..2]}/{sha}.{ext})
            var relativePath = BuildPortableRelativePath(request.CustomerId, nowUtc, sha256, ext);
            WriteBytesToPortablePath(relativePath, content);

            var title = string.IsNullOrWhiteSpace(request.Title)
                ? Truncate(Path.GetFileNameWithoutExtension(safeFileName), 200)
                : Truncate(request.Title.Trim(), 200);
            var normalizedTags = NormalizeTags(request.Tags);
            var mimeType = GetMimeType(ext);
            var sourceModule = string.IsNullOrWhiteSpace(request.SourceModule)
                ? "Manual"
                : Truncate(request.SourceModule.Trim(), 40);

            var entity = new CustomerDocument
            {
                CustomerId = request.CustomerId,
                Category = request.Category,
                Title = title,
                OriginalFileName = Truncate(safeFileName, 260),
                RelativePath = relativePath,
                Sha256 = sha256,
                MimeType = mimeType,
                ByteSize = content.LongLength,
                PageCount = request.PageCount,
                Tags = normalizedTags,
                OcrText = request.OcrText,
                SearchText = CustomerDocument.BuildSearchText(title, safeFileName, normalizedTags, request.OcrText, request.Category),
                CapturedAtUtc = nowUtc,
                CapturedBy = actor,
                SourceModule = sourceModule,
                SourceEntityType = string.IsNullOrWhiteSpace(request.SourceEntityType) ? null : Truncate(request.SourceEntityType.Trim(), 40),
                SourceEntityId = request.SourceEntityId,
                IsDeleted = false
            };

            context.CustomerDocuments.Add(entity);

            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException dbEx) when (IsUniqueConstraintViolation(dbEx))
            {
                // Eşzamanlı yükleme yarışı — mevcut aktif kaydı döndür
                context.Entry(entity).State = EntityState.Detached;
                var raced = await context.CustomerDocuments
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        d => d.CustomerId == request.CustomerId && d.Sha256 == sha256,
                        cancellationToken)
                    .ConfigureAwait(false);

                if (raced is not null)
                {
                    var racedDto = MapToDto(raced, customerInfo.FullName, customerInfo.CustomerCode, customerInfo.PhoneNumber);
                    return Result.Success(new CustomerDocumentUploadResult(racedDto, IsDuplicate: true));
                }

                throw;
            }

            await _auditTrailService.WriteAsync(
                AuditActionType.Create,
                "CustomerDocument",
                entity.Id.ToString(),
                $"Müşteri belgesi yüklendi: {entity.OriginalFileName} ({CustomerDocumentCategoryHelper.GetDisplayName(entity.Category)})",
                $"CustomerId={entity.CustomerId};Sha256={entity.Sha256};Source={entity.SourceModule}",
                cancellationToken).ConfigureAwait(false);

            _workstationNotifier?.NotifyChanged("CustomerDocument", entity.CustomerId);

            var dto = MapToDto(entity, customerInfo.FullName, customerInfo.CustomerCode, customerInfo.PhoneNumber);
            return Result.Success(new CustomerDocumentUploadResult(dto, IsDuplicate: false));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Müşteri belgesi yüklenirken hata oluştu. CustomerId={CustomerId}", request.CustomerId);
            return Result.Failure<CustomerDocumentUploadResult>($"Belge yüklenirken hata oluştu: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentDto>> UpdateMetadataAsync(
        long documentId,
        string title,
        CustomerDocumentCategory category,
        string? tags,
        string? ocrText = null,
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated)
            return Result.Failure<CustomerDocumentDto>("Bu işlem için oturum açılmalıdır.");

        if (documentId <= 0)
            return Result.Failure<CustomerDocumentDto>("Geçersiz belge kimliği.");

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var entity = await context.CustomerDocuments
                .Include(d => d.Customer)
                .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken)
                .ConfigureAwait(false);

            if (entity is null)
                return Result.Failure<CustomerDocumentDto>($"Belge bulunamadı (ID: {documentId}).");

            var cleanTitle = string.IsNullOrWhiteSpace(title)
                ? Truncate(Path.GetFileNameWithoutExtension(entity.OriginalFileName), 200)
                : Truncate(title.Trim(), 200);
            var normalizedTags = NormalizeTags(tags);

            entity.Title = cleanTitle;
            entity.Category = category;
            entity.Tags = normalizedTags;
            if (ocrText is not null)
                entity.OcrText = ocrText;

            entity.SearchText = CustomerDocument.BuildSearchText(
                entity.Title,
                entity.OriginalFileName,
                entity.Tags,
                entity.OcrText,
                entity.Category);

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            await _auditTrailService.WriteAsync(
                AuditActionType.Update,
                "CustomerDocument",
                entity.Id.ToString(),
                $"Belge üst verisi güncellendi: {entity.Title} ({CustomerDocumentCategoryHelper.GetDisplayName(entity.Category)})",
                $"CustomerId={entity.CustomerId};Tags={entity.Tags}",
                cancellationToken).ConfigureAwait(false);

            _workstationNotifier?.NotifyChanged("CustomerDocument", entity.CustomerId);

            return Result.Success(MapToDto(
                entity,
                entity.Customer?.FullName ?? string.Empty,
                entity.Customer?.CustomerCode ?? string.Empty,
                entity.Customer?.PhoneNumber ?? string.Empty));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Belge üst verisi güncellenirken hata oluştu. DocumentId={DocumentId}", documentId);
            return Result.Failure<CustomerDocumentDto>($"Belge güncellenirken hata oluştu: {ex.Message}");
        }
    }

    public async Task<Result> SoftDeleteAsync(
        long documentId,
        string? reason = null,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorizationService.Authorize(ApplicationPermission.DeleteRecords);
        if (!auth.IsSuccess)
            return auth;

        if (documentId <= 0)
            return Result.Failure("Geçersiz belge kimliği.");

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var entity = await context.CustomerDocuments
                .FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken)
                .ConfigureAwait(false);

            if (entity is null)
                return Result.Failure($"Belge bulunamadı (ID: {documentId}).");

            entity.IsDeleted = true;
            entity.DeletedAt = DateTime.UtcNow;
            entity.DeletedBy = Truncate(_currentUser.Username, 100);

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            // Fiziksel dosyayı silmek yerine Storage/.trash/ klasörüne taşı
            MoveFileToTrash(entity.Id, entity.RelativePath);

            await _auditTrailService.WriteAsync(
                AuditActionType.Delete,
                "CustomerDocument",
                entity.Id.ToString(),
                $"Müşteri belgesi arşive/çöpe alındı: {entity.OriginalFileName}",
                $"CustomerId={entity.CustomerId};Reason={reason ?? string.Empty}",
                cancellationToken).ConfigureAwait(false);

            _workstationNotifier?.NotifyChanged("CustomerDocument", entity.CustomerId);

            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Belge silinirken hata oluştu. DocumentId={DocumentId}", documentId);
            return Result.Failure($"Belge silinirken hata oluştu: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentDto?>> GetByIdAsync(
        long documentId,
        CancellationToken cancellationToken = default)
    {
        if (documentId <= 0)
            return Result.Success<CustomerDocumentDto?>(null);

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var dto = await context.CustomerDocuments
                .AsNoTracking()
                .Where(d => d.Id == documentId)
                .Select(d => new CustomerDocumentDto(
                    d.Id,
                    d.CustomerId,
                    d.Customer != null ? d.Customer.FullName : string.Empty,
                    d.Customer != null ? d.Customer.CustomerCode : string.Empty,
                    d.Customer != null ? d.Customer.PhoneNumber : string.Empty,
                    d.Category,
                    CustomerDocumentCategoryHelper.GetDisplayName(d.Category),
                    d.Title,
                    d.OriginalFileName,
                    d.RelativePath,
                    d.Sha256,
                    d.MimeType,
                    d.ByteSize,
                    d.PageCount,
                    d.Tags,
                    d.OcrText,
                    d.CapturedAtUtc,
                    d.CapturedBy,
                    d.SourceModule,
                    d.SourceEntityType,
                    d.SourceEntityId))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            return Result.Success(dto);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Belge okunurken hata oluştu. DocumentId={DocumentId}", documentId);
            return Result.Failure<CustomerDocumentDto?>($"Belge okunamadı: {ex.Message}");
        }
    }

    public async Task<Result<CustomerDocumentSearchResult>> SearchAsync(
        CustomerDocumentSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        query ??= new CustomerDocumentSearchQuery();

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);

            var baseQuery = context.CustomerDocuments
                .AsNoTracking()
                .Where(d => d.Customer != null && !d.Customer.IsDeleted);

            if (query.CustomerId.HasValue && query.CustomerId.Value > 0)
                baseQuery = baseQuery.Where(d => d.CustomerId == query.CustomerId.Value);

            if (query.FromUtc.HasValue)
            {
                var fromUtc = EnsureUtc(query.FromUtc.Value);
                baseQuery = baseQuery.Where(d => d.CapturedAtUtc >= fromUtc);
            }

            if (query.ToUtc.HasValue)
            {
                var toUtc = EnsureUtc(query.ToUtc.Value);
                baseQuery = baseQuery.Where(d => d.CapturedAtUtc <= toUtc);
            }

            if (!string.IsNullOrWhiteSpace(query.Tag))
            {
                var rawTag = query.Tag.Trim();
                var foldedTag = CustomerValidationHelper.FoldForSearch(rawTag);
                var rawTagPattern = $"%{EscapeLike(rawTag)}%";
                var foldedTagPattern = $"%{EscapeLike(foldedTag)}%";
                baseQuery = baseQuery.Where(d =>
                    EF.Functions.ILike(d.Tags, rawTagPattern) ||
                    EF.Functions.ILike(d.SearchText, foldedTagPattern));
            }

            if (!string.IsNullOrWhiteSpace(query.QueryText))
            {
                var folded = CustomerValidationHelper.FoldForSearch(query.QueryText);
                var tokens = folded
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Take(6)
                    .ToArray();

                foreach (var token in tokens)
                {
                    var pattern = $"%{EscapeLike(token)}%";
                    var digits = CustomerValidationHelper.ExtractPhoneDigits(token);
                    var hasDigits = digits.Length >= 3;
                    var digitPattern = hasDigits ? $"%{digits}%" : string.Empty;
                    var numericToken = token.TrimStart('#');
                    var hasEntityId = int.TryParse(numericToken, out var parsedEntityId) && parsedEntityId > 0;

                    if (hasDigits && hasEntityId)
                    {
                        baseQuery = baseQuery.Where(d =>
                            EF.Functions.ILike(d.SearchText, pattern) ||
                            EF.Functions.ILike(d.OriginalFileName, pattern) ||
                            EF.Functions.ILike(d.Customer!.SearchText, pattern) ||
                            EF.Functions.ILike(d.Customer!.PhoneDigits, digitPattern) ||
                            d.SourceEntityId == parsedEntityId);
                    }
                    else if (hasDigits)
                    {
                        baseQuery = baseQuery.Where(d =>
                            EF.Functions.ILike(d.SearchText, pattern) ||
                            EF.Functions.ILike(d.OriginalFileName, pattern) ||
                            EF.Functions.ILike(d.Customer!.SearchText, pattern) ||
                            EF.Functions.ILike(d.Customer!.PhoneDigits, digitPattern));
                    }
                    else if (hasEntityId)
                    {
                        baseQuery = baseQuery.Where(d =>
                            EF.Functions.ILike(d.SearchText, pattern) ||
                            EF.Functions.ILike(d.OriginalFileName, pattern) ||
                            EF.Functions.ILike(d.Customer!.SearchText, pattern) ||
                            d.SourceEntityId == parsedEntityId);
                    }
                    else
                    {
                        baseQuery = baseQuery.Where(d =>
                            EF.Functions.ILike(d.SearchText, pattern) ||
                            EF.Functions.ILike(d.OriginalFileName, pattern) ||
                            EF.Functions.ILike(d.Customer!.SearchText, pattern));
                    }
                }
            }

            // Kategori sayaçları (Category filtresi uygulanmadan önce tek sorguda)
            var rawCategoryCounts = await baseQuery
                .GroupBy(d => d.Category)
                .Select(g => new { Category = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var categoryCounts = new Dictionary<CustomerDocumentCategory, int>();
            foreach (var cat in CustomerDocumentCategoryHelper.AllCategories)
                categoryCounts[cat] = 0;
            foreach (var entry in rawCategoryCounts)
                categoryCounts[entry.Category] = entry.Count;

            var filteredQuery = query.Category.HasValue
                ? baseQuery.Where(d => d.Category == query.Category.Value)
                : baseQuery;

            var totalCount = query.Category.HasValue
                ? (categoryCounts.TryGetValue(query.Category.Value, out var cCount) ? cCount : 0)
                : categoryCounts.Values.Sum();

            var safePageSize = Math.Clamp(query.PageSize <= 0 ? 50 : query.PageSize, 1, 200);
            var safePage = Math.Max(1, query.Page);

            var rows = await filteredQuery
                .OrderByDescending(d => d.CapturedAtUtc)
                .ThenByDescending(d => d.Id)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(d => new
                {
                    d.Id,
                    d.CustomerId,
                    CustomerName = d.Customer != null ? d.Customer.FullName : string.Empty,
                    CustomerCode = d.Customer != null ? d.Customer.CustomerCode : string.Empty,
                    CustomerPhone = d.Customer != null ? d.Customer.PhoneNumber : string.Empty,
                    d.Category,
                    d.Title,
                    d.OriginalFileName,
                    d.RelativePath,
                    d.Sha256,
                    d.MimeType,
                    d.ByteSize,
                    d.PageCount,
                    d.Tags,
                    d.OcrText,
                    d.CapturedAtUtc,
                    d.CapturedBy,
                    d.SourceModule,
                    d.SourceEntityType,
                    d.SourceEntityId
                })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var items = rows.Select(r => new CustomerDocumentDto(
                r.Id,
                r.CustomerId,
                r.CustomerName,
                r.CustomerCode,
                r.CustomerPhone,
                r.Category,
                CustomerDocumentCategoryHelper.GetDisplayName(r.Category),
                r.Title,
                r.OriginalFileName,
                r.RelativePath,
                r.Sha256,
                r.MimeType,
                r.ByteSize,
                r.PageCount,
                r.Tags,
                r.OcrText,
                r.CapturedAtUtc,
                r.CapturedBy,
                r.SourceModule,
                r.SourceEntityType,
                r.SourceEntityId)).ToList();

            return Result.Success(new CustomerDocumentSearchResult(
                items,
                totalCount,
                safePage,
                safePageSize,
                categoryCounts));
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Belge araması sırasında hata oluştu.");
            return Result.Failure<CustomerDocumentSearchResult>($"Belge araması başarısız: {ex.Message}");
        }
    }

    public async Task<Result<LegacyDocumentSyncSummary>> SyncLegacyAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
            var summary = await SyncLegacyCoreAsync(context, _logger, cancellationToken).ConfigureAwait(false);
            return Result.Success(summary);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Eski belgeler aktarılırken hata oluştu.");
            return Result.Failure<LegacyDocumentSyncSummary>($"Eski belgeler aktarılamadı: {ex.Message}");
        }
    }

    /// <summary>
    /// DatabaseInitializationService tarafından da çağrılabilen idempotent C# legacy aktarım çekirdeği.
    /// pgcrypto eklentisine bağımlı değildir; tüm SHA-256 hesapları C# SHA256.HashData ile yapılır.
    /// </summary>
    internal static async Task<LegacyDocumentSyncSummary> SyncLegacyCoreAsync(
        AppDbContext context,
        ILogger? logger,
        CancellationToken cancellationToken)
    {
        int importedAttachments = 0;
        int importedEvidence = 0;
        int skipped = 0;

        var validCustomerIds = (await context.Customers
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(c => c.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false)).ToHashSet();

        if (validCustomerIds.Count == 0)
            return new LegacyDocumentSyncSummary(0, 0, 0);

        // Aktif (IsDeleted = false) mevcut (CustomerId, Sha256) anahtarları — partial unique index ile birebir uyumlu
        var existingKeys = (await context.CustomerDocuments
            .AsNoTracking()
            .Select(d => new { d.CustomerId, d.Sha256 })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false))
            .Select(x => (x.CustomerId, x.Sha256.Trim().ToLowerInvariant()))
            .ToHashSet();

        // İlişkili entity -> CustomerId çözümleme haritaları
        var jobLookup = await context.ServiceJobs
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Select(j => new { j.Id, j.CustomerId, j.SerialNumber })
            .ToDictionaryAsync(j => j.Id, cancellationToken)
            .ConfigureAwait(false);

        var quoteLookup = await context.Quotes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(q => q.CustomerId.HasValue)
            .Select(q => new { q.Id, CustomerId = q.CustomerId!.Value })
            .ToDictionaryAsync(q => q.Id, q => q.CustomerId, cancellationToken)
            .ConfigureAwait(false);

        var salesOrderLookup = await context.SalesOrders
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.CustomerId.HasValue)
            .Select(s => new { s.Id, CustomerId = s.CustomerId!.Value })
            .ToDictionaryAsync(s => s.Id, s => s.CustomerId, cancellationToken)
            .ConfigureAwait(false);

        var toInsert = new List<CustomerDocument>();

        // 1) Attachments (Customer / ServiceJob / Quote / Invoice)
        var legacyAttachments = await context.Attachments
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var att in legacyAttachments)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int? customerId = null;
            string? serialRef = null;
            CustomerDocumentCategory category = CustomerDocumentCategory.Other;
            string sourceEntityType = att.EntityType.ToString();

            switch (att.EntityType)
            {
                case AttachmentEntityType.Customer:
                    customerId = att.EntityId;
                    category = CustomerDocumentCategory.Other;
                    break;
                case AttachmentEntityType.ServiceJob:
                    if (jobLookup.TryGetValue(att.EntityId, out var jobInfo))
                    {
                        customerId = jobInfo.CustomerId;
                        serialRef = jobInfo.SerialNumber;
                    }
                    category = CustomerDocumentCategory.ServiceDelivery;
                    break;
                case AttachmentEntityType.Quote:
                    if (quoteLookup.TryGetValue(att.EntityId, out var qCustomerId))
                        customerId = qCustomerId;
                    category = CustomerDocumentCategory.QuoteContract;
                    break;
                case AttachmentEntityType.Invoice:
                    if (salesOrderLookup.TryGetValue(att.EntityId, out var sCustomerId))
                        customerId = sCustomerId;
                    category = CustomerDocumentCategory.InvoiceReceipt;
                    break;
                default:
                    skipped++;
                    continue;
            }

            if (!customerId.HasValue || !validCustomerIds.Contains(customerId.Value))
            {
                skipped++;
                continue;
            }

            var rawPath = !string.IsNullOrWhiteSpace(att.FilePath) ? att.FilePath : att.Path;
            var fileName = SanitizeFileName(string.IsNullOrWhiteSpace(att.FileName) ? Path.GetFileName(rawPath) : att.FileName);
            var ext = NormalizeExtension(Path.GetExtension(fileName));
            var capturedAtUtc = EnsureUtc(att.UploadDate == default ? DateTime.UtcNow : att.UploadDate);

            string sha256;
            string relativePath;
            long byteSize = att.FileSize;

            var resolvedLegacyPath = EvidenceStorageHelper.ResolveFullPath(rawPath);
            if (!string.IsNullOrWhiteSpace(resolvedLegacyPath) && File.Exists(resolvedLegacyPath))
            {
                try
                {
                    var bytes = await File.ReadAllBytesAsync(resolvedLegacyPath, cancellationToken).ConfigureAwait(false);
                    sha256 = EvidenceStorageHelper.ComputeSha256Hex(bytes);
                    byteSize = bytes.LongLength;
                    relativePath = BuildPortableRelativePath(customerId.Value, capturedAtUtc, sha256, ext);
                    WriteBytesToPortablePath(relativePath, bytes);
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "Eski Attachment dosyası okunamadı, yol tabanlı SHA-256 kullanılıyor. Id={Id}", att.Id);
                    sha256 = ComputeDeterministicFallbackSha256($"legacy:attachment:{att.Id}:{rawPath}");
                    relativePath = Truncate(NormalizeRelativePath(rawPath), 500);
                }
            }
            else
            {
                sha256 = ComputeDeterministicFallbackSha256($"legacy:attachment:{att.Id}:{rawPath}");
                relativePath = Truncate(NormalizeRelativePath(rawPath), 500);
            }

            if (!existingKeys.Add((customerId.Value, sha256)))
            {
                skipped++;
                continue;
            }

            var title = !string.IsNullOrWhiteSpace(att.Description)
                ? Truncate(att.Description.Trim(), 200)
                : Truncate(Path.GetFileNameWithoutExtension(fileName), 200);
            var tags = string.IsNullOrWhiteSpace(serialRef) ? "#eski-arsiv" : $"#eski-arsiv,#{serialRef.Trim()}";
            var mimeType = !string.IsNullOrWhiteSpace(att.ContentType)
                ? Truncate(att.ContentType.Trim(), 120)
                : GetMimeType(ext);

            toInsert.Add(new CustomerDocument
            {
                CustomerId = customerId.Value,
                Category = category,
                Title = title,
                OriginalFileName = Truncate(fileName, 260),
                RelativePath = string.IsNullOrWhiteSpace(relativePath) ? $"Storage/Legacy/Attachment/{att.Id}/{fileName}" : relativePath,
                Sha256 = sha256,
                MimeType = mimeType,
                ByteSize = Math.Max(0, byteSize),
                Tags = Truncate(tags, 500),
                SearchText = CustomerDocument.BuildSearchText(title, fileName, tags, serialRef, category),
                CapturedAtUtc = capturedAtUtc,
                CapturedBy = Truncate(string.IsNullOrWhiteSpace(att.UploadedBy) ? "Sistem" : att.UploadedBy.Trim(), 100),
                SourceModule = "LegacyAttachment",
                SourceEntityType = sourceEntityType,
                SourceEntityId = att.EntityId,
                IsDeleted = false
            });
            importedAttachments++;
        }

        // 2) Aktif ServiceJobEvidence kayıtları (ServiceJobEvidence tablosuna dokunulmaz — salt okunur)
        var activeEvidence = await context.ServiceJobEvidence
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var ev in activeEvidence)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!jobLookup.TryGetValue(ev.ServiceJobId, out var jobInfo) || !validCustomerIds.Contains(jobInfo.CustomerId))
            {
                skipped++;
                continue;
            }

            var customerId = jobInfo.CustomerId;
            var fileName = SanitizeFileName(Path.GetFileName(ev.RelativePath));
            var ext = NormalizeExtension(Path.GetExtension(fileName));
            var resolvedPath = EvidenceStorageHelper.ResolveFullPath(ev.RelativePath);

            string sha256;
            long byteSize = 0;

            if (!string.IsNullOrWhiteSpace(ev.Sha256) && ev.Sha256.Trim().Length == 64)
            {
                sha256 = ev.Sha256.Trim().ToLowerInvariant();
                if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
                    byteSize = new FileInfo(resolvedPath).Length;
            }
            else if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
            {
                var bytes = await File.ReadAllBytesAsync(resolvedPath, cancellationToken).ConfigureAwait(false);
                sha256 = EvidenceStorageHelper.ComputeSha256Hex(bytes);
                byteSize = bytes.LongLength;
            }
            else
            {
                sha256 = ComputeDeterministicFallbackSha256($"legacy:evidence:{ev.Id}:{ev.RelativePath}");
            }

            if (!existingKeys.Add((customerId, sha256)))
            {
                skipped++;
                continue;
            }

            var category = CustomerDocumentCategoryHelper.MapFromEvidenceKind(ev.Kind);
            var title = !string.IsNullOrWhiteSpace(ev.Notes)
                ? Truncate(ev.Notes.Trim(), 200)
                : Truncate($"{ServiceJobEvidenceKind.GetDisplayName(ev.Kind)} (#{ev.ServiceJobId})", 200);
            var tags = string.IsNullOrWhiteSpace(jobInfo.SerialNumber)
                ? $"#servis-kaniti,#is-{ev.ServiceJobId}"
                : $"#servis-kaniti,#is-{ev.ServiceJobId},#{jobInfo.SerialNumber.Trim()}";

            toInsert.Add(new CustomerDocument
            {
                CustomerId = customerId,
                Category = category,
                Title = title,
                OriginalFileName = Truncate(fileName, 260),
                RelativePath = Truncate(NormalizeRelativePath(ev.RelativePath), 500),
                Sha256 = sha256,
                MimeType = GetMimeType(ext),
                ByteSize = byteSize,
                Tags = Truncate(tags, 500),
                SearchText = CustomerDocument.BuildSearchText(title, fileName, tags, jobInfo.SerialNumber, category),
                CapturedAtUtc = EnsureUtc(ev.CapturedAtUtc == default ? DateTime.UtcNow : ev.CapturedAtUtc),
                CapturedBy = Truncate(string.IsNullOrWhiteSpace(ev.CapturedBy) ? "Sistem" : ev.CapturedBy.Trim(), 100),
                SourceModule = "ServiceJobEvidence",
                SourceEntityType = "ServiceJob",
                SourceEntityId = ev.ServiceJobId,
                IsDeleted = false
            });
            importedEvidence++;
        }

        if (toInsert.Count > 0)
        {
            const int batchSize = 250;
            for (int i = 0; i < toInsert.Count; i += batchSize)
            {
                var chunk = toInsert.Skip(i).Take(batchSize).ToList();
                context.CustomerDocuments.AddRange(chunk);
                try
                {
                    await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (DbUpdateException dbEx) when (IsUniqueConstraintViolation(dbEx))
                {
                    // Çakışan kayıt varsa tekil olarak idempotent ekle (ON CONFLICT DO NOTHING eşdeğeri)
                    context.ChangeTracker.Clear();
                    foreach (var doc in chunk)
                    {
                        var exists = await context.CustomerDocuments
                            .AsNoTracking()
                            .AnyAsync(d => d.CustomerId == doc.CustomerId && d.Sha256 == doc.Sha256, cancellationToken)
                            .ConfigureAwait(false);
                        if (exists)
                            continue;

                        context.CustomerDocuments.Add(doc);
                        try
                        {
                            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (DbUpdateException innerEx) when (IsUniqueConstraintViolation(innerEx))
                        {
                            context.Entry(doc).State = EntityState.Detached;
                        }
                    }
                }
                context.ChangeTracker.Clear();
            }
        }

        return new LegacyDocumentSyncSummary(importedAttachments, importedEvidence, skipped);
    }

    public string ResolveFullPath(string? relativePath) =>
        EvidenceStorageHelper.ResolveFullPath(relativePath);

    public string GetCustomerStorageDirectory(int customerId, bool ensureCreated = false)
    {
        var root = EvidenceStorageHelper.GetPortableRoot();
        var dir = Path.Combine(root, "Storage", "Customers", customerId.ToString());
        if (ensureCreated)
            Directory.CreateDirectory(dir);
        return dir;
    }

    private void MoveFileToTrash(long documentId, string? relativePath)
    {
        try
        {
            var fullPath = ResolveFullPath(relativePath);
            if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
                return;

            var root = EvidenceStorageHelper.GetPortableRoot();
            var trashDir = Path.Combine(root, "Storage", ".trash");
            Directory.CreateDirectory(trashDir);

            var stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            var targetName = $"{stamp}_{documentId}_{Path.GetFileName(fullPath)}";
            var targetPath = Path.Combine(trashDir, targetName);

            File.Move(fullPath, targetPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Silinen belge dosyası .trash klasörüne taşınamadı. DocumentId={DocumentId}, Path={Path}", documentId, relativePath);
        }
    }

    private static string BuildPortableRelativePath(int customerId, DateTime utcNow, string sha256, string extension)
    {
        var prefix = sha256.Length >= 2 ? sha256[..2] : "00";
        return $"Storage/Customers/{customerId}/{utcNow:yyyy}/{utcNow:MM}/{prefix}/{sha256}{extension}";
    }

    private static void WriteBytesToPortablePath(string relativePath, byte[] bytes)
    {
        var root = EvidenceStorageHelper.GetPortableRoot();
        var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        if (!File.Exists(fullPath))
            File.WriteAllBytes(fullPath, bytes);
    }

    private static string ComputeDeterministicFallbackSha256(string seed)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static string SanitizeFileName(string? fileName)
    {
        var name = Path.GetFileName(fileName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(name))
            return "belge.bin";

        foreach (var ch in Path.GetInvalidFileNameChars())
            name = name.Replace(ch, '_');

        return name;
    }

    private static string NormalizeExtension(string? ext)
    {
        if (string.IsNullOrWhiteSpace(ext))
            return ".bin";

        var cleaned = ext.Trim().ToLowerInvariant();
        if (!cleaned.StartsWith('.'))
            cleaned = "." + cleaned;

        return cleaned.Length > 10 ? cleaned[..10] : cleaned;
    }

    private static string NormalizeRelativePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;
        return path.Trim().Replace('\\', '/');
    }

    private static string NormalizeTags(string? tags)
    {
        if (string.IsNullOrWhiteSpace(tags))
            return string.Empty;

        var parts = tags
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.StartsWith('#') ? p : "#" + p)
            .Distinct(StringComparer.OrdinalIgnoreCase);

        return Truncate(string.Join(",", parts), 500);
    }

    private static string EscapeLike(string input) =>
        input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static DateTime EnsureUtc(DateTime value) =>
        value.Kind == DateTimeKind.Utc
            ? value
            : value.Kind == DateTimeKind.Local
                ? value.ToUniversalTime()
                : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        ex.InnerException is PostgresException pg && pg.SqlState == PostgresErrorCodes.UniqueViolation;

    private static string Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private static string GetMimeType(string extension) => extension switch
    {
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".bmp" => "image/bmp",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".doc" => "application/msword",
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xls" => "application/vnd.ms-excel",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".csv" => "text/csv",
        ".txt" => "text/plain",
        ".zip" => "application/zip",
        ".rar" => "application/vnd.rar",
        ".dwg" => "application/acad",
        _ => "application/octet-stream"
    };

    private static CustomerDocumentDto MapToDto(
        CustomerDocument entity,
        string customerName,
        string customerCode,
        string customerPhone) => new(
        entity.Id,
        entity.CustomerId,
        customerName,
        customerCode,
        customerPhone,
        entity.Category,
        CustomerDocumentCategoryHelper.GetDisplayName(entity.Category),
        entity.Title,
        entity.OriginalFileName,
        entity.RelativePath,
        entity.Sha256,
        entity.MimeType,
        entity.ByteSize,
        entity.PageCount,
        entity.Tags,
        entity.OcrText,
        entity.CapturedAtUtc,
        entity.CapturedBy,
        entity.SourceModule,
        entity.SourceEntityType,
        entity.SourceEntityId);
}
