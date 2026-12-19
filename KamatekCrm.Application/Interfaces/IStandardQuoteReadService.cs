using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Quotes;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IStandardQuoteReadService
{
    Task<Result<StandardQuoteWorkspaceDto>> GetWorkspaceAsync(
        int? selectedCustomerId = null,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<StandardQuoteCustomerDto>>> SearchCustomersAsync(
        string? searchText,
        int take = 30,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<StandardQuoteProductDto>>> SearchProductsAsync(
        string searchText,
        int take = 20,
        int? warehouseId = null,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuotePagedResultDto>> GetPagedQuotesAsync(
        string? searchText = null,
        QuoteStatus? statusFilter = null,
        QuoteFulfillmentStatus? fulfillmentFilter = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteDocumentDto>> GetDocumentAsync(
        int quoteId,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<CustomerLastProductPriceDto>>> GetLastCustomerProductPricesAsync(
        int customerId,
        IReadOnlyCollection<int> productIds,
        CancellationToken cancellationToken = default);
    Task<Result<CustomerCreditRiskSummaryDto>> GetCustomerCreditRiskSummaryAsync(
        int customerId,
        CancellationToken cancellationToken = default);
    Task<Result<CustodyQueuePagedResultDto>> GetCustodyQueueAsync(
        string? searchText = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<StandardQuoteProductDto>>> ResolveProductsByCodesAsync(
        IReadOnlyCollection<string> codes,
        int? warehouseId = null,
        CancellationToken cancellationToken = default);
    Task<Result<MaterialQuoteAlertsSummaryDto>> GetReservationAndCustodyAlertsAsync(
        int expiringWithinHours = 48,
        int custodyMinDays = 7,
        int take = 20,
        CancellationToken cancellationToken = default);
}
