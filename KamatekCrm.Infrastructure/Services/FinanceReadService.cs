using System;
using System.Collections.Generic;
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
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: finance-read-service-500k
public sealed class FinanceReadService : IFinanceReadService
{
    private const int MaxPageSize = 100;
    private const int MaxExportDays = 366;
    private const int MaxExportRows = 10_000;
    private const int TopExpenseCategoriesLimit = 8;

    private sealed record AgingPartyAcc(string Name, decimal Open, decimal Overdue, int Count);

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _authorization;

    public FinanceReadService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? authorization = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _authorization = authorization;
    }

    public async Task<Result<FinanceWorkspaceDto>> GetFinanceWorkspaceAsync(
        DateTime localStartDate,
        DateTime localEndDate,
        int? accountIdFilter = null,
        bool canViewCost = false,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<FinanceWorkspaceDto>(auth.Error);
        }

        try
        {
            var startLocal = localStartDate.Date;
            var endLocal = localEndDate.Date < startLocal ? startLocal : localEndDate.Date;
            var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(endLocal.AddDays(1), DateTimeKind.Local).ToUniversalTime();
            var effectiveCanViewCost = canViewCost && (_authorization is null || _authorization.IsAuthorized(ApplicationPermission.ViewCosts));

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var accounts = await context.FinancialAccounts.AsNoTracking()
                .Where(a => a.IsActive)
                .OrderByDescending(a => a.IsDefault)
                .ThenBy(a => a.Id)
                .ToListAsync(ct);

            var defaultAccountId = accounts.FirstOrDefault(a => a.IsDefault)?.Id
                                   ?? accounts.FirstOrDefault()?.Id;

            // 1. Tüm zamanların hesap bazlı net hareketleri (virmanlar dâhil, tek SQL GroupBy)
            var allTimeAccountSums = await AggregateByAccountAndTypeAsync(
                context.CashTransactions.AsNoTracking(),
                isNpgsql,
                ct);

            var accountNetById = new Dictionary<int, decimal>();
            foreach (var row in allTimeAccountSums)
            {
                var accId = row.AccountId ?? defaultAccountId ?? 0;
                if (accId <= 0) continue;

                var signed = FinancialTransactionPolicy.IsCashIncome(row.TransactionType)
                    ? row.Total
                    : FinancialTransactionPolicy.IsCashExpense(row.TransactionType)
                        ? -row.Total
                        : 0m;

                accountNetById[accId] = FinancialCalculator.RoundMoney(
                    accountNetById.GetValueOrDefault(accId, 0m) + signed);
            }

            var accountSummaries = accounts
                .Select(a => new FinancialAccountSummaryDto(
                    a.Id,
                    a.Name,
                    a.AccountType,
                    a.Currency,
                    FinancialCalculator.RoundMoney(a.OpeningBalance),
                    FinancialCalculator.RoundMoney(a.OpeningBalance + accountNetById.GetValueOrDefault(a.Id, 0m)),
                    a.IsDefault,
                    a.IsActive))
                .ToList();

            var totalLiquidity = FinancialCalculator.RoundMoney(accountSummaries.Sum(a => a.CurrentBalance));

            // 2. Dönem öncesi devir bakiyesi (SQL GroupBy — RAM'e satır çekilmez)
            var baseAccountOpening = accountIdFilter.HasValue && accountIdFilter.Value > 0
                ? accounts.Where(a => a.Id == accountIdFilter.Value).Sum(a => a.OpeningBalance)
                : accounts.Sum(a => a.OpeningBalance);

            var priorQuery = context.CashTransactions.AsNoTracking()
                .Where(t => t.Date < startUtc);
            if (accountIdFilter.HasValue && accountIdFilter.Value > 0)
                priorQuery = priorQuery.Where(t => t.AccountId == accountIdFilter.Value);

            var priorByType = await AggregateByTypeAsync(priorQuery, isNpgsql, ct);
            var priorNet = SumSignedByPolicy(priorByType);
            var openingBalance = FinancialCalculator.RoundMoney(baseAccountOpening + priorNet);

            // 3. Seçili dönem KPI'ları (virmanlar gelir/gideri şişirmez: SourceModule != "Transfer")
            var periodAllQuery = context.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= startUtc && t.Date < endUtc);
            if (accountIdFilter.HasValue && accountIdFilter.Value > 0)
                periodAllQuery = periodAllQuery.Where(t => t.AccountId == accountIdFilter.Value);

            var periodOperatingQuery = periodAllQuery
                .Where(t => t.SourceModule == null || t.SourceModule != "Transfer");

            var operatingByType = await AggregateByTypeAsync(periodOperatingQuery, isNpgsql, ct);

            var cashIncomeTotal = FinancialCalculator.RoundMoney(
                operatingByType.GetValueOrDefault(CashTransactionType.Income, 0m) +
                operatingByType.GetValueOrDefault(CashTransactionType.CashIncome, 0m));
            var cardIncomeTotal = FinancialCalculator.RoundMoney(
                operatingByType.GetValueOrDefault(CashTransactionType.CardIncome, 0m));
            var bankTransferIncomeTotal = FinancialCalculator.RoundMoney(
                operatingByType.GetValueOrDefault(CashTransactionType.TransferIncome, 0m));

            var totalOperatingIncome = FinancialCalculator.RoundMoney(
                cashIncomeTotal + cardIncomeTotal + bankTransferIncomeTotal);

            var totalOperatingExpense = FinancialCalculator.RoundMoney(
                operatingByType.GetValueOrDefault(CashTransactionType.Expense, 0m) +
                operatingByType.GetValueOrDefault(CashTransactionType.CashExpense, 0m) +
                operatingByType.GetValueOrDefault(CashTransactionType.CardExpense, 0m) +
                operatingByType.GetValueOrDefault(CashTransactionType.TransferExpense, 0m));

            var netPeriodCashFlow = FinancialCalculator.RoundMoney(totalOperatingIncome - totalOperatingExpense);

            // Hesap filtresi varsa kapanış bakiyesine virman etkisini de dahil et
            var periodAllByType = accountIdFilter.HasValue && accountIdFilter.Value > 0
                ? await AggregateByTypeAsync(periodAllQuery, isNpgsql, ct)
                : operatingByType;
            var closingBalance = FinancialCalculator.RoundMoney(openingBalance + SumSignedByPolicy(periodAllByType));

            // 4. Kategori bazlı dönem gider dağılımı (Top 8, SQL GroupBy)
            var expenseTypes = FinancialTransactionPolicy.CashExpenseTypes;
            var expenseCategoryQuery = periodOperatingQuery
                .Where(t => expenseTypes.Contains(t.TransactionType));

            List<FinanceCategoryBreakdownDto> topCategories;
            if (isNpgsql)
            {
                var rawCats = await expenseCategoryQuery
                    .GroupBy(t => t.Category == null || t.Category == "" ? "Genel" : t.Category)
                    .Select(g => new
                    {
                        Category = g.Key,
                        TotalAmount = g.Sum(x => x.Amount),
                        Count = g.Count()
                    })
                    .OrderByDescending(x => x.TotalAmount)
                    .Take(TopExpenseCategoriesLimit)
                    .ToListAsync(ct);

                topCategories = rawCats
                    .Select(x => new FinanceCategoryBreakdownDto(
                        string.IsNullOrWhiteSpace(x.Category) ? "Genel" : x.Category,
                        FinancialCalculator.RoundMoney(x.TotalAmount),
                        x.Count))
                    .ToList();
            }
            else
            {
                var rawCats = await expenseCategoryQuery
                    .GroupBy(t => t.Category == null || t.Category == "" ? "Genel" : t.Category)
                    .Select(g => new { Category = g.Key, Total = g.Sum(x => (double)x.Amount), Count = g.Count() })
                    .ToListAsync(ct);

                topCategories = rawCats
                    .OrderByDescending(x => x.Total)
                    .Take(TopExpenseCategoriesLimit)
                    .Select(x => new FinanceCategoryBreakdownDto(
                        string.IsNullOrWhiteSpace(x.Category) ? "Genel" : x.Category,
                        FinancialCalculator.RoundMoney((decimal)x.Total),
                        x.Count))
                    .ToList();
            }

            return Result.Success(new FinanceWorkspaceDto(
                startLocal,
                endLocal,
                accountSummaries,
                totalLiquidity,
                openingBalance,
                cashIncomeTotal,
                cardIncomeTotal,
                bankTransferIncomeTotal,
                totalOperatingIncome,
                totalOperatingExpense,
                netPeriodCashFlow,
                closingBalance,
                topCategories,
                effectiveCanViewCost));
        }
        catch (Exception ex)
        {
            return Result.Failure<FinanceWorkspaceDto>($"Finans çalışma alanı yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<PagedCashTransactionsDto>> GetPagedCashTransactionsAsync(
        CashTransactionQueryFilter filter,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<PagedCashTransactionsDto>(auth.Error);
        }

        try
        {
            filter ??= new CashTransactionQueryFilter();
            var page = Math.Max(1, filter.Page);
            var pageSize = Math.Clamp(filter.PageSize, 1, MaxPageSize);

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var query = context.CashTransactions.AsNoTracking().AsQueryable();

            if (filter.LocalStartDate.HasValue)
            {
                var startUtc = DateTime.SpecifyKind(filter.LocalStartDate.Value.Date, DateTimeKind.Local).ToUniversalTime();
                query = query.Where(t => t.Date >= startUtc);
            }
            if (filter.LocalEndDate.HasValue)
            {
                var endUtc = DateTime.SpecifyKind(filter.LocalEndDate.Value.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();
                query = query.Where(t => t.Date < endUtc);
            }
            if (filter.AccountId.HasValue && filter.AccountId.Value > 0)
                query = query.Where(t => t.AccountId == filter.AccountId.Value);
            if (filter.TransactionType.HasValue)
                query = query.Where(t => t.TransactionType == filter.TransactionType.Value);
            if (filter.PaymentMethod.HasValue)
                query = query.Where(t => t.PaymentMethod == filter.PaymentMethod.Value);
            if (!string.IsNullOrWhiteSpace(filter.Category))
            {
                var cat = filter.Category.Trim();
                query = query.Where(t => t.Category == cat);
            }
            if (!filter.IncludeReversed)
                query = query.Where(t => !t.IsReversed);

            if (!string.IsNullOrWhiteSpace(filter.SearchText))
            {
                var term = filter.SearchText.Trim();
                if (isNpgsql)
                {
                    var pattern = $"%{term}%";
                    query = query.Where(t =>
                        EF.Functions.ILike(t.Description, pattern) ||
                        EF.Functions.ILike(t.Category, pattern) ||
                        EF.Functions.ILike(t.ReferenceNumber, pattern) ||
                        (t.Customer != null && EF.Functions.ILike(t.Customer.FullName, pattern)));
                }
                else
                {
                    var norm = term.ToLower();
                    query = query.Where(t =>
                        t.Description.ToLower().Contains(norm) ||
                        t.Category.ToLower().Contains(norm) ||
                        t.ReferenceNumber.ToLower().Contains(norm) ||
                        (t.Customer != null && t.Customer.FullName.ToLower().Contains(norm)));
                }
            }

            var totalCount = await query.CountAsync(ct);

            var rawRows = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(t => new
                {
                    t.Id,
                    t.Date,
                    t.Amount,
                    t.TransactionType,
                    t.PaymentMethod,
                    t.AccountId,
                    AccountName = t.Account != null ? t.Account.Name : "Ana Nakit Kasa",
                    t.Category,
                    t.Description,
                    t.ReferenceNumber,
                    t.SourceModule,
                    t.SourceEntityId,
                    t.CustomerId,
                    CustomerName = t.Customer != null ? t.Customer.FullName : string.Empty,
                    t.SalesOrderId,
                    t.SalesReturnId,
                    t.ReversalOfId,
                    t.IsReversed,
                    t.CreatedBy
                })
                .ToListAsync(ct);

            var items = rawRows
                .Select(r => new CashTransactionItemDto(
                    r.Id,
                    r.Date,
                    FinancialCalculator.RoundMoney(r.Amount),
                    r.TransactionType,
                    r.PaymentMethod,
                    FinancialTransactionPolicy.IsCashIncome(r.TransactionType),
                    string.Equals(r.SourceModule, "Transfer", StringComparison.OrdinalIgnoreCase),
                    r.AccountId,
                    r.AccountName,
                    string.IsNullOrWhiteSpace(r.Category) ? "Genel" : r.Category,
                    r.Description,
                    r.ReferenceNumber,
                    ResolveSourceModuleLabel(r.SourceModule, r.SalesOrderId, r.SalesReturnId, r.ReversalOfId),
                    r.SourceEntityId ?? r.SalesOrderId ?? r.SalesReturnId,
                    r.CustomerId,
                    r.CustomerName,
                    r.SalesOrderId,
                    r.SalesReturnId,
                    r.ReversalOfId,
                    r.IsReversed,
                    r.CreatedBy))
                .ToList();

            return Result.Success(new PagedCashTransactionsDto(items, totalCount, page, pageSize));
        }
        catch (Exception ex)
        {
            return Result.Failure<PagedCashTransactionsDto>($"Kasa hareketleri yüklenemedi: {ex.Message}");
        }
    }

    // @anchor: finance-f2a-read-analytics
    public async Task<Result<CashDayClosingPreviewDto>> GetDayClosingPreviewAsync(
        DateTime localDate,
        int? accountId = null,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<CashDayClosingPreviewDto>(auth.Error);
        }

        try
        {
            var targetDate = DateOnly.FromDateTime(localDate.Date);
            var startUtc = DateTime.SpecifyKind(localDate.Date, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(localDate.Date.AddDays(1), DateTimeKind.Local).ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var existingEntity = await context.CashDayClosings.AsNoTracking()
                .Include(c => c.Account)
                .FirstOrDefaultAsync(c => c.ClosingDateLocal == targetDate && c.AccountId == accountId, ct);

            CashDayClosingDto? existingDto = existingEntity is null
                ? null
                : new CashDayClosingDto(
                    existingEntity.Id,
                    existingEntity.ClosingDateLocal,
                    existingEntity.AccountId,
                    existingEntity.Account?.Name ?? "Tüm Kasalar",
                    existingEntity.OpeningBalance,
                    existingEntity.ExpectedCash,
                    existingEntity.CountedCash,
                    existingEntity.Variance,
                    existingEntity.CardTotal,
                    existingEntity.BankTotal,
                    existingEntity.ExpenseTotal,
                    existingEntity.Notes,
                    existingEntity.IsLocked,
                    existingEntity.ClosedBy,
                    existingEntity.ClosedAtUtc);

            string accountName = "Tüm Kasalar";
            decimal baseOpening = 0m;
            if (accountId.HasValue && accountId.Value > 0)
            {
                var acc = await context.FinancialAccounts.AsNoTracking()
                    .FirstOrDefaultAsync(a => a.Id == accountId.Value, ct);
                if (acc is not null)
                {
                    accountName = acc.Name;
                    baseOpening = acc.OpeningBalance;
                }
            }
            else
            {
                var cashAccs = await context.FinancialAccounts.AsNoTracking()
                    .Where(a => a.IsActive && a.AccountType == "Cash")
                    .ToListAsync(ct);
                baseOpening = cashAccs.Sum(a => a.OpeningBalance);
            }

            var priorQuery = context.CashTransactions.AsNoTracking().Where(t => t.Date < startUtc);
            var dayQuery = context.CashTransactions.AsNoTracking().Where(t => t.Date >= startUtc && t.Date < endUtc);
            if (accountId.HasValue && accountId.Value > 0)
            {
                priorQuery = priorQuery.Where(t => t.AccountId == accountId.Value);
                dayQuery = dayQuery.Where(t => t.AccountId == accountId.Value);
            }

            var priorSums = await AggregateByTypeAsync(priorQuery, isNpgsql, ct);
            var daySums = await AggregateByTypeAsync(dayQuery, isNpgsql, ct);

            var includeTransfers = accountId.HasValue && accountId.Value > 0;
            var priorCashIn = priorSums.GetValueOrDefault(CashTransactionType.Income, 0m)
                              + priorSums.GetValueOrDefault(CashTransactionType.CashIncome, 0m)
                              + (includeTransfers ? priorSums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m) : 0m);
            var priorCashOut = priorSums.GetValueOrDefault(CashTransactionType.Expense, 0m)
                               + priorSums.GetValueOrDefault(CashTransactionType.CashExpense, 0m)
                               + (includeTransfers ? priorSums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m) : 0m);
            var openingBalance = FinancialCalculator.RoundMoney(baseOpening + priorCashIn - priorCashOut);

            var dayCashIn = daySums.GetValueOrDefault(CashTransactionType.Income, 0m)
                            + daySums.GetValueOrDefault(CashTransactionType.CashIncome, 0m)
                            + (includeTransfers ? daySums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m) : 0m);
            var dayCashOut = daySums.GetValueOrDefault(CashTransactionType.Expense, 0m)
                             + daySums.GetValueOrDefault(CashTransactionType.CashExpense, 0m)
                             + (includeTransfers ? daySums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m) : 0m);

            var expectedCash = FinancialCalculator.RoundMoney(openingBalance + dayCashIn - dayCashOut);
            var cardTotal = FinancialCalculator.RoundMoney(daySums.GetValueOrDefault(CashTransactionType.CardIncome, 0m));
            var bankTotal = FinancialCalculator.RoundMoney(daySums.GetValueOrDefault(CashTransactionType.TransferIncome, 0m));
            var expenseTotal = FinancialCalculator.RoundMoney(
                daySums.GetValueOrDefault(CashTransactionType.Expense, 0m) +
                daySums.GetValueOrDefault(CashTransactionType.CashExpense, 0m) +
                daySums.GetValueOrDefault(CashTransactionType.CardExpense, 0m) +
                daySums.GetValueOrDefault(CashTransactionType.TransferExpense, 0m));

            return Result.Success(new CashDayClosingPreviewDto(
                targetDate,
                accountId,
                accountName,
                openingBalance,
                expectedCash,
                cardTotal,
                bankTotal,
                expenseTotal,
                existingDto is { IsLocked: true },
                existingDto));
        }
        catch (Exception ex)
        {
            return Result.Failure<CashDayClosingPreviewDto>($"Gün sonu önizlemesi alınamadı: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<CashDayClosingDto>>> GetRecentDayClosingsAsync(
        int take = 30,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<IReadOnlyList<CashDayClosingDto>>(auth.Error);
        }

        try
        {
            var safeTake = Math.Clamp(take, 1, 100);
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var rows = await context.CashDayClosings.AsNoTracking()
                .OrderByDescending(c => c.ClosingDateLocal)
                .ThenByDescending(c => c.Id)
                .Take(safeTake)
                .Select(c => new CashDayClosingDto(
                    c.Id,
                    c.ClosingDateLocal,
                    c.AccountId,
                    c.Account != null ? c.Account.Name : "Tüm Kasalar",
                    c.OpeningBalance,
                    c.ExpectedCash,
                    c.CountedCash,
                    c.Variance,
                    c.CardTotal,
                    c.BankTotal,
                    c.ExpenseTotal,
                    c.Notes,
                    c.IsLocked,
                    c.ClosedBy,
                    c.ClosedAtUtc))
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<CashDayClosingDto>>(rows);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<CashDayClosingDto>>($"Kapanış geçmişi yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<RecurringExpenseDto>>> GetRecurringExpensesAsync(
        bool activeOnly = true,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<IReadOnlyList<RecurringExpenseDto>>(auth.Error);
        }

        try
        {
            var todayLocal = DateOnly.FromDateTime(DateTime.UtcNow.ToLocalTime());
            var monthTag = $"{todayLocal.Year:D4}{todayLocal.Month:D2}";

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var query = context.RecurringExpenses.AsNoTracking().AsQueryable();
            if (activeOnly)
                query = query.Where(r => r.IsActive);

            var templates = await query
                .OrderBy(r => r.DayOfMonth)
                .ThenBy(r => r.Title)
                .Select(r => new
                {
                    r.Id,
                    r.Title,
                    r.Category,
                    r.Amount,
                    r.AccountId,
                    AccountName = r.Account != null ? r.Account.Name : "Varsayılan Hesap",
                    r.DayOfMonth,
                    r.LastPostedDateUtc,
                    r.IsActive
                })
                .ToListAsync(ct);

            var expectedRefs = templates.Select(t => $"REC-{t.Id}-{monthTag}").ToList();
            var postedRefs = expectedRefs.Count > 0
                ? (await context.CashTransactions.AsNoTracking()
                    .Where(tx => !tx.IsReversed && expectedRefs.Contains(tx.ReferenceNumber))
                    .Select(tx => tx.ReferenceNumber)
                    .ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase)
                : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var result = new List<RecurringExpenseDto>(templates.Count);
            foreach (var t in templates)
            {
                var refKey = $"REC-{t.Id}-{monthTag}";
                var postedThisMonth = postedRefs.Contains(refKey) ||
                                      (t.LastPostedDateUtc.HasValue &&
                                       t.LastPostedDateUtc.Value.ToLocalTime().Year == todayLocal.Year &&
                                       t.LastPostedDateUtc.Value.ToLocalTime().Month == todayLocal.Month);

                var clampedDay = Math.Clamp(t.DayOfMonth, 1, 28);
                var dueThisMonth = new DateOnly(todayLocal.Year, todayLocal.Month, clampedDay);
                var nextDue = postedThisMonth ? dueThisMonth.AddMonths(1) : dueThisMonth;

                result.Add(new RecurringExpenseDto(
                    t.Id,
                    t.Title,
                    t.Category,
                    FinancialCalculator.RoundMoney(t.Amount),
                    t.AccountId,
                    t.AccountName,
                    clampedDay,
                    t.LastPostedDateUtc,
                    t.IsActive,
                    postedThisMonth,
                    nextDue));
            }

            return Result.Success<IReadOnlyList<RecurringExpenseDto>>(result);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<RecurringExpenseDto>>($"Tekrarlayan giderler yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<UnifiedAgingAndCashFlowDto>> GetUnifiedAgingAndCashFlowAsync(
        int forecastDays = 30,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<UnifiedAgingAndCashFlowDto>(auth.Error);
        }

        try
        {
            var safeDays = Math.Clamp(forecastDays, 7, 90);
            var nowUtc = DateTime.UtcNow;
            var todayLocal = DateOnly.FromDateTime(nowUtc.ToLocalTime());
            var horizonLocal = todayLocal.AddDays(safeDays);

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            // 1. Anlık Toplam Likidite
            var accounts = await context.FinancialAccounts.AsNoTracking()
                .Where(a => a.IsActive)
                .ToListAsync(ct);
            var allTimeSums = await AggregateByAccountAndTypeAsync(context.CashTransactions.AsNoTracking(), isNpgsql, ct);
            var allTimeNet = allTimeSums.Sum(r =>
                FinancialTransactionPolicy.IsCashIncome(r.TransactionType) ? r.Total
                : FinancialTransactionPolicy.IsCashExpense(r.TransactionType) ? -r.Total
                : 0m);
            var currentLiquidBalance = FinancialCalculator.RoundMoney(accounts.Sum(a => a.OpeningBalance) + allTimeNet);

            // 2. Müşteri Açık Alacakları (Tek Kaynak: Transactions.RemainingAmount > 0)
            var openReceivables = await context.Transactions.AsNoTracking()
                .Where(t => !t.IsReversed
                            && t.Type == TransactionType.Debt
                            && t.RemainingAmount > 0m
                            && t.CustomerId.HasValue)
                .Select(t => new
                {
                    CustomerId = t.CustomerId!.Value,
                    CustomerName = t.Customer != null ? t.Customer.FullName : $"Müşteri #{t.CustomerId}",
                    t.RemainingAmount,
                    DueUtc = t.DueDateUtc ?? t.Date
                })
                .ToListAsync(ct);

            decimal cOverdue = 0m, c0_7 = 0m, c8_30 = 0m, cOver30 = 0m;
            var weekInflow = new decimal[4];
            var customerAgg = new Dictionary<int, AgingPartyAcc>();

            foreach (var r in openReceivables)
            {
                var dueLocal = DateOnly.FromDateTime(r.DueUtc.ToLocalTime());
                var daysUntilDue = dueLocal.DayNumber - todayLocal.DayNumber;
                var amt = FinancialCalculator.RoundMoney(r.RemainingAmount);

                var isOverdue = daysUntilDue < 0;
                if (isOverdue) cOverdue += amt;
                else if (daysUntilDue <= 7) { c0_7 += amt; weekInflow[0] += amt; }
                else if (daysUntilDue <= 30)
                {
                    c8_30 += amt;
                    var wIdx = Math.Clamp((daysUntilDue - 1) / 7, 1, 3);
                    weekInflow[wIdx] += amt;
                }
                else cOver30 += amt;

                var prev = customerAgg.GetValueOrDefault(r.CustomerId) ?? new AgingPartyAcc(r.CustomerName, 0m, 0m, 0);
                customerAgg[r.CustomerId] = new AgingPartyAcc(prev.Name, prev.Open + amt, prev.Overdue + (isOverdue ? amt : 0m), prev.Count + 1);
            }

            var customerBuckets = new AgingBucketsDto(
                FinancialCalculator.RoundMoney(cOverdue),
                FinancialCalculator.RoundMoney(c0_7),
                FinancialCalculator.RoundMoney(c8_30),
                FinancialCalculator.RoundMoney(cOver30),
                FinancialCalculator.RoundMoney(cOverdue + c0_7 + c8_30 + cOver30));

            var topDebtors = customerAgg
                .OrderByDescending(kv => kv.Value.Open)
                .Take(10)
                .Select(kv => new AgingPartySummaryDto(
                    kv.Key,
                    kv.Value.Name,
                    FinancialCalculator.RoundMoney(kv.Value.Open),
                    FinancialCalculator.RoundMoney(kv.Value.Overdue),
                    kv.Value.Count))
                .ToList();

            // 3. Tedarikçi Açık Borçları (Tek Kaynak — Çift Sayımsız: PurchaseInvoices.RemainingAmount > 0)
            var openPayables = await context.PurchaseInvoices.AsNoTracking()
                .Where(pi => !pi.IsDeleted
                             && pi.PaymentStatus != PurchaseInvoicePaymentStatus.Paid
                             && pi.RemainingAmount > 0m)
                .Select(pi => new
                {
                    pi.SupplierId,
                    SupplierName = pi.Supplier != null ? pi.Supplier.CompanyName : $"Tedarikçi #{pi.SupplierId}",
                    pi.RemainingAmount,
                    InvoiceDate = pi.Date,
                    PaymentTermDays = pi.Supplier != null ? pi.Supplier.PaymentTermDays : 30
                })
                .ToListAsync(ct);

            decimal sOverdue = 0m, s0_7 = 0m, s8_30 = 0m, sOver30 = 0m;
            var weekOutflow = new decimal[4];
            var supplierAgg = new Dictionary<int, AgingPartyAcc>();

            foreach (var p in openPayables)
            {
                var termDays = p.PaymentTermDays > 0 ? p.PaymentTermDays : 30;
                var dueLocal = DateOnly.FromDateTime(p.InvoiceDate.ToLocalTime()).AddDays(termDays);
                var daysUntilDue = dueLocal.DayNumber - todayLocal.DayNumber;
                var amt = FinancialCalculator.RoundMoney(p.RemainingAmount);

                var isOverdue = daysUntilDue < 0;
                if (isOverdue) sOverdue += amt;
                else if (daysUntilDue <= 7) { s0_7 += amt; weekOutflow[0] += amt; }
                else if (daysUntilDue <= 30)
                {
                    s8_30 += amt;
                    var wIdx = Math.Clamp((daysUntilDue - 1) / 7, 1, 3);
                    weekOutflow[wIdx] += amt;
                }
                else sOver30 += amt;

                var prev = supplierAgg.GetValueOrDefault(p.SupplierId) ?? new AgingPartyAcc(p.SupplierName, 0m, 0m, 0);
                supplierAgg[p.SupplierId] = new AgingPartyAcc(prev.Name, prev.Open + amt, prev.Overdue + (isOverdue ? amt : 0m), prev.Count + 1);
            }

            var supplierBuckets = new AgingBucketsDto(
                FinancialCalculator.RoundMoney(sOverdue),
                FinancialCalculator.RoundMoney(s0_7),
                FinancialCalculator.RoundMoney(s8_30),
                FinancialCalculator.RoundMoney(sOver30),
                FinancialCalculator.RoundMoney(sOverdue + s0_7 + s8_30 + sOver30));

            var topCreditors = supplierAgg
                .OrderByDescending(kv => kv.Value.Open)
                .Take(10)
                .Select(kv => new AgingPartySummaryDto(
                    kv.Key,
                    kv.Value.Name,
                    FinancialCalculator.RoundMoney(kv.Value.Open),
                    FinancialCalculator.RoundMoney(kv.Value.Overdue),
                    kv.Value.Count))
                .ToList();

            // 4. Önümüzdeki 30 Günlük Tekrarlayan Sabit Giderler
            var recurringResult = await GetRecurringExpensesAsync(activeOnly: true, ct);
            decimal upcomingRecurring30d = 0m;
            if (recurringResult.IsSuccess && recurringResult.Value is { } recList)
            {
                foreach (var rec in recList)
                {
                    if (rec.NextDueDateLocal <= horizonLocal)
                    {
                        upcomingRecurring30d = FinancialCalculator.RoundMoney(upcomingRecurring30d + rec.Amount);
                        var days = Math.Max(0, rec.NextDueDateLocal.DayNumber - todayLocal.DayNumber);
                        var wIdx = Math.Clamp(days / 7, 0, 3);
                        weekOutflow[wIdx] += rec.Amount;
                    }
                }
            }

            var expectedReceivables30d = FinancialCalculator.RoundMoney(c0_7 + c8_30);
            var scheduledPayables30d = FinancialCalculator.RoundMoney(s0_7 + s8_30);
            var projectedNetCash30d = FinancialCalculator.RoundMoney(
                currentLiquidBalance + expectedReceivables30d - scheduledPayables30d - upcomingRecurring30d);

            var weeklyForecast = new List<WeeklyCashFlowBucketDto>(4);
            for (var w = 0; w < 4; w++)
            {
                var inflow = FinancialCalculator.RoundMoney(weekInflow[w]);
                var outflow = FinancialCalculator.RoundMoney(weekOutflow[w]);
                weeklyForecast.Add(new WeeklyCashFlowBucketDto(
                    w + 1,
                    $"Hafta {w + 1}",
                    inflow,
                    outflow,
                    FinancialCalculator.RoundMoney(inflow - outflow)));
            }

            return Result.Success(new UnifiedAgingAndCashFlowDto(
                customerBuckets,
                supplierBuckets,
                topDebtors,
                topCreditors,
                currentLiquidBalance,
                expectedReceivables30d,
                scheduledPayables30d,
                upcomingRecurring30d,
                projectedNetCash30d,
                weeklyForecast));
        }
        catch (Exception ex)
        {
            return Result.Failure<UnifiedAgingAndCashFlowDto>($"Yaşlandırma ve nakit akışı hesaplanamadı: {ex.Message}");
        }
    }

    public async Task<Result<ProfitLossSummaryDto>> GetProfitLossSummaryAsync(
        DateTime localStartDate,
        DateTime localEndDate,
        bool canViewCost,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<ProfitLossSummaryDto>(auth.Error);
        }

        try
        {
            var startLocal = localStartDate.Date;
            var endLocal = localEndDate.Date < startLocal ? startLocal : localEndDate.Date;
            var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(endLocal.AddDays(1), DateTimeKind.Local).ToUniversalTime();
            var effectiveCanViewCost = canViewCost && (_authorization is null || _authorization.IsAuthorized(ApplicationPermission.ViewCosts));

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            // 1. Satış Hasılatı (KDV hariç net satış)
            var salesQuery = context.SalesOrders.AsNoTracking()
                .Where(o => o.Date >= startUtc
                            && o.Date < endUtc
                            && o.Status != SalesOrderStatus.Cancelled
                            && o.Status != SalesOrderStatus.Draft);

            decimal grossSales = await salesQuery.AnyAsync(ct)
                ? (isNpgsql
                    ? await salesQuery.SumAsync(o => o.SubTotal - o.DiscountTotal, ct)
                    : (decimal)await salesQuery.SumAsync(o => (double)(o.SubTotal - o.DiscountTotal), ct))
                : 0m;

            // 2. Satış İadeleri (KDV hariç)
            var returnsQuery = context.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= startUtc && r.Date < endUtc);

            decimal returnsTotal = await returnsQuery.AnyAsync(ct)
                ? (isNpgsql
                    ? await returnsQuery.SumAsync(r => r.SubTotal - r.DiscountTotal, ct)
                    : (decimal)await returnsQuery.SumAsync(r => (double)(r.SubTotal - r.DiscountTotal), ct))
                : 0m;

            var roundedGrossSales = FinancialCalculator.RoundMoney(grossSales);
            var roundedReturns = FinancialCalculator.RoundMoney(returnsTotal);
            var netSalesRevenue = FinancialCalculator.RoundMoney(Math.Max(0m, roundedGrossSales - roundedReturns));

            // 3. Diğer İşletme Gelirleri & İşletme Giderleri (Virman ve Storno hariç)
            var incomeTypes = FinancialTransactionPolicy.CashIncomeTypes;
            var expenseTypes = FinancialTransactionPolicy.CashExpenseTypes;

            var otherIncomeQuery = context.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= startUtc
                            && t.Date < endUtc
                            && !t.IsReversed
                            && t.SalesOrderId == null
                            && incomeTypes.Contains(t.TransactionType)
                            && (t.SourceModule == null || (t.SourceModule != "Transfer" && t.SourceModule != "Storno")));

            decimal otherOperatingIncome = await otherIncomeQuery.AnyAsync(ct)
                ? (isNpgsql
                    ? await otherIncomeQuery.SumAsync(t => t.Amount, ct)
                    : (decimal)await otherIncomeQuery.SumAsync(t => (double)t.Amount, ct))
                : 0m;

            var opExpenseQuery = context.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= startUtc
                            && t.Date < endUtc
                            && !t.IsReversed
                            && t.SalesReturnId == null
                            && expenseTypes.Contains(t.TransactionType)
                            && (t.SourceModule == null || (t.SourceModule != "Transfer" && t.SourceModule != "Storno")));

            List<FinanceCategoryBreakdownDto> expenseCategories;
            if (isNpgsql)
            {
                var rawExp = await opExpenseQuery
                    .GroupBy(t => t.Category == null || t.Category == "" ? "Genel" : t.Category)
                    .Select(g => new
                    {
                        Category = g.Key,
                        TotalAmount = g.Sum(x => x.Amount),
                        Count = g.Count()
                    })
                    .OrderByDescending(x => x.TotalAmount)
                    .ToListAsync(ct);

                expenseCategories = rawExp
                    .Select(x => new FinanceCategoryBreakdownDto(
                        string.IsNullOrWhiteSpace(x.Category) ? "Genel" : x.Category,
                        FinancialCalculator.RoundMoney(x.TotalAmount),
                        x.Count))
                    .ToList();
            }
            else
            {
                var rawExp = await opExpenseQuery
                    .GroupBy(t => t.Category == null || t.Category == "" ? "Genel" : t.Category)
                    .Select(g => new { Category = g.Key, Total = g.Sum(x => (double)x.Amount), Count = g.Count() })
                    .ToListAsync(ct);
                expenseCategories = rawExp
                    .OrderByDescending(x => x.Total)
                    .Select(x => new FinanceCategoryBreakdownDto(
                        string.IsNullOrWhiteSpace(x.Category) ? "Genel" : x.Category,
                        FinancialCalculator.RoundMoney((decimal)x.Total),
                        x.Count))
                    .ToList();
            }

            var operatingExpensesTotal = FinancialCalculator.RoundMoney(expenseCategories.Sum(c => c.TotalAmount));
            var roundedOtherIncome = FinancialCalculator.RoundMoney(otherOperatingIncome);

            // 4. COGS & Kâr/Zarar (Sunucu tarafı ViewCosts maskesi!)
            decimal grossCogs = 0m, returnedCogs = 0m, netCogs = 0m, grossProfit = 0m, netProfit = 0m, grossMargin = 0m, netMargin = 0m;
            bool costMasked = !effectiveCanViewCost;

            if (effectiveCanViewCost)
            {
                var soldQtyByProduct = await context.SalesOrderItems.AsNoTracking()
                    .Where(i => i.SalesOrder.Date >= startUtc
                                && i.SalesOrder.Date < endUtc
                                && i.SalesOrder.Status != SalesOrderStatus.Cancelled
                                && i.SalesOrder.Status != SalesOrderStatus.Draft)
                    .GroupBy(i => i.ProductId)
                    .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                    .ToListAsync(ct);

                var returnedQtyByProduct = await context.SalesReturnItems.AsNoTracking()
                    .Where(i => i.SalesReturn.Date >= startUtc && i.SalesReturn.Date < endUtc)
                    .GroupBy(i => i.ProductId)
                    .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                    .ToListAsync(ct);

                var allProductIds = soldQtyByProduct.Select(x => x.ProductId)
                    .Concat(returnedQtyByProduct.Select(x => x.ProductId))
                    .Distinct()
                    .ToList();

                if (allProductIds.Count > 0)
                {
                    var costByProduct = await context.Products.AsNoTracking()
                        .Where(p => allProductIds.Contains(p.Id))
                        .Select(p => new { p.Id, UnitCost = p.AverageCost > 0m ? p.AverageCost : p.PurchasePrice })
                        .ToDictionaryAsync(p => p.Id, p => p.UnitCost, ct);

                    grossCogs = FinancialCalculator.RoundMoney(
                        soldQtyByProduct.Sum(x => x.Qty * costByProduct.GetValueOrDefault(x.ProductId, 0m)));
                    returnedCogs = FinancialCalculator.RoundMoney(
                        returnedQtyByProduct.Sum(x => x.Qty * costByProduct.GetValueOrDefault(x.ProductId, 0m)));
                    netCogs = FinancialCalculator.RoundMoney(Math.Max(0m, grossCogs - returnedCogs));
                }

                grossProfit = FinancialCalculator.RoundMoney(netSalesRevenue - netCogs);
                netProfit = FinancialCalculator.RoundMoney(grossProfit + roundedOtherIncome - operatingExpensesTotal);
                grossMargin = netSalesRevenue > 0m
                    ? FinancialCalculator.RoundMoney(grossProfit * 100m / netSalesRevenue)
                    : 0m;
                var totalTopLine = netSalesRevenue + roundedOtherIncome;
                netMargin = totalTopLine > 0m
                    ? FinancialCalculator.RoundMoney(netProfit * 100m / totalTopLine)
                    : 0m;
            }

            return Result.Success(new ProfitLossSummaryDto(
                startLocal,
                endLocal,
                roundedGrossSales,
                roundedReturns,
                netSalesRevenue,
                roundedOtherIncome,
                grossCogs,
                returnedCogs,
                netCogs,
                grossProfit,
                operatingExpensesTotal,
                netProfit,
                grossMargin,
                netMargin,
                costMasked,
                expenseCategories));
        }
        catch (Exception ex)
        {
            return Result.Failure<ProfitLossSummaryDto>($"Kâr/Zarar özeti hesaplanamadı: {ex.Message}");
        }
    }

    public async Task<Result<CashTransactionExportResultDto>> GetCashTransactionsForExportAsync(
        CashTransactionQueryFilter filter,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<CashTransactionExportResultDto>(auth.Error);
        }

        try
        {
            var todayLocal = DateTime.UtcNow.ToLocalTime().Date;
            var startLocal = (filter.LocalStartDate ?? todayLocal.AddDays(-29)).Date;
            var endLocal = (filter.LocalEndDate ?? todayLocal).Date;
            if (endLocal < startLocal)
                (startLocal, endLocal) = (endLocal, startLocal);

            if ((endLocal - startLocal).TotalDays > MaxExportDays)
                return Result.Failure<CashTransactionExportResultDto>(
                    $"Dışa aktarım tarih aralığı en fazla {MaxExportDays} gün olabilir.");

            var startUtc = DateTime.SpecifyKind(startLocal, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(endLocal.AddDays(1), DateTimeKind.Local).ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = context.Database.IsNpgsql();

            var query = context.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= startUtc && t.Date < endUtc);

            if (filter.AccountId.HasValue && filter.AccountId.Value > 0)
                query = query.Where(t => t.AccountId == filter.AccountId.Value);
            if (filter.TransactionType.HasValue)
                query = query.Where(t => t.TransactionType == filter.TransactionType.Value);
            if (filter.PaymentMethod.HasValue)
                query = query.Where(t => t.PaymentMethod == filter.PaymentMethod.Value);
            if (!string.IsNullOrWhiteSpace(filter.Category))
            {
                var cat = filter.Category.Trim();
                query = query.Where(t => t.Category == cat);
            }
            if (!filter.IncludeReversed)
                query = query.Where(t => !t.IsReversed);

            if (!string.IsNullOrWhiteSpace(filter.SearchText))
            {
                var term = filter.SearchText.Trim();
                if (isNpgsql)
                {
                    var pattern = $"%{term}%";
                    query = query.Where(t =>
                        EF.Functions.ILike(t.Description, pattern) ||
                        EF.Functions.ILike(t.Category, pattern) ||
                        EF.Functions.ILike(t.ReferenceNumber, pattern) ||
                        (t.Customer != null && EF.Functions.ILike(t.Customer.FullName, pattern)));
                }
                else
                {
                    var norm = term.ToLower();
                    query = query.Where(t =>
                        t.Description.ToLower().Contains(norm) ||
                        t.Category.ToLower().Contains(norm) ||
                        t.ReferenceNumber.ToLower().Contains(norm) ||
                        (t.Customer != null && t.Customer.FullName.ToLower().Contains(norm)));
                }
            }

            var totalCount = await query.CountAsync(ct);
            var rawRows = await query
                .OrderByDescending(t => t.Date)
                .ThenByDescending(t => t.Id)
                .Take(MaxExportRows)
                .Select(t => new
                {
                    t.Id,
                    t.Date,
                    t.Amount,
                    t.TransactionType,
                    t.PaymentMethod,
                    t.AccountId,
                    AccountName = t.Account != null ? t.Account.Name : "Ana Nakit Kasa",
                    t.Category,
                    t.Description,
                    t.ReferenceNumber,
                    t.SourceModule,
                    t.SourceEntityId,
                    t.CustomerId,
                    CustomerName = t.Customer != null ? t.Customer.FullName : string.Empty,
                    t.SalesOrderId,
                    t.SalesReturnId,
                    t.ReversalOfId,
                    t.IsReversed,
                    t.CreatedBy
                })
                .ToListAsync(ct);

            var items = rawRows
                .Select(r => new CashTransactionItemDto(
                    r.Id,
                    r.Date,
                    FinancialCalculator.RoundMoney(r.Amount),
                    r.TransactionType,
                    r.PaymentMethod,
                    FinancialTransactionPolicy.IsCashIncome(r.TransactionType),
                    string.Equals(r.SourceModule, "Transfer", StringComparison.OrdinalIgnoreCase),
                    r.AccountId,
                    r.AccountName,
                    string.IsNullOrWhiteSpace(r.Category) ? "Genel" : r.Category,
                    r.Description,
                    r.ReferenceNumber,
                    ResolveSourceModuleLabel(r.SourceModule, r.SalesOrderId, r.SalesReturnId, r.ReversalOfId),
                    r.SourceEntityId ?? r.SalesOrderId ?? r.SalesReturnId,
                    r.CustomerId,
                    r.CustomerName,
                    r.SalesOrderId,
                    r.SalesReturnId,
                    r.ReversalOfId,
                    r.IsReversed,
                    r.CreatedBy))
                .ToList();

            return Result.Success(new CashTransactionExportResultDto(
                startLocal,
                endLocal,
                items,
                totalCount,
                totalCount > MaxExportRows));
        }
        catch (Exception ex)
        {
            return Result.Failure<CashTransactionExportResultDto>($"Hareket dışa aktarımı hazırlanamadı: {ex.Message}");
        }
    }

    public async Task<Result<FinancePulseDto>> GetFinancePulseForDashboardAndAgendaAsync(
        int upcomingDays = 7,
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<FinancePulseDto>(auth.Error);
        }

        try
        {
            var safeDays = Math.Clamp(upcomingDays, 1, 31);
            var nowUtc = DateTime.UtcNow;
            var todayLocalDate = nowUtc.ToLocalTime().Date;
            var todayLocal = DateOnly.FromDateTime(todayLocalDate);
            var todayStartUtc = DateTime.SpecifyKind(todayLocalDate, DateTimeKind.Local).ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = context.Database.IsNpgsql();

            // 1. SQL aggregated account balances grouped by AccountType (Cash / Bank / Pos)
            var accounts = await context.FinancialAccounts.AsNoTracking()
                .Where(a => a.IsActive)
                .Select(a => new { a.Id, a.AccountType, a.OpeningBalance, a.IsDefault })
                .ToListAsync(ct);

            var allTimeSums = await AggregateByAccountAndTypeAsync(context.CashTransactions.AsNoTracking(), isNpgsql, ct);
            var defaultAccountId = accounts.FirstOrDefault(a => a.IsDefault)?.Id ?? accounts.FirstOrDefault()?.Id;

            var netByAccount = new Dictionary<int, decimal>();
            foreach (var row in allTimeSums)
            {
                var targetId = row.AccountId ?? defaultAccountId ?? 0;
                var delta = FinancialTransactionPolicy.IsCashIncome(row.TransactionType)
                    ? row.Total
                    : FinancialTransactionPolicy.IsCashExpense(row.TransactionType) ? -row.Total : 0m;
                netByAccount[targetId] = netByAccount.GetValueOrDefault(targetId, 0m) + delta;
            }

            decimal cashBalance = 0m, bankBalance = 0m, posBalance = 0m;
            foreach (var acc in accounts)
            {
                var bal = FinancialCalculator.RoundMoney(acc.OpeningBalance + netByAccount.GetValueOrDefault(acc.Id, 0m));
                if (string.Equals(acc.AccountType, "Bank", StringComparison.OrdinalIgnoreCase))
                    bankBalance += bal;
                else if (string.Equals(acc.AccountType, "Pos", StringComparison.OrdinalIgnoreCase))
                    posBalance += bal;
                else
                    cashBalance += bal;
            }
            var totalLiquid = FinancialCalculator.RoundMoney(cashBalance + bankBalance + posBalance);

            // 2. Unclosed recent days (last 7 days excluding today that had cash activity but no locked Z-report)
            var recentStartLocal = todayLocal.AddDays(-7);
            var recentEndLocal = todayLocal.AddDays(-1);
            var recentStartUtc = DateTime.SpecifyKind(recentStartLocal.ToDateTime(TimeOnly.MinValue), DateTimeKind.Local).ToUniversalTime();

            var recentTxHourBuckets = await context.CashTransactions.AsNoTracking()
                .Where(t => t.Date >= recentStartUtc && t.Date < todayStartUtc)
                .Select(t => new { t.Date.Year, t.Date.Month, t.Date.Day, t.Date.Hour })
                .Distinct()
                .ToListAsync(ct);

            var activeDays = new HashSet<DateOnly>();
            foreach (var b in recentTxHourBuckets)
            {
                var utcBucket = new DateTime(b.Year, b.Month, b.Day, b.Hour, 0, 0, DateTimeKind.Utc);
                var localDay = DateOnly.FromDateTime(utcBucket.ToLocalTime());
                if (localDay >= recentStartLocal && localDay <= recentEndLocal)
                    activeDays.Add(localDay);
            }

            var closedDays = (await context.CashDayClosings.AsNoTracking()
                .Where(c => c.IsLocked && c.ClosingDateLocal >= recentStartLocal && c.ClosingDateLocal <= recentEndLocal)
                .Select(c => c.ClosingDateLocal)
                .ToListAsync(ct)).ToHashSet();

            var unclosedRecentDaysCount = 0;
            foreach (var day in activeDays)
            {
                if (!closedDays.Contains(day))
                    unclosedRecentDaysCount++;
            }

            // 3. Upcoming & overdue recurring expenses (overdue first)
            var recResult = await GetRecurringExpensesAsync(activeOnly: true, ct);
            var horizonLocal = todayLocal.AddDays(safeDays);
            var upcomingRecurring = recResult.IsSuccess && recResult.Value is not null
                ? recResult.Value
                    .Where(r => !r.IsPostedThisMonth && r.NextDueDateLocal <= horizonLocal)
                    .OrderBy(r => r.NextDueDateLocal)
                    .ThenByDescending(r => r.Amount)
                    .Take(12)
                    .ToList()
                : new List<RecurringExpenseDto>();

            // 4. Overdue receivables (single source: Transactions)
            decimal overdueReceivables;
            if (isNpgsql)
            {
                overdueReceivables = await context.Transactions.AsNoTracking()
                    .Where(t => !t.IsReversed
                                && t.Type == TransactionType.Debt
                                && t.RemainingAmount > 0m
                                && (t.DueDateUtc ?? t.Date) < todayStartUtc)
                    .SumAsync(t => (decimal?)t.RemainingAmount, ct) ?? 0m;
            }
            else
            {
                var rawRec = await context.Transactions.AsNoTracking()
                    .Where(t => !t.IsReversed
                                && t.Type == TransactionType.Debt
                                && t.RemainingAmount > 0m
                                && (t.DueDateUtc ?? t.Date) < todayStartUtc)
                    .SumAsync(t => (double?)t.RemainingAmount, ct) ?? 0.0;
                overdueReceivables = (decimal)rawRec;
            }

            // 5. Overdue payables (single source: PurchaseInvoices + Supplier.PaymentTermDays)
            var openPayables = await context.PurchaseInvoices.AsNoTracking()
                .Where(pi => pi.PaymentStatus != PurchaseInvoicePaymentStatus.Paid && pi.RemainingAmount > 0m)
                .Select(pi => new
                {
                    pi.RemainingAmount,
                    InvoiceDate = pi.Date,
                    PaymentTermDays = pi.Supplier != null ? pi.Supplier.PaymentTermDays : 30
                })
                .ToListAsync(ct);

            decimal overduePayables = 0m;
            foreach (var p in openPayables)
            {
                var termDays = p.PaymentTermDays > 0 ? p.PaymentTermDays : 30;
                var dueLocal = DateOnly.FromDateTime(p.InvoiceDate.ToLocalTime()).AddDays(termDays);
                if (dueLocal < todayLocal)
                    overduePayables += FinancialCalculator.RoundMoney(p.RemainingAmount);
            }

            return Result.Success(new FinancePulseDto(
                FinancialCalculator.RoundMoney(cashBalance),
                FinancialCalculator.RoundMoney(bankBalance),
                FinancialCalculator.RoundMoney(posBalance),
                totalLiquid,
                unclosedRecentDaysCount,
                upcomingRecurring,
                FinancialCalculator.RoundMoney(overdueReceivables),
                FinancialCalculator.RoundMoney(overduePayables),
                nowUtc));
        }
        catch (Exception ex)
        {
            return Result.Failure<FinancePulseDto>($"Finans nabzı hesaplanamadı: {ex.Message}");
        }
    }

    private static async Task<Dictionary<CashTransactionType, decimal>> AggregateByTypeAsync(
        IQueryable<KamatekCrm.Shared.Models.CashTransaction> query,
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

    private static async Task<List<(int? AccountId, CashTransactionType TransactionType, decimal Total)>> AggregateByAccountAndTypeAsync(
        IQueryable<KamatekCrm.Shared.Models.CashTransaction> query,
        bool isNpgsql,
        CancellationToken ct)
    {
        if (isNpgsql)
        {
            var rows = await query
                .GroupBy(t => new { t.AccountId, t.TransactionType })
                .Select(g => new { g.Key.AccountId, g.Key.TransactionType, Total = g.Sum(x => x.Amount) })
                .ToListAsync(ct);
            return rows.Select(r => (r.AccountId, r.TransactionType, r.Total)).ToList();
        }

        var sqliteRows = await query
            .GroupBy(t => new { t.AccountId, t.TransactionType })
            .Select(g => new { g.Key.AccountId, g.Key.TransactionType, Total = g.Sum(x => (double)x.Amount) })
            .ToListAsync(ct);
        return sqliteRows.Select(r => (r.AccountId, r.TransactionType, FinancialCalculator.RoundMoney((decimal)r.Total))).ToList();
    }

    private static decimal SumSignedByPolicy(Dictionary<CashTransactionType, decimal> byType)
    {
        decimal net = 0m;
        foreach (var (type, amount) in byType)
        {
            if (FinancialTransactionPolicy.IsCashIncome(type))
                net += amount;
            else if (FinancialTransactionPolicy.IsCashExpense(type))
                net -= amount;
        }
        return FinancialCalculator.RoundMoney(net);
    }

    private static string ResolveSourceModuleLabel(string? sourceModule, int? salesOrderId, int? salesReturnId, int? reversalOfId)
    {
        if (!string.IsNullOrWhiteSpace(sourceModule)) return sourceModule;
        if (reversalOfId.HasValue) return "Storno";
        if (salesReturnId.HasValue) return "POS İade";
        if (salesOrderId.HasValue) return "POS Satış";
        return "Manuel";
    }

    private static bool IsNpgsql(AppDbContext context)
        => context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    // @anchor: wf1a-w10-daily-cashflow-radar-30d
    public async Task<Result<DailyCashFlowRadar30dDto>> GetDailyCashFlowRadar30dAsync(
        CancellationToken ct = default)
    {
        if (_authorization is not null)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return Result.Failure<DailyCashFlowRadar30dDto>(auth.Error);
        }

        try
        {
            var nowUtc = DateTime.UtcNow;
            var todayLocal = DateOnly.FromDateTime(nowUtc.ToLocalTime());
            var horizonLocal = todayLocal.AddDays(29);

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var accounts = await context.FinancialAccounts.AsNoTracking()
                .Where(a => a.IsActive)
                .ToListAsync(ct);
            var allTimeSums = await AggregateByAccountAndTypeAsync(context.CashTransactions.AsNoTracking(), isNpgsql, ct);
            var currentLiquid = FinancialCalculator.RoundMoney(accounts.Sum(a => a.OpeningBalance) + allTimeSums.Sum(r =>
                FinancialTransactionPolicy.IsCashIncome(r.TransactionType) ? r.Total
                : FinancialTransactionPolicy.IsCashExpense(r.TransactionType) ? -r.Total
                : 0m));

            var openReceivables = await context.Transactions.AsNoTracking()
                .Where(t => !t.IsReversed
                            && t.Type == TransactionType.Debt
                            && t.RemainingAmount > 0m
                            && t.CustomerId.HasValue)
                .Select(t => new
                {
                    CustomerId = t.CustomerId!.Value,
                    CustomerName = t.Customer != null ? t.Customer.FullName : $"Müşteri #{t.CustomerId}",
                    Phone = t.Customer != null ? t.Customer.PhoneNumber : null,
                    Email = t.Customer != null ? t.Customer.Email : null,
                    t.RemainingAmount,
                    DueUtc = t.DueDateUtc ?? t.Date,
                    t.InvoiceNo
                })
                .ToListAsync(ct);

            var openPayables = await context.PurchaseInvoices.AsNoTracking()
                .Where(pi => !pi.IsDeleted
                             && pi.PaymentStatus != PurchaseInvoicePaymentStatus.Paid
                             && pi.RemainingAmount > 0m)
                .Select(pi => new
                {
                    pi.SupplierId,
                    SupplierName = pi.Supplier != null ? pi.Supplier.CompanyName : $"Tedarikçi #{pi.SupplierId}",
                    Phone = pi.Supplier != null ? pi.Supplier.Phone : null,
                    Email = pi.Supplier != null ? pi.Supplier.Email : null,
                    pi.RemainingAmount,
                    InvoiceDate = pi.Date,
                    PaymentTermDays = pi.Supplier != null ? pi.Supplier.PaymentTermDays : 30,
                    pi.InvoiceNumber
                })
                .ToListAsync(ct);

            var recResult = await GetRecurringExpensesAsync(activeOnly: true, ct);
            var recurringList = recResult.IsSuccess && recResult.Value is not null
                ? recResult.Value.Where(r => !r.IsPostedThisMonth && r.NextDueDateLocal <= horizonLocal).ToList()
                : new List<RecurringExpenseDto>();

            var dailyInflow = new decimal[30];
            var dailyOutflow = new decimal[30];
            var dailyRecurring = new decimal[30];
            var dailyEvent = new string?[30];
            var overdueReceivables = new List<CashFlowActionableItemDto>();
            var overduePayables = new List<CashFlowActionableItemDto>();

            foreach (var r in openReceivables)
            {
                var dueLocal = DateOnly.FromDateTime(r.DueUtc.ToLocalTime());
                var amt = FinancialCalculator.RoundMoney(r.RemainingAmount);
                var offset = dueLocal.DayNumber - todayLocal.DayNumber;
                if (offset < 0)
                {
                    overdueReceivables.Add(new CashFlowActionableItemDto(
                        r.CustomerId, r.CustomerName, r.Phone, r.Email, amt, dueLocal, -offset, r.InvoiceNo));
                }
                else if (offset < 30)
                {
                    dailyInflow[offset] += amt;
                    dailyEvent[offset] ??= $"Tahsilat: {r.CustomerName}";
                }
            }

            foreach (var p in openPayables)
            {
                var termDays = p.PaymentTermDays > 0 ? p.PaymentTermDays : 30;
                var dueLocal = DateOnly.FromDateTime(p.InvoiceDate.ToLocalTime()).AddDays(termDays);
                var amt = FinancialCalculator.RoundMoney(p.RemainingAmount);
                var offset = dueLocal.DayNumber - todayLocal.DayNumber;
                if (offset < 0)
                {
                    overduePayables.Add(new CashFlowActionableItemDto(
                        p.SupplierId, p.SupplierName, p.Phone, p.Email, amt, dueLocal, -offset, p.InvoiceNumber));
                }
                else if (offset < 30)
                {
                    dailyOutflow[offset] += amt;
                    dailyEvent[offset] ??= $"Ödeme: {p.SupplierName}";
                }
            }

            foreach (var rec in recurringList)
            {
                var offset = Math.Clamp(rec.NextDueDateLocal.DayNumber - todayLocal.DayNumber, 0, 29);
                var amt = FinancialCalculator.RoundMoney(rec.Amount);
                dailyRecurring[offset] += amt;
                dailyEvent[offset] ??= $"Sabit Gider: {rec.Title}";
            }

            var days = new List<DailyCashFlowPointDto>(30);
            var running = currentLiquid;
            var lowestBalance = currentLiquid;
            var lowestDate = todayLocal;
            var negativeDays = 0;

            for (var i = 0; i < 30; i++)
            {
                var d = todayLocal.AddDays(i);
                var inflow = FinancialCalculator.RoundMoney(dailyInflow[i]);
                var outflow = FinancialCalculator.RoundMoney(dailyOutflow[i]);
                var recurring = FinancialCalculator.RoundMoney(dailyRecurring[i]);
                var net = FinancialCalculator.RoundMoney(inflow - outflow - recurring);
                running = FinancialCalculator.RoundMoney(running + net);
                var isNeg = running < 0m;
                if (isNeg) negativeDays++;
                if (i == 0 || running < lowestBalance)
                {
                    lowestBalance = running;
                    lowestDate = d;
                }
                days.Add(new DailyCashFlowPointDto(d, inflow, outflow, recurring, net, running, isNeg, dailyEvent[i]));
            }

            return Result.Success(new DailyCashFlowRadar30dDto(
                currentLiquid,
                lowestBalance,
                lowestDate,
                negativeDays,
                days,
                overdueReceivables.OrderByDescending(x => x.OverdueDays).ThenByDescending(x => x.Amount).Take(25).ToList(),
                overduePayables.OrderByDescending(x => x.OverdueDays).ThenByDescending(x => x.Amount).Take(25).ToList(),
                nowUtc));
        }
        catch (Exception ex)
        {
            return Result.Failure<DailyCashFlowRadar30dDto>($"30 günlük nakit akışı radarı hesaplanamadı: {ex.Message}");
        }
    }
}
