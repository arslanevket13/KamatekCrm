using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.API.Services;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ExportController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly IExcelService _excel;
        private readonly IApplicationAuthorizationService _authorization;

        public ExportController(AppDbContext context, IExcelService excel, IApplicationAuthorizationService authorization)
        {
            _context = context;
            _excel = excel;
            _authorization = authorization;
        }

        private const int MaxExportRows = 10_000;

        /// <summary>
        /// Servis işlerini Excel'e export et (<=366 gün, max 10.000 satır, LaborCost ViewCosts maskeli)
        /// </summary>
        [HttpGet("service-jobs")]
        public async Task<IActionResult> ExportServiceJobs(
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate)
        {
            var canViewCost = _authorization.IsAuthorized(ApplicationPermission.ViewCosts);
            var end = (endDate ?? DateTime.UtcNow).ToUniversalTime();
            var start = (startDate ?? end.AddDays(-90)).ToUniversalTime();
            if (start > end) start = end.AddDays(-30);
            if ((end - start).TotalDays > 366)
                return BadRequest(ApiResponse<object>.Fail("Dışa aktarma tarih aralığı en fazla 366 gün olabilir."));

            var query = _context.ServiceJobs.AsNoTracking()
                .Where(j => j.CreatedDate >= start && j.CreatedDate <= end);

            var data = await query
                .OrderByDescending(j => j.CreatedDate)
                .Take(MaxExportRows)
                .Select(j => new ServiceJobExportRow
                {
                    Id = j.Id,
                    Title = j.Title,
                    CustomerName = j.Customer != null ? j.Customer.FullName : "",
                    Status = j.Status.ToString(),
                    Priority = j.Priority.ToString(),
                    AssignedTechnician = j.AssignedTechnician ?? "",
                    CreatedDate = j.CreatedDate,
                    CompletedDate = j.CompletedDate,
                    Price = j.Price,
                    LaborCost = canViewCost ? j.LaborCost : 0m
                })
                .ToListAsync();

            var bytes = _excel.ExportServiceJobs(data);
            var fileName = $"servis_isleri_{DateTime.UtcNow:yyyyMMdd_HHmm}.xlsx";

            return File(bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        /// <summary>
        /// Müşterileri Excel'e export et
        /// </summary>
        [HttpGet("customers")]
        public async Task<IActionResult> ExportCustomers()
        {
            var data = await _context.Customers.AsNoTracking()
                .OrderBy(c => c.FullName)
                .Take(MaxExportRows)
                .Select(c => new CustomerExportRow
                {
                    Id = c.Id,
                    FullName = c.FullName,
                    PhoneNumber = c.PhoneNumber,
                    Email = c.Email,
                    Address = c.FullAddress,
                    CreatedDate = c.CreatedDate,
                    TotalJobs = _context.ServiceJobs.Count(j => j.CustomerId == c.Id)
                })
                .ToListAsync();

            var bytes = _excel.ExportCustomers(data);
            var fileName = $"musteriler_{DateTime.UtcNow:yyyyMMdd_HHmm}.xlsx";

            return File(bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                fileName);
        }

        /// <summary>
        /// Kategorileri Excel'e export et
        /// </summary>
        [HttpGet("categories")]
        public async Task<IActionResult> ExportCategories()
        {
            var data = await _context.Categories.AsNoTracking()
                .OrderBy(c => c.Name)
                .Take(MaxExportRows)
                .Select(c => new
                {
                    c.Id,
                    Kategori = c.Name
                })
                .ToListAsync();

            var bytes = _excel.ExportToExcel(data, "Kategoriler");
            return File(bytes,
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"kategoriler_{DateTime.UtcNow:yyyyMMdd}.xlsx");
        }
    }
}
