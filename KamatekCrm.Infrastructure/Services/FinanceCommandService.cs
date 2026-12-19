using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Finance;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: finance-command-service-append-only
public sealed class FinanceCommandService : IFinanceCommandService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _authorization;
    private readonly IWorkstationDataChangeNotifier? _changeNotifier;

    public FinanceCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? authorization = null,
        IWorkstationDataChangeNotifier? changeNotifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _authorization = authorization;
        _changeNotifier = changeNotifier;
    }

    public async Task<Result<int>> AddManualTransactionAsync(
        CreateManualCashTransactionRequest request,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        }

        if (request is null)
            return Result.Failure<int>("İşlem isteği boş olamaz.");

        var amount = FinancialCalculator.RoundMoney(request.Amount);
        if (amount <= 0m)
            return Result.Failure<int>("Tutar sıfırdan büyük olmalıdır.");

        var category = request.Category?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(category))
            return Result.Failure<int>("Kategori zorunludur.");

        var description = request.Description?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(description))
            return Result.Failure<int>("Açıklama zorunludur.");

        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var accountId = request.AccountId;
            if (accountId.HasValue && accountId.Value > 0)
            {
                var exists = await context.FinancialAccounts.AsNoTracking()
                    .AnyAsync(a => a.Id == accountId.Value && a.IsActive, ct);
                if (!exists)
                    return Result.Failure<int>("Seçili finansal hesap bulunamadı veya pasif.");
            }
            else
            {
                accountId = await context.FinancialAccounts.AsNoTracking()
                    .Where(a => a.IsActive)
                    .OrderByDescending(a => a.IsDefault)
                    .ThenBy(a => a.Id)
                    .Select(a => (int?)a.Id)
                    .FirstOrDefaultAsync(ct);
            }

            var nowUtc = DateTime.UtcNow;
            var lockCheck = await EnsureDayNotLockedAsync(
                context, nowUtc, accountId, request.IsAdminOverride, request.OverrideReason, actor, ct);
            if (lockCheck.IsFailure)
                return Result.Failure<int>(lockCheck.Error);

            var txType = request.IsIncome
                ? FinancialTransactionPolicy.ToIncomeType(request.PaymentMethod)
                : FinancialTransactionPolicy.ToExpenseType(request.PaymentMethod);

            var entity = new CashTransaction
            {
                Date = nowUtc,
                CreatedAt = nowUtc,
                Amount = amount,
                TransactionType = txType,
                PaymentMethod = request.PaymentMethod,
                AccountId = accountId,
                Category = category,
                Description = description,
                ReferenceNumber = request.ReferenceNumber?.Trim() ?? string.Empty,
                SourceModule = "ManualFinance",
                CreatedBy = actor
            };

            context.CashTransactions.Add(entity);
            await context.SaveChangesAsync(ct);

            AddAudit(
                context,
                "Create",
                "CashTransaction",
                entity.Id.ToString(),
                $"Manuel {(request.IsIncome ? "Gelir" : "Gider")} ({category}): {amount:N2} ₺ — {description}",
                actor);
            await context.SaveChangesAsync(ct);

            _changeNotifier?.NotifyChanged("Finance", entity.Id);
            return Result.Success(entity.Id);
        }
        catch (Exception ex)
        {
            return Result.Failure<int>($"Kasa hareketi kaydedilemedi: {ex.Message}");
        }
    }

    public async Task<Result<AccountTransferResultDto>> TransferBetweenAccountsAsync(
        AccountTransferRequest request,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<AccountTransferResultDto>(auth.Error);
        }

        if (request is null)
            return Result.Failure<AccountTransferResultDto>("Virman isteği boş olamaz.");
        if (request.SourceAccountId <= 0 || request.TargetAccountId <= 0)
            return Result.Failure<AccountTransferResultDto>("Kaynak ve hedef hesap seçilmelidir.");
        if (request.SourceAccountId == request.TargetAccountId)
            return Result.Failure<AccountTransferResultDto>("Kaynak ve hedef hesap aynı olamaz.");

        var amount = FinancialCalculator.RoundMoney(request.Amount);
        if (amount <= 0m)
            return Result.Failure<AccountTransferResultDto>("Virman tutarı sıfırdan büyük olmalıdır.");

        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();

        await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var sourceAcc = await context.FinancialAccounts.AsNoTracking()
                    .SingleOrDefaultAsync(a => a.Id == request.SourceAccountId && a.IsActive, ct);
                var targetAcc = await context.FinancialAccounts.AsNoTracking()
                    .SingleOrDefaultAsync(a => a.Id == request.TargetAccountId && a.IsActive, ct);

                if (sourceAcc is null || targetAcc is null)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<AccountTransferResultDto>("Kaynak veya hedef hesap geçersiz/pasif.");
                }

                var nowUtc = DateTime.UtcNow;
                var lockSource = await EnsureDayNotLockedAsync(
                    context, nowUtc, sourceAcc.Id, request.IsAdminOverride, request.OverrideReason, actor, ct);
                if (lockSource.IsFailure)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<AccountTransferResultDto>(lockSource.Error);
                }

                var lockTarget = await EnsureDayNotLockedAsync(
                    context, nowUtc, targetAcc.Id, request.IsAdminOverride, request.OverrideReason, actor, ct);
                if (lockTarget.IsFailure)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<AccountTransferResultDto>(lockTarget.Error);
                }

                var refNo = $"VRM-{nowUtc:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
                var note = string.IsNullOrWhiteSpace(request.Description)
                    ? $"{sourceAcc.Name} -> {targetAcc.Name} virman"
                    : request.Description.Trim();

                var outTx = new CashTransaction
                {
                    Date = nowUtc,
                    CreatedAt = nowUtc,
                    Amount = amount,
                    TransactionType = CashTransactionType.TransferExpense,
                    PaymentMethod = PaymentMethod.BankTransfer,
                    AccountId = sourceAcc.Id,
                    Category = "Virman",
                    Description = $"[VİRMAN ÇIKIŞ] {sourceAcc.Name} -> {targetAcc.Name}: {note}",
                    ReferenceNumber = refNo,
                    SourceModule = "Transfer",
                    CreatedBy = actor
                };

                var inTx = new CashTransaction
                {
                    Date = nowUtc,
                    CreatedAt = nowUtc,
                    Amount = amount,
                    TransactionType = CashTransactionType.TransferIncome,
                    PaymentMethod = PaymentMethod.BankTransfer,
                    AccountId = targetAcc.Id,
                    Category = "Virman",
                    Description = $"[VİRMAN GİRİŞ] {sourceAcc.Name} -> {targetAcc.Name}: {note}",
                    ReferenceNumber = refNo,
                    SourceModule = "Transfer",
                    CreatedBy = actor
                };

                context.CashTransactions.Add(outTx);
                context.CashTransactions.Add(inTx);
                await context.SaveChangesAsync(ct);

                AddAudit(
                    context,
                    "Transfer",
                    "CashTransaction",
                    refNo,
                    $"Hesaplar arası virman ({sourceAcc.Name} -> {targetAcc.Name}): {amount:N2} ₺",
                    actor);
                await context.SaveChangesAsync(ct);

                if (transaction is not null) await transaction.CommitAsync(ct);

                _changeNotifier?.NotifyChanged("Finance", outTx.Id);
                return Result.Success(new AccountTransferResultDto(refNo, outTx.Id, inTx.Id));
            }
            catch (Exception ex)
            {
                if (transaction is not null) await transaction.RollbackAsync(ct);
                return Result.Failure<AccountTransferResultDto>($"Virman işlemi başarısız: {ex.Message}");
            }
        }, IsolationLevel.Serializable, ct);
    }

    public async Task<Result<int>> ReverseCashTransactionAsync(
        int transactionId,
        string reason,
        string actor,
        bool isAdminOverride = false,
        string? overrideReason = null,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        }

        if (transactionId <= 0)
            return Result.Failure<int>("Geçersiz hareket numarası.");

        var cleanReason = reason?.Trim() ?? string.Empty;
        if (cleanReason.Length < 3)
            return Result.Failure<int>("Storno gerekçesi en az 3 karakter olmalıdır.");

        var cleanActor = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();

        await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var original = await context.CashTransactions
                    .SingleOrDefaultAsync(t => t.Id == transactionId, ct);

                if (original is null)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>("Kasa hareketi bulunamadı.");
                }

                if (original.IsReversed)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>("Bu kasa hareketi zaten storno (ters kayıt) edilmiş.");
                }

                if (original.ReversalOfId.HasValue)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>("Storno kaydının kendisi tekrar storno edilemez.");
                }

                var nowUtc = DateTime.UtcNow;
                var lockToday = await EnsureDayNotLockedAsync(
                    context, nowUtc, original.AccountId, isAdminOverride, overrideReason, cleanActor, ct);
                if (lockToday.IsFailure)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>(lockToday.Error);
                }

                original.IsReversed = true;

                var reversalType = ResolveOppositeType(original.TransactionType);
                var reversal = new CashTransaction
                {
                    Date = nowUtc,
                    CreatedAt = nowUtc,
                    Amount = FinancialCalculator.RoundMoney(original.Amount),
                    TransactionType = reversalType,
                    PaymentMethod = original.PaymentMethod,
                    AccountId = original.AccountId,
                    Category = string.IsNullOrWhiteSpace(original.Category) ? "Storno" : original.Category,
                    Description = $"[STORNO #{original.Id}] {cleanReason} — {original.Description}",
                    ReferenceNumber = string.IsNullOrWhiteSpace(original.ReferenceNumber)
                        ? $"STR-{original.Id}"
                        : $"STR-{original.ReferenceNumber}",
                    ReversalOfId = original.Id,
                    SourceModule = "Storno",
                    SourceEntityId = original.Id,
                    CustomerId = original.CustomerId,
                    CreatedBy = cleanActor
                };

                context.CashTransactions.Add(reversal);
                await context.SaveChangesAsync(ct);

                AddAudit(
                    context,
                    "Reverse",
                    "CashTransaction",
                    original.Id.ToString(),
                    $"Kasa hareketi storno edildi (#{original.Id} -> #{reversal.Id}): {cleanReason} ({original.Amount:N2} ₺)",
                    cleanActor);
                await context.SaveChangesAsync(ct);

                if (transaction is not null) await transaction.CommitAsync(ct);

                _changeNotifier?.NotifyChanged("Finance", reversal.Id);
                return Result.Success(reversal.Id);
            }
            catch (Exception ex)
            {
                if (transaction is not null) await transaction.RollbackAsync(ct);
                return Result.Failure<int>($"Storno işlemi başarısız: {ex.Message}");
            }
        }, IsolationLevel.Serializable, ct);
    }

    public async Task<Result<int>> CreateFinancialAccountAsync(
        CreateFinancialAccountRequest request,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<int>("Hesap adı zorunludur.");

        var cleanName = request.Name.Trim();
        if (cleanName.Length > 120) cleanName = cleanName[..120];

        var cleanType = request.AccountType?.Trim() switch
        {
            "Bank" => "Bank",
            "Pos" => "Pos",
            _ => "Cash"
        };

        var cleanCurrency = string.IsNullOrWhiteSpace(request.Currency) ? "TRY" : request.Currency.Trim().ToUpperInvariant();
        if (cleanCurrency.Length > 8) cleanCurrency = cleanCurrency[..8];

        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var duplicate = await context.FinancialAccounts.AsNoTracking()
                .AnyAsync(a => a.IsActive && a.Name.ToLower() == cleanName.ToLower(), ct);
            if (duplicate)
                return Result.Failure<int>($"'{cleanName}' adında aktif bir hesap zaten mevcut.");

            if (request.IsDefault)
            {
                var existingDefaults = await context.FinancialAccounts
                    .Where(a => a.IsDefault)
                    .ToListAsync(ct);
                foreach (var acc in existingDefaults)
                    acc.IsDefault = false;
            }

            var account = new FinancialAccount
            {
                Name = cleanName,
                AccountType = cleanType,
                Currency = cleanCurrency,
                OpeningBalance = FinancialCalculator.RoundMoney(request.OpeningBalance),
                IsDefault = request.IsDefault,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow
            };

            context.FinancialAccounts.Add(account);
            await context.SaveChangesAsync(ct);

            AddAudit(
                context,
                "Create",
                "FinancialAccount",
                account.Id.ToString(),
                $"Yeni finansal hesap oluşturuldu: {account.Name} ({account.AccountType}, Açılış: {account.OpeningBalance:N2} {account.Currency})",
                actor);
            await context.SaveChangesAsync(ct);

            _changeNotifier?.NotifyChanged("Finance", account.Id);
            return Result.Success(account.Id);
        }
        catch (Exception ex)
        {
            return Result.Failure<int>($"Finansal hesap oluşturulamadı: {ex.Message}");
        }
    }

    // @anchor: finance-day-closing-z-report
    public async Task<Result<CashDayClosingDto>> CloseCashDayAsync(
        CloseCashDayRequest request,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<CashDayClosingDto>(auth.Error);
        }

        if (request is null)
            return Result.Failure<CashDayClosingDto>("Gün sonu kapanış isteği boş olamaz.");
        if (request.CountedCash < 0m)
            return Result.Failure<CashDayClosingDto>("Sayılan fiziksel nakit negatif olamaz.");

        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();
        var startUtc = DateTime.SpecifyKind(request.ClosingDateLocal.ToDateTime(TimeOnly.MinValue), DateTimeKind.Local).ToUniversalTime();
        var endUtc = DateTime.SpecifyKind(request.ClosingDateLocal.AddDays(1).ToDateTime(TimeOnly.MinValue), DateTimeKind.Local).ToUniversalTime();

        await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
        var isNpgsql = context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var alreadyClosed = await context.CashDayClosings.AsNoTracking()
                    .AnyAsync(c => c.ClosingDateLocal == request.ClosingDateLocal
                                   && c.AccountId == request.AccountId
                                   && c.IsLocked, ct);
                if (alreadyClosed)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<CashDayClosingDto>(
                        $"{request.ClosingDateLocal:dd.MM.yyyy} tarihi için kasa kapanışı zaten kilitlenmiş.");
                }

                string accountName = "Tüm Kasalar";
                decimal baseAccountOpening = 0m;
                if (request.AccountId.HasValue && request.AccountId.Value > 0)
                {
                    var acc = await context.FinancialAccounts.AsNoTracking()
                        .SingleOrDefaultAsync(a => a.Id == request.AccountId.Value && a.IsActive, ct);
                    if (acc is null)
                    {
                        if (transaction is not null) await transaction.RollbackAsync(ct);
                        return Result.Failure<CashDayClosingDto>("Seçili finansal hesap bulunamadı veya pasif.");
                    }
                    accountName = acc.Name;
                    baseAccountOpening = acc.OpeningBalance;
                }
                else
                {
                    var activeAccounts = await context.FinancialAccounts.AsNoTracking()
                        .Where(a => a.IsActive && a.AccountType == "Cash")
                        .ToListAsync(ct);
                    baseAccountOpening = activeAccounts.Sum(a => a.OpeningBalance);
                }

                var priorQuery = context.CashTransactions.AsNoTracking().Where(t => t.Date < startUtc);
                var dayQuery = context.CashTransactions.AsNoTracking().Where(t => t.Date >= startUtc && t.Date < endUtc);

                if (request.AccountId.HasValue && request.AccountId.Value > 0)
                {
                    priorQuery = priorQuery.Where(t => t.AccountId == request.AccountId.Value);
                    dayQuery = dayQuery.Where(t => t.AccountId == request.AccountId.Value);
                }

                var priorSums = await AggregateByTypeAsync(priorQuery, isNpgsql, ct);
                var daySums = await AggregateByTypeAsync(dayQuery, isNpgsql, ct);

                var openingBalance = FinancialCalculator.RoundMoney(baseAccountOpening + SumCashNet(priorSums, request.AccountId.HasValue));
                var cashIn = FinancialCalculator.RoundMoney(
                    daySums.GetValueOrDefault(CashTransactionType.Income, 0m) +
                    daySums.GetValueOrDefault(CashTransactionType.CashIncome, 0m) +
                    (request.AccountId.HasValue ? daySums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m) : 0m));
                var cashOut = FinancialCalculator.RoundMoney(
                    daySums.GetValueOrDefault(CashTransactionType.Expense, 0m) +
                    daySums.GetValueOrDefault(CashTransactionType.CashExpense, 0m) +
                    (request.AccountId.HasValue ? daySums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m) : 0m));

                var expectedCash = FinancialCalculator.RoundMoney(openingBalance + cashIn - cashOut);
                var cardTotal = FinancialCalculator.RoundMoney(daySums.GetValueOrDefault(CashTransactionType.CardIncome, 0m));
                var bankTotal = FinancialCalculator.RoundMoney(daySums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m));
                var expenseTotal = FinancialCalculator.RoundMoney(
                    daySums.GetValueOrDefault(CashTransactionType.Expense, 0m) +
                    daySums.GetValueOrDefault(CashTransactionType.CashExpense, 0m) +
                    daySums.GetValueOrDefault(CashTransactionType.CardExpense, 0m) +
                    daySums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m));

                var countedCash = FinancialCalculator.RoundMoney(request.CountedCash);
                var variance = FinancialCalculator.RoundMoney(countedCash - expectedCash);

                if (variance != 0m && (string.IsNullOrWhiteSpace(request.Notes) || request.Notes.Trim().Length < 3))
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<CashDayClosingDto>(
                        $"Sayım farkı ({variance:N2} ₺) için en az 3 karakter açıklama girilmesi zorunludur.");
                }

                var entity = new CashDayClosing
                {
                    ClosingDateLocal = request.ClosingDateLocal,
                    AccountId = request.AccountId is > 0 ? request.AccountId : null,
                    OpeningBalance = openingBalance,
                    ExpectedCash = expectedCash,
                    CountedCash = countedCash,
                    Variance = variance,
                    CardTotal = cardTotal,
                    BankTotal = bankTotal,
                    ExpenseTotal = expenseTotal,
                    Notes = request.Notes?.Trim(),
                    IsLocked = true,
                    ClosedBy = actor,
                    ClosedAtUtc = DateTime.UtcNow
                };

                context.CashDayClosings.Add(entity);
                await context.SaveChangesAsync(ct);

                AddAudit(
                    context,
                    "CloseDay",
                    "CashDayClosing",
                    entity.Id.ToString(),
                    $"Gün sonu Z-Raporu kapatıldı ({request.ClosingDateLocal:dd.MM.yyyy}, {accountName}): Beklenen={expectedCash:N2} ₺, Sayılan={countedCash:N2} ₺, Fark={variance:N2} ₺",
                    actor);
                await context.SaveChangesAsync(ct);

                if (transaction is not null) await transaction.CommitAsync(ct);
                _changeNotifier?.NotifyChanged("Finance", entity.Id);

                return Result.Success(new CashDayClosingDto(
                    entity.Id,
                    entity.ClosingDateLocal,
                    entity.AccountId,
                    accountName,
                    entity.OpeningBalance,
                    entity.ExpectedCash,
                    entity.CountedCash,
                    entity.Variance,
                    entity.CardTotal,
                    entity.BankTotal,
                    entity.ExpenseTotal,
                    entity.Notes,
                    entity.IsLocked,
                    entity.ClosedBy,
                    entity.ClosedAtUtc));
            }
            catch (Exception ex)
            {
                if (transaction is not null) await transaction.RollbackAsync(ct);
                return Result.Failure<CashDayClosingDto>($"Gün sonu kapanışı kaydedilemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, ct);
    }

    // @anchor: finance-recurring-expenses
    public async Task<Result<int>> SaveRecurringExpenseAsync(
        SaveRecurringExpenseRequest request,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        }

        if (request is null || string.IsNullOrWhiteSpace(request.Title))
            return Result.Failure<int>("Sabit gider başlığı zorunludur.");

        var amount = FinancialCalculator.RoundMoney(request.Amount);
        if (amount <= 0m)
            return Result.Failure<int>("Sabit gider tutarı sıfırdan büyük olmalıdır.");

        var title = request.Title.Trim();
        if (title.Length > 160) title = title[..160];
        var category = string.IsNullOrWhiteSpace(request.Category) ? "Genel" : request.Category.Trim();
        var dayOfMonth = Math.Clamp(request.DayOfMonth, 1, 28);
        var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            RecurringExpense entity;
            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var existing = await context.RecurringExpenses.SingleOrDefaultAsync(r => r.Id == request.Id.Value, ct);
                if (existing is null)
                    return Result.Failure<int>("Güncellenecek sabit gider şablonu bulunamadı.");

                existing.Title = title;
                existing.Category = category;
                existing.Amount = amount;
                existing.AccountId = request.AccountId is > 0 ? request.AccountId : null;
                existing.DayOfMonth = dayOfMonth;
                entity = existing;
            }
            else
            {
                entity = new RecurringExpense
                {
                    Title = title,
                    Category = category,
                    Amount = amount,
                    AccountId = request.AccountId is > 0 ? request.AccountId : null,
                    DayOfMonth = dayOfMonth,
                    IsActive = true,
                    CreatedBy = actor,
                    CreatedAtUtc = DateTime.UtcNow
                };
                context.RecurringExpenses.Add(entity);
            }

            await context.SaveChangesAsync(ct);
            AddAudit(context, request.Id.HasValue ? "Update" : "Create", "RecurringExpense", entity.Id.ToString(),
                $"Tekrarlayan gider şablonu: {title} ({amount:N2} ₺, her ayın {dayOfMonth}. günü)", actor);
            await context.SaveChangesAsync(ct);

            _changeNotifier?.NotifyChanged("Finance", entity.Id);
            return Result.Success(entity.Id);
        }
        catch (Exception ex)
        {
            return Result.Failure<int>($"Tekrarlayan gider kaydedilemedi: {ex.Message}");
        }
    }

    public async Task<Result<bool>> ToggleRecurringExpenseActiveAsync(
        int id,
        bool isActive,
        string actor,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<bool>(auth.Error);
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var entity = await context.RecurringExpenses.SingleOrDefaultAsync(r => r.Id == id, ct);
            if (entity is null) return Result.Failure<bool>("Sabit gider şablonu bulunamadı.");

            entity.IsActive = isActive;
            await context.SaveChangesAsync(ct);
            _changeNotifier?.NotifyChanged("Finance", id);
            return Result.Success(true);
        }
        catch (Exception ex)
        {
            return Result.Failure<bool>($"Sabit gider durumu güncellenemedi: {ex.Message}");
        }
    }

    public async Task<Result<int>> PostRecurringExpenseAsync(
        int recurringExpenseId,
        DateTime? targetLocalMonth,
        string actor,
        bool isAdminOverride = false,
        string? overrideReason = null,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        }

        var cleanActor = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();
        var monthLocal = (targetLocalMonth ?? DateTime.UtcNow.ToLocalTime()).Date;

        await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var template = await context.RecurringExpenses
                    .Include(r => r.Account)
                    .SingleOrDefaultAsync(r => r.Id == recurringExpenseId, ct);

                if (template is null || !template.IsActive)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>("Tekrarlayan gider şablonu bulunamadı veya pasif.");
                }

                var refNo = $"REC-{template.Id}-{monthLocal:yyyyMM}";
                var alreadyPosted = await context.CashTransactions.AsNoTracking()
                    .AnyAsync(t => t.ReferenceNumber == refNo && !t.IsReversed, ct);

                if (alreadyPosted)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>(
                        $"'{template.Title}' gideri {monthLocal:MM.yyyy} dönemi için zaten tahakkuk ettirilmiş.");
                }

                var nowUtc = DateTime.UtcNow;
                var accountId = template.AccountId ?? await context.FinancialAccounts.AsNoTracking()
                    .Where(a => a.IsActive)
                    .OrderByDescending(a => a.IsDefault)
                    .ThenBy(a => a.Id)
                    .Select(a => (int?)a.Id)
                    .FirstOrDefaultAsync(ct);

                var lockCheck = await EnsureDayNotLockedAsync(
                    context, nowUtc, accountId, isAdminOverride, overrideReason, cleanActor, ct);
                if (lockCheck.IsFailure)
                {
                    if (transaction is not null) await transaction.RollbackAsync(ct);
                    return Result.Failure<int>(lockCheck.Error);
                }

                var isBankAccount = string.Equals(template.Account?.AccountType, "Bank", StringComparison.OrdinalIgnoreCase);
                var tx = new CashTransaction
                {
                    Date = nowUtc,
                    CreatedAt = nowUtc,
                    Amount = FinancialCalculator.RoundMoney(template.Amount),
                    TransactionType = isBankAccount ? CashTransactionType.TransferExpense : CashTransactionType.CashExpense,
                    PaymentMethod = isBankAccount ? PaymentMethod.BankTransfer : PaymentMethod.Cash,
                    AccountId = accountId,
                    Category = template.Category,
                    Description = $"[SABİT GİDER {monthLocal:MM.yyyy}] {template.Title}",
                    ReferenceNumber = refNo,
                    SourceModule = "RecurringExpense",
                    SourceEntityId = template.Id,
                    CreatedBy = cleanActor
                };

                context.CashTransactions.Add(tx);
                template.LastPostedDateUtc = nowUtc;
                await context.SaveChangesAsync(ct);

                AddAudit(context, "PostRecurring", "CashTransaction", tx.Id.ToString(),
                    $"Tekrarlayan gider tahakkuku ({refNo}): {template.Title} ({tx.Amount:N2} ₺)", cleanActor);
                await context.SaveChangesAsync(ct);

                if (transaction is not null) await transaction.CommitAsync(ct);
                _changeNotifier?.NotifyChanged("Finance", tx.Id);
                return Result.Success(tx.Id);
            }
            catch (Exception ex)
            {
                if (transaction is not null) await transaction.RollbackAsync(ct);
                return Result.Failure<int>($"Tekrarlayan gider tahakkuk ettirilemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, ct);
    }

    private async Task<Result> EnsureDayNotLockedAsync(
        AppDbContext context,
        DateTime txUtc,
        int? accountId,
        bool isAdminOverride,
        string? overrideReason,
        string actor,
        CancellationToken ct)
    {
        var utc = txUtc.Kind == DateTimeKind.Utc ? txUtc : DateTime.SpecifyKind(txUtc, DateTimeKind.Utc);
        var localDate = DateOnly.FromDateTime(utc.ToLocalTime());

        var isLocked = await context.CashDayClosings.AsNoTracking()
            .AnyAsync(c => c.ClosingDateLocal == localDate
                           && c.IsLocked
                           && (c.AccountId == null || (accountId.HasValue && c.AccountId == accountId.Value)), ct);

        if (!isLocked)
            return Result.Success();

        var canOverride = isAdminOverride &&
                          (_authorization is null || _authorization.IsAuthorized(ApplicationPermission.AccessSettings));

        if (!canOverride)
            return Result.Failure($"Bu günün ({localDate:dd.MM.yyyy}) kasa kapanışı (Z-Raporu) kilitlenmiştir.");

        var cleanReason = overrideReason?.Trim() ?? string.Empty;
        if (cleanReason.Length < 5)
            return Result.Failure("Kilitli gün düzeltmesi için en az 5 karakter yönetici gerekçesi zorunludur.");

        AddAudit(context, "LockedDayOverride", "CashDayClosing", localDate.ToString("yyyy-MM-dd"),
            $"Kilitli gün yönetici aşımı ({localDate:dd.MM.yyyy}): {cleanReason}", actor);
        return Result.Success();
    }

    private static async Task<System.Collections.Generic.Dictionary<CashTransactionType, decimal>> AggregateByTypeAsync(
        IQueryable<CashTransaction> query,
        bool isNpgsql,
        CancellationToken ct)
    {
        if (isNpgsql)
        {
            return await query
                .GroupBy(t => t.TransactionType)
                .Select(g => new { Type = g.Key, Total = g.Sum(x => x.Amount) })
                .ToDictionaryAsync(x => x.Type, x => x.Total, ct);
        }

        var rows = await query
            .GroupBy(t => t.TransactionType)
            .Select(g => new { Type = g.Key, Total = g.Sum(x => (double)x.Amount) })
            .ToListAsync(ct);
        return rows.ToDictionary(x => x.Type, x => FinancialCalculator.RoundMoney((decimal)x.Total));
    }

    private static decimal SumCashNet(System.Collections.Generic.Dictionary<CashTransactionType, decimal> sums, bool includeTransfers)
    {
        var income = sums.GetValueOrDefault(CashTransactionType.Income, 0m)
                     + sums.GetValueOrDefault(CashTransactionType.CashIncome, 0m)
                     + (includeTransfers ? sums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m) : 0m);
        var expense = sums.GetValueOrDefault(CashTransactionType.Expense, 0m)
                      + sums.GetValueOrDefault(CashTransactionType.CashExpense, 0m)
                      + (includeTransfers ? sums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m) : 0m);
        return FinancialCalculator.RoundMoney(income - expense);
    }

    private static CashTransactionType ResolveOppositeType(CashTransactionType type) => type switch
    {
        CashTransactionType.Income => CashTransactionType.Expense,
        CashTransactionType.CashIncome => CashTransactionType.CashExpense,
        CashTransactionType.CardIncome => CashTransactionType.CardExpense,
        CashTransactionType.TransferIncome => CashTransactionType.TransferExpense,
        CashTransactionType.Expense => CashTransactionType.Income,
        CashTransactionType.CashExpense => CashTransactionType.CashIncome,
        CashTransactionType.CardExpense => CashTransactionType.CardIncome,
        CashTransactionType.TransferExpense => CashTransactionType.TransferIncome,
        _ => CashTransactionType.Expense
    };

    private static void AddAudit(
        AppDbContext context,
        string action,
        string entity,
        string recordId,
        string description,
        string username)
    {
        context.ActivityLogs.Add(new ActivityLog
        {
            Action = action,
            ActionType = action,
            EntityName = entity,
            RecordId = recordId,
            ReferenceId = recordId,
            Description = description,
            Username = username,
            Timestamp = DateTime.UtcNow,
            UserAgent = "WPF Client"
        });
    }
}
