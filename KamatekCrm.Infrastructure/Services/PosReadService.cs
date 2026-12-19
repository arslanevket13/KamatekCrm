using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Pos;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: pos-read-service-500k
public sealed class PosReadService : IPosReadService
{
    private const int QuickAccessLimit = 12;
    private const int MaxProductTake = 40;
    private const int MaxCustomerTake = 30;
    private const int FrequentSalesWindowDays = 90;

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _authorization;
    private readonly IPersonalDataProtectionService? _personalDataProtection;
    private readonly ICustomerLedgerService? _customerLedgerService;

    public PosReadService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? authorization = null,
        IPersonalDataProtectionService? personalDataProtection = null,
        ICustomerLedgerService? customerLedgerService = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _authorization = authorization;
        _personalDataProtection = personalDataProtection;
        _customerLedgerService = customerLedgerService;
    }

    public async Task<Result<PosWorkspaceDto>> GetPosWorkspaceAsync(
        bool canViewCost,
        CancellationToken ct = default)
    {
        try
        {
            var effectiveCanViewCost = ResolveCanViewCost(canViewCost);
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var warehouses = await context.Warehouses.AsNoTracking()
                .Where(w => w.IsActive && !w.IsQuarantine && !w.IsDeleted)
                .OrderBy(w => w.Id)
                .Select(w => new PosWarehouseDto(w.Id, w.Name, w.IsQuarantine))
                .ToListAsync(ct);

            var defaultWarehouseId = warehouses.Count > 0 ? warehouses[0].Id : (int?)null;
            IReadOnlyList<PosProductDto> quickAccess = Array.Empty<PosProductDto>();

            if (defaultWarehouseId.HasValue)
            {
                quickAccess = await LoadQuickAccessProductsAsync(
                    context,
                    defaultWarehouseId.Value,
                    effectiveCanViewCost,
                    ct);
            }

            return Result.Success(new PosWorkspaceDto(
                warehouses,
                defaultWarehouseId,
                quickAccess,
                effectiveCanViewCost));
        }
        catch (Exception ex)
        {
            return Result.Failure<PosWorkspaceDto>($"POS çalışma alanı yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<PosProductDto>>> SearchPosProductsAsync(
        int warehouseId,
        string? query,
        bool canViewCost,
        int take = MaxProductTake,
        CancellationToken ct = default)
    {
        try
        {
            var safeTake = Math.Clamp(take, 1, MaxProductTake);
            var term = query?.Trim() ?? string.Empty;
            var effectiveCanViewCost = ResolveCanViewCost(canViewCost);

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var baseQuery = context.Products.AsNoTracking()
                .Where(p => !p.IsDeleted);

            if (term.Length > 0)
            {
                if (isNpgsql)
                {
                    var pattern = $"%{term}%";
                    baseQuery = baseQuery.Where(p =>
                        p.Barcode == term ||
                        EF.Functions.ILike(p.Barcode, pattern) ||
                        EF.Functions.ILike(p.SKU, pattern) ||
                        EF.Functions.ILike(p.ProductName, pattern));
                }
                else
                {
                    var normalized = term.ToLower();
                    baseQuery = baseQuery.Where(p =>
                        p.Barcode == term ||
                        p.Barcode.ToLower().Contains(normalized) ||
                        p.SKU.ToLower().Contains(normalized) ||
                        p.ProductName.ToLower().Contains(normalized));
                }

                baseQuery = baseQuery
                    .OrderBy(p => p.Barcode == term ? 0 : (p.SKU == term ? 1 : 2))
                    .ThenBy(p => p.ProductName);
            }
            else
            {
                baseQuery = baseQuery.OrderBy(p => p.ProductName);
            }

            var rawProducts = await baseQuery
                .Take(safeTake)
                .Select(p => new RawPosProduct(
                    p.Id,
                    p.ProductName,
                    p.SKU,
                    p.Barcode,
                    p.Unit,
                    p.SalePrice,
                    p.PurchasePrice,
                    p.VatRate,
                    p.ImagePath,
                    p.TotalStockQuantity,
                    p.Category != null ? p.Category.Name : string.Empty))
                .ToListAsync(ct);

            var enriched = await EnrichProductsWithStockAsync(
                context,
                warehouseId,
                rawProducts,
                effectiveCanViewCost,
                ct);

            return Result.Success<IReadOnlyList<PosProductDto>>(enriched);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<PosProductDto>>($"POS ürün araması başarısız: {ex.Message}");
        }
    }

    public async Task<Result<PosProductDto?>> ResolveByBarcodeAsync(
        int warehouseId,
        string barcode,
        bool canViewCost,
        CancellationToken ct = default)
    {
        try
        {
            var term = barcode?.Trim() ?? string.Empty;
            if (term.Length == 0)
                return Result.Success<PosProductDto?>(null);

            var effectiveCanViewCost = ResolveCanViewCost(canViewCost);
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var rawProduct = await context.Products.AsNoTracking()
                .Where(p => !p.IsDeleted && (p.Barcode == term || p.SKU == term))
                .OrderBy(p => p.Barcode == term ? 0 : 1)
                .Select(p => new RawPosProduct(
                    p.Id,
                    p.ProductName,
                    p.SKU,
                    p.Barcode,
                    p.Unit,
                    p.SalePrice,
                    p.PurchasePrice,
                    p.VatRate,
                    p.ImagePath,
                    p.TotalStockQuantity,
                    p.Category != null ? p.Category.Name : string.Empty))
                .FirstOrDefaultAsync(ct);

            if (rawProduct is null)
                return Result.Success<PosProductDto?>(null);

            var enriched = await EnrichProductsWithStockAsync(
                context,
                warehouseId,
                new[] { rawProduct },
                effectiveCanViewCost,
                ct);

            return Result.Success<PosProductDto?>(enriched.Count > 0 ? enriched[0] : null);
        }
        catch (Exception ex)
        {
            return Result.Failure<PosProductDto?>($"Barkod çözümleme başarısız: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<PosCustomerDto>>> SearchPosCustomersAsync(
        string? query,
        int take = MaxCustomerTake,
        CancellationToken ct = default)
    {
        try
        {
            var safeTake = Math.Clamp(take, 1, MaxCustomerTake);
            var term = query?.Trim() ?? string.Empty;

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var baseQuery = context.Customers.AsNoTracking()
                .Where(c => !c.IsDeleted);

            if (term.Length > 0)
            {
                var folded = CustomerValidationHelper.FoldForSearch(term);
                var digits = CustomerValidationHelper.ExtractPhoneDigits(term);

                if (isNpgsql)
                {
                    var pattern = $"%{term}%";
                    var foldedPattern = $"%{folded}%";

                    if (!string.IsNullOrEmpty(folded) && digits.Length >= 3)
                    {
                        baseQuery = baseQuery.Where(c =>
                            EF.Functions.ILike(c.SearchText, foldedPattern) ||
                            EF.Functions.ILike(c.FullName, pattern) ||
                            EF.Functions.ILike(c.CustomerCode, pattern) ||
                            (c.CompanyName != null && EF.Functions.ILike(c.CompanyName, pattern)) ||
                            c.PhoneDigits.Contains(digits));
                    }
                    else if (!string.IsNullOrEmpty(folded))
                    {
                        baseQuery = baseQuery.Where(c =>
                            EF.Functions.ILike(c.SearchText, foldedPattern) ||
                            EF.Functions.ILike(c.FullName, pattern) ||
                            EF.Functions.ILike(c.CustomerCode, pattern) ||
                            (c.CompanyName != null && EF.Functions.ILike(c.CompanyName, pattern)));
                    }
                    else if (digits.Length >= 3)
                    {
                        baseQuery = baseQuery.Where(c => c.PhoneDigits.Contains(digits));
                    }
                }
                else
                {
                    var normalized = term.ToLower();
                    if (!string.IsNullOrEmpty(folded) && digits.Length >= 3)
                    {
                        baseQuery = baseQuery.Where(c =>
                            c.SearchText.ToLower().Contains(folded) ||
                            c.FullName.ToLower().Contains(normalized) ||
                            c.CustomerCode.ToLower().Contains(normalized) ||
                            (c.CompanyName != null && c.CompanyName.ToLower().Contains(normalized)) ||
                            c.PhoneDigits.Contains(digits));
                    }
                    else if (!string.IsNullOrEmpty(folded))
                    {
                        baseQuery = baseQuery.Where(c =>
                            c.SearchText.ToLower().Contains(folded) ||
                            c.FullName.ToLower().Contains(normalized) ||
                            c.CustomerCode.ToLower().Contains(normalized) ||
                            (c.CompanyName != null && c.CompanyName.ToLower().Contains(normalized)));
                    }
                    else if (digits.Length >= 3)
                    {
                        baseQuery = baseQuery.Where(c => c.PhoneDigits.Contains(digits));
                    }
                }

                baseQuery = baseQuery.OrderBy(c => c.FullName);
            }
            else
            {
                baseQuery = baseQuery.OrderByDescending(c => c.Id);
            }

            var rawCustomers = await baseQuery
                .Take(safeTake)
                .Select(c => new
                {
                    c.Id,
                    c.CustomerCode,
                    c.FullName,
                    CompanyName = c.CompanyName ?? string.Empty,
                    c.PhoneNumber,
                    c.City,
                    District = c.District ?? string.Empty
                })
                .ToListAsync(ct);

            var customers = rawCustomers
                .Select(c => new PosCustomerDto(
                    c.Id,
                    c.CustomerCode,
                    c.FullName,
                    c.CompanyName,
                    _personalDataProtection is not null
                        ? _personalDataProtection.Protect(c.PhoneNumber, PersonalDataKind.Phone)
                        : c.PhoneNumber,
                    c.City,
                    c.District))
                .ToList();

            return Result.Success<IReadOnlyList<PosCustomerDto>>(customers);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<PosCustomerDto>>($"POS müşteri araması başarısız: {ex.Message}");
        }
    }

    public async Task<Result<PosCustomerCreditRiskDto>> GetCustomerCreditRiskAsync(
        int customerId,
        CancellationToken ct = default)
    {
        if (customerId <= 0)
        {
            return Result.Success(new PosCustomerCreditRiskDto(
                customerId, 0m, 0m, 0m, 0m, 0, null));
        }

        try
        {
            if (_customerLedgerService is not null)
            {
                var summaryResult = await _customerLedgerService
                    .GetCustomerLedgerSummaryAsync(customerId, ct);

                if (summaryResult.IsFailure || summaryResult.Value is not { } s)
                    return Result.Failure<PosCustomerCreditRiskDto>(summaryResult.Error);

                var overdueTotal = FinancialCalculator.RoundMoney(
                    s.Overdue0To30Amount +
                    s.Overdue31To60Amount +
                    s.Overdue61To90Amount +
                    s.Overdue90PlusAmount);

                return Result.Success(new PosCustomerCreditRiskDto(
                    customerId,
                    FinancialCalculator.RoundMoney(s.OpenReceivableBalance),
                    overdueTotal,
                    FinancialCalculator.RoundMoney(s.TotalRiskExposure),
                    FinancialCalculator.RoundMoney(s.AdvanceCreditBalance),
                    s.OpenDebts.Count,
                    s.LastPaymentDateUtc));
            }

            return Result.Success(new PosCustomerCreditRiskDto(
                customerId, 0m, 0m, 0m, 0m, 0, null));
        }
        catch (Exception ex)
        {
            return Result.Failure<PosCustomerCreditRiskDto>($"Müşteri cari risk özeti alınamadı: {ex.Message}");
        }
    }

    // @anchor: pos-daily-cash-summary-sql
    public async Task<Result<PosDailyCashSummaryDto>> GetDailyCashSummaryAsync(
        DateTime? localDate = null,
        int? warehouseId = null,
        CancellationToken ct = default)
    {
        try
        {
            var targetLocalDate = (localDate ?? DateTime.UtcNow.ToLocalTime()).Date;
            var startUtc = DateTime.SpecifyKind(targetLocalDate, DateTimeKind.Local).ToUniversalTime();
            var endUtc = DateTime.SpecifyKind(targetLocalDate.AddDays(1), DateTimeKind.Local).ToUniversalTime();

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var isNpgsql = IsNpgsql(context);

            var salesQuery = context.SalesOrders.AsNoTracking()
                .Where(o => o.Date >= startUtc
                            && o.Date < endUtc
                            && o.Status != SalesOrderStatus.Cancelled
                            && o.Status != SalesOrderStatus.Draft);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                salesQuery = salesQuery.Where(o => o.WarehouseId == warehouseId.Value);

            var salesCount = await salesQuery.CountAsync(ct);
            decimal grossSalesTotal = salesCount == 0
                ? 0m
                : isNpgsql
                    ? await salesQuery.SumAsync(o => o.TotalAmount, ct)
                    : (decimal)await salesQuery.SumAsync(o => (double)o.TotalAmount, ct);

            var paymentsQuery = context.SalesOrderPayments.AsNoTracking()
                .Where(p => p.SalesOrder.Date >= startUtc
                            && p.SalesOrder.Date < endUtc
                            && p.SalesOrder.Status != SalesOrderStatus.Cancelled
                            && p.SalesOrder.Status != SalesOrderStatus.Draft);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                paymentsQuery = paymentsQuery.Where(p => p.SalesOrder.WarehouseId == warehouseId.Value);

            Dictionary<PaymentMethod, decimal> paymentTotals;
            if (isNpgsql)
            {
                paymentTotals = await paymentsQuery
                    .GroupBy(p => p.PaymentMethod)
                    .Select(g => new { Method = g.Key, Total = g.Sum(x => x.Amount) })
                    .ToDictionaryAsync(x => x.Method, x => x.Total, ct);
            }
            else
            {
                var rawPayments = await paymentsQuery
                    .GroupBy(p => p.PaymentMethod)
                    .Select(g => new { Method = g.Key, Total = g.Sum(x => (double)x.Amount) })
                    .ToListAsync(ct);
                paymentTotals = rawPayments.ToDictionary(x => x.Method, x => (decimal)x.Total);
            }

            var cashTotal = FinancialCalculator.RoundMoney(paymentTotals.GetValueOrDefault(PaymentMethod.Cash, 0m));
            var cardTotal = FinancialCalculator.RoundMoney(paymentTotals.GetValueOrDefault(PaymentMethod.CreditCard, 0m));
            var bankTransferTotal = FinancialCalculator.RoundMoney(
                paymentTotals.GetValueOrDefault(PaymentMethod.BankTransfer, 0m) +
                paymentTotals.GetValueOrDefault(PaymentMethod.MobilePayment, 0m));
            var onAccountTotal = FinancialCalculator.RoundMoney(paymentTotals.GetValueOrDefault(PaymentMethod.OnAccount, 0m));

            var returnsQuery = context.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= startUtc && r.Date < endUtc);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                returnsQuery = returnsQuery.Where(r => r.SalesOrder.WarehouseId == warehouseId.Value);

            var returnCount = await returnsQuery.CountAsync(ct);
            decimal returnsTotal = returnCount == 0
                ? 0m
                : isNpgsql
                    ? await returnsQuery.SumAsync(r => r.TotalAmount, ct)
                    : (decimal)await returnsQuery.SumAsync(r => (double)r.TotalAmount, ct);

            var cashReturnPaymentsQuery = context.SalesReturnPayments.AsNoTracking()
                .Where(p => p.PaymentMethod == PaymentMethod.Cash
                            && p.SalesReturn.Date >= startUtc
                            && p.SalesReturn.Date < endUtc);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                cashReturnPaymentsQuery = cashReturnPaymentsQuery.Where(p => p.SalesReturn.SalesOrder.WarehouseId == warehouseId.Value);

            decimal cashReturnsTotal = returnCount == 0
                ? 0m
                : isNpgsql
                    ? await cashReturnPaymentsQuery.SumAsync(p => p.Amount, ct)
                    : (decimal)await cashReturnPaymentsQuery.SumAsync(p => (double)p.Amount, ct);

            var custodyQuery = context.StockReservations.AsNoTracking()
                .Where(r => r.ReferenceType == "CustomerCustody"
                            && r.ReservedAt >= startUtc
                            && r.ReservedAt < endUtc);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                custodyQuery = custodyQuery.Where(r => r.WarehouseId == warehouseId.Value);

            var custodySalesCount = await custodyQuery
                .Select(r => r.ReferenceId)
                .Distinct()
                .CountAsync(ct);

            var roundedGross = FinancialCalculator.RoundMoney(grossSalesTotal);
            var roundedReturns = FinancialCalculator.RoundMoney(returnsTotal);
            var roundedCashReturns = FinancialCalculator.RoundMoney(cashReturnsTotal);

            return Result.Success(new PosDailyCashSummaryDto(
                targetLocalDate,
                salesCount,
                roundedGross,
                cashTotal,
                cardTotal,
                bankTransferTotal,
                onAccountTotal,
                returnCount,
                roundedReturns,
                roundedCashReturns,
                FinancialCalculator.RoundMoney(cashTotal - roundedCashReturns),
                FinancialCalculator.RoundMoney(roundedGross - roundedReturns),
                custodySalesCount));
        }
        catch (Exception ex)
        {
            return Result.Failure<PosDailyCashSummaryDto>($"Günlük kasa özeti alınamadı: {ex.Message}");
        }
    }

    private async Task<List<PosProductDto>> LoadQuickAccessProductsAsync(
        AppDbContext context,
        int warehouseId,
        bool effectiveCanViewCost,
        CancellationToken ct)
    {
        var cutoffUtc = DateTime.UtcNow.AddDays(-FrequentSalesWindowDays);

        var topSoldProductIds = await context.SalesOrderItems.AsNoTracking()
            .Where(i => i.SalesOrder.Date >= cutoffUtc
                        && i.SalesOrder.Status == SalesOrderStatus.Completed
                        && (!i.SalesOrder.WarehouseId.HasValue || i.SalesOrder.WarehouseId == warehouseId))
            .GroupBy(i => i.ProductId)
            .OrderByDescending(g => g.Sum(x => x.Quantity))
            .ThenBy(g => g.Key)
            .Select(g => g.Key)
            .Take(QuickAccessLimit)
            .ToListAsync(ct);

        var rawProducts = new List<RawPosProduct>(QuickAccessLimit);

        if (topSoldProductIds.Count > 0)
        {
            var soldMap = await context.Products.AsNoTracking()
                .Where(p => !p.IsDeleted && topSoldProductIds.Contains(p.Id))
                .Select(p => new RawPosProduct(
                    p.Id,
                    p.ProductName,
                    p.SKU,
                    p.Barcode,
                    p.Unit,
                    p.SalePrice,
                    p.PurchasePrice,
                    p.VatRate,
                    p.ImagePath,
                    p.TotalStockQuantity,
                    p.Category != null ? p.Category.Name : string.Empty))
                .ToDictionaryAsync(p => p.Id, ct);

            foreach (var id in topSoldProductIds)
            {
                if (soldMap.TryGetValue(id, out var found))
                    rawProducts.Add(found);
            }
        }

        var remaining = QuickAccessLimit - rawProducts.Count;
        if (remaining > 0)
        {
            var existingIds = rawProducts.Select(p => p.Id).ToList();
            var fallbackQuery = context.Products.AsNoTracking()
                .Where(p => !p.IsDeleted);

            if (existingIds.Count > 0)
                fallbackQuery = fallbackQuery.Where(p => !existingIds.Contains(p.Id));

            var fallbackProducts = await fallbackQuery
                .OrderBy(p => p.ProductName)
                .Take(remaining)
                .Select(p => new RawPosProduct(
                    p.Id,
                    p.ProductName,
                    p.SKU,
                    p.Barcode,
                    p.Unit,
                    p.SalePrice,
                    p.PurchasePrice,
                    p.VatRate,
                    p.ImagePath,
                    p.TotalStockQuantity,
                    p.Category != null ? p.Category.Name : string.Empty))
                .ToListAsync(ct);

            rawProducts.AddRange(fallbackProducts);
        }

        return await EnrichProductsWithStockAsync(
            context,
            warehouseId,
            rawProducts,
            effectiveCanViewCost,
            ct);
    }

    private static async Task<List<PosProductDto>> EnrichProductsWithStockAsync(
        AppDbContext context,
        int warehouseId,
        IReadOnlyList<RawPosProduct> rawProducts,
        bool effectiveCanViewCost,
        CancellationToken ct)
    {
        if (rawProducts.Count == 0)
            return new List<PosProductDto>();

        var productIds = rawProducts.Select(p => p.Id).Distinct().ToList();
        var utcNow = DateTime.UtcNow;

        var inventoryQuery = context.Inventories.AsNoTracking()
            .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value));

        if (warehouseId > 0)
            inventoryQuery = inventoryQuery.Where(i => i.WarehouseId == warehouseId);

        var physicalByProduct = await inventoryQuery
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, ct);

        var reservationQuery = context.StockReservations.AsNoTracking()
            .Where(r => productIds.Contains(r.ProductId)
                        && r.IsActive
                        && (r.ExpiresAt == null || r.ExpiresAt > utcNow));

        if (warehouseId > 0)
            reservationQuery = reservationQuery.Where(r => r.WarehouseId == warehouseId);

        var reservedByProduct = await reservationQuery
            .GroupBy(r => r.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(r => r.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, ct);

        var result = new List<PosProductDto>(rawProducts.Count);
        foreach (var p in rawProducts)
        {
            var physical = physicalByProduct.TryGetValue(p.Id, out var qty)
                ? qty
                : (warehouseId > 0 ? 0 : p.TotalStockQuantity);
            var reserved = reservedByProduct.GetValueOrDefault(p.Id, 0);
            var available = Math.Max(0, physical - reserved);

            result.Add(new PosProductDto(
                p.Id,
                p.ProductName,
                p.Sku,
                p.Barcode,
                p.Unit,
                FinancialCalculator.RoundMoney(p.SalePrice),
                effectiveCanViewCost ? FinancialCalculator.RoundMoney(p.PurchasePrice) : 0m,
                p.VatRate,
                p.ImagePath,
                physical,
                reserved,
                available,
                p.CategoryName));
        }

        return result;
    }

    private bool ResolveCanViewCost(bool callerCanViewCost)
    {
        if (!callerCanViewCost)
            return false;

        return _authorization is null || _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
    }

    private static bool IsNpgsql(AppDbContext context)
        => context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    private sealed record RawPosProduct(
        int Id,
        string ProductName,
        string Sku,
        string Barcode,
        string Unit,
        decimal SalePrice,
        decimal PurchasePrice,
        int VatRate,
        string? ImagePath,
        int TotalStockQuantity,
        string CategoryName);
}
