using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Infrastructure.Extensions;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models.WorkOrders;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Servis işi ekranlarının salt-okunur projection sınırıdır. UI katmanına
/// DbContext veya izlenen EF varlığı taşımaz.
/// </summary>
public sealed class ServiceJobReadService : IServiceJobReadService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly IWorkOrderNextActionResolver _nextActionResolver;

    public ServiceJobReadService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization,
        IWorkOrderNextActionResolver nextActionResolver)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
        _nextActionResolver = nextActionResolver;
    }

    public async Task<Result<ServiceJobWorkspaceDto>> GetWorkspaceAsync(CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<ServiceJobWorkspaceDto>(authorization.Error);

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var customerRows = await context.Customers.AsNoTracking()
            .OrderBy(item => item.FullName)
            .Take(100)
            .Select(item => new
            {
                item.Id, item.FullName, item.City, item.District, item.Neighborhood,
                item.Street, item.BuildingNo, item.ApartmentNo
            })
            .ToListAsync(cancellationToken);
        var customers = customerRows.Select(item => new ServiceJobCustomerLookupDto(
            item.Id,
            item.FullName,
            BuildAddress(item.Neighborhood, item.Street, item.BuildingNo, item.ApartmentNo, item.District, item.City)))
            .ToList();
        var products = await context.Products.AsNoTracking()
            .OrderBy(item => item.ProductName)
            .Take(200)
            .Select(item => new ServiceJobProductLookupDto(
                item.Id, item.ProductName, item.SalePrice, allowCost ? item.PurchasePrice : 0m))
            .ToListAsync(cancellationToken);
        var technicians = await context.Users.AsNoTracking()
            .Where(item => item.IsActive && (item.Role == "Personel" || item.Role == "Admin" || item.IsTechnician))
            .OrderBy(item => item.Ad).ThenBy(item => item.Soyad)
            .Select(item => new ServiceJobTechnicianLookupDto(
                item.Id,
                (item.Ad + " " + item.Soyad).Trim() == string.Empty
                    ? item.Username
                    : (item.Ad + " " + item.Soyad).Trim()))
            .ToListAsync(cancellationToken);

        return Result.Success(new ServiceJobWorkspaceDto(customers, products, technicians));
    }

    public async Task<Result<IReadOnlyList<ServiceJobCustomerLookupDto>>> SearchCustomersLookupAsync(
        string? query,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobCustomerLookupDto>>(authorization.Error);

        var clampedTake = Math.Clamp(take, 1, 100);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var q = context.Customers.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = $"%{query.Trim()}%";
            q = q.Where(c =>
                EF.Functions.ILike(c.FullName, pattern) ||
                (c.PhoneNumber != null && EF.Functions.ILike(c.PhoneNumber, pattern)) ||
                (c.CustomerCode != null && EF.Functions.ILike(c.CustomerCode, pattern)) ||
                (c.City != null && EF.Functions.ILike(c.City, pattern)) ||
                (c.District != null && EF.Functions.ILike(c.District, pattern)));
        }

        var rows = await q
            .OrderBy(c => c.FullName)
            .Take(clampedTake)
            .Select(item => new
            {
                item.Id, item.FullName, item.City, item.District, item.Neighborhood,
                item.Street, item.BuildingNo, item.ApartmentNo
            })
            .ToListAsync(cancellationToken);

        var list = rows.Select(item => new ServiceJobCustomerLookupDto(
            item.Id,
            item.FullName,
            BuildAddress(item.Neighborhood, item.Street, item.BuildingNo, item.ApartmentNo, item.District, item.City)))
            .ToList();

        return Result.Success<IReadOnlyList<ServiceJobCustomerLookupDto>>(list);
    }

    public async Task<Result<IReadOnlyList<ServiceJobProductLookupDto>>> SearchProductsLookupAsync(
        string? query,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobProductLookupDto>>(authorization.Error);

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var clampedTake = Math.Clamp(take, 1, 100);
        var trimmed = query?.Trim();

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var q = context.Products.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(trimmed))
        {
            var pattern = $"%{trimmed}%";
            q = q.Where(p =>
                p.Barcode == trimmed ||
                EF.Functions.ILike(p.ProductName, pattern) ||
                EF.Functions.ILike(p.SKU, pattern) ||
                EF.Functions.ILike(p.Barcode, pattern));
            q = q.OrderByDescending(p => p.Barcode == trimmed).ThenBy(p => p.ProductName);
        }
        else
        {
            q = q.OrderBy(p => p.ProductName);
        }

        var list = await q
            .Take(clampedTake)
            .Select(item => new ServiceJobProductLookupDto(
                item.Id, item.ProductName, item.SalePrice, allowCost ? item.PurchasePrice : 0m))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ServiceJobProductLookupDto>>(list);
    }

    public async Task<Result<IReadOnlyList<ServiceJobRowDto>>> SearchAsync(
        ServiceJobSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobRowDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = context.ServiceJobs.AsNoTracking().AsQueryable();
        string trimmedSearch = request.SearchText?.Trim() ?? string.Empty;
        if (trimmedSearch.Length > 0)
        {
            string ilikePattern = $"%{trimmedSearch}%";
            bool hasIdMatch = int.TryParse(trimmedSearch.TrimStart('#'), out int parsedJobId);
            query = query.Where(item =>
                (hasIdMatch && item.Id == parsedJobId) ||
                EF.Functions.ILike(item.Description, ilikePattern) ||
                EF.Functions.ILike(item.Customer.FullName, ilikePattern) ||
                EF.Functions.ILike(item.Customer.PhoneNumber, ilikePattern) ||
                (item.SerialNumber != null && EF.Functions.ILike(item.SerialNumber, ilikePattern)));
        }
        if (request.Status.HasValue) query = query.Where(item => item.Status == request.Status.Value);
        if (request.IsSlaBreachedOnly)
        {
            DateTime now = DateTime.UtcNow;
            query = query.Where(item => item.SlaDeadline < now &&
                                        item.Status != JobStatus.Completed &&
                                        item.Status != JobStatus.Cancelled &&
                                        item.Status != JobStatus.Delivered);
        }
        if (request.StartDate.HasValue) query = query.Where(item => item.CreatedDate >= request.StartDate.Value);
        if (request.EndDate.HasValue)
        {
            DateTime endExclusive = request.EndDate.Value.Date.AddDays(1);
            query = query.Where(item => item.CreatedDate < endExclusive);
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedDate)
            .Take(Math.Clamp(request.Take, 1, 500))
            .Select(item => new ServiceJobRowDto
            {
                Id = item.Id,
                CustomerId = item.CustomerId,
                ServiceProjectId = item.ServiceProjectId,
                CustomerAssetId = item.CustomerAssetId,
                CustomerFullName = item.Customer.FullName,
                CustomerPhone = item.Customer.PhoneNumber,
                Description = item.Description,
                Status = item.Status,
                Priority = item.Priority,
                WorkOrderType = item.WorkOrderType,
                JobCategory = item.JobCategory,
                CategoriesJson = item.CategoriesJson,
                RepairDeviceCategoryId = item.RepairDeviceCategoryId,
                RepairDeviceTypeId = item.RepairDeviceTypeId,
                CustomCategoryName = item.CustomCategoryName,
                CustomDeviceTypeName = item.CustomDeviceTypeName,
                DynamicSpecsJson = item.DynamicSpecsJson,
                ReceivedAccessoriesJson = item.ReceivedAccessoriesJson,
                CreatedDate = item.CreatedDate,
                CompletedDate = item.CompletedDate,
                ScheduledDate = item.ScheduledDate,
                AssignedTechnicianId = item.AssignedTechnicianId,
                AssignedTechnician = item.AssignedTechnician,
                LaborCost = item.LaborCost,
                DiscountAmount = item.DiscountAmount,
                TaxAmount = item.TaxAmount,
                TotalAmount = item.TotalAmount,
                EstimatedDuration = item.EstimatedDuration,
                SlaDeadline = item.SlaDeadline,
                TechnicianNotes = item.TechnicianNotes,
                PhotoPathsJson = item.PhotoPathsJson,
                ModifiedDate = item.ModifiedDate,
                ProposalSentDate = item.ProposalSentDate,
                IsConvertedToQuote = item.IsConvertedToQuote,
                IsPaid = context.JobDeliveries.Where(d => d.ServiceJobId == item.Id).Select(d => d.PaymentStatus == PaymentStatus.Paid).FirstOrDefault(),
                NextFollowUpUtc = item.NextFollowUpUtc,
                FollowUpNote = item.FollowUpNote,
                SubTasksJson = item.SubTasksJson,
                DiscoveryChecklistJson = item.DiscoveryChecklistJson,
                DiscoveryReportId = context.DiscoveryReports.Where(d => d.ServiceJobId == item.Id).Select(d => (int?)d.Id).FirstOrDefault(),
                QuotationId = context.WorkOrderQuotations.Where(q => q.ServiceJobId == item.Id).OrderByDescending(q => q.Id).Select(q => (int?)q.Id).FirstOrDefault(),
                QuotationStatus = context.WorkOrderQuotations.Where(q => q.ServiceJobId == item.Id).OrderByDescending(q => q.Id).Select(q => (QuotationStatus?)q.Status).FirstOrDefault(),
                InstallationOrderId = context.InstallationOrders.Where(i => i.ServiceJobId == item.Id).Select(i => (int?)i.Id).FirstOrDefault(),
                IsInstallationCompleted = context.InstallationOrders.Where(i => i.ServiceJobId == item.Id).Select(i => i.CompletedAt != null).FirstOrDefault()
            })
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobRowDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<ServiceJobAssetLookupDto>>> GetCustomerAssetsAsync(
        int customerId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobAssetLookupDto>>(authorization.Error);
        if (customerId <= 0) return Result.Failure<IReadOnlyList<ServiceJobAssetLookupDto>>("Geçerli bir müşteri seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.CustomerAssets.AsNoTracking()
            .Where(item => item.CustomerId == customerId)
            .OrderBy(item => item.Brand).ThenBy(item => item.Model)
            .Select(item => new ServiceJobAssetLookupDto(
                item.Id, item.Category, item.Brand, item.Model, item.SerialNumber, item.Location))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobAssetLookupDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<ServiceJobProjectLookupDto>>> GetCustomerProjectsAsync(
        int customerId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobProjectLookupDto>>(authorization.Error);
        if (customerId <= 0) return Result.Failure<IReadOnlyList<ServiceJobProjectLookupDto>>("Geçerli bir müşteri seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.ServiceProjects.AsNoTracking()
            .Where(item => item.CustomerId == customerId)
            .OrderByDescending(item => item.CreatedDate)
            .Select(item => new ServiceJobProjectLookupDto(item.Id, item.Name == string.Empty ? item.Title : item.Name))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobProjectLookupDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<ServiceJobMaterialDto>>> GetMaterialsAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobMaterialDto>>(authorization.Error);

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.ServiceJobItems.AsNoTracking()
            .Where(item => item.ServiceJobId == jobId && item.ProductId.HasValue)
            .OrderBy(item => item.Id)
            .Select(item => new ServiceJobMaterialDto(
                item.Id,
                item.ProductId!.Value,
                item.Product != null ? item.Product.ProductName : $"Ürün #{item.ProductId}",
                item.QuantityUsed,
                item.UnitPrice,
                allowCost ? item.UnitCost : 0m))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobMaterialDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<ServiceJobHistoryDto>>> GetHistoryAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobHistoryDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var rows = await context.ServiceJobHistories.AsNoTracking()
            .Where(item => item.ServiceJobId == jobId)
            .OrderByDescending(item => item.Date)
            .Select(item => new ServiceJobHistoryDto(
                item.Id, item.Date, item.JobStatusChange, item.TechnicianNote,
                item.Action, item.Notes, item.UserId))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobHistoryDto>>(rows);
    }

    public async Task<Result<ServiceJobDashboardDto>> GetDashboardAsync(CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<ServiceJobDashboardDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        DateTime now = DateTime.UtcNow;
        DateTime today = now.Date;
        DateTime tomorrow = today.AddDays(1);
        int total = await context.ServiceJobs.AsNoTracking().CountAsync(cancellationToken);
        int pending = await context.ServiceJobs.AsNoTracking().CountAsync(item => item.Status == JobStatus.Pending, cancellationToken);
        int inProgress = await context.ServiceJobs.AsNoTracking().CountAsync(item => item.Status == JobStatus.InProgress, cancellationToken);
        int completed = await context.ServiceJobs.AsNoTracking().CountAsync(
            item => item.Status == JobStatus.Completed || item.Status == JobStatus.Delivered, cancellationToken);
        int breached = await context.ServiceJobs.AsNoTracking().CountAsync(
            item => item.SlaDeadline < now &&
                    item.Status != JobStatus.Completed &&
                    item.Status != JobStatus.Cancelled &&
                    item.Status != JobStatus.Delivered,
            cancellationToken);
        int todayCreated = await context.ServiceJobs.AsNoTracking().CountAsync(
            item => item.CreatedDate >= today && item.CreatedDate < tomorrow,
            cancellationToken);
        var completionRows = await context.ServiceJobs.AsNoTracking()
            .Where(item => item.CompletedDate.HasValue)
            .OrderByDescending(item => item.CompletedDate)
            .Take(1000)
            .Select(item => new { item.CreatedDate, item.CompletedDate })
            .ToListAsync(cancellationToken);
        double averageHours = completionRows.Count == 0
            ? 0
            : completionRows.Average(item => (item.CompletedDate!.Value - item.CreatedDate).TotalHours);

        return Result.Success(new ServiceJobDashboardDto(
            total, pending, inProgress, completed, breached, todayCreated, averageHours));
    }

    public async Task<Result<ServiceJobDocumentDto>> GetDocumentAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<ServiceJobDocumentDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var row = await context.ServiceJobs.AsNoTracking()
            .Where(item => item.Id == jobId)
            .Select(item => new
            {
                item.Id, item.WorkOrderType, item.Description, item.DiscoveryTechnicalNotes,
                item.TechnicianNotes, item.AssignedTechnician, item.Priority, item.ScheduledDate,
                item.DiscoveryChecklistJson,
                item.CustomerId, item.Customer.FullName, item.Customer.CompanyName,
                item.Customer.PhoneNumber, item.Customer.City, item.Customer.District,
                item.Customer.Neighborhood, item.Customer.Street, item.Customer.BuildingNo,
                item.Customer.ApartmentNo
            })
            .SingleOrDefaultAsync(cancellationToken);
        if (row is null) return Result.Failure<ServiceJobDocumentDto>("İş kaydı bulunamadı.");

        return Result.Success(new ServiceJobDocumentDto(
            row.Id, row.WorkOrderType, row.Description, row.DiscoveryTechnicalNotes,
            row.TechnicianNotes, row.AssignedTechnician, row.Priority, row.ScheduledDate,
            row.CustomerId, row.FullName, row.CompanyName ?? string.Empty, row.PhoneNumber,
            BuildAddress(row.Neighborhood, row.Street, row.BuildingNo, row.ApartmentNo, row.District, row.City),
            row.DiscoveryChecklistJson));
    }

    public async Task<Result<WorkOrderWorkflowDto>> GetWorkOrderWorkflowAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<WorkOrderWorkflowDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.ServiceJobs.AsNoTracking()
            .Where(item => item.Id == jobId)
            .Select(item => new { item.Id, item.Status })
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null) return Result.Failure<WorkOrderWorkflowDto>($"İş kaydı bulunamadı (ID: {jobId}).");

        var discovery = await context.DiscoveryReports.AsNoTracking()
            .Include(d => d.Materials)
            .FirstOrDefaultAsync(d => d.ServiceJobId == jobId, cancellationToken);

        var quotation = await context.WorkOrderQuotations.AsNoTracking()
            .Include(q => q.Items)
            .Where(q => q.ServiceJobId == jobId)
            .OrderByDescending(q => q.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var installation = await context.InstallationOrders.AsNoTracking()
            .Include(i => i.Materials)
            .Include(i => i.Tasks)
            .AsSplitQuery()
            .FirstOrDefaultAsync(i => i.ServiceJobId == jobId, cancellationToken);

        var visits = await context.DiscoveryVisits.AsNoTracking()
            .Where(v => v.ServiceJobId == jobId)
            .OrderByDescending(v => v.VisitDate)
            .Select(v => new DiscoveryVisitDto(
                v.Id,
                v.VisitDate,
                v.TechnicianName,
                v.Notes,
                v.PhotoPathsList))
            .ToListAsync(cancellationToken);

        var delivery = await context.JobDeliveries.AsNoTracking()
            .FirstOrDefaultAsync(d => d.ServiceJobId == jobId, cancellationToken);

        return Result.Success(new WorkOrderWorkflowDto(
            job.Id,
            job.Status,
            discovery is null
                ? null
                : new DiscoveryReportDto(
                    discovery.Id,
                    discovery.ServiceJobId,
                    discovery.TechnicalNotes,
                    discovery.RecommendedSolution,
                    discovery.PhotoPathsList,
                    discovery.EstimatedLaborHours,
                    discovery.TechnicianName,
                    discovery.Materials
                        .Select(m => new DiscoveryMaterialDto(m.Id, m.ProductId, m.ProductName, m.Quantity, m.Notes))
                        .ToList()),
            quotation is null ? null : MapQuotation(quotation),
            installation is null
                ? null
                : new InstallationOrderDto(
                    installation.Id,
                    installation.ServiceJobId,
                    installation.QuotationId,
                    installation.TechnicianId,
                    installation.TechnicianName,
                    installation.InstallationDate,
                    installation.Notes,
                    installation.LaborHours,
                    installation.CompletedAt,
                    installation.CompletionTechnician,
                    installation.DeliveryNote,
                    installation.CustomerSignature,
                    installation.Materials
                        .Select(m => new InstallationMaterialDto(m.Id, m.ProductId, m.ProductName, m.Quantity, m.UnitPrice, m.Notes))
                        .ToList(),
                    installation.Tasks
                        .Select(t => new InstallationTaskDto(t.Id, t.Title, t.Description, t.IsCompleted, t.CompletedAt))
                        .ToList()),
            visits,
            delivery is null
                ? null
                : new JobDeliveryDto(
                    delivery.Id,
                    delivery.ServiceJobId,
                    delivery.DeliveryDate,
                    delivery.DeliveredBy,
                    delivery.DeliveryNote,
                    delivery.CustomerSignature,
                    delivery.PaymentStatus,
                    delivery.PaymentMethod,
                    delivery.PaidAmount,
                    delivery.InvoiceNumber)));
    }

    public async Task<Result<WorkOrderWorkspaceDto>> GetWorkspaceAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<WorkOrderWorkspaceDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.ServiceJobs.AsNoTracking()
            .Where(item => item.Id == jobId)
            .Select(item => new
            {
                item.Id,
                item.Title,
                item.Description,
                item.WorkOrderType,
                item.Priority,
                item.Status,
                item.AssignedUserId,
                item.AssignedTechnicianId,
                item.AssignedTechnician,
                AssignedUserName = item.AssignedUser != null
                    ? ((item.AssignedUser.Ad + " " + item.AssignedUser.Soyad).Trim() == string.Empty
                        ? item.AssignedUser.Username
                        : (item.AssignedUser.Ad + " " + item.AssignedUser.Soyad).Trim())
                    : null,
                item.SlaDeadline,
                item.ScheduledDate,
                item.CreatedDate,
                item.DiscoveryTechnicalNotes,
                item.TechnicianNotes,
                item.CustomerId,
                CustomerName = item.Customer.FullName == string.Empty ? item.Customer.CompanyName : item.Customer.FullName,
                item.Customer.PhoneNumber,
                item.Customer.Neighborhood,
                item.Customer.Street,
                item.Customer.BuildingNo,
                item.Customer.ApartmentNo,
                item.Customer.District,
                item.Customer.City
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (job is null) return Result.Failure<WorkOrderWorkspaceDto>($"İş kaydı bulunamadı (ID: {jobId}).");

        var discovery = await context.DiscoveryReports.AsNoTracking()
            .Include(d => d.Materials)
            .FirstOrDefaultAsync(d => d.ServiceJobId == jobId, cancellationToken);

        var quotation = await context.WorkOrderQuotations.AsNoTracking()
            .Include(q => q.Items)
            .Where(q => q.ServiceJobId == jobId)
            .OrderByDescending(q => q.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var installation = await context.InstallationOrders.AsNoTracking()
            .Include(i => i.Materials)
            .Include(i => i.Tasks)
            .FirstOrDefaultAsync(i => i.ServiceJobId == jobId, cancellationToken);

        var visits = await context.DiscoveryVisits.AsNoTracking()
            .Where(v => v.ServiceJobId == jobId)
            .OrderByDescending(v => v.VisitDate)
            .Select(v => new DiscoveryVisitDto(
                v.Id, v.VisitDate, v.TechnicianName, v.Notes, v.PhotoPathsList))
            .ToListAsync(cancellationToken);

        var delivery = await context.JobDeliveries.AsNoTracking()
            .FirstOrDefaultAsync(d => d.ServiceJobId == jobId, cancellationToken);

        var history = await context.ServiceJobHistories.AsNoTracking()
            .Where(item => item.ServiceJobId == jobId)
            .OrderByDescending(item => item.Date)
            .Take(10)
            .Select(item => new ServiceJobHistoryDto(
                item.Id, item.Date, item.JobStatusChange, item.TechnicianNote,
                item.Action, item.Notes, item.UserId))
            .ToListAsync(cancellationToken);

        // ── Application katmanı: aşama / sıradaki işlem / izinli işlemler / uyarılar ──
        // Resolver, ConvertToQuoteAsync ile aynı "efektif veri" semantiğini kullanır:
        // keşif raporu yoksa iş kaydındaki keşif alanları ve iş kalemleri esas alınır.
        // Böylece UI'nin pasif gördüğü buton ile servisin kabul ettiği işlem aynı kurala dayanır.
        var effectiveNotes = discovery?.TechnicalNotes ?? job.DiscoveryTechnicalNotes ?? job.TechnicianNotes;
        var effectiveSolution = discovery?.RecommendedSolution ?? job.TechnicianNotes;
        var effectiveTechnician = discovery?.TechnicianName ?? job.AssignedTechnician;
        int effectiveMaterialCount = discovery is not null
            ? discovery.Materials.Count
            : await context.ServiceJobItems.CountAsync(i => i.ServiceJobId == jobId, cancellationToken);
        bool hasDiscoveryData = discovery is not null
            || !string.IsNullOrWhiteSpace(effectiveNotes)
            || !string.IsNullOrWhiteSpace(effectiveSolution)
            || !string.IsNullOrWhiteSpace(effectiveTechnician)
            || effectiveMaterialCount > 0;

        int? effectiveAssignedUserId = job.AssignedUserId ?? job.AssignedTechnicianId;
        if (!effectiveAssignedUserId.HasValue && !string.IsNullOrWhiteSpace(job.AssignedTechnician))
        {
            var techNameNorm = job.AssignedTechnician.Trim();
            effectiveAssignedUserId = await context.Users.AsNoTracking()
                .Where(u => (u.Ad + " " + u.Soyad).Trim() == techNameNorm || u.Username == techNameNorm)
                .Select(u => (int?)u.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var input = new WorkOrderWorkspaceInput(
            job.Id,
            job.Status,
            effectiveAssignedUserId,
            job.AssignedTechnician,
            job.SlaDeadline,
            hasDiscoveryData,
            effectiveTechnician,
            effectiveNotes,
            effectiveSolution,
            effectiveMaterialCount,
            visits.Count,
            visits.Count > 0 ? visits[0].VisitDate : null,
            quotation?.Status,
            quotation?.RevisionNumber ?? 0,
            installation is not null,
            installation?.InstallationDate,
            installation?.CompletedAt is not null,
            delivery is not null,
            delivery?.DeliveryDate,
            installation?.Materials.Count ?? 0,
            installation?.LaborHours ?? 0m);

        var stage = _nextActionResolver.ResolveStage(input);
        var nextAction = _nextActionResolver.ResolveNextAction(input);
        var allowedActions = _nextActionResolver.ResolveAllowedActions(input);
        var warnings = _nextActionResolver.ResolveWarnings(input).ToList();

        // ── Malzeme Stok Hazırlık Radarı (Readiness Check) ──
        if (job.Status != JobStatus.Completed && job.Status != JobStatus.Delivered && job.Status != JobStatus.Cancelled)
        {
            var requiredMaterials = new List<(int? ProductId, string ProductName, decimal Quantity)>();
            if (installation is not null && installation.Materials.Count > 0)
            {
                requiredMaterials.AddRange(installation.Materials.Select(m => (m.ProductId, m.ProductName, m.Quantity)));
            }
            else if (quotation is not null && quotation.Items.Count > 0)
            {
                requiredMaterials.AddRange(quotation.Items.Select(q => (q.ProductId, q.ProductName, q.Quantity)));
            }
            else if (discovery is not null && discovery.Materials.Count > 0)
            {
                requiredMaterials.AddRange(discovery.Materials.Select(d => (d.ProductId, d.ProductName, (decimal)d.Quantity)));
            }

            if (requiredMaterials.Count > 0)
            {
                var productIds = requiredMaterials.Where(m => m.ProductId.HasValue).Select(m => m.ProductId!.Value).Distinct().ToList();
                if (productIds.Count > 0)
                {
                    var products = await context.Products.AsNoTracking()
                        .Where(p => productIds.Contains(p.Id))
                        .Select(p => new { p.Id, p.ProductName, p.TotalStockQuantity })
                        .ToListAsync(cancellationToken);

                    foreach (var mat in requiredMaterials.Where(m => m.ProductId.HasValue))
                    {
                        var prod = products.FirstOrDefault(p => p.Id == mat.ProductId!.Value);
                        if (prod is not null && prod.TotalStockQuantity < (int)Math.Ceiling(mat.Quantity))
                        {
                            warnings.Add(new WorkOrderWarning(
                                "MaterialStockShortage",
                                $"Yetersiz Stok: {mat.ProductName} (Gereken: {mat.Quantity:N0}, Depoda: {prod.TotalStockQuantity})",
                                WorkOrderSeverity.Warning));
                        }
                    }
                }
            }
        }

        return Result.Success(new WorkOrderWorkspaceDto(
            job.Id,
            $"#{job.Id:D6}",
            string.IsNullOrWhiteSpace(job.CustomerName) ? $"Müşteri #{job.CustomerId}" : job.CustomerName,
            job.PhoneNumber ?? string.Empty,
            BuildAddress(job.Neighborhood, job.Street, job.BuildingNo, job.ApartmentNo, job.District, job.City),
            job.Title,
            job.Description,
            job.WorkOrderType,
            job.Priority,
            effectiveAssignedUserId,
            string.IsNullOrWhiteSpace(job.AssignedUserName) ? job.AssignedTechnician : job.AssignedUserName,
            job.AssignedTechnicianId ?? effectiveAssignedUserId,
            job.AssignedTechnician,
            stage,
            WorkOrderStageLabels.Map(stage),
            job.Status,
            job.CreatedDate,
            history.Count > 0 ? history[0].Date : (DateTime?)null,
            job.ScheduledDate,
            visits.Count > 0 ? visits[0].VisitDate : null,
            installation?.InstallationDate,
            job.SlaDeadline,
            MapSlaStatus(job.SlaDeadline, job.Status),
            nextAction,
            allowedActions,
            warnings,
            discovery is null
                ? null
                : new DiscoveryReportDto(
                    discovery.Id,
                    discovery.ServiceJobId,
                    discovery.TechnicalNotes,
                    discovery.RecommendedSolution,
                    discovery.PhotoPathsList,
                    discovery.EstimatedLaborHours,
                    discovery.TechnicianName,
                    discovery.Materials
                        .Select(m => new DiscoveryMaterialDto(m.Id, m.ProductId, m.ProductName, m.Quantity, m.Notes))
                        .ToList()),
            quotation is null ? null : MapQuotation(quotation),
            installation is null
                ? null
                : new InstallationOrderDto(
                    installation.Id,
                    installation.ServiceJobId,
                    installation.QuotationId,
                    installation.TechnicianId,
                    installation.TechnicianName,
                    installation.InstallationDate,
                    installation.Notes,
                    installation.LaborHours,
                    installation.CompletedAt,
                    installation.CompletionTechnician,
                    installation.DeliveryNote,
                    installation.CustomerSignature,
                    installation.Materials
                        .Select(m => new InstallationMaterialDto(m.Id, m.ProductId, m.ProductName, m.Quantity, m.UnitPrice, m.Notes))
                        .ToList(),
                    installation.Tasks
                        .Select(t => new InstallationTaskDto(t.Id, t.Title, t.Description, t.IsCompleted, t.CompletedAt))
                        .ToList()),
            delivery is null
                ? null
                : new JobDeliveryDto(
                    delivery.Id,
                    delivery.ServiceJobId,
                    delivery.DeliveryDate,
                    delivery.DeliveredBy,
                    delivery.DeliveryNote,
                    delivery.CustomerSignature,
                    delivery.PaymentStatus,
                    delivery.PaymentMethod,
                    delivery.PaidAmount,
                    delivery.InvoiceNumber),
            history,
            visits));
    }

    private static string MapSlaStatus(DateTime? deadline, JobStatus status)
    {
        if (!deadline.HasValue) return "SLA Yok";
        if (status is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered) return "Tamamlandı";
        if (status is JobStatus.WaitingForParts or JobStatus.WaitingForApproval) return "⏸️ Duraklatıldı (Beklemede)";
        var remaining = deadline.Value - DateTime.UtcNow;
        if (remaining.TotalMinutes < 0) return "⚠️ SLA Aşıldı!";
        if (remaining.TotalHours < 2) return "🔴 Acil (2 saat)";
        if (remaining.TotalHours < 8) return "🟡 Yaklaşıyor (8 saat)";
        return "🟢 Normal";
    }

    public async Task<Result<IReadOnlyList<QuotationProductLookupDto>>> SearchProductsAsync(
        string searchText,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<QuotationProductLookupDto>>(authorization.Error);

        var term = searchText.Trim();
        if (term.Length < 2)
        {
            return Result.Success<IReadOnlyList<QuotationProductLookupDto>>([]);
        }
        take = Math.Clamp(take, 1, 50);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var normalized = term.ToLower();
        var products = await context.Products.AsNoTracking()
            .Where(product => (product.ProductName != null && product.ProductName.ToLower().Contains(normalized)) ||
                              (product.SKU != null && product.SKU.ToLower().Contains(normalized)) ||
                              (product.Barcode != null && product.Barcode.ToLower().Contains(normalized)) ||
                              (product.ModelName != null && product.ModelName.ToLower().Contains(normalized)))
            .OrderBy(product => product.ProductName)
            .Take(take)
            .Select(product => new QuotationProductLookupDto(
                product.Id, product.ProductName, product.SKU, product.Unit,
                product.SalePrice, product.TotalStockQuantity))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<QuotationProductLookupDto>>(products);
    }

    public async Task<Result<IReadOnlyList<QuotationRevisionSummaryDto>>> GetQuotationRevisionsAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<QuotationRevisionSummaryDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var latestId = await context.WorkOrderQuotations.AsNoTracking()
            .Where(q => q.ServiceJobId == jobId)
            .MaxAsync(q => (int?)q.Id, cancellationToken);

        var rows = await context.WorkOrderQuotations.AsNoTracking()
            .Where(q => q.ServiceJobId == jobId)
            .OrderByDescending(q => q.RevisionNumber).ThenByDescending(q => q.Id)
            .Select(q => new QuotationRevisionSummaryDto(
                q.Id,
                q.RevisionNumber,
                q.Status,
                q.TotalAmount,
                q.IssuedDate,
                q.SentDate,
                q.AcceptedAt,
                q.RejectedAt,
                q.Id == latestId))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<QuotationRevisionSummaryDto>>(rows);
    }

    public async Task<Result<WorkOrderQuotationDto>> GetQuotationByIdAsync(
        int quotationId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<WorkOrderQuotationDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var quotation = await context.WorkOrderQuotations.AsNoTracking()
            .Include(q => q.Items)
            .FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);
        if (quotation is null)
        {
            return Result.Failure<WorkOrderQuotationDto>($"Teklif bulunamadı (ID: {quotationId}).");
        }
        return Result.Success(MapQuotation(quotation));
    }

    private static WorkOrderQuotationDto MapQuotation(WorkOrderQuotation quotation) => new(
        quotation.Id,
        quotation.ServiceJobId,
        quotation.QuotationNumber,
        quotation.Status,
        quotation.IssuedDate,
        quotation.ValidUntil,
        quotation.Description,
        quotation.Warranty,
        quotation.DeliveryTime,
        quotation.PaymentTerms,
        quotation.LaborCost,
        quotation.ShippingCost,
        quotation.DiscountAmount,
        quotation.TaxRate,
        quotation.TaxAmount,
        quotation.TotalAmount,
        quotation.SentDate,
        quotation.AcceptedAt,
        quotation.RejectedAt,
        quotation.RejectionReason,
        quotation.Items
            .OrderBy(i => i.Sequence).ThenBy(i => i.Id)
            .Select(i => new QuotationItemDto(
                i.Id, i.ProductId, i.ProductName, i.Quantity,
                i.UnitPrice, i.DiscountPercent, i.TaxPercent, i.LineTotal, i.Sequence))
            .ToList(),
        quotation.RevisionNumber,
        quotation.ParentQuotationId);

    private Result AuthorizeRead()
    {
        var serviceAuthorization = _authorization.Authorize(ApplicationPermission.ManageServiceJobs);
        return serviceAuthorization.IsFailure
            ? serviceAuthorization
            : _authorization.Authorize(ApplicationPermission.ViewCustomerContactData);
    }

    private static string BuildAddress(
        string? neighborhood,
        string? street,
        string? buildingNo,
        string? apartmentNo,
        string? district,
        string? city)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(neighborhood)) parts.Add(neighborhood);
        if (!string.IsNullOrWhiteSpace(street)) parts.Add(street);
        if (!string.IsNullOrWhiteSpace(buildingNo)) parts.Add($"No: {buildingNo}");
        if (!string.IsNullOrWhiteSpace(apartmentNo)) parts.Add($"D: {apartmentNo}");
        if (!string.IsNullOrWhiteSpace(district)) parts.Add(district);
        if (!string.IsNullOrWhiteSpace(city)) parts.Add(city);
        return string.Join(", ", parts);
    }

    public async Task<Result<IReadOnlyList<ServiceJobRowDto>>> CheckTechnicianConflictAsync(
        int technicianId,
        DateTime scheduledDate,
        int? excludeJobId = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<IReadOnlyList<ServiceJobRowDto>>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        DateTime windowStart = scheduledDate.AddHours(-2);
        DateTime windowEnd = scheduledDate.AddHours(2);

        var query = context.ServiceJobs.AsNoTracking()
            .Where(j => j.AssignedTechnicianId == technicianId
                     && (!excludeJobId.HasValue || j.Id != excludeJobId.Value)
                     && j.ScheduledDate.HasValue
                     && j.ScheduledDate.Value >= windowStart
                     && j.ScheduledDate.Value <= windowEnd
                     && j.Status != JobStatus.Completed
                     && j.Status != JobStatus.Delivered
                     && j.Status != JobStatus.Cancelled);

        var rows = await query
            .OrderBy(item => item.ScheduledDate)
            .Select(item => new ServiceJobRowDto
            {
                Id = item.Id,
                CustomerId = item.CustomerId,
                ServiceProjectId = item.ServiceProjectId,
                CustomerAssetId = item.CustomerAssetId,
                CustomerFullName = item.Customer != null ? item.Customer.FullName : string.Empty,
                CustomerPhone = item.Customer != null ? item.Customer.PhoneNumber : string.Empty,
                Description = item.Description,
                Status = item.Status,
                Priority = item.Priority,
                WorkOrderType = item.WorkOrderType,
                JobCategory = item.JobCategory,
                CategoriesJson = item.CategoriesJson,
                RepairDeviceCategoryId = item.RepairDeviceCategoryId,
                RepairDeviceTypeId = item.RepairDeviceTypeId,
                CustomCategoryName = item.CustomCategoryName,
                CustomDeviceTypeName = item.CustomDeviceTypeName,
                DynamicSpecsJson = item.DynamicSpecsJson,
                ReceivedAccessoriesJson = item.ReceivedAccessoriesJson,
                CreatedDate = item.CreatedDate,
                CompletedDate = item.CompletedDate,
                ScheduledDate = item.ScheduledDate,
                AssignedTechnicianId = item.AssignedTechnicianId,
                AssignedTechnician = item.AssignedTechnician,
                LaborCost = item.LaborCost,
                DiscountAmount = item.DiscountAmount,
                TaxAmount = item.TaxAmount,
                TotalAmount = item.TotalAmount,
                EstimatedDuration = item.EstimatedDuration,
                SlaDeadline = item.SlaDeadline,
                TechnicianNotes = item.TechnicianNotes,
                PhotoPathsJson = item.PhotoPathsJson,
                ModifiedDate = item.ModifiedDate,
                ProposalSentDate = item.ProposalSentDate,
                IsConvertedToQuote = item.IsConvertedToQuote,
                NextFollowUpUtc = item.NextFollowUpUtc,
                FollowUpNote = item.FollowUpNote,
                SubTasksJson = item.SubTasksJson,
                DiscoveryChecklistJson = item.DiscoveryChecklistJson
            })
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ServiceJobRowDto>>(rows);
    }

    public async Task<Result<ServiceJobRowDto>> GetRowByIdAsync(
        int jobId,
        CancellationToken cancellationToken = default)
    {
        var authorization = AuthorizeRead();
        if (authorization.IsFailure) return Result.Failure<ServiceJobRowDto>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var row = await context.ServiceJobs.AsNoTracking()
            .Where(item => item.Id == jobId)
            .Select(item => new ServiceJobRowDto
            {
                Id = item.Id,
                CustomerId = item.CustomerId,
                ServiceProjectId = item.ServiceProjectId,
                CustomerAssetId = item.CustomerAssetId,
                CustomerFullName = item.Customer.FullName,
                CustomerPhone = item.Customer.PhoneNumber,
                Description = item.Description,
                Status = item.Status,
                Priority = item.Priority,
                WorkOrderType = item.WorkOrderType,
                JobCategory = item.JobCategory,
                CategoriesJson = item.CategoriesJson,
                RepairDeviceCategoryId = item.RepairDeviceCategoryId,
                RepairDeviceTypeId = item.RepairDeviceTypeId,
                CustomCategoryName = item.CustomCategoryName,
                CustomDeviceTypeName = item.CustomDeviceTypeName,
                DynamicSpecsJson = item.DynamicSpecsJson,
                ReceivedAccessoriesJson = item.ReceivedAccessoriesJson,
                CreatedDate = item.CreatedDate,
                CompletedDate = item.CompletedDate,
                ScheduledDate = item.ScheduledDate,
                AssignedTechnicianId = item.AssignedTechnicianId,
                AssignedTechnician = item.AssignedTechnician,
                LaborCost = item.LaborCost,
                DiscountAmount = item.DiscountAmount,
                TaxAmount = item.TaxAmount,
                TotalAmount = item.TotalAmount,
                EstimatedDuration = item.EstimatedDuration,
                SlaDeadline = item.SlaDeadline,
                TechnicianNotes = item.TechnicianNotes,
                PhotoPathsJson = item.PhotoPathsJson,
                ModifiedDate = item.ModifiedDate,
                ProposalSentDate = item.ProposalSentDate,
                IsConvertedToQuote = item.IsConvertedToQuote,
                IsPaid = context.JobDeliveries.Where(d => d.ServiceJobId == item.Id).Select(d => d.PaymentStatus == PaymentStatus.Paid).FirstOrDefault(),
                NextFollowUpUtc = item.NextFollowUpUtc,
                FollowUpNote = item.FollowUpNote,
                SubTasksJson = item.SubTasksJson,
                DiscoveryChecklistJson = item.DiscoveryChecklistJson,
                DiscoveryReportId = context.DiscoveryReports.Where(d => d.ServiceJobId == item.Id).Select(d => (int?)d.Id).FirstOrDefault(),
                QuotationId = context.WorkOrderQuotations.Where(q => q.ServiceJobId == item.Id).OrderByDescending(q => q.Id).Select(q => (int?)q.Id).FirstOrDefault(),
                QuotationStatus = context.WorkOrderQuotations.Where(q => q.ServiceJobId == item.Id).OrderByDescending(q => q.Id).Select(q => (QuotationStatus?)q.Status).FirstOrDefault(),
                InstallationOrderId = context.InstallationOrders.Where(i => i.ServiceJobId == item.Id).Select(i => (int?)i.Id).FirstOrDefault(),
                IsInstallationCompleted = context.InstallationOrders.Where(i => i.ServiceJobId == item.Id).Select(i => i.CompletedAt != null).FirstOrDefault()
            })
            .SingleOrDefaultAsync(cancellationToken);

        return row is null
            ? Result.Failure<ServiceJobRowDto>($"İş emri bulunamadı (ID: {jobId}).")
            : Result.Success(row);
    }
}
