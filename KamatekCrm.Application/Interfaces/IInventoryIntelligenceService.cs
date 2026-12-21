using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record SmartCycleCountSuggestionDto(
    int ProductId,
    string ProductName,
    string Sku,
    string AbcClass,
    int TargetCadenceDays,
    int DaysSinceLastCount,
    int CurrentStock,
    bool IsOverdue);

public sealed record SerialLifecycleEventDto(
    DateTime TimestampLocal,
    string Stage,
    string Title,
    string Detail,
    string EntityType,
    int EntityId);

public sealed record BundleItemInputDto(
    int ChildProductId,
    decimal Quantity);

public sealed record BundleItemViewDto(
    int Id,
    int ParentProductId,
    int ChildProductId,
    string ChildProductName,
    string ChildSku,
    decimal Quantity,
    bool IsActive);

// @anchor: su3a-u03-inventory-intelligence-interface
public interface IInventoryIntelligenceService
{
    Task<Result<IReadOnlyList<SmartCycleCountSuggestionDto>>> GetSmartCycleCountSuggestionsAsync(
        int take = 50,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<SerialLifecycleEventDto>>> TraceSerialOrLotLifecycleAsync(
        string serialOrLot,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<BundleItemViewDto>>> GetBundleRecipeAsync(
        int parentProductId,
        CancellationToken ct = default);

    Task<Result<int>> SaveBundleRecipeAsync(
        int parentProductId,
        IReadOnlyList<BundleItemInputDto> items,
        string actorName,
        CancellationToken ct = default);
}
