using System.Data;
using System.Globalization;
using System.Text.Json;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Quotes;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace KamatekCrm.Infrastructure.Services;

public sealed class StandardQuoteCommandService : IStandardQuoteCommandService
{
    private const string AuditEntity = "Quote";
    public const string ReservationReferenceType = "StandardQuote";
    public const string CustodyReferenceType = "CustomerCustody";
    private static readonly HashSet<string> SupportedCurrencies = new(StringComparer.OrdinalIgnoreCase) { "TRY", "USD", "EUR" };

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly ICurrentUserContext _currentUser;
    private readonly IWorkstationDataChangeNotifier? _notifier;
    private readonly IRetailTransactionService? _retailTransactionService;
    private readonly IPurchasingCommandService? _purchasingCommandService;

    public StandardQuoteCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization,
        ICurrentUserContext currentUser,
        IWorkstationDataChangeNotifier? notifier = null,
        IRetailTransactionService? retailTransactionService = null,
        IPurchasingCommandService? purchasingCommandService = null)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
        _currentUser = currentUser;
        _notifier = notifier;
        _retailTransactionService = retailTransactionService;
        _purchasingCommandService = purchasingCommandService;
    }

    public async Task<Result<StandardQuoteSaveResult>> SaveAsync(
        SaveStandardQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteSaveResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteSaveResult>("İşlem anahtarı oluşturulamadı.");
        if (command.CustomerId <= 0)
            return Result.Failure<StandardQuoteSaveResult>("Müşteri seçilmelidir.");
        var currency = (command.Currency ?? "TRY").Trim().ToUpperInvariant();
        if (!SupportedCurrencies.Contains(currency))
            return Result.Failure<StandardQuoteSaveResult>(
                "Desteklenmeyen para birimi. Yalnızca TRY, USD veya EUR kullanılabilir.");
        var exchangeRate = currency == "TRY" ? 1m : command.ExchangeRate;
        if (exchangeRate <= 0m)
            return Result.Failure<StandardQuoteSaveResult>(
                "Dövizli tekliflerde kur bilgisi sıfırdan büyük olmalıdır.");
        if (command.Status is not (QuoteStatus.Draft or QuoteStatus.Sent))
            return Result.Failure<StandardQuoteSaveResult>("Standart teklif yalnızca taslak veya gönderildi durumunda oluşturulabilir.");
        if (command.Lines.Count == 0)
            return Result.Failure<StandardQuoteSaveResult>("Teklifte en az bir kalem bulunmalıdır.");
        if (command.Lines.GroupBy(line => line.ProductId).Any(group => group.Count() > 1))
            return Result.Failure<StandardQuoteSaveResult>("Aynı ürün teklifte birden fazla satırda bulunamaz.");

        var quoteDate = NormalizeUtc(command.QuoteDate);
        var validUntil = NormalizeUtc(command.ValidUntil);
        if (validUntil <= quoteDate)
            return Result.Failure<StandardQuoteSaveResult>("Geçerlilik tarihi teklif tarihinden sonra olmalıdır.");
        if (validUntil > quoteDate.AddDays(365))
            return Result.Failure<StandardQuoteSaveResult>("Teklif geçerlilik süresi 365 günü aşamaz.");
        if ((command.TermsAndConditions?.Length ?? 0) > 4_000)
            return Result.Failure<StandardQuoteSaveResult>("Teklif şartları 4.000 karakteri aşamaz.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
            var reference = $"STANDARD-QUOTE-SAVE:{command.IdempotencyKey:N}";
            var previous = await context.ActivityLogs.AsNoTracking()
                .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                    cancellationToken);
            if (previous is not null && int.TryParse(previous.RecordId, out var previousId))
            {
                var replay = await BuildReplayAsync(context, previousId, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            if (!await context.Customers.AnyAsync(customer => customer.Id == command.CustomerId, cancellationToken))
                return await FailAsync<StandardQuoteSaveResult>(transaction, "Seçilen müşteri artık mevcut değil.", cancellationToken);

            ServiceJob? sourceJob = null;
            if (command.SourceServiceJobId.HasValue)
            {
                sourceJob = await context.ServiceJobs.SingleOrDefaultAsync(
                    job => job.Id == command.SourceServiceJobId.Value && !job.IsDeleted,
                    cancellationToken);
                if (sourceJob is null)
                    return await FailAsync<StandardQuoteSaveResult>(transaction,
                        "Teklife kaynak olan servis işi bulunamadı.", cancellationToken);
                if (sourceJob.CustomerId != command.CustomerId)
                    return await FailAsync<StandardQuoteSaveResult>(transaction,
                        "Teklif müşterisi kaynak servis işiyle eşleşmiyor.", cancellationToken);
                if (sourceJob.Status != KamatekCrm.Shared.Enums.JobStatus.Quoting)
                    return await FailAsync<StandardQuoteSaveResult>(transaction,
                        "Kaynak servis işi teklif aşamasında değil.", cancellationToken);
                if (await context.ServiceJobHistories.AnyAsync(history =>
                        history.ServiceJobId == sourceJob.Id && history.Action == "StandardQuoteSaved",
                        cancellationToken))
                    return await FailAsync<StandardQuoteSaveResult>(transaction,
                        "Bu servis işi için standart teklif zaten kaydedilmiş.", cancellationToken);
            }

            var productIds = command.Lines.Select(line => line.ProductId).ToList();
            var products = await context.Products.AsNoTracking()
                .Where(product => productIds.Contains(product.Id))
                .ToDictionaryAsync(product => product.Id, cancellationToken);
            if (products.Count != productIds.Count)
                return await FailAsync<StandardQuoteSaveResult>(transaction,
                    "Teklif kalemlerinden en az biri artık ürün kataloğunda bulunmuyor.", cancellationToken);

            var pricingInput = command.Lines.Select(line =>
            {
                var product = products[line.ProductId];
                return (line.ProductId, line.Quantity, line.UnitPrice, product.PurchasePrice,
                    line.DiscountPercent, (decimal)product.VatRate);
            }).ToList();
            var pricingResult = StandardQuotePricingPolicy.Calculate(pricingInput);
            if (pricingResult.IsFailure || pricingResult.Value is null)
                return await FailAsync<StandardQuoteSaveResult>(transaction, pricingResult.Error, cancellationToken);
            var pricing = pricingResult.Value;

            var quote = new Quote
            {
                QuoteNumber = await NextQuoteNumberAsync(context, quoteDate.Year, cancellationToken),
                CustomerId = command.CustomerId,
                WarehouseId = command.WarehouseId,
                QuoteTitle = command.QuoteTitle?.Trim() ?? string.Empty,
                Date = quoteDate,
                ValidUntil = validUntil,
                Status = command.Status,
                Currency = currency,
                ExchangeRate = exchangeRate,
                ExchangeRateDateUtc = currency == "TRY" ? null : (command.ExchangeRateDateUtc ?? DateTime.UtcNow),
                GlobalDiscountPercent = Math.Clamp(command.GlobalDiscountPercent, 0m, 100m),
                SubTotal = pricing.SubTotal,
                TotalDiscount = pricing.TotalDiscount,
                TotalTax = pricing.TotalTax,
                GrandTotal = pricing.GrandTotal,
                TermsAndConditions = command.TermsAndConditions?.Trim() ?? string.Empty,
                UpdatedAtUtc = DateTime.UtcNow
            };
            for (var index = 0; index < command.Lines.Count; index++)
            {
                var input = command.Lines[index];
                var product = products[input.ProductId];
                var linePricing = pricing.Lines[index];
                quote.Lines.Add(new QuoteLine
                {
                    ProductId = product.Id,
                    ProductName = product.ProductName,
                    ProductCode = product.SKU,
                    Quantity = input.Quantity,
                    Unit = product.Unit,
                    PurchasePrice = product.PurchasePrice,
                    UnitPrice = input.UnitPrice,
                    DiscountPercent = input.DiscountPercent,
                    TaxPercent = product.VatRate,
                    LineTotal = linePricing.LineTotal
                });
            }
            context.Quotes.Add(quote);
            await context.SaveChangesAsync(cancellationToken);
            if (sourceJob is not null)
            {
                sourceJob.ProposalSentDate = command.Status == QuoteStatus.Sent ? DateTime.UtcNow : null;
                sourceJob.ProposalNotes = $"Standart teklif: {quote.QuoteNumber} (#{quote.Id})";
                sourceJob.ModifiedDate = DateTime.UtcNow;
                sourceJob.ModifiedBy = _currentUser.Username;
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = sourceJob.Id,
                    Date = DateTime.UtcNow,
                    JobStatusChange = sourceJob.Status,
                    TechnicianNote = $"{quote.QuoteNumber} numaralı standart teklif kaydedildi.",
                    Action = "StandardQuoteSaved",
                    Notes = $"QuoteId: {quote.Id}; Durum: {quote.Status}",
                    UserId = _currentUser.Username,
                    PerformedAt = DateTime.UtcNow
                });
            }
            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = _currentUser.Username,
                Action = command.Status == QuoteStatus.Sent ? "StandardQuoteSavedAsSent" : "StandardQuoteDraftSaved",
                ActionType = "Create",
                EntityName = AuditEntity,
                RecordId = quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ReferenceId = reference,
                Description = $"{quote.QuoteNumber} numaralı standart teklif kaydedildi.",
                AdditionalData = JsonSerializer.Serialize(new
                {
                    command.IdempotencyKey,
                    quote.Status,
                    pricing.GrandTotal,
                    LineCount = quote.Lines.Count,
                    command.SourceServiceJobId
                }),
                Timestamp = DateTime.UtcNow,
                UserAgent = "WPF Client"
            });
            await context.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            _notifier?.NotifyChanged("StandardQuotes", quote.Id);
            return Result.Success(new StandardQuoteSaveResult(
                quote.Id, quote.QuoteNumber, quote.Status, pricing, false));
        }
        catch (Exception exception)
        {
            return await FailAsync<StandardQuoteSaveResult>(transaction,
                $"Standart teklif kaydedilemedi: {exception.GetBaseException().Message}", cancellationToken);
        }
    }, IsolationLevel.Serializable, cancellationToken);
}

    public async Task<Result<StandardQuoteSaveResult>> UpdateDraftAsync(
        UpdateStandardQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteSaveResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteSaveResult>("İşlem anahtarı oluşturulamadı.");
        if (command.QuoteId <= 0)
            return Result.Failure<StandardQuoteSaveResult>("Güncellenecek teklif seçilmelidir.");
        if (command.CustomerId <= 0)
            return Result.Failure<StandardQuoteSaveResult>("Müşteri seçilmelidir.");
        var currency = (command.Currency ?? "TRY").Trim().ToUpperInvariant();
        if (!SupportedCurrencies.Contains(currency))
            return Result.Failure<StandardQuoteSaveResult>("Desteklenmeyen para birimi. Yalnızca TRY, USD veya EUR kullanılabilir.");
        var exchangeRate = currency == "TRY" ? 1m : command.ExchangeRate;
        if (exchangeRate <= 0m)
            return Result.Failure<StandardQuoteSaveResult>("Dövizli tekliflerde kur bilgisi sıfırdan büyük olmalıdır.");
        if (command.Status is not (QuoteStatus.Draft or QuoteStatus.Sent))
            return Result.Failure<StandardQuoteSaveResult>("Yalnızca taslak veya gönderildi durumundaki teklifler güncellenebilir.");
        if (command.Lines.Count == 0)
            return Result.Failure<StandardQuoteSaveResult>("Teklifte en az bir kalem bulunmalıdır.");
        if (command.Lines.GroupBy(line => line.ProductId).Any(group => group.Count() > 1))
            return Result.Failure<StandardQuoteSaveResult>("Aynı ürün teklifte birden fazla satırda bulunamaz.");

        var quoteDate = NormalizeUtc(command.QuoteDate);
        var validUntil = NormalizeUtc(command.ValidUntil);
        if (validUntil <= quoteDate)
            return Result.Failure<StandardQuoteSaveResult>("Geçerlilik tarihi teklif tarihinden sonra olmalıdır.");
        if (validUntil > quoteDate.AddDays(365))
            return Result.Failure<StandardQuoteSaveResult>("Teklif geçerlilik süresi 365 günü aşamaz.");
        if ((command.TermsAndConditions?.Length ?? 0) > 4_000)
            return Result.Failure<StandardQuoteSaveResult>("Teklif şartları 4.000 karakteri aşamaz.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = $"STANDARD-QUOTE-UPDATE:{command.IdempotencyKey:N}";
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var previousId))
                {
                    var replay = await BuildReplayAsync(context, previousId, cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return replay;
                }

                var quote = await context.Quotes
                    .Include(item => item.Lines)
                    .SingleOrDefaultAsync(item => item.Id == command.QuoteId && !item.IsDeleted, cancellationToken);
                if (quote is null)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Standart teklif bulunamadı.", cancellationToken);
                if (quote.ConvertedSalesOrderId.HasValue)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Satışa dönüştürülmüş teklif düzenlenemez.", cancellationToken);
                if (quote.FulfillmentStatus != QuoteFulfillmentStatus.None)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Aktif rezervasyonu veya teslimatı bulunan teklif düzenlenemez. Önce rezervasyonu serbest bırakın.", cancellationToken);
                if (quote.Status is not (QuoteStatus.Draft or QuoteStatus.Sent))
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Bu durumdaki teklif doğrudan düzenlenemez; revizyon oluşturabilirsiniz.", cancellationToken);

                if (!await context.Customers.AnyAsync(c => c.Id == command.CustomerId, cancellationToken))
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Seçilen müşteri artık mevcut değil.", cancellationToken);

                var productIds = command.Lines.Select(line => line.ProductId).ToList();
                var products = await context.Products.AsNoTracking()
                    .Where(product => productIds.Contains(product.Id))
                    .ToDictionaryAsync(product => product.Id, cancellationToken);
                if (products.Count != productIds.Count)
                    return await FailAsync<StandardQuoteSaveResult>(transaction,
                        "Teklif kalemlerinden en az biri artık ürün kataloğunda bulunmuyor.", cancellationToken);

                var pricingInput = command.Lines.Select(line =>
                {
                    var product = products[line.ProductId];
                    return (line.ProductId, line.Quantity, line.UnitPrice, product.PurchasePrice,
                        line.DiscountPercent, (decimal)product.VatRate);
                }).ToList();
                var pricingResult = StandardQuotePricingPolicy.Calculate(pricingInput);
                if (pricingResult.IsFailure || pricingResult.Value is null)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, pricingResult.Error, cancellationToken);
                var pricing = pricingResult.Value;

                quote.CustomerId = command.CustomerId;
                quote.WarehouseId = command.WarehouseId;
                quote.QuoteTitle = command.QuoteTitle?.Trim() ?? string.Empty;
                quote.Date = quoteDate;
                quote.ValidUntil = validUntil;
                quote.Status = command.Status;
                quote.Currency = currency;
                quote.ExchangeRate = exchangeRate;
                quote.ExchangeRateDateUtc = currency == "TRY" ? null : (command.ExchangeRateDateUtc ?? DateTime.UtcNow);
                quote.GlobalDiscountPercent = Math.Clamp(command.GlobalDiscountPercent, 0m, 100m);
                quote.SubTotal = pricing.SubTotal;
                quote.TotalDiscount = pricing.TotalDiscount;
                quote.TotalTax = pricing.TotalTax;
                quote.GrandTotal = pricing.GrandTotal;
                quote.TermsAndConditions = command.TermsAndConditions?.Trim() ?? string.Empty;
                quote.UpdatedAtUtc = DateTime.UtcNow;

                context.QuoteLines.RemoveRange(quote.Lines);
                quote.Lines.Clear();

                for (var index = 0; index < command.Lines.Count; index++)
                {
                    var input = command.Lines[index];
                    var product = products[input.ProductId];
                    var linePricing = pricing.Lines[index];
                    quote.Lines.Add(new QuoteLine
                    {
                        QuoteId = quote.Id,
                        ProductId = product.Id,
                        ProductName = product.ProductName,
                        ProductCode = product.SKU,
                        Quantity = input.Quantity,
                        Unit = product.Unit,
                        PurchasePrice = product.PurchasePrice,
                        UnitPrice = input.UnitPrice,
                        DiscountPercent = input.DiscountPercent,
                        TaxPercent = product.VatRate,
                        LineTotal = linePricing.LineTotal
                    });
                }

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "StandardQuoteUpdated",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ReferenceId = reference,
                    Description = $"{quote.QuoteNumber} numaralı standart teklif güncellendi.",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        quote.Status,
                        pricing.GrandTotal,
                        LineCount = quote.Lines.Count
                    }),
                    Timestamp = DateTime.UtcNow,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                _notifier?.NotifyChanged("StandardQuotes", quote.Id);
                return Result.Success(new StandardQuoteSaveResult(
                    quote.Id, quote.QuoteNumber, quote.Status, pricing, false));
            }
            catch (Exception exception)
            {
                return await FailAsync<StandardQuoteSaveResult>(transaction,
                    $"Standart teklif güncellenemedi: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<StandardQuoteSaveResult>> DuplicateOrReviseAsync(
        DuplicateStandardQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteSaveResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteSaveResult>("İşlem anahtarı oluşturulamadı.");
        if (command.SourceQuoteId <= 0)
            return Result.Failure<StandardQuoteSaveResult>("Kaynak teklif seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = $"STANDARD-QUOTE-COPY:{command.IdempotencyKey:N}";
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var previousId))
                {
                    var replay = await BuildReplayAsync(context, previousId, cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return replay;
                }

                var source = await context.Quotes
                    .Include(item => item.Lines)
                    .SingleOrDefaultAsync(item => item.Id == command.SourceQuoteId && !item.IsDeleted, cancellationToken);
                if (source is null)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Kaynak standart teklif bulunamadı.", cancellationToken);
                if (source.Lines.Count == 0)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, "Kaynak teklifte kopyalanacak kalem bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var validUntil = command.NewValidUntilUtc.HasValue
                    ? NormalizeUtc(command.NewValidUntilUtc.Value)
                    : nowUtc.AddDays(15);
                if (validUntil <= nowUtc)
                    validUntil = nowUtc.AddDays(15);

                int? parentId = null;
                var revisionNumber = 1;
                if (command.CreateAsRevision)
                {
                    var rootId = source.ParentQuoteId ?? source.Id;
                    parentId = rootId;
                    var maxRevision = await context.Quotes.AsNoTracking()
                        .Where(q => q.Id == rootId || q.ParentQuoteId == rootId)
                        .Select(q => q.RevisionNumber)
                        .DefaultIfEmpty(source.RevisionNumber)
                        .MaxAsync(cancellationToken);
                    revisionNumber = maxRevision + 1;
                    if (source.Status is QuoteStatus.Draft or QuoteStatus.Sent)
                    {
                        source.Status = QuoteStatus.Revised;
                        source.UpdatedAtUtc = nowUtc;
                    }
                }

                var pricingInput = source.Lines.Select(line =>
                    (line.ProductId, line.Quantity, line.UnitPrice, line.PurchasePrice,
                        line.DiscountPercent, line.TaxPercent)).ToList();
                var pricingResult = StandardQuotePricingPolicy.Calculate(pricingInput);
                if (pricingResult.IsFailure || pricingResult.Value is null)
                    return await FailAsync<StandardQuoteSaveResult>(transaction, pricingResult.Error, cancellationToken);
                var pricing = pricingResult.Value;

                var cloned = new Quote
                {
                    QuoteNumber = await NextQuoteNumberAsync(context, nowUtc.Year, cancellationToken),
                    CustomerId = source.CustomerId,
                    WarehouseId = source.WarehouseId,
                    QuoteTitle = source.QuoteTitle,
                    Date = nowUtc,
                    ValidUntil = validUntil,
                    Status = QuoteStatus.Draft,
                    FulfillmentStatus = QuoteFulfillmentStatus.None,
                    Currency = source.Currency,
                    ExchangeRate = source.ExchangeRate,
                    ExchangeRateDateUtc = source.ExchangeRateDateUtc,
                    GlobalDiscountPercent = source.GlobalDiscountPercent,
                    SubTotal = pricing.SubTotal,
                    TotalDiscount = pricing.TotalDiscount,
                    TotalTax = pricing.TotalTax,
                    GrandTotal = pricing.GrandTotal,
                    TermsAndConditions = source.TermsAndConditions,
                    RevisionNumber = revisionNumber,
                    ParentQuoteId = parentId,
                    UpdatedAtUtc = nowUtc
                };

                foreach (var line in source.Lines)
                {
                    cloned.Lines.Add(new QuoteLine
                    {
                        ProductId = line.ProductId,
                        ProductName = line.ProductName,
                        ProductCode = line.ProductCode,
                        Quantity = line.Quantity,
                        Unit = line.Unit,
                        PurchasePrice = line.PurchasePrice,
                        UnitPrice = line.UnitPrice,
                        LastCustomerSalePrice = line.LastCustomerSalePrice,
                        DiscountPercent = line.DiscountPercent,
                        TaxPercent = line.TaxPercent,
                        LineTotal = line.LineTotal
                    });
                }

                context.Quotes.Add(cloned);
                await context.SaveChangesAsync(cancellationToken);

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = command.CreateAsRevision ? "StandardQuoteRevised" : "StandardQuoteDuplicated",
                    ActionType = "Create",
                    EntityName = AuditEntity,
                    RecordId = cloned.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ReferenceId = reference,
                    Description = $"{source.QuoteNumber} teklifinden {cloned.QuoteNumber} (Rev {cloned.RevisionNumber}) oluşturuldu.",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        command.SourceQuoteId,
                        command.CreateAsRevision,
                        cloned.RevisionNumber
                    }),
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                _notifier?.NotifyChanged("StandardQuotes", cloned.Id);
                return Result.Success(new StandardQuoteSaveResult(
                    cloned.Id, cloned.QuoteNumber, cloned.Status, pricing, false));
            }
            catch (Exception exception)
            {
                return await FailAsync<StandardQuoteSaveResult>(transaction,
                    $"Teklif kopyalanamadı: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<StandardQuoteReservationResult>> ReserveStockAsync(
        ReserveStandardQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteReservationResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteReservationResult>("İşlem anahtarı oluşturulamadı.");
        if (command.QuoteId <= 0)
            return Result.Failure<StandardQuoteReservationResult>("Rezervasyon yapılacak teklif seçilmelidir.");
        if (command.WarehouseId <= 0)
            return Result.Failure<StandardQuoteReservationResult>("Rezervasyon için depo seçilmelidir.");

        var expireDays = Math.Clamp(command.ExpireDays, 1, 90);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = $"STANDARD-QUOTE-RESERVE:{command.IdempotencyKey:N}";
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var previousId))
                {
                    var replayQuote = await context.Quotes.AsNoTracking()
                        .Include(q => q.Lines)
                        .SingleOrDefaultAsync(q => q.Id == previousId, cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    if (replayQuote is null)
                        return Result.Failure<StandardQuoteReservationResult>("Önceki rezervasyon kaydı bulunamadı.");
                    return Result.Success(new StandardQuoteReservationResult(
                        replayQuote.Id,
                        replayQuote.QuoteNumber,
                        replayQuote.FulfillmentStatus,
                        replayQuote.WarehouseId ?? command.WarehouseId,
                        replayQuote.ReservationExpiresAtUtc,
                        replayQuote.Lines.Count,
                        replayQuote.Lines.Sum(l => l.Quantity),
                        true));
                }

                var warehouse = await context.Warehouses.AsNoTracking()
                    .SingleOrDefaultAsync(w => w.Id == command.WarehouseId && w.IsActive, cancellationToken);
                if (warehouse is null || warehouse.IsQuarantine)
                    return await FailAsync<StandardQuoteReservationResult>(transaction,
                        "Rezervasyon için aktif ve satılabilir bir depo seçilmelidir.", cancellationToken);

                var quote = await context.Quotes
                    .Include(q => q.Lines)
                    .SingleOrDefaultAsync(q => q.Id == command.QuoteId && !q.IsDeleted, cancellationToken);
                if (quote is null)
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Standart teklif bulunamadı.", cancellationToken);
                if (quote.ConvertedSalesOrderId.HasValue)
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Satışa dönüştürülmüş teklif için stok rezerve edilemez.", cancellationToken);
                if (quote.Status is QuoteStatus.Rejected or QuoteStatus.Expired)
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Reddedilmiş veya süresi dolmuş teklif rezerve edilemez.", cancellationToken);
                if (quote.FulfillmentStatus is not (QuoteFulfillmentStatus.None or QuoteFulfillmentStatus.Reserved))
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Bu teslimat aşamasındaki teklif için yeniden rezervasyon açılamaz.", cancellationToken);
                if (quote.Lines.Count == 0)
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Rezervasyon için teklifte en az bir kalem bulunmalıdır.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var expiresAtUtc = nowUtc.AddDays(expireDays);
                var quoteRefId = quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);

                var existingQuoteReservations = await context.StockReservations
                    .Where(r => r.ReferenceType == ReservationReferenceType && r.ReferenceId == quoteRefId && r.IsActive)
                    .ToListAsync(cancellationToken);
                foreach (var oldReservation in existingQuoteReservations)
                    oldReservation.IsActive = false;

                var groupedLines = quote.Lines
                    .GroupBy(l => l.ProductId)
                    .ToDictionary(g => g.Key, g => g.Sum(l => l.Quantity));
                var productIds = groupedLines.Keys.ToList();

                var inventories = await context.Inventories.AsNoTracking()
                    .Where(i => i.WarehouseId == command.WarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                    .ToDictionaryAsync(i => i.ProductId!.Value, i => i.Quantity, cancellationToken);

                var otherReserved = await context.StockReservations.AsNoTracking()
                    .Where(r => r.WarehouseId == command.WarehouseId
                                && productIds.Contains(r.ProductId)
                                && r.IsActive
                                && (r.ExpiresAt == null || r.ExpiresAt > nowUtc)
                                && !(r.ReferenceType == ReservationReferenceType && r.ReferenceId == quoteRefId))
                    .GroupBy(r => r.ProductId)
                    .Select(g => new { ProductId = g.Key, Quantity = g.Sum(r => r.Quantity) })
                    .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

                foreach (var requested in groupedLines)
                {
                    var physical = inventories.GetValueOrDefault(requested.Key, 0);
                    var reservedByOthers = otherReserved.GetValueOrDefault(requested.Key, 0);
                    var available = physical - reservedByOthers;
                    if (available < requested.Value)
                    {
                        var lineName = quote.Lines.First(l => l.ProductId == requested.Key).ProductName;
                        return await FailAsync<StandardQuoteReservationResult>(
                            transaction,
                            $"'{lineName}' için '{warehouse.Name}' deposunda satılabilir stok yetersiz (Fiziksel: {physical}, Başka Rezerve/Emanet: {reservedByOthers}, Satılabilir: {Math.Max(0, available)}, İstenen: {requested.Value}).",
                            cancellationToken);
                    }
                }

                foreach (var requested in groupedLines)
                {
                    context.StockReservations.Add(new StockReservation
                    {
                        ProductId = requested.Key,
                        WarehouseId = command.WarehouseId,
                        Quantity = requested.Value,
                        ReferenceType = ReservationReferenceType,
                        ReferenceId = quoteRefId,
                        ReservedAt = nowUtc,
                        ExpiresAt = expiresAtUtc,
                        IsActive = true,
                        ReservedBy = _currentUser.Username
                    });
                }

                quote.WarehouseId = command.WarehouseId;
                quote.FulfillmentStatus = QuoteFulfillmentStatus.Reserved;
                quote.ReservationExpiresAtUtc = expiresAtUtc;
                quote.UpdatedAtUtc = nowUtc;

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "StandardQuoteStockReserved",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = quoteRefId,
                    ReferenceId = reference,
                    Description = $"{quote.QuoteNumber} teklifi için '{warehouse.Name}' deposunda {groupedLines.Values.Sum()} adet stok {expireDays} gün rezerve edildi.",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        command.WarehouseId,
                        expireDays,
                        expiresAtUtc,
                        LineCount = groupedLines.Count
                    }),
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                _notifier?.NotifyChanged("StandardQuotes", quote.Id);
                _notifier?.NotifyChanged("Inventory", command.WarehouseId);
                return Result.Success(new StandardQuoteReservationResult(
                    quote.Id,
                    quote.QuoteNumber,
                    quote.FulfillmentStatus,
                    command.WarehouseId,
                    expiresAtUtc,
                    groupedLines.Count,
                    groupedLines.Values.Sum(),
                    false));
            }
            catch (Exception exception)
            {
                return await FailAsync<StandardQuoteReservationResult>(transaction,
                    $"Stok rezervasyonu yapılamadı: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<StandardQuoteReservationResult>> ReleaseReservationAsync(
        ReleaseStandardQuoteReservationCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteReservationResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteReservationResult>("İşlem anahtarı oluşturulamadı.");
        if (command.QuoteId <= 0)
            return Result.Failure<StandardQuoteReservationResult>("Rezervasyonu kaldırılacak teklif seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = $"STANDARD-QUOTE-RELEASE:{command.IdempotencyKey:N}";
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var previousId))
                {
                    var replayQuote = await context.Quotes.AsNoTracking()
                        .SingleOrDefaultAsync(q => q.Id == previousId, cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    if (replayQuote is null)
                        return Result.Failure<StandardQuoteReservationResult>("Önceki rezervasyon iptal kaydı bulunamadı.");
                    return Result.Success(new StandardQuoteReservationResult(
                        replayQuote.Id,
                        replayQuote.QuoteNumber,
                        replayQuote.FulfillmentStatus,
                        replayQuote.WarehouseId ?? 0,
                        replayQuote.ReservationExpiresAtUtc,
                        0,
                        0,
                        true));
                }

                var quote = await context.Quotes
                    .SingleOrDefaultAsync(q => q.Id == command.QuoteId && !q.IsDeleted, cancellationToken);
                if (quote is null)
                    return await FailAsync<StandardQuoteReservationResult>(transaction, "Standart teklif bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var quoteRefId = quote.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var activeReservations = await context.StockReservations
                    .Where(r => r.ReferenceType == ReservationReferenceType && r.ReferenceId == quoteRefId && r.IsActive)
                    .ToListAsync(cancellationToken);

                var releasedQty = activeReservations.Sum(r => r.Quantity);
                var releasedLines = activeReservations.Count;
                foreach (var reservation in activeReservations)
                    reservation.IsActive = false;

                if (quote.FulfillmentStatus == QuoteFulfillmentStatus.Reserved)
                {
                    quote.FulfillmentStatus = QuoteFulfillmentStatus.None;
                    quote.ReservationExpiresAtUtc = null;
                    quote.UpdatedAtUtc = nowUtc;
                }

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "StandardQuoteReservationReleased",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = quoteRefId,
                    ReferenceId = reference,
                    Description = $"{quote.QuoteNumber} teklifinin stok rezervasyonu serbest bırakıldı ({releasedQty} adet).",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        command.Reason,
                        releasedLines,
                        releasedQty
                    }),
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                _notifier?.NotifyChanged("StandardQuotes", quote.Id);
                if (quote.WarehouseId.HasValue)
                    _notifier?.NotifyChanged("Inventory", quote.WarehouseId.Value);
                return Result.Success(new StandardQuoteReservationResult(
                    quote.Id,
                    quote.QuoteNumber,
                    quote.FulfillmentStatus,
                    quote.WarehouseId ?? 0,
                    quote.ReservationExpiresAtUtc,
                    releasedLines,
                    releasedQty,
                    false));
            }
            catch (Exception exception)
            {
                return await FailAsync<StandardQuoteReservationResult>(transaction,
                    $"Rezervasyon serbest bırakılamadı: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<StandardQuoteConversionResult>> ConvertQuoteToSaleAsync(
        ConvertStandardQuoteToSaleCommand command,
        CancellationToken cancellationToken = default)
    {
        var quoteAuth = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (quoteAuth.IsFailure) return Result.Failure<StandardQuoteConversionResult>(quoteAuth.Error);
        var saleAuth = _authorization.Authorize(ApplicationPermission.ExecuteSales);
        if (saleAuth.IsFailure) return Result.Failure<StandardQuoteConversionResult>(saleAuth.Error);

        if (_retailTransactionService is null)
            return Result.Failure<StandardQuoteConversionResult>("Satış motoru (IRetailTransactionService) yapılandırılmamış.");
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<StandardQuoteConversionResult>("İşlem anahtarı oluşturulamadı.");
        if (command.QuoteId <= 0)
            return Result.Failure<StandardQuoteConversionResult>("Satışa dönüştürülecek teklif seçilmelidir.");
        if (command.WarehouseId <= 0)
            return Result.Failure<StandardQuoteConversionResult>("Satış için depo seçilmelidir.");
        if (command.Payments.Count == 0)
            return Result.Failure<StandardQuoteConversionResult>("En az bir ödeme satırı girilmelidir.");
        if (command.Payments.Any(p => p.Amount <= 0m))
            return Result.Failure<StandardQuoteConversionResult>("Tüm ödeme tutarları sıfırdan büyük olmalıdır.");

        var convertReference = $"STANDARD-QUOTE-CONVERT:{command.IdempotencyKey:N}";

        Quote? snapshot;
        await using (var readContext = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var previousLog = await readContext.ActivityLogs.AsNoTracking()
                .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == convertReference,
                    cancellationToken);
            if (previousLog is not null && int.TryParse(previousLog.RecordId, out var prevQuoteId))
            {
                var prevQuote = await readContext.Quotes.AsNoTracking()
                    .Include(q => q.ConvertedSalesOrder)
                    .Include(q => q.Lines)
                    .SingleOrDefaultAsync(q => q.Id == prevQuoteId, cancellationToken);
                if (prevQuote is not null && prevQuote.ConvertedSalesOrderId.HasValue)
                {
                    var totalOrdered = prevQuote.Lines.Sum(l => l.Quantity);
                    var totalDelivered = prevQuote.Lines.Sum(l => l.DeliveredQuantity);
                    return Result.Success(new StandardQuoteConversionResult(
                        prevQuote.Id,
                        prevQuote.QuoteNumber,
                        prevQuote.ConvertedSalesOrderId.Value,
                        prevQuote.ConvertedSalesOrder?.OrderNumber ?? string.Empty,
                        prevQuote.FulfillmentStatus,
                        FinancialCalculator.RoundMoney(prevQuote.GrandTotal * (prevQuote.ExchangeRate > 0 ? prevQuote.ExchangeRate : 1m)),
                        prevQuote.ExchangeRate > 0 ? prevQuote.ExchangeRate : 1m,
                        totalDelivered,
                        Math.Max(0, totalOrdered - totalDelivered),
                        true));
                }
            }

            snapshot = await readContext.Quotes.AsNoTracking()
                .Include(q => q.Customer)
                .Include(q => q.Lines)
                .SingleOrDefaultAsync(q => q.Id == command.QuoteId && !q.IsDeleted, cancellationToken);
        }

        if (snapshot is null)
            return Result.Failure<StandardQuoteConversionResult>("Standart teklif bulunamadı.");
        if (snapshot.ConvertedSalesOrderId.HasValue
            || snapshot.FulfillmentStatus is QuoteFulfillmentStatus.SoldPendingPickup
                or QuoteFulfillmentStatus.PartiallyDelivered
                or QuoteFulfillmentStatus.Delivered
                or QuoteFulfillmentStatus.Cancelled)
        {
            return Result.Failure<StandardQuoteConversionResult>(
                $"Bu teklif ({snapshot.QuoteNumber}) daha önce satışa dönüştürülmüş veya kapatılmış.");
        }
        if (snapshot.Lines.Count == 0)
            return Result.Failure<StandardQuoteConversionResult>("Satışa dönüştürülecek teklif kalemi bulunmuyor.");

        var isForeignCurrency = !string.Equals(snapshot.Currency, "TRY", StringComparison.OrdinalIgnoreCase);
        var appliedRate = isForeignCurrency
            ? (command.ConversionExchangeRate ?? snapshot.ExchangeRate)
            : 1m;
        if (appliedRate <= 0m)
            return Result.Failure<StandardQuoteConversionResult>(
                $"{snapshot.Currency} teklifini TRY satışa çevirmek için geçerli bir döviz kuru girilmelidir.");

        var hasOnAccount = command.Payments.Any(p => p.PaymentMethod == PaymentMethod.OnAccount);
        if (hasOnAccount && (!snapshot.CustomerId.HasValue || snapshot.CustomerId.Value <= 0))
            return Result.Failure<StandardQuoteConversionResult>("Vadeli (Açık Hesap) satış için müşteri seçili olmalıdır.");

        var initialDeliveryMap = new Dictionary<int, int>();
        if (command.HoldInStoreAsCustody && command.InitialDeliveredQuantities is { Count: > 0 })
        {
            foreach (var entry in command.InitialDeliveredQuantities)
            {
                if (entry.Quantity < 0)
                    return Result.Failure<StandardQuoteConversionResult>("İlk teslimat adedi negatif olamaz.");
                if (entry.Quantity > 0)
                    initialDeliveryMap[entry.ProductId] = initialDeliveryMap.GetValueOrDefault(entry.ProductId, 0) + entry.Quantity;
            }

            foreach (var line in snapshot.Lines)
            {
                if (initialDeliveryMap.TryGetValue(line.ProductId, out var initQty) && initQty > line.Quantity)
                    return Result.Failure<StandardQuoteConversionResult>(
                        $"'{line.ProductName}' için ilk teslim adedi ({initQty}) teklif adedini ({line.Quantity}) aşamaz.");
            }
        }

        // Convert quote lines to TRY with penny-exact reconciliation against converted GrandTotal
        var expectedTryGrandTotal = FinancialCalculator.RoundMoney(snapshot.GrandTotal * appliedRate);
        var saleLines = new List<TransactionLineInput>(snapshot.Lines.Count);
        decimal runningTryTotal = 0m;
        var orderedLines = snapshot.Lines.ToList();
        for (var i = 0; i < orderedLines.Count; i++)
        {
            var line = orderedLines[i];
            var unitPriceTry = FinancialCalculator.RoundMoney(line.UnitPrice * appliedRate);
            var grossTry = FinancialCalculator.RoundMoney(unitPriceTry * line.Quantity);
            var discountTry = FinancialCalculator.RoundMoney(grossTry * (line.DiscountPercent / 100m));
            var lineTotalTry = i == orderedLines.Count - 1
                ? FinancialCalculator.RoundMoney(expectedTryGrandTotal - runningTryTotal)
                : FinancialCalculator.RoundMoney(line.LineTotal * appliedRate);
            if (lineTotalTry < 0m) lineTotalTry = FinancialCalculator.RoundMoney(line.LineTotal * appliedRate);
            runningTryTotal = FinancialCalculator.RoundMoney(runningTryTotal + lineTotalTry);

            saleLines.Add(new TransactionLineInput(
                line.ProductId,
                line.ProductName,
                line.Quantity,
                unitPriceTry,
                discountTry,
                (int)Math.Round(line.TaxPercent, MidpointRounding.AwayFromZero),
                lineTotalTry));
        }

        var paymentsTotal = FinancialCalculator.RoundMoney(command.Payments.Sum(p => p.Amount));
        if (Math.Abs(paymentsTotal - runningTryTotal) > 0.01m)
        {
            return Result.Failure<StandardQuoteConversionResult>(
                $"Ödeme toplamı (₺{paymentsTotal:N2}) ile satış genel toplamı (₺{runningTryTotal:N2}) eşleşmiyor.");
        }

        var currencyNote = isForeignCurrency
            ? $" [{snapshot.GrandTotal:N2} {snapshot.Currency} @ {appliedRate:N4}]"
            : string.Empty;
        var custodyNote = command.HoldInStoreAsCustody ? " (Mağazada Emanet)" : string.Empty;
        var userNotes = string.IsNullOrWhiteSpace(command.Notes) ? string.Empty : $" - {command.Notes.Trim()}";
        var saleNotes = $"Teklif Satışı {snapshot.QuoteNumber}{currencyNote}{custodyNote}{userNotes}";

        var quoteRefId = snapshot.Id.ToString(CultureInfo.InvariantCulture);
        var saleIdempotencyKey = $"STD-QUOTE-SALE:{snapshot.Id}:{command.IdempotencyKey:N}";

        // KRİTİK: İç içe transaction YOK — RetailTransactionService kendi Serializable transaction'ını yönetir.
        var saleResult = await _retailTransactionService.CompleteSaleAsync(
            new CompleteSaleCommand(
                snapshot.CustomerId,
                snapshot.Customer?.FullName ?? "Perakende Müşteri",
                command.WarehouseId,
                saleLines,
                command.Payments.Select(p => new PaymentAllocationInput(p.PaymentMethod, p.Amount, p.Reference)).ToList(),
                saleNotes,
                _currentUser.Username,
                saleIdempotencyKey,
                ExcludeReservationReferenceType: ReservationReferenceType,
                ExcludeReservationReferenceId: quoteRefId,
                DeferPhysicalStockDeduction: command.HoldInStoreAsCustody,
                DueDateUtc: command.DueDateUtc),
            cancellationToken);

        if (saleResult.IsFailure || saleResult.Value is null)
            return Result.Failure<StandardQuoteConversionResult>(saleResult.Error);

        var createdSale = saleResult.Value;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var quote = await context.Quotes
                    .Include(q => q.Lines)
                    .SingleOrDefaultAsync(q => q.Id == command.QuoteId && !q.IsDeleted, cancellationToken);
                if (quote is null)
                    return await FailAsync<StandardQuoteConversionResult>(transaction, "Standart teklif bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;

                // Deactivate previous StandardQuote reservations
                var oldQuoteReservations = await context.StockReservations
                    .Where(r => r.ReferenceType == ReservationReferenceType && r.ReferenceId == quoteRefId && r.IsActive)
                    .ToListAsync(cancellationToken);
                foreach (var old in oldQuoteReservations)
                    old.IsActive = false;

                quote.ConvertedSalesOrderId = createdSale.SalesOrderId;
                quote.ConvertedAtUtc = nowUtc;
                quote.Status = QuoteStatus.Approved;
                quote.WarehouseId = command.WarehouseId;
                quote.ReservationExpiresAtUtc = null;
                quote.UpdatedAtUtc = nowUtc;
                if (isForeignCurrency)
                {
                    quote.ExchangeRate = appliedRate;
                    quote.ExchangeRateDateUtc = nowUtc;
                }

                var initialDeliveredTotal = 0;
                var custodyRemainingTotal = 0;

                if (!command.HoldInStoreAsCustody)
                {
                    // Mod A: Hemen teslim (fiziksel stok RetailTransactionService tarafından düşüldü)
                    foreach (var line in quote.Lines)
                    {
                        line.DeliveredQuantity = line.Quantity;
                        initialDeliveredTotal += line.Quantity;
                        context.QuoteDeliveries.Add(new QuoteDelivery
                        {
                            QuoteId = quote.Id,
                            QuoteLineId = line.Id,
                            ProductId = line.ProductId,
                            WarehouseId = command.WarehouseId,
                            QuantityDelivered = line.Quantity,
                            DeliveredBy = _currentUser.Username,
                            ReceiverName = string.IsNullOrWhiteSpace(command.ReceiverName) ? null : command.ReceiverName.Trim(),
                            Notes = $"Satış anında tam teslim ({createdSale.OrderNumber})",
                            DeliveredAtUtc = nowUtc
                        });
                    }
                    quote.FulfillmentStatus = QuoteFulfillmentStatus.Delivered;
                }
                else
                {
                    // Mod B: Mağazada Emanet (veya hibrit ilk kısmi teslim)
                    var productIds = quote.Lines.Select(l => l.ProductId).Distinct().ToList();
                    Dictionary<int, Inventory>? inventories = null;
                    Dictionary<int, Product>? products = null;
                    if (initialDeliveryMap.Count > 0)
                    {
                        inventories = await context.Inventories
                            .Where(i => i.WarehouseId == command.WarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                            .ToDictionaryAsync(i => i.ProductId!.Value, cancellationToken);
                        products = await context.Products
                            .Where(p => productIds.Contains(p.Id))
                            .ToDictionaryAsync(p => p.Id, cancellationToken);
                    }

                    foreach (var line in quote.Lines)
                    {
                        var deliverNow = initialDeliveryMap.GetValueOrDefault(line.ProductId, 0);
                        var remaining = line.Quantity - deliverNow;

                        if (deliverNow > 0)
                        {
                            line.DeliveredQuantity = deliverNow;
                            initialDeliveredTotal += deliverNow;
                            if (inventories is not null && inventories.TryGetValue(line.ProductId, out var inv))
                                inv.Quantity = Math.Max(0, inv.Quantity - deliverNow);
                            if (products is not null && products.TryGetValue(line.ProductId, out var prod))
                                prod.TotalStockQuantity = Math.Max(0, prod.TotalStockQuantity - deliverNow);

                            context.StockTransactions.Add(new StockTransaction
                            {
                                Date = nowUtc,
                                ProductId = line.ProductId,
                                SourceWarehouseId = command.WarehouseId,
                                Quantity = deliverNow,
                                TransactionType = StockTransactionType.Sale,
                                Description = $"Emanet İlk Teslim: {quote.QuoteNumber} ({createdSale.OrderNumber})",
                                ReferenceId = createdSale.OrderNumber,
                                SalesOrderId = createdSale.SalesOrderId,
                                UserId = _currentUser.Username
                            });

                            context.QuoteDeliveries.Add(new QuoteDelivery
                            {
                                QuoteId = quote.Id,
                                QuoteLineId = line.Id,
                                ProductId = line.ProductId,
                                WarehouseId = command.WarehouseId,
                                QuantityDelivered = deliverNow,
                                DeliveredBy = _currentUser.Username,
                                ReceiverName = string.IsNullOrWhiteSpace(command.ReceiverName) ? null : command.ReceiverName.Trim(),
                                Notes = $"Satış anında kısmi teslim ({createdSale.OrderNumber})",
                                DeliveredAtUtc = nowUtc
                            });
                        }

                        if (remaining > 0)
                        {
                            custodyRemainingTotal += remaining;
                            context.StockReservations.Add(new StockReservation
                            {
                                ProductId = line.ProductId,
                                WarehouseId = command.WarehouseId,
                                Quantity = remaining,
                                ReferenceType = CustodyReferenceType,
                                ReferenceId = quoteRefId,
                                ReservedAt = nowUtc,
                                ExpiresAt = null,
                                IsActive = true,
                                ReservedBy = _currentUser.Username
                            });
                        }
                    }

                    quote.FulfillmentStatus = custodyRemainingTotal == 0
                        ? QuoteFulfillmentStatus.Delivered
                        : initialDeliveredTotal > 0
                            ? QuoteFulfillmentStatus.PartiallyDelivered
                            : QuoteFulfillmentStatus.SoldPendingPickup;
                }

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "StandardQuoteConvertedToSale",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = quoteRefId,
                    ReferenceId = convertReference,
                    Description = $"{quote.QuoteNumber} teklifi {createdSale.OrderNumber} satışına dönüştürüldü ({quote.FulfillmentStatus}).",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        createdSale.SalesOrderId,
                        createdSale.OrderNumber,
                        command.HoldInStoreAsCustody,
                        appliedRate,
                        runningTryTotal,
                        initialDeliveredTotal,
                        custodyRemainingTotal
                    }),
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);

                _notifier?.NotifyChanged("StandardQuotes", quote.Id);
                _notifier?.NotifyChanged("Inventory", command.WarehouseId);
                _notifier?.NotifyChanged("Sales", createdSale.SalesOrderId);
                if (quote.CustomerId.HasValue)
                    _notifier?.NotifyChanged("CustomerLedger", quote.CustomerId.Value);
                _notifier?.NotifyChanged("Finance", createdSale.SalesOrderId);

                return Result.Success(new StandardQuoteConversionResult(
                    quote.Id,
                    quote.QuoteNumber,
                    createdSale.SalesOrderId,
                    createdSale.OrderNumber,
                    quote.FulfillmentStatus,
                    runningTryTotal,
                    appliedRate,
                    initialDeliveredTotal,
                    custodyRemainingTotal,
                    false));
            }
            catch (Exception exception)
            {
                return await FailAsync<StandardQuoteConversionResult>(transaction,
                    $"Teklif satışa dönüştürülemedi: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<RecordQuoteCustodyDeliveryResult>> RecordCustodyDeliveryAsync(
        RecordQuoteCustodyDeliveryCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<RecordQuoteCustodyDeliveryResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<RecordQuoteCustodyDeliveryResult>("İşlem anahtarı oluşturulamadı.");
        if (command.QuoteId <= 0)
            return Result.Failure<RecordQuoteCustodyDeliveryResult>("Teslimat yapılacak emanet teklifi seçilmelidir.");
        if (command.Lines.Count == 0 || command.Lines.All(l => l.Quantity <= 0))
            return Result.Failure<RecordQuoteCustodyDeliveryResult>("En az bir satır için pozitif teslimat adedi girilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = $"STANDARD-QUOTE-DELIVERY:{command.IdempotencyKey:N}";
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var prevQuoteId))
                {
                    var replayQuote = await context.Quotes.AsNoTracking()
                        .Include(q => q.Lines)
                        .SingleOrDefaultAsync(q => q.Id == prevQuoteId, cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    if (replayQuote is null)
                        return Result.Failure<RecordQuoteCustodyDeliveryResult>("Önceki emanet teslimat kaydı bulunamadı.");
                    var rem = replayQuote.Lines.Sum(l => Math.Max(0, l.Quantity - l.DeliveredQuantity));
                    return Result.Success(new RecordQuoteCustodyDeliveryResult(
                        replayQuote.Id,
                        replayQuote.QuoteNumber,
                        replayQuote.FulfillmentStatus,
                        0,
                        rem,
                        [],
                        true));
                }

                var quote = await context.Quotes
                    .Include(q => q.Lines)
                    .SingleOrDefaultAsync(q => q.Id == command.QuoteId && !q.IsDeleted, cancellationToken);
                if (quote is null)
                    return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction, "Standart teklif bulunamadı.", cancellationToken);
                if (quote.FulfillmentStatus is not (QuoteFulfillmentStatus.SoldPendingPickup or QuoteFulfillmentStatus.PartiallyDelivered))
                    return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction,
                        "Yalnızca mağazada emanet bekleyen veya kısmi teslim edilmiş satışlarda teslimat yapılabilir.", cancellationToken);
                if (!quote.WarehouseId.HasValue || quote.WarehouseId.Value <= 0)
                    return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction, "Emanet satışının depo bilgisi eksik.", cancellationToken);

                var warehouseId = quote.WarehouseId.Value;
                var lineMap = quote.Lines.ToDictionary(l => l.Id);
                var requestedDeliveries = command.Lines
                    .Where(l => l.Quantity > 0)
                    .GroupBy(l => l.QuoteLineId)
                    .Select(g => new { QuoteLineId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                    .ToList();

                foreach (var req in requestedDeliveries)
                {
                    if (!lineMap.TryGetValue(req.QuoteLineId, out var quoteLine))
                        return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction,
                            $"Teklif satırı bulunamadı: #{req.QuoteLineId}.", cancellationToken);
                    var remaining = quoteLine.Quantity - quoteLine.DeliveredQuantity;
                    if (req.Quantity <= 0 || req.Quantity > remaining)
                        return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction,
                            $"'{quoteLine.ProductName}' için teslim adedi ({req.Quantity}) kalan emanet adedini ({remaining}) aşamaz.", cancellationToken);
                }

                var productIds = requestedDeliveries.Select(r => lineMap[r.QuoteLineId].ProductId).Distinct().ToList();
                var inventories = await context.Inventories
                    .Where(i => i.WarehouseId == warehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                    .ToDictionaryAsync(i => i.ProductId!.Value, cancellationToken);
                var products = await context.Products
                    .Where(p => productIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, cancellationToken);

                var quoteRefId = quote.Id.ToString(CultureInfo.InvariantCulture);
                var custodyReservations = await context.StockReservations
                    .Where(r => r.ReferenceType == CustodyReferenceType
                                && r.ReferenceId == quoteRefId
                                && r.WarehouseId == warehouseId
                                && r.IsActive
                                && productIds.Contains(r.ProductId))
                    .ToListAsync(cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var createdEntities = new List<(QuoteDelivery Entity, string ProductName)>();
                var deliveredNowTotal = 0;

                foreach (var req in requestedDeliveries)
                {
                    var quoteLine = lineMap[req.QuoteLineId];
                    if (!inventories.TryGetValue(quoteLine.ProductId, out var inv) || inv.Quantity < req.Quantity)
                    {
                        return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction,
                            $"'{quoteLine.ProductName}' için depoda yeterli fiziksel stok yok (Mevcut: {inventories.GetValueOrDefault(quoteLine.ProductId)?.Quantity ?? 0}, Teslim: {req.Quantity}).",
                            cancellationToken);
                    }

                    quoteLine.DeliveredQuantity += req.Quantity;
                    deliveredNowTotal += req.Quantity;

                    inv.Quantity -= req.Quantity;
                    if (products.TryGetValue(quoteLine.ProductId, out var prod))
                        prod.TotalStockQuantity = Math.Max(0, prod.TotalStockQuantity - req.Quantity);

                    context.StockTransactions.Add(new StockTransaction
                    {
                        Date = nowUtc,
                        ProductId = quoteLine.ProductId,
                        SourceWarehouseId = warehouseId,
                        Quantity = req.Quantity,
                        TransactionType = StockTransactionType.Sale,
                        Description = $"Emanet Teslim: {quote.QuoteNumber}",
                        ReferenceId = quote.QuoteNumber,
                        SalesOrderId = quote.ConvertedSalesOrderId,
                        UserId = _currentUser.Username
                    });

                    var delivery = new QuoteDelivery
                    {
                        QuoteId = quote.Id,
                        QuoteLineId = quoteLine.Id,
                        ProductId = quoteLine.ProductId,
                        WarehouseId = warehouseId,
                        QuantityDelivered = req.Quantity,
                        DeliveredBy = _currentUser.Username,
                        ReceiverName = string.IsNullOrWhiteSpace(command.ReceiverName) ? null : command.ReceiverName.Trim(),
                        Notes = string.IsNullOrWhiteSpace(command.Notes) ? null : command.Notes.Trim(),
                        DeliveredAtUtc = nowUtc
                    };
                    context.QuoteDeliveries.Add(delivery);
                    createdEntities.Add((delivery, quoteLine.ProductName));

                    // Reduce CustomerCustody reservation
                    var toDecrement = req.Quantity;
                    foreach (var res in custodyReservations.Where(r => r.ProductId == quoteLine.ProductId && r.IsActive))
                    {
                        if (toDecrement <= 0) break;
                        var deduct = Math.Min(res.Quantity, toDecrement);
                        res.Quantity -= deduct;
                        toDecrement -= deduct;
                        if (res.Quantity <= 0)
                            res.IsActive = false;
                    }
                }

                var remainingTotal = quote.Lines.Sum(l => Math.Max(0, l.Quantity - l.DeliveredQuantity));
                quote.FulfillmentStatus = remainingTotal == 0
                    ? QuoteFulfillmentStatus.Delivered
                    : QuoteFulfillmentStatus.PartiallyDelivered;
                quote.UpdatedAtUtc = nowUtc;

                context.ActivityLogs.Add(new ActivityLog
                {
                    UserId = _currentUser.UserId,
                    Username = _currentUser.Username,
                    Action = "StandardQuoteCustodyDelivered",
                    ActionType = "Update",
                    EntityName = AuditEntity,
                    RecordId = quoteRefId,
                    ReferenceId = reference,
                    Description = $"{quote.QuoteNumber} emanet satışından {deliveredNowTotal} adet teslim edildi (Kalan: {remainingTotal}).",
                    AdditionalData = JsonSerializer.Serialize(new
                    {
                        command.IdempotencyKey,
                        deliveredNowTotal,
                        remainingTotal,
                        command.ReceiverName
                    }),
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);

                _notifier?.NotifyChanged("StandardQuotes", quote.Id);
                _notifier?.NotifyChanged("Inventory", warehouseId);

                var createdDtos = createdEntities.Select(item => new QuoteDeliveryRecordDto(
                    item.Entity.Id,
                    item.Entity.QuoteLineId,
                    item.Entity.ProductId,
                    item.ProductName,
                    item.Entity.QuantityDelivered,
                    item.Entity.DeliveredBy,
                    item.Entity.ReceiverName,
                    item.Entity.Notes,
                    item.Entity.DeliveredAtUtc)).ToList();

                return Result.Success(new RecordQuoteCustodyDeliveryResult(
                    quote.Id,
                    quote.QuoteNumber,
                    quote.FulfillmentStatus,
                    deliveredNowTotal,
                    remainingTotal,
                    createdDtos,
                    false));
            }
            catch (Exception exception)
            {
                return await FailAsync<RecordQuoteCustodyDeliveryResult>(transaction,
                    $"Emanet teslimatı kaydedilemedi: {exception.GetBaseException().Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<CreateShortageDraftPosResult>> CreateShortageDraftPosForQuoteAsync(
        int quoteId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var quoteAuth = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (quoteAuth.IsFailure) return Result.Failure<CreateShortageDraftPosResult>(quoteAuth.Error);
        if (_purchasingCommandService is null)
            return Result.Failure<CreateShortageDraftPosResult>("Satın alma servisi (IPurchasingCommandService) yapılandırılmamış.");
        if (quoteId <= 0)
            return Result.Failure<CreateShortageDraftPosResult>("Eksik stok kontrolü için geçerli bir teklif seçilmelidir.");

        var effectiveActor = string.IsNullOrWhiteSpace(actor) ? _currentUser.Username : actor.Trim();
        var nowUtc = DateTime.UtcNow;

        Quote? quote;
        Dictionary<int, int> physicalByProduct;
        Dictionary<int, int> otherReservedByProduct;
        Dictionary<int, int> openPoPendingByProduct;
        Dictionary<int, Product> productsById;
        Dictionary<int, (int SupplierId, decimal UnitCost)> preferredSupplierByProduct;

        await using (var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            quote = await context.Quotes.AsNoTracking()
                .Include(q => q.Lines)
                .SingleOrDefaultAsync(q => q.Id == quoteId && !q.IsDeleted, cancellationToken);
            if (quote is null)
                return Result.Failure<CreateShortageDraftPosResult>("Standart teklif bulunamadı.");
            if (quote.Lines.Count == 0)
                return Result.Failure<CreateShortageDraftPosResult>("Teklifte kontrol edilecek kalem bulunmuyor.");

            var productIds = quote.Lines.Select(l => l.ProductId).Distinct().ToList();
            var quoteRefId = quote.Id.ToString(CultureInfo.InvariantCulture);

            var invQuery = context.Inventories.AsNoTracking()
                .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value));
            if (quote.WarehouseId.HasValue && quote.WarehouseId.Value > 0)
                invQuery = invQuery.Where(i => i.WarehouseId == quote.WarehouseId.Value);
            else
                invQuery = invQuery.Where(i => i.Warehouse.IsActive && !i.Warehouse.IsQuarantine);

            physicalByProduct = await invQuery
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

            var resQuery = context.StockReservations.AsNoTracking()
                .Where(r => productIds.Contains(r.ProductId)
                            && r.IsActive
                            && (r.ExpiresAt == null || r.ExpiresAt > nowUtc)
                            && !(r.ReferenceType == ReservationReferenceType && r.ReferenceId == quoteRefId));
            if (quote.WarehouseId.HasValue && quote.WarehouseId.Value > 0)
                resQuery = resQuery.Where(r => r.WarehouseId == quote.WarehouseId.Value);

            otherReservedByProduct = await resQuery
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Quantity = g.Sum(r => r.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

            var openStatuses = new[]
            {
                PurchaseStatus.Pending,
                PurchaseStatus.Ordered,
                PurchaseStatus.Shipped,
                PurchaseStatus.PartiallyReceived
            };
            openPoPendingByProduct = await context.PurchaseOrderItems.AsNoTracking()
                .Where(item => item.ProductId.HasValue
                               && productIds.Contains(item.ProductId.Value)
                               && item.PurchaseOrder != null
                               && openStatuses.Contains(item.PurchaseOrder.Status))
                .GroupBy(item => item.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Pending = g.Sum(i => i.Quantity - i.ReceivedQuantity) })
                .ToDictionaryAsync(x => x.ProductId, x => Math.Max(0, x.Pending), cancellationToken);

            productsById = await context.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, cancellationToken);

            var supplierProducts = await context.SupplierProducts.AsNoTracking()
                .Where(sp => productIds.Contains(sp.ProductId) && sp.SupplierId > 0)
                .OrderByDescending(sp => sp.IsPreferred)
                .ThenByDescending(sp => sp.UpdatedAtUtc)
                .Select(sp => new { sp.ProductId, sp.SupplierId, sp.LastUnitCost })
                .ToListAsync(cancellationToken);

            preferredSupplierByProduct = new Dictionary<int, (int SupplierId, decimal UnitCost)>();
            foreach (var sp in supplierProducts)
            {
                if (!preferredSupplierByProduct.ContainsKey(sp.ProductId))
                    preferredSupplierByProduct[sp.ProductId] = (sp.SupplierId, sp.LastUnitCost);
            }
        }

        var groupedBySupplier = new Dictionary<int, List<(Product Product, int ShortageQty, decimal UnitCost)>>();
        var unassignedNames = new List<string>();
        var totalShortageItems = 0;

        foreach (var groupedLine in quote.Lines.GroupBy(l => l.ProductId))
        {
            var productId = groupedLine.Key;
            var requiredQty = groupedLine.Sum(l => l.Quantity);
            var physical = physicalByProduct.GetValueOrDefault(productId, 0);
            var reserved = otherReservedByProduct.GetValueOrDefault(productId, 0);
            var openPoPending = openPoPendingByProduct.GetValueOrDefault(productId, 0);
            var netAvailable = Math.Max(0, physical - reserved) + openPoPending;
            var shortage = requiredQty - netAvailable;
            if (shortage <= 0) continue;

            totalShortageItems++;
            if (!productsById.TryGetValue(productId, out var product))
                continue;

            int? supplierId = null;
            decimal unitCost = product.PurchasePrice;
            if (preferredSupplierByProduct.TryGetValue(productId, out var pref))
            {
                supplierId = pref.SupplierId;
                if (pref.UnitCost > 0m) unitCost = pref.UnitCost;
            }
            else if (product.SupplierId.HasValue && product.SupplierId.Value > 0)
            {
                supplierId = product.SupplierId.Value;
            }

            if (!supplierId.HasValue || supplierId.Value <= 0)
            {
                unassignedNames.Add($"{product.ProductName} ({shortage} {product.Unit})");
                continue;
            }

            if (!groupedBySupplier.TryGetValue(supplierId.Value, out var list))
            {
                list = [];
                groupedBySupplier[supplierId.Value] = list;
            }
            list.Add((product, shortage, Math.Max(0m, unitCost)));
        }

        if (totalShortageItems == 0)
        {
            return Result.Success(new CreateShortageDraftPosResult(
                [], [], [], 0,
                "Seçili depoda (ve açık satın alma siparişlerinde) tüm teklif kalemleri için yeterli stok mevcut; yeni sipariş gerekmiyor."));
        }

        var createdPoNumbers = new List<string>();
        var createdPoIds = new List<int>();
        var batchStamp = nowUtc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);

        foreach (var entry in groupedBySupplier)
        {
            var supplierId = entry.Key;
            var poLines = entry.Value.Select(item =>
            {
                var subTotal = FinancialCalculator.RoundMoney(item.UnitCost * item.ShortageQty);
                var taxRate = (decimal)item.Product.VatRate;
                var lineTotal = FinancialCalculator.RoundMoney(subTotal * (1m + (taxRate / 100m)));
                return new PurchaseLineInput(
                    item.Product.Id,
                    item.Product.ProductName,
                    item.ShortageQty,
                    item.UnitCost,
                    0m,
                    taxRate,
                    lineTotal,
                    item.Product.SKU,
                    item.Product.Barcode,
                    item.Product.Unit);
            }).ToList();

            var poNumber = $"PO-QT-{quote.Id}-S{supplierId}-{batchStamp}";
            var idempotencyKey = $"STD-QUOTE-SHORTAGE-PO:{quote.Id}:S{supplierId}:{batchStamp}";

            var poRes = await _purchasingCommandService.CreatePurchaseAsync(
                new CreatePurchaseCommand(
                    supplierId,
                    poNumber,
                    nowUtc,
                    poLines,
                    $"Malzeme Teklifi #{quote.QuoteNumber} eksik stok",
                    effectiveActor,
                    idempotencyKey,
                    ReceiveImmediately: false,
                    WarehouseId: quote.WarehouseId),
                cancellationToken);

            if (poRes.IsFailure || poRes.Value is null)
                return Result.Failure<CreateShortageDraftPosResult>($"Tedarikçi #{supplierId} için taslak PO oluşturulamadı: {poRes.Error}");

            createdPoNumbers.Add(poNumber);
            createdPoIds.Add(poRes.Value.PurchaseOrderId);
        }

        if (createdPoIds.Count > 0)
            _notifier?.NotifyChanged("Purchasing", createdPoIds[0]);

        var summary = createdPoNumbers.Count > 0
            ? $"{createdPoNumbers.Count} tedarikçi için taslak PO oluşturuldu: {string.Join(", ", createdPoNumbers)}."
              + (unassignedNames.Count > 0 ? $" Tedarikçisi tanımlı olmayan {unassignedNames.Count} ürün atlandı." : string.Empty)
            : $"Eksik {unassignedNames.Count} ürün için tanımlı tedarikçi bulunamadığından PO oluşturulamadı.";

        return Result.Success(new CreateShortageDraftPosResult(
            createdPoNumbers,
            createdPoIds,
            unassignedNames,
            totalShortageItems,
            summary));
    }

    private static async Task<Result<StandardQuoteSaveResult>> BuildReplayAsync(
        AppDbContext context,
        int quoteId,
        CancellationToken cancellationToken)
    {
        var quote = await context.Quotes.AsNoTracking()
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == quoteId, cancellationToken);
        if (quote is null)
            return Result.Failure<StandardQuoteSaveResult>("Önceki standart teklif işleminin kaydı bulunamadı.");
        var pricing = StandardQuotePricingPolicy.Calculate(quote.Lines.Select(line =>
            (line.ProductId, line.Quantity, line.UnitPrice, line.PurchasePrice,
                line.DiscountPercent, line.TaxPercent)).ToList());
        return pricing.IsFailure || pricing.Value is null
            ? Result.Failure<StandardQuoteSaveResult>(pricing.Error)
            : Result.Success(new StandardQuoteSaveResult(
                quote.Id, quote.QuoteNumber, quote.Status, pricing.Value, true));
    }

    private static async Task<string> NextQuoteNumberAsync(
        AppDbContext context,
        int year,
        CancellationToken cancellationToken)
    {
        var prefix = $"TKLF-{year}-";
        var values = await context.Quotes.AsNoTracking()
            .Where(quote => quote.QuoteNumber.StartsWith(prefix))
            .Select(quote => quote.QuoteNumber)
            .ToListAsync(cancellationToken);
        var maximum = values.Select(value => value.Split('-').LastOrDefault())
            .Select(value => int.TryParse(value, out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max();
        return $"{prefix}{maximum + 1:D4}";
    }

    private static DateTime NormalizeUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Local).ToUniversalTime()
    };

    private static async Task<Result<T>> FailAsync<T>(
        IDbContextTransaction? transaction,
        string error,
        CancellationToken cancellationToken)
    {
        if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
        return Result.Failure<T>(error);
    }

    // @anchor: wf1a-w05-quote-to-pos-payload
    public async Task<Result<ApprovedQuoteCartPayloadDto>> GetApprovedQuoteCartPayloadAsync(
        int quoteId,
        CancellationToken cancellationToken = default)
    {
        var quoteAuth = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (quoteAuth.IsFailure) return Result.Failure<ApprovedQuoteCartPayloadDto>(quoteAuth.Error);
        if (quoteId <= 0)
            return Result.Failure<ApprovedQuoteCartPayloadDto>("Geçerli bir teklif seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var quote = await context.Quotes.AsNoTracking()
            .Include(q => q.Customer)
            .Include(q => q.Lines)
            .SingleOrDefaultAsync(q => q.Id == quoteId && !q.IsDeleted, cancellationToken);

        if (quote is null)
            return Result.Failure<ApprovedQuoteCartPayloadDto>("Teklif bulunamadı.");
        if (quote.ConvertedSalesOrderId.HasValue)
            return Result.Failure<ApprovedQuoteCartPayloadDto>($"Bu teklif daha önce #{quote.ConvertedSalesOrderId.Value} satışına dönüştürülmüş.");
        if (quote.Status != QuoteStatus.Approved)
            return Result.Failure<ApprovedQuoteCartPayloadDto>("Yalnızca onaylı teklifler POS sepetine aktarılabilir.");
        if (quote.Lines.Count == 0)
            return Result.Failure<ApprovedQuoteCartPayloadDto>("Teklifte aktarılacak malzeme satırı bulunmuyor.");

        var fxRate = quote.ExchangeRate > 0m ? quote.ExchangeRate : 1m;
        var customerName = quote.Customer != null
            ? (string.IsNullOrWhiteSpace(quote.Customer.FullName) ? quote.Customer.CompanyName : quote.Customer.FullName) ?? "Perakende Müşteri"
            : "Perakende Müşteri";

        var lines = quote.Lines
            .OrderBy(l => l.Id)
            .Select(l => new ApprovedQuoteCartLineDto(
                l.ProductId,
                l.ProductName,
                l.ProductCode,
                l.Unit,
                l.Quantity,
                FinancialCalculator.RoundMoney(l.UnitPrice * fxRate),
                l.DiscountPercent,
                (int)Math.Round(l.TaxPercent)))
            .ToList();

        return Result.Success(new ApprovedQuoteCartPayloadDto(
            quote.Id,
            quote.QuoteNumber,
            quote.CustomerId,
            customerName,
            quote.WarehouseId,
            quote.Currency,
            fxRate,
            quote.GlobalDiscountPercent,
            Guid.NewGuid(),
            lines));
    }
}
