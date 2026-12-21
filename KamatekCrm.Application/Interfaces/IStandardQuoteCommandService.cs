using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Quotes;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IStandardQuoteCommandService
{
    Task<Result<StandardQuoteSaveResult>> SaveAsync(
        SaveStandardQuoteCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteSaveResult>> UpdateDraftAsync(
        UpdateStandardQuoteCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteSaveResult>> DuplicateOrReviseAsync(
        DuplicateStandardQuoteCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteReservationResult>> ReserveStockAsync(
        ReserveStandardQuoteCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteReservationResult>> ReleaseReservationAsync(
        ReleaseStandardQuoteReservationCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<StandardQuoteConversionResult>> ConvertQuoteToSaleAsync(
        ConvertStandardQuoteToSaleCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<RecordQuoteCustodyDeliveryResult>> RecordCustodyDeliveryAsync(
        RecordQuoteCustodyDeliveryCommand command,
        CancellationToken cancellationToken = default);
    Task<Result<CreateShortageDraftPosResult>> CreateShortageDraftPosForQuoteAsync(
        int quoteId,
        string actor,
        CancellationToken cancellationToken = default);
    Task<Result<ApprovedQuoteCartPayloadDto>> GetApprovedQuoteCartPayloadAsync(
        int quoteId,
        CancellationToken cancellationToken = default);
}
