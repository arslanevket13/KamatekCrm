using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Quotes;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

public sealed class StandardQuoteReadService : IStandardQuoteReadService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly ICustomerLedgerService? _customerLedgerService;

    public StandardQuoteReadService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization,
        ICustomerLedgerService? customerLedgerService = null)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
        _customerLedgerService = customerLedgerService;
    }

    public async Task<Result<StandardQuoteWorkspaceDto>> GetWorkspaceAsync(
        int? selectedCustomerId = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteWorkspaceDto>(authorization.Error);

        var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var warehouses = await context.Warehouses.AsNoTracking()
            .Where(w => w.IsActive && !w.IsQuarantine)
            .OrderBy(w => w.Name)
            .Select(w => new StandardQuoteWarehouseDto(w.Id, w.Name, w.IsQuarantine))
            .ToListAsync(cancellationToken);

        List<StandardQuoteCustomerDto> pinnedCustomers;
        if (selectedCustomerId.HasValue && selectedCustomerId.Value > 0)
        {
            pinnedCustomers = await context.Customers.AsNoTracking()
                .Where(customer => customer.Id == selectedCustomerId.Value)
                .Select(customer => new StandardQuoteCustomerDto(
                    customer.Id, customer.CustomerCode, customer.FullName, customer.PhoneNumber,
                    customer.Email, customer.City, customer.District, customer.Neighborhood,
                    customer.Street, customer.BuildingNo, customer.ApartmentNo))
                .ToListAsync(cancellationToken);
        }
        else
        {
            pinnedCustomers = [];
        }

        return Result.Success(new StandardQuoteWorkspaceDto(pinnedCustomers, warehouses, canViewCost));
    }

    public async Task<Result<IReadOnlyList<StandardQuoteCustomerDto>>> SearchCustomersAsync(
        string? searchText,
        int take = 30,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<StandardQuoteCustomerDto>>(authorization.Error);

        take = Math.Clamp(take, 1, 30);
        var term = searchText?.Trim() ?? string.Empty;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isNpgsql = context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        var query = context.Customers.AsNoTracking();

        if (term.Length > 0)
        {
            if (isNpgsql)
            {
                var pattern = $"%{term}%";
                query = query.Where(c =>
                    EF.Functions.ILike(c.FullName, pattern) ||
                    EF.Functions.ILike(c.PhoneNumber, pattern) ||
                    EF.Functions.ILike(c.CustomerCode, pattern) ||
                    (c.CompanyName != null && EF.Functions.ILike(c.CompanyName, pattern)));
            }
            else
            {
                var normalized = term.ToLower();
                query = query.Where(c =>
                    c.FullName.ToLower().Contains(normalized) ||
                    c.PhoneNumber.ToLower().Contains(normalized) ||
                    c.CustomerCode.ToLower().Contains(normalized) ||
                    (c.CompanyName != null && c.CompanyName.ToLower().Contains(normalized)));
            }

            query = query.OrderBy(c => c.FullName);
        }
        else
        {
            query = query.OrderByDescending(c => c.Id);
        }

        var customers = await query
            .Take(take)
            .Select(customer => new StandardQuoteCustomerDto(
                customer.Id, customer.CustomerCode, customer.FullName, customer.PhoneNumber,
                customer.Email, customer.City, customer.District, customer.Neighborhood,
                customer.Street, customer.BuildingNo, customer.ApartmentNo))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<StandardQuoteCustomerDto>>(customers);
    }

    public async Task<Result<IReadOnlyList<StandardQuoteProductDto>>> SearchProductsAsync(
        string searchText,
        int take = 20,
        int? warehouseId = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<StandardQuoteProductDto>>(authorization.Error);

        var term = searchText?.Trim() ?? string.Empty;
        if (term.Length < 2)
            return Result.Success<IReadOnlyList<StandardQuoteProductDto>>([]);

        take = Math.Clamp(take, 1, 50);
        var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isNpgsql = context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        var baseQuery = context.Products.AsNoTracking();

        if (isNpgsql)
        {
            var pattern = $"%{term}%";
            baseQuery = baseQuery.Where(product =>
                (product.Barcode != null && product.Barcode == term) ||
                (product.Barcode != null && EF.Functions.ILike(product.Barcode, pattern)) ||
                EF.Functions.ILike(product.SKU, pattern) ||
                EF.Functions.ILike(product.ProductName, pattern));
        }
        else
        {
            var normalized = term.ToLower();
            baseQuery = baseQuery.Where(product =>
                (product.Barcode != null && product.Barcode == term) ||
                (product.Barcode != null && product.Barcode.ToLower().Contains(normalized)) ||
                product.SKU.ToLower().Contains(normalized) ||
                product.ProductName.ToLower().Contains(normalized));
        }

        var rawProducts = await baseQuery
            .OrderBy(product => product.Barcode == term ? 0 : 1)
            .ThenBy(product => product.ProductName)
            .Take(take)
            .Select(product => new
            {
                product.Id,
                product.ProductName,
                product.SKU,
                product.Barcode,
                product.Unit,
                product.SalePrice,
                product.PurchasePrice,
                product.VatRate,
                product.TotalStockQuantity,
                product.ImagePath
            })
            .ToListAsync(cancellationToken);

        if (rawProducts.Count == 0)
            return Result.Success<IReadOnlyList<StandardQuoteProductDto>>([]);

        var productIds = rawProducts.Select(p => p.Id).ToList();

        var inventoryQuery = context.Inventories.AsNoTracking()
            .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value));

        if (warehouseId.HasValue && warehouseId.Value > 0)
        {
            inventoryQuery = inventoryQuery.Where(i => i.WarehouseId == warehouseId.Value);
        }
        else
        {
            inventoryQuery = inventoryQuery.Where(i => i.Warehouse.IsActive && !i.Warehouse.IsQuarantine);
        }

        var physicalByProduct = await inventoryQuery
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

        var reservationQuery = context.StockReservations.AsNoTracking()
            .Where(r => productIds.Contains(r.ProductId)
                        && r.IsActive
                        && (r.ExpiresAt == null || r.ExpiresAt > nowUtc));

        if (warehouseId.HasValue && warehouseId.Value > 0)
        {
            reservationQuery = reservationQuery.Where(r => r.WarehouseId == warehouseId.Value);
        }

        var reservedByProduct = await reservationQuery
            .GroupBy(r => r.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(r => r.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

        var products = rawProducts.Select(product =>
        {
            var physical = physicalByProduct.TryGetValue(product.Id, out var qty)
                ? qty
                : (warehouseId.HasValue && warehouseId.Value > 0 ? 0 : product.TotalStockQuantity);
            var reserved = reservedByProduct.GetValueOrDefault(product.Id, 0);
            var available = Math.Max(0, physical - reserved);
            return new StandardQuoteProductDto(
                product.Id,
                product.ProductName,
                product.SKU,
                product.Unit,
                product.SalePrice,
                canViewCost ? product.PurchasePrice : 0m,
                product.VatRate,
                available,
                product.ImagePath,
                product.Barcode,
                physical,
                reserved,
                available);
        }).ToList();

        return Result.Success<IReadOnlyList<StandardQuoteProductDto>>(products);
    }

    public async Task<Result<StandardQuotePagedResultDto>> GetPagedQuotesAsync(
        string? searchText = null,
        QuoteStatus? statusFilter = null,
        QuoteFulfillmentStatus? fulfillmentFilter = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<StandardQuotePagedResultDto>(authorization.Error);

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isNpgsql = context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        var activeQuotes = context.Quotes.AsNoTracking().Where(q => !q.IsDeleted);

        var activeReservationCount = await activeQuotes.CountAsync(
            q => q.FulfillmentStatus == QuoteFulfillmentStatus.Reserved, cancellationToken);
        var custodyPendingCount = await activeQuotes.CountAsync(
            q => q.FulfillmentStatus == QuoteFulfillmentStatus.SoldPendingPickup
                 || q.FulfillmentStatus == QuoteFulfillmentStatus.PartiallyDelivered,
            cancellationToken);

        var query = activeQuotes;
        if (statusFilter.HasValue)
            query = query.Where(q => q.Status == statusFilter.Value);
        if (fulfillmentFilter.HasValue)
            query = query.Where(q => q.FulfillmentStatus == fulfillmentFilter.Value);

        var term = searchText?.Trim() ?? string.Empty;
        if (term.Length > 0)
        {
            if (isNpgsql)
            {
                var pattern = $"%{term}%";
                query = query.Where(q =>
                    EF.Functions.ILike(q.QuoteNumber, pattern) ||
                    EF.Functions.ILike(q.QuoteTitle, pattern) ||
                    (q.Customer != null && EF.Functions.ILike(q.Customer.FullName, pattern)) ||
                    (q.Customer != null && EF.Functions.ILike(q.Customer.PhoneNumber, pattern)));
            }
            else
            {
                var normalized = term.ToLower();
                query = query.Where(q =>
                    q.QuoteNumber.ToLower().Contains(normalized) ||
                    q.QuoteTitle.ToLower().Contains(normalized) ||
                    (q.Customer != null && q.Customer.FullName.ToLower().Contains(normalized)) ||
                    (q.Customer != null && q.Customer.PhoneNumber.ToLower().Contains(normalized)));
            }
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderByDescending(q => q.Date)
            .ThenByDescending(q => q.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(q => new
            {
                q.Id,
                q.QuoteNumber,
                q.CustomerId,
                CustomerName = q.Customer != null ? q.Customer.FullName : "Müşteri Yok",
                CustomerPhone = q.Customer != null ? q.Customer.PhoneNumber : string.Empty,
                q.Date,
                q.ValidUntil,
                q.Status,
                q.FulfillmentStatus,
                q.ReservationExpiresAtUtc,
                q.WarehouseId,
                WarehouseName = q.Warehouse != null ? q.Warehouse.Name : null,
                q.Currency,
                q.GrandTotal,
                TotalCost = q.Lines.Sum(l => l.Quantity * l.PurchasePrice),
                LineCount = q.Lines.Count,
                q.RevisionNumber,
                q.ParentQuoteId,
                q.ConvertedSalesOrderId
            })
            .ToListAsync(cancellationToken);

        var items = rows.Select(row =>
        {
            var cost = canViewCost ? row.TotalCost : 0m;
            var profit = canViewCost ? row.GrandTotal - row.TotalCost : 0m;
            var isExpired = row.FulfillmentStatus == QuoteFulfillmentStatus.Reserved
                            && row.ReservationExpiresAtUtc.HasValue
                            && row.ReservationExpiresAtUtc.Value <= nowUtc;
            return new StandardQuoteListItemDto(
                row.Id,
                row.QuoteNumber,
                row.CustomerId,
                row.CustomerName,
                row.CustomerPhone,
                row.Date,
                row.ValidUntil,
                row.Status,
                row.FulfillmentStatus,
                row.ReservationExpiresAtUtc,
                isExpired,
                row.WarehouseId,
                row.WarehouseName,
                row.Currency,
                row.GrandTotal,
                cost,
                profit,
                row.LineCount,
                row.RevisionNumber,
                row.ParentQuoteId,
                row.ConvertedSalesOrderId);
        }).ToList();

        return Result.Success(new StandardQuotePagedResultDto(
            items, totalCount, page, pageSize, activeReservationCount, custodyPendingCount, canViewCost));
    }

    public async Task<Result<StandardQuoteDocumentDto>> GetDocumentAsync(
        int quoteId,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure) return Result.Failure<StandardQuoteDocumentDto>(authorization.Error);

        var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var quote = await context.Quotes.AsNoTracking()
            .Include(item => item.Customer)
            .Include(item => item.Warehouse)
            .Include(item => item.Lines)
            .SingleOrDefaultAsync(item => item.Id == quoteId && !item.IsDeleted, cancellationToken);
        if (quote is null)
            return Result.Failure<StandardQuoteDocumentDto>("Standart teklif bulunamadı.");

        var lines = quote.Lines.ToList();
        if (!canViewCost)
        {
            foreach (var line in lines)
                line.PurchasePrice = 0m;
        }

        return Result.Success(new StandardQuoteDocumentDto(quote, lines));
    }

    public async Task<Result<IReadOnlyList<CustomerLastProductPriceDto>>> GetLastCustomerProductPricesAsync(
        int customerId,
        IReadOnlyCollection<int> productIds,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<CustomerLastProductPriceDto>>(authorization.Error);

        var ids = productIds.Where(id => id > 0).Distinct().Take(200).ToList();
        if (customerId <= 0 || ids.Count == 0)
            return Result.Success<IReadOnlyList<CustomerLastProductPriceDto>>([]);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var saleRows = await context.SalesOrderItems.AsNoTracking()
            .Where(item => item.SalesOrder != null
                           && item.SalesOrder.CustomerId == customerId
                           && item.SalesOrder.Status == SalesOrderStatus.Completed
                           && ids.Contains(item.ProductId))
            .Select(item => new
            {
                item.ProductId,
                item.UnitPrice,
                SaleDate = item.SalesOrder!.Date,
                OrderNumber = item.SalesOrder.OrderNumber
            })
            .OrderByDescending(x => x.SaleDate)
            .ToListAsync(cancellationToken);

        var map = new Dictionary<int, CustomerLastProductPriceDto>();
        foreach (var row in saleRows)
        {
            if (!map.ContainsKey(row.ProductId))
            {
                map[row.ProductId] = new CustomerLastProductPriceDto(
                    row.ProductId,
                    row.UnitPrice,
                    row.SaleDate,
                    $"Satış {row.OrderNumber}");
            }
        }

        var missingIds = ids.Where(id => !map.ContainsKey(id)).ToList();
        if (missingIds.Count > 0)
        {
            var quoteRows = await context.QuoteLines.AsNoTracking()
                .Where(line => line.Quote != null
                               && !line.Quote.IsDeleted
                               && line.Quote.CustomerId == customerId
                               && line.Quote.Status == QuoteStatus.Approved
                               && missingIds.Contains(line.ProductId))
                .Select(line => new
                {
                    line.ProductId,
                    line.UnitPrice,
                    QuoteDate = line.Quote!.Date,
                    QuoteNumber = line.Quote.QuoteNumber
                })
                .OrderByDescending(x => x.QuoteDate)
                .ToListAsync(cancellationToken);

            foreach (var row in quoteRows)
            {
                if (!map.ContainsKey(row.ProductId))
                {
                    map[row.ProductId] = new CustomerLastProductPriceDto(
                        row.ProductId,
                        row.UnitPrice,
                        row.QuoteDate,
                        $"Teklif {row.QuoteNumber}");
                }
            }
        }

        return Result.Success<IReadOnlyList<CustomerLastProductPriceDto>>(map.Values.ToList());
    }

    public async Task<Result<CustomerCreditRiskSummaryDto>> GetCustomerCreditRiskSummaryAsync(
        int customerId,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<CustomerCreditRiskSummaryDto>(authorization.Error);
        if (customerId <= 0)
            return Result.Failure<CustomerCreditRiskSummaryDto>("Geçerli müşteri seçilmelidir.");

        if (_customerLedgerService is not null)
        {
            var summaryRes = await _customerLedgerService.GetCustomerLedgerSummaryAsync(customerId, cancellationToken);
            if (summaryRes.IsSuccess && summaryRes.Value is not null)
            {
                var ledger = summaryRes.Value;
                var overdue = ledger.Overdue0To30Amount
                              + ledger.Overdue31To60Amount
                              + ledger.Overdue61To90Amount
                              + ledger.Overdue90PlusAmount;
                var overdueCount = ledger.OpenDebts.Count(d => d.OverdueDays > 0);
                var hasWarning = overdue > 0m || ledger.OpenReceivableBalance > 0m;
                var text = overdue > 0m
                    ? $"Gecikmiş Borç: ₺{overdue:N2} ({overdueCount} kayıt) | Toplam Açık Bakiye: ₺{ledger.OpenReceivableBalance:N2}"
                    : ledger.OpenReceivableBalance > 0m
                        ? $"Açık Cari Bakiye: ₺{ledger.OpenReceivableBalance:N2} (Gecikmiş borç yok)"
                        : "Müşterinin açık cari borcu bulunmuyor.";

                return Result.Success(new CustomerCreditRiskSummaryDto(
                    customerId,
                    ledger.OpenReceivableBalance,
                    overdue,
                    ledger.PortfolioInstrumentTotal,
                    ledger.TotalRiskExposure,
                    overdueCount,
                    ledger.LastPaymentDateUtc,
                    hasWarning,
                    text));
            }
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var nowUtc = DateTime.UtcNow;
        var openDebts = await context.Transactions.AsNoTracking()
            .Where(t => t.CustomerId == customerId && t.Type == TransactionType.Debt && t.RemainingAmount > 0)
            .Select(t => new { t.RemainingAmount, t.DueDateUtc })
            .ToListAsync(cancellationToken);

        var openBalance = openDebts.Sum(d => d.RemainingAmount);
        var overdueDebts = openDebts.Where(d => d.DueDateUtc.HasValue && d.DueDateUtc.Value < nowUtc).ToList();
        var overdueAmount = overdueDebts.Sum(d => d.RemainingAmount);
        var lastPayment = await context.Transactions.AsNoTracking()
            .Where(t => t.CustomerId == customerId && t.Type == TransactionType.Payment)
            .OrderByDescending(t => t.Date)
            .Select(t => (DateTime?)t.Date)
            .FirstOrDefaultAsync(cancellationToken);

        var warning = overdueAmount > 0m || openBalance > 0m;
        var summaryText = overdueAmount > 0m
            ? $"Gecikmiş Borç: ₺{overdueAmount:N2} ({overdueDebts.Count} kayıt) | Toplam Açık Bakiye: ₺{openBalance:N2}"
            : openBalance > 0m
                ? $"Açık Cari Bakiye: ₺{openBalance:N2} (Gecikmiş borç yok)"
                : "Müşterinin açık cari borcu bulunmuyor.";

        return Result.Success(new CustomerCreditRiskSummaryDto(
            customerId,
            openBalance,
            overdueAmount,
            0m,
            openBalance,
            overdueDebts.Count,
            lastPayment,
            warning,
            summaryText));
    }

    public async Task<Result<CustodyQueuePagedResultDto>> GetCustodyQueueAsync(
        string? searchText = null,
        int page = 1,
        int pageSize = 25,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<CustodyQueuePagedResultDto>(authorization.Error);

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var isNpgsql = context.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

        var query = context.Quotes.AsNoTracking()
            .Where(q => !q.IsDeleted
                        && (q.FulfillmentStatus == QuoteFulfillmentStatus.SoldPendingPickup
                            || q.FulfillmentStatus == QuoteFulfillmentStatus.PartiallyDelivered));

        var term = searchText?.Trim() ?? string.Empty;
        if (term.Length > 0)
        {
            if (isNpgsql)
            {
                var pattern = $"%{term}%";
                query = query.Where(q =>
                    EF.Functions.ILike(q.QuoteNumber, pattern) ||
                    (q.Customer != null && EF.Functions.ILike(q.Customer.FullName, pattern)) ||
                    (q.Customer != null && EF.Functions.ILike(q.Customer.PhoneNumber, pattern)) ||
                    (q.ConvertedSalesOrder != null && EF.Functions.ILike(q.ConvertedSalesOrder.OrderNumber, pattern)));
            }
            else
            {
                var normalized = term.ToLower();
                query = query.Where(q =>
                    q.QuoteNumber.ToLower().Contains(normalized) ||
                    (q.Customer != null && q.Customer.FullName.ToLower().Contains(normalized)) ||
                    (q.Customer != null && q.Customer.PhoneNumber.ToLower().Contains(normalized)) ||
                    (q.ConvertedSalesOrder != null && q.ConvertedSalesOrder.OrderNumber.ToLower().Contains(normalized)));
            }
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var quotes = await query
            .Include(q => q.Customer)
            .Include(q => q.Warehouse)
            .Include(q => q.ConvertedSalesOrder)
            .Include(q => q.Lines)
            .Include(q => q.Deliveries)
            .OrderBy(q => q.ConvertedAtUtc ?? q.Date)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = quotes.Select(q =>
        {
            var convertedAt = q.ConvertedAtUtc ?? q.Date;
            var daysWaiting = Math.Max(0, (int)(nowUtc - convertedAt).TotalDays);
            var lines = q.Lines.Select(l => new CustodyQueueLineDto(
                l.Id,
                l.ProductId,
                l.ProductName,
                l.ProductCode,
                l.Unit,
                l.Quantity,
                l.DeliveredQuantity,
                Math.Max(0, l.Quantity - l.DeliveredQuantity))).ToList();
            var productLookup = q.Lines.ToDictionary(l => l.Id, l => l.ProductName);
            var deliveries = q.Deliveries
                .OrderByDescending(d => d.DeliveredAtUtc)
                .Select(d => new QuoteDeliveryRecordDto(
                    d.Id,
                    d.QuoteLineId,
                    d.ProductId,
                    productLookup.GetValueOrDefault(d.QuoteLineId, $"Ürün #{d.ProductId}"),
                    d.QuantityDelivered,
                    d.DeliveredBy,
                    d.ReceiverName,
                    d.Notes,
                    d.DeliveredAtUtc))
                .ToList();

            return new CustodyQueueItemDto(
                q.Id,
                q.QuoteNumber,
                q.ConvertedSalesOrderId,
                q.ConvertedSalesOrder?.OrderNumber,
                q.CustomerId,
                q.Customer?.FullName ?? "Müşteri Yok",
                q.Customer?.PhoneNumber ?? string.Empty,
                q.WarehouseId,
                q.Warehouse?.Name ?? "-",
                q.FulfillmentStatus,
                convertedAt,
                daysWaiting,
                lines.Sum(l => l.OrderedQuantity),
                lines.Sum(l => l.DeliveredQuantity),
                lines.Sum(l => l.RemainingQuantity),
                q.GrandTotal,
                q.Currency,
                lines,
                deliveries);
        }).ToList();

        return Result.Success(new CustodyQueuePagedResultDto(items, totalCount, page, pageSize));
    }

    public async Task<Result<IReadOnlyList<StandardQuoteProductDto>>> ResolveProductsByCodesAsync(
        IReadOnlyCollection<string> codes,
        int? warehouseId = null,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<IReadOnlyList<StandardQuoteProductDto>>(authorization.Error);

        var normalizedCodes = codes
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim().ToLowerInvariant())
            .Distinct()
            .Take(200)
            .ToList();
        if (normalizedCodes.Count == 0)
            return Result.Success<IReadOnlyList<StandardQuoteProductDto>>([]);

        var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var rawProducts = await context.Products.AsNoTracking()
            .Where(p => (p.Barcode != null && normalizedCodes.Contains(p.Barcode.ToLower()))
                        || normalizedCodes.Contains(p.SKU.ToLower()))
            .Select(p => new
            {
                p.Id,
                p.ProductName,
                p.SKU,
                p.Barcode,
                p.Unit,
                p.SalePrice,
                p.PurchasePrice,
                p.VatRate,
                p.TotalStockQuantity,
                p.ImagePath
            })
            .ToListAsync(cancellationToken);

        if (rawProducts.Count == 0)
            return Result.Success<IReadOnlyList<StandardQuoteProductDto>>([]);

        var productIds = rawProducts.Select(p => p.Id).ToList();

        var inventoryQuery = context.Inventories.AsNoTracking()
            .Where(i => i.ProductId.HasValue && productIds.Contains(i.ProductId.Value));
        if (warehouseId.HasValue && warehouseId.Value > 0)
            inventoryQuery = inventoryQuery.Where(i => i.WarehouseId == warehouseId.Value);
        else
            inventoryQuery = inventoryQuery.Where(i => i.Warehouse.IsActive && !i.Warehouse.IsQuarantine);

        var physicalByProduct = await inventoryQuery
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(i => i.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

        var reservationQuery = context.StockReservations.AsNoTracking()
            .Where(r => productIds.Contains(r.ProductId)
                        && r.IsActive
                        && (r.ExpiresAt == null || r.ExpiresAt > nowUtc));
        if (warehouseId.HasValue && warehouseId.Value > 0)
            reservationQuery = reservationQuery.Where(r => r.WarehouseId == warehouseId.Value);

        var reservedByProduct = await reservationQuery
            .GroupBy(r => r.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(r => r.Quantity) })
            .ToDictionaryAsync(x => x.ProductId, x => x.Quantity, cancellationToken);

        var resolved = rawProducts.Select(p =>
        {
            var physical = physicalByProduct.TryGetValue(p.Id, out var qty)
                ? qty
                : (warehouseId.HasValue && warehouseId.Value > 0 ? 0 : p.TotalStockQuantity);
            var reserved = reservedByProduct.GetValueOrDefault(p.Id, 0);
            var available = Math.Max(0, physical - reserved);
            return new StandardQuoteProductDto(
                p.Id,
                p.ProductName,
                p.SKU,
                p.Unit,
                p.SalePrice,
                canViewCost ? p.PurchasePrice : 0m,
                p.VatRate,
                available,
                p.ImagePath,
                p.Barcode,
                physical,
                reserved,
                available);
        }).ToList();

        return Result.Success<IReadOnlyList<StandardQuoteProductDto>>(resolved);
    }

    public async Task<Result<MaterialQuoteAlertsSummaryDto>> GetReservationAndCustodyAlertsAsync(
        int expiringWithinHours = 48,
        int custodyMinDays = 7,
        int take = 20,
        CancellationToken cancellationToken = default)
    {
        var authorization = _authorization.Authorize(ApplicationPermission.ManageQuotes);
        if (authorization.IsFailure)
            return Result.Failure<MaterialQuoteAlertsSummaryDto>(authorization.Error);

        expiringWithinHours = Math.Clamp(expiringWithinHours, 1, 720);
        custodyMinDays = Math.Clamp(custodyMinDays, 0, 365);
        take = Math.Clamp(take, 1, 50);

        var nowUtc = DateTime.UtcNow;
        var expiryCutoffUtc = nowUtc.AddHours(expiringWithinHours);
        var custodyCutoffUtc = nowUtc.AddDays(-custodyMinDays);

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

        var activeReservedQuery = context.Quotes.AsNoTracking()
            .Where(q => !q.IsDeleted
                        && q.FulfillmentStatus == QuoteFulfillmentStatus.Reserved
                        && q.ReservationExpiresAtUtc.HasValue);

        var expiredCount = await activeReservedQuery.CountAsync(
            q => q.ReservationExpiresAtUtc!.Value <= nowUtc, cancellationToken);
        var expiringSoonCount = await activeReservedQuery.CountAsync(
            q => q.ReservationExpiresAtUtc!.Value > nowUtc && q.ReservationExpiresAtUtc!.Value <= expiryCutoffUtc,
            cancellationToken);

        var reservationRows = await activeReservedQuery
            .Where(q => q.ReservationExpiresAtUtc!.Value <= expiryCutoffUtc)
            .OrderBy(q => q.ReservationExpiresAtUtc)
            .Take(take)
            .Select(q => new
            {
                q.Id,
                q.QuoteNumber,
                CustomerName = q.Customer != null ? q.Customer.FullName : "Müşteri Yok",
                WarehouseName = q.Warehouse != null ? q.Warehouse.Name : "-",
                ExpiresAt = q.ReservationExpiresAtUtc!.Value,
                LineCount = q.Lines.Count,
                q.GrandTotal,
                q.Currency
            })
            .ToListAsync(cancellationToken);

        var reservationAlerts = reservationRows.Select(r =>
        {
            var hoursRem = (int)Math.Floor((r.ExpiresAt - nowUtc).TotalHours);
            return new MaterialReservationAlertDto(
                r.Id,
                r.QuoteNumber,
                r.CustomerName,
                r.WarehouseName,
                r.ExpiresAt,
                r.ExpiresAt <= nowUtc,
                hoursRem,
                r.LineCount,
                r.GrandTotal,
                r.Currency);
        }).ToList();

        var activeCustodyQuery = context.Quotes.AsNoTracking()
            .Where(q => !q.IsDeleted
                        && (q.FulfillmentStatus == QuoteFulfillmentStatus.SoldPendingPickup
                            || q.FulfillmentStatus == QuoteFulfillmentStatus.PartiallyDelivered));

        var totalActiveCustodyCount = await activeCustodyQuery.CountAsync(cancellationToken);
        var longWaitingCustodyCount = await activeCustodyQuery.CountAsync(
            q => (q.ConvertedAtUtc ?? q.Date) <= custodyCutoffUtc, cancellationToken);

        var custodyRows = await activeCustodyQuery
            .Where(q => (q.ConvertedAtUtc ?? q.Date) <= custodyCutoffUtc)
            .OrderBy(q => q.ConvertedAtUtc ?? q.Date)
            .Take(take)
            .Select(q => new
            {
                q.Id,
                q.QuoteNumber,
                SalesOrderNumber = q.ConvertedSalesOrder != null ? q.ConvertedSalesOrder.OrderNumber : null,
                CustomerName = q.Customer != null ? q.Customer.FullName : "Müşteri Yok",
                WarehouseName = q.Warehouse != null ? q.Warehouse.Name : "-",
                ConvertedAt = q.ConvertedAtUtc ?? q.Date,
                RemainingQty = q.Lines.Sum(l => l.Quantity - l.DeliveredQuantity),
                q.GrandTotal,
                q.Currency
            })
            .ToListAsync(cancellationToken);

        var custodyAlerts = custodyRows.Select(c => new MaterialCustodyAlertDto(
            c.Id,
            c.QuoteNumber,
            c.SalesOrderNumber,
            c.CustomerName,
            c.WarehouseName,
            c.ConvertedAt,
            Math.Max(0, (int)(nowUtc - c.ConvertedAt).TotalDays),
            Math.Max(0, c.RemainingQty),
            c.GrandTotal,
            c.Currency)).ToList();

        return Result.Success(new MaterialQuoteAlertsSummaryDto(
            reservationAlerts,
            custodyAlerts,
            expiredCount,
            expiringSoonCount,
            totalActiveCustodyCount,
            longWaitingCustodyCount));
    }
}
