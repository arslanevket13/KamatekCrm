using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface ISupplier360Service
{
    Task<Result<IReadOnlyList<SupplierContactDto>>> GetContactsAsync(int supplierId, CancellationToken cancellationToken = default);
    Task<Result<SupplierContactDto>> SaveContactAsync(SupplierContactRequest request, CancellationToken cancellationToken = default);
    Task<Result> SoftDeleteContactAsync(int contactId, CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierDocumentDto>>> GetDocumentsAsync(int supplierId, CancellationToken cancellationToken = default);
    Task<Result<SupplierDocumentDto>> UploadDocumentBytesAsync(
        int supplierId,
        long? supplierTransactionId,
        string category,
        string fileName,
        byte[] bytes,
        string mimeType,
        string actor,
        CancellationToken cancellationToken = default);
    Task<Result> SoftDeleteDocumentAsync(long documentId, string actor, CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierCatalogComparisonDto>>> GetSupplierCatalogWithComparisonAsync(
        int supplierId,
        bool canViewCost,
        int take = 150,
        CancellationToken cancellationToken = default);
    Task<Result<int>> UpsertSupplierProductAsync(SupplierProductUpsertRequest request, CancellationToken cancellationToken = default);

    Task<Result<SupplierPerformanceScorecardDto>> GetSupplierPerformanceScorecardAsync(
        int supplierId,
        bool canViewCost,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierRmaDto>>> GetSupplierRmasAsync(
        int supplierId,
        bool includeResolved = true,
        bool canViewCost = false,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<SupplierRmaDto>>> GetOpenRmasSummaryAsync(
        int maxResults = 50,
        CancellationToken cancellationToken = default);
    Task<Result<SupplierRmaDto>> CreateSupplierRmaAsync(
        CreateSupplierRmaRequest request,
        CancellationToken cancellationToken = default);
    Task<Result<SupplierRmaDto>> TransitionSupplierRmaStatusAsync(
        int rmaId,
        SupplierRmaResolveRequest request,
        CancellationToken cancellationToken = default);
    // @anchor: wf2a-w06-w08-interface
    Task<Result<SupplierRmaDto>> CreateSupplierRmaFromServiceJobAsync(
        CreateRmaFromJobRequest request,
        CancellationToken cancellationToken = default);
    Task<Result<ServiceJobLoanerDto>> IssueLoanerDeviceAsync(
        IssueLoanerDeviceRequest request,
        CancellationToken cancellationToken = default);
    Task<Result<ServiceJobLoanerDto>> ReturnLoanerDeviceAsync(
        int loanerId,
        string actorName,
        CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ServiceJobLoanerDto>>> GetActiveLoanersForJobAsync(
        int serviceJobId,
        CancellationToken cancellationToken = default);
    Task<Result<QuarantineHandoffResultDto>> CreateSupplierRmaFromQuarantineReturnAsync(
        int salesReturnItemId,
        int supplierId,
        string defectReason,
        string actorName,
        CancellationToken cancellationToken = default);
    Task<Result<QuarantineHandoffResultDto>> CreateInternalRepairFromQuarantineReturnAsync(
        int salesReturnItemId,
        string defectReason,
        string actorName,
        CancellationToken cancellationToken = default);
    Task<Result<CriticalPoDraftResult>> CreateCriticalStockDraftPoForSupplierAsync(
        int supplierId,
        string actor,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierCategoryGroupDto>>> GetSuppliersGroupedByCategoryAsync(
        string? search = null,
        string? categoryFilter = null,
        CancellationToken cancellationToken = default);

    Task<Result> UpdateSupplierLogoAndCategoriesAsync(
        int supplierId,
        string? logoPath,
        IReadOnlyList<string>? categories,
        CancellationToken cancellationToken = default,
        string? logoSha256 = null);

    // S360-2A: Birleşik Zaman Çizelgesi, Karne, Görüşme, Hatırlatıcı, Kategorize Evrak & Ajanda Özeti
    Task<Result<IReadOnlyList<SupplierTimelineItemDto>>> GetSupplierUnifiedTimelineAsync(
        int supplierId,
        string? typeFilter = null,
        string? search = null,
        int take = 60,
        CancellationToken cancellationToken = default);

    Task<Result<SupplierScorecard360Dto>> GetSupplierScorecardAsync(
        int supplierId,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierReminderDto>>> GetSupplierRemindersAsync(
        int supplierId,
        bool includeCompleted = false,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierInteractionDto>>> GetSupplierInteractionsAsync(
        int supplierId,
        int take = 50,
        CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<SupplierCategorizedDocumentDto>>> GetSupplierDocumentsByCategoryAsync(
        int supplierId,
        string? docCategory = null,
        CancellationToken cancellationToken = default);

    Task<Result<SupplierInteractionDto>> AddSupplierInteractionAsync(
        CreateSupplierInteractionRequest request,
        CancellationToken cancellationToken = default);

    Task<Result<SupplierReminderDto>> SaveSupplierReminderAsync(
        SaveSupplierReminderRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> CompleteSupplierReminderAsync(
        int reminderId,
        string actorName,
        CancellationToken cancellationToken = default);

    Task<Result> SnoozeSupplierReminderAsync(
        int reminderId,
        DateTime newDueAtUtc,
        string actorName,
        CancellationToken cancellationToken = default);

    Task<Result<SupplierCategorizedDocumentDto>> UploadCategorizedSupplierDocumentAsync(
        int supplierId,
        string sourceFilePath,
        string docCategory,
        string? docNumber = null,
        DateTime? docDateUtc = null,
        string? relatedEntityType = null,
        int? relatedEntityId = null,
        string actorName = "Sistem",
        CancellationToken cancellationToken = default);

    Task<Result<SupplierAgendaPulseDto>> GetSupplierPulseForAgendaAsync(
        int upcomingDays = 7,
        int topTake = 8,
        CancellationToken cancellationToken = default);
}
