using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IProjectQuoteReadService
{
    Task<Result<ProjectQuoteWorkspaceDto>> GetWorkspaceAsync(CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ProjectQuoteCustomerDto>>> SearchCustomersAsync(string? query, int take = 30, int? pinnedCustomerId = null, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ProjectQuoteProductDto>>> SearchProductsAsync(string? query = null, int? categoryId = null, bool canViewCost = true, int take = 50, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ProjectQuoteListItemDto>>> GetListAsync(CancellationToken cancellationToken = default);
    Task<Result<ProjectQuotePagedListDto>> GetPagedListAsync(string? search = null, QuoteStatus? status = null, int page = 1, int pageSize = 50, bool canViewCost = true, CancellationToken cancellationToken = default);
    Task<Result<ProjectQuoteDetailDto>> GetAsync(int projectId, CancellationToken cancellationToken = default);
    Task<Result<ProjectQuoteExportDto>> GetExportAsync(int projectId, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<QuotePackageTemplateDto>>> GetPackageTemplatesAsync(string? category = null, string? search = null, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ScopeNode>>> HydrateTemplateNodesWithCurrentPricesAsync(int templateId, bool refreshCatalogPrices = true, bool canViewCost = true, CancellationToken cancellationToken = default);
    Task<Result<IReadOnlyList<ExpiringQuoteSummaryDto>>> GetExpiringQuotesSummaryAsync(int daysAhead = 7, int take = 20, bool canViewCost = true, CancellationToken cancellationToken = default);
    Task<Result<QuoteFunnelKpiDto>> GetQuoteFunnelKpiAsync(bool canViewCost = true, CancellationToken cancellationToken = default);
}
