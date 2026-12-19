using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Finance;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Append-only Finans & Kasa komut servisi.
/// Fiziksel silme (Remove) yoktur; düzeltmeler gerekçeli storno (ters kayıt) ile yapılır.
/// </summary>
public interface IFinanceCommandService
{
    Task<Result<int>> AddManualTransactionAsync(
        CreateManualCashTransactionRequest request,
        CancellationToken ct = default);

    Task<Result<AccountTransferResultDto>> TransferBetweenAccountsAsync(
        AccountTransferRequest request,
        CancellationToken ct = default);

    Task<Result<int>> ReverseCashTransactionAsync(
        int transactionId,
        string reason,
        string actor,
        bool isAdminOverride = false,
        string? overrideReason = null,
        CancellationToken ct = default);

    Task<Result<int>> CreateFinancialAccountAsync(
        CreateFinancialAccountRequest request,
        CancellationToken ct = default);

    Task<Result<CashDayClosingDto>> CloseCashDayAsync(
        CloseCashDayRequest request,
        CancellationToken ct = default);

    Task<Result<int>> SaveRecurringExpenseAsync(
        SaveRecurringExpenseRequest request,
        CancellationToken ct = default);

    Task<Result<bool>> ToggleRecurringExpenseActiveAsync(
        int id,
        bool isActive,
        string actor,
        CancellationToken ct = default);

    Task<Result<int>> PostRecurringExpenseAsync(
        int recurringExpenseId,
        DateTime? targetLocalMonth,
        string actor,
        bool isAdminOverride = false,
        string? overrideReason = null,
        CancellationToken ct = default);
}
