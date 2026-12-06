using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record PlanningQueueItemDto(
    int ServiceJobId,
    string CustomerName,
    string Description,
    string QuotationNumber,
    decimal ApprovedAmount,
    DateTime ApprovedAtUtc,
    bool HasStockShortage,
    string StockShortageSummary,
    DateTime? ScheduledDateUtc,
    string? AssignedTechnician);

public sealed record ChaosActionResult(
    int ServiceJobId,
    string ActionCode,
    string NewStatusDisplay,
    DateTime? UpdatedScheduledDateUtc,
    string Summary);

public sealed record BlockJobRequest(
    int ServiceJobId,
    string BlockedStateCode,
    string BlockReason,
    int NextOwnerUserId,
    DateTime NextFollowUpUtc,
    string ActorUsername,
    int? BlockedSupplierId = null,
    int? BlockedProductId = null);

public sealed record PartialCancellationRequest(
    int ServiceJobId,
    decimal CompletedWorkBillableAmount,
    string Reason,
    string ActorUsername,
    bool ReleaseUnusedReservedStock = true);

public sealed record QuoteRevisionResultDto(
    int NewQuoteId,
    int ParentQuoteId,
    int RevisionNumber,
    string QuoteNumber,
    decimal PreviousGrandTotal,
    decimal NewGrandTotal,
    string DiffSummary);

/// <summary>
/// Planlama kuyruğu (onaylı teklifler), tek tıkla saha kaos yönetimi ve
/// malzeme kabulünde bekleyen montajları otomatik "Montaja Hazır"a çekme servisi.
/// </summary>
public interface IFieldChaosService
{
    /// <summary>
    /// Onaylanmış teklifleri otomatik olarak "Planlama Kuyruğu"na getirir ve stok eksiklerini hesaplar.
    /// </summary>
    Task<Result<IReadOnlyList<PlanningQueueItemDto>>> GetApprovedPlanningQueueAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Müşteri Evde Yok / Ertele — slotu taşır, zaman çizelgesine yazar ve olay yayınlar.</summary>
    Task<Result<ChaosActionResult>> ReportCustomerAbsentAndRescheduleAsync(
        int jobId,
        DateTime newScheduledDateUtc,
        string actor,
        string? note = null,
        CancellationToken cancellationToken = default);

    /// <summary>Eksik/Yanlış Malzeme Bildir — işi Parça Bekleniyor durumuna çeker, timeline + olay yayınlar.</summary>
    Task<Result<ChaosActionResult>> ReportMissingOrWrongMaterialAsync(
        int jobId,
        string materialDetail,
        string actor,
        CancellationToken cancellationToken = default);

    /// <summary>Müşteri Caydı (İptal) — işi iptal eder, takvim slotunu serbest bırakır, timeline + olay yayınlar.</summary>
    Task<Result<ChaosActionResult>> ReportCustomerCancelledAsync(
        int jobId,
        string reason,
        string actor,
        CancellationToken cancellationToken = default);

    /// <summary>Ekibe Devret — işi başka teknisyen/ekibe devreder, timeline + WorkOrderHandoverEvent yayınlar.</summary>
    Task<Result<ChaosActionResult>> ReassignToTeamAsync(
        int jobId,
        int targetTechnicianId,
        string actor,
        string? reason = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Barkodlu malzeme kabulünde (StockReceivedEvent) stoğu tamamlanan "Parça Bekleniyor"
    /// montajlarını otomatik olarak "Montaja Hazır (InstallationPlanned)" durumuna çeker.
    /// </summary>
    Task<Result<IReadOnlyList<int>>> PromoteReadyInstallationsOnStockReceivedAsync(
        int productId,
        int receivedQuantity,
        string actor,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Yapısal blokaj/istisna durumu atar (Blokeli: Tedarikçi Bekleniyor, Müşteri Revizyon İstedi,
    /// Erişim Sağlanamadı, Kısmi İptal / Tasfiye). Sahipsiz iş kalmaması için NextOwnerUserId ve NextFollowUpUtc zorunludur.
    /// </summary>
    Task<Result<ChaosActionResult>> SetBlockingStateAsync(
        BlockJobRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Mevcut Quote kaydını ezmeden yeni revizyon (v1 -> v2) oluşturur ve fiyat/kalem fark özetini döner.
    /// </summary>
    Task<Result<QuoteRevisionResultDto>> CreateQuoteRevisionAsync(
        int sourceQuoteId,
        string actorUsername,
        string? revisionNote = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Kısmi İptal / Tasfiye: tamamlanan keşif/kısmi işi faturalandırır ve kullanılmayan stok rezervasyonlarını
    /// tek ExecuteInTransactionAsync işlemi içinde serbest bırakır.
    /// </summary>
    Task<Result<ChaosActionResult>> PartialCancelAndSettleAsync(
        PartialCancellationRequest request,
        CancellationToken cancellationToken = default);
}
