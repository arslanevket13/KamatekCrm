using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record QuoteCostDriftItemDto(
    int QuoteId,
    string QuoteNumber,
    int ProductId,
    string ProductName,
    decimal? QuotedUnitCost,
    decimal? LiveUnitCost,
    decimal? UnitSalePrice,
    decimal? CostIncreasePct,
    bool IsNegativeMarginRisk,
    bool CostMasked);

public sealed record QuoteCostDriftSummaryDto(
    int AffectedQuotesCount,
    int AffectedLinesCount,
    int ProjectedNegativeMarginCount,
    decimal? MaxCostIncreasePct,
    bool HasCostWarning,
    bool CostMasked,
    IReadOnlyList<QuoteCostDriftItemDto> Items);

// @anchor: su1a-u02-quote-cost-drift-interface
public interface IQuoteCostDriftService
{
    Task<Result<QuoteCostDriftSummaryDto>> GetOpenQuoteCostDriftAsync(
        int? quoteId = null,
        CancellationToken ct = default);
}
