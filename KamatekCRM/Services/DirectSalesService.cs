using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using KamatekCrm.ViewModels;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services;

/// <summary>
/// Mevcut POS ViewModel sözleşmesini yeni Application işlem servisine uyarlayan geçiş adaptörü.
/// İş kuralı ve transaction yönetimi bu sınıfta bulunmaz.
/// </summary>
public sealed class DirectSalesService : IDirectSalesService
{
    private readonly IRetailTransactionService _transactions;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public DirectSalesService(
        IRetailTransactionService transactions,
        IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _transactions = transactions;
        _dbContextFactory = dbContextFactory;
    }

    public async Task<SalesOrder> ProcessSaleAsync(
        int? customerId,
        string customerName,
        int warehouseId,
        IEnumerable<PosCartItem> cartItems,
        IEnumerable<PosPaymentEntry> payments,
        string? notes,
        string? currentUserName,
        string idempotencyKey,
        bool holdInStoreAsCustody = false,
        int? sourceStandardQuoteId = null,
        Guid? quoteConversionIdempotencyKey = null)
    {
        var command = new CompleteSaleCommand(
            customerId,
            customerName,
            warehouseId,
            cartItems.Select(item => new TransactionLineInput(
                item.ProductId,
                item.ProductName,
                item.Quantity,
                item.UnitPrice,
                item.DiscountAmount,
                item.TaxRate,
                item.LineTotal)).ToList(),
            payments.Select(item => new PaymentAllocationInput(item.PaymentMethod, item.Amount, item.Reference)).ToList(),
            notes,
            currentUserName ?? "Kasiyer",
            idempotencyKey,
            DeferPhysicalStockDeduction: holdInStoreAsCustody,
            CreateCustomerCustodyReservations: holdInStoreAsCustody,
            SourceStandardQuoteId: sourceStandardQuoteId,
            QuoteConversionIdempotencyKey: quoteConversionIdempotencyKey);

        var result = await _transactions.CompleteSaleAsync(command);
        if (result.IsFailure || result.Value is null)
        {
            if (result.Error.Contains("yetki", StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException(result.Error);
            throw new InvalidOperationException(result.Error);
        }

        await using var context = await _dbContextFactory.CreateDbContextAsync();
        return await context.SalesOrders.AsNoTracking()
            .Include(order => order.Items)
            .Include(order => order.Payments)
            .Include(order => order.Warehouse)
            .Include(order => order.Customer)
            .SingleAsync(order => order.Id == result.Value.SalesOrderId);
    }

    public async Task<SalesOrder?> GetSalesOrderForReceiptAsync(int salesOrderId)
    {
        if (salesOrderId <= 0) return null;
        await using var context = await _dbContextFactory.CreateDbContextAsync();
        return await context.SalesOrders.AsNoTracking()
            .Include(order => order.Items)
            .Include(order => order.Payments)
            .Include(order => order.Warehouse)
            .Include(order => order.Customer)
            .FirstOrDefaultAsync(order => order.Id == salesOrderId);
    }

    public async Task<SalesReturn?> GetSalesReturnForReceiptAsync(int salesReturnId)
    {
        if (salesReturnId <= 0) return null;
        await using var context = await _dbContextFactory.CreateDbContextAsync();
        return await context.SalesReturns.AsNoTracking()
            .Include(r => r.Items)
                .ThenInclude(i => i.SalesOrderItem)
            .Include(r => r.Payments)
            .Include(r => r.SalesOrder)
                .ThenInclude(o => o.Items)
            .FirstOrDefaultAsync(r => r.Id == salesReturnId);
    }
}
