using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record LastSalePriceHintDto(
    int ProductId,
    decimal LastUnitPrice,
    DateTime LastSaleDateLocal,
    string SourceReference);

public sealed record CrossSellSuggestionDto(
    int ProductId,
    string ProductName,
    string Sku,
    decimal SalePrice,
    int CoOccurrenceCount);

public sealed record CashierAnomalyRowDto(
    string CashierName,
    int SalesCount,
    int HighDiscountCount,
    int VoidOrCancelCount,
    int ReprintCount);

// @anchor: su2a-u01-smart-pos-intelligence-interface
public interface ISmartPosIntelligenceService
{
    Task<Result<LastSalePriceHintDto?>> GetLastSalePriceHintAsync(
        int customerId,
        int productId,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<CrossSellSuggestionDto>>> GetCrossSellSuggestionsAsync(
        IReadOnlyList<int> cartProductIds,
        int take = 5,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<CashierAnomalyRowDto>>> GetCashierAnomalySummaryAsync(
        DateTime? localStart = null,
        DateTime? localEnd = null,
        CancellationToken ct = default);
}
