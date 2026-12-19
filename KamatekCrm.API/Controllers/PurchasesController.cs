using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class PurchasesController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ILogger<PurchasesController> _logger;

        public PurchasesController(AppDbContext context, ILogger<PurchasesController> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>Satınalma siparişleri</summary>
        [HttpGet("orders")]
        public async Task<IActionResult> GetPurchaseOrders(
            [FromQuery] int? supplierId,
            [FromQuery] PurchaseStatus? status,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var query = _context.PurchaseOrders
                .Include(po => po.Supplier)
                .Include(po => po.Items)
                .AsQueryable();

            if (supplierId.HasValue) query = query.Where(po => po.SupplierId == supplierId.Value);
            if (status.HasValue) query = query.Where(po => po.Status == status.Value);

            var total = await query.CountAsync();
            var orders = await query
                .OrderByDescending(po => po.Date)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pagination = new PaginationMeta { Page = page, PageSize = pageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(orders, pagination));
        }

        [HttpGet("orders/{id}")]
        public async Task<IActionResult> GetPurchaseOrder(int id)
        {
            var order = await _context.PurchaseOrders
                .Include(po => po.Supplier)
                .Include(po => po.Items)
                .FirstOrDefaultAsync(po => po.Id == id);
            if (order == null) return NotFound();
            return Ok(ApiResponse<PurchaseOrder>.Ok(order));
        }

        /// <summary>Satın alma sipariş özeti (WPF birincil kaynak — kısmi teslimat ve vade dahil)</summary>
        [HttpGet("orders/summary")]
        public async Task<IActionResult> GetOrderSummaries(
            [FromQuery] int? supplierId,
            [FromQuery] KamatekCrm.Shared.Enums.PurchaseStatus? status,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var safePage = Math.Max(1, page);
            var safePageSize = Math.Clamp(pageSize, 1, 100);
            var query = _context.PurchaseOrders.AsNoTracking()
                .Include(po => po.Supplier)
                .Include(po => po.Items)
                .Include(po => po.Receipts)
                .Include(po => po.Payments)
                .AsQueryable();

            if (supplierId.HasValue) query = query.Where(po => po.SupplierId == supplierId.Value);
            if (status.HasValue) query = query.Where(po => po.Status == status.Value);

            var total = await query.CountAsync();
            var orders = await query
                .OrderByDescending(po => po.OrderDate)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(po => new
                {
                    po.Id,
                    po.InvoiceNumber,
                    po.WaybillNumber,
                    po.OrderDate,
                    po.PaymentDueDateUtc,
                    Status = po.Status.ToString(),
                    po.TotalAmount,
                    PaidAmount = po.Payments.Where(p => p.PaymentMethod != KamatekCrm.Shared.Enums.PaymentMethod.OnAccount).Sum(p => p.Amount),
                    SupplierId = po.SupplierId,
                    SupplierName = string.IsNullOrWhiteSpace(po.Supplier.CompanyName) ? po.Supplier.Name : po.Supplier.CompanyName,
                    ItemCount = po.Items.Count,
                    ReceiptCount = po.Receipts.Count
                })
                .ToListAsync();

            var pagination = new PaginationMeta { Page = safePage, PageSize = safePageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(orders, pagination));
        }

        /// <summary>Satınalma faturaları (geriye uyumlu)</summary>
        [HttpGet("invoices")]
        public async Task<IActionResult> GetInvoices(
            [FromQuery] int? supplierId,
            [FromQuery] PurchaseInvoicePaymentStatus? paymentStatus,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var query = _context.PurchaseInvoices
                .Include(pi => pi.Supplier)
                .Include(pi => pi.Lines)
                .AsQueryable();

            if (supplierId.HasValue) query = query.Where(pi => pi.SupplierId == supplierId.Value);
            if (paymentStatus.HasValue) query = query.Where(pi => pi.PaymentStatus == paymentStatus.Value);

            var total = await query.CountAsync();
            var invoices = await query
                .OrderByDescending(pi => pi.Date)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            var pagination = new PaginationMeta { Page = page, PageSize = pageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(invoices, pagination));
        }

        [HttpGet("invoices/{id}")]
        public async Task<IActionResult> GetInvoice(int id)
        {
            var invoice = await _context.PurchaseInvoices
                .Include(pi => pi.Supplier)
                .Include(pi => pi.Lines).ThenInclude(l => l.Product)
                .FirstOrDefaultAsync(pi => pi.Id == id);
            if (invoice == null) return NotFound();
            return Ok(ApiResponse<PurchaseInvoice>.Ok(invoice));
        }

        /// <summary>Ödeme kaydet — fatura ödeme durumunu güncelle</summary>
        [HttpPost("invoices/{id}/payment")]
        public async Task<IActionResult> RecordPayment(int id, [FromBody] PaymentRequest request)
        {
            var invoice = await _context.PurchaseInvoices.FindAsync(id);
            if (invoice == null) return NotFound();

            invoice.PaidAmount += request.Amount;
            invoice.RemainingAmount = invoice.GrandTotal - invoice.PaidAmount;

            if (invoice.RemainingAmount <= 0)
            {
                invoice.PaymentStatus = PurchaseInvoicePaymentStatus.Paid;
                invoice.RemainingAmount = 0;
            }
            else if (invoice.PaidAmount > 0)
            {
                invoice.PaymentStatus = PurchaseInvoicePaymentStatus.PartiallyPaid;
            }

            invoice.ModifiedDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();

            _logger.LogInformation("Payment recorded for Invoice #{Id}: {Amount}", id, request.Amount);
            return Ok(ApiResponse<object>.Ok(new
            {
                InvoiceId = id,
                PaidAmount = invoice.PaidAmount,
                RemainingAmount = invoice.RemainingAmount,
                PaymentStatus = invoice.PaymentStatus.ToString()
            }));
        }

        /// <summary>Tedarikçi bazlı ödeme özeti (PurchaseOrders birincil + legacy PurchaseInvoices uyumlu)</summary>
        [HttpGet("payment-summary")]
        public async Task<IActionResult> GetPaymentSummary()
        {
            var orderSummary = await _context.PurchaseOrders.AsNoTracking()
                .Where(po => po.Status != KamatekCrm.Shared.Enums.PurchaseStatus.Cancelled)
                .GroupBy(po => new { po.SupplierId, Name = string.IsNullOrWhiteSpace(po.Supplier.CompanyName) ? po.Supplier.Name : po.Supplier.CompanyName, po.Supplier.Balance })
                .Select(g => new
                {
                    Supplier = g.Key.Name,
                    TotalInvoiced = g.Sum(po => po.TotalAmount),
                    TotalPaid = g.SelectMany(po => po.Payments)
                        .Where(p => p.PaymentMethod != KamatekCrm.Shared.Enums.PaymentMethod.OnAccount)
                        .Sum(p => p.Amount),
                    TotalRemaining = g.Key.Balance,
                    InvoiceCount = g.Count(),
                    UnpaidCount = g.Count(po => po.Status != KamatekCrm.Shared.Enums.PurchaseStatus.Completed && po.Status != KamatekCrm.Shared.Enums.PurchaseStatus.Returned)
                })
                .OrderByDescending(x => x.TotalRemaining)
                .Take(200)
                .ToListAsync();

            if (orderSummary.Count > 0)
                return Ok(ApiResponse<object>.Ok(orderSummary));

            var legacySummary = await _context.PurchaseInvoices.AsNoTracking()
                .GroupBy(pi => pi.Supplier.Name)
                .Select(g => new
                {
                    Supplier = g.Key,
                    TotalInvoiced = g.Sum(pi => pi.GrandTotal),
                    TotalPaid = g.Sum(pi => pi.PaidAmount),
                    TotalRemaining = g.Sum(pi => pi.RemainingAmount),
                    InvoiceCount = g.Count(),
                    UnpaidCount = g.Count(pi => pi.PaymentStatus != PurchaseInvoicePaymentStatus.Paid)
                })
                .OrderByDescending(x => x.TotalRemaining)
                .Take(200)
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(legacySummary));
        }
    }

    public class PaymentRequest
    {
        public decimal Amount { get; set; }
        public string? Notes { get; set; }
    }
}
