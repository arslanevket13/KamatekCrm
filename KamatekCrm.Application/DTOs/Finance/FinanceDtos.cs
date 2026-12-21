using System;
using System.Collections.Generic;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.DTOs.Finance;

public sealed record FinancialAccountSummaryDto(
    int Id,
    string Name,
    string AccountType,
    string Currency,
    decimal OpeningBalance,
    decimal CurrentBalance,
    bool IsDefault,
    bool IsActive);

public sealed record FinanceCategoryBreakdownDto(
    string Category,
    decimal TotalAmount,
    int TransactionCount);

public sealed record FinanceWorkspaceDto(
    DateTime LocalStartDate,
    DateTime LocalEndDate,
    IReadOnlyList<FinancialAccountSummaryDto> Accounts,
    decimal TotalLiquidity,
    decimal OpeningBalance,
    decimal CashIncomeTotal,
    decimal CardIncomeTotal,
    decimal BankTransferIncomeTotal,
    decimal TotalOperatingIncome,
    decimal TotalOperatingExpense,
    decimal NetPeriodCashFlow,
    decimal ClosingBalance,
    IReadOnlyList<FinanceCategoryBreakdownDto> TopExpenseCategories,
    bool CanViewCost);

public sealed record CashTransactionQueryFilter(
    DateTime? LocalStartDate = null,
    DateTime? LocalEndDate = null,
    int? AccountId = null,
    CashTransactionType? TransactionType = null,
    string? Category = null,
    string? SearchText = null,
    bool IncludeReversed = true,
    int Page = 1,
    int PageSize = 50,
    PaymentMethod? PaymentMethod = null);

public sealed record CashTransactionItemDto(
    int Id,
    DateTime DateUtc,
    decimal Amount,
    CashTransactionType TransactionType,
    PaymentMethod PaymentMethod,
    bool IsIncome,
    bool IsTransfer,
    int? AccountId,
    string AccountName,
    string Category,
    string Description,
    string ReferenceNumber,
    string SourceModule,
    int? SourceEntityId,
    int? CustomerId,
    string CustomerName,
    int? SalesOrderId,
    int? SalesReturnId,
    int? ReversalOfId,
    bool IsReversed,
    string CreatedBy)
{
    public DateTime DateLocal =>
        (DateUtc.Kind == DateTimeKind.Utc ? DateUtc : DateTime.SpecifyKind(DateUtc, DateTimeKind.Utc)).ToLocalTime();

    public bool CanReverse => !IsReversed && !ReversalOfId.HasValue;

    public bool CanNavigateToSource =>
        (CustomerId is > 0) ||
        (SalesOrderId is > 0) ||
        (SourceEntityId is > 0 && SourceModule is "Customer" or "Supplier" or "PurchaseOrder" or "SalesOrder" or "POS Satış" or "POS İade" or "ServiceJob");
}

public sealed record PagedCashTransactionsDto(
    IReadOnlyList<CashTransactionItemDto> Items,
    int TotalCount,
    int Page,
    int PageSize)
{
    public int TotalPages => PageSize > 0 ? Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize)) : 1;
}

public sealed record CreateManualCashTransactionRequest(
    bool IsIncome,
    int? AccountId,
    PaymentMethod PaymentMethod,
    decimal Amount,
    string Category,
    string Description,
    string? ReferenceNumber,
    string Actor,
    bool IsAdminOverride = false,
    string? OverrideReason = null);

public sealed record AccountTransferRequest(
    int SourceAccountId,
    int TargetAccountId,
    decimal Amount,
    string? Description,
    string Actor,
    bool IsAdminOverride = false,
    string? OverrideReason = null);

public sealed record AccountTransferResultDto(
    string ReferenceNumber,
    int OutTransactionId,
    int InTransactionId);

public sealed record CreateFinancialAccountRequest(
    string Name,
    string AccountType,
    string Currency,
    decimal OpeningBalance,
    bool IsDefault,
    string Actor);

// --- F2A: Gün Sonu Kasa Sayımı (Z-Raporu) ---
public sealed record CashDayClosingDto(
    int Id,
    DateOnly ClosingDateLocal,
    int? AccountId,
    string AccountName,
    decimal OpeningBalance,
    decimal ExpectedCash,
    decimal CountedCash,
    decimal Variance,
    decimal CardTotal,
    decimal BankTotal,
    decimal ExpenseTotal,
    string? Notes,
    bool IsLocked,
    string ClosedBy,
    DateTime ClosedAtUtc)
{
    public DateTime ClosedAtLocal =>
        (ClosedAtUtc.Kind == DateTimeKind.Utc ? ClosedAtUtc : DateTime.SpecifyKind(ClosedAtUtc, DateTimeKind.Utc)).ToLocalTime();
}

public sealed record CashDayClosingPreviewDto(
    DateOnly ClosingDateLocal,
    int? AccountId,
    string AccountName,
    decimal OpeningBalance,
    decimal ExpectedCash,
    decimal CardTotal,
    decimal BankTotal,
    decimal ExpenseTotal,
    bool IsAlreadyClosed,
    CashDayClosingDto? ExistingClosing);

public sealed record CloseCashDayRequest(
    DateOnly ClosingDateLocal,
    int? AccountId,
    decimal CountedCash,
    string? Notes,
    string Actor);

// --- F2A: Tekrarlayan Sabit Giderler ---
public sealed record RecurringExpenseDto(
    int Id,
    string Title,
    string Category,
    decimal Amount,
    int? AccountId,
    string AccountName,
    int DayOfMonth,
    DateTime? LastPostedDateUtc,
    bool IsActive,
    bool IsPostedThisMonth,
    DateOnly NextDueDateLocal);

public sealed record SaveRecurringExpenseRequest(
    int? Id,
    string Title,
    string Category,
    decimal Amount,
    int? AccountId,
    int DayOfMonth,
    string Actor);

// --- F2A: Birleşik Yaşlandırma & 30 Günlük Nakit Akışı ---
public sealed record AgingBucketsDto(
    decimal Overdue,
    decimal Due0To7Days,
    decimal Due8To30Days,
    decimal DueOver30Days,
    decimal Total);

public sealed record AgingPartySummaryDto(
    int PartyId,
    string PartyName,
    decimal OpenBalance,
    decimal OverdueAmount,
    int OpenCount);

public sealed record WeeklyCashFlowBucketDto(
    int WeekIndex,
    string Label,
    decimal ExpectedInflow,
    decimal ExpectedOutflow,
    decimal NetCashFlow);

public sealed record UnifiedAgingAndCashFlowDto(
    AgingBucketsDto CustomerReceivables,
    AgingBucketsDto SupplierPayables,
    IReadOnlyList<AgingPartySummaryDto> TopDebtorCustomers,
    IReadOnlyList<AgingPartySummaryDto> TopCreditorSuppliers,
    decimal CurrentLiquidBalance,
    decimal ExpectedReceivables30d,
    decimal ScheduledPayables30d,
    decimal UpcomingRecurringExpenses30d,
    decimal ProjectedNetCash30d,
    IReadOnlyList<WeeklyCashFlowBucketDto> WeeklyForecast);

// --- F2A: COGS Tabanlı Kâr/Zarar Özeti (ViewCosts Korumalı) ---
public sealed record ProfitLossSummaryDto(
    DateTime LocalStartDate,
    DateTime LocalEndDate,
    decimal GrossSalesRevenue,
    decimal SalesReturnsTotal,
    decimal NetSalesRevenue,
    decimal OtherOperatingIncome,
    decimal GrossCogs,
    decimal ReturnedCogs,
    decimal NetCogs,
    decimal GrossProfit,
    decimal OperatingExpensesTotal,
    decimal NetProfit,
    decimal GrossMarginPercent,
    decimal NetMarginPercent,
    bool CostMasked,
    IReadOnlyList<FinanceCategoryBreakdownDto> ExpenseCategories);

// --- F3A: PDF Rapor Modelleri, CSV Export & Dashboard/Ajanda Nabzı ---
public sealed record CashDayClosingZReportModel(
    CashDayClosingDto Closing,
    decimal CashIncomeTotal = 0m,
    decimal CashReturnTotal = 0m,
    string? GeneratedBy = null);

public sealed record CashLedgerReportModel(
    DateTime LocalStartDate,
    DateTime LocalEndDate,
    string AccountFilterLabel,
    decimal OpeningBalance,
    decimal TotalOperatingIncome,
    decimal TotalOperatingExpense,
    decimal NetPeriodCashFlow,
    decimal ClosingBalance,
    IReadOnlyList<CashTransactionItemDto> Transactions,
    bool IsTruncated = false,
    string? GeneratedBy = null);

public sealed record ProfitLossReportModel(
    ProfitLossSummaryDto Summary,
    string? GeneratedBy = null);

public sealed record CashTransactionExportResultDto(
    DateTime LocalStartDate,
    DateTime LocalEndDate,
    IReadOnlyList<CashTransactionItemDto> Rows,
    int TotalMatchingCount,
    bool IsTruncated);

public sealed record FinancePulseDto(
    decimal CashBalance,
    decimal BankBalance,
    decimal PosBalance,
    decimal TotalLiquidBalance,
    int UnclosedRecentDaysCount,
    IReadOnlyList<RecurringExpenseDto> UpcomingRecurringExpenses,
    decimal OverdueReceivables,
    decimal OverduePayables,
    DateTime GeneratedAtUtc);

// @anchor: wf1a-w10-daily-cashflow-radar-dto
public sealed record DailyCashFlowPointDto(
    DateOnly LocalDate,
    decimal ExpectedInflow,
    decimal ScheduledOutflow,
    decimal RecurringOutflow,
    decimal NetChange,
    decimal ProjectedBalance,
    bool IsNegative,
    string? KeyEventLabel = null);

public sealed record CashFlowActionableItemDto(
    int PartyId,
    string PartyName,
    string? Phone,
    string? Email,
    decimal Amount,
    DateOnly DueDateLocal,
    int OverdueDays,
    string? ReferenceNo = null);

public sealed record DailyCashFlowRadar30dDto(
    decimal CurrentLiquidBalance,
    decimal LowestProjectedBalance,
    DateOnly LowestBalanceDate,
    int NegativeDaysCount,
    IReadOnlyList<DailyCashFlowPointDto> Days,
    IReadOnlyList<CashFlowActionableItemDto> OverdueReceivables,
    IReadOnlyList<CashFlowActionableItemDto> OverduePayables,
    DateTime GeneratedAtUtc);
