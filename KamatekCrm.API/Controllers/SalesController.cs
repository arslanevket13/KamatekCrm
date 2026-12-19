using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using KamatekCrm.API.Hubs;
using KamatekCrm.ApplicationCore.DTOs.Pos;
using KamatekCrm.ApplicationCore.DTOs.Transactions;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    // @anchor: api-sales-controller-hardened
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class SalesController : ControllerBase
    {
        private const int MaxPageSize = 100;
        private const int MaxExportDays = 90;
        private const int MaxExportRows = 5000;

        private readonly AppDbContext _context;
        private readonly INotificationService _notifications;
        private readonly IRetailTransactionService _retailTransactionService;
        private readonly IPosReadService _posReadService;
        private readonly ILogger<SalesController> _logger;

        public SalesController(
            AppDbContext context,
            INotificationService notifications,
            ILogger<SalesController> logger,
            IRetailTransactionService retailTransactionService,
            IPosReadService posReadService)
        {
            _context = context;
            _notifications = notifications;
            _logger = logger;
            _retailTransactionService = retailTransactionService;
            _posReadService = posReadService;
        }

        /// <summary>Satış siparişleri (filtrelenebilir, sayfalı, pageSize <= 100)</summary>
        [HttpGet]
        public async Task<IActionResult> GetSalesOrders(
            [FromQuery] string? search,
            [FromQuery] int? customerId,
            [FromQuery] SalesOrderStatus? status,
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

            var query = _context.SalesOrders
                .Include(s => s.Customer)
                .Include(s => s.Items)
                .AsNoTracking().AsQueryable();

            if (!string.IsNullOrEmpty(search))
                query = query.Where(s => s.OrderNumber.Contains(search) || s.CustomerName.Contains(search));
            if (customerId.HasValue) query = query.Where(s => s.CustomerId == customerId.Value);
            if (status.HasValue) query = query.Where(s => s.Status == status.Value);
            if (startDate.HasValue) query = query.Where(s => s.Date >= startDate.Value);
            if (endDate.HasValue) query = query.Where(s => s.Date <= endDate.Value);

            var total = await query.CountAsync(HttpContext.RequestAborted);
            var orders = await query
                .OrderByDescending(s => s.Date)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(HttpContext.RequestAborted);

            var pagination = new PaginationMeta { Page = page, PageSize = pageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(orders, pagination));
        }

        /// <summary>Satış işleme — tek kaynak IRetailTransactionService.CompleteSaleAsync</summary>
        [HttpPost]
        public async Task<IActionResult> ProcessSale([FromBody] SaleRequest request)
        {
            if (request is null || request.Items.Count == 0)
                return BadRequest(ApiResponse.Fail("Sepet boş. Satış yapılamaz."));

            if (request.WarehouseId <= 0)
                return BadRequest(ApiResponse.Fail("Geçerli bir depo seçilmedi."));

            var lineInputs = new List<TransactionLineInput>(request.Items.Count);
            decimal totalAmount = 0m;

            foreach (var item in request.Items)
            {
                var subTotal = FinancialCalculator.RoundMoney(item.Quantity * item.UnitPrice);
                var discountAmount = item.DiscountAmount > 0m
                    ? FinancialCalculator.RoundMoney(item.DiscountAmount)
                    : FinancialCalculator.RoundMoney(subTotal * item.DiscountPercent / 100m);
                var afterDiscount = FinancialCalculator.RoundMoney(Math.Max(0m, subTotal - discountAmount));
                var taxAmount = FinancialCalculator.RoundMoney(afterDiscount * item.TaxRate / 100m);
                var lineTotal = item.LineTotal > 0m
                    ? FinancialCalculator.RoundMoney(item.LineTotal)
                    : FinancialCalculator.RoundMoney(afterDiscount + taxAmount);

                totalAmount = FinancialCalculator.RoundMoney(totalAmount + lineTotal);
                lineInputs.Add(new TransactionLineInput(
                    item.ProductId,
                    item.ProductName,
                    item.Quantity,
                    FinancialCalculator.RoundMoney(item.UnitPrice),
                    discountAmount,
                    item.TaxRate,
                    lineTotal));
            }

            var idempotencyHeader = Request.Headers["X-Idempotency-Key"].FirstOrDefault();
            var idempotencyKey = Guid.TryParse(idempotencyHeader, out var parsedKey)
                ? parsedKey.ToString()
                : Guid.NewGuid().ToString();

            var actor = !string.IsNullOrWhiteSpace(User?.Identity?.Name)
                ? User.Identity.Name
                : (!string.IsNullOrWhiteSpace(request.CreatedBy) ? request.CreatedBy : "API");

            var customerName = string.IsNullOrWhiteSpace(request.CustomerName)
                ? "Perakende Müşteri"
                : request.CustomerName.Trim();

            var command = new CompleteSaleCommand(
                request.CustomerId is > 0 ? request.CustomerId : null,
                customerName,
                request.WarehouseId,
                lineInputs,
                new[] { new PaymentAllocationInput(request.PaymentMethod, totalAmount) },
                "API Satış",
                actor,
                idempotencyKey);

            var result = await _retailTransactionService.CompleteSaleAsync(command, HttpContext.RequestAborted);
            if (result.IsFailure || result.Value is null)
            {
                return BadRequest(ApiResponse.Fail(result.Error));
            }

            return Ok(ApiResponse<SaleResult>.Ok(SaleResult.Ok(result.Value.OrderNumber, totalAmount)));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetSalesOrder(int id)
        {
            var order = await _context.SalesOrders
                .AsNoTracking()
                .Include(s => s.Customer)
                .Include(s => s.Items)
                .Include(s => s.Payments)
                .FirstOrDefaultAsync(s => s.Id == id, HttpContext.RequestAborted);

            if (order == null) return NotFound();
            return Ok(ApiResponse<SalesOrder>.Ok(order));
        }

        /// <summary>Günlük satış ve kasa özeti (SQL agregasyonlu, sıfır sınırsız ToListAsync)</summary>
        [HttpGet("daily-summary")]
        public async Task<IActionResult> GetDailySummary([FromQuery] DateTime? date, [FromQuery] int? warehouseId = null)
        {
            var summaryResult = await _posReadService.GetDailyCashSummaryAsync(date, warehouseId, HttpContext.RequestAborted);
            if (summaryResult.IsFailure || summaryResult.Value is null)
                return BadRequest(ApiResponse.Fail(summaryResult.Error));

            return Ok(ApiResponse<PosDailyCashSummaryDto>.Ok(summaryResult.Value));
        }

        /// <summary>Excel export — Satış siparişleri (<= 90 gün ve <= 5000 satır korumalı)</summary>
        [HttpGet("export")]
        public async Task<IActionResult> ExportSales(
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate)
        {
            var effectiveEnd = endDate?.ToUniversalTime() ?? DateTime.UtcNow;
            var effectiveStart = startDate?.ToUniversalTime() ?? effectiveEnd.AddDays(-30);

            if (effectiveEnd < effectiveStart)
                return BadRequest(ApiResponse.Fail("Bitiş tarihi başlangıç tarihinden küçük olamaz."));

            if ((effectiveEnd - effectiveStart).TotalDays > MaxExportDays)
                return BadRequest(ApiResponse.Fail($"Dışa aktarım aralığı en fazla {MaxExportDays} gün olabilir."));

            var data = await _context.SalesOrders
                .AsNoTracking()
                .Where(s => s.Date >= effectiveStart && s.Date <= effectiveEnd)
                .OrderByDescending(s => s.Date)
                .Take(MaxExportRows)
                .Select(s => new
                {
                    SiparisNo = s.OrderNumber,
                    Musteri = s.CustomerName,
                    Tarih = s.Date.ToString("dd.MM.yyyy"),
                    Durum = s.Status.ToString(),
                    AraToplam = s.SubTotal,
                    Indirim = s.DiscountTotal,
                    KDV = s.TaxTotal,
                    Toplam = s.TotalAmount,
                    Kalem = s.Items.Count
                })
                .ToListAsync(HttpContext.RequestAborted);

            var excelService = HttpContext.RequestServices.GetRequiredService<KamatekCrm.API.Services.IExcelService>();
            var bytes = excelService.ExportToExcel(data, "Satış Sipariş Raporu");
            return File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"satis_raporu_{DateTime.UtcNow:yyyyMMdd}.xlsx");
        }
    }
}
