using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed partial class Supplier360Service
{
    // @anchor: wf2a-w06-create-rma-from-job
    public async Task<Result<SupplierRmaDto>> CreateSupplierRmaFromServiceJobAsync(
        CreateRmaFromJobRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ServiceJobId <= 0 || request.SupplierId <= 0 || request.ProductId <= 0)
            return Result.Failure<SupplierRmaDto>("İş emri, tedarikçi ve ürün seçimi zorunludur.");
        if (string.IsNullOrWhiteSpace(request.DefectReason))
            return Result.Failure<SupplierRmaDto>("Arıza / RMA nedeni zorunludur.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var jobExists = await ctx.ServiceJobs.AsNoTracking()
            .AnyAsync(j => j.Id == request.ServiceJobId && !j.IsDeleted, cancellationToken);
        if (!jobExists)
            return Result.Failure<SupplierRmaDto>("İş emri bulunamadı.");

        var rmaResult = await CreateSupplierRmaAsync(new CreateSupplierRmaRequest(
            SupplierId: request.SupplierId,
            ProductId: request.ProductId,
            Quantity: 1,
            Reason: request.DefectReason.Trim(),
            PurchaseOrderId: null,
            ServiceJobId: request.ServiceJobId,
            WarehouseId: request.WarehouseId,
            DeductFromWarehouse: request.DeductFromWarehouse,
            SerialNumber: request.SerialNumber,
            CreatedBy: request.CreatedBy), cancellationToken);

        if (rmaResult.IsFailure || rmaResult.Value is null)
            return rmaResult;

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(request.CreatedBy) ? "Sistem" : request.CreatedBy.Trim();
        var job = await ctx.ServiceJobs.SingleOrDefaultAsync(j => j.Id == request.ServiceJobId && !j.IsDeleted, cancellationToken);
        if (job is not null)
        {
            job.RepairStatus = RepairStatus.SentToFactory;
            job.Status = JobStatus.WaitingForParts;
            ctx.ActivityLogs.Add(new ActivityLog
            {
                Action = "Update",
                ActionType = "Update",
                EntityName = "ServiceJob",
                RecordId = job.Id.ToString(),
                ReferenceId = rmaResult.Value.RmaNumber,
                Description = $"İş emri tedarikçi RMA'ya gönderildi: {rmaResult.Value.RmaNumber}",
                Username = actor,
                Timestamp = nowUtc,
                UserAgent = "WPF Client"
            });
            await ctx.SaveChangesAsync(cancellationToken);
        }

        _workstationNotifier?.NotifyChanged("Suppliers", request.SupplierId);
        _workstationNotifier?.NotifyChanged("ServiceJobs", request.ServiceJobId);
        return rmaResult;
    }

    // @anchor: wf2a-w06-loaner-crud
    public async Task<Result<ServiceJobLoanerDto>> IssueLoanerDeviceAsync(
        IssueLoanerDeviceRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ServiceJobId <= 0 || string.IsNullOrWhiteSpace(request.DeviceDescription))
            return Result.Failure<ServiceJobLoanerDto>("İş emri ve ikame cihaz açıklaması zorunludur.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync<Result<ServiceJobLoanerDto>>(async (Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx) =>
        {
            try
            {
                var job = await ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.Id == request.ServiceJobId && !j.IsDeleted)
                    .Select(j => new { j.Id, j.CustomerId })
                    .SingleOrDefaultAsync(cancellationToken);
                if (job is null)
                    return Result.Failure<ServiceJobLoanerDto>("İş emri bulunamadı.");

                var nowUtc = DateTime.UtcNow;
                var actor = string.IsNullOrWhiteSpace(request.IssuedBy) ? "Sistem" : request.IssuedBy.Trim();

                if (request.ProductId is > 0 && request.WarehouseId is > 0)
                {
                    var inv = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == request.ProductId.Value && i.WarehouseId == request.WarehouseId.Value, cancellationToken);
                    if (inv is null || inv.Quantity < 1)
                        return Result.Failure<ServiceJobLoanerDto>("Seçili depoda ikame olarak verilecek ürün stoğu yok.");
                    inv.Quantity -= 1;
                    var prod = await ctx.Products.FindAsync([request.ProductId.Value], cancellationToken);
                    if (prod is not null) prod.TotalStockQuantity = Math.Max(0, prod.TotalStockQuantity - 1);
                }

                var loaner = new ServiceJobLoaner
                {
                    ServiceJobId = request.ServiceJobId,
                    CustomerId = job.CustomerId > 0 ? job.CustomerId : null,
                    ProductId = request.ProductId,
                    WarehouseId = request.WarehouseId,
                    DeviceDescription = request.DeviceDescription.Trim(),
                    SerialNumber = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim(),
                    IssuedAtUtc = nowUtc,
                    IssuedBy = actor,
                    Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()
                };
                ctx.ServiceJobLoaners.Add(loaner);

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = "ServiceJobLoaner",
                    RecordId = request.ServiceJobId.ToString(),
                    Description = $"İkame cihaz zimmetlendi: {loaner.DeviceDescription}",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                _workstationNotifier?.NotifyChanged("ServiceJobs", request.ServiceJobId);
                return Result.Success(ToLoanerDto(loaner));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<ServiceJobLoanerDto>($"İkame cihaz zimmetlenemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<ServiceJobLoanerDto>> ReturnLoanerDeviceAsync(
        int loanerId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (loanerId <= 0) return Result.Failure<ServiceJobLoanerDto>("Geçersiz ikame cihaz kaydı.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync<Result<ServiceJobLoanerDto>>(async (Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? tx) =>
        {
            try
            {
                var loaner = await ctx.ServiceJobLoaners.SingleOrDefaultAsync(l => l.Id == loanerId, cancellationToken);
                if (loaner is null) return Result.Failure<ServiceJobLoanerDto>("İkame cihaz kaydı bulunamadı.");
                if (loaner.ReturnedAtUtc.HasValue) return Result.Failure<ServiceJobLoanerDto>("Bu ikame cihaz zaten iade alınmış.");

                var nowUtc = DateTime.UtcNow;
                var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
                loaner.ReturnedAtUtc = nowUtc;

                if (loaner.ProductId is > 0 && loaner.WarehouseId is > 0)
                {
                    var inv = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == loaner.ProductId.Value && i.WarehouseId == loaner.WarehouseId.Value, cancellationToken);
                    if (inv is not null) inv.Quantity += 1;
                    var prod = await ctx.Products.FindAsync([loaner.ProductId.Value], cancellationToken);
                    if (prod is not null) prod.TotalStockQuantity += 1;
                }

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Update",
                    ActionType = "Update",
                    EntityName = "ServiceJobLoaner",
                    RecordId = loaner.ServiceJobId.ToString(),
                    Description = $"İkame cihaz geri alındı: {loaner.DeviceDescription}",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                _workstationNotifier?.NotifyChanged("ServiceJobs", loaner.ServiceJobId);
                return Result.Success(ToLoanerDto(loaner));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<ServiceJobLoanerDto>($"İkame cihaz iade alınamadı: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<ServiceJobLoanerDto>>> GetActiveLoanersForJobAsync(
        int serviceJobId,
        CancellationToken cancellationToken = default)
    {
        if (serviceJobId <= 0)
            return Result.Success<IReadOnlyList<ServiceJobLoanerDto>>(Array.Empty<ServiceJobLoanerDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var list = await ctx.ServiceJobLoaners.AsNoTracking()
            .Where(l => l.ServiceJobId == serviceJobId && l.ReturnedAtUtc == null)
            .OrderByDescending(l => l.IssuedAtUtc)
            .Select(l => new ServiceJobLoanerDto(
                l.Id, l.ServiceJobId, l.CustomerId, l.ProductId, l.WarehouseId,
                l.DeviceDescription, l.SerialNumber, l.IssuedAtUtc, l.ReturnedAtUtc, l.IssuedBy, l.Notes))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<ServiceJobLoanerDto>>(list);
    }

    // @anchor: wf2a-w08-quarantine-to-rma
    public async Task<Result<QuarantineHandoffResultDto>> CreateSupplierRmaFromQuarantineReturnAsync(
        int salesReturnItemId,
        int supplierId,
        string defectReason,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (salesReturnItemId <= 0 || supplierId <= 0)
            return Result.Failure<QuarantineHandoffResultDto>("İade satırı ve tedarikçi zorunludur.");
        if (string.IsNullOrWhiteSpace(defectReason))
            return Result.Failure<QuarantineHandoffResultDto>("Arıza nedeni zorunludur.");

        var handoffRef = $"QUARANTINE-RMA:{salesReturnItemId}";
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var alreadyRouted = await ctx.ActivityLogs.AsNoTracking()
            .AnyAsync(a => a.ReferenceId == handoffRef, cancellationToken);
        if (alreadyRouted)
            return Result.Failure<QuarantineHandoffResultDto>("Bu karantina iade satırı daha önce RMA'ya yönlendirilmiş.");

        var item = await ctx.SalesReturnItems.AsNoTracking()
            .SingleOrDefaultAsync(i => i.Id == salesReturnItemId, cancellationToken);
        if (item is null)
            return Result.Failure<QuarantineHandoffResultDto>("İade satırı bulunamadı.");
        if (item.Disposition != ReturnDisposition.Quarantine)
            return Result.Failure<QuarantineHandoffResultDto>("Yalnızca karantina durumundaki iade satırları RMA'ya gönderilebilir.");

        var rmaRes = await CreateSupplierRmaAsync(new CreateSupplierRmaRequest(
            SupplierId: supplierId,
            ProductId: item.ProductId,
            Quantity: item.Quantity,
            Reason: defectReason.Trim(),
            PurchaseOrderId: null,
            ServiceJobId: null,
            WarehouseId: item.DestinationWarehouseId,
            DeductFromWarehouse: true,
            SerialNumber: null,
            CreatedBy: actorName), cancellationToken);

        if (rmaRes.IsFailure || rmaRes.Value is null)
            return Result.Failure<QuarantineHandoffResultDto>(rmaRes.Error);

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Create",
            ActionType = "Create",
            EntityName = "SalesReturnItem",
            RecordId = salesReturnItemId.ToString(),
            ReferenceId = handoffRef,
            Description = $"Karantina iade satırı RMA #{rmaRes.Value.RmaNumber} kaydına yönlendirildi.",
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
            Timestamp = DateTime.UtcNow,
            UserAgent = "WPF Client"
        });
        await ctx.SaveChangesAsync(cancellationToken);

        _workstationNotifier?.NotifyChanged("Suppliers", supplierId);
        _workstationNotifier?.NotifyChanged("Products", item.ProductId);
        return Result.Success(new QuarantineHandoffResultDto(salesReturnItemId, "RMA", rmaRes.Value.Id, rmaRes.Value.RmaNumber));
    }

    // @anchor: wf2a-w08-quarantine-to-repair
    public async Task<Result<QuarantineHandoffResultDto>> CreateInternalRepairFromQuarantineReturnAsync(
        int salesReturnItemId,
        string defectReason,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        if (salesReturnItemId <= 0)
            return Result.Failure<QuarantineHandoffResultDto>("İade satırı seçilmelidir.");
        if (string.IsNullOrWhiteSpace(defectReason))
            return Result.Failure<QuarantineHandoffResultDto>("Arıza nedeni zorunludur.");

        var handoffRef = $"QUARANTINE-REPAIR:{salesReturnItemId}";
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var alreadyRouted = await ctx.ActivityLogs.AsNoTracking()
            .AnyAsync(a => a.ReferenceId == handoffRef, cancellationToken);
        if (alreadyRouted)
            return Result.Failure<QuarantineHandoffResultDto>("Bu karantina iade satırı daha önce tamire yönlendirilmiş.");

        var item = await ctx.SalesReturnItems.AsNoTracking()
            .Include(i => i.SalesReturn)
            .SingleOrDefaultAsync(i => i.Id == salesReturnItemId, cancellationToken);
        if (item is null)
            return Result.Failure<QuarantineHandoffResultDto>("İade satırı bulunamadı.");
        if (item.Disposition != ReturnDisposition.Quarantine)
            return Result.Failure<QuarantineHandoffResultDto>("Yalnızca karantina durumundaki iade satırları tamire alınabilir.");

        var product = await ctx.Products.AsNoTracking()
            .Where(p => p.Id == item.ProductId)
            .Select(p => new { p.Id, p.ProductName })
            .SingleOrDefaultAsync(cancellationToken);
        if (product is null)
            return Result.Failure<QuarantineHandoffResultDto>("Ürün bulunamadı.");

        var nowUtc = DateTime.UtcNow;
        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
        var job = new ServiceJob
        {
            Title = $"Karantina İade Tamiri: {product.ProductName}",
            Description = $"İade No: {item.SalesReturn?.ReturnNumber ?? item.SalesReturnId.ToString()} | Arıza: {defectReason.Trim()}",
            WorkOrderType = WorkOrderType.Repair,
            Status = JobStatus.Pending,
            RepairStatus = RepairStatus.Registered,
            DeviceModel = product.ProductName,
            CreatedDate = nowUtc
        };
        ctx.ServiceJobs.Add(job);
        await ctx.SaveChangesAsync(cancellationToken);

        ctx.ActivityLogs.Add(new ActivityLog
        {
            Action = "Create",
            ActionType = "Create",
            EntityName = "SalesReturnItem",
            RecordId = salesReturnItemId.ToString(),
            ReferenceId = handoffRef,
            Description = $"Karantina iade satırı dahili tamir SR-{job.Id:D5} kaydına yönlendirildi.",
            Username = actor,
            Timestamp = nowUtc,
            UserAgent = "WPF Client"
        });
        await ctx.SaveChangesAsync(cancellationToken);

        _workstationNotifier?.NotifyChanged("ServiceJobs", job.Id);
        _workstationNotifier?.NotifyChanged("Products", item.ProductId);
        return Result.Success(new QuarantineHandoffResultDto(salesReturnItemId, "Repair", job.Id, $"SR-{job.Id:D5}"));
    }

    private static ServiceJobLoanerDto ToLoanerDto(ServiceJobLoaner l) => new(
        l.Id, l.ServiceJobId, l.CustomerId, l.ProductId, l.WarehouseId,
        l.DeviceDescription, l.SerialNumber, l.IssuedAtUtc, l.ReturnedAtUtc, l.IssuedBy, l.Notes);
}
