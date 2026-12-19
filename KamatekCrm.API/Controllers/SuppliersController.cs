using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Shared.Models;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.DTOs;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class SuppliersController : ControllerBase
    {
        private readonly AppDbContext _context;

        public SuppliersController(AppDbContext context)
        {
            _context = context;
        }

        /// <summary>Tedarikçi listesi (sayfalı, AsNoTracking)</summary>
        [HttpGet]
        public async Task<IActionResult> GetSuppliers(
            [FromQuery] string? search,
            [FromQuery] bool? isActive,
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 40)
        {
            var safePage = Math.Max(1, page);
            var safePageSize = Math.Clamp(pageSize, 1, 100);
            var query = _context.Suppliers.AsNoTracking().Where(s => !s.IsDeleted);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim().ToLower();
                query = query.Where(s => s.Name.ToLower().Contains(term) ||
                                         s.CompanyName.ToLower().Contains(term) ||
                                         s.TaxNumber.ToLower().Contains(term));
            }
            if (isActive.HasValue) query = query.Where(s => s.IsActive == isActive.Value);

            var total = await query.CountAsync();
            var suppliers = await query
                .OrderBy(s => s.CompanyName)
                .ThenBy(s => s.Id)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .ToListAsync();

            var pagination = new PaginationMeta { Page = safePage, PageSize = safePageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(suppliers, pagination));
        }

        [HttpGet("{id}")]
        public async Task<IActionResult> GetSupplier(int id)
        {
            var supplier = await _context.Suppliers.AsNoTracking()
                .Where(s => s.Id == id && !s.IsDeleted)
                .Include(s => s.PurchaseOrders.OrderByDescending(po => po.OrderDate).Take(50))
                .FirstOrDefaultAsync();
            if (supplier == null) return NotFound();
            return Ok(ApiResponse<Supplier>.Ok(supplier));
        }

        [HttpPost]
        public async Task<IActionResult> CreateSupplier(Supplier supplier)
        {
            supplier.CreatedDate = DateTime.UtcNow;
            _context.Suppliers.Add(supplier);
            await _context.SaveChangesAsync();
            return CreatedAtAction(nameof(GetSupplier), new { id = supplier.Id }, ApiResponse<Supplier>.Ok(supplier));
        }

        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateSupplier(int id, Supplier supplier)
        {
            if (id != supplier.Id) return BadRequest();
            var existing = await _context.Suppliers.FindAsync(id);
            if (existing == null || existing.IsDeleted) return NotFound();

            // Yalnız profil alanları güncellenir; Balance asla PUT isteğinden ezilmez
            existing.Name = supplier.Name;
            existing.CompanyName = supplier.CompanyName;
            existing.ContactPerson = supplier.ContactPerson;
            existing.Phone = supplier.Phone;
            existing.Email = supplier.Email;
            existing.Address = supplier.Address;
            existing.TaxNumber = supplier.TaxNumber;
            existing.PaymentTermDays = Math.Max(0, supplier.PaymentTermDays);
            existing.CreditLimit = Math.Max(0m, supplier.CreditLimit);
            existing.Iban = supplier.Iban;
            existing.IsActive = supplier.IsActive;
            existing.ModifiedDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        [HttpDelete("{id}")]
        public async Task<IActionResult> DeleteSupplier(int id)
        {
            var supplier = await _context.Suppliers.FindAsync(id);
            if (supplier == null || supplier.IsDeleted) return NotFound();
            if (supplier.Balance != 0m) return BadRequest("Bakiyesi sıfır olmayan tedarikçi silinemez.");
            supplier.IsActive = false;
            supplier.IsDeleted = true;
            supplier.DeletedAt = DateTime.UtcNow;
            supplier.ModifiedDate = DateTime.UtcNow;
            await _context.SaveChangesAsync();
            return NoContent();
        }

        /// <summary>Tedarikçi bakiye özeti (sayfalı, AsNoTracking)</summary>
        [HttpGet("balances")]
        public async Task<IActionResult> GetSupplierBalances([FromQuery] int page = 1, [FromQuery] int pageSize = 50)
        {
            var safePage = Math.Max(1, page);
            var safePageSize = Math.Clamp(pageSize, 1, 200);
            var query = _context.Suppliers.AsNoTracking()
                .Where(s => !s.IsDeleted && s.IsActive);

            var total = await query.CountAsync();
            var balances = await query
                .OrderByDescending(s => s.Balance)
                .Skip((safePage - 1) * safePageSize)
                .Take(safePageSize)
                .Select(s => new
                {
                    s.Id,
                    s.Name,
                    s.CompanyName,
                    s.Balance,
                    OpenOrders = s.PurchaseOrders.Count(po =>
                        po.Status != KamatekCrm.Shared.Enums.PurchaseStatus.Received &&
                        po.Status != KamatekCrm.Shared.Enums.PurchaseStatus.Cancelled)
                })
                .ToListAsync();

            var pagination = new PaginationMeta { Page = safePage, PageSize = safePageSize, TotalCount = total };
            return Ok(ApiResponse<object>.Ok(balances, pagination));
        }
    }
}
