using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public enum LedgerAllocationMode
{
    AutoFifo = 0,
    ManualSelection = 1
}

public sealed record InstallmentScheduleInput(
    DateTime DueDateUtc,
    decimal Amount,
    string? Note = null);

public sealed class CreateDebtRequest
{
    public int CustomerId { get; init; }
    public decimal TotalAmount { get; init; }
    public DateTime DueDateUtc { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? ReferenceNo { get; init; }
    public int? ServiceJobId { get; init; }
    public int? SalesOrderId { get; init; }
    public long? ReceiptDocumentId { get; init; }
    public int InstallmentCount { get; init; } = 1;
    public decimal DownPaymentAmount { get; init; }
    public string DownPaymentMethodCode { get; init; } = "Cash";
    public IReadOnlyList<InstallmentScheduleInput>? CustomInstallments { get; init; }
    public string PerformedBy { get; init; } = string.Empty;
}

public sealed class CollectionLineInput
{
    public string PaymentMethodCode { get; init; } = "Cash";
    public decimal Amount { get; init; }
    public string? ReferenceNo { get; init; }
    public string? InstrumentDocumentNumber { get; init; }
    public string? BankName { get; init; }
    public string? BranchName { get; init; }
    public string? DrawerName { get; init; }
    public DateTime? InstrumentDueDateUtc { get; init; }
    public long? ReceiptDocumentId { get; init; }
}

public sealed record DebtAllocationInput(
    int DebtTransactionId,
    decimal Amount);

public sealed class RecordCollectionRequest
{
    public int CustomerId { get; init; }
    public IReadOnlyList<CollectionLineInput> Lines { get; init; } = Array.Empty<CollectionLineInput>();
    public LedgerAllocationMode AllocationMode { get; init; } = LedgerAllocationMode.AutoFifo;
    public IReadOnlyList<DebtAllocationInput>? ManualAllocations { get; init; }
    public decimal SettlementDiscountAmount { get; init; }
    public string? Description { get; init; }
    public long? ReceiptDocumentId { get; init; }
    public string PerformedBy { get; init; } = string.Empty;
}

public sealed record CollectionResultDto(
    IReadOnlyList<int> CreatedPaymentTransactionIds,
    IReadOnlyList<long> CreatedInstrumentIds,
    decimal TotalCollected,
    decimal TotalAllocated,
    decimal DiscountApplied,
    decimal AdvanceCreditCreated);

public sealed record OpenDebtSummaryDto(
    int TransactionId,
    string Description,
    string? ReferenceNo,
    DateTime DateUtc,
    DateTime DueDateUtc,
    decimal OriginalAmount,
    decimal RemainingAmount,
    int OverdueDays,
    int? ServiceJobId,
    int? InstallmentIndex,
    int? InstallmentCount);

public sealed record CustomerInstrumentDto(
    long Id,
    int CustomerId,
    int? LinkedTransactionId,
    string InstrumentType,
    string InstrumentTypeDisplay,
    string DocumentNumber,
    string? BankName,
    string? BranchName,
    string? DrawerName,
    decimal Amount,
    DateTime IssueDateUtc,
    DateTime DueDateUtc,
    string Status,
    string StatusDisplay,
    string? StatusNote,
    int? ClearedCashTransactionId,
    long? ReceiptDocumentId);

public sealed record CustomerLedgerSummaryDto(
    decimal OpenReceivableBalance,
    decimal PortfolioInstrumentTotal,
    decimal TotalRiskExposure,
    decimal AdvanceCreditBalance,
    decimal NotDueYetAmount,
    decimal Overdue0To30Amount,
    decimal Overdue31To60Amount,
    decimal Overdue61To90Amount,
    decimal Overdue90PlusAmount,
    DateTime? LastPaymentDateUtc,
    IReadOnlyList<OpenDebtSummaryDto> OpenDebts,
    IReadOnlyList<CustomerInstrumentDto> ActiveInstruments);

public interface ICustomerLedgerService
{
    Task<Result<IReadOnlyList<int>>> AddDebtOrInstallmentPlanAsync(
        CreateDebtRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CollectionResultDto>> RecordCollectionAsync(
        RecordCollectionRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerInstrumentDto>> TransitionInstrumentStatusAsync(
        long instrumentId,
        string newStatus,
        string? note,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<int>> ReverseTransactionAsync(
        int transactionId,
        string reason,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<CustomerLedgerSummaryDto>> GetCustomerLedgerSummaryAsync(
        int customerId,
        CancellationToken cancellationToken = default);
}
