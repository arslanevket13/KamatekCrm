using System.Data;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Events;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.Infrastructure.Services;

public sealed class PurchasingCommandService : IPurchasingCommandService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IApplicationAuthorizationService _authorization;
    private readonly IDomainEventBus? _eventBus;
    private readonly IFieldChaosService? _fieldChaosService;

    public PurchasingCommandService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IApplicationAuthorizationService authorization,
        IDomainEventBus? eventBus = null,
        IFieldChaosService? fieldChaosService = null)
    {
        _dbContextFactory = dbContextFactory;
        _authorization = authorization;
        _eventBus = eventBus;
        _fieldChaosService = fieldChaosService;
    }

    public async Task<Result<PurchaseCommandResult>> CreatePurchaseAsync(
        CreatePurchaseCommand command,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<PurchaseCommandResult>(auth.Error);
        if (!Guid.TryParse(command.IdempotencyKey, out _)) return Result.Failure<PurchaseCommandResult>("Geçerli işlem anahtarı gereklidir.");
        if (command.SupplierId <= 0 || command.Lines.Count == 0 || command.Lines.Any(item =>
                string.IsNullOrWhiteSpace(item.ProductName) || item.Quantity <= 0 || item.UnitPrice < 0 || item.DiscountAmount < 0 ||
                item.DiscountAmount > item.UnitPrice * item.Quantity || item.TaxRate is < 0 or > 100 ||
                Math.Abs(item.LineTotal - CalculateLineTotal(item.UnitPrice, item.Quantity, item.DiscountAmount, item.TaxRate)) > 0.01m))
            return Result.Failure<PurchaseCommandResult>("Tedarikçi ve satın alma kalemleri geçerli olmalıdır.");
        if (command.ReceiveImmediately && command.WarehouseId is not > 0)
            return Result.Failure<PurchaseCommandResult>("Teslim alma için depo seçilmelidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await context.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(item => item.IdempotencyKey == command.IdempotencyKey, cancellationToken);
        if (existing is not null) return Result.Success(new PurchaseCommandResult(existing.Id, existing.TotalAmount, true));
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
        try
        {
            if (!await context.Suppliers.AnyAsync(item => item.Id == command.SupplierId && item.IsActive, cancellationToken))
                return await FailAsync<PurchaseCommandResult>(transaction, "Aktif tedarikçi bulunamadı.", cancellationToken);
            var productIds = command.Lines.Where(item => item.ProductId is > 0).Select(item => item.ProductId!.Value).Distinct().ToList();
            if (await context.Products.CountAsync(item => productIds.Contains(item.Id), cancellationToken) != productIds.Count)
                return await FailAsync<PurchaseCommandResult>(transaction, "Satın alma kalemlerinden biri sistemde bulunamadı.", cancellationToken);

            var resolvedLines = new List<(PurchaseLineInput Input, int ProductId)>();
            foreach (var line in command.Lines)
            {
                if (line.ProductId is > 0)
                {
                    resolvedLines.Add((line, line.ProductId.Value));
                    continue;
                }

                var product = new Product
                {
                    ProductName = line.ProductName.Trim(),
                    SKU = string.IsNullOrWhiteSpace(line.Sku) ? $"SKU-{Guid.NewGuid():N}"[..16] : line.Sku.Trim(),
                    Barcode = line.Barcode?.Trim() ?? string.Empty,
                    Unit = string.IsNullOrWhiteSpace(line.Unit) ? "Adet" : line.Unit.Trim(),
                    VatRate = (int)line.TaxRate,
                    PurchasePrice = line.UnitPrice,
                    TotalStockQuantity = 0,
                    AverageCost = 0,
                    ProductCategoryType = ProductCategoryType.Other
                };
                context.Products.Add(product);
                await context.SaveChangesAsync(cancellationToken);
                resolvedLines.Add((line, product.Id));
            }

            var order = new PurchaseOrder
            {
                SupplierId = command.SupplierId,
                InvoiceNumber = string.IsNullOrWhiteSpace(command.InvoiceNumber) ? CreateNumber("INV") : command.InvoiceNumber.Trim(),
                OrderDate = EnsureUtc(command.OrderDate),
                Date = DateTime.UtcNow,
                Status = PurchaseStatus.Pending,
                Notes = command.Notes?.Trim() ?? string.Empty,
                IdempotencyKey = command.IdempotencyKey,
                TotalAmount = command.Lines.Sum(item => item.LineTotal)
            };
            foreach (var resolved in resolvedLines)
            {
                var line = resolved.Input;
                order.Items.Add(new PurchaseOrderItem
                {
                    ProductId = resolved.ProductId,
                    ProductName = line.ProductName,
                    Quantity = line.Quantity,
                    UnitPrice = line.UnitPrice,
                    DiscountAmount = line.DiscountAmount,
                    TaxRate = line.TaxRate,
                    SubTotal = line.UnitPrice * line.Quantity,
                    TaxAmount = line.LineTotal - ((line.UnitPrice * line.Quantity) - line.DiscountAmount),
                    LineTotal = line.LineTotal
                });
            }
            context.PurchaseOrders.Add(order);
            await context.SaveChangesAsync(cancellationToken);

            if (command.ReceiveImmediately)
            {
                var settlements = command.Settlements ?? Array.Empty<PaymentAllocationInput>();
                var receiptError = await ApplyReceiptAsync(context, order, command.WarehouseId!.Value, settlements, command.CreatedBy, command.IdempotencyKey, cancellationToken);
                if (receiptError is not null) return await FailAsync<PurchaseCommandResult>(transaction, receiptError, cancellationToken);
            }

            AddAudit(context, "Create", "PurchaseOrder", order.Id.ToString(), command.ReceiveImmediately ? "Satın alma oluşturuldu ve teslim alındı." : "Satın alma oluşturuldu.", command.CreatedBy);
            await context.SaveChangesAsync(cancellationToken);
            await CommitAsync(transaction, cancellationToken);
            IReadOnlyList<WaitingRepairMatchDto>? waitingRepairs = null;
            if (command.ReceiveImmediately)
            {
                waitingRepairs = await NotifyStockReceivedAndPromoteAsync(
                    order.Id,
                    order.SupplierId,
                    order.Items.Where(i => i.ProductId.HasValue).Select(i => (i.ProductId!.Value, i.Quantity, i.Quantity)).ToList(),
                    command.CreatedBy,
                    cancellationToken);
            }
            return Result.Success(new PurchaseCommandResult(order.Id, order.TotalAmount, false, NewStatus: order.Status, WaitingRepairs: waitingRepairs));
        }
        catch (Exception exception)
        {
            await RollbackAsync(transaction, cancellationToken);
            return Result.Failure<PurchaseCommandResult>($"Satın alma oluşturulamadı: {exception.Message}");
        }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<PurchaseCommandResult>> ReceivePurchaseAsync(
        ReceivePurchaseCommand command,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<PurchaseCommandResult>(auth.Error);
        if (!Guid.TryParse(command.IdempotencyKey, out _)) return Result.Failure<PurchaseCommandResult>("Geçerli teslim işlem anahtarı gereklidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await context.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(item => item.ReceiptIdempotencyKey == command.IdempotencyKey, cancellationToken);
        if (existing is not null) return Result.Success(new PurchaseCommandResult(existing.Id, existing.TotalAmount, true));
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
        try
        {
            var order = await context.PurchaseOrders.Include(item => item.Items).Include(item => item.Payments)
                .SingleOrDefaultAsync(item => item.Id == command.PurchaseOrderId, cancellationToken);
            if (order is null) return await FailAsync<PurchaseCommandResult>(transaction, "Satın alma bulunamadı.", cancellationToken);
            var error = await ApplyReceiptAsync(context, order, command.WarehouseId, command.Settlements, command.CreatedBy, command.IdempotencyKey, cancellationToken);
            if (error is not null) return await FailAsync<PurchaseCommandResult>(transaction, error, cancellationToken);
            AddAudit(context, "Update", "PurchaseOrder", order.Id.ToString(), "Satın alma teslim alındı.", command.CreatedBy);
            await context.SaveChangesAsync(cancellationToken);
            await CommitAsync(transaction, cancellationToken);
            var waitingRepairs = await NotifyStockReceivedAndPromoteAsync(
                order.Id,
                order.SupplierId,
                order.Items.Where(i => i.ProductId.HasValue).Select(i => (i.ProductId!.Value, i.Quantity, i.Quantity)).ToList(),
                command.CreatedBy,
                cancellationToken);
            return Result.Success(new PurchaseCommandResult(order.Id, order.TotalAmount, false, NewStatus: order.Status, WaitingRepairs: waitingRepairs));
        }
        catch (Exception exception)
        {
            await RollbackAsync(transaction, cancellationToken);
            return Result.Failure<PurchaseCommandResult>($"Teslim alma tamamlanamadı: {exception.Message}");
        }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<PurchaseCommandResult>> ReceivePurchasePartialAsync(
        PartialReceiptRequest request,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<PurchaseCommandResult>(auth.Error);
        if (!Guid.TryParse(request.IdempotencyKey, out _))
            return Result.Failure<PurchaseCommandResult>("Geçerli teslim işlem anahtarı gereklidir.");
        if (request.PurchaseOrderId <= 0 || request.WarehouseId <= 0 || request.Lines == null || request.Lines.Count == 0)
            return Result.Failure<PurchaseCommandResult>("Sipariş, depo ve en az bir teslim kalemi gereklidir.");
        if (request.Lines.Any(l => l.QuantityReceived <= 0 || (l.UnitCost.HasValue && l.UnitCost.Value < 0) || (l.VatRate.HasValue && (l.VatRate.Value < 0 || l.VatRate.Value > 100))))
            return Result.Failure<PurchaseCommandResult>("Teslim miktarı pozitif, birim maliyet ve KDV geçerli olmalıdır.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existingReceipt = await context.PurchaseOrderReceipts.AsNoTracking()
            .SingleOrDefaultAsync(r => r.IdempotencyKey == request.IdempotencyKey, cancellationToken);
        if (existingReceipt is not null)
            return Result.Success(new PurchaseCommandResult(existingReceipt.PurchaseOrderId, existingReceipt.TotalReceiptAmount, true, ReceiptId: existingReceipt.Id));

        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var order = await context.PurchaseOrders
                    .Include(o => o.Items)
                    .Include(o => o.Payments)
                    .SingleOrDefaultAsync(o => o.Id == request.PurchaseOrderId, cancellationToken);
                if (order is null)
                    return await FailAsync<PurchaseCommandResult>(transaction, "Satın alma siparişi bulunamadı.", cancellationToken);
                if (order.Status is PurchaseStatus.Cancelled or PurchaseStatus.Returned or PurchaseStatus.Completed or PurchaseStatus.Received)
                    return await FailAsync<PurchaseCommandResult>(transaction, "Bu satın alma siparişi kısmi mal kabul için uygun durumda değil.", cancellationToken);

                var warehouse = await context.Warehouses
                    .SingleOrDefaultAsync(w => w.Id == request.WarehouseId && w.IsActive && !w.IsQuarantine, cancellationToken);
                if (warehouse is null)
                    return await FailAsync<PurchaseCommandResult>(transaction, "Geçerli teslim deposu bulunamadı.", cancellationToken);

                var supplier = await context.Suppliers.FindAsync([order.SupplierId], cancellationToken);
                if (supplier is null)
                    return await FailAsync<PurchaseCommandResult>(transaction, "Tedarikçi bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var receipt = new PurchaseOrderReceipt
                {
                    PurchaseOrderId = order.Id,
                    WarehouseId = request.WarehouseId,
                    ReceiptDateUtc = nowUtc,
                    WaybillNumber = string.IsNullOrWhiteSpace(request.WaybillNumber) ? null : request.WaybillNumber.Trim(),
                    InvoiceNumber = string.IsNullOrWhiteSpace(request.InvoiceNumber) ? order.InvoiceNumber : request.InvoiceNumber.Trim(),
                    IdempotencyKey = request.IdempotencyKey,
                    ReceivedBy = string.IsNullOrWhiteSpace(request.CreatedBy) ? "Sistem" : request.CreatedBy.Trim(),
                    Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim()
                };

                decimal receiptTotal = 0m;
                var spikeWarnings = new List<PriceSpikeWarningDto>();
                var priceProtectionSuggestions = new List<PriceProtectionSuggestionDto>();
                var canViewCosts = _authorization.Authorize(ApplicationPermission.ViewCosts).IsSuccess;
                var receivedEvents = new List<(int ProductId, int ReceivedQty, int OrderedQty)>();

                foreach (var line in request.Lines)
                {
                    var orderItem = order.Items.SingleOrDefault(i => i.Id == line.PurchaseOrderItemId);
                    if (orderItem is null)
                        return await FailAsync<PurchaseCommandResult>(transaction, $"Sipariş kalemi bulunamadı (#{line.PurchaseOrderItemId}).", cancellationToken);
                    if (!orderItem.ProductId.HasValue)
                        return await FailAsync<PurchaseCommandResult>(transaction, $"'{orderItem.ProductName}' için ürün bağlantısı eksik.", cancellationToken);

                    var remaining = orderItem.Quantity - orderItem.ReceivedQuantity;
                    if (line.QuantityReceived > remaining)
                        return await FailAsync<PurchaseCommandResult>(transaction, $"'{orderItem.ProductName}' için kalan miktar ({remaining}) aşılamaz.", cancellationToken);

                    var effectiveUnitCost = FinancialCalculator.RoundMoney(line.UnitCost ?? orderItem.UnitPrice);
                    var effectiveVatRate = line.VatRate ?? orderItem.TaxRate;
                    var lineNet = FinancialCalculator.RoundMoney(effectiveUnitCost * line.QuantityReceived);
                    var lineGross = FinancialCalculator.RoundMoney(lineNet + (lineNet * effectiveVatRate / 100m));
                    receiptTotal = FinancialCalculator.RoundMoney(receiptTotal + lineGross);

                    var inventory = await context.Inventories
                        .SingleOrDefaultAsync(i => i.ProductId == orderItem.ProductId.Value && i.WarehouseId == request.WarehouseId, cancellationToken);
                    if (inventory is null)
                    {
                        inventory = new Inventory { ProductId = orderItem.ProductId.Value, WarehouseId = request.WarehouseId, Quantity = 0, AverageCost = 0 };
                        context.Inventories.Add(inventory);
                    }

                    var oldWhQty = inventory.Quantity;
                    inventory.Quantity += line.QuantityReceived;
                    inventory.AverageCost = oldWhQty > 0 && inventory.Quantity > 0
                        ? FinancialCalculator.RoundMoney(((oldWhQty * inventory.AverageCost) + (line.QuantityReceived * effectiveUnitCost)) / inventory.Quantity)
                        : effectiveUnitCost;

                    var product = await context.Products.FindAsync([orderItem.ProductId.Value], cancellationToken);
                    if (product is null)
                        return await FailAsync<PurchaseCommandResult>(transaction, $"Ürün bulunamadı: #{orderItem.ProductId.Value}.", cancellationToken);

                    var prevAvgCost = product.AverageCost > 0 ? product.AverageCost : product.PurchasePrice;
                    var oldTotalQty = product.TotalStockQuantity;
                    product.TotalStockQuantity += line.QuantityReceived;
                    var newAvgCost = oldTotalQty > 0 && product.TotalStockQuantity > 0
                        ? FinancialCalculator.RoundMoney(((oldTotalQty * prevAvgCost) + (line.QuantityReceived * effectiveUnitCost)) / product.TotalStockQuantity)
                        : effectiveUnitCost;

                    decimal spikePercent = 0m;
                    if (prevAvgCost > 0m && effectiveUnitCost > prevAvgCost)
                    {
                        spikePercent = Math.Round(((effectiveUnitCost - prevAvgCost) / prevAvgCost) * 100m, 2, MidpointRounding.ToEven);
                        if (spikePercent >= 15m)
                        {
                            spikeWarnings.Add(new PriceSpikeWarningDto(product.Id, product.ProductName, prevAvgCost, effectiveUnitCost, spikePercent));
                        }
                    }

                    product.AverageCost = newAvgCost;
                    product.PurchasePrice = effectiveUnitCost;
                    if (line.VatRate.HasValue) product.VatRate = (int)Math.Round(effectiveVatRate);

                    var targetMargin = product.MinMarginPercent.HasValue && product.MinMarginPercent.Value > 0m
                        ? product.MinMarginPercent.Value
                        : 20m;
                    var currentSale = product.SalePrice;
                    var currentMargin = currentSale > 0m
                        ? Math.Round(((currentSale - effectiveUnitCost) / currentSale) * 100m, 2, MidpointRounding.ToEven)
                        : 0m;
                    var needsProtection = (spikePercent >= 5m) || (currentSale > 0m && currentMargin < targetMargin);
                    if (needsProtection)
                    {
                        var suggestedSale = targetMargin < 99m
                            ? FinancialCalculator.RoundMoney(effectiveUnitCost / (1m - (targetMargin / 100m)))
                            : FinancialCalculator.RoundMoney(effectiveUnitCost * 1.25m);
                        priceProtectionSuggestions.Add(canViewCosts
                            ? new PriceProtectionSuggestionDto(
                                product.Id, product.ProductName, prevAvgCost, effectiveUnitCost,
                                currentSale, currentMargin, targetMargin, suggestedSale, CostMasked: false)
                            : new PriceProtectionSuggestionDto(
                                product.Id, product.ProductName, 0m, 0m,
                                0m, 0m, 0m, 0m, CostMasked: true));
                    }

                    orderItem.ReceivedQuantity += line.QuantityReceived;

                    receipt.Items.Add(new PurchaseOrderReceiptItem
                    {
                        PurchaseOrderItemId = orderItem.Id,
                        ProductId = product.Id,
                        QuantityReceived = line.QuantityReceived,
                        UnitCost = effectiveUnitCost,
                        VatRate = effectiveVatRate,
                        PreviousAverageCost = prevAvgCost,
                        NewAverageCost = newAvgCost,
                        PriceSpikePercent = spikePercent
                    });

                    context.StockTransactions.Add(new StockTransaction
                    {
                        Date = nowUtc,
                        ProductId = product.Id,
                        TargetWarehouseId = request.WarehouseId,
                        Quantity = line.QuantityReceived,
                        UnitCost = effectiveUnitCost,
                        TransactionType = StockTransactionType.Purchase,
                        Description = $"Kısmi Mal Kabul {receipt.WaybillNumber ?? order.InvoiceNumber}",
                        ReferenceId = receipt.WaybillNumber ?? order.InvoiceNumber,
                        PurchaseOrderId = order.Id,
                        UserId = receipt.ReceivedBy
                    });

                    receivedEvents.Add((product.Id, line.QuantityReceived, orderItem.Quantity));

                    await UpsertSupplierProductOnReceiptAsync(context, supplier.Id, product.Id, effectiveUnitCost, nowUtc, cancellationToken);
                }

                receipt.TotalReceiptAmount = receiptTotal;
                context.PurchaseOrderReceipts.Add(receipt);
                await context.SaveChangesAsync(cancellationToken);

                var dueDateUtc = request.PaymentDueDateUtc.HasValue
                    ? EnsureUtc(request.PaymentDueDateUtc.Value)
                    : (order.PaymentDueDateUtc ?? (supplier.PaymentTermDays > 0 ? nowUtc.AddDays(supplier.PaymentTermDays) : (DateTime?)null));
                order.PaymentDueDateUtc = dueDateUtc;
                if (!string.IsNullOrWhiteSpace(receipt.WaybillNumber))
                    order.WaybillNumber = receipt.WaybillNumber;
                order.WarehouseId = request.WarehouseId;
                order.Status = order.Items.All(i => i.ReceivedQuantity >= i.Quantity)
                    ? PurchaseStatus.Received
                    : PurchaseStatus.PartiallyReceived;

                // Cari borç kaydı (mal kabul tutarı kadar tedarikçi borçlanır)
                supplier.Balance = FinancialCalculator.RoundMoney(supplier.Balance + receiptTotal);
                context.SupplierTransactions.Add(new SupplierTransaction
                {
                    SupplierId = supplier.Id,
                    PurchaseOrderId = order.Id,
                    PurchaseOrderReceiptId = receipt.Id,
                    Type = SupplierTransactionType.Debt,
                    PaymentMethod = PaymentMethod.OnAccount,
                    Amount = receiptTotal,
                    DueDateUtc = dueDateUtc,
                    ReferenceNo = receipt.WaybillNumber ?? order.InvoiceNumber,
                    Description = $"Mal Kabul Borç ({order.InvoiceNumber})",
                    CreatedAtUtc = nowUtc,
                    CreatedBy = receipt.ReceivedBy
                });

                // Opsiyonel peşin / parçalı ödeme satırları (<= receiptTotal)
                var settlements = request.Settlements?.Where(s => s.Amount > 0 && s.PaymentMethod != PaymentMethod.OnAccount).ToList()
                                  ?? new List<PaymentAllocationInput>();
                var immediatePaid = settlements.Sum(s => s.Amount);
                if (immediatePaid > receiptTotal)
                    return await FailAsync<PurchaseCommandResult>(transaction, "Ödeme toplamı mal kabul tutarını aşamaz.", cancellationToken);

                foreach (var settlement in settlements)
                {
                    order.Payments.Add(new PurchaseOrderPayment
                    {
                        PaymentMethod = settlement.PaymentMethod,
                        Amount = settlement.Amount,
                        Reference = settlement.Reference?.Trim() ?? string.Empty
                    });

                    var cashTx = new CashTransaction
                    {
                        TransactionType = FinancialTransactionPolicy.ToExpenseType(settlement.PaymentMethod),
                        PaymentMethod = settlement.PaymentMethod,
                        Amount = settlement.Amount,
                        Date = nowUtc,
                        Description = $"Satın Alma Ödeme ({order.InvoiceNumber})",
                        Category = "Satın Alma",
                        ReferenceNumber = settlement.Reference?.Trim() ?? receipt.WaybillNumber ?? order.InvoiceNumber,
                        CreatedBy = receipt.ReceivedBy,
                        CreatedAt = nowUtc
                    };
                    context.CashTransactions.Add(cashTx);
                    await context.SaveChangesAsync(cancellationToken);

                    supplier.Balance = FinancialCalculator.RoundMoney(supplier.Balance - settlement.Amount);
                    context.SupplierTransactions.Add(new SupplierTransaction
                    {
                        SupplierId = supplier.Id,
                        PurchaseOrderId = order.Id,
                        PurchaseOrderReceiptId = receipt.Id,
                        Type = SupplierTransactionType.Payment,
                        PaymentMethod = settlement.PaymentMethod,
                        Amount = settlement.Amount,
                        ReferenceNo = settlement.Reference?.Trim() ?? order.InvoiceNumber,
                        Description = $"Mal Kabul Peşin/Parçalı Ödeme ({order.InvoiceNumber})",
                        CashTransactionId = cashTx.Id,
                        CreatedAtUtc = nowUtc,
                        CreatedBy = receipt.ReceivedBy
                    });
                }

                AddAudit(context, "Update", "PurchaseOrder", order.Id.ToString(),
                    $"Kısmi/Tam mal kabul yapıldı (Teslim #{receipt.Id}, Tutar: {receiptTotal:N2}).", receipt.ReceivedBy);
                await context.SaveChangesAsync(cancellationToken);
                await CommitAsync(transaction, cancellationToken);

                var waitingRepairs = await NotifyStockReceivedAndPromoteAsync(
                    order.Id, order.SupplierId, receivedEvents, receipt.ReceivedBy, cancellationToken);

                return Result.Success(new PurchaseCommandResult(
                    order.Id,
                    receiptTotal,
                    false,
                    ReceiptId: receipt.Id,
                    NewStatus: order.Status,
                    PriceSpikeWarnings: spikeWarnings,
                    WaitingRepairs: waitingRepairs,
                    PriceProtectionSuggestions: priceProtectionSuggestions));
            }
            catch (Exception exception)
            {
                await RollbackAsync(transaction, cancellationToken);
                return Result.Failure<PurchaseCommandResult>($"Kısmi mal kabul tamamlanamadı: {exception.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<long>> RecordSupplierPaymentAsync(
        RecordSupplierPaymentCommand command,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<long>(auth.Error);
        if (command.SupplierId <= 0 || command.Amount <= 0 || command.PaymentMethod == PaymentMethod.OnAccount)
            return Result.Failure<long>("Geçerli tedarikçi, pozitif tutar ve nakit/banka/kart ödeme yöntemi gereklidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var supplier = await context.Suppliers.FindAsync([command.SupplierId], cancellationToken);
                if (supplier is null)
                    return await FailAsync<long>(transaction, "Tedarikçi bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var amount = FinancialCalculator.RoundMoney(command.Amount);
                var actor = string.IsNullOrWhiteSpace(command.CreatedBy) ? "Sistem" : command.CreatedBy.Trim();
                var refNo = command.ReferenceNo?.Trim() ?? string.Empty;
                var desc = string.IsNullOrWhiteSpace(command.Description)
                    ? $"Tedarikçi Ödemesi ({supplier.CompanyName})"
                    : command.Description.Trim();

                // Çek ve Senet anında nakit kasadan düşmez; yalnızca nakit/havale/kart/mobil ödemeler CashTransaction yazar
                int? cashTxId = null;
                if (command.PaymentMethod is not (PaymentMethod.Check or PaymentMethod.PromissoryNote))
                {
                    var cashTx = new CashTransaction
                    {
                        TransactionType = FinancialTransactionPolicy.ToExpenseType(command.PaymentMethod),
                        PaymentMethod = command.PaymentMethod,
                        Amount = amount,
                        Date = nowUtc,
                        Description = desc,
                        Category = "Tedarikçi Ödemesi",
                        ReferenceNumber = refNo,
                        CreatedBy = actor,
                        CreatedAt = nowUtc
                    };
                    context.CashTransactions.Add(cashTx);
                    await context.SaveChangesAsync(cancellationToken);
                    cashTxId = cashTx.Id;
                }

                supplier.Balance = FinancialCalculator.RoundMoney(supplier.Balance - amount);
                var ledger = new SupplierTransaction
                {
                    SupplierId = supplier.Id,
                    PurchaseOrderId = command.PurchaseOrderId,
                    Type = SupplierTransactionType.Payment,
                    PaymentMethod = command.PaymentMethod,
                    Amount = amount,
                    DueDateUtc = command.DueDateUtc.HasValue ? EnsureUtc(command.DueDateUtc.Value) : null,
                    ReferenceNo = refNo,
                    Description = desc,
                    CashTransactionId = cashTxId,
                    CreatedAtUtc = nowUtc,
                    CreatedBy = actor
                };
                context.SupplierTransactions.Add(ledger);

                AddAudit(context, "Update", "Supplier", supplier.Id.ToString(),
                    $"Tedarikçi ödemesi kaydedildi: {amount:N2} ({command.PaymentMethod}).", actor);
                await context.SaveChangesAsync(cancellationToken);
                await CommitAsync(transaction, cancellationToken);
                return Result.Success(ledger.Id);
            }
            catch (Exception ex)
            {
                await RollbackAsync(transaction, cancellationToken);
                return Result.Failure<long>($"Tedarikçi ödemesi kaydedilemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<SupplierLedgerEntryDto>>> GetSupplierLedgerAsync(
        int supplierId,
        int take = 100,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success<IReadOnlyList<SupplierLedgerEntryDto>>(Array.Empty<SupplierLedgerEntryDto>());

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var limit = Math.Clamp(take, 1, 500);
        var rows = await context.SupplierTransactions.AsNoTracking()
            .Where(t => t.SupplierId == supplierId)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ThenByDescending(t => t.Id)
            .Take(limit)
            .Select(t => new SupplierLedgerEntryDto(
                t.Id,
                t.SupplierId,
                t.PurchaseOrderId,
                t.PurchaseOrderReceiptId,
                t.Type,
                t.PaymentMethod,
                t.Amount,
                t.DueDateUtc,
                t.ReferenceNo,
                t.Description,
                t.CreatedAtUtc,
                t.CreatedBy,
                t.IsReversed,
                t.ReversedTransactionId,
                t.ReversalReason))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<SupplierLedgerEntryDto>>(rows);
    }

    public async Task<Result<SupplierAgingSummaryDto>> GetSupplierAgingSummaryAsync(
        int supplierId,
        CancellationToken cancellationToken = default)
    {
        if (supplierId <= 0)
            return Result.Success(new SupplierAgingSummaryDto(0m, 0m, 0m, 0m, 0m, 0m));

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var supplier = await context.Suppliers.AsNoTracking()
            .Where(s => s.Id == supplierId)
            .Select(s => new { s.Balance })
            .FirstOrDefaultAsync(cancellationToken);

        if (supplier is null)
            return Result.Success(new SupplierAgingSummaryDto(0m, 0m, 0m, 0m, 0m, 0m));

        var totalBalance = FinancialCalculator.RoundMoney(supplier.Balance);
        if (totalBalance <= 0m)
            return Result.Success(new SupplierAgingSummaryDto(0m, 0m, 0m, 0m, totalBalance, 0m));

        var nowUtc = DateTime.UtcNow;
        var debts = await context.SupplierTransactions.AsNoTracking()
            .Where(t => t.SupplierId == supplierId && !t.IsReversed && t.Type == SupplierTransactionType.Debt && t.Amount > 0m)
            .OrderByDescending(t => t.CreatedAtUtc)
            .ThenByDescending(t => t.Id)
            .Take(500)
            .Select(t => new { t.Amount, DueDateUtc = t.DueDateUtc ?? t.CreatedAtUtc })
            .ToListAsync(cancellationToken);

        decimal remainingToAllocate = totalBalance;
        decimal currentNotDue = 0m;
        decimal overdue1To30 = 0m;
        decimal overdue31To60 = 0m;
        decimal overdue61Plus = 0m;

        // En yeni borçlardan geriye doğru açık bakiye kadar kova dağıtımı (FIFO ödenmiş varsayımı)
        foreach (var debt in debts)
        {
            if (remainingToAllocate <= 0m) break;
            var chunk = Math.Min(debt.Amount, remainingToAllocate);
            remainingToAllocate = FinancialCalculator.RoundMoney(remainingToAllocate - chunk);

            var overdueDays = (int)Math.Floor((nowUtc - debt.DueDateUtc).TotalDays);
            if (overdueDays <= 0)
                currentNotDue = FinancialCalculator.RoundMoney(currentNotDue + chunk);
            else if (overdueDays <= 30)
                overdue1To30 = FinancialCalculator.RoundMoney(overdue1To30 + chunk);
            else if (overdueDays <= 60)
                overdue31To60 = FinancialCalculator.RoundMoney(overdue31To60 + chunk);
            else
                overdue61Plus = FinancialCalculator.RoundMoney(overdue61Plus + chunk);
        }

        if (remainingToAllocate > 0m)
            currentNotDue = FinancialCalculator.RoundMoney(currentNotDue + remainingToAllocate);

        var overdueTotal = FinancialCalculator.RoundMoney(overdue1To30 + overdue31To60 + overdue61Plus);
        return Result.Success(new SupplierAgingSummaryDto(
            currentNotDue,
            overdue1To30,
            overdue31To60,
            overdue61Plus,
            totalBalance,
            overdueTotal));
    }

    public async Task<Result<long>> ReverseSupplierTransactionAsync(
        long transactionId,
        string reason,
        string actor,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<long>(auth.Error);

        var trimmedReason = reason?.Trim() ?? string.Empty;
        if (trimmedReason.Length < 5)
            return Result.Failure<long>("Storno (ters kayıt) gerekçesi en az 5 karakter olmalıdır.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var original = await context.SupplierTransactions
                    .SingleOrDefaultAsync(t => t.Id == transactionId, cancellationToken);
                if (original is null)
                    return await FailAsync<long>(transaction, "Cari hareket kaydı bulunamadı.", cancellationToken);
                if (original.IsReversed || original.ReversedTransactionId.HasValue)
                    return await FailAsync<long>(transaction, "Bu hareket zaten storno edilmiş veya bir storno kaydıdır.", cancellationToken);

                var supplier = await context.Suppliers.FindAsync([original.SupplierId], cancellationToken);
                if (supplier is null)
                    return await FailAsync<long>(transaction, "Tedarikçi bulunamadı.", cancellationToken);

                var nowUtc = DateTime.UtcNow;
                var safeActor = string.IsNullOrWhiteSpace(actor) ? "Sistem" : actor.Trim();
                var amount = FinancialCalculator.RoundMoney(original.Amount);

                original.IsReversed = true;
                original.ReversalReason = trimmedReason.Length > 300 ? trimmedReason[..300] : trimmedReason;
                original.ReversedAtUtc = nowUtc;
                original.ReversedBy = safeActor;

                int? reversalCashId = null;
                if (original.CashTransactionId.HasValue)
                {
                    var origCash = await context.CashTransactions.AsNoTracking()
                        .FirstOrDefaultAsync(c => c.Id == original.CashTransactionId.Value, cancellationToken);
                    if (origCash != null)
                    {
                        var reverseCashType = origCash.PaymentMethod switch
                        {
                            PaymentMethod.CreditCard => CashTransactionType.CardIncome,
                            PaymentMethod.BankTransfer => CashTransactionType.TransferIncome,
                            _ => CashTransactionType.CashIncome
                        };
                        var reverseCash = new CashTransaction
                        {
                            TransactionType = reverseCashType,
                            PaymentMethod = origCash.PaymentMethod,
                            Amount = amount,
                            Date = nowUtc,
                            Description = $"STORNO (#{original.Id}): {trimmedReason}",
                            Category = "Tedarikçi Ödeme Storno",
                            ReferenceNumber = origCash.ReferenceNumber,
                            CreatedBy = safeActor,
                            CreatedAt = nowUtc
                        };
                        context.CashTransactions.Add(reverseCash);
                        await context.SaveChangesAsync(cancellationToken);
                        reversalCashId = reverseCash.Id;
                    }
                }

                // Orijinal hareketin ters yönünde bakiye düzeltmesi
                decimal balanceDelta = original.Type switch
                {
                    SupplierTransactionType.Debt => -amount,
                    SupplierTransactionType.Payment => amount,
                    SupplierTransactionType.Return => amount,
                    _ => 0m
                };
                supplier.Balance = FinancialCalculator.RoundMoney(supplier.Balance + balanceDelta);

                var reversal = new SupplierTransaction
                {
                    SupplierId = supplier.Id,
                    PurchaseOrderId = original.PurchaseOrderId,
                    PurchaseOrderReceiptId = original.PurchaseOrderReceiptId,
                    Type = SupplierTransactionType.Adjustment,
                    PaymentMethod = original.PaymentMethod,
                    Amount = amount,
                    ReferenceNo = original.ReferenceNo,
                    Description = $"STORNO (#{original.Id}): {trimmedReason}",
                    CashTransactionId = reversalCashId,
                    ReversedTransactionId = original.Id,
                    ReversalReason = original.ReversalReason,
                    CreatedAtUtc = nowUtc,
                    CreatedBy = safeActor
                };
                context.SupplierTransactions.Add(reversal);

                AddAudit(context, "Update", "SupplierTransaction", original.Id.ToString(),
                    $"Tedarikçi cari hareketi storno edildi (#{original.Id}, Tutar: {amount:N2}): {trimmedReason}", safeActor);
                await context.SaveChangesAsync(cancellationToken);
                await CommitAsync(transaction, cancellationToken);
                return Result.Success(reversal.Id);
            }
            catch (Exception ex)
            {
                await RollbackAsync(transaction, cancellationToken);
                return Result.Failure<long>($"Storno işlemi tamamlanamadı: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<UpcomingSupplierDueDto>>> GetUpcomingSupplierDuesAsync(
        int daysAhead = 14,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var nowUtc = DateTime.UtcNow;
        var horizonUtc = nowUtc.AddDays(Math.Clamp(daysAhead, 1, 180));
        var limit = Math.Clamp(take, 1, 200);

        var rows = await context.SupplierTransactions.AsNoTracking()
            .Where(t => !t.IsReversed &&
                        t.Type == SupplierTransactionType.Debt &&
                        t.DueDateUtc.HasValue &&
                        t.DueDateUtc.Value <= horizonUtc &&
                        t.Supplier.Balance > 0)
            .OrderBy(t => t.DueDateUtc)
            .Take(limit)
            .Select(t => new UpcomingSupplierDueDto(
                t.SupplierId,
                string.IsNullOrWhiteSpace(t.Supplier.CompanyName) ? t.Supplier.Name : t.Supplier.CompanyName,
                t.PurchaseOrderId,
                t.ReferenceNo,
                t.Amount,
                t.Supplier.Balance,
                t.DueDateUtc!.Value,
                t.DueDateUtc.Value < nowUtc))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<UpcomingSupplierDueDto>>(rows);
    }

    public async Task<Result<PurchaseOrderDocumentDto>> SavePurchaseOrderDocumentAsync(
        SavePurchaseOrderDocumentCommand command,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ApprovePurchase);
        if (auth.IsFailure) return Result.Failure<PurchaseOrderDocumentDto>(auth.Error);
        if (command.PurchaseOrderId <= 0 || string.IsNullOrWhiteSpace(command.FileName) || string.IsNullOrWhiteSpace(command.RelativePath))
            return Result.Failure<PurchaseOrderDocumentDto>("Sipariş ve dosya bilgisi gereklidir.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var exists = await context.PurchaseOrders.AsNoTracking().AnyAsync(o => o.Id == command.PurchaseOrderId, cancellationToken);
        if (!exists) return Result.Failure<PurchaseOrderDocumentDto>("Satın alma siparişi bulunamadı.");

        var doc = new PurchaseOrderDocument
        {
            PurchaseOrderId = command.PurchaseOrderId,
            PurchaseOrderReceiptId = command.PurchaseOrderReceiptId,
            FileName = command.FileName.Trim(),
            RelativePath = command.RelativePath.Trim(),
            MimeType = string.IsNullOrWhiteSpace(command.MimeType) ? "application/octet-stream" : command.MimeType.Trim(),
            SizeBytes = Math.Max(0, command.SizeBytes),
            Sha256 = command.Sha256?.Trim() ?? string.Empty,
            UploadedAtUtc = DateTime.UtcNow,
            UploadedBy = string.IsNullOrWhiteSpace(command.UploadedBy) ? "Sistem" : command.UploadedBy.Trim(),
            IsDeleted = false
        };
        context.PurchaseOrderDocuments.Add(doc);
        await context.SaveChangesAsync(cancellationToken);

        return Result.Success(new PurchaseOrderDocumentDto(
            doc.Id, doc.PurchaseOrderId, doc.PurchaseOrderReceiptId, doc.FileName,
            doc.RelativePath, doc.MimeType, doc.SizeBytes, doc.Sha256, doc.UploadedAtUtc, doc.UploadedBy));
    }

    public async Task<Result<IReadOnlyList<PurchaseOrderDocumentDto>>> GetPurchaseOrderDocumentsAsync(
        int purchaseOrderId,
        CancellationToken cancellationToken = default)
    {
        if (purchaseOrderId <= 0)
            return Result.Success<IReadOnlyList<PurchaseOrderDocumentDto>>(Array.Empty<PurchaseOrderDocumentDto>());

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var docs = await context.PurchaseOrderDocuments.AsNoTracking()
            .Where(d => d.PurchaseOrderId == purchaseOrderId && !d.IsDeleted)
            .OrderByDescending(d => d.UploadedAtUtc)
            .Take(100)
            .Select(d => new PurchaseOrderDocumentDto(
                d.Id, d.PurchaseOrderId, d.PurchaseOrderReceiptId, d.FileName,
                d.RelativePath, d.MimeType, d.SizeBytes, d.Sha256, d.UploadedAtUtc, d.UploadedBy))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<PurchaseOrderDocumentDto>>(docs);
    }

    private async Task<IReadOnlyList<WaitingRepairMatchDto>> NotifyStockReceivedAndPromoteAsync(
        int purchaseOrderId,
        int supplierId,
        IReadOnlyList<(int ProductId, int ReceivedQty, int OrderedQty)> receivedLines,
        string actor,
        CancellationToken cancellationToken)
    {
        var waitingRepairs = new List<WaitingRepairMatchDto>();
        try
        {
            var nowUtc = DateTime.UtcNow;
            var receivedProductIds = new List<int>();
            foreach (var line in receivedLines)
            {
                receivedProductIds.Add(line.ProductId);

                _eventBus?.Publish(new StockReceivedEvent(
                    PurchaseOrderId: purchaseOrderId,
                    SupplierId: supplierId,
                    ProductId: line.ProductId,
                    ReceivedQuantity: line.ReceivedQty,
                    OrderedQuantity: line.OrderedQty,
                    Actor: actor,
                    OccurredAtUtc: nowUtc));

                if (_fieldChaosService != null)
                {
                    await _fieldChaosService.PromoteReadyInstallationsOnStockReceivedAsync(
                        line.ProductId, line.ReceivedQty, actor, cancellationToken);
                }
            }

            // 0-LLM Parça Geldi -> WaitingForParts Tamir Köprüsü (tek AsNoTracking SQL sorgusu)
            if (receivedProductIds.Count > 0)
            {
                await using var readCtx = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
                var matchedRows = await readCtx.ServiceJobItems.AsNoTracking()
                    .Where(item => item.ServiceJobId.HasValue &&
                                   item.ProductId.HasValue &&
                                   receivedProductIds.Contains(item.ProductId.Value) &&
                                   item.ServiceJob != null &&
                                   !item.ServiceJob.IsDeleted &&
                                   (item.ServiceJob.RepairStatus == RepairStatus.WaitingForParts ||
                                    item.ServiceJob.Status == JobStatus.WaitingForParts))
                    .Select(item => new
                    {
                        JobId = item.ServiceJobId!.Value,
                        CustomerName = item.ServiceJob!.Customer != null
                            ? (string.IsNullOrWhiteSpace(item.ServiceJob.Customer.FullName)
                                ? item.ServiceJob.Customer.CompanyName
                                : item.ServiceJob.Customer.FullName)
                            : $"Müşteri #{item.ServiceJob.CustomerId}",
                        DeviceBrand = item.ServiceJob.DeviceBrand ?? string.Empty,
                        DeviceModel = item.ServiceJob.DeviceModel ?? string.Empty,
                        Title = item.ServiceJob.Title,
                        ProductName = item.Product != null ? item.Product.ProductName : $"Ürün #{item.ProductId}"
                    })
                    .Take(50)
                    .ToListAsync(cancellationToken);

                var waitingJobIds = matchedRows.Select(r => r.JobId).Distinct().ToList();
                var allReadyByJob = new Dictionary<int, bool>();
                if (waitingJobIds.Count > 0)
                {
                    var allJobItems = await readCtx.ServiceJobItems.AsNoTracking()
                        .Where(i => i.ServiceJobId.HasValue && waitingJobIds.Contains(i.ServiceJobId.Value) && i.ProductId.HasValue && i.QuantityUsed > 0)
                        .Select(i => new { JobId = i.ServiceJobId!.Value, ProductId = i.ProductId!.Value, Quantity = i.QuantityUsed })
                        .ToListAsync(cancellationToken);

                    var checkProductIds = allJobItems.Select(x => x.ProductId).Distinct().ToList();
                    var physByProd = checkProductIds.Count > 0
                        ? await readCtx.Inventories.AsNoTracking()
                            .Where(inv => inv.ProductId.HasValue && checkProductIds.Contains(inv.ProductId.Value))
                            .GroupBy(inv => inv.ProductId!.Value)
                            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken)
                        : new Dictionary<int, int>();

                    var resByProd = checkProductIds.Count > 0
                        ? await readCtx.StockReservations.AsNoTracking()
                            .Where(r => r.IsActive && checkProductIds.Contains(r.ProductId) && (!r.ExpiresAt.HasValue || r.ExpiresAt.Value > nowUtc))
                            .GroupBy(r => r.ProductId)
                            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                            .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken)
                        : new Dictionary<int, int>();

                    foreach (var jid in waitingJobIds)
                    {
                        var jobReqs = allJobItems.Where(x => x.JobId == jid)
                            .GroupBy(x => x.ProductId)
                            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) });
                        allReadyByJob[jid] = jobReqs.All(req =>
                            Math.Max(0, physByProd.GetValueOrDefault(req.ProductId, 0) - resByProd.GetValueOrDefault(req.ProductId, 0)) >= req.Qty);
                    }
                }

                waitingRepairs = matchedRows
                    .GroupBy(r => r.JobId)
                    .Select(g =>
                    {
                        var first = g.First();
                        var device = string.Join(" ", new[] { first.DeviceBrand, first.DeviceModel }.Where(s => !string.IsNullOrWhiteSpace(s)));
                        if (string.IsNullOrWhiteSpace(device)) device = first.Title;
                        return new WaitingRepairMatchDto(
                            JobId: g.Key,
                            JobCode: $"SR-{g.Key:D5}",
                            CustomerName: first.CustomerName ?? "Müşteri Yok",
                            DeviceSummary: device,
                            MatchedProductNames: g.Select(x => x.ProductName).Distinct().ToList(),
                            AllRequiredPartsAvailable: allReadyByJob.GetValueOrDefault(g.Key, false));
                    })
                    .ToList();
            }

            _eventBus?.Publish(new DataScopeChangedEvent(["Purchasing", "ServiceJobs", "Notifications"], purchaseOrderId, actor, nowUtc));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError($"StockReceivedEvent yayını veya WaitingForParts köprüsü sırasında hata oluştu. PO={purchaseOrderId}: {ex}");
        }
        return waitingRepairs;
    }

    // @anchor: wf1a-w02-promote-waiting-job
    public async Task<Result> PromoteWaitingJobToReadyAsync(
        int serviceJobId,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ManageServiceJobs);
        if (auth.IsFailure) return Result.Failure(auth.Error);
        if (serviceJobId <= 0) return Result.Failure("Geçerli bir iş emri seçilmelidir.");

        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var job = await context.ServiceJobs.SingleOrDefaultAsync(j => j.Id == serviceJobId && !j.IsDeleted, cancellationToken);
        if (job is null) return Result.Failure("İş emri bulunamadı.");
        if (job.Status != JobStatus.WaitingForParts && job.RepairStatus != RepairStatus.WaitingForParts)
            return Result.Failure("Bu iş emri 'Parça Bekliyor' durumunda değil.");

        var required = await context.ServiceJobItems.AsNoTracking()
            .Where(i => i.ServiceJobId == serviceJobId && i.ProductId.HasValue && i.QuantityUsed > 0)
            .GroupBy(i => i.ProductId!.Value)
            .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.QuantityUsed) })
            .ToListAsync(cancellationToken);

        if (required.Count > 0)
        {
            var prodIds = required.Select(r => r.ProductId).ToList();
            var physByProd = await context.Inventories.AsNoTracking()
                .Where(inv => inv.ProductId.HasValue && prodIds.Contains(inv.ProductId.Value))
                .GroupBy(inv => inv.ProductId!.Value)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

            var jobRefId = serviceJobId.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var otherResByProd = await context.StockReservations.AsNoTracking()
                .Where(r => r.IsActive
                            && prodIds.Contains(r.ProductId)
                            && (!r.ExpiresAt.HasValue || r.ExpiresAt.Value > nowUtc)
                            && !(r.ReferenceType == "ServiceJob" && r.ReferenceId == jobRefId))
                .GroupBy(r => r.ProductId)
                .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

            foreach (var req in required)
            {
                var available = Math.Max(0, physByProd.GetValueOrDefault(req.ProductId, 0) - otherResByProd.GetValueOrDefault(req.ProductId, 0));
                if (available < req.Qty)
                    return Result.Failure($"Ürün #{req.ProductId} için stok hâlâ eksik (Mevcut: {available}, Gerekli: {req.Qty}).");
            }
        }

        if (job.Status == JobStatus.WaitingForParts) job.Status = JobStatus.InProgress;
        if (job.RepairStatus == RepairStatus.WaitingForParts) job.RepairStatus = RepairStatus.InRepair;

        AddAudit(context, "Update", "ServiceJob", serviceJobId.ToString(),
            "Mal kabul sonrası tüm parçalar tamamlandığı için iş emri devam/hazır durumuna alındı.", actor);
        await context.SaveChangesAsync(cancellationToken);

        _eventBus?.Publish(new DataScopeChangedEvent(["ServiceJobs", "Notifications"], serviceJobId, actor, nowUtc));
        return Result.Success();
    }

    // @anchor: wf2a-w03-bulk-sale-price-update
    public async Task<Result<int>> ApplyBulkSalePriceUpdatesAsync(
        IReadOnlyList<SalePriceUpdateItem> updates,
        string actorName,
        CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ViewCosts);
        if (auth.IsFailure) return Result.Failure<int>(auth.Error);
        if (updates is null || updates.Count == 0)
            return Result.Success(0);

        var actor = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim();
        var nowUtc = DateTime.UtcNow;

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
            try
            {
                var ids = updates.Select(u => u.ProductId).Distinct().ToList();
                var products = await context.Products.Where(p => ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
                var changed = 0;

                foreach (var upd in updates)
                {
                    if (upd.NewSalePrice <= 0m || !products.TryGetValue(upd.ProductId, out var product))
                        continue;

                    var oldPrice = product.SalePrice;
                    product.SalePrice = FinancialCalculator.RoundMoney(upd.NewSalePrice);
                    if (upd.NewMinMarginPercent.HasValue && upd.NewMinMarginPercent.Value >= 0m && upd.NewMinMarginPercent.Value < 100m)
                        product.MinMarginPercent = Math.Round(upd.NewMinMarginPercent.Value, 2, MidpointRounding.ToEven);

                    AddAudit(context, "Update", "Product", product.Id.ToString(),
                        $"Maliyet koruma ile satış fiyatı güncellendi: {oldPrice:N2} -> {product.SalePrice:N2}", actor);
                    changed++;
                }

                await context.SaveChangesAsync(cancellationToken);
                await CommitAsync(transaction, cancellationToken);

                if (changed > 0)
                    _eventBus?.Publish(new DataScopeChangedEvent(["Products", "Purchasing"], null, actor, nowUtc));

                return Result.Success(changed);
            }
            catch (Exception ex)
            {
                await RollbackAsync(transaction, cancellationToken);
                return Result.Failure<int>($"Satış fiyatları güncellenemedi: {ex.Message}");
            }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<Result> CancelPurchaseAsync(CancelPurchaseCommand command, CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ProcessReturns);
        if (auth.IsFailure) return Result.Failure(auth.Error);
        if (string.IsNullOrWhiteSpace(command.Reason)) return Result.Failure("İptal nedeni zorunludur.");
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await context.PurchaseOrders.FindAsync([command.PurchaseOrderId], cancellationToken);
        if (order is null) return Result.Failure("Satın alma bulunamadı.");
        if (order.Status is not (PurchaseStatus.Pending or PurchaseStatus.Ordered))
            return Result.Failure("Yalnız bekleyen veya sipariş edilmiş kayıt iptal edilebilir; teslim alınan kayıt için iade oluşturun.");
        order.Status = PurchaseStatus.Cancelled;
        order.Notes = string.Join(Environment.NewLine, new[] { order.Notes, $"İptal: {command.Reason.Trim()} ({command.CancelledBy})" }.Where(item => !string.IsNullOrWhiteSpace(item)));
        AddAudit(context, "Update", "PurchaseOrder", order.Id.ToString(), $"Satın alma iptal edildi: {command.Reason.Trim()}", command.CancelledBy);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<ReturnablePurchaseDto>> GetReturnablePurchaseAsync(int purchaseOrderId, CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ProcessReturns);
        if (auth.IsFailure) return Result.Failure<ReturnablePurchaseDto>(auth.Error);
        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var order = await context.PurchaseOrders.AsNoTracking().Include(item => item.Items).Include(item => item.Payments)
            .SingleOrDefaultAsync(item => item.Id == purchaseOrderId, cancellationToken);
        if (order is null) return Result.Failure<ReturnablePurchaseDto>("Satın alma bulunamadı.");
        if (order.Status is not (PurchaseStatus.Received or PurchaseStatus.PartiallyReceived or PurchaseStatus.Completed or PurchaseStatus.PartiallyReturned)) return Result.Failure<ReturnablePurchaseDto>("Satın alma iade edilebilir durumda değil.");
        var returned = await context.PurchaseReturnItems.AsNoTracking().Where(item => item.PurchaseReturn.PurchaseOrderId == purchaseOrderId).ToListAsync(cancellationToken);
        var returns = await context.PurchaseReturns.AsNoTracking().Where(item => item.PurchaseOrderId == purchaseOrderId).ToListAsync(cancellationToken);
        var lines = order.Items.Where(item => item.ProductId.HasValue).Select(item =>
        {
            var returnedQty = returned.Where(value => value.PurchaseOrderItemId == item.Id).Sum(value => value.Quantity);
            var returnedAmount = returned.Where(value => value.PurchaseOrderItemId == item.Id).Sum(value => value.LineTotal);
            return new ReturnablePurchaseLineDto(item.Id, item.ProductId!.Value, item.ProductName, item.Quantity, returnedQty, item.Quantity - returnedQty, item.LineTotal - returnedAmount);
        }).ToList();
        var externalOriginal = order.Payments.Where(item => item.PaymentMethod != PaymentMethod.OnAccount).Sum(item => item.Amount);
        var externalReturned = returns.Where(item => item.SettlementMethod != PaymentMethod.OnAccount).Sum(item => item.TotalAmount);
        return Result.Success(new ReturnablePurchaseDto(order.Id, order.InvoiceNumber, order.WarehouseId, Math.Max(0, externalOriginal - externalReturned), order.Payments.Count == 0, lines));
    }

    public async Task<Result<ReturnTransactionResult>> ReturnPurchaseAsync(ReturnPurchaseCommand command, CancellationToken cancellationToken = default)
    {
        var auth = _authorization.Authorize(ApplicationPermission.ProcessReturns);
        if (auth.IsFailure) return Result.Failure<ReturnTransactionResult>(auth.Error);
        if (!Guid.TryParse(command.IdempotencyKey, out _)) return Result.Failure<ReturnTransactionResult>("Geçerli iade işlem anahtarı gereklidir.");
        if (string.IsNullOrWhiteSpace(command.Reason) || command.Lines.Count == 0 || command.Lines.Any(item => item.Quantity <= 0) ||
            command.Lines.GroupBy(item => item.PurchaseOrderItemId).Any(group => group.Count() > 1))
            return Result.Failure<ReturnTransactionResult>("İade nedeni ve geçerli kalemler zorunludur.");

        await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);
        var existing = await context.PurchaseReturns.AsNoTracking().SingleOrDefaultAsync(item => item.IdempotencyKey == command.IdempotencyKey, cancellationToken);
        if (existing is not null) return Result.Success(new ReturnTransactionResult(existing.Id, existing.ReturnNumber, existing.TotalAmount, true));
        return await context.ExecuteInTransactionAsync(async transaction =>
        {
        try
        {
            var order = await context.PurchaseOrders.Include(item => item.Items).Include(item => item.Payments).Include(item => item.Supplier)
                .SingleOrDefaultAsync(item => item.Id == command.PurchaseOrderId, cancellationToken);
            if (order is null) return await FailAsync<ReturnTransactionResult>(transaction, "Satın alma bulunamadı.", cancellationToken);
            if (order.Status is not (PurchaseStatus.Received or PurchaseStatus.PartiallyReceived or PurchaseStatus.Completed or PurchaseStatus.PartiallyReturned))
                return await FailAsync<ReturnTransactionResult>(transaction, "Satın alma iade edilebilir durumda değil.", cancellationToken);
            if (order.Payments.Count == 0 && !command.LegacySettlementOverride)
                return await FailAsync<ReturnTransactionResult>(transaction, "Eski satın alma için ödeme yöntemi yönetici onayıyla belirtilmelidir.", cancellationToken);

            var priorItems = await context.PurchaseReturnItems.Where(item => item.PurchaseReturn.PurchaseOrderId == order.Id).ToListAsync(cancellationToken);
            var priorReturns = await context.PurchaseReturns.Where(item => item.PurchaseOrderId == order.Id).ToListAsync(cancellationToken);
            var originals = order.Items.ToDictionary(item => item.Id);
            var purchaseReturn = new PurchaseReturn
            {
                PurchaseOrderId = order.Id,
                ReturnNumber = CreateNumber("PRET"),
                IdempotencyKey = command.IdempotencyKey,
                Date = DateTime.UtcNow,
                Reason = command.Reason.Trim(),
                Notes = command.Notes?.Trim(),
                SettlementMethod = command.SettlementMethod,
                SettlementReference = command.SettlementReference?.Trim() ?? string.Empty,
                LegacySettlementOverride = command.LegacySettlementOverride,
                CreatedBy = command.CreatedBy
            };

            foreach (var input in command.Lines)
            {
                if (!originals.TryGetValue(input.PurchaseOrderItemId, out var original) || original.ProductId is null)
                    return await FailAsync<ReturnTransactionResult>(transaction, "Satın alma kalemi bulunamadı.", cancellationToken);
                var previous = priorItems.Where(item => item.PurchaseOrderItemId == original.Id).ToList();
                var returnedQuantity = previous.Sum(item => item.Quantity);
                var remaining = original.Quantity - returnedQuantity;
                if (input.Quantity > remaining) return await FailAsync<ReturnTransactionResult>(transaction, $"'{original.ProductName}' için kalan iade miktarı {remaining}.", cancellationToken);
                var inventory = await context.Inventories.SingleOrDefaultAsync(item => item.ProductId == original.ProductId && item.WarehouseId == input.SourceWarehouseId, cancellationToken);
                if (inventory is null || inventory.Quantity < input.Quantity)
                    return await FailAsync<ReturnTransactionResult>(transaction, $"'{original.ProductName}' için kaynak depoda yeterli stok yok.", cancellationToken);
                var isFinal = input.Quantity == remaining;
                var amount = isFinal ? original.LineTotal - previous.Sum(item => item.LineTotal) : Math.Round(original.LineTotal * input.Quantity / original.Quantity, 2, MidpointRounding.AwayFromZero);
                inventory.Quantity -= input.Quantity;
                if (inventory.Quantity == 0) inventory.AverageCost = 0;
                else inventory.AverageCost = Math.Max(0, ((inventory.Quantity + input.Quantity) * inventory.AverageCost - input.Quantity * original.UnitPrice) / inventory.Quantity);
                var product = await context.Products.FindAsync([original.ProductId.Value], cancellationToken);
                if (product is not null)
                {
                    var oldTotalQuantity = product.TotalStockQuantity;
                    var newTotalQuantity = Math.Max(0, oldTotalQuantity - input.Quantity);
                    product.AverageCost = newTotalQuantity == 0
                        ? 0
                        : Math.Max(0, ((oldTotalQuantity * product.AverageCost) - (input.Quantity * original.UnitPrice)) / newTotalQuantity);
                    product.TotalStockQuantity = newTotalQuantity;
                }
                purchaseReturn.Items.Add(new PurchaseReturnItem
                {
                    PurchaseOrderItemId = original.Id,
                    ProductId = original.ProductId.Value,
                    SourceWarehouseId = input.SourceWarehouseId,
                    Quantity = input.Quantity,
                    UnitCost = original.UnitPrice,
                    LineTotal = amount
                });
                purchaseReturn.TotalAmount += amount;
            }

            var knownExternal = order.Payments.Where(item => item.PaymentMethod != PaymentMethod.OnAccount).Sum(item => item.Amount);
            var returnedExternal = priorReturns.Where(item => item.SettlementMethod != PaymentMethod.OnAccount).Sum(item => item.TotalAmount);
            if (command.SettlementMethod != PaymentMethod.OnAccount && order.Payments.Count > 0 && purchaseReturn.TotalAmount > knownExternal - returnedExternal)
                return await FailAsync<ReturnTransactionResult>(transaction, "Dış ödeme iadesi kalan ödenmiş tutarı aşamaz; kalan kısmı cari mahsup edin.", cancellationToken);

            context.PurchaseReturns.Add(purchaseReturn);
            await context.SaveChangesAsync(cancellationToken);
            foreach (var item in purchaseReturn.Items)
            {
                context.StockTransactions.Add(new StockTransaction
                {
                    Date = DateTime.UtcNow,
                    ProductId = item.ProductId,
                    SourceWarehouseId = item.SourceWarehouseId,
                    Quantity = item.Quantity,
                    UnitCost = item.UnitCost,
                    TransactionType = StockTransactionType.ReturnToSupplier,
                    Description = $"Tedarikçi İadesi {purchaseReturn.ReturnNumber}",
                    ReferenceId = purchaseReturn.ReturnNumber,
                    PurchaseOrderId = order.Id,
                    PurchaseReturnId = purchaseReturn.Id,
                    UserId = command.CreatedBy
                });
            }

            if (command.SettlementMethod == PaymentMethod.OnAccount)
            {
                order.Supplier.Balance -= purchaseReturn.TotalAmount;
            }
            else
            {
                context.CashTransactions.Add(new CashTransaction
                {
                    TransactionType = FinancialTransactionPolicy.ToIncomeType(command.SettlementMethod),
                    PaymentMethod = command.SettlementMethod,
                    Amount = purchaseReturn.TotalAmount,
                    Date = DateTime.UtcNow,
                    Description = $"Tedarikçi İadesi {purchaseReturn.ReturnNumber}",
                    Category = "Satın Alma İadesi",
                    ReferenceNumber = purchaseReturn.SettlementReference,
                    PurchaseReturnId = purchaseReturn.Id,
                    CreatedBy = command.CreatedBy,
                    CreatedAt = DateTime.UtcNow
                });
            }

            var allReturned = priorItems.Sum(item => item.Quantity) + purchaseReturn.Items.Sum(item => item.Quantity) == order.Items.Sum(item => item.Quantity);
            order.Status = allReturned ? PurchaseStatus.Returned : PurchaseStatus.PartiallyReturned;
            AddAudit(context, "Create", "PurchaseReturn", purchaseReturn.Id.ToString(), $"Tedarikçi iadesi: {purchaseReturn.ReturnNumber}, {purchaseReturn.TotalAmount:N2} ₺", command.CreatedBy);
            await context.SaveChangesAsync(cancellationToken);
            await CommitAsync(transaction, cancellationToken);
            return Result.Success(new ReturnTransactionResult(purchaseReturn.Id, purchaseReturn.ReturnNumber, purchaseReturn.TotalAmount, false));
        }
        catch (DbUpdateConcurrencyException)
        {
            await RollbackAsync(transaction, cancellationToken);
            return Result.Failure<ReturnTransactionResult>("Eşzamanlı işlem çakışması tespit edildi. Lütfen stokları kontrol ederek tekrar deneyiniz.");
        }
        catch (Exception exception)
        {
            await RollbackAsync(transaction, cancellationToken);
            return Result.Failure<ReturnTransactionResult>($"Tedarikçi iadesi tamamlanamadı: {exception.Message}");
        }
        }, IsolationLevel.Serializable, cancellationToken);
    }

    private static async Task<string?> ApplyReceiptAsync(
        AppDbContext context,
        PurchaseOrder order,
        int warehouseId,
        IReadOnlyCollection<PaymentAllocationInput> settlements,
        string createdBy,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (order.Status is PurchaseStatus.Received or PurchaseStatus.Completed or PurchaseStatus.PartiallyReturned or PurchaseStatus.Returned) return "Bu satın alma daha önce teslim alınmış.";
        if (order.Status == PurchaseStatus.Cancelled) return "İptal edilmiş satın alma teslim alınamaz.";
        if (order.Items.Count == 0) return "Satın alma kalemi bulunamadı.";
        if (settlements.Count == 0 || settlements.Any(item => item.Amount <= 0) || settlements.Sum(item => item.Amount) != order.TotalAmount)
            return "Ödeme dağılımı satın alma toplamına eşit olmalıdır.";
        var warehouse = await context.Warehouses.SingleOrDefaultAsync(item => item.Id == warehouseId && item.IsActive && !item.IsQuarantine, cancellationToken);
        if (warehouse is null) return "Geçerli teslim deposu bulunamadı.";

        var supplier = await context.Suppliers.FindAsync([order.SupplierId], cancellationToken);
        if (supplier is null) return "Tedarikçi bulunamadı.";
        foreach (var item in order.Items)
        {
            if (item.ProductId is null) return $"'{item.ProductName}' için ürün bağlantısı eksik.";
            var inventory = await context.Inventories.SingleOrDefaultAsync(value => value.ProductId == item.ProductId && value.WarehouseId == warehouseId, cancellationToken);
            if (inventory is null)
            {
                inventory = new Inventory { ProductId = item.ProductId, WarehouseId = warehouseId, Quantity = 0, AverageCost = 0 };
                context.Inventories.Add(inventory);
            }
            var oldQuantity = inventory.Quantity;
            inventory.Quantity += item.Quantity;
            inventory.AverageCost = oldQuantity > 0 && inventory.Quantity > 0
                ? FinancialCalculator.RoundMoney(((oldQuantity * inventory.AverageCost) + (item.Quantity * item.UnitPrice)) / inventory.Quantity)
                : FinancialCalculator.RoundMoney(item.UnitPrice);
            var product = await context.Products.FindAsync([item.ProductId.Value], cancellationToken);
            if (product is null) return $"Ürün bulunamadı: #{item.ProductId}.";
            var oldTotalQuantity = product.TotalStockQuantity;
            product.TotalStockQuantity += item.Quantity;
            product.AverageCost = oldTotalQuantity > 0 && product.TotalStockQuantity > 0
                ? FinancialCalculator.RoundMoney(((oldTotalQuantity * product.AverageCost) + (item.Quantity * item.UnitPrice)) / product.TotalStockQuantity)
                : FinancialCalculator.RoundMoney(item.UnitPrice);
            product.PurchasePrice = item.UnitPrice;
            item.ReceivedQuantity = item.Quantity;
            context.StockTransactions.Add(new StockTransaction
            {
                Date = DateTime.UtcNow,
                ProductId = item.ProductId,
                TargetWarehouseId = warehouseId,
                Quantity = item.Quantity,
                UnitCost = item.UnitPrice,
                TransactionType = StockTransactionType.Purchase,
                Description = $"Satın Alma {order.InvoiceNumber}",
                ReferenceId = order.InvoiceNumber,
                PurchaseOrderId = order.Id,
                UserId = createdBy
            });

            await UpsertSupplierProductOnReceiptAsync(context, supplier.Id, item.ProductId.Value, item.UnitPrice, DateTime.UtcNow, cancellationToken);
        }

        foreach (var settlement in settlements)
        {
            order.Payments.Add(new PurchaseOrderPayment { PaymentMethod = settlement.PaymentMethod, Amount = settlement.Amount, Reference = settlement.Reference?.Trim() ?? string.Empty });
            if (settlement.PaymentMethod == PaymentMethod.OnAccount) supplier.Balance += settlement.Amount;
            else
            {
                context.CashTransactions.Add(new CashTransaction
                {
                    TransactionType = FinancialTransactionPolicy.ToExpenseType(settlement.PaymentMethod),
                    PaymentMethod = settlement.PaymentMethod,
                    Amount = settlement.Amount,
                    Date = DateTime.UtcNow,
                    Description = $"Satın Alma {order.InvoiceNumber}",
                    Category = "Satın Alma",
                    ReferenceNumber = settlement.Reference?.Trim() ?? string.Empty,
                    CreatedBy = createdBy,
                    CreatedAt = DateTime.UtcNow
                });
            }
        }
        order.WarehouseId = warehouseId;
        order.Status = PurchaseStatus.Received;
        order.ReceiptIdempotencyKey = idempotencyKey;
        return null;
    }

    private static async Task UpsertSupplierProductOnReceiptAsync(
        AppDbContext context,
        int supplierId,
        int productId,
        decimal unitCost,
        DateTime receiptDateUtc,
        CancellationToken cancellationToken)
    {
        var existing = await context.SupplierProducts
            .SingleOrDefaultAsync(sp => sp.SupplierId == supplierId && sp.ProductId == productId, cancellationToken);
        var roundedCost = FinancialCalculator.RoundMoney(Math.Max(0m, unitCost));
        if (existing != null)
        {
            // YALNIZCA son alış fiyatı ve tarih güncellenir; SKU/termin/MOQ/tercihli ASLA ezilmez
            existing.LastUnitCost = roundedCost;
            existing.LastPurchasedAtUtc = receiptDateUtc;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }
        else
        {
            context.SupplierProducts.Add(new SupplierProduct
            {
                SupplierId = supplierId,
                ProductId = productId,
                LastUnitCost = roundedCost,
                Currency = "TRY",
                LeadTimeDays = 3,
                MinOrderQty = 1,
                LastPurchasedAtUtc = receiptDateUtc,
                UpdatedAtUtc = DateTime.UtcNow
            });
        }
    }

    private static DateTime EnsureUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };

    private static decimal CalculateLineTotal(decimal unitPrice, int quantity, decimal discount, decimal taxRate)
    {
        var afterDiscount = unitPrice * quantity - discount;
        return Math.Round(afterDiscount + (afterDiscount * taxRate / 100m), 2, MidpointRounding.ToEven);
    }

    private static string CreateNumber(string prefix) => $"{prefix}-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}"[..48];
    private static void AddAudit(AppDbContext context, string action, string entity, string recordId, string description, string username) =>
        context.ActivityLogs.Add(new ActivityLog { Action = action, ActionType = action, EntityName = entity, RecordId = recordId, ReferenceId = recordId, Description = description, Username = username, Timestamp = DateTime.UtcNow, UserAgent = "WPF Client" });
    private static Task CommitAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken) => transaction?.CommitAsync(cancellationToken) ?? Task.CompletedTask;
    private static Task RollbackAsync(IDbContextTransaction? transaction, CancellationToken cancellationToken) => transaction?.RollbackAsync(cancellationToken) ?? Task.CompletedTask;
    private static async Task<Result<T>> FailAsync<T>(IDbContextTransaction? transaction, string error, CancellationToken cancellationToken)
    {
        await RollbackAsync(transaction, cancellationToken);
        return Result.Failure<T>(error);
    }
}
