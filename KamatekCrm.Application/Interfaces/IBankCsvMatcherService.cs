using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record BankCsvPreviewRowDto(
    int RowIndex,
    string RowHashSha256,
    DateTime TransactionDateLocal,
    decimal Amount,
    string Description,
    bool AlreadyImported,
    string MatchType,
    int? MatchedEntityId,
    string? MatchedLabel);

public sealed record BankCsvPreviewResultDto(
    string FileName,
    string FileHashSha256,
    int TotalRows,
    int ExactCount,
    int ProbableCount,
    int AlreadyImportedCount,
    IReadOnlyList<BankCsvPreviewRowDto> Rows);

public sealed record ApplyBankMatchLineRequest(
    string RowHashSha256,
    DateTime TransactionDateLocal,
    decimal Amount,
    string Description,
    string MatchType,
    int? MatchedEntityId);

public sealed record ApplyBankMatchesRequest(
    int BankAccountId,
    string FileName,
    string FileHashSha256,
    IReadOnlyList<ApplyBankMatchLineRequest> SelectedRows);

public sealed record RecurringExpenseDriftDto(
    int ExpenseId,
    string Title,
    string Category,
    decimal CurrentMonthAmount,
    decimal ThreeMonthAverage,
    decimal DriftPercent,
    bool IsDriftWarning,
    bool CostMasked);

public sealed record DailyBreakEvenStatusDto(
    DateTime LocalDate,
    decimal NetRevenueToday,
    decimal? DailyFixedCostTarget,
    decimal? AvgGrossMarginPct,
    decimal? BreakEvenRevenueRequired,
    decimal? ProgressPercent,
    bool IsBreakEvenReached,
    bool CostMasked);

// @anchor: su3a-u07-bank-csv-matcher-interface
public interface IBankCsvMatcherService
{
    Task<Result<BankCsvPreviewResultDto>> PreviewBankCsvAsync(
        string filePath,
        int bankAccountId,
        CancellationToken ct = default);

    Task<Result<int>> ApplyMatchedBankRowsAsync(
        ApplyBankMatchesRequest request,
        string actorName,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<RecurringExpenseDriftDto>>> GetRecurringExpenseDriftAsync(
        CancellationToken ct = default);

    Task<Result<DailyBreakEvenStatusDto>> GetDailyBreakEvenStatusAsync(
        DateTime? localDate = null,
        CancellationToken ct = default);

    Task<Result<string>> ExportMonthEndAccountantZipAsync(
        int year,
        int month,
        string outputPath,
        string actorName,
        CancellationToken ct = default);
}
