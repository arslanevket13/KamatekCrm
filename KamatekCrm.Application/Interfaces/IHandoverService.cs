using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record HandoverRequest(
    int FromUserId,
    int ToUserId,
    string Reason,
    string ActorUsername,
    int? SecondaryToUserId = null);

public sealed record HandoverSummaryDto(
    int FromUserId,
    string FromUserName,
    int ToUserId,
    string ToUserName,
    int TransferredServiceJobs,
    int TransferredInteractions,
    int TransferredInstallations,
    string Reason,
    IReadOnlyList<string>? ConflictWarnings = null);

/// <summary>
/// Personel izin/istifa durumunda tüm açık talep, keşif, teklif/iş emri ve montajları
/// geçmişi bozmadan 1-2 aktif personele çakışma uyarılarıyla toplu devreden servis.
/// </summary>
public interface IHandoverService
{
    Task<Result<HandoverSummaryDto>> GetOpenWorkloadPreviewAsync(
        int fromUserId,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<string>>> GetConflictWarningsAsync(
        int fromUserId,
        int primaryToUserId,
        int? secondaryToUserId = null,
        CancellationToken cancellationToken = default);

    Task<Result<HandoverSummaryDto>> ExecuteHandoverAsync(
        HandoverRequest request,
        CancellationToken cancellationToken = default);
}
