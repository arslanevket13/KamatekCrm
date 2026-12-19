using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Pos;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Çoklu-PC uyumlu kalıcı POS sepet askıya alma (park) servisi.
/// Park işlemi stok kilitlemez; geri çağırma anında canlı 3-stok ve fiyat/maliyet maskesi tazelenir.
/// </summary>
public interface IPosCartParkService
{
    Task<Result<IReadOnlyList<ParkedPosCartSummaryDto>>> GetParkedCartsAsync(
        int? warehouseId = null,
        CancellationToken ct = default);

    Task<Result<ParkedPosCartSummaryDto>> ParkCartAsync(
        ParkPosCartRequest request,
        CancellationToken ct = default);

    Task<Result<RestoredPosCartDto>> RestoreAndRemoveParkedCartAsync(
        int parkedCartId,
        bool canViewCost,
        CancellationToken ct = default);

    Task<Result<bool>> DeleteParkedCartAsync(
        int parkedCartId,
        CancellationToken ct = default);
}
