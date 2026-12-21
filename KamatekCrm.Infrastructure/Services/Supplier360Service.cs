using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed partial class Supplier360Service : ISupplier360Service
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;

    public Supplier360Service(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? workstationNotifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _workstationNotifier = workstationNotifier;
    }

    // ======================== Ãƒâ€¡OKLU YETKÃ„Â°LÃ„Â° KÃ„Â°Ã…ÂÃ„Â°LER ========================

    public async Task<Result<IReadOnlyList<SupplierContactDto>>> GetContactsAsync(
        int supplierId,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierContactDto>>(Array.Empty<SupplierContactDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var list = await ctx.SupplierContacts.AsNoTracking()
            .Where(c => c.SupplierId == supplierId && !c.IsDeleted)
            .OrderByDescending(c => c.IsPrimary)
            .ThenBy(c => c.FullName)
            .Take(100)
            .Select(c => new SupplierContactDto(
                c.Id, c.SupplierId, c.FullName, c.RoleTitle, c.Phone, c.Email, c.IsPrimary, c.Notes, c.CreatedAtUtc))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<SupplierContactDto>>(list);
    }

    public async Task<Result<SupplierContactDto>> SaveContactAsync(
        SupplierContactRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SupplierId <= 0 || string.IsNullOrWhiteSpace(request.FullName))
            return Result.Failure<SupplierContactDto>("TedarikÃƒÂ§i ve yetkili ad soyad zorunludur.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            try
            {
                if (request.IsPrimary)
                {
                    var others = await ctx.SupplierContacts
                        .Where(c => c.SupplierId == request.SupplierId && !c.IsDeleted && c.Id != request.Id && c.IsPrimary)
                        .ToListAsync(cancellationToken);
                    foreach (var other in others) other.IsPrimary = false;
                }

                SupplierContact entity;
                if (request.Id > 0)
                {
                    entity = await ctx.SupplierContacts.SingleOrDefaultAsync(c => c.Id == request.Id && !c.IsDeleted, cancellationToken)
                        ?? throw new InvalidOperationException("Yetkili kaydÃ„Â± bulunamadÃ„Â±.");
                }
                else
                {
                    entity = new SupplierContact
                    {
                        SupplierId = request.SupplierId,
                        CreatedAtUtc = DateTime.UtcNow
                    };
                    ctx.SupplierContacts.Add(entity);
                }

                entity.FullName = request.FullName.Trim();
                entity.RoleTitle = string.IsNullOrWhiteSpace(request.RoleTitle) ? "SatÃ„Â±Ã…Å¸" : request.RoleTitle.Trim();
                entity.Phone = request.Phone?.Trim() ?? string.Empty;
                entity.Email = request.Email?.Trim() ?? string.Empty;
                entity.IsPrimary = request.IsPrimary;
                entity.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                return Result.Success(new SupplierContactDto(
                    entity.Id, entity.SupplierId, entity.FullName, entity.RoleTitle,
                    entity.Phone, entity.Email, entity.IsPrimary, entity.Notes, entity.CreatedAtUtc));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<SupplierContactDto>($"Yetkili kaydedilemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result> SoftDeleteContactAsync(int contactId, CancellationToken cancellationToken = default)
    {
        if (contactId <= 0) return Result.Failure("GeÃƒÂ§ersiz yetkili kaydÃ„Â±.");
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var entity = await ctx.SupplierContacts.FindAsync([contactId], cancellationToken);
        if (entity is null) return Result.Failure("Yetkili bulunamadÃ„Â±.");
        entity.IsDeleted = true;
        entity.IsPrimary = false;
        await ctx.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    // ======================== TEDARÃ„Â°KÃƒâ€¡Ã„Â° BELGE DMS (NO FAKE CUSTOMER FK) ========================

    public async Task<Result<IReadOnlyList<SupplierDocumentDto>>> GetDocumentsAsync(
        int supplierId,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierDocumentDto>>(Array.Empty<SupplierDocumentDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var list = await ctx.SupplierDocuments.AsNoTracking()
            .Where(d => d.SupplierId == supplierId && !d.IsDeleted)
            .OrderByDescending(d => d.UploadedAtUtc)
            .Take(150)
            .Select(d => new SupplierDocumentDto(
                d.Id, d.SupplierId, d.SupplierTransactionId, d.Category, d.FileName,
                d.RelativePath, d.MimeType, d.SizeBytes, d.Sha256, d.UploadedAtUtc, d.UploadedBy))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<SupplierDocumentDto>>(list);
    }

    public async Task<Result<SupplierDocumentDto>> UploadDocumentBytesAsync(
        int supplierId,
        long? supplierTransactionId,
        string category,
        string fileName,
        byte[] bytes,
        string mimeType,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0 || string.IsNullOrWhiteSpace(fileName) || bytes == null || bytes.Length == 0)
            return Result.Failure<SupplierDocumentDto>("GeÃƒÂ§erli tedarikÃƒÂ§i ve dosya iÃƒÂ§eriÃ„Å¸i gereklidir.");

        var sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        // AynÃ„Â± tedarikÃƒÂ§ide mÃƒÂ¼kerrer SHA-256 kontrolÃƒÂ¼ (idempotent)
        var duplicate = await ctx.SupplierDocuments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.SupplierId == supplierId && !d.IsDeleted && d.Sha256 == sha256, cancellationToken);
        if (duplicate != null)
        {
            return Result.Success(new SupplierDocumentDto(
                duplicate.Id, duplicate.SupplierId, duplicate.SupplierTransactionId, duplicate.Category,
                duplicate.FileName, duplicate.RelativePath, duplicate.MimeType, duplicate.SizeBytes,
                duplicate.Sha256, duplicate.UploadedAtUtc, duplicate.UploadedBy));
        }

        var rootDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "KamatekCrm", "dms", "suppliers", supplierId.ToString());
        Directory.CreateDirectory(rootDir);

        var safeFileName = $"{DateTime.UtcNow:yyyyMMddHHmmss}_{Path.GetFileName(fileName)}";
        var fullPath = Path.Combine(rootDir, safeFileName);
        await File.WriteAllBytesAsync(fullPath, bytes, cancellationToken);

        var relPath = Path.Combine("dms", "suppliers", supplierId.ToString(), safeFileName);
        var doc = new SupplierDocument
        {
            SupplierId = supplierId,
            SupplierTransactionId = supplierTransactionId,
            Category = string.IsNullOrWhiteSpace(category) ? "General" : category.Trim(),
            FileName = Path.GetFileName(fileName),
            RelativePath = relPath,
            MimeType = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType.Trim(),
            SizeBytes = bytes.LongLength,
            Sha256 = sha256,
            UploadedAtUtc = DateTime.UtcNow,
            UploadedBy = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim(),
            IsDeleted = false
        };

        ctx.SupplierDocuments.Add(doc);
        await ctx.SaveChangesAsync(cancellationToken);

        return Result.Success(new SupplierDocumentDto(
            doc.Id, doc.SupplierId, doc.SupplierTransactionId, doc.Category, doc.FileName,
            doc.RelativePath, doc.MimeType, doc.SizeBytes, doc.Sha256, doc.UploadedAtUtc, doc.UploadedBy));
    }

    public async Task<Result> SoftDeleteDocumentAsync(long documentId, string actor, CancellationToken cancellationToken = default)
    {
        if (documentId <= 0) return Result.Failure("GeÃƒÂ§ersiz belge.");
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var doc = await ctx.SupplierDocuments.FindAsync([documentId], cancellationToken);
        if (doc is null) return Result.Failure("Belge bulunamadÃ„Â±.");
        doc.IsDeleted = true;
        await ctx.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    // ======================== ÃƒÅ“RÃƒÅ“N-FÃ„Â°YAT KATALOÃ„ÂU & KIYASLAMA ========================

    public async Task<Result<IReadOnlyList<SupplierCatalogComparisonDto>>> GetSupplierCatalogWithComparisonAsync(
        int supplierId,
        bool canViewCost,
        int take = 150,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierCatalogComparisonDto>>(Array.Empty<SupplierCatalogComparisonDto>());

        var limit = Math.Clamp(take, 1, 300);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var myRows = await ctx.SupplierProducts.AsNoTracking()
            .Where(sp => sp.SupplierId == supplierId)
            .OrderByDescending(sp => sp.IsPreferred)
            .ThenBy(sp => sp.Product.ProductName)
            .Take(limit)
            .Select(sp => new
            {
                sp.Id,
                sp.SupplierId,
                sp.ProductId,
                ProductSku = sp.Product.SKU,
                ProductName = sp.Product.ProductName,
                sp.SupplierSku,
                sp.LastUnitCost,
                sp.Currency,
                sp.LeadTimeDays,
                sp.MinOrderQty,
                sp.LastPurchasedAtUtc,
                sp.IsPreferred
            })
            .ToListAsync(cancellationToken);

        if (myRows.Count == 0)
            return Result.Success<IReadOnlyList<SupplierCatalogComparisonDto>>(Array.Empty<SupplierCatalogComparisonDto>());

        var productIds = myRows.Select(r => r.ProductId).Distinct().ToList();
        var allOffers = await ctx.SupplierProducts.AsNoTracking()
            .Where(sp => productIds.Contains(sp.ProductId) && sp.Supplier.IsActive && !sp.Supplier.IsDeleted)
            .Select(sp => new
            {
                sp.ProductId,
                SupplierName = string.IsNullOrWhiteSpace(sp.Supplier.CompanyName) ? sp.Supplier.Name : sp.Supplier.CompanyName,
                sp.LastUnitCost,
                sp.LeadTimeDays
            })
            .ToListAsync(cancellationToken);

        var byProduct = allOffers.GroupBy(x => x.ProductId).ToDictionary(g => g.Key, g => g.ToList());

        var result = new List<SupplierCatalogComparisonDto>(myRows.Count);
        foreach (var row in myRows)
        {
            string? cheapestName = null;
            decimal? cheapestCost = null;
            decimal? costDiffPercent = null;
            string? fastestName = null;
            int? fastestDays = null;

            if (byProduct.TryGetValue(row.ProductId, out var offers) && offers.Count > 0)
            {
                var fastest = offers.OrderBy(o => o.LeadTimeDays).First();
                fastestName = fastest.SupplierName;
                fastestDays = fastest.LeadTimeDays;

                if (canViewCost)
                {
                    var validCostOffers = offers.Where(o => o.LastUnitCost > 0m).OrderBy(o => o.LastUnitCost).ToList();
                    if (validCostOffers.Count > 0)
                    {
                        var cheapest = validCostOffers[0];
                        cheapestName = cheapest.SupplierName;
                        cheapestCost = cheapest.LastUnitCost;
                        if (row.LastUnitCost > 0m && cheapest.LastUnitCost > 0m)
                        {
                            costDiffPercent = Math.Round(((row.LastUnitCost - cheapest.LastUnitCost) / cheapest.LastUnitCost) * 100m, 1);
                        }
                    }
                }
            }

            result.Add(new SupplierCatalogComparisonDto(
                row.Id,
                row.SupplierId,
                row.ProductId,
                row.ProductSku,
                row.ProductName,
                row.SupplierSku,
                canViewCost ? row.LastUnitCost : null,
                row.Currency,
                row.LeadTimeDays,
                row.MinOrderQty,
                row.LastPurchasedAtUtc,
                row.IsPreferred,
                cheapestName,
                cheapestCost,
                costDiffPercent,
                fastestName,
                fastestDays));
        }

        return Result.Success<IReadOnlyList<SupplierCatalogComparisonDto>>(result);
    }

    public async Task<Result<int>> UpsertSupplierProductAsync(
        SupplierProductUpsertRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SupplierId <= 0 || request.ProductId <= 0)
            return Result.Failure<int>("TedarikÃƒÂ§i ve ÃƒÂ¼rÃƒÂ¼n seÃƒÂ§ilmelidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await ctx.SupplierProducts
            .SingleOrDefaultAsync(sp => sp.SupplierId == request.SupplierId && sp.ProductId == request.ProductId, cancellationToken);

        var nowUtc = DateTime.UtcNow;
        if (existing is null)
        {
            existing = new SupplierProduct
            {
                SupplierId = request.SupplierId,
                ProductId = request.ProductId
            };
            ctx.SupplierProducts.Add(existing);
        }

        existing.SupplierSku = request.SupplierSku?.Trim() ?? string.Empty;
        existing.LastUnitCost = FinancialCalculator.RoundMoney(Math.Max(0m, request.LastUnitCost));
        existing.Currency = string.IsNullOrWhiteSpace(request.Currency) ? "TRY" : request.Currency.Trim().ToUpperInvariant();
        existing.LeadTimeDays = Math.Max(0, request.LeadTimeDays);
        existing.MinOrderQty = Math.Max(1, request.MinOrderQty);
        existing.IsPreferred = request.IsPreferred;
        existing.UpdatedAtUtc = nowUtc;

        await ctx.SaveChangesAsync(cancellationToken);
        return Result.Success(existing.Id);
    }

    // ======================== 0-LLM PERFORMANS KARNESÃ„Â° ========================

    public async Task<Result<SupplierPerformanceScorecardDto>> GetSupplierPerformanceScorecardAsync(
        int supplierId,
        bool canViewCost,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success(new SupplierPerformanceScorecardDto(0, null, null, null, null, null));

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var nowUtc = DateTime.UtcNow;
        var twelveMonthsAgoUtc = nowUtc.AddMonths(-12);

        var orders = await ctx.PurchaseOrders.AsNoTracking()
            .Where(po => po.SupplierId == supplierId && po.Status != PurchaseStatus.Cancelled)
            .Select(po => new
            {
                po.Id,
                po.OrderDate,
                po.TotalAmount,
                FirstReceiptUtc = po.Receipts.OrderBy(r => r.ReceiptDateUtc).Select(r => (DateTime?)r.ReceiptDateUtc).FirstOrDefault(),
                LeadTimeDays = po.Items.Select(i => (int?)i.Quantity).Count() // placeholder avoided below
            })
            .ToListAsync(cancellationToken);

        if (orders.Count == 0)
            return Result.Success(new SupplierPerformanceScorecardDto(0, null, null, null, canViewCost ? 0m : null, null));

        var totalOrders = orders.Count;
        var lastOrderDate = orders.Max(o => o.OrderDate);
        decimal? volume12m = canViewCost
            ? FinancialCalculator.RoundMoney(orders.Where(o => o.OrderDate >= twelveMonthsAgoUtc).Sum(o => o.TotalAmount))
            : null;

        var receivedOrders = orders.Where(o => o.FirstReceiptUtc.HasValue).ToList();
        decimal? avgDeliveryDays = null;
        decimal? onTimeRate = null;
        if (receivedOrders.Count > 0)
        {
            var deliveryDays = receivedOrders
                .Select(o => Math.Max(0.0, (o.FirstReceiptUtc!.Value - o.OrderDate).TotalDays))
                .ToList();
            avgDeliveryDays = Math.Round((decimal)deliveryDays.Average(), 1);
            var onTimeCount = deliveryDays.Count(d => d <= 5.0);
            onTimeRate = Math.Round((decimal)onTimeCount * 100m / receivedOrders.Count, 1);
        }

        var orderIds = orders.Select(o => o.Id).ToList();
        var totalOrderedQty = await ctx.PurchaseOrderItems.AsNoTracking()
            .Where(i => i.PurchaseOrderId.HasValue && orderIds.Contains(i.PurchaseOrderId.Value))
            .SumAsync(i => (int?)i.Quantity, cancellationToken) ?? 0;

        decimal? returnRate = null;
        if (totalOrderedQty > 0)
        {
            var returnedQty = await ctx.PurchaseReturnItems.AsNoTracking()
                .Where(ri => orderIds.Contains(ri.PurchaseReturn.PurchaseOrderId))
                .SumAsync(ri => (int?)ri.Quantity, cancellationToken) ?? 0;
            returnRate = Math.Round((decimal)returnedQty * 100m / totalOrderedQty, 1);
        }

        return Result.Success(new SupplierPerformanceScorecardDto(
            totalOrders,
            onTimeRate,
            avgDeliveryDays,
            returnRate,
            volume12m,
            lastOrderDate));
    }

    // ======================== T3: TEDARÃ„Â°KÃƒâ€¡Ã„Â° RMA / GARANTÃ„Â° Ã„Â°ADE MOTORU ========================

    public async Task<Result<IReadOnlyList<SupplierRmaDto>>> GetSupplierRmasAsync(
        int supplierId,
        bool includeResolved = true,
        bool canViewCost = false,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierRmaDto>>(Array.Empty<SupplierRmaDto>());

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var query = ctx.SupplierRmas.AsNoTracking().Where(r => r.SupplierId == supplierId);
        if (!includeResolved)
            query = query.Where(r => r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting);

        var rows = await query
            .OrderByDescending(r => r.SentAtUtc)
            .Take(150)
            .Select(r => new SupplierRmaDto(
                r.Id,
                r.RmaNumber,
                r.SupplierId,
                string.IsNullOrWhiteSpace(r.Supplier.CompanyName) ? r.Supplier.Name : r.Supplier.CompanyName,
                r.ProductId,
                r.Product.SKU,
                r.Product.ProductName,
                r.PurchaseOrderId,
                r.ServiceJobId,
                r.WarehouseId,
                r.StockDeductedOnSend,
                r.SerialNumber,
                r.Quantity,
                canViewCost ? r.UnitCost : null,
                r.Status,
                r.Reason,
                r.ResolutionNote,
                canViewCost ? r.CreditNoteAmount : null,
                r.SupplierTransactionId,
                r.SentAtUtc,
                r.ResolvedAtUtc,
                r.CreatedBy))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<SupplierRmaDto>>(rows);
    }

    public async Task<Result<IReadOnlyList<SupplierRmaDto>>> GetOpenRmasSummaryAsync(
        int maxResults = 50,
        CancellationToken cancellationToken = default)
    {
        var limit = Math.Clamp(maxResults, 1, 200);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rows = await ctx.SupplierRmas.AsNoTracking()
            .Where(r => r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting)
            .OrderBy(r => r.SentAtUtc)
            .Take(limit)
            .Select(r => new SupplierRmaDto(
                r.Id,
                r.RmaNumber,
                r.SupplierId,
                string.IsNullOrWhiteSpace(r.Supplier.CompanyName) ? r.Supplier.Name : r.Supplier.CompanyName,
                r.ProductId,
                r.Product.SKU,
                r.Product.ProductName,
                r.PurchaseOrderId,
                r.ServiceJobId,
                r.WarehouseId,
                r.StockDeductedOnSend,
                r.SerialNumber,
                r.Quantity,
                null,
                r.Status,
                r.Reason,
                r.ResolutionNote,
                null,
                r.SupplierTransactionId,
                r.SentAtUtc,
                r.ResolvedAtUtc,
                r.CreatedBy))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<SupplierRmaDto>>(rows);
    }

    public async Task<Result<SupplierRmaDto>> CreateSupplierRmaAsync(
        CreateSupplierRmaRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.SupplierId <= 0 || request.ProductId <= 0 || request.Quantity <= 0)
            return Result.Failure<SupplierRmaDto>("TedarikÃƒÂ§i, ÃƒÂ¼rÃƒÂ¼n ve pozitif adet zorunludur.");
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Result.Failure<SupplierRmaDto>("RMA / iade nedeni zorunludur.");
        if (request.DeductFromWarehouse && (!request.WarehouseId.HasValue || request.WarehouseId.Value <= 0))
            return Result.Failure<SupplierRmaDto>("Depodan stok dÃƒÂ¼Ã…Å¸ÃƒÂ¼mÃƒÂ¼ iÃƒÂ§in geÃƒÂ§erli bir depo seÃƒÂ§ilmelidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            try
            {
                var supplier = await ctx.Suppliers.FindAsync([request.SupplierId], cancellationToken);
                if (supplier is null) return Result.Failure<SupplierRmaDto>("TedarikÃƒÂ§i bulunamadÃ„Â±.");

                var product = await ctx.Products.FindAsync([request.ProductId], cancellationToken);
                if (product is null) return Result.Failure<SupplierRmaDto>("ÃƒÅ“rÃƒÂ¼n bulunamadÃ„Â±.");

                var nowUtc = DateTime.UtcNow;
                var actor = string.IsNullOrWhiteSpace(request.CreatedBy) ? "Sistem" : request.CreatedBy.Trim();
                var rmaNumber = $"RMA-{nowUtc:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
                var unitCost = FinancialCalculator.RoundMoney(product.AverageCost > 0m ? product.AverageCost : product.PurchasePrice);

                if (request.DeductFromWarehouse && request.WarehouseId.HasValue)
                {
                    var inventory = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == product.Id && i.WarehouseId == request.WarehouseId.Value, cancellationToken);
                    if (inventory is null || inventory.Quantity < request.Quantity)
                        return Result.Failure<SupplierRmaDto>($"SeÃƒÂ§ili depoda yeterli stok yok (Mevcut: {inventory?.Quantity ?? 0}).");

                    inventory.Quantity -= request.Quantity;
                    product.TotalStockQuantity = Math.Max(0, product.TotalStockQuantity - request.Quantity);

                    ctx.StockTransactions.Add(new StockTransaction
                    {
                        Date = nowUtc,
                        ProductId = product.Id,
                        SourceWarehouseId = request.WarehouseId.Value,
                        Quantity = request.Quantity,
                        UnitCost = unitCost,
                        TransactionType = StockTransactionType.ReturnToSupplier,
                        Description = $"TedarikÃƒÂ§i RMA: {rmaNumber}",
                        ReferenceId = rmaNumber,
                        SerialNumber = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim(),
                        UserId = actor
                    });
                }

                var rma = new SupplierRma
                {
                    RmaNumber = rmaNumber,
                    SupplierId = supplier.Id,
                    ProductId = product.Id,
                    PurchaseOrderId = request.PurchaseOrderId,
                    ServiceJobId = request.ServiceJobId,
                    WarehouseId = request.WarehouseId,
                    StockDeductedOnSend = request.DeductFromWarehouse,
                    SerialNumber = string.IsNullOrWhiteSpace(request.SerialNumber) ? null : request.SerialNumber.Trim(),
                    Quantity = request.Quantity,
                    UnitCost = unitCost,
                    Status = SupplierRmaStatus.Sent,
                    Reason = request.Reason.Trim(),
                    SentAtUtc = nowUtc,
                    CreatedBy = actor
                };

                ctx.SupplierRmas.Add(rma);
                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = "SupplierRma",
                    RecordId = rmaNumber,
                    ReferenceId = rmaNumber,
                    Description = $"TedarikÃƒÂ§i RMA oluÃ…Å¸turuldu ({product.ProductName} x{request.Quantity}).",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                var supplierName = string.IsNullOrWhiteSpace(supplier.CompanyName) ? supplier.Name : supplier.CompanyName;
                return Result.Success(new SupplierRmaDto(
                    rma.Id, rma.RmaNumber, rma.SupplierId, supplierName, rma.ProductId, product.SKU, product.ProductName,
                    rma.PurchaseOrderId, rma.ServiceJobId, rma.WarehouseId, rma.StockDeductedOnSend, rma.SerialNumber,
                    rma.Quantity, rma.UnitCost, rma.Status, rma.Reason, rma.ResolutionNote, rma.CreditNoteAmount,
                    rma.SupplierTransactionId, rma.SentAtUtc, rma.ResolvedAtUtc, rma.CreatedBy));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<SupplierRmaDto>($"RMA oluÃ…Å¸turulamadÃ„Â±: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<SupplierRmaDto>> TransitionSupplierRmaStatusAsync(
        int rmaId,
        SupplierRmaResolveRequest request,
        CancellationToken cancellationToken = default)
    {
        if (rmaId <= 0) return Result.Failure<SupplierRmaDto>("GeÃƒÂ§ersiz RMA kaydÃ„Â±.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            try
            {
                var rma = await ctx.SupplierRmas
                    .Include(r => r.Supplier)
                    .Include(r => r.Product)
                    .SingleOrDefaultAsync(r => r.Id == rmaId, cancellationToken);
                if (rma is null) return Result.Failure<SupplierRmaDto>("RMA kaydÃ„Â± bulunamadÃ„Â±.");

                // Ãƒâ€¡ift kapanÃ„Â±Ã…Å¸ kilidi
                if (rma.Status is SupplierRmaStatus.Replaced or SupplierRmaStatus.CreditNote or SupplierRmaStatus.Rejected)
                    return Result.Failure<SupplierRmaDto>("Bu RMA kaydÃ„Â± zaten sonuÃƒÂ§landÃ„Â±rÃ„Â±lmÃ„Â±Ã…Å¸.");

                var nowUtc = DateTime.UtcNow;
                var actor = string.IsNullOrWhiteSpace(request.Actor) ? "Sistem" : request.Actor.Trim();

                if (request.NewStatus == SupplierRmaStatus.Inspecting)
                {
                    rma.Status = SupplierRmaStatus.Inspecting;
                    if (!string.IsNullOrWhiteSpace(request.ResolutionNote))
                        rma.ResolutionNote = request.ResolutionNote.Trim();
                }
                else if (request.NewStatus == SupplierRmaStatus.CreditNote)
                {
                    var credit = FinancialCalculator.RoundMoney(request.CreditNoteAmount);
                    if (credit <= 0m)
                        return Result.Failure<SupplierRmaDto>("Alacak dekontu tutarÃ„Â± sÃ„Â±fÃ„Â±rdan bÃƒÂ¼yÃƒÂ¼k olmalÃ„Â±dÃ„Â±r.");

                    rma.Supplier.Balance = FinancialCalculator.RoundMoney(rma.Supplier.Balance - credit);
                    var ledger = new SupplierTransaction
                    {
                        SupplierId = rma.SupplierId,
                        PurchaseOrderId = rma.PurchaseOrderId,
                        Type = SupplierTransactionType.Return,
                        PaymentMethod = PaymentMethod.OnAccount,
                        Amount = credit,
                        ReferenceNo = rma.RmaNumber,
                        Description = $"RMA Alacak Dekontu Mahsubu ({rma.RmaNumber} - {rma.Product.ProductName})",
                        CreatedAtUtc = nowUtc,
                        CreatedBy = actor
                    };
                    ctx.SupplierTransactions.Add(ledger);
                    await ctx.SaveChangesAsync(cancellationToken);

                    rma.CreditNoteAmount = credit;
                    rma.SupplierTransactionId = ledger.Id;
                    rma.Status = SupplierRmaStatus.CreditNote;
                    rma.ResolutionNote = string.IsNullOrWhiteSpace(request.ResolutionNote) ? "Alacak dekontu borÃƒÂ§tan dÃƒÂ¼Ã…Å¸ÃƒÂ¼ldÃƒÂ¼." : request.ResolutionNote.Trim();
                    rma.ResolvedAtUtc = nowUtc;
                }
                else if (request.NewStatus == SupplierRmaStatus.Replaced)
                {
                    var targetWhId = request.TargetWarehouseId ?? rma.WarehouseId;
                    if (!targetWhId.HasValue || targetWhId.Value <= 0)
                        return Result.Failure<SupplierRmaDto>("DeÃ„Å¸iÃ…Å¸im giriÃ…Å¸i iÃƒÂ§in hedef depo seÃƒÂ§ilmelidir.");

                    var wh = await ctx.Warehouses.SingleOrDefaultAsync(w => w.Id == targetWhId.Value && w.IsActive && !w.IsQuarantine, cancellationToken);
                    if (wh is null) return Result.Failure<SupplierRmaDto>("GeÃƒÂ§erli hedef depo bulunamadÃ„Â±.");

                    var inventory = await ctx.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == rma.ProductId && i.WarehouseId == targetWhId.Value, cancellationToken);
                    if (inventory is null)
                    {
                        inventory = new Inventory { ProductId = rma.ProductId, WarehouseId = targetWhId.Value, Quantity = 0, AverageCost = rma.UnitCost };
                        ctx.Inventories.Add(inventory);
                    }

                    inventory.Quantity += rma.Quantity;
                    rma.Product.TotalStockQuantity += rma.Quantity;

                    var serialToRecord = string.IsNullOrWhiteSpace(request.ReplacementSerialNumber)
                        ? rma.SerialNumber
                        : request.ReplacementSerialNumber.Trim();

                    ctx.StockTransactions.Add(new StockTransaction
                    {
                        Date = nowUtc,
                        ProductId = rma.ProductId,
                        TargetWarehouseId = targetWhId.Value,
                        Quantity = rma.Quantity,
                        UnitCost = rma.UnitCost,
                        TransactionType = StockTransactionType.In,
                        Description = $"RMA DeÃ„Å¸iÃ…Å¸im GiriÃ…Å¸i: {rma.RmaNumber}",
                        ReferenceId = rma.RmaNumber,
                        SerialNumber = serialToRecord,
                        UserId = actor
                    });

                    if (!string.IsNullOrWhiteSpace(serialToRecord))
                    {
                        var existingSerial = await ctx.ProductSerials
                            .FirstOrDefaultAsync(s => s.SerialNumber.ToLower() == serialToRecord.ToLower(), cancellationToken);
                        if (existingSerial != null)
                            existingSerial.CurrentWarehouseId = targetWhId.Value;
                        else
                            ctx.ProductSerials.Add(new ProductSerial
                            {
                                SerialNumber = serialToRecord,
                                ProductId = rma.ProductId,
                                CurrentWarehouseId = targetWhId.Value,
                                PurchaseOrderId = rma.PurchaseOrderId
                            });
                    }

                    rma.Status = SupplierRmaStatus.Replaced;
                    rma.ResolutionNote = string.IsNullOrWhiteSpace(request.ResolutionNote) ? "Yeni ÃƒÂ¼rÃƒÂ¼n deÃ„Å¸iÃ…Å¸imle depoya alÃ„Â±ndÃ„Â±." : request.ResolutionNote.Trim();
                    rma.ResolvedAtUtc = nowUtc;
                }
                else if (request.NewStatus == SupplierRmaStatus.Rejected)
                {
                    if (string.IsNullOrWhiteSpace(request.ResolutionNote))
                        return Result.Failure<SupplierRmaDto>("Red sonucu iÃƒÂ§in gerekÃƒÂ§e zorunludur.");

                    rma.Status = SupplierRmaStatus.Rejected;
                    rma.ResolutionNote = request.ResolutionNote.Trim();
                    rma.ResolvedAtUtc = nowUtc;
                }
                else
                {
                    return Result.Failure<SupplierRmaDto>("GeÃƒÂ§ersiz RMA durum geÃƒÂ§iÃ…Å¸i.");
                }

                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Update",
                    ActionType = "Update",
                    EntityName = "SupplierRma",
                    RecordId = rma.RmaNumber,
                    ReferenceId = rma.RmaNumber,
                    Description = $"RMA durumu gÃƒÂ¼ncellendi: {rma.Status} ({rma.ResolutionNote})",
                    Username = actor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                // @anchor: wf2a-w06-rma-reverse-wakeup
                var isTerminalRma = rma.Status is SupplierRmaStatus.Replaced
                    or SupplierRmaStatus.CreditNote
                    or SupplierRmaStatus.Rejected;
                if (isTerminalRma && rma.ServiceJobId.HasValue)
                {
                    var linkedJob = await ctx.ServiceJobs
                        .SingleOrDefaultAsync(j => j.Id == rma.ServiceJobId.Value && !j.IsDeleted, cancellationToken);
                    if (linkedJob is not null)
                    {
                        var rmaNote = $"TedarikÃƒÂ§i RMA #{rma.RmaNumber} sonuÃƒÂ§landÃ„Â±: {rma.Status} ({rma.ResolutionNote})";
                        linkedJob.Description = string.IsNullOrWhiteSpace(linkedJob.Description)
                            ? rmaNote
                            : $"{linkedJob.Description}\n{rmaNote}";
                        if (linkedJob.RepairStatus is RepairStatus.SentToFactory or RepairStatus.WaitingForParts)
                            linkedJob.RepairStatus = RepairStatus.InRepair;
                        if (linkedJob.Status == JobStatus.WaitingForParts)
                            linkedJob.Status = JobStatus.InProgress;

                        ctx.ActivityLogs.Add(new ActivityLog
                        {
                            Action = "Update",
                            ActionType = "Update",
                            EntityName = "ServiceJob",
                            RecordId = linkedJob.Id.ToString(),
                            ReferenceId = rma.RmaNumber,
                            Description = rmaNote,
                            Username = actor,
                            Timestamp = nowUtc,
                            UserAgent = "WPF Client"
                        });
                    }
                }

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                var supplierName = string.IsNullOrWhiteSpace(rma.Supplier.CompanyName) ? rma.Supplier.Name : rma.Supplier.CompanyName;
                return Result.Success(new SupplierRmaDto(
                    rma.Id, rma.RmaNumber, rma.SupplierId, supplierName, rma.ProductId, rma.Product.SKU, rma.Product.ProductName,
                    rma.PurchaseOrderId, rma.ServiceJobId, rma.WarehouseId, rma.StockDeductedOnSend, rma.SerialNumber,
                    rma.Quantity, rma.UnitCost, rma.Status, rma.Reason, rma.ResolutionNote, rma.CreditNoteAmount,
                    rma.SupplierTransactionId, rma.SentAtUtc, rma.ResolvedAtUtc, rma.CreatedBy));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<SupplierRmaDto>($"RMA gÃƒÂ¼ncellenemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    // ======================== T3: TEDARÃ„Â°KÃƒâ€¡Ã„Â°DEN TEK TIK KRÃ„Â°TÃ„Â°K STOK PO ========================

    public async Task<Result<CriticalPoDraftResult>> CreateCriticalStockDraftPoForSupplierAsync(
        int supplierId,
        string actor,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Failure<CriticalPoDraftResult>("GeÃƒÂ§erli bir tedarikÃƒÂ§i seÃƒÂ§ilmelidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var supplier = await ctx.Suppliers.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == supplierId && !s.IsDeleted && s.IsActive, cancellationToken);
        if (supplier is null)
            return Result.Failure<CriticalPoDraftResult>("Aktif tedarikÃƒÂ§i bulunamadÃ„Â±.");

        // 1) TedarikÃƒÂ§iye baÃ„Å¸lÃ„Â± tÃƒÂ¼m ÃƒÂ¼rÃƒÂ¼nleri HEM Product.SupplierId HEM SupplierProducts ÃƒÂ¼zerinden topla
        var catalogByProduct = await ctx.SupplierProducts.AsNoTracking()
            .Where(sp => sp.SupplierId == supplierId)
            .ToDictionaryAsync(sp => sp.ProductId, sp => sp, cancellationToken);

        var catalogProductIds = catalogByProduct.Keys.ToList();
        var products = await ctx.Products.AsNoTracking()
            .Where(p => !p.IsDeleted && (p.SupplierId == supplierId || catalogProductIds.Contains(p.Id)))
            .Take(300)
            .ToListAsync(cancellationToken);

        if (products.Count == 0)
            return Result.Success(new CriticalPoDraftResult(null, null, 0, 0m, "Bu tedarikÃƒÂ§iye baÃ„Å¸lÃ„Â± ÃƒÂ¼rÃƒÂ¼n bulunamadÃ„Â±."));

        var productIds = products.Select(p => p.Id).ToList();
        var nowUtc = DateTime.UtcNow;
        var sinceUtc = nowUtc.AddDays(-30);

        var reservedByProduct = await ctx.StockReservations.AsNoTracking()
            .Where(r => productIds.Contains(r.ProductId) && r.IsActive && (!r.ExpiresAt.HasValue || r.ExpiresAt > nowUtc))
            .GroupBy(r => r.ProductId)
            .Select(g => new { ProductId = g.Key, Total = g.Sum(r => r.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Total, cancellationToken);

        var openPoPendingByProduct = await ctx.PurchaseOrderItems.AsNoTracking()
            .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value) &&
                        i.PurchaseOrder != null &&
                        (i.PurchaseOrder.Status == PurchaseStatus.Pending ||
                         i.PurchaseOrder.Status == PurchaseStatus.Ordered ||
                         i.PurchaseOrder.Status == PurchaseStatus.Shipped ||
                         i.PurchaseOrder.Status == PurchaseStatus.PartiallyReceived))
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Pending = g.Sum(i => i.Quantity - i.ReceivedQuantity) })
            .ToDictionaryAsync(x => x.ProductId, x => Math.Max(0, x.Pending), cancellationToken);

        var outgoingTypes = new[] { StockTransactionType.Sale, StockTransactionType.ServiceUsage, StockTransactionType.AdjustmentMinus };
        var burn30ByProduct = await ctx.StockTransactions.AsNoTracking()
            .Where(t => t.ProductId.HasValue && productIds.Contains(t.ProductId.Value) && t.Date >= sinceUtc && outgoingTypes.Contains(t.TransactionType))
            .GroupBy(t => t.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, TotalOut = g.Sum(t => t.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.TotalOut, cancellationToken);

        var orderLines = new List<PurchaseOrderItem>();
        foreach (var p in products)
        {
            catalogByProduct.TryGetValue(p.Id, out var sp);
            var reserved = reservedByProduct.TryGetValue(p.Id, out var r) ? r : 0;
            var pendingPo = openPoPendingByProduct.TryGetValue(p.Id, out var pend) ? pend : 0;
            var available = Math.Max(0, p.TotalStockQuantity - reserved);
            var projected = available + pendingPo;

            var leadDays = sp != null && sp.LeadTimeDays > 0 ? sp.LeadTimeDays : (p.LeadTimeDays > 0 ? p.LeadTimeDays : 3);
            var out30 = burn30ByProduct.TryGetValue(p.Id, out var o) ? o : 0;
            var dailyBurn = out30 > 0 ? (decimal)out30 / 30m : 0m;
            int? daysRemaining = dailyBurn > 0m ? (int)Math.Floor(projected / dailyBurn) : (int?)null;

            bool isCritical = projected <= p.MinStockLevel ||
                              projected <= 0 ||
                              (daysRemaining.HasValue && daysRemaining.Value <= leadDays + 7);
            if (!isCritical) continue;

            var burnTarget = dailyBurn > 0m ? (int)Math.Ceiling(dailyBurn * (leadDays + 14)) : 0;
            var minTarget = p.MinStockLevel > 0 ? p.MinStockLevel * 2 : 5;
            var rawQty = Math.Max(1, Math.Max(burnTarget, minTarget) - projected);
            var moq = sp != null && sp.MinOrderQty > 1 ? sp.MinOrderQty : 1;
            var qty = Math.Max(rawQty, moq);

            var unitPrice = FinancialCalculator.RoundMoney(sp != null && sp.LastUnitCost > 0m ? sp.LastUnitCost : p.PurchasePrice);
            var vatRate = p.VatRate > 0 ? p.VatRate : 20m;
            var subTotal = FinancialCalculator.RoundMoney(unitPrice * qty);
            var taxAmount = FinancialCalculator.RoundMoney(subTotal * vatRate / 100m);
            var lineTotal = FinancialCalculator.RoundMoney(subTotal + taxAmount);

            orderLines.Add(new PurchaseOrderItem
            {
                ProductId = p.Id,
                ProductName = p.ProductName,
                Quantity = qty,
                ReceivedQuantity = 0,
                UnitPrice = unitPrice,
                DiscountAmount = 0m,
                TaxRate = vatRate,
                SubTotal = subTotal,
                TaxAmount = taxAmount,
                LineTotal = lineTotal
            });
        }

        if (orderLines.Count == 0)
            return Result.Success(new CriticalPoDraftResult(null, null, 0, 0m, "Bu tedarikÃƒÂ§i iÃƒÂ§in kritik stok kalemi bulunamadÃ„Â±."));

        var safeActor = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();
        return await ctx.ExecuteInTransactionAsync(async tx =>
        {
            try
            {
                var invoiceNo = $"PO-KRITIK-{nowUtc:yyyyMMddHHmm}-{supplierId}";
                var grandTotal = FinancialCalculator.RoundMoney(orderLines.Sum(l => l.LineTotal));
                var po = new PurchaseOrder
                {
                    SupplierId = supplierId,
                    Status = PurchaseStatus.Pending,
                    Date = nowUtc,
                    OrderDate = nowUtc,
                    InvoiceNumber = invoiceNo,
                    TotalAmount = grandTotal,
                    PaymentDueDateUtc = supplier.PaymentTermDays > 0 ? nowUtc.AddDays(supplier.PaymentTermDays) : null,
                    IdempotencyKey = Guid.NewGuid().ToString(),
                    Notes = "TedarikÃƒÂ§i kartÃ„Â±ndan tek tÃ„Â±k kritik stok / Burn-Rate taslak sipariÃ…Å¸i",
                    CreatedBy = safeActor,
                    CreatedDate = nowUtc,
                    Items = orderLines
                };

                ctx.PurchaseOrders.Add(po);
                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = "PurchaseOrder",
                    RecordId = invoiceNo,
                    ReferenceId = invoiceNo,
                    Description = $"TedarikÃƒÂ§i kritik stoklarÃ„Â±ndan taslak PO oluÃ…Å¸turuldu ({orderLines.Count} kalem).",
                    Username = safeActor,
                    Timestamp = nowUtc,
                    UserAgent = "WPF Client"
                });

                await ctx.SaveChangesAsync(cancellationToken);
                if (tx is not null) await tx.CommitAsync(cancellationToken);

                return Result.Success(new CriticalPoDraftResult(
                    po.Id,
                    po.InvoiceNumber,
                    orderLines.Count,
                    grandTotal,
                    $"PO {po.InvoiceNumber} oluÃ…Å¸turuldu ({orderLines.Count} kritik kalem)."));
            }
            catch (Exception ex)
            {
                if (tx is not null) await tx.RollbackAsync(cancellationToken);
                return Result.Failure<CriticalPoDraftResult>($"Kritik stok sipariÃ…Å¸i oluÃ…Å¸turulamadÃ„Â±: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    // ======================== KATEGORÃ„Â° GRUPLAMA & LOGO ========================

    // @anchor: supplier-category-grouping-360
    public async Task<Result<IReadOnlyList<SupplierCategoryGroupDto>>> GetSuppliersGroupedByCategoryAsync(
        string? search = null,
        string? categoryFilter = null,
        CancellationToken cancellationToken = default)
    {
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var query = ctx.Suppliers.AsNoTracking()
            .Where(s => !s.IsDeleted);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(s =>
                s.Name.ToLower().Contains(term) ||
                s.CompanyName.ToLower().Contains(term) ||
                s.ContactPerson.ToLower().Contains(term) ||
                s.Phone.ToLower().Contains(term) ||
                s.Email.ToLower().Contains(term) ||
                s.TaxNumber.ToLower().Contains(term) ||
                (s.SpecialtyCategoriesJson != null && s.SpecialtyCategoriesJson.ToLower().Contains(term)));
        }

        var suppliers = await query
            .OrderBy(s => s.Name)
            .Take(500)
            .Select(s => new
            {
                s.Id,
                s.Name,
                s.CompanyName,
                s.Phone,
                s.Email,
                s.LogoPath,
                s.Balance,
                s.SpecialtyCategoriesJson,
                s.IsActive
            })
            .ToListAsync(cancellationToken);

        if (suppliers.Count == 0)
            return Result.Success<IReadOnlyList<SupplierCategoryGroupDto>>(Array.Empty<SupplierCategoryGroupDto>());

        var supplierIds = suppliers.Select(s => s.Id).ToList();

        // 1. TedarikÃƒÂ§i ÃƒÂ¼rÃƒÂ¼nlerinden gelen distinct kategoriler
        var productCategoryRows = await ctx.SupplierProducts.AsNoTracking()
            .Where(sp => supplierIds.Contains(sp.SupplierId) && sp.Product.Category != null && sp.Product.Category.Name != "")
            .Select(sp => new { sp.SupplierId, CategoryName = sp.Product.Category!.Name })
            .Distinct()
            .ToListAsync(cancellationToken);

        var productCategoriesBySupplier = productCategoryRows
            .GroupBy(x => x.SupplierId)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.CategoryName.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        // 2. AÃƒÂ§Ã„Â±k RMA sayÃ„Â±larÃ„Â±
        var openRmaCounts = await ctx.SupplierRmas.AsNoTracking()
            .Where(r => supplierIds.Contains(r.SupplierId) &&
                        (r.Status == SupplierRmaStatus.Sent || r.Status == SupplierRmaStatus.Inspecting))
            .GroupBy(r => r.SupplierId)
            .Select(g => new { SupplierId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.SupplierId, x => x.Count, cancellationToken);

        // 3. YaklaÃ…Å¸an ilk tamamlanmamÃ„Â±Ã…Å¸ hatÃ„Â±rlatÃ„Â±cÃ„Â±
        var nextReminders = await ctx.SupplierReminders.AsNoTracking()
            .Where(r => supplierIds.Contains(r.SupplierId) && !r.IsCompleted)
            .GroupBy(r => r.SupplierId)
            .Select(g => new { SupplierId = g.Key, NextDue = g.Min(x => x.DueAtUtc) })
            .ToDictionaryAsync(x => x.SupplierId, x => (DateTime?)x.NextDue, cancellationToken);

        // 4. Son gÃƒÂ¶rÃƒÂ¼Ã…Å¸me tarihi
        var lastInteractions = await ctx.SupplierInteractions.AsNoTracking()
            .Where(i => supplierIds.Contains(i.SupplierId))
            .GroupBy(i => i.SupplierId)
            .Select(g => new { SupplierId = g.Key, LastAt = g.Max(x => x.CreatedAtUtc) })
            .ToDictionaryAsync(x => x.SupplierId, x => (DateTime?)x.LastAt, cancellationToken);

        const string uncategorizedBucket = "Kategorisiz";
        var normalizedFilter = string.IsNullOrWhiteSpace(categoryFilter) ||
                               categoryFilter.Equals("TÃƒÂ¼mÃƒÂ¼", StringComparison.OrdinalIgnoreCase) ||
                               categoryFilter.Equals("All", StringComparison.OrdinalIgnoreCase)
            ? null
            : categoryFilter.Trim();

        var groupMap = new Dictionary<string, List<SupplierCategoryCardDto>>(StringComparer.OrdinalIgnoreCase);

        foreach (var s in suppliers)
        {
            var mergedCategories = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var tag in ParseCategoriesJson(s.SpecialtyCategoriesJson))
            {
                if (seen.Add(tag))
                    mergedCategories.Add(tag);
            }

            if (productCategoriesBySupplier.TryGetValue(s.Id, out var prodCats))
            {
                foreach (var cat in prodCats)
                {
                    if (seen.Add(cat))
                        mergedCategories.Add(cat);
                }
            }

            var displayCategories = mergedCategories.Count > 0
                ? mergedCategories
                : new List<string> { uncategorizedBucket };

            if (normalizedFilter is not null &&
                !displayCategories.Any(c => c.Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            openRmaCounts.TryGetValue(s.Id, out var rmaCount);
            nextReminders.TryGetValue(s.Id, out var nextReminderUtc);
            lastInteractions.TryGetValue(s.Id, out var lastInteractionUtc);

            var card = new SupplierCategoryCardDto(
                s.Id,
                s.Name,
                s.CompanyName,
                s.Phone,
                s.Email,
                s.LogoPath,
                s.Balance,
                rmaCount,
                nextReminderUtc,
                lastInteractionUtc,
                displayCategories,
                s.IsActive);

            var targetBuckets = normalizedFilter is not null
                ? new[] { displayCategories.First(c => c.Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase)) }
                : displayCategories.ToArray();

            foreach (var bucket in targetBuckets)
            {
                if (!groupMap.TryGetValue(bucket, out var list))
                {
                    list = new List<SupplierCategoryCardDto>();
                    groupMap[bucket] = list;
                }
                list.Add(card);
            }
        }

        var groups = groupMap
            .OrderBy(kv => kv.Key.Equals(uncategorizedBucket, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(kv => new SupplierCategoryGroupDto(
                kv.Key,
                kv.Value.Count,
                kv.Value.OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList()))
            .ToList();

        return Result.Success<IReadOnlyList<SupplierCategoryGroupDto>>(groups);
    }

    public async Task<Result> UpdateSupplierLogoAndCategoriesAsync(
        int supplierId,
        string? logoPath,
        IReadOnlyList<string>? categories,
        CancellationToken cancellationToken = default,
        string? logoSha256 = null)
    {
        if (supplierId <= 0)
            return Result.Failure("GeÃƒÂ§erli bir tedarikÃƒÂ§i kimliÃ„Å¸i gereklidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var supplier = await ctx.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId && !s.IsDeleted, cancellationToken);
        if (supplier is null)
            return Result.Failure("TedarikÃƒÂ§i bulunamadÃ„Â±.");

        var normalizedLogoPath = string.IsNullOrWhiteSpace(logoPath) ? null : logoPath.Trim();
        supplier.LogoPath = normalizedLogoPath;
        if (normalizedLogoPath is null)
        {
            supplier.LogoSha256 = null;
        }
        else if (!string.IsNullOrWhiteSpace(logoSha256))
        {
            supplier.LogoSha256 = logoSha256.Trim();
        }

        if (categories is not null)
        {
            var cleaned = categories
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim())
                .Where(c => !c.Equals("Kategorisiz", StringComparison.OrdinalIgnoreCase))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(30)
                .ToArray();

            supplier.SpecialtyCategoriesJson = cleaned.Length > 0
                ? JsonSerializer.Serialize(cleaned)
                : null;
        }

        await ctx.SaveChangesAsync(cancellationToken);
        _workstationNotifier?.NotifyChanged("Supplier", supplierId);

        return Result.Success();
    }

    private static IReadOnlyList<string> ParseCategoriesJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return Array.Empty<string>();

        try
        {
            var parsed = JsonSerializer.Deserialize<string[]>(json);
            if (parsed is null || parsed.Length == 0)
                return Array.Empty<string>();

            return parsed
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
