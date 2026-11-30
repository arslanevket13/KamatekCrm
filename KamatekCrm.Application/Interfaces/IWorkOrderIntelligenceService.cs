using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IWorkOrderIntelligenceService
{
    /// <summary>
    /// Müşterinin geçmiş iş emirlerini, açık bakiyesini ve aynı kategoride
    /// son 90 gün içinde servis/montaj yapılmışsa tekrar/garanti uyarısını döndürür.
    /// </summary>
    Task<Result<WorkOrderCustomerMemoryDto>> GetCustomerMemoryAsync(
        int customerId,
        IEnumerable<string> categories,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// İş emri için akıllı radar uyarı rozetlerini (Teknisyen atanmadı, 48s teklif bekliyor,
    /// 72s yanıt yok, Tahsilat bekliyor, SLA riskli, Takip zamanı geldi) değerlendirir.
    /// </summary>
    IReadOnlyList<WorkOrderAlertBadgeDto> EvaluateJobAlerts(ServiceJob job, DateTime? utcNow = null);

    /// <summary>
    /// Satır projeksiyonu (Kanban/Liste kartları) için akıllı radar uyarı rozetlerini değerlendirir.
    /// </summary>
    IReadOnlyList<WorkOrderAlertBadgeDto> EvaluateJobAlerts(ServiceJobRowDto row, DateTime? utcNow = null);

    /// <summary>
    /// İş emrinin canlı malzeme maliyeti, teklif tutarı, tahmini kâr, kâr marjı ve tahsilat özetini hesaplar.
    /// </summary>
    Task<Result<WorkOrderProfitabilityDto>> CalculateProfitabilityAsync(
        int serviceJobId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Verilen ürün ID'leri için rezervasyon düşülmüş canlı kullanılabilir stok haritasını döndürür.
    /// </summary>
    Task<Result<IReadOnlyDictionary<int, int>>> GetStockAvailabilityMapAsync(
        IEnumerable<int> productIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Kategoriye özel standart keşif kontrol listesi şablonunu döndürür.
    /// </summary>
    IReadOnlyList<DiscoveryChecklistItem> GetCategoryDiscoveryTemplates(string category);

    /// <summary>
    /// Mevcut stokla eşleştirilmiş hazır hızlı malzeme paketlerini döndürür.
    /// </summary>
    Task<Result<IReadOnlyList<QuickMaterialKitDto>>> GetQuickMaterialKitsAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// İş emri için paylaşılabilir temiz Türkçe WhatsApp durum/randevu mesajı üretir.
    /// </summary>
    string BuildWhatsAppSummaryText(ServiceJob job);

    /// <summary>
    /// Telefon numarası ve mesajdan tek tıkla açılabilir wa.me bağlantısı üretir.
    /// </summary>
    string BuildWhatsAppUrl(string? phoneNumber, string message);

    /// <summary>
    /// Global düzenlenebilir iş kategorilerini döndürür (tablo boşsa minimal genel varsayılanları tohumlar).
    /// </summary>
    Task<Result<IReadOnlyList<WorkCategoryDto>>> GetWorkCategoriesAsync(
        bool includeArchived = false,
        CancellationToken cancellationToken = default);

    Task<Result<WorkCategoryDto>> SaveWorkCategoryAsync(
        SaveWorkCategoryRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> ToggleArchiveWorkCategoryAsync(
        int categoryId,
        bool isActive,
        CancellationToken cancellationToken = default);

    Task<Result<QuickMaterialKitDto>> SaveMaterialKitAsync(
        SaveMaterialKitRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> DeleteMaterialKitAsync(
        int kitId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Önceliğe göre önerilen SLA saatini ve hedef tarihini hesaplar (kullanıcı tarafından düzenlenebilir).
    /// </summary>
    PrioritySlaSuggestionDto SuggestPrioritySchedule(JobPriority priority, DateTime? baseUtc = null);
}
