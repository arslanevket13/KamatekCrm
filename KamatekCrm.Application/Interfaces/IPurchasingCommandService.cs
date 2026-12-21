using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Transactions;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IPurchasingCommandService
{
    Task<Result<PurchaseCommandResult>> CreatePurchaseAsync(CreatePurchaseCommand command, CancellationToken cancellationToken = default);
    Task<Result<PurchaseCommandResult>> ReceivePurchaseAsync(ReceivePurchaseCommand command, CancellationToken cancellationToken = default);
    Task<Result<PurchaseCommandResult>> ReceivePurchasePartialAsync(PartialReceiptRequest request, CancellationToken cancellationToken = default);
    Task<Result> CancelPurchaseAsync(CancelPurchaseCommand command, CancellationToken cancellationToken = default);
    Task<Result<ReturnablePurchaseDto>> GetReturnablePurchaseAsync(int purchaseOrderId, CancellationToken cancellationToken = default);
    Task<Result<ReturnTransactionResult>> ReturnPurchaseAsync(ReturnPurchaseCommand command, CancellationToken cancellationToken = default);
    Task<Result<long>> RecordSupplierPaymentAsync(RecordSupplierPaymentCommand command, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<SupplierLedgerEntryDto>>> GetSupplierLedgerAsync(int supplierId, int take = 100, CancellationToken cancellationToken = default);
    Task<Result<SupplierAgingSummaryDto>> GetSupplierAgingSummaryAsync(int supplierId, CancellationToken cancellationToken = default);
    Task<Result<long>> ReverseSupplierTransactionAsync(long transactionId, string reason, string actor, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<UpcomingSupplierDueDto>>> GetUpcomingSupplierDuesAsync(int daysAhead = 14, int take = 50, CancellationToken cancellationToken = default);
    Task<Result<PurchaseOrderDocumentDto>> SavePurchaseOrderDocumentAsync(SavePurchaseOrderDocumentCommand command, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<PurchaseOrderDocumentDto>>> GetPurchaseOrderDocumentsAsync(int purchaseOrderId, CancellationToken cancellationToken = default);
    Task<Result> PromoteWaitingJobToReadyAsync(int serviceJobId, string actorName, CancellationToken cancellationToken = default);
    Task<Result<int>> ApplyBulkSalePriceUpdatesAsync(IReadOnlyList<SalePriceUpdateItem> updates, string actorName, CancellationToken cancellationToken = default);
}
