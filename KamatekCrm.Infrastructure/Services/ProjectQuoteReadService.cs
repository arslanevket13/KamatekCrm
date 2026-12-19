using System.Text.Json;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class ProjectQuoteReadService : IProjectQuoteReadService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;

    public ProjectQuoteReadService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
    }

    public async Task<Result<ProjectQuoteWorkspaceDto>> GetWorkspaceAsync(
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<ProjectQuoteWorkspaceDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var customers = await context.Customers
            .AsNoTracking()
            .OrderBy(customer => customer.FullName)
            .Take(30)
            .Select(customer => new ProjectQuoteCustomerDto(
                customer.Id, customer.CustomerCode, customer.FullName, customer.PhoneNumber,
                customer.Email, customer.City, customer.District, customer.Neighborhood,
                customer.Street, customer.BuildingNo, customer.ApartmentNo))
            .ToListAsync(cancellationToken);

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var products = await context.Products
            .AsNoTracking()
            .OrderBy(product => product.ProductCategoryType)
            .ThenBy(product => product.ProductName)
            .Take(200)
            .Select(product => new ProjectQuoteProductDto(
                product.Id, product.ProductName, product.SKU, product.ProductCategoryType,
                allowCost ? product.PurchasePrice : 0m, product.SalePrice, product.ImagePath))
            .ToListAsync(cancellationToken);

        return Result.Success(new ProjectQuoteWorkspaceDto(customers, products));
    }

    public async Task<Result<IReadOnlyList<ProjectQuoteProductDto>>> SearchProductsAsync(
        string? query = null,
        int? categoryId = null,
        bool canViewCost = true,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<ProjectQuoteProductDto>>(authorization.Error);

        var allowCost = canViewCost && _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var clampedTake = Math.Clamp(take, 1, 100);
        var trimmed = query?.Trim();

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var q = context.Products.AsNoTracking();

        if (categoryId.HasValue && categoryId.Value > 0)
        {
            q = q.Where(p => p.CategoryId == categoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            var pattern = $"%{trimmed}%";
            q = q.Where(p =>
                p.Barcode == trimmed ||
                EF.Functions.ILike(p.ProductName, pattern) ||
                EF.Functions.ILike(p.SKU, pattern) ||
                EF.Functions.ILike(p.Barcode, pattern));

            q = q.OrderByDescending(p => p.Barcode == trimmed)
                 .ThenBy(p => p.ProductCategoryType)
                 .ThenBy(p => p.ProductName);
        }
        else
        {
            q = q.OrderBy(p => p.ProductCategoryType)
                 .ThenBy(p => p.ProductName);
        }

        var list = await q
            .Take(clampedTake)
            .Select(product => new ProjectQuoteProductDto(
                product.Id, product.ProductName, product.SKU, product.ProductCategoryType,
                allowCost ? product.PurchasePrice : 0m, product.SalePrice, product.ImagePath))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ProjectQuoteProductDto>>(list);
    }

    public async Task<Result<IReadOnlyList<ProjectQuoteCustomerDto>>> SearchCustomersAsync(
        string? query,
        int take = 30,
        int? pinnedCustomerId = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<ProjectQuoteCustomerDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var q = context.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{query.Trim()}%";
            q = q.Where(c =>
                EF.Functions.ILike(c.FullName, pattern) ||
                (c.PhoneNumber != null && EF.Functions.ILike(c.PhoneNumber, pattern)) ||
                (c.CustomerCode != null && EF.Functions.ILike(c.CustomerCode, pattern)));
        }

        var list = await q
            .OrderBy(c => c.FullName)
            .Take(Math.Clamp(take, 1, 50))
            .Select(c => new ProjectQuoteCustomerDto(
                c.Id, c.CustomerCode, c.FullName, c.PhoneNumber,
                c.Email, c.City, c.District, c.Neighborhood,
                c.Street, c.BuildingNo, c.ApartmentNo))
            .ToListAsync(cancellationToken);

        if (pinnedCustomerId.HasValue && pinnedCustomerId.Value > 0 && list.All(c => c.Id != pinnedCustomerId.Value))
        {
            var pinned = await context.Customers
                .AsNoTracking()
                .Where(c => c.Id == pinnedCustomerId.Value)
                .Select(c => new ProjectQuoteCustomerDto(
                    c.Id, c.CustomerCode, c.FullName, c.PhoneNumber,
                    c.Email, c.City, c.District, c.Neighborhood,
                    c.Street, c.BuildingNo, c.ApartmentNo))
                .FirstOrDefaultAsync(cancellationToken);
            if (pinned is not null)
            {
                list.Insert(0, pinned);
            }
        }

        return Result.Success<IReadOnlyList<ProjectQuoteCustomerDto>>(list);
    }

    public async Task<Result<ProjectQuoteDetailDto>> GetAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<ProjectQuoteDetailDto>(authorization.Error);
        if (projectId <= 0)
            return Result.Failure<ProjectQuoteDetailDto>("Geçerli bir proje seçilmelidir.");

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var raw = await context.ServiceProjects
            .AsNoTracking()
            .Where(item => item.Id == projectId)
            .Select(item => new
            {
                item.Id, item.Title, item.CustomerId, item.ProjectCode, item.ProjectScopeJson,
                item.TotalBudget, TotalCost = allowCost ? item.TotalCost : 0m, TotalProfit = allowCost ? item.TotalProfit : 0m, item.DiscountPercent,
                item.CreatedDate, item.PipelineStage, item.Status, item.TotalUnitCount,
                item.SurveyNotes, item.QuoteItemsJson, item.QuoteNumber, item.QuoteStatus,
                item.RevisionNumber, item.SentDate, item.ValidUntil, item.ApprovedDate,
                item.RejectedDate, item.RejectionReason, item.KdvRate, item.Notes,
                item.PaymentTerms, item.RevisionsJson,
                item.CurrencyCode, item.ExchangeRate, item.ExchangeRateDateUtc,
                item.ConvertedJobId, item.ConvertedAtUtc, item.DepositAmount,
                item.DiscoveryJobId, item.StructureType, item.DiscoverySummary,
                item.EstimatedBlockCount, item.EstimatedFloorCount, item.EstimatedUnitCount
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (raw is null)
            return Result.Failure<ProjectQuoteDetailDto>("Proje teklifi bulunamadı.");

        string? discoveryStatus = null;
        string? discoveryTechnician = null;
        string? discoveryFieldNotes = null;
        if (raw.DiscoveryJobId.HasValue && raw.DiscoveryJobId.Value > 0)
        {
            var dj = await context.ServiceJobs.AsNoTracking()
                .Where(j => j.Id == raw.DiscoveryJobId.Value)
                .Select(j => new { j.Status, j.AssignedTechnician, j.TechnicianNotes, j.DiscoveryTechnicalNotes, j.Description })
                .SingleOrDefaultAsync(cancellationToken);
            if (dj is not null)
            {
                discoveryStatus = FormatJobStatusTurkish(dj.Status);
                discoveryTechnician = dj.AssignedTechnician;
                var notesParts = new[] { dj.DiscoveryTechnicalNotes, dj.TechnicianNotes, dj.Description }
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Select(s => s!.Trim())
                    .Distinct(StringComparer.Ordinal);
                discoveryFieldNotes = string.Join("\n", notesParts);
            }
        }

        var project = new ProjectQuoteDetailDto(
            raw.Id, raw.Title, raw.CustomerId, raw.ProjectCode, raw.ProjectScopeJson,
            raw.TotalBudget, raw.TotalCost, raw.TotalProfit, raw.DiscountPercent,
            raw.CreatedDate, raw.PipelineStage, raw.Status, raw.TotalUnitCount,
            raw.SurveyNotes, raw.QuoteItemsJson, raw.QuoteNumber, raw.QuoteStatus,
            raw.RevisionNumber, raw.SentDate, raw.ValidUntil, raw.ApprovedDate,
            raw.RejectedDate, raw.RejectionReason, raw.KdvRate, raw.Notes,
            raw.PaymentTerms, raw.RevisionsJson,
            raw.CurrencyCode, raw.ExchangeRate, raw.ExchangeRateDateUtc,
            raw.ConvertedJobId, raw.ConvertedAtUtc, raw.DepositAmount,
            raw.DiscoveryJobId, discoveryStatus, discoveryTechnician,
            raw.StructureType, raw.DiscoverySummary, discoveryFieldNotes,
            raw.EstimatedBlockCount, raw.EstimatedFloorCount, raw.EstimatedUnitCount);

        return Result.Success(project);
    }

    private static string FormatJobStatusTurkish(JobStatus status) =>
        ServiceJobRowDto.MapStatusDisplay(status);

    public async Task<Result<IReadOnlyList<ProjectQuoteListItemDto>>> GetListAsync(
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<ProjectQuoteListItemDto>>(authorization.Error);

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var quotes = await context.ServiceProjects
            .AsNoTracking()
            .OrderByDescending(project => project.CreatedDate)
            .Select(project => new ProjectQuoteListItemDto(
                project.Id, project.Title, project.CustomerId,
                project.Customer != null ? project.Customer.FullName : "Müşteri Atanmamış",
                project.ProjectCode, project.QuoteNumber, project.TotalBudget,
                allowCost ? project.TotalCost : 0m,
                allowCost ? project.TotalProfit : 0m,
                project.DiscountPercent, project.KdvRate, project.QuoteStatus,
                project.RevisionNumber, project.CreatedDate, project.SentDate, project.ValidUntil,
                project.DiscoveryJobId, null))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ProjectQuoteListItemDto>>(quotes);
    }

    public async Task<Result<ProjectQuotePagedListDto>> GetPagedListAsync(
        string? search = null,
        QuoteStatus? status = null,
        int page = 1,
        int pageSize = 50,
        bool canViewCost = true,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<ProjectQuotePagedListDto>(authorization.Error);

        var allowCost = canViewCost && _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var kpiRaw = await context.ServiceProjects
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalCount = g.Count(),
                PendingCount = g.Count(p => p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised),
                ApprovedCount = g.Count(p => p.QuoteStatus == QuoteStatus.Approved),
                RejectedCount = g.Count(p => p.QuoteStatus == QuoteStatus.Rejected),
                PendingVolume = g.Where(p => p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised).Sum(p => p.TotalBudget),
                ApprovedVolume = g.Where(p => p.QuoteStatus == QuoteStatus.Approved).Sum(p => p.TotalBudget)
            })
            .SingleOrDefaultAsync(cancellationToken);

        var totalCount = kpiRaw?.TotalCount ?? 0;
        var pendingCount = kpiRaw?.PendingCount ?? 0;
        var approvedCount = kpiRaw?.ApprovedCount ?? 0;
        var rejectedCount = kpiRaw?.RejectedCount ?? 0;
        var decidedCount = approvedCount + rejectedCount;
        var winRate = decidedCount > 0
            ? Math.Round(approvedCount * 100m / decidedCount, 1, MidpointRounding.AwayFromZero)
            : 0m;

        var kpi = new ProjectQuoteListKpiDto(
            totalCount,
            pendingCount,
            approvedCount,
            rejectedCount,
            winRate,
            kpiRaw?.PendingVolume ?? 0m,
            kpiRaw?.ApprovedVolume ?? 0m);

        var q = context.ServiceProjects.AsNoTracking();
        if (status.HasValue)
        {
            q = q.Where(p => p.QuoteStatus == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            q = q.Where(p =>
                EF.Functions.ILike(p.Title, pattern) ||
                EF.Functions.ILike(p.ProjectCode, pattern) ||
                (p.QuoteNumber != null && EF.Functions.ILike(p.QuoteNumber, pattern)) ||
                (p.Customer != null && EF.Functions.ILike(p.Customer.FullName, pattern)));
        }

        var totalFiltered = await q.CountAsync(cancellationToken);
        var rawItems = await q
            .OrderByDescending(p => p.CreatedDate)
            .ThenByDescending(p => p.Id)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Select(project => new
            {
                project.Id, project.Title, project.CustomerId,
                CustomerName = project.Customer != null ? project.Customer.FullName : "Müşteri Atanmamış",
                project.ProjectCode, project.QuoteNumber, project.TotalBudget,
                TotalCost = allowCost ? project.TotalCost : 0m,
                TotalProfit = allowCost ? project.TotalProfit : 0m,
                project.DiscountPercent, project.KdvRate, project.QuoteStatus,
                project.RevisionNumber, project.CreatedDate, project.SentDate, project.ValidUntil,
                project.DiscoveryJobId
            })
            .ToListAsync(cancellationToken);

        var discoveryJobIds = rawItems
            .Where(x => x.DiscoveryJobId.HasValue && x.DiscoveryJobId.Value > 0)
            .Select(x => x.DiscoveryJobId!.Value)
            .Distinct()
            .ToList();
        var discoveryStatuses = discoveryJobIds.Count > 0
            ? await context.ServiceJobs.AsNoTracking()
                .Where(j => discoveryJobIds.Contains(j.Id))
                .Select(j => new { j.Id, j.Status })
                .ToDictionaryAsync(j => j.Id, j => FormatJobStatusTurkish(j.Status), cancellationToken)
            : new Dictionary<int, string>();

        var items = rawItems.Select(project => new ProjectQuoteListItemDto(
            project.Id, project.Title, project.CustomerId, project.CustomerName,
            project.ProjectCode, project.QuoteNumber, project.TotalBudget,
            project.TotalCost, project.TotalProfit,
            project.DiscountPercent, project.KdvRate, project.QuoteStatus,
            project.RevisionNumber, project.CreatedDate, project.SentDate, project.ValidUntil,
            project.DiscoveryJobId,
            project.DiscoveryJobId.HasValue && discoveryStatuses.TryGetValue(project.DiscoveryJobId.Value, out var ds) ? ds : null))
            .ToList();

        return Result.Success(new ProjectQuotePagedListDto(items, totalFiltered, safePage, safePageSize, kpi));
    }

    public async Task<Result<ProjectQuoteExportDto>> GetExportAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        var detailResult = await GetAsync(projectId, cancellationToken);
        if (detailResult.IsFailure || detailResult.Value is null)
            return Result.Failure<ProjectQuoteExportDto>(detailResult.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var customer = detailResult.Value.CustomerId.HasValue
            ? await context.Customers.AsNoTracking()
                .Where(item => item.Id == detailResult.Value.CustomerId.Value)
                .Select(item => new ProjectQuoteCustomerDto(
                    item.Id, item.CustomerCode, item.FullName, item.PhoneNumber, item.Email,
                    item.City, item.District, item.Neighborhood, item.Street,
                    item.BuildingNo, item.ApartmentNo))
                .SingleOrDefaultAsync(cancellationToken)
            : null;

        return Result.Success(new ProjectQuoteExportDto(detailResult.Value, customer));
    }

    public async Task<Result<IReadOnlyList<QuotePackageTemplateDto>>> GetPackageTemplatesAsync(
        string? category = null,
        string? search = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<QuotePackageTemplateDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var q = context.QuotePackageTemplates.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(category, "Tümü", StringComparison.OrdinalIgnoreCase))
        {
            var cat = category.Trim();
            q = q.Where(t => t.Category == cat);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search.Trim()}%";
            q = q.Where(t =>
                EF.Functions.ILike(t.Name, pattern) ||
                EF.Functions.ILike(t.Category, pattern) ||
                (t.Description != null && EF.Functions.ILike(t.Description, pattern)));
        }

        var list = await q
            .OrderBy(t => t.Category)
            .ThenBy(t => t.Name)
            .Take(100)
            .Select(t => new QuotePackageTemplateDto(
                t.Id, t.Name, t.Category, t.Description, t.ScopeNodesJson,
                t.DefaultDiscountPercent, t.DefaultKdvRate, t.CreatedAtUtc, t.CreatedBy))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<QuotePackageTemplateDto>>(list);
    }

    public async Task<Result<IReadOnlyList<ScopeNode>>> HydrateTemplateNodesWithCurrentPricesAsync(
        int templateId,
        bool refreshCatalogPrices = true,
        bool canViewCost = true,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<ScopeNode>>(authorization.Error);
        if (templateId <= 0)
            return Result.Failure<IReadOnlyList<ScopeNode>>("Geçerli bir paket şablonu seçilmelidir.");

        var allowCost = canViewCost && _authorization.IsAuthorized(ApplicationPermission.ViewCosts);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var template = await context.QuotePackageTemplates
            .AsNoTracking()
            .SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);
        if (template is null)
            return Result.Failure<IReadOnlyList<ScopeNode>>("Paket şablonu bulunamadı.");

        List<ScopeNode>? rawNodes;
        try
        {
            rawNodes = JsonSerializer.Deserialize<List<ScopeNode>>(
                template.ScopeNodesJson,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return Result.Failure<IReadOnlyList<ScopeNode>>("Paket şablonu JSON verisi bozuk.");
        }

        if (rawNodes is null || rawNodes.Count == 0)
            return Result.Success<IReadOnlyList<ScopeNode>>(Array.Empty<ScopeNode>());

        var clonedNodes = rawNodes.Select(n => n.Clone(n.Name)).ToList();

        var productIds = clonedNodes
            .SelectMany(n => n.GetAllDescendantsOrSelf())
            .SelectMany(n => n.Items)
            .Where(i => i.ProductId.HasValue && i.ProductId.Value > 0)
            .Select(i => i.ProductId!.Value)
            .Distinct()
            .ToList();

        Dictionary<int, (decimal SalePrice, decimal PurchasePrice)> freshPrices = new();
        if (refreshCatalogPrices && productIds.Count > 0)
        {
            var rows = await context.Products
                .AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.SalePrice, p.PurchasePrice })
                .ToListAsync(cancellationToken);
            freshPrices = rows.ToDictionary(r => r.Id, r => (r.SalePrice, allowCost ? r.PurchasePrice : 0m));
        }

        foreach (var node in clonedNodes.SelectMany(n => n.GetAllDescendantsOrSelf()))
        {
            foreach (var item in node.Items)
            {
                if (refreshCatalogPrices && item.ProductId.HasValue && freshPrices.TryGetValue(item.ProductId.Value, out var fp))
                {
                    item.UnitPrice = fp.SalePrice;
                    item.UnitCost = fp.PurchasePrice;
                }
                else if (!allowCost)
                {
                    item.UnitCost = 0m;
                }
                item.TotalPrice = item.UnitPrice * item.Quantity;
            }
            node.NotifyTotalsChanged();
        }

        return Result.Success<IReadOnlyList<ScopeNode>>(clonedNodes);
    }

    public async Task<Result<IReadOnlyList<ExpiringQuoteSummaryDto>>> GetExpiringQuotesSummaryAsync(
        int daysAhead = 7,
        int take = 20,
        bool canViewCost = true,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<ExpiringQuoteSummaryDto>>(authorization.Error);

        var nowUtc = DateTime.UtcNow;
        var horizonUtc = nowUtc.AddDays(Math.Max(1, daysAhead));
        var safeTake = Math.Clamp(take, 1, 100);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.ServiceProjects
            .AsNoTracking()
            .Where(p =>
                (p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised) &&
                p.ValidUntil.HasValue &&
                p.ValidUntil.Value <= horizonUtc)
            .OrderBy(p => p.ValidUntil)
            .Take(safeTake)
            .Select(p => new
            {
                p.Id,
                QuoteNumber = p.QuoteNumber ?? p.ProjectCode,
                p.Title,
                CustomerName = p.Customer != null ? p.Customer.FullName : "Müşteri Atanmamış",
                ValidUntilUtc = p.ValidUntil!.Value,
                p.CurrencyCode,
                p.TotalBudget,
                p.KdvRate
            })
            .ToListAsync(cancellationToken);

        var list = rows.Select(r =>
        {
            var daysLeft = (int)Math.Floor((r.ValidUntilUtc.Date - nowUtc.Date).TotalDays);
            var grandTotal = Math.Round(r.TotalBudget * (1m + r.KdvRate / 100m), 2, MidpointRounding.AwayFromZero);
            return new ExpiringQuoteSummaryDto(
                r.Id,
                r.QuoteNumber,
                r.Title,
                r.CustomerName,
                r.ValidUntilUtc,
                daysLeft,
                r.ValidUntilUtc < nowUtc,
                string.IsNullOrWhiteSpace(r.CurrencyCode) ? "TRY" : r.CurrencyCode,
                grandTotal);
        }).ToList();

        return Result.Success<IReadOnlyList<ExpiringQuoteSummaryDto>>(list);
    }

    public async Task<Result<QuoteFunnelKpiDto>> GetQuoteFunnelKpiAsync(
        bool canViewCost = true,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<QuoteFunnelKpiDto>(authorization.Error);

        var nowUtc = DateTime.UtcNow;
        var soonUtc = nowUtc.AddDays(7);
        var allowAmount = canViewCost && _authorization.IsAuthorized(ApplicationPermission.ViewCosts);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var agg = await context.ServiceProjects
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(g => new
            {
                OpenCount = g.Count(p => p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised),
                ExpiringSoonCount = g.Count(p => (p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised) && p.ValidUntil.HasValue && p.ValidUntil.Value >= nowUtc && p.ValidUntil.Value <= soonUtc),
                ExpiredOpenCount = g.Count(p => (p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised) && p.ValidUntil.HasValue && p.ValidUntil.Value < nowUtc),
                ApprovedCount = g.Count(p => p.QuoteStatus == QuoteStatus.Approved),
                RejectedCount = g.Count(p => p.QuoteStatus == QuoteStatus.Rejected),
                OpenPipelineTry = g
                    .Where(p => p.QuoteStatus == QuoteStatus.Draft || p.QuoteStatus == QuoteStatus.Sent || p.QuoteStatus == QuoteStatus.Revised)
                    .Sum(p => p.TotalBudget * (p.ExchangeRate > 0m ? p.ExchangeRate : 1m))
            })
            .SingleOrDefaultAsync(cancellationToken);

        var approved = agg?.ApprovedCount ?? 0;
        var rejected = agg?.RejectedCount ?? 0;
        var decided = approved + rejected;
        var winRate = decided > 0 ? Math.Round(approved * 100m / decided, 1, MidpointRounding.AwayFromZero) : 0m;

        return Result.Success(new QuoteFunnelKpiDto(
            agg?.OpenCount ?? 0,
            agg?.ExpiringSoonCount ?? 0,
            agg?.ExpiredOpenCount ?? 0,
            approved,
            rejected,
            winRate,
            allowAmount ? Math.Round(agg?.OpenPipelineTry ?? 0m, 2, MidpointRounding.AwayFromZero) : 0m));
    }
}
