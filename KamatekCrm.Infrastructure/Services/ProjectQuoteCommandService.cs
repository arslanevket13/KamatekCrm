using System.Data;
using System.Text.Json;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Models.WorkOrders;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

public sealed class ProjectQuoteCommandService : IProjectQuoteCommandService
{
    private const string AuditEntity = "ServiceProject";
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly ICurrentUserContext _currentUser;
    private readonly ILogger<ProjectQuoteCommandService>? _logger;
    private readonly IPurchasingCommandService? _purchasingCommandService;
    private readonly ICustomerLedgerService? _customerLedgerService;

    public ProjectQuoteCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization,
        ICurrentUserContext currentUser,
        ILogger<ProjectQuoteCommandService>? logger = null,
        IPurchasingCommandService? purchasingCommandService = null,
        ICustomerLedgerService? customerLedgerService = null)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
        _currentUser = currentUser;
        _logger = logger;
        _purchasingCommandService = purchasingCommandService;
        _customerLedgerService = customerLedgerService;
    }

    public async Task<Result<ProjectQuoteSaveResult>> SaveAsync(
        SaveProjectQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<ProjectQuoteSaveResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<ProjectQuoteSaveResult>("İşlem anahtarı oluşturulamadı.");
        if (command.CustomerId <= 0)
            return Result.Failure<ProjectQuoteSaveResult>("Müşteri seçilmelidir.");
        var title = command.Title.Trim();
        if (title.Length is < 2 or > 200)
            return Result.Failure<ProjectQuoteSaveResult>("Proje adı 2 ile 200 karakter arasında olmalıdır.");

        var pricingResult = ProjectQuotePricingPolicy.Calculate(
            command.ProjectScopeJson, command.DiscountPercent, command.KdvRate);
        if (pricingResult.IsFailure || pricingResult.Value is null)
            return Result.Failure<ProjectQuoteSaveResult>(pricingResult.Error);
        var pricing = pricingResult.Value;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
            var operationReference = OperationReference(command.IdempotencyKey);
            var previousOperation = await context.ActivityLogs
                .AsNoTracking()
                .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == operationReference,
                    cancellationToken);
            if (previousOperation is not null && int.TryParse(previousOperation.RecordId, out var previousProjectId))
            {
                var replay = await BuildReplayResultAsync(context, previousProjectId, pricing, cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            if (!await context.Customers.AnyAsync(customer => customer.Id == command.CustomerId, cancellationToken))
                return await FailAsync<ProjectQuoteSaveResult>(transaction, "Seçilen müşteri artık mevcut değil.", cancellationToken);

            ServiceProject project;
            var isNew = command.ProjectId is null or <= 0;
            var wasNoOp = false;
            var now = DateTime.UtcNow;

            if (isNew)
            {
                project = new ServiceProject
                {
                    Title = title,
                    Name = title,
                    CustomerId = command.CustomerId,
                    CreatedDate = now,
                    ProjectCode = await NextNumberAsync(context, "PRJ", now.Year, cancellationToken),
                    QuoteNumber = await NextNumberAsync(context, "TEK", now.Year, cancellationToken),
                    RevisionNumber = 1,
                    QuoteStatus = QuoteStatus.Draft,
                    Status = ProjectStatus.Draft
                };
                context.ServiceProjects.Add(project);
            }
            else
            {
                project = await context.ServiceProjects.SingleOrDefaultAsync(
                    item => item.Id == command.ProjectId!.Value, cancellationToken)
                    ?? throw new ProjectQuoteValidationException("Güncellenecek proje teklifi bulunamadı.");

                if (project.RevisionNumber != command.ExpectedRevisionNumber)
                    throw new ProjectQuoteValidationException(
                        $"Teklif başka bir kullanıcı tarafından R{project.RevisionNumber} olarak güncellendi. " +
                        "Verileri yenileyip değişikliklerinizi yeniden uygulayın.");

                wasNoOp = string.Equals(project.Title.Trim(), title, StringComparison.Ordinal) &&
                          project.CustomerId == command.CustomerId &&
                          project.DiscountPercent == command.DiscountPercent &&
                          project.KdvRate == command.KdvRate &&
                          string.Equals(project.CurrencyCode, ProjectQuotePricingPolicy.NormalizeCurrency(command.CurrencyCode), StringComparison.OrdinalIgnoreCase) &&
                          project.ExchangeRate == (ProjectQuotePricingPolicy.NormalizeCurrency(command.CurrencyCode) == "TRY" ? 1m : command.ExchangeRate) &&
                          BusinessScopeEquals(project.ProjectScopeJson, command.ProjectScopeJson);

                if (!wasNoOp)
                {
                    var revisions = DeserializeRevisions(project.RevisionsJson);
                    revisions.Add(new QuoteRevision
                    {
                        RevisionNumber = project.RevisionNumber,
                        CreatedDate = now,
                        ChangeDescription = $"R{project.RevisionNumber} arşivlendi; R{project.RevisionNumber + 1} oluşturuldu",
                        TotalBudget = project.TotalBudget,
                        DiscountPercent = project.DiscountPercent,
                        ScopeSnapshotJson = project.ProjectScopeJson
                    });
                    project.RevisionsJson = JsonSerializer.Serialize(revisions);
                    project.RevisionNumber++;
                    if (project.QuoteStatus != QuoteStatus.Draft)
                    {
                        project.QuoteStatus = QuoteStatus.Revised;
                        project.PipelineStage = PipelineStage.Negotiation;
                        project.Status = ProjectStatus.Draft;
                        project.SentDate = null;
                        project.ValidUntil = null;
                        project.ApprovedDate = null;
                        project.RejectedDate = null;
                        project.RejectionReason = null;
                    }
                }
            }

            if (!wasNoOp)
            {
                var normalizedCurrency = ProjectQuotePricingPolicy.NormalizeCurrency(command.CurrencyCode);
                var effectiveRate = normalizedCurrency == "TRY" ? 1m : Math.Max(0.000001m, command.ExchangeRate);
                project.Title = title;
                project.Name = string.IsNullOrWhiteSpace(project.Name) ? title : project.Name;
                project.CustomerId = command.CustomerId;
                project.ProjectScopeJson = command.ProjectScopeJson;
                project.DiscountPercent = command.DiscountPercent;
                project.KdvRate = command.KdvRate;
                project.CurrencyCode = normalizedCurrency;
                project.ExchangeRate = effectiveRate;
                project.ExchangeRateDateUtc = normalizedCurrency == "TRY"
                    ? null
                    : (command.ExchangeRateDateUtc ?? now);
                project.TotalBudget = pricing.NetRevenue;
                project.TotalCost = pricing.TotalCost;
                project.TotalProfit = pricing.TotalProfit;
            }

            await context.SaveChangesAsync(cancellationToken);
            context.ActivityLogs.Add(new ActivityLog
            {
                UserId = _currentUser.UserId,
                Username = _currentUser.Username,
                Action = isNew ? "ProjectQuoteCreated" : wasNoOp ? "ProjectQuoteSaveNoOp" : "ProjectQuoteRevised",
                ActionType = isNew ? "Create" : "Update",
                EntityName = AuditEntity,
                RecordId = project.Id.ToString(),
                ReferenceId = operationReference,
                Description = isNew
                    ? $"{project.QuoteNumber} numaralı teklif oluşturuldu."
                    : wasNoOp
                        ? $"{project.QuoteNumber} numaralı teklifte değişiklik bulunmadı."
                        : $"{project.QuoteNumber} numaralı teklif R{project.RevisionNumber} olarak kaydedildi.",
                AdditionalData = JsonSerializer.Serialize(new
                {
                    command.IdempotencyKey,
                    project.RevisionNumber,
                    pricing.NetRevenue,
                    pricing.GrandTotal
                }),
                Timestamp = now,
                UserAgent = "WPF Client"
            });
            await context.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);

            return Result.Success(new ProjectQuoteSaveResult(
                project.Id, project.ProjectCode, project.QuoteNumber ?? string.Empty,
                project.RevisionNumber, project.QuoteStatus, pricing, false, wasNoOp));
        }
        catch (ProjectQuoteValidationException exception)
        {
            return await FailAsync<ProjectQuoteSaveResult>(transaction, exception.Message, cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return await FailAsync<ProjectQuoteSaveResult>(transaction,
                "Bu teklif başka bir bilgisayarda güncellendi; yenileyip tekrar deneyin.", cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            return await FailAsync<ProjectQuoteSaveResult>(transaction,
                $"Teklif kaydı veritabanına yazılamadı: {exception.GetBaseException().Message}", cancellationToken);
        }
        catch (Exception exception)
        {
            return await FailAsync<ProjectQuoteSaveResult>(transaction,
                $"Teklif kaydı tamamlanamadı: {exception.Message}", cancellationToken);
        }
    }, IsolationLevel.Serializable, cancellationToken);
}

    public async Task<Result<ProjectQuoteOperationResult>> ChangeStatusAsync(
        ChangeProjectQuoteStatusCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<ProjectQuoteOperationResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<ProjectQuoteOperationResult>("İşlem anahtarı oluşturulamadı.");
        if (command.ValidityDays is < 1 or > 365)
            return Result.Failure<ProjectQuoteOperationResult>("Teklif geçerlilik süresi 1 ile 365 gün arasında olmalıdır.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = OperationReference("STATUS", command.IdempotencyKey);
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var replayId))
                {
                    var replayProject = await context.ServiceProjects.AsNoTracking()
                        .SingleOrDefaultAsync(project => project.Id == replayId, cancellationToken);
                    if (replayProject is null)
                        return await FailAsync<ProjectQuoteOperationResult>(transaction,
                            "Önceki durum işlemi bulundu ancak teklif kaydı bulunamadı.", cancellationToken);
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return Result.Success(new ProjectQuoteOperationResult(
                        replayProject.Id, replayProject.QuoteStatus, replayProject.RevisionNumber, true));
                }

                var project = await context.ServiceProjects.SingleOrDefaultAsync(
                    item => item.Id == command.ProjectId, cancellationToken)
                    ?? throw new ProjectQuoteValidationException("Proje teklifi bulunamadı.");
                EnsureExpectedState(project, command.ExpectedRevisionNumber, command.ExpectedStatus);

                var now = DateTime.UtcNow;
                var validation = ProjectQuoteLifecyclePolicy.ValidateTransition(
                    project.QuoteStatus, command.TargetStatus, project.ValidUntil, now, command.Reason);
                if (validation.IsFailure) throw new ProjectQuoteValidationException(validation.Error);

                if (project.QuoteStatus != command.TargetStatus)
                {
                    project.QuoteStatus = command.TargetStatus;
                    switch (command.TargetStatus)
                    {
                        case QuoteStatus.Sent:
                            project.SentDate = now;
                            project.ValidUntil = now.AddDays(command.ValidityDays);
                            project.ApprovedDate = null;
                            project.RejectedDate = null;
                            project.RejectionReason = null;
                            project.PipelineStage = PipelineStage.Proposal;
                            project.Status = ProjectStatus.PendingApproval;
                            break;
                        case QuoteStatus.Approved:
                            project.ApprovedDate = now;
                            project.PipelineStage = PipelineStage.Won;
                            project.Status = ProjectStatus.Active;
                            break;
                        case QuoteStatus.Rejected:
                            project.RejectedDate = now;
                            project.RejectionReason = command.Reason!.Trim();
                            project.PipelineStage = PipelineStage.Lost;
                            project.Status = ProjectStatus.Cancelled;
                            break;
                        case QuoteStatus.Expired:
                            project.PipelineStage = PipelineStage.Lost;
                            project.Status = ProjectStatus.Cancelled;
                            break;
                    }
                }

                AddAudit(context, "ProjectQuoteStatusChanged", "Update", project.Id,
                    $"{project.QuoteNumber} teklifi {ProjectQuoteLifecyclePolicy.Display(project.QuoteStatus)} durumuna geçirildi.",
                    reference, new { command.ExpectedStatus, command.TargetStatus, command.Reason });
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return Result.Success(new ProjectQuoteOperationResult(
                    project.Id, project.QuoteStatus, project.RevisionNumber, false));
            }
            catch (ProjectQuoteValidationException exception)
            {
                return await FailAsync<ProjectQuoteOperationResult>(transaction, exception.Message, cancellationToken);
            }
            catch (Exception exception)
            {
                return await FailAsync<ProjectQuoteOperationResult>(transaction,
                    $"Teklif durumu güncellenemedi: {exception.Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<ProjectQuoteDuplicateResult>> DuplicateAsync(
        DuplicateProjectQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<ProjectQuoteDuplicateResult>(authorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<ProjectQuoteDuplicateResult>("İşlem anahtarı oluşturulamadı.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = OperationReference("DUPLICATE", command.IdempotencyKey);
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var replayId))
                {
                    var replay = await context.ServiceProjects.AsNoTracking()
                        .SingleOrDefaultAsync(project => project.Id == replayId, cancellationToken)
                        ?? throw new ProjectQuoteValidationException("Önceki kopyalama işleminin teklif kaydı bulunamadı.");
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return Result.Success(new ProjectQuoteDuplicateResult(
                        replay.Id, replay.ProjectCode, replay.QuoteNumber ?? string.Empty, true));
                }

                var source = await context.ServiceProjects.AsNoTracking()
                    .SingleOrDefaultAsync(project => project.Id == command.SourceProjectId, cancellationToken)
                    ?? throw new ProjectQuoteValidationException("Kopyalanacak teklif bulunamadı.");
                if (source.RevisionNumber != command.ExpectedRevisionNumber)
                    throw new ProjectQuoteValidationException(
                        $"Teklif R{source.RevisionNumber} olarak güncellendi. Listeyi yenileyip tekrar deneyin.");
                if (!source.CustomerId.HasValue ||
                    !await context.Customers.AnyAsync(customer => customer.Id == source.CustomerId.Value, cancellationToken))
                    throw new ProjectQuoteValidationException("Teklifin bağlı müşterisi bulunamadı.");

                var pricingResult = ProjectQuotePricingPolicy.Calculate(
                    source.ProjectScopeJson, source.DiscountPercent, source.KdvRate);
                if (pricingResult.IsFailure || pricingResult.Value is null)
                    throw new ProjectQuoteValidationException(
                        "Eski teklif kapsamı doğrulanamadı. Teklifi editörde açıp kaydettikten sonra kopyalayın.");

                var now = DateTime.UtcNow;
                var copy = new ServiceProject
                {
                    Title = $"{source.Title} (Kopya)",
                    Name = $"{source.Title} (Kopya)",
                    CustomerId = source.CustomerId,
                    ProjectCode = await NextNumberAsync(context, "PRJ", now.Year, cancellationToken),
                    QuoteNumber = await NextNumberAsync(context, "TEK", now.Year, cancellationToken),
                    ProjectScopeJson = source.ProjectScopeJson,
                    TotalBudget = pricingResult.Value.NetRevenue,
                    TotalCost = pricingResult.Value.TotalCost,
                    TotalProfit = pricingResult.Value.TotalProfit,
                    DiscountPercent = source.DiscountPercent,
                    KdvRate = source.KdvRate,
                    CreatedDate = now,
                    QuoteStatus = QuoteStatus.Draft,
                    RevisionNumber = 1,
                    Status = ProjectStatus.Draft,
                    PipelineStage = PipelineStage.New,
                    TotalUnitCount = source.TotalUnitCount,
                    SurveyNotes = source.SurveyNotes,
                    QuoteItemsJson = source.QuoteItemsJson,
                    Notes = source.Notes,
                    PaymentTerms = source.PaymentTerms,
                    ValidUntil = null,
                    RevisionsJson = null
                };
                context.ServiceProjects.Add(copy);
                await context.SaveChangesAsync(cancellationToken);
                AddAudit(context, "ProjectQuoteDuplicated", "Create", copy.Id,
                    $"{source.QuoteNumber} teklifinden {copy.QuoteNumber} taslağı oluşturuldu.",
                    reference, new { SourceProjectId = source.Id, SourceRevision = source.RevisionNumber });
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return Result.Success(new ProjectQuoteDuplicateResult(
                    copy.Id, copy.ProjectCode, copy.QuoteNumber ?? string.Empty, false));
            }
            catch (ProjectQuoteValidationException exception)
            {
                return await FailAsync<ProjectQuoteDuplicateResult>(transaction, exception.Message, cancellationToken);
            }
            catch (Exception exception)
            {
                return await FailAsync<ProjectQuoteDuplicateResult>(transaction,
                    $"Teklif kopyalanamadı: {exception.Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<ProjectQuoteOperationResult>> DeleteDraftAsync(
        DeleteProjectQuoteCommand command,
        CancellationToken cancellationToken = default)
    {
        var manage = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (manage.IsFailure) return Result.Failure<ProjectQuoteOperationResult>(manage.Error);
        var delete = _authorization.Authorize(ApplicationPermission.DeleteRecords);
        if (delete.IsFailure) return Result.Failure<ProjectQuoteOperationResult>(delete.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<ProjectQuoteOperationResult>("İşlem anahtarı oluşturulamadı.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var reference = OperationReference("DELETE", command.IdempotencyKey);
                var previous = await context.ActivityLogs.AsNoTracking()
                    .SingleOrDefaultAsync(log => log.EntityName == AuditEntity && log.ReferenceId == reference,
                        cancellationToken);
                if (previous is not null && int.TryParse(previous.RecordId, out var replayId))
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return Result.Success(new ProjectQuoteOperationResult(
                        replayId, QuoteStatus.Draft, command.ExpectedRevisionNumber, true));
                }

                var project = await context.ServiceProjects.SingleOrDefaultAsync(
                    item => item.Id == command.ProjectId, cancellationToken)
                    ?? throw new ProjectQuoteValidationException("Silinecek teklif bulunamadı.");
                EnsureExpectedState(project, command.ExpectedRevisionNumber, command.ExpectedStatus);
                if (project.QuoteStatus != QuoteStatus.Draft)
                    throw new ProjectQuoteValidationException(
                        "Yalnızca hiç gönderilmemiş taslak teklifler silinebilir. Diğer teklifler denetim geçmişi için korunur.");
                if (await context.ServiceJobs.AnyAsync(job => job.ServiceProjectId == project.Id, cancellationToken))
                    throw new ProjectQuoteValidationException("İş emrine bağlı teklif silinemez.");

                AddAudit(context, "ProjectQuoteDeleted", "Delete", project.Id,
                    $"{project.QuoteNumber} numaralı taslak teklif silindi.", reference,
                    new { project.ProjectCode, project.RevisionNumber });
                context.ServiceProjects.Remove(project);
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return Result.Success(new ProjectQuoteOperationResult(
                    project.Id, QuoteStatus.Draft, project.RevisionNumber, false));
            }
            catch (ProjectQuoteValidationException exception)
            {
                return await FailAsync<ProjectQuoteOperationResult>(transaction, exception.Message, cancellationToken);
            }
            catch (Exception exception)
            {
                return await FailAsync<ProjectQuoteOperationResult>(transaction,
                    $"Teklif silinemedi: {exception.Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<ProjectQuoteWorkOrderResult>> ConvertApprovedToWorkOrderAsync(
        ConvertApprovedQuoteToWorkOrderCommand command,
        CancellationToken cancellationToken = default)
    {
        var quoteAuthorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (quoteAuthorization.IsFailure) return Result.Failure<ProjectQuoteWorkOrderResult>(quoteAuthorization.Error);
        var jobAuthorization = _authorization.Authorize(ApplicationPermission.ManageServiceJobs);
        if (jobAuthorization.IsFailure) return Result.Failure<ProjectQuoteWorkOrderResult>(jobAuthorization.Error);
        if (command.IdempotencyKey == Guid.Empty)
            return Result.Failure<ProjectQuoteWorkOrderResult>("İşlem anahtarı oluşturulamadı.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var project = await context.ServiceProjects.SingleOrDefaultAsync(
                    item => item.Id == command.ProjectId, cancellationToken)
                    ?? throw new ProjectQuoteValidationException("İş emrine dönüştürülecek teklif bulunamadı.");

                // K1A PQ3 Kilit Koruması: Yalnızca ConvertedJobId veya Kurulum (Installation) iş emri kontrol edilir; DiscoveryJobId ASLA kurulum sayılmaz!
                var existingJobId = project.ConvertedJobId ?? await context.ServiceJobs.AsNoTracking()
                    .Where(job => job.ServiceProjectId == command.ProjectId &&
                                  job.Source == "ApprovedProjectQuote" &&
                                  job.WorkOrderType == WorkOrderType.Installation &&
                                  (!project.DiscoveryJobId.HasValue || job.Id != project.DiscoveryJobId.Value) &&
                                  !job.IsDeleted)
                    .Select(job => (int?)job.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (existingJobId.HasValue)
                {
                    if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                    return Result.Success(new ProjectQuoteWorkOrderResult(
                        command.ProjectId, existingJobId.Value, true));
                }

                EnsureExpectedState(project, command.ExpectedRevisionNumber, command.ExpectedStatus);
                if (project.QuoteStatus != QuoteStatus.Approved)
                    throw new ProjectQuoteValidationException("Yalnızca onaylanmış teklif iş emrine dönüştürülebilir.");
                if (!project.CustomerId.HasValue)
                    throw new ProjectQuoteValidationException("Teklifin bağlı müşterisi bulunmuyor.");

                var pricingResult = ProjectQuotePricingPolicy.Calculate(
                    project.ProjectScopeJson, project.DiscountPercent, project.KdvRate);
                if (pricingResult.IsFailure || pricingResult.Value is null)
                    throw new ProjectQuoteValidationException(pricingResult.Error);
                var now = DateTime.UtcNow;
                var job = new ServiceJob
                {
                    CustomerId = project.CustomerId.Value,
                    ServiceProjectId = project.Id,
                    Title = $"Kurulum - {project.Title}",
                    Description = $"{project.QuoteNumber} numaralı onaylı tekliften oluşturuldu.",
                    WorkOrderType = WorkOrderType.Installation,
                    ServiceJobType = ServiceJobType.Project,
                    WorkflowStatus = WorkflowStatus.Approved,
                    Status = JobStatus.Pending,
                    Priority = JobPriority.Normal,
                    Source = "ApprovedProjectQuote",
                    Price = pricingResult.Value.NetRevenue,
                    TaxAmount = pricingResult.Value.VatAmount,
                    TotalAmount = pricingResult.Value.GrandTotal,
                    CreatedDate = now,
                    CreatedBy = _currentUser.Username
                };
                context.ServiceJobs.Add(job);
                project.Status = ProjectStatus.Active;
                await context.SaveChangesAsync(cancellationToken);

                // Scope ağacını hiyerarşik olarak çözümle ve ServiceJobItems / InstallationMaterials oluştur
                List<ScopeNode>? scopeNodes = null;
                if (!string.IsNullOrWhiteSpace(project.ProjectScopeJson))
                {
                    try
                    {
                        var jsonOptions = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                        scopeNodes = JsonSerializer.Deserialize<List<ScopeNode>>(project.ProjectScopeJson, jsonOptions);
                    }
                    catch (JsonException jsonEx)
                    {
                        _logger?.LogWarning(jsonEx, "Proje teklifi kapsam JSON verisi çözümlenemedi. ProjectId={ProjectId}", project.Id);
                        throw new ProjectQuoteValidationException("Teklif kapsamı (JSON) bozuk olduğu için iş emri oluşturulamadı.");
                    }
                }

                if (scopeNodes is { Count: > 0 })
                {
                    var installation = new InstallationOrder
                    {
                        ServiceJobId = job.Id,
                        CreatedDate = now,
                        Notes = $"Proje Teklifi: {project.QuoteNumber}"
                    };
                    context.InstallationOrders.Add(installation);
                    await context.SaveChangesAsync(cancellationToken);

                    var technicianNotesBuilder = new System.Text.StringBuilder();
                    technicianNotesBuilder.AppendLine($"[Proje Mahal & Montaj Dökümü - {project.QuoteNumber}]");

                    void TraverseHierarchy(ScopeNode node, string currentPath, int cumulativeMultiplier)
                    {
                        var nodeMultiplier = Math.Max(1, node.Multiplier);
                        var effectiveMultiplier = cumulativeMultiplier * nodeMultiplier;
                        var nodePath = string.IsNullOrWhiteSpace(currentPath) ? node.Name : $"{currentPath} > {node.Name}";
                        if (nodeMultiplier > 1)
                        {
                            nodePath += $" (x{nodeMultiplier})";
                        }

                        var includedItems = node.Items.Where(item => !item.IsOptional).ToList();
                        if (includedItems.Count > 0)
                        {
                            technicianNotesBuilder.AppendLine($"• {nodePath}:");
                            foreach (var item in includedItems)
                            {
                                if (item.IsOptional) continue;
                                var totalQty = (decimal)item.Quantity * effectiveMultiplier;
                                if (item.ProductId.HasValue && item.ProductId.Value > 0)
                                {
                                    context.ServiceJobItems.Add(new ServiceJobItem
                                    {
                                        ServiceJobId = job.Id,
                                        ProductId = item.ProductId.Value,
                                        QuantityUsed = (int)Math.Round(totalQty, MidpointRounding.AwayFromZero),
                                        UnitPrice = item.UnitPrice,
                                        UnitCost = item.UnitCost
                                    });
                                }

                                context.InstallationMaterials.Add(new InstallationMaterial
                                {
                                    InstallationOrderId = installation.Id,
                                    ProductId = item.ProductId,
                                    ProductName = string.IsNullOrWhiteSpace(item.ProductName) 
                                        ? (string.IsNullOrWhiteSpace(item.Name) ? "Malzeme" : item.Name) 
                                        : item.ProductName,
                                    Quantity = totalQty,
                                    UnitPrice = item.UnitPrice,
                                    Notes = nodePath.Length > 500 ? nodePath[..500] : nodePath
                                });

                                technicianNotesBuilder.AppendLine($"  - {item.Name} x {totalQty:G29} adet");
                            }
                        }

                        foreach (var child in node.Children)
                        {
                            TraverseHierarchy(child, nodePath, effectiveMultiplier);
                        }
                    }

                    foreach (var rootNode in scopeNodes)
                    {
                        TraverseHierarchy(rootNode, string.Empty, 1);
                    }

                    var fullNotes = technicianNotesBuilder.ToString();
                    job.TechnicianNotes = fullNotes.Length > 1950 ? fullNotes[..1950] + "..." : fullNotes;

                    context.InstallationTasks.Add(new InstallationTask
                    {
                        InstallationOrderId = installation.Id,
                        Title = "Saha Keşif ve Montaj Kontrolü",
                        Description = $"{project.Title} kapsamında tüm blok ve mahallerin montaj planı kontrolü."
                    });
                }

                context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = job.Id,
                    Date = now,
                    JobStatusChange = JobStatus.Pending,
                    TechnicianNote = "Onaylı proje teklifinden kurulum iş emri oluşturuldu.",
                    Action = "CreatedFromApprovedQuote",
                    Notes = project.QuoteNumber,
                    UserId = _currentUser.Username,
                    PerformedAt = now
                });
                AddAudit(context, "ProjectQuoteConvertedToWorkOrder", "Create", project.Id,
                    $"{project.QuoteNumber} teklifinden #{job.Id} kurulum iş emri oluşturuldu.",
                    OperationReference("WORKORDER", command.IdempotencyKey), new { WorkOrderId = job.Id });
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return Result.Success(new ProjectQuoteWorkOrderResult(project.Id, job.Id, false));
            }
            catch (ProjectQuoteValidationException exception)
            {
                return await FailAsync<ProjectQuoteWorkOrderResult>(transaction, exception.Message, cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                return await FailAsync<ProjectQuoteWorkOrderResult>(transaction,
                    "Bu teklif başka bir bilgisayarda güncellendi; yenileyip tekrar deneyin.", cancellationToken);
            }
            catch (Exception exception)
            {
                return await FailAsync<ProjectQuoteWorkOrderResult>(transaction,
                    $"İş emri oluşturulamadı: {exception.Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<ExpireProjectQuotesResult>> ExpireOverdueAsync(
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<ExpireProjectQuotesResult>(authorization.Error);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var now = DateTime.UtcNow;
                var overdue = await context.ServiceProjects
                    .Where(project => project.QuoteStatus == QuoteStatus.Sent &&
                                      project.ValidUntil.HasValue && project.ValidUntil.Value < now)
                    .ToListAsync(cancellationToken);
                foreach (var project in overdue)
                {
                    project.QuoteStatus = QuoteStatus.Expired;
                    project.PipelineStage = PipelineStage.Lost;
                    project.Status = ProjectStatus.Cancelled;
                    AddAudit(context, "ProjectQuoteExpired", "Update", project.Id,
                        $"{project.QuoteNumber} teklifinin geçerlilik süresi doldu.",
                        $"QUOTE-EXPIRED:{project.Id}:{project.ValidUntil:O}", new { project.ValidUntil });
                }
                await context.SaveChangesAsync(cancellationToken);
                if (transaction is not null) await transaction.CommitAsync(cancellationToken);
                return Result.Success(new ExpireProjectQuotesResult(overdue.Count));
            }
            catch (Exception exception)
            {
                return await FailAsync<ExpireProjectQuotesResult>(transaction,
                    $"Süresi dolan teklifler güncellenemedi: {exception.Message}", cancellationToken);
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<QuotePackageTemplateDto>> SavePackageTemplateAsync(
        SaveQuotePackageTemplateRequest request,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<QuotePackageTemplateDto>(authorization.Error);
        if (string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<QuotePackageTemplateDto>("Paket şablonu adı boş olamaz.");

        var now = DateTime.UtcNow;
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        QuotePackageTemplate entity;
        if (request.Id > 0)
        {
            entity = await context.QuotePackageTemplates.SingleOrDefaultAsync(t => t.Id == request.Id, cancellationToken)
                ?? new QuotePackageTemplate { CreatedAtUtc = now, CreatedBy = string.IsNullOrWhiteSpace(request.Actor) ? _currentUser.Username : request.Actor };
            if (entity.Id == 0) context.QuotePackageTemplates.Add(entity);
        }
        else
        {
            entity = new QuotePackageTemplate
            {
                CreatedAtUtc = now,
                CreatedBy = string.IsNullOrWhiteSpace(request.Actor) ? _currentUser.Username : request.Actor
            };
            context.QuotePackageTemplates.Add(entity);
        }

        entity.Name = request.Name.Trim();
        entity.Category = string.IsNullOrWhiteSpace(request.Category) ? "Genel" : request.Category.Trim();
        entity.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        entity.ScopeNodesJson = string.IsNullOrWhiteSpace(request.ScopeNodesJson) ? "[]" : request.ScopeNodesJson;
        entity.DefaultDiscountPercent = Math.Clamp(request.DefaultDiscountPercent, 0m, 100m);
        entity.DefaultKdvRate = Math.Clamp(request.DefaultKdvRate, 0m, 100m);
        entity.UpdatedAtUtc = now;
        entity.IsDeleted = false;

        await context.SaveChangesAsync(cancellationToken);
        return Result.Success(new QuotePackageTemplateDto(
            entity.Id, entity.Name, entity.Category, entity.Description, entity.ScopeNodesJson,
            entity.DefaultDiscountPercent, entity.DefaultKdvRate, entity.CreatedAtUtc, entity.CreatedBy));
    }

    public async Task<Result> SoftDeletePackageTemplateAsync(
        int templateId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure(authorization.Error);
        if (templateId <= 0) return Result.Failure("Geçerli bir şablon seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await context.QuotePackageTemplates.SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken);
        if (entity is null) return Result.Failure("Paket şablonu bulunamadı.");

        entity.IsDeleted = true;
        entity.UpdatedAtUtc = DateTime.UtcNow;
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<ApprovedQuoteConversionPreviewDto>> PreviewApprovedConversionAsync(
        int projectId,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<ApprovedQuoteConversionPreviewDto>(authorization.Error);
        if (projectId <= 0) return Result.Failure<ApprovedQuoteConversionPreviewDto>("Geçerli bir proje teklifi seçilmelidir.");

        var allowCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var project = await context.ServiceProjects.AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == projectId, cancellationToken);
        if (project is null) return Result.Failure<ApprovedQuoteConversionPreviewDto>("Proje teklifi bulunamadı.");

        // K1A PQ3 Kilit Koruması: DiscoveryJobId asla dönüşmüş kurulum iş emri sayılmaz!
        var existingJobId = project.ConvertedJobId ?? await context.ServiceJobs.AsNoTracking()
            .Where(j => j.ServiceProjectId == projectId &&
                        j.Source == "ApprovedProjectQuote" &&
                        j.WorkOrderType == WorkOrderType.Installation &&
                        (!project.DiscoveryJobId.HasValue || j.Id != project.DiscoveryJobId.Value) &&
                        !j.IsDeleted)
            .Select(j => (int?)j.Id)
            .FirstOrDefaultAsync(cancellationToken);

        var pricingRes = ProjectQuotePricingPolicy.CalculateWithCurrency(
            project.ProjectScopeJson, project.DiscountPercent, project.KdvRate,
            project.CurrencyCode, project.ExchangeRate);
        if (pricingRes.IsFailure || pricingRes.Value is null)
            return Result.Failure<ApprovedQuoteConversionPreviewDto>(pricingRes.Error);

        var requiredByProduct = ExtractRequiredProductsExcludingOptional(project.ProjectScopeJson);
        var productIds = requiredByProduct.Keys.ToList();

        var reservables = new List<ConversionReservableItemDto>();
        var shortages = new List<ConversionShortageItemDto>();

        if (productIds.Count > 0)
        {
            var nowUtc = DateTime.UtcNow;

            var products = await context.Products.AsNoTracking()
                .Where(p => productIds.Contains(p.Id))
                .Select(p => new { p.Id, p.ProductName, p.TotalStockQuantity, p.PurchasePrice, p.SupplierId, p.VatRate })
                .ToListAsync(cancellationToken);

            var openPoStatuses = new[]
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
                               && openPoStatuses.Contains(item.PurchaseOrder.Status))
                .GroupBy(item => item.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Pending = g.Sum(i => i.Quantity - i.ReceivedQuantity) })
                .ToDictionaryAsync(x => x.ProductId, x => Math.Max(0, x.Pending), cancellationToken);

            var physicalMap = await context.Inventories.AsNoTracking()
                .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                .GroupBy(i => i.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

            var reservedMap = await context.StockReservations.AsNoTracking()
                .Where(r => r.IsActive && productIds.Contains(r.ProductId) && (!r.ExpiresAt.HasValue || r.ExpiresAt.Value > nowUtc))
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

            var preferredSuppliers = await context.SupplierProducts.AsNoTracking()
                .Where(sp => productIds.Contains(sp.ProductId))
                .OrderByDescending(sp => sp.IsPreferred)
                .ThenBy(sp => sp.LastUnitCost)
                .Select(sp => new { sp.ProductId, sp.SupplierId, sp.LastUnitCost })
                .ToListAsync(cancellationToken);

            var preferredByProduct = preferredSuppliers
                .GroupBy(x => x.ProductId)
                .ToDictionary(g => g.Key, g => g.First());

            var supplierIds = products.Where(p => p.SupplierId.HasValue).Select(p => p.SupplierId!.Value)
                .Concat(preferredByProduct.Values.Select(v => v.SupplierId))
                .Distinct()
                .ToList();

            var supplierNames = supplierIds.Count > 0
                ? await context.Suppliers.AsNoTracking()
                    .Where(s => supplierIds.Contains(s.Id))
                    .ToDictionaryAsync(s => s.Id, s => s.CompanyName, cancellationToken)
                : new Dictionary<int, string>();

            foreach (var prod in products)
            {
                var reqQty = requiredByProduct[prod.Id];
                var physical = physicalMap.TryGetValue(prod.Id, out var phy) ? phy : prod.TotalStockQuantity;
                var activeRes = reservedMap.TryGetValue(prod.Id, out var resQty) ? resQty : 0;
                var openPoPending = openPoPendingMap.TryGetValue(prod.Id, out var pendingPo) ? pendingPo : 0;
                var available = Math.Max(0, physical - activeRes);
                var toReserve = Math.Min(reqQty, available);
                var shortage = Math.Max(0, reqQty - available - openPoPending);

                if (toReserve > 0)
                {
                    reservables.Add(new ConversionReservableItemDto(prod.Id, prod.ProductName, reqQty, available, toReserve));
                }

                if (shortage > 0)
                {
                    int? supId = preferredByProduct.TryGetValue(prod.Id, out var pref) ? pref.SupplierId : prod.SupplierId;
                    string? supName = supId.HasValue && supplierNames.TryGetValue(supId.Value, out var sn) ? sn : null;
                    decimal estCost = allowCost
                        ? (preferredByProduct.TryGetValue(prod.Id, out var pref2) && pref2.LastUnitCost > 0m ? pref2.LastUnitCost : prod.PurchasePrice)
                        : 0m;
                    var vatRate = prod.VatRate > 0 ? prod.VatRate : 20;
                    shortages.Add(new ConversionShortageItemDto(prod.Id, prod.ProductName, shortage, supId, supName, estCost, vatRate));
                }
            }
        }

        return Result.Success(new ApprovedQuoteConversionPreviewDto(
            project.Id,
            project.QuoteNumber ?? project.ProjectCode,
            existingJobId.HasValue,
            existingJobId,
            requiredByProduct.Count,
            reservables,
            shortages,
            shortages.Count(s => !s.SupplierId.HasValue),
            pricingRes.Value.GrandTotal,
            pricingRes.Value.CurrencyCode,
            pricingRes.Value.ExchangeRate,
            pricingRes.Value.GrandTotalTryEquivalent));
    }

    public async Task<Result<ApprovedQuoteConversionResult>> ExecuteApprovedConversionAsync(
        ApprovedQuoteConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        var quoteAuth = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (quoteAuth.IsFailure) return Result.Failure<ApprovedQuoteConversionResult>(quoteAuth.Error);
        var jobAuth = _authorization.Authorize(ApplicationPermission.ManageServiceJobs);
        if (jobAuth.IsFailure) return Result.Failure<ApprovedQuoteConversionResult>(jobAuth.Error);
        if (request.IdempotencyKey == Guid.Empty)
            return Result.Failure<ApprovedQuoteConversionResult>("İşlem anahtarı oluşturulamadı.");

        var previewRes = await PreviewApprovedConversionAsync(request.ProjectId, cancellationToken);
        if (previewRes.IsFailure || previewRes.Value is null)
            return Result.Failure<ApprovedQuoteConversionResult>(previewRes.Error);
        var preview = previewRes.Value;
        if (preview.IsAlreadyConverted)
            return Result.Failure<ApprovedQuoteConversionResult>($"Bu teklif daha önce #{preview.ExistingJobId} iş emrine dönüştürülmüş.");

        // Adım 1: Kurulum İş Emri (kendi atomik transaction'ında — nested transaction yok!)
        var workOrderRes = await ConvertApprovedToWorkOrderAsync(
            new ConvertApprovedQuoteToWorkOrderCommand(
                request.IdempotencyKey, request.ProjectId, request.ExpectedRevisionNumber, QuoteStatus.Approved),
            cancellationToken);
        if (workOrderRes.IsFailure || workOrderRes.Value is null)
            return Result.Failure<ApprovedQuoteConversionResult>(workOrderRes.Error);

        var jobId = workOrderRes.Value.WorkOrderId;
        var nowUtc = DateTime.UtcNow;
        int customerId = 0;

        // Proje dönüşüm izini kaydet (ayrı kısa DbContext)
        await using (var updateCtx = await _dbContextFactory.CreateDbContextAsync(cancellationToken))
        {
            var project = await updateCtx.ServiceProjects.SingleOrDefaultAsync(p => p.Id == request.ProjectId, cancellationToken);
            if (project is not null)
            {
                customerId = project.CustomerId ?? 0;
                project.ConvertedJobId = jobId;
                project.ConvertedAtUtc = nowUtc;
                project.DepositAmount = Math.Max(0m, request.DepositAmount);
                await updateCtx.SaveChangesAsync(cancellationToken);
            }
        }

        var warnings = new List<string>();
        var createdPoNumbers = new List<string>();
        var unassignedNames = preview.ShortageItems.Where(s => !s.SupplierId.HasValue).Select(s => s.ProductName).ToList();
        int reservedLineCount = 0;

        // Adım 2: Stok Rezervasyonu (UTC, ayrı kısa DbContext)
        if (request.ReserveAvailableStock && preview.ReservableItems.Count > 0)
        {
            try
            {
                await using var resCtx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                var defaultWarehouseId = await resCtx.Warehouses.AsNoTracking()
                    .Where(w => w.IsActive)
                    .OrderBy(w => w.Id)
                    .Select(w => (int?)w.Id)
                    .FirstOrDefaultAsync(cancellationToken) ?? 1;

                var expiresUtc = nowUtc.AddDays(request.ReservationDays > 0 ? request.ReservationDays : 14);
                foreach (var item in preview.ReservableItems.Where(i => i.ToReserveQty > 0))
                {
                    resCtx.StockReservations.Add(new StockReservation
                    {
                        ProductId = item.ProductId,
                        WarehouseId = defaultWarehouseId,
                        Quantity = item.ToReserveQty,
                        ReferenceType = "ProjectQuote",
                        ReferenceId = $"{request.ProjectId}:{jobId}",
                        ReservedAt = nowUtc,
                        ExpiresAt = expiresUtc,
                        IsActive = true,
                        ReservedBy = _currentUser.Username
                    });
                    reservedLineCount++;
                }

                await resCtx.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Teklif dönüşümünde stok rezervasyonu tamamlanamadı. ProjectId={ProjectId}", request.ProjectId);
                warnings.Add($"Stok rezervasyonu kısmen başarısız: {ex.GetBaseException().Message}");
            }
        }

        // Adım 3: Eksik Parçalar İçin Tedarikçiye Göre Gruplu Draft PO (kendi transaction'ında!)
        if (request.CreateShortageDraftPos && preview.ShortageItems.Any(s => s.SupplierId.HasValue))
        {
            if (_purchasingCommandService is null)
            {
                warnings.Add("Satın alma servisi bulunamadığı için eksik parça PO'ları açılamadı.");
            }
            else
            {
                var groups = preview.ShortageItems
                    .Where(s => s.SupplierId.HasValue && s.SupplierId.Value > 0 && s.ShortageQty > 0)
                    .GroupBy(s => s.SupplierId!.Value);

                foreach (var grp in groups)
                {
                    var poNo = $"PO-PQ{request.ProjectId}-S{grp.Key}-{nowUtc:HHmmss}";
                    var lines = grp.Select(s =>
                    {
                        var taxRate = (decimal)(s.VatRate > 0 ? s.VatRate : 20);
                        var subTotal = Math.Round(s.EstimatedUnitCost * s.ShortageQty, 2, MidpointRounding.AwayFromZero);
                        var lineTotal = Math.Round(subTotal * (1m + (taxRate / 100m)), 2, MidpointRounding.AwayFromZero);
                        return new PurchaseLineInput(
                            s.ProductId,
                            s.ProductName,
                            s.ShortageQty,
                            s.EstimatedUnitCost,
                            0m,
                            taxRate,
                            lineTotal);
                    }).ToList();

                    var poRes = await _purchasingCommandService.CreatePurchaseAsync(new CreatePurchaseCommand(
                        grp.Key,
                        poNo,
                        nowUtc,
                        lines,
                        $"Proje Teklifi #{preview.QuoteNumber} (İş Emri #{jobId}) eksik malzeme",
                        _currentUser.Username,
                        $"PQ3-PO-{request.IdempotencyKey:N}-S{grp.Key}",
                        ReceiveImmediately: false), cancellationToken);

                    if (poRes.IsSuccess)
                        createdPoNumbers.Add(poNo);
                    else
                        warnings.Add($"Tedarikçi #{grp.Key} için PO açılamadı: {poRes.Error}");
                }
            }
        }

        // Adım 4: Opsiyonel Kapora / Cari Borçlandırma (kendi transaction'ında, döviz TRY korumalı!)
        string? ledgerSummary = null;
        if (request.PostToCustomerLedger && customerId > 0)
        {
            if (_customerLedgerService is null)
            {
                warnings.Add("Müşteri cari servisi bulunamadığı için cari/kapora kaydı işlenemedi.");
            }
            else
            {
                var isForeign = !string.Equals(preview.CurrencyCode, "TRY", StringComparison.OrdinalIgnoreCase);
                var totalTry = preview.GrandTotalTryEquivalent;
                var depositTry = isForeign
                    ? Math.Round(Math.Max(0m, request.DepositAmount) * preview.ExchangeRate, 2, MidpointRounding.AwayFromZero)
                    : Math.Round(Math.Max(0m, request.DepositAmount), 2, MidpointRounding.AwayFromZero);

                var fxNote = isForeign
                    ? $" ({preview.GrandTotal:N2} {preview.CurrencyCode} @ {preview.ExchangeRate:N4})"
                    : string.Empty;

                var debtRes = await _customerLedgerService.AddDebtOrInstallmentPlanAsync(new CreateDebtRequest
                {
                    CustomerId = customerId,
                    TotalAmount = totalTry,
                    DueDateUtc = nowUtc.AddDays(30),
                    Description = $"Proje Teklifi #{preview.QuoteNumber} Kurulum İş Emri #{jobId}{fxNote}",
                    ReferenceNo = preview.QuoteNumber,
                    ServiceJobId = jobId,
                    InstallmentCount = 1,
                    DownPaymentAmount = depositTry,
                    DownPaymentMethodCode = string.IsNullOrWhiteSpace(request.DepositPaymentMethodCode) ? "Cash" : request.DepositPaymentMethodCode,
                    PerformedBy = _currentUser.Username
                }, cancellationToken);

                if (debtRes.IsSuccess)
                    ledgerSummary = depositTry > 0m
                        ? $"Cari borç: ₺{totalTry:N2}, Kapora: ₺{depositTry:N2}"
                        : $"Cari borç: ₺{totalTry:N2}";
                else
                    warnings.Add($"Cari/kapora işlenemedi: {debtRes.Error}");
            }
        }

        return Result.Success(new ApprovedQuoteConversionResult(
            request.ProjectId,
            jobId,
            $"JOB-{jobId}",
            reservedLineCount,
            createdPoNumbers,
            unassignedNames,
            ledgerSummary,
            warnings));
    }

    private static Dictionary<int, int> ExtractRequiredProductsExcludingOptional(string? scopeJson)
    {
        var result = new Dictionary<int, int>();
        if (string.IsNullOrWhiteSpace(scopeJson)) return result;

        List<ScopeNode>? roots;
        try
        {
            roots = JsonSerializer.Deserialize<List<ScopeNode>>(
                scopeJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return result;
        }

        if (roots is null) return result;

        void Walk(ScopeNode node, int cumulativeMultiplier)
        {
            var effective = cumulativeMultiplier * Math.Max(1, node.Multiplier);
            foreach (var item in node.Items)
            {
                if (item.IsOptional || !item.ProductId.HasValue || item.ProductId.Value <= 0 || item.Quantity <= 0)
                    continue;
                var qty = item.Quantity * effective;
                result[item.ProductId.Value] = result.TryGetValue(item.ProductId.Value, out var cur) ? cur + qty : qty;
            }
            foreach (var child in node.Children)
                Walk(child, effective);
        }

        foreach (var root in roots) Walk(root, 1);
        return result;
    }

    private static async Task<Result<ProjectQuoteSaveResult>> BuildReplayResultAsync(
        AppDbContext context,
        int projectId,
        ProjectQuotePricingResult fallbackPricing,
        CancellationToken cancellationToken)
    {
        var project = await context.ServiceProjects.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == projectId, cancellationToken);
        if (project is null)
            return Result.Failure<ProjectQuoteSaveResult>("Önceki teklif işlemi bulundu ancak proje kaydı bulunamadı.");

        var currentPricing = ProjectQuotePricingPolicy.Calculate(
            project.ProjectScopeJson, project.DiscountPercent, project.KdvRate);
        return Result.Success(new ProjectQuoteSaveResult(
            project.Id, project.ProjectCode, project.QuoteNumber ?? string.Empty,
            project.RevisionNumber, project.QuoteStatus,
            currentPricing.Value ?? fallbackPricing, true, false));
    }

    private static async Task<string> NextNumberAsync(
        AppDbContext context,
        string prefix,
        int year,
        CancellationToken cancellationToken)
    {
        var values = prefix == "TEK"
            ? await context.ServiceProjects.AsNoTracking()
                .Where(item => item.QuoteNumber != null && item.QuoteNumber.StartsWith($"{prefix}-{year}-"))
                .Select(item => item.QuoteNumber!)
                .ToListAsync(cancellationToken)
            : await context.ServiceProjects.AsNoTracking()
                .Where(item => item.ProjectCode.StartsWith($"{prefix}-{year}-"))
                .Select(item => item.ProjectCode)
                .ToListAsync(cancellationToken);

        var maximum = values.Select(value => value.Split('-').LastOrDefault())
            .Select(value => int.TryParse(value, out var number) ? number : 0)
            .DefaultIfEmpty(0)
            .Max();
        return $"{prefix}-{year}-{maximum + 1:D3}";
    }

    private static List<QuoteRevision> DeserializeRevisions(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<QuoteRevision>>(json) ?? [];
        }
        catch (JsonException)
        {
            throw new ProjectQuoteValidationException(
                "Mevcut revizyon geçmişi okunamadığı için teklif güvenle güncellenemedi.");
        }
    }

    private static bool BusinessScopeEquals(string leftJson, string rightJson)
    {
        try
        {
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var left = JsonSerializer.Deserialize<List<ScopeNode>>(leftJson, options) ?? [];
            var right = JsonSerializer.Deserialize<List<ScopeNode>>(rightJson, options) ?? [];
            return NodeListsEqual(left, right);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool NodeListsEqual(IReadOnlyList<ScopeNode> left, IReadOnlyList<ScopeNode> right)
    {
        if (left.Count != right.Count) return false;
        for (var index = 0; index < left.Count; index++)
        {
            var first = left[index];
            var second = right[index];
            if (!string.Equals(first.Name, second.Name, StringComparison.Ordinal) || first.Type != second.Type)
                return false;
            if (first.Items.Count != second.Items.Count) return false;
            for (var itemIndex = 0; itemIndex < first.Items.Count; itemIndex++)
            {
                var a = first.Items[itemIndex];
                var b = second.Items[itemIndex];
                if (!string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
                    !string.Equals(a.ProductName, b.ProductName, StringComparison.Ordinal) ||
                    a.ProductId != b.ProductId || a.Quantity != b.Quantity ||
                    a.UnitPrice != b.UnitPrice || a.UnitCost != b.UnitCost ||
                    a.LaborCost != b.LaborCost || a.IsOptional != b.IsOptional)
                    return false;
            }
            if (!NodeListsEqual(first.Children, second.Children)) return false;
        }
        return true;
    }

    private static void EnsureExpectedState(
        ServiceProject project,
        int expectedRevisionNumber,
        QuoteStatus expectedStatus)
    {
        if (project.RevisionNumber != expectedRevisionNumber || project.QuoteStatus != expectedStatus)
            throw new ProjectQuoteValidationException(
                $"Teklif artık {ProjectQuoteLifecyclePolicy.Display(project.QuoteStatus)} / R{project.RevisionNumber}. " +
                "Listeyi yenileyip işlemi tekrar deneyin.");
    }

    private void AddAudit(
        AppDbContext context,
        string action,
        string actionType,
        int projectId,
        string description,
        string reference,
        object? additionalData = null)
    {
        context.ActivityLogs.Add(new ActivityLog
        {
            UserId = _currentUser.UserId,
            Username = _currentUser.Username,
            Action = action,
            ActionType = actionType,
            EntityName = AuditEntity,
            RecordId = projectId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ReferenceId = reference,
            Description = description,
            AdditionalData = additionalData is null ? null : JsonSerializer.Serialize(additionalData),
            Timestamp = DateTime.UtcNow,
            UserAgent = "WPF Client"
        });
    }

    private static string OperationReference(Guid key) => OperationReference("SAVE", key);
    private static string OperationReference(string operation, Guid key) => $"QUOTE-{operation}:{key:N}";

    private static async Task<Result<T>> FailAsync<T>(
        IDbContextTransaction? transaction,
        string error,
        CancellationToken cancellationToken)
    {
        if (transaction is not null) await transaction.RollbackAsync(cancellationToken);
        return Result.Failure<T>(error);
    }

    private sealed class ProjectQuoteValidationException(string message) : Exception(message);
}
