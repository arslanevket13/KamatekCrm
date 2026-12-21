using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using KamatekCrm.API.Services;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ReportsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ICacheService _cache;
        private readonly IExcelService _excel;
        private readonly IApplicationAuthorizationService _authorization;

        public ReportsController(
            AppDbContext context,
            ICacheService cache,
            IExcelService excel,
            IApplicationAuthorizationService authorization)
        {
            _context = context;
            _cache = cache;
            _excel = excel;
            _authorization = authorization;
        }

        private bool CanViewCost => _authorization.IsAuthorized(ApplicationPermission.ViewCosts);

        /// <summary>Teknisyen performans raporu (<=366 gün)</summary>
        [HttpGet("technician-performance")]
        public async Task<IActionResult> GetTechnicianPerformance(
            [FromQuery] DateTime? startDate, [FromQuery] DateTime? endDate)
        {
            var end = (endDate ?? DateTime.UtcNow).ToUniversalTime();
            var start = (startDate ?? end.AddMonths(-1)).ToUniversalTime();
            if (start > end) start = end.AddDays(-30);
            if ((end - start).TotalDays > 366)
                return BadRequest(ApiResponse<object>.Fail("Tarih aralığı en fazla 366 gün olabilir."));

            var report = await _context.Users.AsNoTracking()
                .Where(u => u.IsTechnician && u.IsActive)
                .Select(u => new
                {
                    TechnicianId = u.Id,
                    Name = u.Ad + " " + u.Soyad,
                    u.ServiceArea,
                    TotalJobs = _context.ServiceJobs.Count(j => j.AssignedUserId == u.Id && j.CreatedDate >= start && j.CreatedDate <= end),
                    CompletedJobs = _context.ServiceJobs.Count(j => j.AssignedUserId == u.Id && j.Status == JobStatus.Completed && j.CreatedDate >= start && j.CreatedDate <= end),
                    u.Rating,
                    u.CompletedJobCount
                })
                .OrderByDescending(x => x.CompletedJobs)
                .Take(100)
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(report));
        }

        /// <summary>Aylık gelir-gider özeti (ViewFinance + SalesReturns düşülmüş + yerel-gün->UTC)</summary>
        [HttpGet("monthly-revenue")]
        public async Task<IActionResult> GetMonthlyRevenue([FromQuery] int? year, [FromQuery] int? month)
        {
            var auth = _authorization.Authorize(ApplicationPermission.ViewFinance);
            if (auth.IsFailure) return StatusCode(403, ApiResponse<object>.Fail(auth.Error));

            var localNow = DateTime.UtcNow.ToLocalTime();
            var targetYear = year is >= 2000 and <= 2100 ? year.Value : localNow.Year;
            var targetMonth = month is >= 1 and <= 12 ? month.Value : localNow.Month;

            var localMonthStart = new DateTime(targetYear, targetMonth, 1);
            var monthStart = DateTime.SpecifyKind(localMonthStart, DateTimeKind.Local).ToUniversalTime();
            var monthEnd = DateTime.SpecifyKind(localMonthStart.AddMonths(1), DateTimeKind.Local).ToUniversalTime();

            var grossSales = await _context.SalesOrders.AsNoTracking()
                .Where(s => s.Date >= monthStart && s.Date < monthEnd &&
                            s.Status != SalesOrderStatus.Draft &&
                            s.Status != SalesOrderStatus.Cancelled)
                .SumAsync(s => (decimal?)s.TotalAmount) ?? 0m;

            var salesReturns = await _context.SalesReturns.AsNoTracking()
                .Where(r => r.Date >= monthStart && r.Date < monthEnd)
                .SumAsync(r => (decimal?)r.TotalAmount) ?? 0m;

            var salesRevenue = grossSales - salesReturns;

            var legacyInvoiceExpenses = await _context.PurchaseInvoices.AsNoTracking()
                .Where(p => p.Date >= monthStart && p.Date < monthEnd)
                .SumAsync(p => (decimal?)p.GrandTotal) ?? 0m;

            var purchaseOrderExpenses = await _context.PurchaseOrders.AsNoTracking()
                .Where(po => po.OrderDate >= monthStart && po.OrderDate < monthEnd &&
                             (po.Status == PurchaseStatus.Received ||
                              po.Status == PurchaseStatus.PartiallyReceived ||
                              po.Status == PurchaseStatus.Completed ||
                              po.Status == PurchaseStatus.PartiallyReturned))
                .SumAsync(po => (decimal?)po.TotalAmount) ?? 0m;

            var expenses = purchaseOrderExpenses + legacyInvoiceExpenses;

            var serviceRevenue = await _context.ServiceJobs.AsNoTracking()
                .Where(j => j.CompletedDate >= monthStart && j.CompletedDate < monthEnd && j.Status == JobStatus.Completed)
                .SumAsync(j => (decimal?)(j.Price + j.LaborCost - j.DiscountAmount)) ?? 0m;

            var totalRevenue = salesRevenue + serviceRevenue;

            return Ok(ApiResponse<object>.Ok(new
            {
                Year = targetYear,
                Month = targetMonth,
                GrossSalesRevenue = grossSales,
                SalesReturns = salesReturns,
                SalesRevenue = salesRevenue,
                ServiceRevenue = serviceRevenue,
                TotalRevenue = totalRevenue,
                TotalExpenses = expenses,
                NetProfit = totalRevenue - expenses,
                ProfitMargin = totalRevenue > 0
                    ? Math.Round((totalRevenue - expenses) / totalRevenue * 100, 2) : 0
            }));
        }

        /// <summary>Stok değerleme raporu (SQL agregasyon + sunucu-taraflı ViewCosts maskesi)</summary>
        [HttpGet("stock-valuation")]
        public async Task<IActionResult> GetStockValuation()
        {
            var canViewCost = CanViewCost;

            var totalProducts = await _context.Products.AsNoTracking()
                .CountAsync(p => p.TotalStockQuantity > 0);

            var totalPotential = await _context.Products.AsNoTracking()
                .Where(p => p.TotalStockQuantity > 0)
                .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.SalePrice)) ?? 0m;

            var totalValue = canViewCost
                ? await _context.Products.AsNoTracking()
                    .Where(p => p.TotalStockQuantity > 0)
                    .SumAsync(p => (decimal?)(p.TotalStockQuantity * p.AverageCost)) ?? 0m
                : 0m;

            var items = await _context.Products.AsNoTracking()
                .Where(p => p.TotalStockQuantity > 0)
                .OrderByDescending(p => p.TotalStockQuantity * p.SalePrice)
                .Take(500)
                .Select(p => new
                {
                    p.Id,
                    p.ProductName,
                    p.SKU,
                    p.TotalStockQuantity,
                    AverageCost = canViewCost ? p.AverageCost : 0m,
                    p.SalePrice,
                    StockValue = canViewCost ? p.TotalStockQuantity * p.AverageCost : 0m,
                    PotentialRevenue = p.TotalStockQuantity * p.SalePrice,
                    PotentialProfit = canViewCost ? p.TotalStockQuantity * (p.SalePrice - p.AverageCost) : 0m
                })
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(new
            {
                CostMasked = !canViewCost,
                Items = items,
                Summary = new
                {
                    TotalProducts = totalProducts,
                    TotalStockValue = totalValue,
                    TotalPotentialRevenue = totalPotential,
                    TotalPotentialProfit = canViewCost ? totalPotential - totalValue : 0m
                }
            }));
        }

        /// <summary>Müşteri segmentasyon raporu</summary>
        [HttpGet("customer-segments")]
        public async Task<IActionResult> GetCustomerSegments()
        {
            var segments = await _context.Customers.AsNoTracking()
                .GroupBy(c => c.Segment)
                .Select(g => new
                {
                    Segment = g.Key.ToString(),
                    Count = g.Count(),
                    TotalSpent = g.Sum(c => c.TotalSpent),
                    AvgSpent = g.Average(c => c.TotalSpent)
                })
                .OrderByDescending(x => x.TotalSpent)
                .ToListAsync();

            return Ok(ApiResponse<object>.Ok(segments));
        }

        /// <summary>SLA performans raporu (1..366 gün + SQL CountAsync)</summary>
        [HttpGet("sla-performance")]
        public async Task<IActionResult> GetSlaPerformance([FromQuery] int days = 30)
        {
            var safeDays = Math.Clamp(days, 1, 366);
            var nowUtc = DateTime.UtcNow;
            var since = nowUtc.AddDays(-safeDays);
            var riskHorizon = nowUtc.AddHours(8);

            var baseQuery = _context.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= since && j.SlaDeadline.HasValue);

            var total = await baseQuery.CountAsync();
            var onTime = await baseQuery.CountAsync(j =>
                j.Status == JobStatus.Completed && j.CompletedDate.HasValue && j.CompletedDate.Value <= j.SlaDeadline!.Value);
            var breached = await baseQuery.CountAsync(j =>
                j.SlaDeadline!.Value < nowUtc &&
                j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled && j.Status != JobStatus.Delivered);
            var atRisk = await baseQuery.CountAsync(j =>
                j.SlaDeadline!.Value >= nowUtc && j.SlaDeadline!.Value < riskHorizon &&
                j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled);

            return Ok(ApiResponse<object>.Ok(new
            {
                Period = $"Son {safeDays} gün",
                TotalWithSla = total,
                OnTime = onTime,
                OnTimeRate = total > 0 ? Math.Round((double)onTime / total * 100, 1) : 0,
                Breached = breached,
                AtRisk = atRisk
            }));
        }
    }
}
