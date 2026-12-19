using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Pos;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: pos-cart-park-service-persistent
public sealed class PosCartParkService : IPosCartParkService
{
    private const int MaxParkedListCount = 50;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService? _authorization;
    private readonly IPersonalDataProtectionService? _personalDataProtection;
    private readonly IWorkstationDataChangeNotifier? _changeNotifier;

    public PosCartParkService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService? authorization = null,
        IPersonalDataProtectionService? personalDataProtection = null,
        IWorkstationDataChangeNotifier? changeNotifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _authorization = authorization;
        _personalDataProtection = personalDataProtection;
        _changeNotifier = changeNotifier;
    }

    public async Task<Result<IReadOnlyList<ParkedPosCartSummaryDto>>> GetParkedCartsAsync(
        int? warehouseId = null,
        CancellationToken ct = default)
    {
        try
        {
            var utcNow = DateTime.UtcNow;
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);

            var query = context.ParkedPosCarts.AsNoTracking()
                .Where(p => p.ExpiresAtUtc == null || p.ExpiresAtUtc > utcNow);

            if (warehouseId.HasValue && warehouseId.Value > 0)
                query = query.Where(p => p.WarehouseId == warehouseId.Value);

            var rows = await query
                .OrderByDescending(p => p.ParkedAtUtc)
                .Take(MaxParkedListCount)
                .Select(p => new
                {
                    p.Id,
                    p.WarehouseId,
                    WarehouseName = p.Warehouse != null ? p.Warehouse.Name : "-",
                    p.CustomerId,
                    CustomerName = p.Customer != null ? p.Customer.FullName : "Perakende Müşteri",
                    p.Label,
                    p.CashierName,
                    p.GlobalDiscountPercent,
                    p.ItemsJson,
                    p.ParkedAtUtc,
                    p.ExpiresAtUtc
                })
                .ToListAsync(ct);

            var summaries = new List<ParkedPosCartSummaryDto>(rows.Count);
            foreach (var row in rows)
            {
                var items = DeserializeItems(row.ItemsJson);
                var itemCount = items.Sum(i => Math.Max(0, i.Quantity));
                var estimatedTotal = ComputeEstimatedTotal(items);

                summaries.Add(new ParkedPosCartSummaryDto(
                    row.Id,
                    row.WarehouseId,
                    row.WarehouseName,
                    row.CustomerId,
                    row.CustomerName,
                    row.Label,
                    row.CashierName,
                    row.GlobalDiscountPercent,
                    itemCount,
                    estimatedTotal,
                    row.ParkedAtUtc,
                    row.ExpiresAtUtc));
            }

            return Result.Success<IReadOnlyList<ParkedPosCartSummaryDto>>(summaries);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<ParkedPosCartSummaryDto>>($"Askıdaki sepetler yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<ParkedPosCartSummaryDto>> ParkCartAsync(
        ParkPosCartRequest request,
        CancellationToken ct = default)
    {
        if (request is null)
            return Result.Failure<ParkedPosCartSummaryDto>("Park isteği boş olamaz.");
        if (request.WarehouseId <= 0)
            return Result.Failure<ParkedPosCartSummaryDto>("Geçerli bir satış deposu seçilmelidir.");
        if (request.Items is null || request.Items.Count == 0)
            return Result.Failure<ParkedPosCartSummaryDto>("Park edilecek en az bir sepet kalemi gereklidir.");

        try
        {
            var parkedAtUtc = DateTime.UtcNow;
            var expiresInHours = Math.Clamp(request.ExpiresInHours, 1, 720);
            var expiresAtUtc = parkedAtUtc.AddHours(expiresInHours);

            var normalizedItems = request.Items
                .Where(i => i.ProductId > 0 && i.Quantity > 0)
                .Select(i => new StoredParkedItem(
                    i.ProductId,
                    i.Quantity,
                    FinancialCalculator.RoundMoney(Math.Max(0m, i.UnitPrice)),
                    Math.Clamp(i.DiscountPercent, 0m, 100m),
                    Math.Clamp(i.TaxRate, 0, 100),
                    i.ProductName ?? string.Empty))
                .ToList();

            if (normalizedItems.Count == 0)
                return Result.Failure<ParkedPosCartSummaryDto>("Geçerli sepet kalemi bulunamadı.");

            var label = string.IsNullOrWhiteSpace(request.Label)
                ? $"Askı Sepet ({parkedAtUtc.ToLocalTime():HH:mm})"
                : request.Label.Trim();
            if (label.Length > 160) label = label[..160];

            var cashier = string.IsNullOrWhiteSpace(request.CashierName)
                ? "Kasiyer"
                : request.CashierName.Trim();
            if (cashier.Length > 128) cashier = cashier[..128];

            var entity = new ParkedPosCart
            {
                WarehouseId = request.WarehouseId,
                CustomerId = request.CustomerId is > 0 ? request.CustomerId : null,
                Label = label,
                CashierName = cashier,
                GlobalDiscountPercent = Math.Clamp(request.GlobalDiscountPercent, 0m, 100m),
                ItemsJson = JsonSerializer.Serialize(normalizedItems, JsonOptions),
                ParkedAtUtc = parkedAtUtc,
                ExpiresAtUtc = expiresAtUtc
            };

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            context.ParkedPosCarts.Add(entity);
            await context.SaveChangesAsync(ct);

            var warehouseName = await context.Warehouses.AsNoTracking()
                .Where(w => w.Id == entity.WarehouseId)
                .Select(w => w.Name)
                .FirstOrDefaultAsync(ct) ?? "-";

            var customerName = entity.CustomerId.HasValue
                ? await context.Customers.AsNoTracking()
                    .Where(c => c.Id == entity.CustomerId.Value)
                    .Select(c => c.FullName)
                    .FirstOrDefaultAsync(ct) ?? "Perakende Müşteri"
                : "Perakende Müşteri";

            _changeNotifier?.NotifyChanged("ParkedPosCart", entity.Id);

            return Result.Success(new ParkedPosCartSummaryDto(
                entity.Id,
                entity.WarehouseId,
                warehouseName,
                entity.CustomerId,
                customerName,
                entity.Label,
                entity.CashierName,
                entity.GlobalDiscountPercent,
                normalizedItems.Sum(i => i.Quantity),
                ComputeEstimatedTotal(normalizedItems),
                entity.ParkedAtUtc,
                entity.ExpiresAtUtc));
        }
        catch (Exception ex)
        {
            return Result.Failure<ParkedPosCartSummaryDto>($"Sepet park edilemedi: {ex.Message}");
        }
    }

    public async Task<Result<RestoredPosCartDto>> RestoreAndRemoveParkedCartAsync(
        int parkedCartId,
        bool canViewCost,
        CancellationToken ct = default)
    {
        if (parkedCartId <= 0)
            return Result.Failure<RestoredPosCartDto>("Geçersiz askı sepet numarası.");

        try
        {
            var effectiveCanViewCost = ResolveCanViewCost(canViewCost);
            var utcNow = DateTime.UtcNow;

            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var parked = await context.ParkedPosCarts
                .Include(p => p.Customer)
                .SingleOrDefaultAsync(p => p.Id == parkedCartId, ct);

            if (parked is null)
            {
                return Result.Failure<RestoredPosCartDto>(
                    "Askıdaki sepet başka bir terminalde geri çağrılmış veya silinmiş.");
            }

            var storedItems = DeserializeItems(parked.ItemsJson);
            var productIds = storedItems.Select(i => i.ProductId).Distinct().ToList();
            var warnings = new List<string>();
            var restoredItems = new List<RestoredPosCartItemDto>(storedItems.Count);

            if (productIds.Count > 0)
            {
                var productsById = await context.Products.AsNoTracking()
                    .Where(p => !p.IsDeleted && productIds.Contains(p.Id))
                    .Select(p => new
                    {
                        p.Id,
                        p.ProductName,
                        p.SKU,
                        p.Barcode,
                        p.Unit,
                        p.SalePrice,
                        p.PurchasePrice,
                        p.VatRate
                    })
                    .ToDictionaryAsync(p => p.Id, ct);

                var physicalByProduct = await context.Inventories.AsNoTracking()
                    .Where(i => i.WarehouseId == parked.WarehouseId && i.ProductId.HasValue && productIds.Contains(i.ProductId.Value))
                    .GroupBy(i => i.ProductId!.Value)
                    .Select(g => new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, ct);

                var reservedByProduct = await context.StockReservations.AsNoTracking()
                    .Where(r => r.WarehouseId == parked.WarehouseId
                                && productIds.Contains(r.ProductId)
                                && r.IsActive
                                && (r.ExpiresAt == null || r.ExpiresAt > utcNow))
                    .GroupBy(r => r.ProductId)
                    .Select(g => new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, ct);

                foreach (var stored in storedItems)
                {
                    if (!productsById.TryGetValue(stored.ProductId, out var product))
                    {
                        var missingName = string.IsNullOrWhiteSpace(stored.ProductName)
                            ? $"Ürün #{stored.ProductId}"
                            : stored.ProductName;
                        warnings.Add($"'{missingName}' katalogdan kaldırıldığı veya pasif olduğu için sepete eklenmedi.");
                        continue;
                    }

                    var physical = physicalByProduct.GetValueOrDefault(product.Id, 0);
                    var reserved = reservedByProduct.GetValueOrDefault(product.Id, 0);
                    var available = Math.Max(0, physical - reserved);

                    if (available <= 0)
                    {
                        warnings.Add($"'{product.ProductName}' için satılabilir stok tükendi (Rafta: {physical}, Ayrılan: {reserved}); sepete eklenmedi.");
                        continue;
                    }

                    var adjustedQty = stored.Quantity;
                    if (adjustedQty > available)
                    {
                        warnings.Add($"'{product.ProductName}' satılabilir stoğu {stored.Quantity} adetten {available} adede düştüğü için miktar güncellendi.");
                        adjustedQty = available;
                    }

                    var unitPrice = stored.UnitPrice > 0m
                        ? FinancialCalculator.RoundMoney(stored.UnitPrice)
                        : FinancialCalculator.RoundMoney(product.SalePrice);

                    restoredItems.Add(new RestoredPosCartItemDto(
                        product.Id,
                        product.ProductName,
                        product.SKU,
                        product.Barcode,
                        string.IsNullOrWhiteSpace(product.Unit) ? "Adet" : product.Unit,
                        stored.Quantity,
                        adjustedQty,
                        unitPrice,
                        FinancialCalculator.RoundMoney(product.SalePrice),
                        effectiveCanViewCost ? FinancialCalculator.RoundMoney(product.PurchasePrice) : 0m,
                        stored.DiscountPercent,
                        product.VatRate,
                        physical,
                        reserved,
                        available));
                }
            }

            PosCustomerDto? customerDto = null;
            if (parked.Customer is { IsDeleted: false } c)
            {
                customerDto = new PosCustomerDto(
                    c.Id,
                    c.CustomerCode,
                    c.FullName,
                    c.CompanyName ?? string.Empty,
                    _personalDataProtection is not null
                        ? _personalDataProtection.Protect(c.PhoneNumber, PersonalDataKind.Phone)
                        : c.PhoneNumber,
                    c.City,
                    c.District ?? string.Empty);
            }

            var dto = new RestoredPosCartDto(
                parked.Id,
                parked.WarehouseId,
                customerDto,
                parked.Label,
                parked.CashierName,
                parked.GlobalDiscountPercent,
                parked.ParkedAtUtc,
                restoredItems,
                warnings);

            context.ParkedPosCarts.Remove(parked);
            await context.SaveChangesAsync(ct);

            _changeNotifier?.NotifyChanged("ParkedPosCart", parkedCartId);
            return Result.Success(dto);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure<RestoredPosCartDto>(
                "Askıdaki sepet başka bir terminalde eşzamanlı olarak geri çağrıldı veya silindi.");
        }
        catch (Exception ex)
        {
            return Result.Failure<RestoredPosCartDto>($"Askıdaki sepet geri yüklenemedi: {ex.Message}");
        }
    }

    public async Task<Result<bool>> DeleteParkedCartAsync(
        int parkedCartId,
        CancellationToken ct = default)
    {
        if (parkedCartId <= 0)
            return Result.Success(false);

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(ct);
            var parked = await context.ParkedPosCarts
                .SingleOrDefaultAsync(p => p.Id == parkedCartId, ct);

            if (parked is null)
                return Result.Success(false);

            context.ParkedPosCarts.Remove(parked);
            await context.SaveChangesAsync(ct);

            _changeNotifier?.NotifyChanged("ParkedPosCart", parkedCartId);
            return Result.Success(true);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Success(false);
        }
        catch (Exception ex)
        {
            return Result.Failure<bool>($"Askıdaki sepet silinemedi: {ex.Message}");
        }
    }

    private bool ResolveCanViewCost(bool callerCanViewCost)
    {
        if (!callerCanViewCost)
            return false;

        return _authorization is null || _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
    }

    private static List<StoredParkedItem> DeserializeItems(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return new List<StoredParkedItem>();

        try
        {
            return JsonSerializer.Deserialize<List<StoredParkedItem>>(json, JsonOptions)
                   ?? new List<StoredParkedItem>();
        }
        catch (JsonException)
        {
            return new List<StoredParkedItem>();
        }
    }

    private static decimal ComputeEstimatedTotal(IEnumerable<StoredParkedItem> items)
    {
        decimal total = 0m;
        foreach (var item in items)
        {
            var sub = FinancialCalculator.RoundMoney(item.Quantity * item.UnitPrice);
            var disc = FinancialCalculator.RoundMoney(sub * item.DiscountPercent / 100m);
            var net = FinancialCalculator.RoundMoney(Math.Max(0m, sub - disc));
            var tax = FinancialCalculator.RoundMoney(net * item.TaxRate / 100m);
            total = FinancialCalculator.RoundMoney(total + net + tax);
        }
        return total;
    }

    private sealed record StoredParkedItem(
        int ProductId,
        int Quantity,
        decimal UnitPrice,
        decimal DiscountPercent,
        int TaxRate,
        string ProductName);
}
