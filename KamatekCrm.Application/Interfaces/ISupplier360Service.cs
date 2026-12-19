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
}
