using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Finance;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// 500k ölçekli sunucu taraflı Finans & Kasa okuma servisi.
/// Sınırsız ToListAsync() içermez; yerel gün UTC dönüşümü ve SQL agregasyonu kullanır.
/// </summary>
public interface IFinanceReadService
{
    Task<Result<FinanceWorkspaceDto>> GetFinanceWorkspaceAsync(
        DateTime localStartDate,
        DateTime localEndDate,
        int? accountIdFilter = null,
        bool canViewCost = false,
        CancellationToken ct = default);

    Task<Result<PagedCashTransactionsDto>> GetPagedCashTransactionsAsync(
        CashTransactionQueryFilter filter,
        CancellationToken ct = default);

    Task<Result<CashDayClosingPreviewDto>> GetDayClosingPreviewAsync(
        DateTime localDate,
        int? accountId = null,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<CashDayClosingDto>>> GetRecentDayClosingsAsync(
        int take = 30,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<RecurringExpenseDto>>> GetRecurringExpensesAsync(
        bool activeOnly = true,
        CancellationToken ct = default);

    Task<Result<UnifiedAgingAndCashFlowDto>> GetUnifiedAgingAndCashFlowAsync(
        int forecastDays = 30,
        CancellationToken ct = default);

    Task<Result<ProfitLossSummaryDto>> GetProfitLossSummaryAsync(
        DateTime localStartDate,
        DateTime localEndDate,
        bool canViewCost,
        CancellationToken ct = default);

    Task<Result<CashTransactionExportResultDto>> GetCashTransactionsForExportAsync(
        CashTransactionQueryFilter filter,
        CancellationToken ct = default);

    Task<Result<FinancePulseDto>> GetFinancePulseForDashboardAndAgendaAsync(
        int upcomingDays = 7,
        CancellationToken ct = default);

    Task<Result<DailyCashFlowRadar30dDto>> GetDailyCashFlowRadar30dAsync(
        CancellationToken ct = default);
}
