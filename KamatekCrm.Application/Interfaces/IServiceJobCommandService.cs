using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IServiceJobCommandService
{
    Task<Result<ServiceJobSaveResult>> SaveAsync(
        ServiceJobSaveRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobStatusChangeResult>> ChangeStatusAsync(
        int jobId,
        JobStatus requestedStatus,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobStatusChangeResult>> ChangeRepairStatusAsync(
        int jobId,
        RepairStatus requestedStatus,
        string changedBy,
        string? note = null,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> AddJobNoteAsync(
        int jobId,
        string note,
        string performedBy,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> UpdateBenchCheckpointAsync(
        int jobId,
        string? benchLocation,
        string? checkpointNote,
        bool isPaused,
        string updatedBy,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> UpdateRepairMetadataAsync(
        int jobId,
        string? deviceProfileJson,
        string? accessories,
        string? physicalCondition,
        int? partWarrantyMonths,
        string? warrantyScopeNote,
        bool? isRepeatRepair,
        int? previousRelatedJobId,
        string updatedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobEvidence>> AddJobEvidenceAsync(
        int jobId,
        string kind,
        byte[] contentBytes,
        string originalFileName,
        int? width,
        int? height,
        string? notes,
        string capturedBy,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> DeleteJobEvidenceAsync(
        int evidenceId,
        string deletedBy,
        CancellationToken cancellationToken = default);

    Task<Result<bool>> UpdateFollowUpAndApprovalAsync(
        int jobId,
        DateTime? nextFollowUpUtc,
        string? followUpNote,
        bool? isCustomerApproved,
        string? blockReason,
        string updatedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> UpdateRepairDetailsAsync(
        RepairDetailsUpdateRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> RecordDiagnosisQuoteAsync(
        int jobId,
        string diagnosisSummary,
        decimal quotedPrice,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> RecordCustomerQuoteApprovalAsync(
        int jobId,
        decimal approvedAmount,
        string channel,
        string? note,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> ToggleBenchWorkSessionAsync(
        int jobId,
        bool startWork,
        string? pauseNote,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> StartBurnInTestAsync(
        int jobId,
        int durationHours,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJob>> ReturnOrAdjustJobPartAsync(
        int jobId,
        int serviceJobItemId,
        decimal returnQuantity,
        string reason,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobStatusChangeResult>> CompleteAsync(
        int jobId,
        decimal? laborCost,
        decimal? discountAmount,
        string? completionNote,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobQuoteConversionResult>> ConvertToQuoteAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Keşif kaydını günceller veya oluşturur: teknik rapor, önerilen çözüm, tahmini
    /// işçilik, teknisyen, tahmini malzemeler, ziyaretler ve fotoğraflar tek transaction'da
    /// kaydedilir. Keşif aşamasında (dönüştürmeden önce) çağrılır.
    /// </summary>
    Task<Result<DiscoverySaveResult>> SaveDiscoveryAsync(
        SaveDiscoveryRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Keşfi tamamlar: keşif raporunun yeterli olduğunu doğrular (teknik notlar ve en az
    /// bir malzeme veya ziyaret) ve iş emrini DiscoveryCompleted durumuna alır.
    /// Yalnızca keşif aşamalarından geçerlidir.
    /// </summary>
    Task<Result<ServiceJobStatusChangeResult>> CompleteDiscoveryAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Teklif kalemlerini ve şartlarını (malzeme, miktar, birim fiyat, iskonto, KDV,
    /// işçilik, nakliye, açıklama, garanti, teslim süresi, ödeme şartları) günceller.
    /// </summary>
    Task<Result<WorkOrderQuotationResult>> UpdateQuotationAsync(
        UpdateWorkOrderQuotationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Teklifi müşteriye gönderilmiş olarak işaretler (Draft → Sent): gönderim zamanı
    /// saklanır ve iş tarihçesine yazılır. Zaten gönderilmiş teklifte idempotent başarı döner;
    /// kabul/red/iptal edilmiş teklif gönderilemez.
    /// </summary>
    Task<Result<WorkOrderQuotationResult>> SendQuotationAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<WorkOrderQuotationResult>> AcceptQuotationAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default);

    Task<Result<WorkOrderQuotationResult>> RejectQuotationAsync(
        int quotationId,
        string? reason,
        string changedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Teklifin yeni bir revizyonunu oluşturur: başlık ve kalemler kopyalanır,
    /// revizyon Taslak durumunda başlar. Kabul edilmiş/reddedilmiş teklifler
    /// doğrudan düzenlenemez; değişiklik için revizyon oluşturulmalıdır.
    /// </summary>
    Task<Result<QuotationRevisionResult>> CreateRevisionAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Montajı planlar: iş emri montaj aşamasına alınır, teklif kalemleri
    /// montaj malzemelerine kopyalanır. Yalnızca kabul edilmiş teklifler için çalışır.
    /// </summary>
    Task<Result<ServiceJobStatusChangeResult>> PlanInstallationAsync(
        PlanInstallationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Montaj emrini günceller: başlık bilgileri (teknisyen, tarih, not, işçilik saati),
    /// malzemeler ve görevler diff tabanlı tek transaction'da kaydedilir. ProductId'li
    /// malzemeler stok rezervasyonuyla senkronize edilir (çekme akışı montaj tamamlanınca
    /// stoktan düşer). Montaj planlanmadan önce çağrılamaz.
    /// </summary>
    Task<Result<InstallationSaveResult>> SaveInstallationAsync(
        SaveInstallationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Montajı tamamlar: tamamlanma tarihi, teknisyen, teslim notu, işçilik saati ve müşteri
    /// imzası saklanır; stok tüketimi ve müşteri aktivitesi burada yürütülür. Doğrulama:
    /// montaj emri mevcut olmalı, en az bir malzeme girilmiş olmalı ve işçilik saati &gt; 0 olmalı.
    /// </summary>
    Task<Result<ServiceJobStatusChangeResult>> CompleteInstallationAsync(
        CompleteInstallationRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// İşi teslim eder (Paket 7): teslim tarihi, teslim eden, teslim notu, müşteri imzası ve
    /// ödeme bilgileri (durum, yöntem, tahsilat, fatura no) kaydedilir; iş Delivered durumuna
    /// alınır. Doğrulama: durum geçişi (InstallationCompleted → Delivered) ve ödeme tutarlılığı
    /// (kısmi/ödenmiş durumda tahsilat tutarı &gt; 0, ödenmemiş durumda 0 olmalı).
    /// İş zaten teslim edilmişse yalnızca teslim/ödeme kaydı güncellenir.
    /// </summary>
    Task<Result<ServiceJobStatusChangeResult>> CompleteDeliveryAsync(
        CompleteDeliveryRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<ServiceJobDeleteResult>> DeleteAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Yönetici gündemindeki iş emri SLA/randevu kaydını kalıcı olarak erteler ve tarihçeye işler.
    /// </summary>
    Task<Result> SnoozeAgendaItemAsync(
        int jobId,
        DateTime newTargetDateUtc,
        bool isSlaItem,
        string changedBy,
        string reason,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Yönetici gündemindeki iş emri öğesini incelendi olarak iş emri tarihçesine kalıcı kaydeder.
    /// </summary>
    Task<Result> MarkAgendaItemSeenAsync(
        int jobId,
        string changedBy,
        string? note = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// İş emrinin akıllı alanlarını (alt görevler, keşif kontrol listesi, sonraki takip tarihi ve notu)
    /// tek transaction içinde günceller; takip tarihi ayarlandığında ilgili Müşteri Etkileşimi
    /// kaydını da otomatik senkronize eder.
    /// </summary>
    Task<Result> SaveSmartWorkOrderFieldsAsync(
        SaveSmartWorkOrderFieldsRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Bağımsız Arıza / Cihaz Kabul (FaultTicket) kaydını tek atomik transaction içinde oluşturur:
    /// cihaz varlığı tekilleştirme, tekrar-arıza/garanti kontrolü, kanıt kaydı, tarihçe ve müşteri aktivitesi.
    /// </summary>
    Task<Result<RepairIntakeResult>> CreateRepairIntakeAsync(
        RepairIntakeRequest request,
        CancellationToken ct = default);

    /// <summary>
    /// Seri numarası veya (müşteri + marka/model) üzerinden 90 günlük tekrar-arıza / aktif garanti kontrolü yapar.
    /// </summary>
    Task<Result<RepairRepeatCheckResult?>> FindRepeatRepairAsync(
        int customerId,
        string? serialNumber,
        string? deviceBrand,
        string? deviceModel,
        CancellationToken ct = default);

    /// <summary>
    /// Belirtilen müşterinin kayıtlı cihaz varlıklarını okur.
    /// </summary>
    Task<Result<IReadOnlyList<CustomerAsset>>> GetCustomerAssetsAsync(
        int customerId,
        CancellationToken ct = default);

    /// <summary>
    /// W01: İş emrindeki eksik malzemeler için (stok ve açık PO düşüldükten sonra)
    /// tercih edilen tedarikçiye göre gruplu taslak satın alma siparişi oluşturur.
    /// </summary>
    Task<Result<JobShortageDraftPosResult>> CreateShortageDraftPosForJobAsync(
        int serviceJobId,
        string actorName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// W04: İş emri kapanış tahsilat özetini salt-okunur (AsNoTracking) döner; stok düşümüne dokunmaz.
    /// </summary>
    Task<Result<JobCompletionCollectionSummaryDto>> GetJobCompletionCollectionSummaryAsync(
        int serviceJobId,
        CancellationToken cancellationToken = default);
}
