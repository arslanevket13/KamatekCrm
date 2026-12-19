using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Pos;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// 500k ölçekli Direkt Satış (POS) sunucu taraflı okuma servisi.
/// Sınırsız ToListAsync() içermez; 3-stok (Fiziksel/Ayrılan/Satılabilir) ve ViewCosts maskesini sunucu tarafında uygular.
/// </summary>
public interface IPosReadService
{
    Task<Result<PosWorkspaceDto>> GetPosWorkspaceAsync(
        bool canViewCost,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<PosProductDto>>> SearchPosProductsAsync(
        int warehouseId,
        string? query,
        bool canViewCost,
        int take = 40,
        CancellationToken ct = default);

    Task<Result<PosProductDto?>> ResolveByBarcodeAsync(
        int warehouseId,
        string barcode,
        bool canViewCost,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<PosCustomerDto>>> SearchPosCustomersAsync(
        string? query,
        int take = 30,
        CancellationToken ct = default);

    Task<Result<PosCustomerCreditRiskDto>> GetCustomerCreditRiskAsync(
        int customerId,
        CancellationToken ct = default);

    Task<Result<PosDailyCashSummaryDto>> GetDailyCashSummaryAsync(
        DateTime? localDate = null,
        int? warehouseId = null,
        CancellationToken ct = default);
}
