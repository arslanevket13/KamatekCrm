using System.Data;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.WorkOrders;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// İş emri yazma işlemlerinin transaction sınırıdır. UI katmanı artık iş emri,
/// kalem ve stok rezervasyonlarını ayrı DbContext'lerle kaydetmez.
/// </summary>
public sealed class ServiceJobCommandService : IServiceJobCommandService
{
    private const string ReservationReferenceType = "ServiceJob";
    private const string ConcurrencyConflictMessage = "Bu iş emri başka bir bilgisayarda güncellendi; ekranı yenileyip tekrar deneyin.";
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IServiceJobStatusPolicy _statusPolicy;
    private readonly IApplicationAuthorizationService _authorizationService;
    private readonly ILogger<ServiceJobCommandService>? _logger;
    private readonly IPurchasingCommandService? _purchasingCommandService;
    private readonly IDomainEventBus? _eventBus;

    public ServiceJobCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IServiceJobStatusPolicy statusPolicy,
        IApplicationAuthorizationService authorizationService,
        ILogger<ServiceJobCommandService>? logger = null,
        IPurchasingCommandService? purchasingCommandService = null,
        IDomainEventBus? eventBus = null)
    {
        _dbContextFactory = dbContextFactory;
        _statusPolicy = statusPolicy;
        _authorizationService = authorizationService;
        _logger = logger;
        _purchasingCommandService = purchasingCommandService;
        _eventBus = eventBus;
    }

    public async Task<Result<ServiceJobSaveResult>> SaveAsync(
        ServiceJobSaveRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobSaveResult>(authorization.Error);
        }

        if (request.Job.CustomerId <= 0 && request.QuickCustomer is null)
        {
            return Result.Failure<ServiceJobSaveResult>("İş emri için geçerli bir müşteri seçilmelidir.");
        }

        if (request.IsEditing && request.QuickCustomer is not null)
        {
            return Result.Failure<ServiceJobSaveResult>("Mevcut iş emri düzenlenirken hızlı müşteri oluşturulamaz.");
        }

        var validItems = request.Items
            .Where(item => item.ProductId.HasValue && item.ProductId.Value > 0 && item.QuantityUsed > 0)
            .ToList();

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var stockValidation = await ValidateRequestedStockAsync(
                    context,
                    validItems,
                    request.IsEditing ? request.Job.Id : null,
                    cancellationToken);
                if (stockValidation.IsFailure)
                {
                    return Result.Failure<ServiceJobSaveResult>(stockValidation.Error);
                }

                int customerId = request.Job.CustomerId;
                if (request.QuickCustomer is not null)
                {
                    string fullName = request.QuickCustomer.FullName.Trim();
                    string phoneNumber = request.QuickCustomer.PhoneNumber.Trim();
                    if (string.IsNullOrWhiteSpace(fullName) || string.IsNullOrWhiteSpace(phoneNumber))
                    {
                        return Result.Failure<ServiceJobSaveResult>("Hızlı müşteri için ad soyad ve telefon zorunludur.");
                    }

                    var customer = new Customer
                    {
                        CustomerCode = $"SJ{Guid.NewGuid():N}"[..18],
                        FullName = fullName,
                        PhoneNumber = phoneNumber,
                        Type = CustomerType.Individual,
                        CreatedDate = DateTime.UtcNow,
                        CreatedBy = NormalizeUser(request.ChangedBy)
                    };
                    context.Customers.Add(customer);
                    await context.SaveChangesAsync(cancellationToken);
                    customerId = customer.Id;
                }
                else if (!await context.Customers.AnyAsync(item => item.Id == customerId, cancellationToken))
                {
                    return Result.Failure<ServiceJobSaveResult>("Seçilen müşteri bulunamadı.");
                }

                int? customerAssetId = request.Job.CustomerAssetId;
                if (request.NewAsset is not null)
                {
                    string brand = request.NewAsset.Brand.Trim();
                    string model = request.NewAsset.Model.Trim();
                    if (string.IsNullOrWhiteSpace(brand) || string.IsNullOrWhiteSpace(model))
                    {
                        return Result.Failure<ServiceJobSaveResult>("Yeni cihaz için marka ve model zorunludur.");
                    }

                    var asset = new CustomerAsset
                    {
                        CustomerId = customerId,
                        Category = request.NewAsset.Category,
                        Brand = brand,
                        Model = model,
                        SerialNumber = NormalizeOptional(request.NewAsset.SerialNumber),
                        Location = NormalizeOptional(request.NewAsset.Location),
                        Status = AssetStatus.NeedsRepair,
                        CreatedDate = DateTime.UtcNow
                    };
                    context.CustomerAssets.Add(asset);
                    await context.SaveChangesAsync(cancellationToken);
                    customerAssetId = asset.Id;
                }
                else if (customerAssetId.HasValue && !await context.CustomerAssets.AnyAsync(
                             item => item.Id == customerAssetId.Value && item.CustomerId == customerId,
                             cancellationToken))
                {
                    return Result.Failure<ServiceJobSaveResult>("Seçilen cihaz bu müşteriye ait değil veya bulunamadı.");
                }

                ServiceJob trackedJob;
                if (request.IsEditing)
                {
                    trackedJob = await context.ServiceJobs
                        .FirstOrDefaultAsync(job => job.Id == request.Job.Id, cancellationToken)
                        ?? throw new InvalidOperationException($"İş emri bulunamadı (ID: {request.Job.Id}).");

                    var prevTitle = trackedJob.Title; var prevCreatedDate = trackedJob.CreatedDate; var prevCreatedBy = trackedJob.CreatedBy; var prevStockDeducted = trackedJob.IsStockDeducted; var prevStockReserved = trackedJob.IsStockReserved; var prevConvertedToQuote = trackedJob.IsConvertedToQuote; var prevProjectId = trackedJob.ServiceProjectId; var prevDiscoveryNotes = trackedJob.DiscoveryTechnicalNotes; var prevDeviceBrand = trackedJob.DeviceBrand; var prevDeviceModel = trackedJob.DeviceModel; var prevSerialNumber = trackedJob.SerialNumber; context.Entry(trackedJob).CurrentValues.SetValues(request.Job); if (string.IsNullOrWhiteSpace(request.Job.Title)) trackedJob.Title = prevTitle; if (request.Job.CreatedDate == default) trackedJob.CreatedDate = prevCreatedDate; if (string.IsNullOrWhiteSpace(request.Job.CreatedBy)) trackedJob.CreatedBy = prevCreatedBy; trackedJob.IsStockDeducted = prevStockDeducted; trackedJob.IsStockReserved = prevStockReserved; trackedJob.IsConvertedToQuote = prevConvertedToQuote; trackedJob.ServiceProjectId ??= prevProjectId; if (string.IsNullOrEmpty(request.Job.DiscoveryTechnicalNotes)) trackedJob.DiscoveryTechnicalNotes = prevDiscoveryNotes; if (string.IsNullOrEmpty(request.Job.DeviceBrand)) trackedJob.DeviceBrand = prevDeviceBrand; if (string.IsNullOrEmpty(request.Job.DeviceModel)) trackedJob.DeviceModel = prevDeviceModel; if (string.IsNullOrEmpty(request.Job.SerialNumber)) trackedJob.SerialNumber = prevSerialNumber;
                }
                else
                {
                    trackedJob = new ServiceJob();
                    var prevTitle = trackedJob.Title; var prevCreatedDate = trackedJob.CreatedDate; var prevCreatedBy = trackedJob.CreatedBy; var prevStockDeducted = trackedJob.IsStockDeducted; var prevStockReserved = trackedJob.IsStockReserved; var prevConvertedToQuote = trackedJob.IsConvertedToQuote; var prevProjectId = trackedJob.ServiceProjectId; var prevDiscoveryNotes = trackedJob.DiscoveryTechnicalNotes; var prevDeviceBrand = trackedJob.DeviceBrand; var prevDeviceModel = trackedJob.DeviceModel; var prevSerialNumber = trackedJob.SerialNumber; context.Entry(trackedJob).CurrentValues.SetValues(request.Job); if (string.IsNullOrWhiteSpace(request.Job.Title)) trackedJob.Title = prevTitle; if (request.Job.CreatedDate == default) trackedJob.CreatedDate = prevCreatedDate; if (string.IsNullOrWhiteSpace(request.Job.CreatedBy)) trackedJob.CreatedBy = prevCreatedBy; trackedJob.IsStockDeducted = prevStockDeducted; trackedJob.IsStockReserved = prevStockReserved; trackedJob.IsConvertedToQuote = prevConvertedToQuote; trackedJob.ServiceProjectId ??= prevProjectId; if (string.IsNullOrEmpty(request.Job.DiscoveryTechnicalNotes)) trackedJob.DiscoveryTechnicalNotes = prevDiscoveryNotes; if (string.IsNullOrEmpty(request.Job.DeviceBrand)) trackedJob.DeviceBrand = prevDeviceBrand; if (string.IsNullOrEmpty(request.Job.DeviceModel)) trackedJob.DeviceModel = prevDeviceModel; if (string.IsNullOrEmpty(request.Job.SerialNumber)) trackedJob.SerialNumber = prevSerialNumber;
                    trackedJob.Id = 0;
                    context.ServiceJobs.Add(trackedJob);
                }

                trackedJob.CustomerId = customerId;
                trackedJob.CustomerAssetId = customerAssetId;

                // Tek doğruluk kaynağı: AssignedTechnicianId, AssignedUserId ve AssignedTechnician birlikte senkronize edilir
                int? effectiveAssigneeId = trackedJob.AssignedTechnicianId ?? trackedJob.AssignedUserId;
                if (!effectiveAssigneeId.HasValue && !string.IsNullOrWhiteSpace(trackedJob.AssignedTechnician))
                {
                    var techNameNorm = trackedJob.AssignedTechnician.Trim();
                    effectiveAssigneeId = await context.Users.AsNoTracking()
                        .Where(u => u.IsActive && ((u.Ad + " " + u.Soyad).Trim() == techNameNorm || u.Username == techNameNorm))
                        .Select(u => (int?)u.Id)
                        .FirstOrDefaultAsync(cancellationToken);
                }
                if (effectiveAssigneeId.HasValue)
                {
                    trackedJob.AssignedTechnicianId = effectiveAssigneeId;
                    trackedJob.AssignedUserId = effectiveAssigneeId;
                    if (string.IsNullOrWhiteSpace(trackedJob.AssignedTechnician))
                    {
                        var userInfo = await context.Users.AsNoTracking()
                            .Where(u => u.Id == effectiveAssigneeId.Value)
                            .Select(u => new { u.Ad, u.Soyad, u.Username })
                            .FirstOrDefaultAsync(cancellationToken);
                        if (userInfo is not null)
                        {
                            var fullName = (userInfo.Ad + " " + userInfo.Soyad).Trim();
                            trackedJob.AssignedTechnician = string.IsNullOrEmpty(fullName) ? userInfo.Username : fullName;
                        }
                    }
                }

                trackedJob.ModifiedDate = DateTime.UtcNow;
                await context.SaveChangesAsync(cancellationToken);

                // K1A: Keşif Talebi -> Proje & Fiyat Teklifi otomatik bağlantısı (aynı transaction)
                if (trackedJob.WorkOrderType == WorkOrderType.Discovery)
                {
                    var discoveryInput = request.DiscoveryProject;
                    var nowUtc = DateTime.UtcNow;
                    int? targetProjectId = discoveryInput?.ExistingProjectId ?? trackedJob.ServiceProjectId;

                    if (targetProjectId.HasValue && targetProjectId.Value > 0)
                    {
                        var existingProject = await context.ServiceProjects
                            .SingleOrDefaultAsync(p => p.Id == targetProjectId.Value, cancellationToken);
                        if (existingProject is not null)
                        {
                            trackedJob.ServiceProjectId = existingProject.Id;
                            existingProject.DiscoveryJobId ??= trackedJob.Id;
                            if (discoveryInput?.StructureType is not null)
                                existingProject.StructureType = discoveryInput.StructureType;
                            if (discoveryInput?.BlockCount is > 0)
                                existingProject.EstimatedBlockCount = discoveryInput.BlockCount;
                            if (discoveryInput?.FloorCount is > 0)
                                existingProject.EstimatedFloorCount = discoveryInput.FloorCount;
                            if (discoveryInput?.UnitCount is > 0)
                            {
                                existingProject.EstimatedUnitCount = discoveryInput.UnitCount;
                                if (existingProject.TotalUnitCount <= 0)
                                    existingProject.TotalUnitCount = discoveryInput.UnitCount.Value;
                            }
                            if (!string.IsNullOrWhiteSpace(discoveryInput?.DiscoverySummary))
                            {
                                var trimmedSummary = discoveryInput.DiscoverySummary.Trim();
                                existingProject.DiscoverySummary = string.IsNullOrWhiteSpace(existingProject.DiscoverySummary)
                                    ? trimmedSummary
                                    : existingProject.DiscoverySummary.Contains(trimmedSummary, StringComparison.Ordinal)
                                        ? existingProject.DiscoverySummary
                                        : $"{existingProject.DiscoverySummary}\n{trimmedSummary}";
                            }
                            existingProject.UpdatedAtUtc = nowUtc;
                        }
                    }
                    else
                    {
                        var customerName = await context.Customers.AsNoTracking()
                            .Where(c => c.Id == customerId)
                            .Select(c => c.FullName)
                            .FirstOrDefaultAsync(cancellationToken) ?? $"Müşteri #{customerId}";
                        var title = !string.IsNullOrWhiteSpace(discoveryInput?.ProjectTitle)
                            ? discoveryInput.ProjectTitle.Trim()
                            : $"{customerName} - Keşif Projesi";
                        var summary = !string.IsNullOrWhiteSpace(discoveryInput?.DiscoverySummary)
                            ? discoveryInput.DiscoverySummary.Trim()
                            : trackedJob.Description?.Trim();
                        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
                        var newProject = new ServiceProject
                        {
                            Title = title,
                            Name = title,
                            CustomerId = customerId,
                            ProjectCode = $"PRJ-{nowUtc:yyyyMMdd}-{suffix}",
                            QuoteNumber = $"TEK-{nowUtc:yyyyMMdd}-{suffix}",
                            QuoteStatus = QuoteStatus.Draft,
                            Status = ProjectStatus.Draft,
                            PipelineStage = PipelineStage.Qualification,
                            DiscoveryJobId = trackedJob.Id,
                            StructureType = discoveryInput?.StructureType,
                            DiscoverySummary = summary,
                            SurveyNotes = summary ?? string.Empty,
                            EstimatedBlockCount = discoveryInput?.BlockCount is > 0 ? discoveryInput.BlockCount : null,
                            EstimatedFloorCount = discoveryInput?.FloorCount is > 0 ? discoveryInput.FloorCount : null,
                            EstimatedUnitCount = discoveryInput?.UnitCount is > 0 ? discoveryInput.UnitCount : null,
                            TotalUnitCount = discoveryInput?.UnitCount is > 0 ? discoveryInput.UnitCount.Value : 1,
                            CreatedDate = nowUtc,
                            UpdatedAtUtc = nowUtc
                        };
                        context.ServiceProjects.Add(newProject);
                        await context.SaveChangesAsync(cancellationToken);
                        trackedJob.ServiceProjectId = newProject.Id;
                    }
                }

                // Montaj emri planlanmış işlerde stok kalemlerinin kaynağı montaj malzemeleridir
                // (SaveInstallationAsync). Genel editör bu kalemleri ezmemeli; aksi halde montaj
                // rezervasyonu/tüketimi bozulur.
                bool hasInstallation = await context.InstallationOrders
                    .AnyAsync(i => i.ServiceJobId == trackedJob.Id, cancellationToken);
                if (request.IsEditing && !hasInstallation)
                {
                    if (trackedJob.Status == JobStatus.Completed || trackedJob.IsStockDeducted)
                    {
                        await RollbackIfPresentAsync(transaction, cancellationToken);
                        return Result.Failure<ServiceJobSaveResult>("Tamamlanmış veya stoğu düşülmüş iş emrinde parça ekleme/çıkarma yapılamaz.");
                    }

                    var oldItems = await context.ServiceJobItems
                        .Where(item => item.ServiceJobId == trackedJob.Id)
                        .ToListAsync(cancellationToken);
                    context.ServiceJobItems.RemoveRange(oldItems);
                }

                if (!hasInstallation)
                {
                    var repairItemsSum = validItems.Sum(i => i.UnitPrice * i.QuantityUsed);
                    trackedJob.TotalAmount = FinancialCalculator.RoundMoney(
                        Math.Max(0m, repairItemsSum + trackedJob.LaborCost + trackedJob.TaxAmount - trackedJob.DiscountAmount));
                }

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = trackedJob.Id,
                    Date = DateTime.UtcNow,
                    JobStatusChange = trackedJob.Status,
                    TechnicianNote = request.IsEditing ? "İş emri güncellendi." : "İş emri oluşturuldu.",
                    Action = request.IsEditing ? "Updated" : "Created",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = DateTime.UtcNow
                });

                foreach (var item in validItems.Where(_ => !hasInstallation))
                {
                    context.ServiceJobItems.Add(new ServiceJobItem
                    {
                        ServiceJobId = trackedJob.Id,
                        ProductId = item.ProductId,
                        QuantityUsed = item.QuantityUsed,
                        UnitPrice = item.UnitPrice,
                        UnitCost = item.UnitCost
                    });
                }

                var reservationResult = await SynchronizeReservationsAsync(
                    context,
                    trackedJob,
                    hasInstallation ? [] : validItems,
                    NormalizeUser(request.ChangedBy),
                    cancellationToken);

                if (reservationResult.IsFailure)
                {
                    await RollbackIfPresentAsync(transaction, cancellationToken);
                    return Result.Failure<ServiceJobSaveResult>(reservationResult.Error);
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobSaveResult(
                    trackedJob.Id,
                    trackedJob.IsStockReserved,
                    reservationResult.Value,
                    customerId,
                    customerAssetId,
                    trackedJob.ServiceProjectId));
            }
            catch (DbUpdateConcurrencyException)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobSaveResult>(ConcurrencyConflictMessage);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobSaveResult>($"İş emri kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobStatusChangeResult>> ChangeStatusAsync(
        int jobId,
        JobStatus requestedStatus,
        string changedBy,
        CancellationToken cancellationToken = default) =>
        await ChangeStatusCoreAsync(
            jobId, requestedStatus, null, null, null, changedBy, cancellationToken);

    public async Task<Result<ServiceJobStatusChangeResult>> ChangeRepairStatusAsync(
        int jobId,
        RepairStatus requestedStatus,
        string changedBy,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJobStatusChangeResult>("Geçerli bir tamir kaydı seçilmelidir.");
        }

        if (requestedStatus == RepairStatus.Delivered)
        {
            return await CompleteAsync(jobId, null, null, note, changedBy, cancellationToken);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"Tamir kaydı bulunamadı (ID: {jobId}).");
                }

                var previousJobStatus = job.Status;
                var previousRepairStatus = job.RepairStatus;
                var mappedJobStatus = requestedStatus switch
                {
                    RepairStatus.WaitingForParts => JobStatus.WaitingForParts,
                    RepairStatus.Unrepairable or RepairStatus.Cancelled => JobStatus.Cancelled,
                    RepairStatus.Delivered or RepairStatus.Completed => JobStatus.Completed,
                    _ => JobStatus.InProgress
                };

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;

                if (mappedJobStatus == JobStatus.Cancelled)
                {
                    string referenceId = job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var activeReservations = await context.StockReservations
                        .Where(r => r.ReferenceType == ReservationReferenceType &&
                                    r.ReferenceId == referenceId &&
                                    r.IsActive)
                        .ToListAsync(cancellationToken);
                    foreach (var res in activeReservations)
                    {
                        res.IsActive = false;
                    }
                    job.IsStockReserved = false;
                }

                job.RepairStatus = requestedStatus;
                job.Status = mappedJobStatus;
                job.ModifiedBy = actor;
                job.ModifiedDate = nowUtc;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = nowUtc,
                    StatusChange = requestedStatus,
                    JobStatusChange = mappedJobStatus,
                    Action = "RepairStatusChanged",
                    TechnicianNote = !string.IsNullOrWhiteSpace(note)
                        ? note.Trim()
                        : $"Durum değişikliği: {previousRepairStatus} → {requestedStatus}",
                    Notes = $"Önceki tamir durumu: {previousRepairStatus}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                var customer = await context.Customers.FindAsync([job.CustomerId], cancellationToken);
                if (customer is not null)
                {
                    customer.LastInteractionDate = nowUtc;
                }

                context.CustomerActivities.Add(new CustomerActivity
                {
                    CustomerId = job.CustomerId,
                    Type = mappedJobStatus == JobStatus.Completed ? ActivityType.ServiceJobCompleted : ActivityType.Updated,
                    Description = $"Tamir durumu güncellendi: {previousRepairStatus} → {requestedStatus} (#{job.Id})",
                    RelatedId = job.Id,
                    RelatedType = "ServiceJob",
                    CreatedBy = actor
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id,
                    previousJobStatus,
                    job.Status,
                    job.CompletedDate));
            }
            catch (DbUpdateConcurrencyException)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>(ConcurrencyConflictMessage);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"Tamir durumu güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<bool>> AddJobNoteAsync(
        int jobId,
        string note,
        string performedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<bool>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<bool>("Geçerli bir iş emri seçilmelidir.");
        }

        var trimmed = note?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return Result.Failure<bool>("Not metni boş olamaz.");
        }

        if (trimmed.Length > 500)
        {
            return Result.Failure<bool>("Not metni en fazla 500 karakter olabilir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var exists = await context.ServiceJobs.AnyAsync(j => j.Id == jobId, cancellationToken);
                if (!exists)
                {
                    return Result.Failure<bool>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(performedBy);
                var nowUtc = DateTime.UtcNow;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "NoteAdded",
                    TechnicianNote = trimmed,
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(true);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<bool>($"Not eklenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<bool>> UpdateBenchCheckpointAsync(
        int jobId,
        string? benchLocation,
        string? checkpointNote,
        bool isPaused,
        string updatedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<bool>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<bool>("Geçerli bir iş emri seçilmelidir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<bool>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(updatedBy);
                var nowUtc = DateTime.UtcNow;

                var loc = string.IsNullOrWhiteSpace(benchLocation) ? null : benchLocation.Trim();
                if (loc is { Length: > 80 }) loc = loc[..80];

                var note = string.IsNullOrWhiteSpace(checkpointNote) ? null : checkpointNote.Trim();
                if (note is { Length: > 500 }) note = note[..500];

                job.BenchLocation = loc;
                job.BenchCheckpointNote = note;
                job.BenchPausedAtUtc = isPaused ? nowUtc : null;
                job.ModifiedDate = nowUtc;

                var summary = $"Raf/Tezgâh güncellendi: {(loc ?? "Belirtilmedi")} | {(isPaused ? "Beklemede" : "Aktif")}";
                if (!string.IsNullOrWhiteSpace(note))
                {
                    summary += $" — Not: {note}";
                }

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "BenchCheckpointUpdated",
                    TechnicianNote = summary,
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(true);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<bool>($"Tezgâh/raf bilgisi güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<bool>> UpdateRepairMetadataAsync(
        int jobId,
        string? deviceProfileJson,
        string? accessories,
        string? physicalCondition,
        int? partWarrantyMonths,
        string? warrantyScopeNote,
        bool? isRepeatRepair,
        int? previousRelatedJobId,
        string updatedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<bool>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<bool>("Geçerli bir iş emri seçilmelidir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<bool>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(updatedBy);
                var nowUtc = DateTime.UtcNow;

                job.DeviceProfileJson = string.IsNullOrWhiteSpace(deviceProfileJson) ? null : deviceProfileJson;
                job.Accessories = string.IsNullOrWhiteSpace(accessories) ? null : accessories.Trim();
                job.PhysicalCondition = string.IsNullOrWhiteSpace(physicalCondition) ? null : physicalCondition.Trim();
                job.PartWarrantyMonths = partWarrantyMonths is > 0 ? partWarrantyMonths : null;

                var scopeNote = string.IsNullOrWhiteSpace(warrantyScopeNote) ? null : warrantyScopeNote.Trim();
                if (scopeNote is { Length: > 300 }) scopeNote = scopeNote[..300];
                job.WarrantyScopeNote = scopeNote;

                if (job.CompletedDate.HasValue)
                {
                    var baseUtc = job.CompletedDate.Value.Kind == DateTimeKind.Utc
                        ? job.CompletedDate.Value
                        : DateTime.SpecifyKind(job.CompletedDate.Value, DateTimeKind.Utc);
                    job.WarrantyEndDateUtc = job.PartWarrantyMonths is > 0
                        ? baseUtc.AddMonths(job.PartWarrantyMonths.Value)
                        : null;
                }

                if (isRepeatRepair.HasValue)
                {
                    job.IsRepeatRepair = isRepeatRepair.Value;
                    job.PreviousRelatedJobId = isRepeatRepair.Value ? previousRelatedJobId : null;
                }

                job.ModifiedDate = nowUtc;

                var warrantyText = job.PartWarrantyMonths is > 0 ? $"{job.PartWarrantyMonths} ay garanti" : "Garantisiz";
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "RepairMetadataUpdated",
                    TechnicianNote = $"Cihaz teknik profili ve garanti güncellendi ({warrantyText}{(scopeNote != null ? $" — {scopeNote}" : "")})",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(true);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<bool>($"Cihaz profili/garanti güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobEvidence>> AddJobEvidenceAsync(
        int jobId,
        string kind,
        byte[] contentBytes,
        string originalFileName,
        int? width,
        int? height,
        string? notes,
        string capturedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobEvidence>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJobEvidence>("Geçerli bir iş emri seçilmelidir.");
        }

        if (contentBytes is null || contentBytes.Length == 0)
        {
            return Result.Failure<ServiceJobEvidence>("Kanıt dosyası boş olamaz.");
        }

        var sha256 = EvidenceStorageHelper.ComputeSha256Hex(contentBytes);
        var safeKind = string.IsNullOrWhiteSpace(kind) ? ServiceJobEvidenceKind.IntakePhoto : kind.Trim();
        if (safeKind.Length > 32) safeKind = safeKind[..32];

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var jobExists = await context.ServiceJobs.AnyAsync(j => j.Id == jobId, cancellationToken);
                if (!jobExists)
                {
                    return Result.Failure<ServiceJobEvidence>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var duplicate = await context.ServiceJobEvidence
                    .AnyAsync(e => e.ServiceJobId == jobId && e.Sha256 == sha256, cancellationToken);
                if (duplicate)
                {
                    return Result.Failure<ServiceJobEvidence>("Bu kanıt dosyası bu kayda zaten ekli");
                }

                var relativePath = EvidenceStorageHelper.SaveJobEvidenceBytes(jobId, contentBytes, originalFileName);
                var actor = NormalizeUser(capturedBy);
                var nowUtc = DateTime.UtcNow;
                var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
                if (cleanNotes is { Length: > 500 }) cleanNotes = cleanNotes[..500];

                var evidence = new ServiceJobEvidence
                {
                    ServiceJobId = jobId,
                    Kind = safeKind,
                    RelativePath = relativePath,
                    Sha256 = sha256,
                    CapturedAtUtc = nowUtc,
                    CapturedBy = actor,
                    Width = width,
                    Height = height,
                    Notes = cleanNotes,
                    IsDeleted = false
                };

                context.ServiceJobEvidence.Add(evidence);
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "EvidenceAdded",
                    TechnicianNote = $"Kanıt eklendi ({ServiceJobEvidenceKind.GetDisplayName(safeKind)}) — SHA256: {sha256[..8]}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(evidence);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobEvidence>($"Kanıt kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<bool>> DeleteJobEvidenceAsync(
        int evidenceId,
        string deletedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<bool>(authorization.Error);
        }

        if (evidenceId <= 0)
        {
            return Result.Failure<bool>("Geçerli bir kanıt kaydı seçilmelidir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var evidence = await context.ServiceJobEvidence
                    .FirstOrDefaultAsync(e => e.Id == evidenceId, cancellationToken);
                if (evidence is null)
                {
                    return Result.Failure<bool>("Kanıt kaydı bulunamadı.");
                }

                var actor = NormalizeUser(deletedBy);
                var nowUtc = DateTime.UtcNow;

                evidence.IsDeleted = true;
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = evidence.ServiceJobId,
                    Date = nowUtc,
                    Action = "EvidenceDeleted",
                    TechnicianNote = $"Kanıt silindi ({ServiceJobEvidenceKind.GetDisplayName(evidence.Kind)}) — SHA256: {evidence.Sha256[..Math.Min(8, evidence.Sha256.Length)]}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(true);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<bool>($"Kanıt silinemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<bool>> UpdateFollowUpAndApprovalAsync(
        int jobId,
        DateTime? nextFollowUpUtc,
        string? followUpNote,
        bool? isCustomerApproved,
        string? blockReason,
        string updatedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<bool>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<bool>("Geçerli bir iş emri seçilmelidir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<bool>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(updatedBy);
                var nowUtc = DateTime.UtcNow;
                var changes = new List<string>();

                if (nextFollowUpUtc.HasValue)
                {
                    var utc = nextFollowUpUtc.Value.Kind == DateTimeKind.Utc
                        ? nextFollowUpUtc.Value
                        : nextFollowUpUtc.Value.ToUniversalTime();
                    job.NextFollowUpUtc = utc;
                    changes.Add($"Takip: {utc.ToLocalTime():dd.MM.yyyy HH:mm}");
                }
                else if (followUpNote != null && string.IsNullOrWhiteSpace(followUpNote))
                {
                    job.NextFollowUpUtc = null;
                    job.FollowUpNote = null;
                    changes.Add("Takip hatırlatması temizlendi");
                }

                if (!string.IsNullOrWhiteSpace(followUpNote))
                {
                    var trimmedNote = followUpNote.Trim();
                    if (trimmedNote.Length > 400) trimmedNote = trimmedNote[..400];
                    job.FollowUpNote = trimmedNote;
                    changes.Add($"Not: {trimmedNote}");
                }

                if (isCustomerApproved.HasValue)
                {
                    job.IsCustomerApproved = isCustomerApproved.Value;
                    job.ApprovalDate = isCustomerApproved.Value ? nowUtc : null;
                    changes.Add(isCustomerApproved.Value ? "Müşteri onayı işaretlendi" : "Müşteri onayı kaldırıldı");
                }

                if (blockReason != null)
                {
                    var trimmedBlock = string.IsNullOrWhiteSpace(blockReason) ? null : blockReason.Trim();
                    if (trimmedBlock is { Length: > 500 }) trimmedBlock = trimmedBlock[..500];
                    job.BlockReason = trimmedBlock;
                    changes.Add(trimmedBlock != null ? $"Bekleme nedeni: {trimmedBlock}" : "Bekleme nedeni temizlendi");
                }

                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                if (changes.Count > 0)
                {
                    context.ServiceJobHistories.Add(new ServiceJobHistory
                    {
                        ServiceJobId = jobId,
                        Date = nowUtc,
                        Action = "FollowUpOrApprovalUpdated",
                        TechnicianNote = string.Join(" | ", changes),
                        UserId = actor,
                        PerformedAt = nowUtc
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(true);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<bool>($"Takip/onay güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    // @anchor: repair-in-place-edit-financial-lock
    public async Task<Result<ServiceJob>> UpdateRepairDetailsAsync(
        RepairDetailsUpdateRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (request is null || request.JobId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri seçilmelidir.");
        }

        if (request.LaborCost < 0m || request.DiscountAmount < 0m)
        {
            return Result.Failure<ServiceJob>("İşçilik ve iskonto tutarları negatif olamaz.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .Include(j => j.ServiceJobItems)
                    .FirstOrDefaultAsync(j => j.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                var roundedLabor = FinancialCalculator.RoundMoney(request.LaborCost);
                var roundedDiscount = FinancialCalculator.RoundMoney(request.DiscountAmount);
                var isFinanciallyLocked = job.Status == JobStatus.Completed
                    || job.RepairStatus == RepairStatus.Delivered
                    || job.IsStockDeducted;

                if (isFinanciallyLocked &&
                    (Math.Abs(job.LaborCost - roundedLabor) > 0.001m || Math.Abs(job.DiscountAmount - roundedDiscount) > 0.001m))
                {
                    return Result.Failure<ServiceJob>(
                        "Tamamlanmış, teslim edilmiş veya stok düşülmüş iş emrinde işçilik/iskonto değiştirilemez (finansal bütünlük kilidi).");
                }

                var actor = NormalizeUser(request.ChangedBy);
                var nowUtc = DateTime.UtcNow;
                var diffs = new List<string>();

                var newBrand = string.IsNullOrWhiteSpace(request.DeviceBrand) ? null : request.DeviceBrand.Trim();
                if (!string.Equals(job.DeviceBrand, newBrand, StringComparison.Ordinal))
                {
                    diffs.Add($"Marka: '{job.DeviceBrand ?? "-"}' -> '{newBrand ?? "-"}'");
                    job.DeviceBrand = newBrand;
                }

                var newModel = string.IsNullOrWhiteSpace(request.DeviceModel) ? null : request.DeviceModel.Trim();
                if (!string.Equals(job.DeviceModel, newModel, StringComparison.Ordinal))
                {
                    diffs.Add($"Model: '{job.DeviceModel ?? "-"}' -> '{newModel ?? "-"}'");
                    job.DeviceModel = newModel;
                }

                var newSerial = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim();
                if (!string.Equals(job.SerialNumber, newSerial, StringComparison.Ordinal))
                {
                    diffs.Add($"Seri No: '{job.SerialNumber ?? "-"}' -> '{newSerial ?? "-"}'");
                    job.SerialNumber = newSerial;
                }

                var newDesc = (request.Description ?? string.Empty).Trim();
                if (!string.Equals(job.Description, newDesc, StringComparison.Ordinal))
                {
                    diffs.Add("Arıza açıklaması güncellendi");
                    job.Description = newDesc;
                }

                var newAccessories = string.IsNullOrWhiteSpace(request.Accessories) ? null : request.Accessories.Trim();
                if (!string.Equals(job.Accessories, newAccessories, StringComparison.Ordinal))
                {
                    diffs.Add("Aksesuar bilgisi güncellendi");
                    job.Accessories = newAccessories;
                }

                if (request.RepairDeviceCategoryId.HasValue)
                    job.RepairDeviceCategoryId = request.RepairDeviceCategoryId;
                if (request.RepairDeviceTypeId.HasValue)
                    job.RepairDeviceTypeId = request.RepairDeviceTypeId;
                if (request.CustomCategoryName is not null)
                    job.CustomCategoryName = string.IsNullOrWhiteSpace(request.CustomCategoryName) ? null : request.CustomCategoryName.Trim();
                if (request.CustomDeviceTypeName is not null)
                    job.CustomDeviceTypeName = string.IsNullOrWhiteSpace(request.CustomDeviceTypeName) ? null : request.CustomDeviceTypeName.Trim();
                if (request.DynamicSpecsJson is not null)
                    job.DynamicSpecsJson = string.IsNullOrWhiteSpace(request.DynamicSpecsJson) ? null : request.DynamicSpecsJson.Trim();
                if (request.ReceivedAccessoriesJson is not null)
                    job.ReceivedAccessoriesJson = string.IsNullOrWhiteSpace(request.ReceivedAccessoriesJson) ? null : request.ReceivedAccessoriesJson.Trim();

                if (!isFinanciallyLocked)
                {
                    if (Math.Abs(job.LaborCost - roundedLabor) > 0.001m)
                    {
                        diffs.Add($"İşçilik: {job.LaborCost:N2} -> {roundedLabor:N2} TL");
                        job.LaborCost = roundedLabor;
                    }

                    if (Math.Abs(job.DiscountAmount - roundedDiscount) > 0.001m)
                    {
                        diffs.Add($"İskonto: {job.DiscountAmount:N2} -> {roundedDiscount:N2} TL");
                        job.DiscountAmount = roundedDiscount;
                    }

                    var materialTotal = job.ServiceJobItems?.Sum(i => i.UnitPrice * i.QuantityUsed) ?? 0m;
                    var computedTotal = FinancialCalculator.RoundMoney(
                        Math.Max(0m, materialTotal + job.LaborCost + job.TaxAmount - job.DiscountAmount));
                    job.TotalAmount = computedTotal;
                    job.Price = computedTotal;
                }

                if (diffs.Count > 0)
                {
                    job.ModifiedDate = nowUtc;
                    job.ModifiedBy = actor;
                    context.ServiceJobHistories.Add(new ServiceJobHistory
                    {
                        ServiceJobId = job.Id,
                        Date = nowUtc,
                        Action = "RepairDetailsUpdated",
                        TechnicianNote = string.Join(" | ", diffs),
                        UserId = actor,
                        PerformedAt = nowUtc
                    });

                    await context.SaveChangesAsync(cancellationToken);
                }

                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Tamir kaydı güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    // @anchor: repair-diagnosis-quote-trail
    public async Task<Result<ServiceJob>> RecordDiagnosisQuoteAsync(
        int jobId,
        string diagnosisSummary,
        decimal quotedPrice,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri seçilmelidir.");
        }

        if (string.IsNullOrWhiteSpace(diagnosisSummary))
        {
            return Result.Failure<ServiceJob>("Arıza tespit özeti boş olamaz.");
        }

        if (quotedPrice < 0m)
        {
            return Result.Failure<ServiceJob>("Tahmini teklif tutarı negatif olamaz.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;
                var cleanDiagnosis = diagnosisSummary.Trim();
                if (cleanDiagnosis.Length > 1000) cleanDiagnosis = cleanDiagnosis[..1000];
                var roundedQuote = FinancialCalculator.RoundMoney(quotedPrice);

                job.DiagnosisSummary = cleanDiagnosis;
                job.QuotedPrice = roundedQuote;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "DiagnosisQuoteRecorded",
                    TechnicianNote = $"Teşhis & Teklif: {roundedQuote:N2} TL — {(cleanDiagnosis.Length > 180 ? cleanDiagnosis[..180] + "..." : cleanDiagnosis)}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Teşhis/teklif kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJob>> RecordCustomerQuoteApprovalAsync(
        int jobId,
        decimal approvedAmount,
        string channel,
        string? note,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri seçilmelidir.");
        }

        if (approvedAmount < 0m)
        {
            return Result.Failure<ServiceJob>("Onaylanan tutar negatif olamaz.");
        }

        var safeChannel = (channel ?? string.Empty).Trim() switch
        {
            "WhatsApp" => "WhatsApp",
            "Telefon" => "Telefon",
            "YuzYuze" or "Yüz Yüze" => "YuzYuze",
            _ => "WhatsApp"
        };

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;
                var roundedApproved = FinancialCalculator.RoundMoney(approvedAmount);

                job.IsCustomerApproved = true;
                job.ApprovalDate = nowUtc;
                job.QuoteApprovedAtUtc = nowUtc;
                job.QuoteApprovedAmount = roundedApproved;
                job.QuoteApprovalChannel = safeChannel;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                var channelDisplay = safeChannel == "YuzYuze" ? "Yüz Yüze" : safeChannel;
                var noteSuffix = string.IsNullOrWhiteSpace(note) ? string.Empty : $" | Not: {note.Trim()}";

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "CustomerQuoteApproved",
                    TechnicianNote = $"Müşteri fiyat onayı kaydedildi: {roundedApproved:N2} TL ({channelDisplay}){noteSuffix}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Müşteri onayı kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    // @anchor: repair-bench-timer-burnin
    public async Task<Result<ServiceJob>> ToggleBenchWorkSessionAsync(
        int jobId,
        bool startWork,
        string? pauseNote,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri seçilmelidir.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;
                string action;
                string historyNote;

                if (startWork)
                {
                    job.StartedAt = nowUtc;
                    job.BenchPausedAtUtc = null;
                    action = "BenchWorkStarted";
                    historyNote = "Tezgâha alındı";
                }
                else
                {
                    int elapsedMinutes = 0;
                    if (job.StartedAt.HasValue)
                    {
                        var startUtc = job.StartedAt.Value.Kind == DateTimeKind.Utc
                            ? job.StartedAt.Value
                            : job.StartedAt.Value.ToUniversalTime();
                        var rawMinutes = (int)Math.Round((nowUtc - startUtc).TotalMinutes);
                        elapsedMinutes = Math.Clamp(Math.Max(1, rawMinutes), 1, 1440);
                        job.ActualDuration = (job.ActualDuration ?? 0) + elapsedMinutes;
                    }

                    job.StartedAt = null;
                    job.BenchPausedAtUtc = nowUtc;
                    if (!string.IsNullOrWhiteSpace(pauseNote))
                    {
                        var cleanNote = pauseNote.Trim();
                        if (cleanNote.Length > 500) cleanNote = cleanNote[..500];
                        job.BenchCheckpointNote = cleanNote;
                    }

                    action = "BenchWorkPaused";
                    historyNote = elapsedMinutes > 0
                        ? $"Tezgâh duraklatıldı (+{elapsedMinutes} dk)"
                        : "Tezgâh duraklatıldı";
                }

                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = action,
                    TechnicianNote = historyNote,
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Tezgâh oturumu güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJob>> StartBurnInTestAsync(
        int jobId,
        int durationHours,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (jobId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri seçilmelidir.");
        }

        if (durationHours is not (4 or 12 or 24))
        {
            return Result.Failure<ServiceJob>("Burn-in test süresi 4, 12 veya 24 saat olmalıdır.");
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;

                job.BurnInStartedAtUtc = nowUtc;
                job.BurnInTargetEndUtc = nowUtc.AddHours(durationHours);
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "BurnInTestStarted",
                    TechnicianNote = $"Burn-in testi başlatıldı ({durationHours}s)",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Burn-in testi başlatılamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    // @anchor: repair-safe-part-return-reversal
    public async Task<Result<ServiceJob>> ReturnOrAdjustJobPartAsync(
        int jobId,
        int serviceJobItemId,
        decimal returnQuantity,
        string reason,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJob>(authorization.Error);
        }

        if (jobId <= 0 || serviceJobItemId <= 0)
        {
            return Result.Failure<ServiceJob>("Geçerli bir iş emri ve parça satırı seçilmelidir.");
        }

        if (returnQuantity <= 0m || returnQuantity != Math.Truncate(returnQuantity))
        {
            return Result.Failure<ServiceJob>("İade miktarı pozitif tam sayı olmalıdır.");
        }

        var cleanReason = (reason ?? string.Empty).Trim();
        if (cleanReason.Length < 5)
        {
            return Result.Failure<ServiceJob>("Parça iade/telafi gerekçesi en az 5 karakter olmalıdır.");
        }

        if (cleanReason.Length > 400)
        {
            cleanReason = cleanReason[..400];
        }

        var qtyToReturn = (int)returnQuantity;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .Include(j => j.ServiceJobItems)
                        .ThenInclude(i => i.Product)
                    .FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJob>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var existingItem = job.ServiceJobItems.FirstOrDefault(i => i.Id == serviceJobItemId);
                if (existingItem is null)
                {
                    return Result.Failure<ServiceJob>("İade edilecek parça satırı bulunamadı.");
                }

                if (qtyToReturn > existingItem.QuantityUsed)
                {
                    return Result.Failure<ServiceJob>(
                        $"İade miktarı kullanılan miktardan ({existingItem.QuantityUsed}) büyük olamaz.");
                }

                var actor = NormalizeUser(changedBy);
                var nowUtc = DateTime.UtcNow;
                var productName = existingItem.Product?.ProductName ?? $"Ürün #{existingItem.ProductId}";
                var reversalAmount = FinancialCalculator.RoundMoney(existingItem.UnitPrice * qtyToReturn);
                var productId = existingItem.ProductId;
                var unitCost = existingItem.UnitCost;

                // 1) Parça satırını güncelle veya kaldır
                existingItem.QuantityUsed -= qtyToReturn;
                if (existingItem.QuantityUsed <= 0)
                {
                    job.ServiceJobItems.Remove(existingItem);
                    context.ServiceJobItems.Remove(existingItem);
                }

                // 2) Stok düşülmüşse stoğu ve StockTransaction hareketini geri yükle
                if (job.IsStockDeducted && productId.HasValue)
                {
                    var originalRef = $"SERVICE-JOB-{jobId}";
                    var priorWarehouseId = await context.StockTransactions.AsNoTracking()
                        .Where(st => st.ReferenceId == originalRef && st.ProductId == productId.Value && st.SourceWarehouseId != null)
                        .OrderByDescending(st => st.Date)
                        .Select(st => st.SourceWarehouseId)
                        .FirstOrDefaultAsync(cancellationToken);

                    Inventory? targetInventory = null;
                    if (priorWarehouseId.HasValue)
                    {
                        targetInventory = await context.Inventories
                            .FirstOrDefaultAsync(inv => inv.ProductId == productId.Value && inv.WarehouseId == priorWarehouseId.Value, cancellationToken);
                    }

                    targetInventory ??= await context.Inventories
                        .FirstOrDefaultAsync(inv => inv.ProductId == productId.Value, cancellationToken);

                    int? resolvedWarehouseId = targetInventory?.WarehouseId ?? priorWarehouseId;
                    if (targetInventory is not null)
                    {
                        targetInventory.Quantity += qtyToReturn;
                    }
                    else
                    {
                        var fallbackWarehouseId = await context.Warehouses.AsNoTracking()
                            .OrderBy(w => w.Id)
                            .Select(w => (int?)w.Id)
                            .FirstOrDefaultAsync(cancellationToken);
                        if (fallbackWarehouseId.HasValue)
                        {
                            resolvedWarehouseId = fallbackWarehouseId.Value;
                            context.Inventories.Add(new Inventory
                            {
                                ProductId = productId.Value,
                                WarehouseId = fallbackWarehouseId.Value,
                                Quantity = qtyToReturn
                            });
                        }
                    }

                    var product = await context.Products.FirstOrDefaultAsync(p => p.Id == productId.Value, cancellationToken);
                    if (product is not null)
                    {
                        product.TotalStockQuantity += qtyToReturn;
                    }

                    context.StockTransactions.Add(new StockTransaction
                    {
                        ProductId = productId.Value,
                        TargetWarehouseId = resolvedWarehouseId,
                        Quantity = qtyToReturn,
                        UnitCost = unitCost,
                        TransactionType = StockTransactionType.ReturnFromCustomer,
                        Description = $"İş Emri #{jobId} parça iade/telafi: {cleanReason}",
                        ReferenceId = $"SERVICE-JOB-{jobId}-RET",
                        Date = nowUtc,
                        UserId = actor
                    });
                }

                // 3) İş emri toplam tutarını yeniden hesapla ve cariye ters alacak/mahsup kaydı ekle (silme YOK)
                var materialTotal = job.ServiceJobItems.Sum(i => i.UnitPrice * i.QuantityUsed);
                var recomputedTotal = FinancialCalculator.RoundMoney(
                    Math.Max(0m, materialTotal + job.LaborCost + job.TaxAmount - job.DiscountAmount));
                job.TotalAmount = recomputedTotal;
                job.Price = recomputedTotal;

                var existingDebit = await context.Transactions
                    .Where(t => t.ServiceJobId == jobId && t.Type == TransactionType.Debt)
                    .OrderByDescending(t => t.Date)
                    .FirstOrDefaultAsync(cancellationToken);

                if (existingDebit is not null && reversalAmount > 0m)
                {
                    existingDebit.RemainingAmount = FinancialCalculator.RoundMoney(
                        Math.Max(0m, existingDebit.RemainingAmount - reversalAmount));

                    context.Transactions.Add(new Transaction
                    {
                        CustomerId = job.CustomerId,
                        ServiceJobId = jobId,
                        Amount = reversalAmount,
                        RemainingAmount = 0m,
                        Date = nowUtc,
                        Type = TransactionType.CreditNote,
                        Description = $"İş Emri #{jobId} Parça İade/Telafi Mahsubu ({productName} x{qtyToReturn})",
                        DetailedNote = cleanReason,
                        RecordedByUser = actor
                    });
                }

                // 4) Zorunlu denetim izi
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = jobId,
                    Date = nowUtc,
                    Action = "PartReturnedOrAdjusted",
                    TechnicianNote = $"Parça İade/Telafi: {productName} x{qtyToReturn} — Gerekçe: {cleanReason}",
                    UserId = actor,
                    PerformedAt = nowUtc
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(job);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJob>($"Parça iade/telafi işlemi tamamlanamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobStatusChangeResult>> CompleteAsync(
        int jobId,
        decimal? laborCost,
        decimal? discountAmount,
        string? completionNote,
        string changedBy,
        CancellationToken cancellationToken = default) =>
        await ChangeStatusCoreAsync(
            jobId,
            JobStatus.Completed,
            laborCost,
            discountAmount,
            completionNote,
            changedBy,
            cancellationToken);

    public async Task<Result<ServiceJobQuoteConversionResult>> ConvertToQuoteAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobQuoteConversionResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobQuoteConversionResult>($"İş emri bulunamadı (ID: {jobId}).");
                }

                // Teklif oluşturma ön koşulları (§7): UI ile aynı kurallar servis tarafında
                // tekrar doğrulanır — yalnızca UI kontrolüne güvenilmez. Keşif raporu henüz
                // oluşturulmamışsa iş kaydındaki keşif alanları ve iş kalemleri esas alınır.
                var existingReport = await context.DiscoveryReports
                    .Include(r => r.Materials)
                    .FirstOrDefaultAsync(d => d.ServiceJobId == job.Id, cancellationToken);
                var effectiveNotes = existingReport?.TechnicalNotes ?? job.DiscoveryTechnicalNotes ?? job.TechnicianNotes;
                var effectiveSolution = existingReport?.RecommendedSolution ?? job.TechnicianNotes;
                var effectiveTechnician = existingReport?.TechnicianName ?? job.AssignedTechnician;
                int effectiveMaterialCount = existingReport is not null
                    ? existingReport.Materials.Count
                    : await context.ServiceJobItems.CountAsync(i => i.ServiceJobId == job.Id, cancellationToken);

                var missing = new List<string>();
                if (string.IsNullOrWhiteSpace(effectiveNotes)) missing.Add("Teknik tespit girilmedi");
                if (string.IsNullOrWhiteSpace(effectiveSolution)) missing.Add("Önerilen çözüm girilmedi");
                if (effectiveMaterialCount == 0) missing.Add("En az bir tahmini malzeme/hizmet kalemi girilmelidir");
                if (string.IsNullOrWhiteSpace(effectiveTechnician)) missing.Add("Keşfi tamamlayan teknisyen belirtilmedi");
                if (missing.Count > 0)
                {
                    return Result.Failure<ServiceJobQuoteConversionResult>(
                        "Teklif oluşturulamaz: " + string.Join("; ", missing));
                }

                var previousStatus = job.Status;
                if (job.IsConvertedToQuote || previousStatus == JobStatus.ConvertedToQuote)
                {
                    return Result.Failure<ServiceJobQuoteConversionResult>("Bu iş emri zaten teklife dönüştürülmüştür.");
                }

                var validation = _statusPolicy.ValidateTransition(previousStatus, JobStatus.ConvertedToQuote);
                if (validation.IsFailure)
                {
                    return Result.Failure<ServiceJobQuoteConversionResult>(validation.Error);
                }

                // 1. Keşif raporunu oluştur/güncelle (keşif verilerinin anlık görüntüsü)
                var now = DateTime.UtcNow;
                var items = await context.ServiceJobItems
                    .Where(i => i.ServiceJobId == job.Id)
                    .ToListAsync(cancellationToken);

                var productIds = items
                    .Where(i => i.ProductId.HasValue)
                    .Select(i => i.ProductId!.Value)
                    .Distinct()
                    .ToArray();
                var productNames = await context.Products
                    .Where(p => productIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.ProductName })
                    .ToDictionaryAsync(p => p.Id, p => p.ProductName, cancellationToken);

                var discovery = await context.DiscoveryReports
                    .FirstOrDefaultAsync(d => d.ServiceJobId == job.Id, cancellationToken);
                if (discovery is null)
                {
                    discovery = new DiscoveryReport { ServiceJobId = job.Id, CreatedDate = now };
                    context.DiscoveryReports.Add(discovery);
                    await context.SaveChangesAsync(cancellationToken);
                }

                discovery.TechnicalNotes = job.DiscoveryTechnicalNotes ?? job.TechnicianNotes;
                discovery.RecommendedSolution = job.TechnicianNotes;
                discovery.PhotoPathsJson = job.PhotoPathsJson;
                discovery.EstimatedLaborHours = job.EstimatedLaborHours;
                discovery.TechnicianName = job.AssignedTechnician;

                var oldDiscoveryMaterials = await context.DiscoveryMaterials
                    .Where(m => m.DiscoveryReportId == discovery.Id)
                    .ToListAsync(cancellationToken);
                context.DiscoveryMaterials.RemoveRange(oldDiscoveryMaterials);

                var createdMaterials = new List<DiscoveryMaterial>();
                foreach (var item in items)
                {
                    var material = new DiscoveryMaterial
                    {
                        DiscoveryReportId = discovery.Id,
                        ProductId = item.ProductId,
                        ProductName = item.ProductId.HasValue
                            ? productNames.GetValueOrDefault(item.ProductId.Value) ?? $"Ürün #{item.ProductId.Value}"
                            : "Açıklanan malzeme",
                        Quantity = item.QuantityUsed,
                        Notes = null
                    };
                    context.DiscoveryMaterials.Add(material);
                    createdMaterials.Add(material);
                }

                // 2. Teklif oluştur (yalnızca bir kez; ikinci çağrı yukarıdaki idempotentlik
                //    kontrolüyle reddedilir)
                var quote = new WorkOrderQuotation
                {
                    ServiceJobId = job.Id,
                    QuotationNumber = $"TEK-{now:yyyyMMdd}-{job.Id}",
                    Status = QuotationStatus.Draft,
                    IssuedDate = now,
                    ValidUntil = now.AddDays(15),
                    TaxRate = 20m,
                    Description = job.Description
                };
                context.WorkOrderQuotations.Add(quote);
                await context.SaveChangesAsync(cancellationToken);

                // 3. DiscoveryMaterials → QuotationItems kopyala (ürünlerin güncel fiyat ve KDV bilgileriyle)
                int itemSequence = 0;
                decimal subtotal = 0m;
                decimal taxTotal = 0m;
                foreach (var material in createdMaterials)
                {
                    decimal unitPrice = 0m;
                    decimal taxPercent = quote.TaxRate;
                    if (material.ProductId.HasValue)
                    {
                        var prod = await context.Products.FindAsync([material.ProductId.Value], cancellationToken);
                        if (prod != null)
                        {
                            unitPrice = prod.SalePrice > 0 ? prod.SalePrice : (prod.PurchasePrice > 0 ? prod.PurchasePrice : 0m);
                            if (prod.VatRate > 0)
                            {
                                taxPercent = prod.VatRate;
                            }
                        }
                    }

                    decimal lineNet = unitPrice * material.Quantity;
                    decimal lineTax = lineNet * (taxPercent / 100m);
                    subtotal += lineNet;
                    taxTotal += lineTax;

                    context.QuotationItems.Add(new QuotationItem
                    {
                        QuotationId = quote.Id,
                        ProductId = material.ProductId,
                        ProductName = material.ProductName,
                        Quantity = material.Quantity,
                        UnitPrice = unitPrice,
                        DiscountPercent = 0m,
                        TaxPercent = taxPercent,
                        LineTotal = lineNet,
                        Sequence = itemSequence++
                    });
                }

                quote.TaxAmount = taxTotal;
                quote.TotalAmount = subtotal + taxTotal;

                // 4. İş emri durumunu ConvertedToQuote yap
                job.Status = JobStatus.ConvertedToQuote;
                job.IsConvertedToQuote = true;
                job.ModifiedDate = now;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.ConvertedToQuote,
                    TechnicianNote = $"Keşif kaydı teklife dönüştürüldü (Teklif #{quote.Id}, No: {quote.QuotationNumber}, {createdMaterials.Count} kalem kopyalandı).",
                    Action = "ConvertedToQuote",
                    Notes = $"Önceki durum: {previousStatus}",
                    UserId = NormalizeUser(changedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobQuoteConversionResult(
                    job.Id, job.CustomerId, previousStatus, job.Status));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobQuoteConversionResult>($"İş emri teklife dönüştürülemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<DiscoverySaveResult>> SaveDiscoveryAsync(
        SaveDiscoveryRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<DiscoverySaveResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<DiscoverySaveResult>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                var now = DateTime.UtcNow;
                var report = await context.DiscoveryReports
                    .Include(r => r.Materials)
                    .FirstOrDefaultAsync(r => r.ServiceJobId == job.Id, cancellationToken);
                bool isNew = report is null;
                if (report is null)
                {
                    report = new DiscoveryReport { ServiceJobId = job.Id, CreatedDate = now };
                    context.DiscoveryReports.Add(report);
                    await context.SaveChangesAsync(cancellationToken);
                }

                report.TechnicalNotes = NormalizeOptional(request.TechnicalNotes);
                report.RecommendedSolution = NormalizeOptional(request.RecommendedSolution);
                report.EstimatedLaborHours = Math.Max(0, request.EstimatedLaborHours);
                report.TechnicianName = NormalizeOptional(request.TechnicianName);
                report.PhotoPathsJson = request.PhotoPaths is { Count: > 0 }
                    ? System.Text.Json.JsonSerializer.Serialize(request.PhotoPaths)
                    : null;

                // Malzemeler: diff tabanlı güncelleme (ID korunarak). Boş adı olan satırlar
                // teklif düzenleyiciyle aynı kural gereği yok sayılır (geçersiz satır NRE üretmez).
                var validMaterials = request.Materials
                    .Where(m => !string.IsNullOrWhiteSpace(m.ProductName))
                    .ToList();
                var existingMaterials = report.Materials.ToList();
                var existingById = existingMaterials.ToDictionary(m => m.Id);
                var retainedIds = new HashSet<int>();
                foreach (var input in validMaterials)
                {
                    if (input.Id.HasValue && existingById.TryGetValue(input.Id.Value, out var existing))
                    {
                        existing.ProductId = input.ProductId;
                        existing.ProductName = input.ProductName.Trim();
                        existing.Quantity = Math.Max(0, input.Quantity);
                        existing.Notes = NormalizeOptional(input.Notes);
                        retainedIds.Add(input.Id.Value);
                    }
                    else
                    {
                        context.DiscoveryMaterials.Add(new DiscoveryMaterial
                        {
                            DiscoveryReportId = report.Id,
                            ProductId = input.ProductId,
                            ProductName = input.ProductName.Trim(),
                            Quantity = Math.Max(0, input.Quantity),
                            Notes = NormalizeOptional(input.Notes)
                        });
                    }
                }
                foreach (var removed in existingMaterials.Where(m => !retainedIds.Contains(m.Id)))
                {
                    context.DiscoveryMaterials.Remove(removed);
                }

                // Ziyaretler: diff tabanlı güncelleme
                var existingVisits = await context.DiscoveryVisits
                    .Where(v => v.ServiceJobId == job.Id)
                    .ToListAsync(cancellationToken);
                var visitsById = existingVisits.ToDictionary(v => v.Id);
                var retainedVisitIds = new HashSet<int>();
                foreach (var input in request.Visits)
                {
                    if (input.Id.HasValue && visitsById.TryGetValue(input.Id.Value, out var existingVisit))
                    {
                        existingVisit.VisitDate = input.VisitDate == default ? now : input.VisitDate;
                        existingVisit.TechnicianName = NormalizeOptional(input.TechnicianName);
                        existingVisit.Notes = NormalizeOptional(input.Notes);
                        existingVisit.PhotoPathsJson = input.PhotoPaths is { Count: > 0 }
                            ? System.Text.Json.JsonSerializer.Serialize(input.PhotoPaths)
                            : null;
                        retainedVisitIds.Add(input.Id.Value);
                    }
                    else
                    {
                        context.DiscoveryVisits.Add(new DiscoveryVisit
                        {
                            ServiceJobId = job.Id,
                            VisitDate = input.VisitDate == default ? now : input.VisitDate,
                            TechnicianName = NormalizeOptional(input.TechnicianName),
                            Notes = NormalizeOptional(input.Notes),
                            PhotoPathsJson = input.PhotoPaths is { Count: > 0 }
                                ? System.Text.Json.JsonSerializer.Serialize(input.PhotoPaths)
                                : null,
                            CreatedDate = now
                        });
                    }
                }
                foreach (var removed in existingVisits.Where(v => !retainedVisitIds.Contains(v.Id)))
                {
                    context.DiscoveryVisits.Remove(removed);
                }

                // İş emrinin keşif alanlarını raporla senkronize et (listeleme/görünüm tutarlılığı)
                job.DiscoveryTechnicalNotes = report.TechnicalNotes;
                job.PhotoPathsJson = report.PhotoPathsJson;
                job.EstimatedLaborHours = report.EstimatedLaborHours;
                job.ModifiedDate = now;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = null,
                    TechnicianNote = isNew
                        ? $"Keşif raporu oluşturuldu ({request.Materials.Count} malzeme, {request.Visits.Count} ziyaret)."
                        : $"Keşif raporu güncellendi ({request.Materials.Count} malzeme, {request.Visits.Count} ziyaret).",
                    Action = isNew ? "DiscoveryCreated" : "DiscoveryUpdated",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new DiscoverySaveResult(report.Id));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<DiscoverySaveResult>($"Keşif kaydı kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobStatusChangeResult>> CompleteDiscoveryAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"İş emri bulunamadı (ID: {jobId}).");
                }

                // Keşif tamamlama doğrulaması: rapor var mı, teknik notlar yeterli mi, malzeme/ziyaret kaydı var mı?
                var report = await context.DiscoveryReports
                    .Include(r => r.Materials)
                    .FirstOrDefaultAsync(r => r.ServiceJobId == job.Id, cancellationToken);
                if (report is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Keşif raporu bulunamadı. Önce keşif kaydını oluşturup kaydedin.");
                }
                if (string.IsNullOrWhiteSpace(report.TechnicalNotes) && string.IsNullOrWhiteSpace(report.RecommendedSolution))
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Keşif tamamlamak için teknik tespit notları veya önerilen çözüm girilmelidir.");
                }
                int materialCount = report.Materials.Count;
                int visitCount = await context.DiscoveryVisits.CountAsync(v => v.ServiceJobId == job.Id, cancellationToken);
                if (materialCount == 0 && visitCount == 0)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Keşif tamamlamak için en az bir tahmini malzeme veya bir ziyaret kaydı girilmelidir.");
                }

                var previousStatus = job.Status;
                if (previousStatus == JobStatus.DiscoveryCompleted)
                {
                    return Result.Success(new ServiceJobStatusChangeResult(
                        job.Id, previousStatus, job.Status, job.CompletedDate));
                }

                var validation = _statusPolicy.ValidateTransition(previousStatus, JobStatus.DiscoveryCompleted);
                if (validation.IsFailure)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(validation.Error);
                }

                var now = DateTime.UtcNow;
                job.Status = JobStatus.DiscoveryCompleted;
                job.ModifiedDate = now;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.DiscoveryCompleted,
                    TechnicianNote = $"Keşif tamamlandı ({materialCount} malzeme, {visitCount} ziyaret). Teklif oluşturmaya hazır.",
                    Action = "DiscoveryCompleted",
                    Notes = $"Önceki durum: {previousStatus}",
                    UserId = NormalizeUser(changedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id, previousStatus, job.Status, job.CompletedDate));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"Keşif tamamlanamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<WorkOrderQuotationResult>> UpdateQuotationAsync(
        UpdateWorkOrderQuotationRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<WorkOrderQuotationResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var quote = await context.WorkOrderQuotations
                    .Include(q => q.Items)
                    .FirstOrDefaultAsync(q => q.Id == request.QuotationId, cancellationToken);
                if (quote is null)
                {
                    return Result.Failure<WorkOrderQuotationResult>($"Teklif bulunamadı (ID: {request.QuotationId}).");
                }

                if (quote.Status is QuotationStatus.Accepted or QuotationStatus.Rejected
                    or QuotationStatus.Cancelled or QuotationStatus.Expired)
                {
                    return Result.Failure<WorkOrderQuotationResult>(
                        "Kabul edilmiş, reddedilmiş veya iptal edilmiş teklif düzenlenemez.");
                }

                quote.Description = NormalizeOptional(request.Description);
                quote.Warranty = NormalizeOptional(request.Warranty);
                quote.DeliveryTime = NormalizeOptional(request.DeliveryTime);
                quote.PaymentTerms = NormalizeOptional(request.PaymentTerms);
                quote.LaborCost = Math.Max(0m, request.LaborCost);
                quote.ShippingCost = Math.Max(0m, request.ShippingCost);
                quote.DiscountAmount = Math.Max(0m, request.DiscountAmount);
                quote.TaxRate = Math.Max(0m, request.TaxRate);

                // Diff tabanlı kalem güncellemesi: mevcut satırlar ID korunarak güncellenir,
                // yeni satırlar eklenir, listeden çıkarılanlar silinir (sil-yeniden-oluştur yerine).
                var validItems = request.Items
                    .Where(item => item.Quantity > 0 && !string.IsNullOrWhiteSpace(item.ProductName))
                    .ToList();

                // Yeni eklenen kalemler EF ilişki düzeltmesiyle quote.Items navigasyonuna anında
                // eklenir; silinecekler orijinal yüklü koleksiyondan önceden yakalanır (yeni satırlar silinmez).
                var existingItems = quote.Items.ToList();
                var existingById = existingItems.ToDictionary(item => item.Id);
                var retainedIds = new HashSet<int>();
                foreach (var item in validItems)
                {
                    var unitPrice = Math.Max(0m, item.UnitPrice);
                    var discountPercent = Math.Max(0m, item.DiscountPercent);
                    var taxPercent = Math.Max(0m, item.TaxPercent);
                    var lineNet = Math.Round(item.Quantity * unitPrice * (1m - discountPercent / 100m), 2);

                    if (item.Id.HasValue && existingById.TryGetValue(item.Id.Value, out var existingItem))
                    {
                        existingItem.ProductId = item.ProductId;
                        existingItem.ProductName = item.ProductName.Trim();
                        existingItem.Quantity = item.Quantity;
                        existingItem.UnitPrice = unitPrice;
                        existingItem.DiscountPercent = discountPercent;
                        existingItem.TaxPercent = taxPercent;
                        existingItem.LineTotal = lineNet;
                        existingItem.Sequence = item.Sequence;
                        retainedIds.Add(item.Id.Value);
                    }
                    else
                    {
                        context.QuotationItems.Add(new QuotationItem
                        {
                            QuotationId = quote.Id,
                            ProductId = item.ProductId,
                            ProductName = item.ProductName.Trim(),
                            Quantity = item.Quantity,
                            UnitPrice = unitPrice,
                            DiscountPercent = discountPercent,
                            TaxPercent = taxPercent,
                            LineTotal = lineNet,
                            Sequence = item.Sequence
                        });
                    }
                }

                foreach (var removed in existingItems.Where(item => !retainedIds.Contains(item.Id)))
                {
                    context.QuotationItems.Remove(removed);
                }

                // Satır bazlı KDV: her satır kendi TaxPercent oranıyla vergilendirilir;
                // Largest Remainder ve kuruş dengelemesi FinancialCalculator ile kuruşu kuruşuna yapılır.
                var calcInputs = validItems.Select(item => new LineCalculationInput(
                    item.Id,
                    item.ProductId,
                    item.ProductName,
                    item.Quantity,
                    Math.Max(0m, item.UnitPrice),
                    Math.Max(0m, item.DiscountPercent),
                    Math.Max(0m, item.TaxPercent)
                )).ToList();

                var calcResult = FinancialCalculator.CalculateMultiLine(
                    calcInputs,
                    quote.DiscountAmount,
                    quote.LaborCost,
                    quote.ShippingCost,
                    applyDiscountBeforeTax: false);

                quote.TaxAmount = calcResult.TaxTotal;
                quote.TotalAmount = calcResult.GrandTotal;

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<WorkOrderQuotationResult>($"Teklif güncellenemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<WorkOrderQuotationResult>> SendQuotationAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<WorkOrderQuotationResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var quote = await context.WorkOrderQuotations
                    .FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);
                if (quote is null)
                {
                    return Result.Failure<WorkOrderQuotationResult>($"Teklif bulunamadı (ID: {quotationId}).");
                }

                if (quote.Status == QuotationStatus.Sent)
                {
                    // Zaten gönderilmiş — tekrarlanan gönderim idempotent başarıdır (tarih korunur).
                    return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
                }

                if (quote.Status is QuotationStatus.Accepted or QuotationStatus.Rejected
                    or QuotationStatus.Cancelled or QuotationStatus.Expired)
                {
                    return Result.Failure<WorkOrderQuotationResult>(
                        $"{quote.Status} durumundaki teklif gönderilemez.");
                }

                quote.Status = QuotationStatus.Sent;
                quote.SentDate = DateTime.UtcNow;

                await AppendWorkflowHistoryAsync(
                    context,
                    quote.ServiceJobId,
                    $"Teklif {quote.QuotationNumber} müşteriye gönderildi.",
                    "QuotationSent",
                    changedBy,
                    cancellationToken);

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<WorkOrderQuotationResult>($"Teklif gönderilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<WorkOrderQuotationResult>> AcceptQuotationAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<WorkOrderQuotationResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var quote = await context.WorkOrderQuotations
                    .FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);
                if (quote is null)
                {
                    return Result.Failure<WorkOrderQuotationResult>($"Teklif bulunamadı (ID: {quotationId}).");
                }

                if (quote.Status == QuotationStatus.Accepted)
                {
                    return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
                }

                if (quote.Status is QuotationStatus.Rejected or QuotationStatus.Cancelled or QuotationStatus.Expired)
                {
                    return Result.Failure<WorkOrderQuotationResult>(
                        $"{quote.Status} durumundaki teklif kabul edilemez.");
                }

                quote.Status = QuotationStatus.Accepted;
                quote.AcceptedAt = DateTime.UtcNow;

                await AppendWorkflowHistoryAsync(
                    context,
                    quote.ServiceJobId,
                    "Teklif müşteri tarafından kabul edildi.",
                    "QuotationAccepted",
                    changedBy,
                    cancellationToken);

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<WorkOrderQuotationResult>($"Teklif kabul edilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<WorkOrderQuotationResult>> RejectQuotationAsync(
        int quotationId,
        string? reason,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<WorkOrderQuotationResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var quote = await context.WorkOrderQuotations
                    .FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);
                if (quote is null)
                {
                    return Result.Failure<WorkOrderQuotationResult>($"Teklif bulunamadı (ID: {quotationId}).");
                }

                if (quote.Status is QuotationStatus.Accepted or QuotationStatus.Rejected
                    or QuotationStatus.Cancelled or QuotationStatus.Expired)
                {
                    return Result.Failure<WorkOrderQuotationResult>(
                        $"{quote.Status} durumundaki teklif reddedilemez.");
                }

                quote.Status = QuotationStatus.Rejected;
                quote.RejectedAt = DateTime.UtcNow;
                quote.RejectionReason = NormalizeOptional(reason);

                await AppendWorkflowHistoryAsync(
                    context,
                    quote.ServiceJobId,
                    string.IsNullOrWhiteSpace(reason)
                        ? "Teklif reddedildi."
                        : $"Teklif reddedildi: {reason.Trim()}",
                    "QuotationRejected",
                    changedBy,
                    cancellationToken);

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new WorkOrderQuotationResult(quote.Id, quote.Status, quote.TotalAmount));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<WorkOrderQuotationResult>($"Teklif reddedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<QuotationRevisionResult>> CreateRevisionAsync(
        int quotationId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<QuotationRevisionResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var source = await context.WorkOrderQuotations
                    .Include(q => q.Items)
                    .FirstOrDefaultAsync(q => q.Id == quotationId, cancellationToken);
                if (source is null)
                {
                    return Result.Failure<QuotationRevisionResult>($"Teklif bulunamadı (ID: {quotationId}).");
                }

                if (source.Status == QuotationStatus.Draft)
                {
                    return Result.Failure<QuotationRevisionResult>(
                        "Taslak teklif doğrudan düzenlenebilir; revizyon oluşturmaya gerek yok.");
                }

                // Tekrarlanan çağrılarda mükerrer revizyon oluşmasını engelle: bekleyen taslak revizyon varsa reddet.
                var hasPendingRevision = await context.WorkOrderQuotations.AnyAsync(
                    q => q.ParentQuotationId == source.Id && q.Status == QuotationStatus.Draft,
                    cancellationToken);
                if (hasPendingRevision)
                {
                    return Result.Failure<QuotationRevisionResult>(
                        "Bu teklif için bekleyen (Taslak) bir revizyon zaten var; önce onu düzenleyin.");
                }

                var now = DateTime.UtcNow;
                var revision = new WorkOrderQuotation
                {
                    ServiceJobId = source.ServiceJobId,
                    ParentQuotationId = source.Id,
                    RevisionNumber = source.RevisionNumber + 1,
                    QuotationNumber = source.QuotationNumber,
                    Status = QuotationStatus.Draft,
                    IssuedDate = now,
                    ValidUntil = source.ValidUntil ?? now.AddDays(15),
                    Description = source.Description,
                    Warranty = source.Warranty,
                    DeliveryTime = source.DeliveryTime,
                    PaymentTerms = source.PaymentTerms,
                    LaborCost = source.LaborCost,
                    ShippingCost = source.ShippingCost,
                    DiscountAmount = source.DiscountAmount,
                    TaxRate = source.TaxRate
                };
                context.WorkOrderQuotations.Add(revision);
                await context.SaveChangesAsync(cancellationToken);

                // Kalemler sırayla kopyalanır; kaynak kalemler değişmeden kalır.
                var sourceItems = source.Items.OrderBy(i => i.Sequence).ThenBy(i => i.Id).ToList();
                foreach (var item in sourceItems)
                {
                    context.QuotationItems.Add(new QuotationItem
                    {
                        QuotationId = revision.Id,
                        ProductId = item.ProductId,
                        ProductName = item.ProductName,
                        Quantity = item.Quantity,
                        UnitPrice = item.UnitPrice,
                        DiscountPercent = item.DiscountPercent,
                        TaxPercent = item.TaxPercent,
                        LineTotal = item.LineTotal,
                        Sequence = item.Sequence
                    });
                }

                // Toplamlar aynı satır bazlı mantıkla yeniden hesaplanır.
                decimal itemsNet = sourceItems.Sum(i => i.LineTotal);
                decimal itemsTax = sourceItems.Sum(i => Math.Round(i.LineTotal * i.TaxPercent / 100m, 2));
                decimal netTotal = itemsNet - revision.DiscountAmount + revision.LaborCost + revision.ShippingCost;
                revision.TaxAmount = Math.Round(itemsTax, 2);
                revision.TotalAmount = Math.Round(netTotal + revision.TaxAmount, 2);

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = source.ServiceJobId,
                    Date = now,
                    JobStatusChange = null,
                    TechnicianNote = $"Teklif #{source.QuotationNumber} için Revizyon {revision.RevisionNumber} oluşturuldu (Teklif #{revision.Id}).",
                    Action = "QuotationRevisionCreated",
                    Notes = $"Kaynak teklif: {source.Id} (durum: {source.Status})",
                    UserId = NormalizeUser(changedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new QuotationRevisionResult(revision.Id, revision.RevisionNumber));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<QuotationRevisionResult>($"Teklif revizyonu oluşturulamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobStatusChangeResult>> PlanInstallationAsync(
        PlanInstallationRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                var previousStatus = job.Status;
                var validation = _statusPolicy.ValidateTransition(previousStatus, JobStatus.InstallationPlanned);
                if (validation.IsFailure)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(validation.Error);
                }

                // Montaj yalnızca kabul edilmiş teklif için planlanabilir
                var quote = await context.WorkOrderQuotations
                    .Where(q => q.ServiceJobId == job.Id)
                    .OrderByDescending(q => q.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (quote is null || quote.Status != QuotationStatus.Accepted)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Montaj yalnızca kabul edilmiş teklif için planlanabilir. Önce teklifi kabul edin.");
                }

                var now = DateTime.UtcNow;
                var installation = await context.InstallationOrders
                    .FirstOrDefaultAsync(i => i.ServiceJobId == job.Id, cancellationToken);
                if (installation is null)
                {
                    installation = new InstallationOrder
                    {
                        ServiceJobId = job.Id,
                        QuotationId = quote.Id,
                        CreatedDate = now
                    };
                    context.InstallationOrders.Add(installation);
                    await context.SaveChangesAsync(cancellationToken);

                    // QuotationItems → InstallationMaterials kopyala
                    var quoteItems = await context.QuotationItems
                        .Where(i => i.QuotationId == quote.Id)
                        .ToListAsync(cancellationToken);
                    foreach (var item in quoteItems)
                    {
                        context.InstallationMaterials.Add(new InstallationMaterial
                        {
                            InstallationOrderId = installation.Id,
                            ProductId = item.ProductId,
                            ProductName = item.ProductName,
                            Quantity = item.Quantity,
                            UnitPrice = item.UnitPrice,
                            Notes = null
                        });
                    }

                    context.InstallationTasks.Add(new InstallationTask
                    {
                        InstallationOrderId = installation.Id,
                        Title = "Montaj öncesi saha kontrolü",
                        Description = "Montaj yapılacak bölgenin hazırlığı kontrol edilir."
                    });
                    context.InstallationTasks.Add(new InstallationTask
                    {
                        InstallationOrderId = installation.Id,
                        Title = "Cihaz montajı ve kablolama",
                        Description = "Cihazlar kurulur ve kablolama tamamlanır."
                    });
                    context.InstallationTasks.Add(new InstallationTask
                    {
                        InstallationOrderId = installation.Id,
                        Title = "Sistem testi ve devreye alma",
                        Description = "Sistem test edilir ve müşteriye teslim edilir."
                    });
                }
                else
                {
                    installation.QuotationId = quote.Id;
                }

                installation.TechnicianId = request.TechnicianId ?? job.AssignedTechnicianId;
                installation.TechnicianName = request.TechnicianName ?? job.AssignedTechnician;
                installation.InstallationDate = request.InstallationDate;
                installation.Notes = request.Notes;

                job.AssignedTechnicianId = installation.TechnicianId;
                job.AssignedUserId = installation.TechnicianId ?? job.AssignedUserId;
                job.AssignedTechnician = installation.TechnicianName;
                job.Status = JobStatus.InstallationPlanned;
                job.ModifiedDate = now;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.InstallationPlanned,
                    TechnicianNote = $"Montaj planlandı (Montaj emri #{installation.Id}, Teknisyen: {installation.TechnicianName ?? "Atanmadı"}).",
                    Action = "InstallationPlanned",
                    Notes = $"Önceki durum: {previousStatus} | Teklif: {quote.QuotationNumber}",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id, previousStatus, job.Status, job.CompletedDate));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"Montaj planlanamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<InstallationSaveResult>> SaveInstallationAsync(
        SaveInstallationRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<InstallationSaveResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<InstallationSaveResult>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                var installation = await context.InstallationOrders
                    .Include(i => i.Materials)
                    .Include(i => i.Tasks)
                    .FirstOrDefaultAsync(i => i.ServiceJobId == job.Id, cancellationToken);
                if (installation is null)
                {
                    return Result.Failure<InstallationSaveResult>(
                        "Montaj emri bulunamadı; önce montajı planlayın.");
                }

                var now = DateTime.UtcNow;

                // Başlık bilgileri
                installation.TechnicianId = request.TechnicianId ?? job.AssignedTechnicianId;
                installation.TechnicianName = NormalizeOptional(request.TechnicianName) ?? job.AssignedTechnician;
                installation.InstallationDate = request.InstallationDate;
                installation.Notes = NormalizeOptional(request.Notes);
                installation.LaborHours = Math.Max(0m, request.LaborHours);

                job.AssignedTechnicianId = installation.TechnicianId;
                job.AssignedUserId = installation.TechnicianId ?? job.AssignedUserId;
                job.AssignedTechnician = installation.TechnicianName;
                job.ModifiedDate = now;

                // Malzemeler: diff tabanlı güncelleme (ID korumalı). Boş adı olan satırlar yok sayılır.
                var validMaterials = request.Materials
                    .Where(m => !string.IsNullOrWhiteSpace(m.ProductName))
                    .ToList();
                var existingMaterials = installation.Materials.ToList();
                var materialsById = existingMaterials.ToDictionary(m => m.Id);
                var retainedMaterialIds = new HashSet<int>();
                foreach (var input in validMaterials)
                {
                    if (input.Id.HasValue && materialsById.TryGetValue(input.Id.Value, out var existing))
                    {
                        existing.ProductId = input.ProductId;
                        existing.ProductName = input.ProductName.Trim();
                        existing.Quantity = Math.Max(0m, input.Quantity);
                        existing.UnitPrice = Math.Max(0m, input.UnitPrice);
                        existing.Notes = NormalizeOptional(input.Notes);
                        retainedMaterialIds.Add(input.Id.Value);
                    }
                    else
                    {
                        context.InstallationMaterials.Add(new InstallationMaterial
                        {
                            InstallationOrderId = installation.Id,
                            ProductId = input.ProductId,
                            ProductName = input.ProductName.Trim(),
                            Quantity = Math.Max(0m, input.Quantity),
                            UnitPrice = Math.Max(0m, input.UnitPrice),
                            Notes = NormalizeOptional(input.Notes)
                        });
                    }
                }
                foreach (var removed in existingMaterials.Where(m => !retainedMaterialIds.Contains(m.Id)))
                {
                    context.InstallationMaterials.Remove(removed);
                }

                // Görevler: diff tabanlı güncelleme (tamamlanma durumu korunur)
                var validTasks = request.Tasks.Where(t => !string.IsNullOrWhiteSpace(t.Title)).ToList();
                var existingTasks = installation.Tasks.ToList();
                var tasksById = existingTasks.ToDictionary(t => t.Id);
                var retainedTaskIds = new HashSet<int>();
                foreach (var input in validTasks)
                {
                    if (input.Id.HasValue && tasksById.TryGetValue(input.Id.Value, out var existingTask))
                    {
                        existingTask.Title = input.Title.Trim();
                        existingTask.Description = NormalizeOptional(input.Description);
                        if (input.IsCompleted && !existingTask.IsCompleted)
                        {
                            existingTask.IsCompleted = true;
                            existingTask.CompletedAt = now;
                        }
                        else if (!input.IsCompleted)
                        {
                            existingTask.IsCompleted = false;
                            existingTask.CompletedAt = null;
                        }
                        retainedTaskIds.Add(input.Id.Value);
                    }
                    else
                    {
                        context.InstallationTasks.Add(new InstallationTask
                        {
                            InstallationOrderId = installation.Id,
                            Title = input.Title.Trim(),
                            Description = NormalizeOptional(input.Description),
                            IsCompleted = input.IsCompleted,
                            CompletedAt = input.IsCompleted ? now : null
                        });
                    }
                }
                foreach (var removed in existingTasks.Where(t => !retainedTaskIds.Contains(t.Id)))
                {
                    context.InstallationTasks.Remove(removed);
                }

                // Stok rezervasyonu: ProductId'li montaj malzemeleri, iş emri stok kalemlerine
                // senkronize edilir ve mevcut rezervasyon mekanizmasıyla ayrılır (çekme akışı).
                // Not: ServiceJobItem.QuantityUsed int olduğu için kesirli miktarlar üste yuvarlanır
                // (2.5m kablo → 3 adet rezerve); tüketim de aynı değer üzerinden yapılır, tutarlıdır.
                var stockItems = validMaterials
                    .Where(m => m.ProductId.HasValue && m.ProductId.Value > 0 && m.Quantity > 0)
                    .Select(m => new ServiceJobItem
                    {
                        ServiceJobId = job.Id,
                        ProductId = m.ProductId,
                        QuantityUsed = Math.Max(1, (int)Math.Ceiling(m.Quantity)),
                        UnitPrice = Math.Max(0m, m.UnitPrice),
                        UnitCost = 0m
                    })
                    .ToList();

                var oldStockItems = await context.ServiceJobItems
                    .Where(i => i.ServiceJobId == job.Id)
                    .ToListAsync(cancellationToken);
                context.ServiceJobItems.RemoveRange(oldStockItems);
                foreach (var item in stockItems) context.ServiceJobItems.Add(item);

                var reservationResult = await SynchronizeReservationsAsync(
                    context,
                    job,
                    stockItems,
                    NormalizeUser(request.ChangedBy),
                    cancellationToken);
                if (reservationResult.IsFailure)
                {
                    await RollbackIfPresentAsync(transaction, cancellationToken);
                    return Result.Failure<InstallationSaveResult>(reservationResult.Error);
                }

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = null,
                    TechnicianNote = $"Montaj emri güncellendi ({validMaterials.Count} malzeme, {validTasks.Count} görev, {validTasks.Count(t => t.IsCompleted)} görev tamam).",
                    Action = "InstallationUpdated",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new InstallationSaveResult(installation.Id));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<InstallationSaveResult>($"Montaj emri kaydedilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<ServiceJobStatusChangeResult>> CompleteInstallationAsync(
        CompleteInstallationRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                var previousStatus = job.Status;
                var validation = _statusPolicy.ValidateTransition(previousStatus, JobStatus.InstallationCompleted);
                if (validation.IsFailure)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(validation.Error);
                }

                var installation = await context.InstallationOrders
                    .Include(i => i.Materials)
                    .FirstOrDefaultAsync(i => i.ServiceJobId == job.Id, cancellationToken);
                if (installation is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Montaj emri bulunamadı; önce montaj planlanmalıdır.");
                }

                // Montaj tamamlama doğrulaması: en az bir malzeme ve işçilik saati > 0.
                int materialCount = installation.Materials.Count;
                if (materialCount == 0)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Montajı tamamlamak için en az bir malzeme girilmelidir.");
                }
                if (request.LaborHours <= 0m)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Montajı tamamlamak için işçilik saati (LaborHours) girilmelidir.");
                }

                var now = DateTime.UtcNow;

                // Stok tüketimi ve müşteri aktivitesi (varsa rezervasyonlardan)
                var completion = await ApplyStockCompletionAsync(context, job, cancellationToken);
                if (completion.IsFailure)
                {
                    await RollbackIfPresentAsync(transaction, cancellationToken);
                    return Result.Failure<ServiceJobStatusChangeResult>(completion.Error);
                }

                job.CompletedDate = now;
                job.RepairStatus = RepairStatus.Delivered;
                job.Status = JobStatus.InstallationCompleted;
                job.ModifiedDate = now;
                await ApplyCustomerCompletionAsync(context, job, NormalizeUser(request.ChangedBy), cancellationToken);

                // Gerçek kullanılan malzemeler / tamamlanma verileri montaj emrinde saklanır
                installation.CompletedAt = now;
                installation.CompletionTechnician = NormalizeOptional(request.CompletionTechnician) ?? job.AssignedTechnician;
                installation.DeliveryNote = NormalizeOptional(request.DeliveryNote);
                installation.CustomerSignature = request.CustomerSignature;
                installation.LaborHours = Math.Max(0m, request.LaborHours);

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.InstallationCompleted,
                    TechnicianNote = string.IsNullOrWhiteSpace(request.DeliveryNote)
                        ? "Montaj tamamlandı."
                        : $"Montaj tamamlandı: {request.DeliveryNote.Trim()}",
                    Action = "InstallationCompleted",
                    Notes = $"Önceki durum: {previousStatus}",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = now
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id, previousStatus, job.Status, job.CompletedDate));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"Montaj tamamlanamadı: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// İşi teslim eder (Paket 7): teslim kaydı oluşturur/günceller, ödeme bilgilerini saklar
    /// ve işi Delivered durumuna alır. Doğrulama: durum geçişi (InstallationCompleted → Delivered)
    /// ve ödeme tutarlılığı — kısmi/ödenmiş durumda tahsilat tutarı &gt; 0, ödenmemiş durumda 0 olmalı.
    /// </summary>
    public async Task<Result<ServiceJobStatusChangeResult>> CompleteDeliveryAsync(
        CompleteDeliveryRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == request.JobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"İş emri bulunamadı (ID: {request.JobId}).");
                }

                // Ödeme tutarlılığı doğrulaması (teslim edilmiş kayıtlarda güncelleme için de geçerli)
                if (request.PaidAmount < 0m)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>("Tahsilat tutarı negatif olamaz.");
                }
                if (request.PaymentStatus == PaymentStatus.Unpaid && request.PaidAmount > 0m)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Ödeme durumu 'Tahsilat Bekleniyor' iken tahsilat tutarı girilemez; önce ödeme durumunu güncelleyin.");
                }
                if (request.PaymentStatus != PaymentStatus.Unpaid && request.PaidAmount <= 0m)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(
                        "Kısmi ödendi / ödendi durumu için tahsilat tutarı girilmelidir.");
                }

                var previousStatus = job.Status;
                bool isNewDelivery = previousStatus != JobStatus.Delivered;

                if (isNewDelivery)
                {
                    var validation = _statusPolicy.ValidateTransition(previousStatus, JobStatus.Delivered);
                    if (validation.IsFailure)
                    {
                        return Result.Failure<ServiceJobStatusChangeResult>(validation.Error);
                    }
                }

                var now = DateTime.UtcNow;
                var delivery = await context.JobDeliveries
                    .FirstOrDefaultAsync(d => d.ServiceJobId == job.Id, cancellationToken);
                if (delivery is null)
                {
                    delivery = new JobDelivery { ServiceJobId = job.Id, CreatedDate = now };
                    context.JobDeliveries.Add(delivery);
                }

                delivery.DeliveryDate = now;
                delivery.DeliveredBy = NormalizeOptional(request.DeliveredBy);
                delivery.DeliveryNote = NormalizeOptional(request.DeliveryNote);
                delivery.CustomerSignature = string.IsNullOrWhiteSpace(request.CustomerSignature)
                    ? null
                    : request.CustomerSignature;
                delivery.PaymentStatus = request.PaymentStatus;
                delivery.PaymentMethod = request.PaymentMethod;
                delivery.PaidAmount = request.PaidAmount;
                delivery.InvoiceNumber = NormalizeOptional(request.InvoiceNumber);

                // Stok daha önce düşülmemişse stok düşümünü yap (İdempotent!)
                if (!job.IsStockDeducted)
                {
                    var completion = await ApplyStockCompletionAsync(context, job, cancellationToken);
                    if (completion.IsFailure)
                    {
                        await RollbackIfPresentAsync(transaction, cancellationToken);
                        return Result.Failure<ServiceJobStatusChangeResult>(completion.Error);
                    }
                }

                // Cari borçlandırma ve teslimat tahsilatını tek merkezden işle (İdempotent!)
                await ApplyCustomerCompletionAsync(
                    context,
                    job,
                    NormalizeUser(request.ChangedBy),
                    cancellationToken,
                    request.PaidAmount,
                    request.PaymentMethod);

                job.Status = JobStatus.Delivered;
                job.CompletedDate ??= now;
                job.IsCustomerApproved = true;
                job.CustomerSignature = delivery.CustomerSignature ?? job.CustomerSignature;
                job.ModifiedDate = now;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.Delivered,
                    TechnicianNote = $"İş teslim edildi. Ödeme: {PaymentStatusLabels.Map(request.PaymentStatus)} ({request.PaidAmount:N2} ₺).",
                    Action = "DeliveryCompleted",
                    Notes = isNewDelivery ? $"Önceki durum: {previousStatus}" : "Teslim kaydı güncellendi (ödeme).",
                    UserId = NormalizeUser(request.ChangedBy),
                    PerformedAt = now
                });

                // Otomatik Müşteri Demirbaş (Asset) ve Garanti Kaydı
                if (job.CustomerId > 0)
                {
                    if (!string.IsNullOrWhiteSpace(job.SerialNumber))
                    {
                        string sn = job.SerialNumber.Trim();
                        bool exists = await context.CustomerAssets.AnyAsync(
                            a => a.CustomerId == job.CustomerId && a.SerialNumber == sn, cancellationToken);
                        if (!exists)
                        {
                            var warrantyMonths = job.PartWarrantyMonths.HasValue && job.PartWarrantyMonths.Value > 0
                                ? job.PartWarrantyMonths.Value
                                : 24;
                            var asset = new CustomerAsset
                            {
                                CustomerId = job.CustomerId,
                                Category = job.JobCategory,
                                Brand = !string.IsNullOrWhiteSpace(job.DeviceBrand) ? job.DeviceBrand.Trim() : "Cihaz",
                                Model = !string.IsNullOrWhiteSpace(job.DeviceModel) ? job.DeviceModel.Trim() : job.Title,
                                SerialNumber = sn,
                                Status = AssetStatus.Active,
                                CreatedDate = now,
                                InstalledDateUtc = now,
                                WarrantyEndDateUtc = now.AddMonths(warrantyMonths)
                            };
                            context.CustomerAssets.Add(asset);
                            await context.SaveChangesAsync(cancellationToken);
                            job.CustomerAssetId = asset.Id;
                        }
                    }

                    var installMaterials = await context.InstallationMaterials
                        .Where(m => m.InstallationOrder != null && m.InstallationOrder.ServiceJobId == job.Id)
                        .ToListAsync(cancellationToken);

                    foreach (var mat in installMaterials)
                    {
                        if (!string.IsNullOrWhiteSpace(mat.Notes))
                        {
                            string note = mat.Notes.Trim();
                            string? serial = null;
                            if (note.StartsWith("SN:", StringComparison.OrdinalIgnoreCase))
                                serial = note.Substring(3).Trim();
                            else if (note.StartsWith("SN", StringComparison.OrdinalIgnoreCase))
                                serial = note.Substring(2).Trim();
                            else if (note.StartsWith("Seri No:", StringComparison.OrdinalIgnoreCase))
                                serial = note.Substring(8).Trim();
                            else if (note.StartsWith("Seri:", StringComparison.OrdinalIgnoreCase))
                                serial = note.Substring(5).Trim();

                            if (!string.IsNullOrWhiteSpace(serial))
                            {
                                bool exists = await context.CustomerAssets.AnyAsync(
                                    a => a.CustomerId == job.CustomerId && a.SerialNumber == serial, cancellationToken);
                                if (!exists)
                                {
                                    var matWarrantyMonths = job.PartWarrantyMonths.HasValue && job.PartWarrantyMonths.Value > 0
                                        ? job.PartWarrantyMonths.Value
                                        : 24;
                                    context.CustomerAssets.Add(new CustomerAsset
                                    {
                                        CustomerId = job.CustomerId,
                                        Category = job.JobCategory,
                                        Brand = "Montaj",
                                        Model = mat.ProductName,
                                        SerialNumber = serial,
                                        Status = AssetStatus.Active,
                                        CreatedDate = now,
                                        InstalledDateUtc = now,
                                        WarrantyEndDateUtc = now.AddMonths(matWarrantyMonths)
                                    });
                                }
                            }
                        }
                    }
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id, previousStatus, job.Status, job.CompletedDate));
            }
            catch (DbUpdateConcurrencyException)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>(ConcurrencyConflictMessage);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"İş teslim edilemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// İş emri tarihçesine akış odaklı bir kayıt ekler (kaydetme çağrıyı yapan tarafa aittir).
    /// </summary>
    private static async Task AppendWorkflowHistoryAsync(
        AppDbContext context,
        int serviceJobId,
        string note,
        string action,
        string changedBy,
        CancellationToken cancellationToken)
    {
        context.ServiceJobHistories.Add(new ServiceJobHistory
        {
            ServiceJobId = serviceJobId,
            Date = DateTime.UtcNow,
            JobStatusChange = null,
            TechnicianNote = note,
            Action = action,
            UserId = NormalizeUser(changedBy),
            PerformedAt = DateTime.UtcNow
        });
    }

    public async Task<Result<ServiceJobDeleteResult>> DeleteAsync(
        int jobId,
        string changedBy,
        CancellationToken cancellationToken = default)
    {
        var manageAuthorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (manageAuthorization.IsFailure) return Result.Failure<ServiceJobDeleteResult>(manageAuthorization.Error);
        var deleteAuthorization = _authorizationService.Authorize(ApplicationPermission.DeleteRecords);
        if (deleteAuthorization.IsFailure) return Result.Failure<ServiceJobDeleteResult>(deleteAuthorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs.FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
                if (job is null) return Result.Failure<ServiceJobDeleteResult>($"İş emri bulunamadı (ID: {jobId}).");
                if (job.Status == JobStatus.Completed || job.IsStockDeducted)
                {
                    return Result.Failure<ServiceJobDeleteResult>(
                        "Tamamlanmış veya stok tüketimi yapılmış iş emri silinemez; yeni bir telafi kaydı oluşturulmalıdır.");
                }

                string referenceId = job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                var reservations = await context.StockReservations
                    .Where(item => item.ReferenceType == ReservationReferenceType &&
                                   item.ReferenceId == referenceId && item.IsActive)
                    .ToListAsync(cancellationToken);
                foreach (var reservation in reservations) reservation.IsActive = false;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = DateTime.UtcNow,
                    JobStatusChange = job.Status,
                    TechnicianNote = "İş emri kullanıcı talebiyle silindi.",
                    Action = "Deleted",
                    Notes = $"Silinmeden önceki durum: {job.Status}",
                    UserId = NormalizeUser(changedBy),
                    PerformedAt = DateTime.UtcNow
                });
                job.IsDeleted = true;
                job.DeletedAt = DateTime.UtcNow;
                job.DeletedBy = NormalizeUser(changedBy);
                job.ModifiedDate = DateTime.UtcNow;
                job.ModifiedBy = NormalizeUser(changedBy);
                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);
                return Result.Success(new ServiceJobDeleteResult(jobId));
            }
            catch (DbUpdateConcurrencyException)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobDeleteResult>(ConcurrencyConflictMessage);
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobDeleteResult>($"İş emri silinemedi: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    private async Task<Result<ServiceJobStatusChangeResult>> ChangeStatusCoreAsync(
        int jobId,
        JobStatus requestedStatus,
        decimal? laborCost,
        decimal? discountAmount,
        string? transitionNote,
        string changedBy,
        CancellationToken cancellationToken)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure<ServiceJobStatusChangeResult>(authorization.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var job = await context.ServiceJobs
                    .FirstOrDefaultAsync(item => item.Id == jobId, cancellationToken);
                if (job is null)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>($"İş emri bulunamadı (ID: {jobId}).");
                }

                var previousStatus = job.Status;
                var validation = _statusPolicy.ValidateTransition(previousStatus, requestedStatus);
                if (validation.IsFailure)
                {
                    return Result.Failure<ServiceJobStatusChangeResult>(validation.Error);
                }

                // Montaj aşamaları yalnızca iş akışı verileri mevcutsa geçerli olur
                if (requestedStatus == JobStatus.InstallationPlanned)
                {
                    var acceptedQuote = await context.WorkOrderQuotations
                        .AnyAsync(q => q.ServiceJobId == job.Id && q.Status == QuotationStatus.Accepted, cancellationToken);
                    if (!acceptedQuote)
                    {
                        return Result.Failure<ServiceJobStatusChangeResult>(
                            "Montaj yalnızca kabul edilmiş teklif için planlanabilir. Önce teklifi kabul edin.");
                    }
                }

                if (requestedStatus == JobStatus.InstallationCompleted)
                {
                    var hasInstallation = await context.InstallationOrders
                        .AnyAsync(i => i.ServiceJobId == job.Id, cancellationToken);
                    if (!hasInstallation)
                    {
                        return Result.Failure<ServiceJobStatusChangeResult>(
                            "Montaj emri bulunamadı; önce montaj planlanmalıdır.");
                    }
                }

                if (previousStatus == requestedStatus)
                {
                    return Result.Success(new ServiceJobStatusChangeResult(
                        job.Id, previousStatus, job.Status, job.CompletedDate));
                }

                if (laborCost.HasValue)
                {
                    job.LaborCost = Math.Max(0m, laborCost.Value);
                }

                if (discountAmount.HasValue)
                {
                    job.DiscountAmount = Math.Max(0m, discountAmount.Value);
                }

                if (requestedStatus == JobStatus.Completed || requestedStatus == JobStatus.InstallationCompleted)
                {
                    var repairItemsSum = await context.ServiceJobItems
                        .AsNoTracking()
                        .Where(i => i.ServiceJobId == job.Id)
                        .SumAsync(i => (decimal?)(i.UnitPrice * i.QuantityUsed), cancellationToken) ?? 0m;
                    var computedTotal = FinancialCalculator.RoundMoney(
                        Math.Max(0m, repairItemsSum + job.LaborCost + job.TaxAmount - job.DiscountAmount));
                    if (computedTotal > 0m || job.TotalAmount <= 0m)
                    {
                        job.TotalAmount = computedTotal;
                    }

                    var completion = await ApplyStockCompletionAsync(context, job, cancellationToken);
                    if (completion.IsFailure)
                    {
                        await RollbackIfPresentAsync(transaction, cancellationToken);
                        return Result.Failure<ServiceJobStatusChangeResult>(completion.Error);
                    }

                    job.CompletedDate = DateTime.UtcNow;
                    job.RepairStatus = RepairStatus.Delivered;
                    job.BenchPausedAtUtc = null;
                    if (job.PartWarrantyMonths is > 0)
                    {
                        job.WarrantyEndDateUtc = job.CompletedDate.Value.AddMonths(job.PartWarrantyMonths.Value);
                    }
                    await ApplyCustomerCompletionAsync(context, job, NormalizeUser(changedBy), cancellationToken);
                }

                if (requestedStatus == JobStatus.Cancelled)
                {
                    string referenceId = job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var activeReservations = await context.StockReservations
                        .Where(item => item.ReferenceType == ReservationReferenceType &&
                                       item.ReferenceId == referenceId && item.IsActive)
                        .ToListAsync(cancellationToken);
                    foreach (var res in activeReservations) res.IsActive = false;
                    job.IsStockReserved = false;
                }

                job.Status = requestedStatus;
                job.ModifiedDate = DateTime.UtcNow;

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = DateTime.UtcNow,
                    JobStatusChange = requestedStatus,
                    TechnicianNote = string.IsNullOrWhiteSpace(transitionNote)
                        ? $"Durum değiştirildi: {previousStatus} → {requestedStatus}"
                        : transitionNote.Trim(),
                    Action = "StatusChanged",
                    Notes = $"Önceki durum: {previousStatus}",
                    UserId = NormalizeUser(changedBy),
                    PerformedAt = DateTime.UtcNow
                });

                await context.SaveChangesAsync(cancellationToken);
                await CommitIfPresentAsync(transaction, cancellationToken);

                return Result.Success(new ServiceJobStatusChangeResult(
                    job.Id, previousStatus, job.Status, job.CompletedDate));
            }
            catch (Exception ex)
            {
                await RollbackIfPresentAsync(transaction, cancellationToken);
                return Result.Failure<ServiceJobStatusChangeResult>($"Durum güncelleme hatası: {ex.Message}");
            }
        }, cancellationToken: cancellationToken);
    }

    private static async Task<Result<int>> SynchronizeReservationsAsync(
        AppDbContext context,
        ServiceJob job,
        IReadOnlyCollection<ServiceJobItem> items,
        string changedBy,
        CancellationToken cancellationToken)
    {
        string referenceId = job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var existingReservations = await context.StockReservations
            .Where(reservation => reservation.ReferenceType == ReservationReferenceType &&
                                  reservation.ReferenceId == referenceId &&
                                  reservation.IsActive)
            .ToListAsync(cancellationToken);

        var requestedByProduct = items
            .GroupBy(item => item.ProductId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.QuantityUsed));
        var existingByProduct = existingReservations
            .GroupBy(item => item.ProductId)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.Quantity));

        if (DictionariesEqual(requestedByProduct, existingByProduct))
        {
            job.IsStockReserved = existingReservations.Count > 0;
            return Result.Success(existingReservations.Count);
        }

        foreach (var reservation in existingReservations)
        {
            reservation.IsActive = false;
        }

        if (requestedByProduct.Count == 0)
        {
            job.IsStockReserved = false;
            return Result.Success(0);
        }

        var productIds = requestedByProduct.Keys.ToArray();
        var inventories = await context.Inventories
            .Where(inventory => inventory.ProductId.HasValue &&
                                inventory.WarehouseId.HasValue &&
                                productIds.Contains(inventory.ProductId.Value))
            .OrderBy(inventory => inventory.WarehouseId)
            .ToListAsync(cancellationToken);

        var reservationsByOthers = await context.StockReservations
            .Where(reservation => productIds.Contains(reservation.ProductId) &&
                                  reservation.IsActive &&
                                  (!reservation.ExpiresAt.HasValue || reservation.ExpiresAt > DateTime.UtcNow) &&
                                  !(reservation.ReferenceType == ReservationReferenceType && reservation.ReferenceId == referenceId))
            .GroupBy(reservation => new { reservation.ProductId, reservation.WarehouseId })
            .Select(group => new { group.Key.ProductId, group.Key.WarehouseId, Quantity = group.Sum(item => item.Quantity) })
            .ToListAsync(cancellationToken);

        var reservedLookup = reservationsByOthers.ToDictionary(
            item => (item.ProductId, item.WarehouseId),
            item => item.Quantity);
        var newReservations = new List<StockReservation>();

        foreach (var requested in requestedByProduct)
        {
            int remaining = requested.Value;
            foreach (var inventory in inventories.Where(item => item.ProductId == requested.Key))
            {
                int warehouseId = inventory.WarehouseId!.Value;
                int reserved = reservedLookup.GetValueOrDefault((requested.Key, warehouseId));
                int available = Math.Max(0, inventory.Quantity - reserved);
                if (available == 0) continue;

                int allocation = Math.Min(available, remaining);
                newReservations.Add(new StockReservation
                {
                    ProductId = requested.Key,
                    WarehouseId = warehouseId,
                    Quantity = allocation,
                    ReferenceType = ReservationReferenceType,
                    ReferenceId = referenceId,
                    ReservedAt = DateTime.UtcNow,
                    ExpiresAt = DateTime.UtcNow.AddDays(30),
                    ReservedBy = changedBy,
                    IsActive = true
                });
                remaining -= allocation;
                if (remaining == 0) break;
            }

            if (remaining > 0)
            {
                return Result.Failure<int>(
                    $"Ürün #{requested.Key} için yeterli kullanılabilir stok yok. Eksik miktar: {remaining}.");
            }
        }

        context.StockReservations.AddRange(newReservations);
        job.IsStockReserved = true;
        return Result.Success(newReservations.Count);
    }

    private static async Task<Result> ValidateRequestedStockAsync(
        AppDbContext context,
        IReadOnlyCollection<ServiceJobItem> items,
        int? currentJobId,
        CancellationToken cancellationToken)
    {
        var requestedByProduct = items
            .GroupBy(item => item.ProductId!.Value)
            .ToDictionary(group => group.Key, group => group.Sum(item => item.QuantityUsed));
        if (requestedByProduct.Count == 0)
        {
            return Result.Success();
        }

        var productIds = requestedByProduct.Keys.ToArray();
        var inventoryByProduct = await context.Inventories
            .Where(item => item.ProductId.HasValue && productIds.Contains(item.ProductId.Value))
            .GroupBy(item => item.ProductId!.Value)
            .Select(group => new { ProductId = group.Key, Quantity = group.Sum(item => item.Quantity) })
            .ToDictionaryAsync(item => item.ProductId, item => item.Quantity, cancellationToken);

        string? currentReferenceId = currentJobId?.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var reservedByProduct = await context.StockReservations
            .Where(item => productIds.Contains(item.ProductId) &&
                           item.IsActive &&
                           (!item.ExpiresAt.HasValue || item.ExpiresAt > DateTime.UtcNow) &&
                           (currentReferenceId == null ||
                            item.ReferenceType != ReservationReferenceType ||
                            item.ReferenceId != currentReferenceId))
            .GroupBy(item => item.ProductId)
            .Select(group => new { ProductId = group.Key, Quantity = group.Sum(item => item.Quantity) })
            .ToDictionaryAsync(item => item.ProductId, item => item.Quantity, cancellationToken);

        foreach (var requested in requestedByProduct)
        {
            int available = inventoryByProduct.GetValueOrDefault(requested.Key) -
                            reservedByProduct.GetValueOrDefault(requested.Key);
            if (available < requested.Value)
            {
                return Result.Failure(
                    $"Ürün #{requested.Key} için yeterli kullanılabilir stok yok. Mevcut: {Math.Max(0, available)}, İstenen: {requested.Value}.");
            }
        }

        return Result.Success();
    }

    private static async Task<Result> ApplyStockCompletionAsync(
        AppDbContext context,
        ServiceJob job,
        CancellationToken cancellationToken)
    {
        if (job.IsStockDeducted)
        {
            return Result.Success();
        }

        var installation = await context.InstallationOrders
            .Include(i => i.Materials)
            .FirstOrDefaultAsync(i => i.ServiceJobId == job.Id, cancellationToken);

        List<(int ProductId, int Quantity)> requiredByProduct;
        if (installation != null && installation.Materials.Any(m => m.ProductId.HasValue && m.Quantity > 0))
        {
            requiredByProduct = installation.Materials
                .Where(m => m.ProductId.HasValue && m.Quantity > 0)
                .GroupBy(m => m.ProductId!.Value)
                .Select(g => (ProductId: g.Key, Quantity: (int)Math.Ceiling(g.Sum(m => m.Quantity))))
                .ToList();
        }
        else
        {
            var jobItems = await context.ServiceJobItems
                .Where(item => item.ServiceJobId == job.Id && item.ProductId.HasValue)
                .GroupBy(item => item.ProductId!.Value)
                .Select(group => new { ProductId = group.Key, Quantity = group.Sum(item => item.QuantityUsed) })
                .ToListAsync(cancellationToken);

            requiredByProduct = jobItems
                .Select(i => (i.ProductId, i.Quantity))
                .ToList();
        }

        if (requiredByProduct.Count == 0)
        {
            job.IsStockReserved = false;
            job.IsStockDeducted = true;
            return Result.Success();
        }

        string referenceId = job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var reservations = await context.StockReservations
            .Where(item => item.ReferenceType == ReservationReferenceType &&
                           item.ReferenceId == referenceId &&
                           item.IsActive)
            .ToListAsync(cancellationToken);

        foreach (var required in requiredByProduct)
        {
            int reservedQuantity = reservations
                .Where(item => item.ProductId == required.ProductId)
                .Sum(item => item.Quantity);
            if (reservedQuantity < required.Quantity)
            {
                int missing = required.Quantity - reservedQuantity;
                var availableInv = await context.Inventories
                    .Where(inv => inv.ProductId == required.ProductId && inv.Quantity >= missing)
                    .FirstOrDefaultAsync(cancellationToken);

                if (availableInv != null && availableInv.WarehouseId.HasValue)
                {
                    var newRes = new StockReservation
                    {
                        ProductId = required.ProductId,
                        WarehouseId = availableInv.WarehouseId.Value,
                        Quantity = missing,
                        ReferenceType = ReservationReferenceType,
                        ReferenceId = referenceId,
                        IsActive = true,
                        ReservedBy = "Sistem"
                    };
                    context.StockReservations.Add(newRes);
                    reservations.Add(newRes);
                }
                else if (reservedQuantity == 0)
                {
                    return Result.Failure(
                        $"Ürün #{required.ProductId} için stok rezervasyonu eksik. İş tamamlanmadan önce malzemeleri yeniden kaydedin.");
                }
            }
        }

        var reservationKeys = reservations
            .Select(item => new { item.ProductId, item.WarehouseId })
            .Distinct()
            .ToList();
        var productIds = reservationKeys.Select(item => item.ProductId).Distinct().ToArray();
        var warehouseIds = reservationKeys.Select(item => item.WarehouseId).Distinct().ToArray();
        var inventories = await context.Inventories
            .Where(item => item.ProductId.HasValue && item.WarehouseId.HasValue &&
                           productIds.Contains(item.ProductId.Value) &&
                           warehouseIds.Contains(item.WarehouseId.Value))
            .ToListAsync(cancellationToken);

        foreach (var reservation in reservations)
        {
            var inventory = inventories.FirstOrDefault(item =>
                item.ProductId == reservation.ProductId && item.WarehouseId == reservation.WarehouseId);
            if (inventory is null || inventory.Quantity < reservation.Quantity)
            {
                return Result.Failure(
                    $"Ürün #{reservation.ProductId} için depo stoğu rezervasyonu karşılamıyor.");
            }

            inventory.Quantity -= reservation.Quantity;
            reservation.IsActive = false;

            // Stok hareket kaydı (StockTransaction)
            context.StockTransactions.Add(new StockTransaction
            {
                ProductId = reservation.ProductId,
                SourceWarehouseId = reservation.WarehouseId,
                Quantity = reservation.Quantity,
                TransactionType = StockTransactionType.ServiceUsage,
                Description = $"İş Emri #{job.Id} malzeme çıkışı",
                ReferenceId = referenceId,
                Date = DateTime.UtcNow,
                UserId = "Sistem"
            });
        }

        var products = await context.Products
            .Where(product => productIds.Contains(product.Id))
            .ToListAsync(cancellationToken);
        foreach (var product in products)
        {
            int deducted = requiredByProduct
                .Where(item => item.ProductId == product.Id)
                .Sum(item => item.Quantity);
            product.TotalStockQuantity = Math.Max(0, product.TotalStockQuantity - deducted);
        }

        job.IsStockReserved = false;
        job.IsStockDeducted = true;
        return Result.Success();
    }

    private static async Task ApplyCustomerCompletionAsync(
        AppDbContext context,
        ServiceJob job,
        string changedBy,
        CancellationToken cancellationToken = default,
        decimal? paidAmount = null,
        PaymentMethod? paymentMethod = null)
    {
        string debitKey = $"JOB_DEBIT_{job.Id}";
        bool alreadyDebited = await context.Transactions
            .AnyAsync(t => t.CustomerId == job.CustomerId && t.ReconciliationKey == debitKey, cancellationToken);

        if (!alreadyDebited)
        {
            decimal totalAmount = job.TotalAmount;
            if (totalAmount <= 0)
            {
                var acceptedQuote = await context.WorkOrderQuotations
                    .Where(q => q.ServiceJobId == job.Id && q.Status == QuotationStatus.Accepted)
                    .OrderByDescending(q => q.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (acceptedQuote != null && acceptedQuote.TotalAmount > 0)
                {
                    totalAmount = acceptedQuote.TotalAmount;
                    job.TotalAmount = totalAmount;
                }
                else
                {
                    var sumMaterials = await context.InstallationMaterials
                        .Where(m => m.InstallationOrder != null && m.InstallationOrder.ServiceJobId == job.Id)
                        .SumAsync(m => m.UnitPrice * m.Quantity, cancellationToken);
                    if (sumMaterials > 0)
                    {
                        totalAmount = sumMaterials;
                        job.TotalAmount = totalAmount;
                    }
                }
            }

            var customer = await context.Customers.FindAsync([job.CustomerId], cancellationToken);
            if (customer is not null)
            {
                customer.LastInteractionDate = DateTime.UtcNow;
                customer.LastPurchaseDate = DateTime.UtcNow;
                customer.TotalSpent += totalAmount;
                customer.LoyaltyPoints += (int)(totalAmount / 100m);
                customer.TotalPurchaseCount += 1;
            }

            if (totalAmount > 0)
            {
                decimal initialPaid = paidAmount.HasValue && paidAmount.Value > 0m ? Math.Min(paidAmount.Value, totalAmount) : 0m;
                decimal remaining = FinancialCalculator.RoundMoney(Math.Max(0m, totalAmount - initialPaid));
                context.Transactions.Add(new Transaction
                {
                    CustomerId = job.CustomerId,
                    ServiceJobId = job.Id,
                    Amount = totalAmount,
                    RemainingAmount = remaining,
                    Date = DateTime.UtcNow,
                    DueDateUtc = DateTime.UtcNow.AddDays(15),
                    Type = TransactionType.Debt,
                    Description = $"İş Emri #{job.Id} Hizmet ve Malzeme Bedeli",
                    DetailedNote = string.IsNullOrWhiteSpace(job.Title) ? job.Description : job.Title,
                    RecordedByUser = changedBy,
                    ReconciliationKey = debitKey
                });
            }

            bool activityExists = await context.CustomerActivities.AnyAsync(
                a => a.CustomerId == job.CustomerId &&
                     a.RelatedId == job.Id &&
                     a.RelatedType == ReservationReferenceType &&
                     a.Type == ActivityType.ServiceJobCompleted,
                cancellationToken);

            if (!activityExists)
            {
                context.CustomerActivities.Add(new CustomerActivity
                {
                    CustomerId = job.CustomerId,
                    Type = ActivityType.ServiceJobCompleted,
                    Description = $"İş emri tamamlandı: #{job.Id} - Toplam: {job.TotalAmount:N2} ₺",
                    RelatedId = job.Id,
                    RelatedType = ReservationReferenceType,
                    CreatedBy = changedBy,
                    CreatedDate = DateTime.UtcNow
                });
            }
        }

        // Tahsilat işlemi (PaidAmount > 0)
        if (paidAmount.HasValue && paidAmount.Value > 0m)
        {
            string paymentKey = $"JOB_PAYMENT_{job.Id}";
            var existingPayment = await context.Transactions
                .FirstOrDefaultAsync(t => t.CustomerId == job.CustomerId && t.ReconciliationKey == paymentKey, cancellationToken);

            var method = paymentMethod ?? PaymentMethod.Cash;
            var cashType = method switch
            {
                PaymentMethod.CreditCard => CashTransactionType.CardIncome,
                PaymentMethod.BankTransfer => CashTransactionType.TransferIncome,
                _ => CashTransactionType.CashIncome
            };

            if (existingPayment is null)
            {
                context.Transactions.Add(new Transaction
                {
                    CustomerId = job.CustomerId,
                    ServiceJobId = job.Id,
                    Amount = paidAmount.Value,
                    RemainingAmount = 0m,
                    Date = DateTime.UtcNow,
                    PaymentMethod = method,
                    Type = TransactionType.Payment,
                    Description = $"İş Emri #{job.Id} Teslimat Tahsilatı ({PaymentMethodLabels.Map(method)})",
                    RecordedByUser = changedBy,
                    ReconciliationKey = paymentKey
                });

                context.CashTransactions.Add(new CashTransaction
                {
                    CustomerId = job.CustomerId,
                    Amount = paidAmount.Value,
                    Date = DateTime.UtcNow,
                    TransactionType = cashType,
                    PaymentMethod = method,
                    Description = $"İş Emri #{job.Id} Teslimat Tahsilatı",
                    Category = "Servis Geliri",
                    ReferenceNumber = $"JOB-{job.Id}",
                    CreatedBy = changedBy,
                    CreatedAt = DateTime.UtcNow
                });
            }
            else
            {
                // Append-only: mevcut finansal kaydı yerinde ezme; yalnız tutar farkı varsa ek tahsilat/ters düzeltme yaz
                var totalRecordedPayments = await context.Transactions.AsNoTracking()
                    .Where(t => t.CustomerId == job.CustomerId && t.ServiceJobId == job.Id && t.Type == TransactionType.Payment)
                    .SumAsync(t => t.Amount, cancellationToken);
                var delta = Math.Round(paidAmount.Value - totalRecordedPayments, 2, MidpointRounding.AwayFromZero);

                if (delta > 0m)
                {
                    var nowUtc = DateTime.UtcNow;
                    context.Transactions.Add(new Transaction
                    {
                        CustomerId = job.CustomerId,
                        ServiceJobId = job.Id,
                        Amount = delta,
                        RemainingAmount = 0m,
                        Date = nowUtc,
                        PaymentMethod = method,
                        Type = TransactionType.Payment,
                        Description = $"İş Emri #{job.Id} Ek Teslimat Tahsilatı ({PaymentMethodLabels.Map(method)})",
                        RecordedByUser = changedBy,
                        ReconciliationKey = $"{paymentKey}_ADJ_{nowUtc:yyyyMMddHHmmssfff}"
                    });

                    context.CashTransactions.Add(new CashTransaction
                    {
                        CustomerId = job.CustomerId,
                        Amount = delta,
                        Date = nowUtc,
                        TransactionType = cashType,
                        PaymentMethod = method,
                        Description = $"İş Emri #{job.Id} Ek Teslimat Tahsilatı",
                        Category = "Servis Geliri",
                        ReferenceNumber = $"JOB-{job.Id}-ADJ",
                        CreatedBy = changedBy,
                        CreatedAt = nowUtc
                    });
                }
                else if (delta < 0m)
                {
                    var refundAbs = Math.Abs(delta);
                    var nowUtc = DateTime.UtcNow;
                    var reverseCashType = method switch
                    {
                        PaymentMethod.CreditCard => CashTransactionType.CardExpense,
                        PaymentMethod.BankTransfer => CashTransactionType.TransferExpense,
                        _ => CashTransactionType.CashExpense
                    };

                    context.Transactions.Add(new Transaction
                    {
                        CustomerId = job.CustomerId,
                        ServiceJobId = job.Id,
                        Amount = refundAbs,
                        RemainingAmount = 0m,
                        Date = nowUtc,
                        PaymentMethod = method,
                        Type = TransactionType.Debt,
                        Description = $"İş Emri #{job.Id} Tahsilat Düzeltme / Storno ({PaymentMethodLabels.Map(method)})",
                        RecordedByUser = changedBy,
                        ReconciliationKey = $"{paymentKey}_REV_{nowUtc:yyyyMMddHHmmssfff}"
                    });

                    context.CashTransactions.Add(new CashTransaction
                    {
                        CustomerId = job.CustomerId,
                        Amount = refundAbs,
                        Date = nowUtc,
                        TransactionType = reverseCashType,
                        PaymentMethod = method,
                        Description = $"İş Emri #{job.Id} Tahsilat Düzeltme / Storno",
                        Category = "Servis İade",
                        ReferenceNumber = $"JOB-{job.Id}-REV",
                        CreatedBy = changedBy,
                        CreatedAt = nowUtc
                    });
                }
            }
        }
    }

    private static bool DictionariesEqual(
        IReadOnlyDictionary<int, int> left,
        IReadOnlyDictionary<int, int> right) =>
        left.Count == right.Count && left.All(pair => right.GetValueOrDefault(pair.Key) == pair.Value);

    private static string NormalizeUser(string? changedBy) =>
        string.IsNullOrWhiteSpace(changedBy) ? "Sistem" : changedBy.Trim()[..Math.Min(changedBy.Trim().Length, 100)];

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Task CommitIfPresentAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken) =>
        transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask;

    private static Task RollbackIfPresentAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken) =>
        transaction?.RollbackAsync(cancellationToken) ?? Task.CompletedTask;

    public async Task<Result> SnoozeAgendaItemAsync(
        int jobId,
        DateTime newTargetDateUtc,
        bool isSlaItem,
        string changedBy,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure(authorization.Error);
        }

        DateTime normalizedTargetUtc = newTargetDateUtc.Kind == DateTimeKind.Utc
            ? newTargetDateUtc
            : DateTime.SpecifyKind(newTargetDateUtc, DateTimeKind.Utc);
        string actor = NormalizeUser(changedBy);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async _ =>
        {
            var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null)
            {
                return Result.Failure($"İş emri bulunamadı (ID: {jobId}).");
            }

            if (isSlaItem || job.SlaDeadline.HasValue && !job.ScheduledDate.HasValue)
            {
                job.SlaDeadline = normalizedTargetUtc;
            }
            else
            {
                job.ScheduledDate = normalizedTargetUtc;
            }

            job.ModifiedDate = DateTime.UtcNow;

            context.ServiceJobHistories.Add(new ServiceJobHistory
            {
                ServiceJobId = job.Id,
                Date = DateTime.UtcNow,
                Action = "Yönetici Ertelemesi",
                JobStatusChange = job.Status,
                Notes = reason,
                UserId = actor
            });

            await context.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result> MarkAgendaItemSeenAsync(
        int jobId,
        string changedBy,
        string? note = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure(authorization.Error);
        }

        string actor = NormalizeUser(changedBy);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async _ =>
        {
            var job = await context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == jobId, cancellationToken);
            if (job is null)
            {
                return Result.Failure($"İş emri bulunamadı (ID: {jobId}).");
            }

            context.ServiceJobHistories.Add(new ServiceJobHistory
            {
                ServiceJobId = job.Id,
                Date = DateTime.UtcNow,
                Action = "Yönetici İncelemesi",
                JobStatusChange = job.Status,
                Notes = string.IsNullOrWhiteSpace(note) ? "Yönetici gündeminden incelendi olarak işaretlendi." : note.Trim(),
                UserId = actor
            });

            await context.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result> SaveSmartWorkOrderFieldsAsync(
        SaveSmartWorkOrderFieldsRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
        {
            return Result.Failure(authorization.Error);
        }

        string actor = NormalizeUser(request.ChangedBy);
        DateTime? normalizedFollowUpUtc = request.NextFollowUpUtc.HasValue
            ? (request.NextFollowUpUtc.Value.Kind == DateTimeKind.Utc
                ? request.NextFollowUpUtc.Value
                : DateTime.SpecifyKind(request.NextFollowUpUtc.Value, DateTimeKind.Utc))
            : null;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async _ =>
        {
            var job = await context.ServiceJobs
                .Include(j => j.Customer)
                .FirstOrDefaultAsync(j => j.Id == request.JobId, cancellationToken);
            if (job is null)
            {
                return Result.Failure($"İş emri bulunamadı (ID: {request.JobId}).");
            }

            var now = DateTime.UtcNow;
            bool followUpChanged = job.NextFollowUpUtc != normalizedFollowUpUtc ||
                                   !string.Equals(job.FollowUpNote, request.FollowUpNote?.Trim(), StringComparison.Ordinal);

            if (request.SubTasksJson is not null)
            {
                job.SubTasksJson = string.IsNullOrWhiteSpace(request.SubTasksJson) ? "[]" : request.SubTasksJson;
            }

            if (request.DiscoveryChecklistJson is not null)
            {
                job.DiscoveryChecklistJson = string.IsNullOrWhiteSpace(request.DiscoveryChecklistJson) ? "[]" : request.DiscoveryChecklistJson;
            }

            job.NextFollowUpUtc = normalizedFollowUpUtc;
            job.FollowUpNote = string.IsNullOrWhiteSpace(request.FollowUpNote) ? null : request.FollowUpNote.Trim();
            job.ModifiedDate = now;
            job.ModifiedBy = actor;

            if (followUpChanged && normalizedFollowUpUtc.HasValue)
            {
                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    Action = "Takip Hatırlatması Ayarlandı",
                    JobStatusChange = job.Status,
                    Notes = string.IsNullOrWhiteSpace(job.FollowUpNote)
                        ? $"Sonraki takip: {normalizedFollowUpUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm}"
                        : $"{normalizedFollowUpUtc.Value.ToLocalTime():dd.MM.yyyy HH:mm} — {job.FollowUpNote}",
                    UserId = actor
                });

                if (request.SyncCustomerInteraction)
                {
                    var linkedInteraction = await context.CustomerInteractions
                        .FirstOrDefaultAsync(ci =>
                            ci.IsActive &&
                            ci.LinkedEntityType == "ServiceJob" &&
                            ci.LinkedEntityId == job.Id &&
                            ci.Status != InteractionStatus.Completed &&
                            ci.Status != InteractionStatus.Cancelled,
                            cancellationToken);

                    if (linkedInteraction is not null)
                    {
                        linkedInteraction.RequiresFollowUp = true;
                        linkedInteraction.FollowUpDate = normalizedFollowUpUtc;
                        linkedInteraction.SnoozedUntilUtc = null;
                        linkedInteraction.Summary = string.IsNullOrWhiteSpace(job.FollowUpNote)
                            ? $"İş Emri #{job.Id} takibi planlandı."
                            : job.FollowUpNote;
                        linkedInteraction.ModifiedDate = now;
                    }
                    else
                    {
                        string customerName = job.Customer?.FullName ?? $"Müşteri #{job.CustomerId}";
                        string phone = job.Customer?.PhoneNumber ?? string.Empty;
                        string normalizedPhone = new string(phone.Where(char.IsDigit).ToArray());

                        context.CustomerInteractions.Add(new CustomerInteraction
                        {
                            InteractionNumber = $"WO-{job.Id}-{now:yyMMddHHmm}",
                            CustomerId = job.CustomerId,
                            CustomerName = customerName.Length > 200 ? customerName[..200] : customerName,
                            CallerName = customerName.Length > 150 ? customerName[..150] : customerName,
                            CallerPhone = phone.Length > 30 ? phone[..30] : phone,
                            NormalizedPhone = normalizedPhone.Length > 30 ? normalizedPhone[..30] : normalizedPhone,
                            Channel = InteractionChannel.Phone,
                            RequestType = InteractionRequestType.ServiceStatus,
                            Direction = InteractionDirection.OutboundInfoRequest,
                            BallInCourt = BallInCourtStatus.Us,
                            Subject = $"İş Emri #{job.Id} Takibi",
                            Summary = string.IsNullOrWhiteSpace(job.FollowUpNote)
                                ? $"İş Emri #{job.Id} için planlı takip."
                                : job.FollowUpNote,
                            Priority = InteractionPriority.Normal,
                            Status = InteractionStatus.Scheduled,
                            InteractionDate = now,
                            CreatedByUserId = actor.Length > 100 ? actor[..100] : actor,
                            CreatedByUsername = actor.Length > 150 ? actor[..150] : actor,
                            AssignedToUserId = job.AssignedUserId,
                            AssignedToUsername = job.AssignedTechnician,
                            RequiresFollowUp = true,
                            FollowUpDate = normalizedFollowUpUtc,
                            RelatedEntityType = "ServiceJob",
                            RelatedEntityId = job.Id,
                            RelatedEntityNumber = $"#{job.Id}",
                            LinkedEntityType = "ServiceJob",
                            LinkedEntityId = job.Id,
                            EntriesJson = "[]",
                            ChecklistJson = "[]",
                            CreatedDate = now,
                            IsActive = true
                        });
                    }
                }
            }

            await context.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }, cancellationToken: cancellationToken);
    }

    public async Task<Result<RepairRepeatCheckResult?>> FindRepeatRepairAsync(
        int customerId,
        string? serialNumber,
        string? deviceBrand,
        string? deviceModel,
        CancellationToken ct = default)
    {
        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var match = await FindRepeatRepairCoreAsync(
                context,
                customerId,
                serialNumber,
                deviceBrand,
                deviceModel,
                DateTime.UtcNow,
                ct);
            return Result.Success(match);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Tekrar-arıza geçmişi kontrol edilirken hata oluştu. CustomerId={CustomerId}", customerId);
            return Result.Failure<RepairRepeatCheckResult?>("Tekrar-arıza geçmişi kontrol edilirken bir sorun oluştu.");
        }
    }

    public async Task<Result<IReadOnlyList<CustomerAsset>>> GetCustomerAssetsAsync(
        int customerId,
        CancellationToken ct = default)
    {
        if (customerId <= 0)
            return Result.Success<IReadOnlyList<CustomerAsset>>(Array.Empty<CustomerAsset>());

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var assets = await context.CustomerAssets
                .AsNoTracking()
                .Where(a => a.CustomerId == customerId)
                .OrderBy(a => a.Category)
                .ThenBy(a => a.Brand)
                .ToListAsync(ct);

            return Result.Success<IReadOnlyList<CustomerAsset>>(assets);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Müşteri cihazları yüklenirken hata oluştu. CustomerId={CustomerId}", customerId);
            return Result.Failure<IReadOnlyList<CustomerAsset>>("Müşteri cihazları yüklenirken bir sorun oluştu.");
        }
    }

    public async Task<Result<RepairIntakeResult>> CreateRepairIntakeAsync(
        RepairIntakeRequest request,
        CancellationToken ct = default)
    {
        var authorization = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (authorization.IsFailure)
            return Result.Failure<RepairIntakeResult>(authorization.Error);

        if (request is null)
            return Result.Failure<RepairIntakeResult>("Arıza kabul isteği boş olamaz.");

        if (request.CustomerId <= 0)
            return Result.Failure<RepairIntakeResult>("Geçerli bir müşteri seçilmelidir.");

        if (request.IsNewAsset && (string.IsNullOrWhiteSpace(request.DeviceBrand) || string.IsNullOrWhiteSpace(request.DeviceModel)))
            return Result.Failure<RepairIntakeResult>("Yeni cihaz için Marka ve Model zorunludur.");

        if (!request.IsNewAsset && (!request.ExistingAssetId.HasValue || request.ExistingAssetId.Value <= 0))
            return Result.Failure<RepairIntakeResult>("Lütfen kayıtlı bir cihaz seçin veya yeni cihaz ekleyin.");

        if (string.IsNullOrWhiteSpace(request.FaultSymptom))
            return Result.Failure<RepairIntakeResult>("Arıza / şikayet bilgisi zorunludur.");

        // 1) Fotoğraf kopyalama + SHA-256 hesabı ExecuteInTransactionAsync DIŞINDA yapılır (retry anında yetim dosya = 0)
        var preparedPhotos = new List<(string RelativePath, string Sha256)>();
        string? photoPathsJson = null;
        if (request.SourcePhotoPaths is { Count: > 0 })
        {
            var seenHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = EvidenceStorageHelper.GetPortableRoot();

            foreach (var src in request.SourcePhotoPaths)
            {
                if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
                    continue;

                try
                {
                    var bytes = await File.ReadAllBytesAsync(src, ct);
                    if (bytes.Length == 0)
                        continue;

                    var sha256 = EvidenceStorageHelper.ComputeSha256Hex(bytes);
                    if (!seenHashes.Add(sha256))
                        continue;

                    var ext = Path.GetExtension(src);
                    if (string.IsNullOrWhiteSpace(ext) || ext.Length > 10)
                        ext = ".jpg";
                    ext = ext.ToLowerInvariant();

                    var prefix = sha256.Length >= 2 ? sha256[..2] : "00";
                    var relativePath = $"Storage/Evidence/Intake/{prefix}/{sha256}{ext}";
                    var fullPath = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
                    var dir = Path.GetDirectoryName(fullPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);

                    if (!File.Exists(fullPath))
                        await File.WriteAllBytesAsync(fullPath, bytes, ct);

                    preparedPhotos.Add((relativePath, sha256));
                }
                catch (IOException)
                {
                    // Okunamayan tekil fotoğraf kaydı engellemez; geçerli fotoğraflar korunur.
                }
            }

            if (preparedPhotos.Count > 0)
            {
                photoPathsJson = System.Text.Json.JsonSerializer.Serialize(
                    preparedPhotos.Select(p => p.RelativePath).ToList());
            }
        }

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            return await context.ExecuteInTransactionAsync(async transaction =>
            {
                try
                {
                    var nowUtc = DateTime.UtcNow;
                    var actor = string.IsNullOrWhiteSpace(request.CreatedBy) ? "System" : request.CreatedBy.Trim();

                    var customerInDb = await context.Customers.FindAsync(new object[] { request.CustomerId }, ct);
                    if (customerInDb is null || customerInDb.IsDeleted)
                    {
                        if (transaction is not null)
                            await transaction.RollbackAsync(ct);
                        return Result.Failure<RepairIntakeResult>("Seçilen müşteri veritabanında bulunamadı.");
                    }

                    int? assetId = null;
                    string? effectiveBrand = request.DeviceBrand?.Trim();
                    string? effectiveModel = request.DeviceModel?.Trim();
                    string? effectiveSerial = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim();

                    // 2) Cihaz varlığı: (CustomerId, normalized SerialNumber) ile tekilleştir
                    if (request.IsNewAsset)
                    {
                        CustomerAsset? existingBySerial = null;
                        if (!string.IsNullOrEmpty(effectiveSerial))
                        {
                            existingBySerial = await context.CustomerAssets
                                .FirstOrDefaultAsync(
                                    a => a.CustomerId == request.CustomerId &&
                                         a.SerialNumber != null &&
                                         EF.Functions.ILike(a.SerialNumber, effectiveSerial),
                                    ct);
                        }

                        if (existingBySerial is not null)
                        {
                            existingBySerial.Status = AssetStatus.NeedsRepair;
                            if (!string.IsNullOrWhiteSpace(request.AssetLocation))
                                existingBySerial.Location = request.AssetLocation.Trim();
                            assetId = existingBySerial.Id;
                            effectiveBrand = string.IsNullOrWhiteSpace(effectiveBrand) ? existingBySerial.Brand : effectiveBrand;
                            effectiveModel = string.IsNullOrWhiteSpace(effectiveModel) ? existingBySerial.Model : effectiveModel;
                        }
                        else
                        {
                            var newAsset = new CustomerAsset
                            {
                                CustomerId = request.CustomerId,
                                Category = request.Category,
                                Brand = effectiveBrand ?? string.Empty,
                                Model = effectiveModel ?? string.Empty,
                                SerialNumber = effectiveSerial,
                                Location = string.IsNullOrWhiteSpace(request.AssetLocation) ? null : request.AssetLocation.Trim(),
                                Status = AssetStatus.NeedsRepair,
                                CreatedDate = nowUtc
                            };
                            context.CustomerAssets.Add(newAsset);
                            await context.SaveChangesAsync(ct);
                            assetId = newAsset.Id;
                        }
                    }
                    else if (request.ExistingAssetId.HasValue)
                    {
                        var assetInDb = await context.CustomerAssets.FindAsync(new object[] { request.ExistingAssetId.Value }, ct);
                        if (assetInDb is not null)
                        {
                            assetInDb.Status = AssetStatus.NeedsRepair;
                            assetId = assetInDb.Id;
                            effectiveBrand = string.IsNullOrWhiteSpace(effectiveBrand) ? assetInDb.Brand : effectiveBrand;
                            effectiveModel = string.IsNullOrWhiteSpace(effectiveModel) ? assetInDb.Model : effectiveModel;
                            effectiveSerial = string.IsNullOrWhiteSpace(effectiveSerial) ? assetInDb.SerialNumber?.Trim() : effectiveSerial;
                        }
                        else
                        {
                            assetId = request.ExistingAssetId.Value;
                        }
                    }

                    // 3) Tekrar-arıza / garanti kontrolü (önizleme ile tek ortak yardımcı)
                    var repeatMatch = await FindRepeatRepairCoreAsync(
                        context,
                        request.CustomerId,
                        effectiveSerial,
                        effectiveBrand,
                        effectiveModel,
                        nowUtc,
                        ct);

                    var rawIssue = !string.IsNullOrWhiteSpace(request.FaultSymptom)
                        ? request.FaultSymptom.Trim()
                        : (request.Description ?? string.Empty).Trim();
                    var shortIssue = rawIssue.Length > 60 ? rawIssue[..60].Trim() : rawIssue;
                    var titleParts = $"{effectiveBrand} {effectiveModel}".Trim();
                    var ticketTitle = string.IsNullOrWhiteSpace(titleParts)
                        ? (string.IsNullOrWhiteSpace(shortIssue) ? "Arıza / Tamir Kaydı" : shortIssue)
                        : (string.IsNullOrWhiteSpace(shortIssue) ? titleParts : $"{titleParts} - {shortIssue}");

                    var cleanAccessories = request.Accessories?
                        .Where(a => !string.IsNullOrWhiteSpace(a))
                        .Select(a => a.Trim())
                        .ToList();

                    var effectiveDeviceTypeName = !string.IsNullOrWhiteSpace(request.CustomDeviceTypeName)
                        ? request.CustomDeviceTypeName.Trim()
                        : (string.IsNullOrWhiteSpace(request.DeviceTypeName) ? null : request.DeviceTypeName.Trim());
                    var effectiveCategoryName = string.IsNullOrWhiteSpace(request.CustomCategoryName)
                        ? null
                        : request.CustomCategoryName.Trim();
                    var effectiveReceivedAccessoriesJson = !string.IsNullOrWhiteSpace(request.ReceivedAccessoriesJson)
                        ? request.ReceivedAccessoriesJson.Trim()
                        : (cleanAccessories is { Count: > 0 } ? System.Text.Json.JsonSerializer.Serialize(cleanAccessories) : null);

                    var createdTicket = new ServiceJob
                    {
                        CustomerId = request.CustomerId,
                        CustomerAssetId = assetId,
                        Title = ticketTitle,
                        ServiceJobType = ServiceJobType.Fault,
                        WorkOrderType = WorkOrderType.Repair,
                        WorkflowStatus = WorkflowStatus.Draft,
                        JobCategory = request.Category,
                        RepairDeviceCategoryId = request.RepairDeviceCategoryId,
                        RepairDeviceTypeId = request.RepairDeviceTypeId,
                        CustomCategoryName = effectiveCategoryName,
                        CustomDeviceTypeName = effectiveDeviceTypeName,
                        DynamicSpecsJson = string.IsNullOrWhiteSpace(request.DynamicSpecsJson) ? null : request.DynamicSpecsJson.Trim(),
                        ReceivedAccessoriesJson = effectiveReceivedAccessoriesJson,
                        Priority = request.Priority,
                        Description = string.IsNullOrWhiteSpace(effectiveDeviceTypeName)
                            ? $"ARIZA: {request.FaultSymptom.Trim()}\n\n{request.Description?.Trim()}"
                            : $"CİHAZ TİPİ: {effectiveDeviceTypeName}\nARIZA: {request.FaultSymptom.Trim()}\n\n{request.Description?.Trim()}",
                        PhysicalCondition = request.PhysicalCondition?.Trim(),
                        Accessories = cleanAccessories is { Count: > 0 } ? string.Join(", ", cleanAccessories) : null,
                        DeviceBrand = effectiveBrand,
                        DeviceModel = effectiveModel,
                        SerialNumber = effectiveSerial,
                        DeviceProfileJson = request.DeviceProfileJson,
                        IsRepeatRepair = repeatMatch is not null,
                        PreviousRelatedJobId = repeatMatch?.PreviousJobId,
                        Status = JobStatus.Pending,
                        RepairStatus = RepairStatus.Registered,
                        LaborCost = request.LaborCost,
                        TotalAmount = FinancialCalculator.RoundMoney(Math.Max(0m, request.LaborCost)),
                        CreatedDate = nowUtc,
                        CreatedBy = actor,
                        PhotoPathsJson = photoPathsJson
                    };

                    context.ServiceJobs.Add(createdTicket);
                    await context.SaveChangesAsync(ct);

                    // 4) Giriş kanıtlarını ServiceJobEvidence tablosuna kaydet
                    foreach (var photo in preparedPhotos)
                    {
                        context.ServiceJobEvidence.Add(new ServiceJobEvidence
                        {
                            ServiceJobId = createdTicket.Id,
                            Kind = ServiceJobEvidenceKind.IntakePhoto,
                            RelativePath = photo.RelativePath,
                            Sha256 = photo.Sha256,
                            CapturedAtUtc = nowUtc,
                            CapturedBy = actor,
                            IsDeleted = false
                        });
                    }

                    // 5) İlk tarihçe kaydı ("Created")
                    context.ServiceJobHistories.Add(new ServiceJobHistory
                    {
                        ServiceJobId = createdTicket.Id,
                        Date = nowUtc,
                        StatusChange = RepairStatus.Registered,
                        JobStatusChange = JobStatus.Pending,
                        Action = "Created",
                        TechnicianNote = "Cihaz Kabul Edildi",
                        UserId = actor,
                        PerformedAt = nowUtc
                    });

                    // 6) Müşteri son etkileşim tarihi + aktivite kaydı
                    customerInDb.LastInteractionDate = nowUtc;
                    createdTicket.Customer = customerInDb;

                    context.CustomerActivities.Add(new CustomerActivity
                    {
                        CustomerId = request.CustomerId,
                        Type = ActivityType.ServiceJobCreated,
                        Description = $"Yeni tamir kaydı oluşturuldu: #{createdTicket.Id} - {createdTicket.DeviceBrand} {createdTicket.DeviceModel}",
                        RelatedId = createdTicket.Id,
                        RelatedType = "ServiceJob",
                        CreatedBy = actor
                    });

                    await context.SaveChangesAsync(ct);
                    if (transaction is not null)
                        await transaction.CommitAsync(ct);

                    var result = new RepairIntakeResult(
                        createdTicket.Id,
                        assetId,
                        repeatMatch is not null,
                        repeatMatch?.PreviousJobId,
                        $"#{createdTicket.Id:D6}",
                        createdTicket);

                    return Result.Success(result);
                }
                catch
                {
                    if (transaction is not null)
                        await transaction.RollbackAsync(ct);
                    throw;
                }
            }, cancellationToken: ct);
        }
        catch (Exception)
        {
            return Result.Failure<RepairIntakeResult>("Arıza kaydı oluşturulurken veritabanı hatası oluştu. Lütfen tekrar deneyin.");
        }
    }

    private static async Task<RepairRepeatCheckResult?> FindRepeatRepairCoreAsync(
        AppDbContext context,
        int customerId,
        string? serialNumber,
        string? deviceBrand,
        string? deviceModel,
        DateTime nowUtc,
        CancellationToken ct)
    {
        var trimmedSerial = serialNumber?.Trim();
        var trimmedBrand = deviceBrand?.Trim();
        var trimmedModel = deviceModel?.Trim();

        bool hasSerial = !string.IsNullOrWhiteSpace(trimmedSerial) && trimmedSerial.Length >= 3;
        bool hasCustomerModel = customerId > 0 && !string.IsNullOrWhiteSpace(trimmedBrand) && !string.IsNullOrWhiteSpace(trimmedModel);

        if (!hasSerial && !hasCustomerModel)
            return null;

        var cutoffUtc = nowUtc.AddDays(-90);
        var query = context.ServiceJobs.AsNoTracking()
            .Where(j => j.WorkOrderType == WorkOrderType.Repair);

        if (hasSerial && hasCustomerModel)
        {
            query = query.Where(j =>
                (j.SerialNumber != null && EF.Functions.ILike(j.SerialNumber, trimmedSerial!)) ||
                (j.CustomerId == customerId &&
                 j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, trimmedBrand!) &&
                 j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, trimmedModel!) &&
                 (j.CreatedDate >= cutoffUtc || (j.WarrantyEndDateUtc != null && j.WarrantyEndDateUtc >= nowUtc))));
        }
        else if (hasSerial)
        {
            query = query.Where(j => j.SerialNumber != null && EF.Functions.ILike(j.SerialNumber, trimmedSerial!));
        }
        else
        {
            query = query.Where(j =>
                j.CustomerId == customerId &&
                j.DeviceBrand != null && EF.Functions.ILike(j.DeviceBrand, trimmedBrand!) &&
                j.DeviceModel != null && EF.Functions.ILike(j.DeviceModel, trimmedModel!) &&
                (j.CreatedDate >= cutoffUtc || (j.WarrantyEndDateUtc != null && j.WarrantyEndDateUtc >= nowUtc)));
        }

        return await query
            .OrderByDescending(j => j.CreatedDate)
            .Select(j => new RepairRepeatCheckResult(
                j.Id,
                j.CreatedDate,
                j.WarrantyEndDateUtc,
                j.WarrantyScopeNote))
            .FirstOrDefaultAsync(ct);
    }

    // @anchor: wf1a-w01-job-shortage-draft-po
    public async Task<Result<JobShortageDraftPosResult>> CreateShortageDraftPosForJobAsync(
        int serviceJobId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        var jobAuth = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (jobAuth.IsFailure) return Result.Failure<JobShortageDraftPosResult>(jobAuth.Error);
        var poAuth = _authorizationService.Authorize(ApplicationPermission.ApprovePurchase);
        if (poAuth.IsFailure) return Result.Failure<JobShortageDraftPosResult>(poAuth.Error);
        if (_purchasingCommandService is null)
            return Result.Failure<JobShortageDraftPosResult>("Satın alma servisi yapılandırılmamış.");
        if (serviceJobId <= 0)
            return Result.Failure<JobShortageDraftPosResult>("Geçerli bir iş emri seçilmelidir.");

        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.ServiceJobs.AsNoTracking()
            .Where(j => j.Id == serviceJobId && !j.IsDeleted)
            .Select(j => new { j.Id, j.Title })
            .SingleOrDefaultAsync(cancellationToken);
        if (job is null)
            return Result.Failure<JobShortageDraftPosResult>("İş emri bulunamadı.");

        var requiredRows = await context.ServiceJobItems.AsNoTracking()
            .Where(i => i.ServiceJobId == serviceJobId && i.ProductId.HasValue && i.QuantityUsed > 0)
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, RequiredQty = g.Sum(x => x.QuantityUsed) })
            .ToListAsync(cancellationToken);

        if (requiredRows.Count == 0)
            return Result.Success(new JobShortageDraftPosResult([], [], [], 0, "İş emrinde malzeme satırı bulunmuyor."));

        var productIds = requiredRows.Select(r => r.ProductId).ToList();
        var physicalMap = await context.Inventories.AsNoTracking()
            .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

        var jobRefId = serviceJobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var otherReservedMap = await context.StockReservations.AsNoTracking()
            .Where(r => r.IsActive
                        && productIds.Contains(r.ProductId)
                        && (!r.ExpiresAt.HasValue || r.ExpiresAt.Value > nowUtc)
                        && !(r.ReferenceType == ReservationReferenceType && r.ReferenceId == jobRefId))
            .GroupBy(r => r.ProductId)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

        var openStatuses = new[]
        {
            PurchaseStatus.Pending,
            PurchaseStatus.Ordered,
            PurchaseStatus.Shipped,
            PurchaseStatus.PartiallyReceived
        };
        var openPoPendingMap = await context.PurchaseOrderItems.AsNoTracking()
            .Where(item => item.ProductId.HasValue
                           && productIds.Contains(item.ProductId.Value)
                           && item.PurchaseOrder != null
                           && openStatuses.Contains(item.PurchaseOrder.Status))
            .GroupBy(item => item.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Pending = g.Sum(i => i.Quantity - i.ReceivedQuantity) })
            .ToDictionaryAsync(x => x.ProductId, x => Math.Max(0, x.Pending), cancellationToken);

        var productsById = await context.Products.AsNoTracking()
            .Where(p => productIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var preferredSuppliers = await context.SupplierProducts.AsNoTracking()
            .Where(sp => productIds.Contains(sp.ProductId) && sp.SupplierId > 0)
            .OrderByDescending(sp => sp.IsPreferred)
            .ThenByDescending(sp => sp.UpdatedAtUtc)
            .Select(sp => new { sp.ProductId, sp.SupplierId, sp.LastUnitCost })
            .ToListAsync(cancellationToken);

        var preferredByProduct = new Dictionary<int, (int SupplierId, decimal UnitCost)>();
        foreach (var sp in preferredSuppliers)
        {
            if (!preferredByProduct.ContainsKey(sp.ProductId))
                preferredByProduct[sp.ProductId] = (sp.SupplierId, sp.LastUnitCost);
        }

        var groupedBySupplier = new Dictionary<int, List<(Product Product, int ShortageQty, decimal UnitCost)>>();
        var unassignedNames = new List<string>();
        var totalShortageItems = 0;

        foreach (var row in requiredRows)
        {
            if (!productsById.TryGetValue(row.ProductId, out var product)) continue;
            var physical = physicalMap.TryGetValue(row.ProductId, out var phy) ? phy : product.TotalStockQuantity;
            var otherReserved = otherReservedMap.GetValueOrDefault(row.ProductId, 0);
            var openPoPending = openPoPendingMap.GetValueOrDefault(row.ProductId, 0);
            var netAvailable = Math.Max(0, physical - otherReserved) + openPoPending;
            var shortage = row.RequiredQty - netAvailable;
            if (shortage <= 0) continue;

            totalShortageItems++;
            int? supplierId = null;
            decimal unitCost = product.PurchasePrice;
            if (preferredByProduct.TryGetValue(row.ProductId, out var pref))
            {
                supplierId = pref.SupplierId;
                if (pref.UnitCost > 0m) unitCost = pref.UnitCost;
            }
            else if (product.SupplierId is > 0)
            {
                supplierId = product.SupplierId.Value;
            }

            if (!supplierId.HasValue)
            {
                unassignedNames.Add($"{product.ProductName} ({shortage} {product.Unit})");
                continue;
            }

            if (!groupedBySupplier.TryGetValue(supplierId.Value, out var list))
            {
                list = [];
                groupedBySupplier[supplierId.Value] = list;
            }
            list.Add((product, shortage, Math.Max(0m, unitCost)));
        }

        if (totalShortageItems == 0)
            return Result.Success(new JobShortageDraftPosResult([], [], [], 0, "Stok ve açık siparişler tüm iş emri kalemlerini karşılıyor."));

        var createdPoIds = new List<int>();
        var createdPoNumbers = new List<string>();
        var stamp = nowUtc.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);

        foreach (var entry in groupedBySupplier)
        {
            var poLines = entry.Value.Select(item =>
            {
                var taxRate = (decimal)(item.Product.VatRate > 0 ? item.Product.VatRate : 20);
                var subTotal = Math.Round(item.UnitCost * item.ShortageQty, 2, MidpointRounding.AwayFromZero);
                var lineTotal = Math.Round(subTotal * (1m + (taxRate / 100m)), 2, MidpointRounding.AwayFromZero);
                return new PurchaseLineInput(
                    item.Product.Id,
                    item.Product.ProductName,
                    item.ShortageQty,
                    item.UnitCost,
                    0m,
                    taxRate,
                    lineTotal,
                    item.Product.SKU,
                    item.Product.Barcode,
                    item.Product.Unit);
            }).ToList();

            var poNo = $"PO-SJ{serviceJobId}-S{entry.Key}-{stamp}";
            var idempKey = Guid.NewGuid().ToString("N");
            var poRes = await _purchasingCommandService.CreatePurchaseAsync(
                new CreatePurchaseCommand(
                    entry.Key,
                    poNo,
                    nowUtc,
                    poLines,
                    $"İş Emri #{serviceJobId} ({job.Title}) eksik malzeme taslak siparişi",
                    actor,
                    idempKey,
                    ReceiveImmediately: false),
                cancellationToken);

            if (poRes.IsSuccess && poRes.Value is not null)
            {
                createdPoIds.Add(poRes.Value.PurchaseOrderId);
                createdPoNumbers.Add(poNo);
            }
        }

        if (createdPoNumbers.Count > 0)
        {
            context.ActivityLogs.Add(new ActivityLog
            {
                Action = "Create",
                ActionType = "Create",
                EntityName = "ServiceJob",
                RecordId = serviceJobId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Description = $"Eksik malzeme taslak PO oluşturuldu: {string.Join(", ", createdPoNumbers)}",
                Username = actor,
                Timestamp = nowUtc,
                UserAgent = "WPF Client"
            });
            await context.SaveChangesAsync(cancellationToken);
            _eventBus?.Publish(new DataScopeChangedEvent(["Purchasing", "ServiceJobs"], serviceJobId, actor, nowUtc));
        }

        var summary = createdPoNumbers.Count > 0
            ? $"{createdPoNumbers.Count} adet taslak PO oluşturuldu ({string.Join(", ", createdPoNumbers)})."
            : "Eksik malzeme bulundu ancak tedarikçisi tanımlı ürün yok.";
        if (unassignedNames.Count > 0)
            summary += $" Tedarikçisiz: {unassignedNames.Count} kalem.";

        return Result.Success(new JobShortageDraftPosResult(
            createdPoIds, createdPoNumbers, unassignedNames, totalShortageItems, summary));
    }

    // @anchor: wf2a-w04-job-completion-collection-summary
    public async Task<Result<JobCompletionCollectionSummaryDto>> GetJobCompletionCollectionSummaryAsync(
        int serviceJobId,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorizationService.Authorize(ApplicationPermission.ManageServiceJobs);
        if (auth.IsFailure) return Result.Failure<JobCompletionCollectionSummaryDto>(auth.Error);
        if (serviceJobId <= 0)
            return Result.Failure<JobCompletionCollectionSummaryDto>("Geçerli bir iş emri seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.ServiceJobs.AsNoTracking()
            .Where(j => j.Id == serviceJobId && !j.IsDeleted)
            .Select(j => new
            {
                j.Id,
                j.CustomerId,
                CustomerName = j.Customer != null
                    ? (string.IsNullOrWhiteSpace(j.Customer.FullName) ? j.Customer.CompanyName : j.Customer.FullName)
                    : "Müşteri Yok",
                j.Price,
                j.IsStockDeducted
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (job is null)
            return Result.Failure<JobCompletionCollectionSummaryDto>("İş emri bulunamadı.");

        var totalBilled = Math.Max(0m, job.Price);
        decimal remaining = totalBilled;
        decimal collected = 0m;

        if (job.CustomerId > 0)
        {
            var jobTag = $"#{serviceJobId}";
            var debtRows = await context.Transactions.AsNoTracking()
                .Where(t => !t.IsReversed
                            && t.CustomerId == job.CustomerId
                            && t.Type == TransactionType.Debt
                            && (t.Description != null && t.Description.Contains(jobTag)))
                .Select(t => new { t.Amount, t.RemainingAmount })
                .ToListAsync(cancellationToken);

            if (debtRows.Count > 0)
            {
                totalBilled = debtRows.Sum(x => x.Amount);
                remaining = debtRows.Sum(x => x.RemainingAmount);
                collected = Math.Max(0m, totalBilled - remaining);
            }
        }

        return Result.Success(new JobCompletionCollectionSummaryDto(
            job.Id,
            job.CustomerId > 0 ? job.CustomerId : null,
            job.CustomerName ?? "Müşteri Yok",
            Math.Round(totalBilled, 2, MidpointRounding.AwayFromZero),
            Math.Round(collected, 2, MidpointRounding.AwayFromZero),
            Math.Round(remaining, 2, MidpointRounding.AwayFromZero),
            job.IsStockDeducted));
    }
}
