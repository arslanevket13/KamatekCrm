using System.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;

namespace KamatekCrm.API.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    [Authorize]
    public class ServiceJobsController : ControllerBase
    {
        private readonly AppDbContext _context;
        private readonly ILogger<ServiceJobsController> _logger;

        public ServiceJobsController(AppDbContext context, ILogger<ServiceJobsController> logger)
        {
            _context = context;
            _logger = logger;
        }

        /// <summary>
        /// Tüm servis işlerini listele (sayfalı, filtrelenebilir, sıralanabilir)
        /// </summary>
        [HttpGet]
        public async Task<ActionResult<IEnumerable<ServiceJob>>> GetServiceJobs(
            [FromQuery] string? search,
            [FromQuery] JobStatus? status,
            [FromQuery] WorkOrderType? type,
            [FromQuery] int? customerId,
            [FromQuery] int? assignedUserId,
            [FromQuery] DateTime? startDate,
            [FromQuery] DateTime? endDate,
            [FromQuery] string? sortBy = "CreatedDate",
            [FromQuery] string? sortDir = "desc",
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 20)
        {
            var query = _context.ServiceJobs
                .Include(s => s.Customer)
                .Include(s => s.AssignedUser)
                .AsNoTracking().AsQueryable();

            if (type.HasValue)
                query = query.Where(s => s.WorkOrderType == type.Value);

            // Arama filtresi
            if (!string.IsNullOrEmpty(search))
            {
                search = search.ToLower();
                query = query.Where(s =>
                    s.Title.ToLower().Contains(search) ||
                    s.Description.ToLower().Contains(search) ||
                    (s.Customer != null && s.Customer.FullName.ToLower().Contains(search)));
            }

            // Durum filtresi
            if (status.HasValue)
                query = query.Where(s => s.Status == status.Value);

            // Müşteri filtresi
            if (customerId.HasValue)
                query = query.Where(s => s.CustomerId == customerId.Value);

            // Teknisyen filtresi
            if (assignedUserId.HasValue)
                query = query.Where(s => s.AssignedUserId == assignedUserId.Value);

            // Tarih aralığı
            if (startDate.HasValue)
                query = query.Where(s => s.CreatedDate >= startDate.Value);
            if (endDate.HasValue)
                query = query.Where(s => s.CreatedDate <= endDate.Value);

            // Sıralama
            query = sortBy?.ToLower() switch
            {
                "title" => sortDir == "asc" ? query.OrderBy(s => s.Title) : query.OrderByDescending(s => s.Title),
                "status" => sortDir == "asc" ? query.OrderBy(s => s.Status) : query.OrderByDescending(s => s.Status),
                "customer" => sortDir == "asc" ? query.OrderBy(s => s.Customer!.FullName) : query.OrderByDescending(s => s.Customer!.FullName),
                _ => sortDir == "asc" ? query.OrderBy(s => s.CreatedDate) : query.OrderByDescending(s => s.CreatedDate)
            };

            var total = await query.CountAsync();
            var jobs = await query
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync();

            Response.Headers.Append("X-Total-Count", total.ToString());
            Response.Headers.Append("X-Page", page.ToString());
            Response.Headers.Append("X-PageSize", pageSize.ToString());

            return Ok(jobs);
        }

        /// <summary>
        /// Tek servis işi detayı
        /// </summary>
        [HttpGet("{id}")]
        public async Task<ActionResult<ServiceJob>> GetServiceJob(int id)
        {
            var job = await _context.ServiceJobs
                .Include(s => s.Customer)
                .Include(s => s.AssignedUser)
                .Include(s => s.ServiceJobItems)
                .ThenInclude(i => i.Product)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (job == null) return NotFound(new { Message = $"ServiceJob #{id} bulunamadı." });
            return Ok(job);
        }

        /// <summary>
        /// Servis işi tarihçesini getir
        /// </summary>
        [HttpGet("{id}/history")]
        public async Task<ActionResult<IEnumerable<ServiceJobHistory>>> GetServiceJobHistory(int id)
        {
            var histories = await _context.ServiceJobHistories
                .Where(h => h.ServiceJobId == id)
                .OrderByDescending(h => h.Date)
                .ToListAsync();

            return Ok(histories);
        }

        /// <summary>
        /// Servis işine tarihçe / not ekle
        /// </summary>
        [HttpPost("{id}/history")]
        public async Task<IActionResult> AddServiceJobHistory(int id, ServiceJobHistory history)
        {
            if (id != history.ServiceJobId) history.ServiceJobId = id;

            var job = await _context.ServiceJobs.FindAsync(id);
            if (job == null) return NotFound();

            if (history.Date == default) history.Date = DateTime.UtcNow;
            if (history.PerformedAt == default) history.PerformedAt = DateTime.UtcNow;
            history.PerformedBy = GetCurrentUserId();

            _context.ServiceJobHistories.Add(history);
            await _context.SaveChangesAsync();

            return Ok(history);
        }

        /// <summary>
        /// Yeni servis işi oluştur
        /// </summary>
        [HttpPost]
        public async Task<ActionResult<ServiceJob>> CreateServiceJob(ServiceJob serviceJob)
        {
            try
            {
                serviceJob.CreatedDate = DateTime.UtcNow;
                serviceJob.Status = JobStatus.Pending;

                _context.ServiceJobs.Add(serviceJob);
                await _context.SaveChangesAsync();

                // Tarihçe kaydı
                _context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = serviceJob.Id,
                    JobStatusChange = JobStatus.Pending,
                    TechnicianNote = "İş kaydı oluşturuldu",
                    Action = "Created",
                    Date = DateTime.UtcNow,
                    PerformedAt = DateTime.UtcNow,
                    PerformedBy = GetCurrentUserId(),
                    UserId = GetCurrentUserId().ToString()
                });
                await _context.SaveChangesAsync();

                _logger.LogInformation("ServiceJob #{Id} oluşturuldu: {Title}", serviceJob.Id, serviceJob.Title);
                return CreatedAtAction(nameof(GetServiceJob), new { id = serviceJob.Id }, serviceJob);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ServiceJob oluşturma hatası");
                return StatusCode(500, new { Message = "Servis işi oluşturulurken bir hata oluştu." });
            }
        }

        /// <summary>
        /// Servis işi güncelle
        /// </summary>
        [HttpPut("{id}")]
        public async Task<IActionResult> UpdateServiceJob(int id, ServiceJob serviceJob)
        {
            if (id != serviceJob.Id) return BadRequest(new { Message = "ID uyuşmazlığı" });

            var existing = await _context.ServiceJobs
                .Include(s => s.ServiceJobItems)
                .FirstOrDefaultAsync(s => s.Id == id);

            if (existing == null) return NotFound();

            var oldStatus = existing.Status;

            _context.Entry(existing).CurrentValues.SetValues(serviceJob);
            existing.ModifiedDate = DateTime.UtcNow;

            var newItemsIds = serviceJob.ServiceJobItems?.Select(i => i.Id).ToList() ?? new List<int>();
            
            foreach (var existingItem in existing.ServiceJobItems.ToList())
            {
                if (!newItemsIds.Contains(existingItem.Id))
                    _context.ServiceJobItems.Remove(existingItem);
            }

            if (serviceJob.ServiceJobItems != null)
            {
                foreach (var newItem in serviceJob.ServiceJobItems)
                {
                    if (newItem.Id == 0)
                    {
                        newItem.ServiceJobId = id;
                        existing.ServiceJobItems.Add(newItem);
                    }
                    else
                    {
                        var existingItem = existing.ServiceJobItems.FirstOrDefault(i => i.Id == newItem.Id);
                        if (existingItem != null)
                            _context.Entry(existingItem).CurrentValues.SetValues(newItem);
                    }
                }
            }

            if (serviceJob.Status == JobStatus.Completed && oldStatus != JobStatus.Completed)
            {
                foreach (var item in existing.ServiceJobItems)
                {
                    var product = await _context.Products.FindAsync(item.ProductId);
                    if (product != null)
                    {
                        product.TotalStockQuantity -= item.QuantityUsed;
                        product.ModifiedDate = DateTime.UtcNow;
                    }
                }
            }
            else if (oldStatus == JobStatus.Completed && serviceJob.Status != JobStatus.Completed)
            {
                foreach (var item in existing.ServiceJobItems)
                {
                    var product = await _context.Products.FindAsync(item.ProductId);
                    if (product != null)
                    {
                        product.TotalStockQuantity += item.QuantityUsed;
                        product.ModifiedDate = DateTime.UtcNow;
                    }
                }
            }

            if (oldStatus != serviceJob.Status)
            {
                _context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = id,
                    JobStatusChange = serviceJob.Status,
                    TechnicianNote = $"Durum güncellendi: {oldStatus} → {serviceJob.Status}",
                    Action = "StatusChanged",
                    Date = DateTime.UtcNow,
                    PerformedAt = DateTime.UtcNow,
                    PerformedBy = GetCurrentUserId(),
                    UserId = GetCurrentUserId().ToString()
                });
            }

            await _context.SaveChangesAsync();
            _logger.LogInformation("ServiceJob #{Id} güncellendi (Malzemeler dahil)", id);
            return NoContent();
        }

        /// <summary>
        /// Durum hızlı güncelleme (Atomik Serializable + IsStockDeducted + Depo/Hareket/Rezervasyon uyumlu)
        /// </summary>
        [HttpPatch("{id}/status")]
        public async Task<IActionResult> UpdateStatus(int id, [FromBody] UpdateJobStatusRequest request)
        {
            return await _context.ExecuteInTransactionAsync<IActionResult>(async transaction =>
            {
                var job = await _context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == id);
                if (job == null) return NotFound();

                var nowUtc = DateTime.UtcNow;
                var oldStatus = job.Status;
                var actor = GetCurrentUserId().ToString();
                var refId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);

                job.Status = request.Status;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                // Tamamlanınca atomik stok düşümü (yalnız IsStockDeducted == false ise -> çift düşüm imkânsız)
                if (request.Status == JobStatus.Completed && !job.IsStockDeducted)
                {
                    job.CompletedDate = nowUtc;
                    var defaultWarehouseId = await _context.Warehouses.AsNoTracking()
                        .Where(w => w.IsActive)
                        .OrderBy(w => w.Id)
                        .Select(w => (int?)w.Id)
                        .FirstOrDefaultAsync() ?? 1;

                    var activeReservations = await _context.StockReservations
                        .Where(r => r.ReferenceType == "ServiceJob" && r.ReferenceId == refId && r.IsActive)
                        .ToListAsync();
                    foreach (var r in activeReservations) r.IsActive = false;

                    var jobItems = await _context.ServiceJobItems
                        .Where(i => i.ServiceJobId == id && i.ProductId.HasValue && i.QuantityUsed > 0)
                        .ToListAsync();

                    foreach (var item in jobItems)
                    {
                        var productId = item.ProductId!.Value;
                        var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == productId);
                        if (product is null) continue;

                        var inv = await _context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == productId && i.WarehouseId == defaultWarehouseId);
                        if (inv is not null)
                        {
                            inv.Quantity = Math.Max(0, inv.Quantity - item.QuantityUsed);
                        }

                        product.TotalStockQuantity = Math.Max(0, product.TotalStockQuantity - item.QuantityUsed);
                        product.ModifiedDate = nowUtc;

                        _context.StockTransactions.Add(new StockTransaction
                        {
                            ProductId = productId,
                            SourceWarehouseId = defaultWarehouseId,
                            Quantity = item.QuantityUsed,
                            UnitCost = item.UnitCost,
                            TransactionType = StockTransactionType.ServiceUsage,
                            Description = $"İş Emri #{id} API malzeme çıkışı",
                            ReferenceId = $"SERVICE-JOB-{id}",
                            Date = nowUtc
                        });
                    }

                    job.IsStockDeducted = true;
                }
                else if (request.Status == JobStatus.Cancelled && !job.IsStockDeducted)
                {
                    var activeReservations = await _context.StockReservations
                        .Where(r => r.ReferenceType == "ServiceJob" && r.ReferenceId == refId && r.IsActive)
                        .ToListAsync();
                    foreach (var r in activeReservations) r.IsActive = false;
                }
                else if (oldStatus == JobStatus.Completed && request.Status != JobStatus.Completed && job.IsStockDeducted)
                {
                    var defaultWarehouseId = await _context.Warehouses.AsNoTracking()
                        .Where(w => w.IsActive)
                        .OrderBy(w => w.Id)
                        .Select(w => (int?)w.Id)
                        .FirstOrDefaultAsync() ?? 1;

                    var jobItems = await _context.ServiceJobItems
                        .Where(i => i.ServiceJobId == id && i.ProductId.HasValue && i.QuantityUsed > 0)
                        .ToListAsync();

                    foreach (var item in jobItems)
                    {
                        var productId = item.ProductId!.Value;
                        var product = await _context.Products.FirstOrDefaultAsync(p => p.Id == productId);
                        if (product is null) continue;

                        var inv = await _context.Inventories
                            .FirstOrDefaultAsync(i => i.ProductId == productId && i.WarehouseId == defaultWarehouseId);
                        if (inv is not null)
                        {
                            inv.Quantity += item.QuantityUsed;
                        }

                        product.TotalStockQuantity += item.QuantityUsed;
                        product.ModifiedDate = nowUtc;

                        _context.StockTransactions.Add(new StockTransaction
                        {
                            ProductId = productId,
                            TargetWarehouseId = defaultWarehouseId,
                            Quantity = item.QuantityUsed,
                            UnitCost = item.UnitCost,
                            TransactionType = StockTransactionType.ReturnFromCustomer,
                            Description = $"İş Emri #{id} API durum geri alma stok iadesi",
                            ReferenceId = $"SERVICE-JOB-{id}-RET",
                            Date = nowUtc
                        });
                    }

                    job.IsStockDeducted = false;
                }

                _context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = id,
                    JobStatusChange = request.Status,
                    TechnicianNote = request.Notes ?? $"Durum: {oldStatus} → {request.Status}",
                    Action = "StatusChanged",
                    Date = nowUtc,
                    PerformedAt = nowUtc,
                    PerformedBy = GetCurrentUserId(),
                    UserId = actor
                });

                await _context.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();
                return Ok(new { Success = true, NewStatus = request.Status.ToString(), IsStockDeducted = job.IsStockDeducted });
            }, IsolationLevel.Serializable);
        }

        /// <summary>
        /// Servis işi sil (Yalnız Yönetici/Admin + Soft-Delete + Tamamlanmış/Stoklu İş Engeli + Rezervasyon Temizliği)
        /// </summary>
        [HttpDelete("{id}")]
        [Authorize(Roles = "Admin,Manager,Yönetici")]
        public async Task<IActionResult> DeleteServiceJob(int id)
        {
            return await _context.ExecuteInTransactionAsync<IActionResult>(async transaction =>
            {
                var job = await _context.ServiceJobs.FirstOrDefaultAsync(j => j.Id == id);
                if (job == null) return NotFound();

                if (job.Status == JobStatus.Completed || job.IsStockDeducted)
                {
                    return Conflict(new { Message = "Tamamlanmış veya stok düşümü yapılmış iş emri silinemez." });
                }

                var nowUtc = DateTime.UtcNow;
                var actor = GetCurrentUserId().ToString();
                var refId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);

                var reservations = await _context.StockReservations
                    .Where(r => r.ReferenceType == "ServiceJob" && r.ReferenceId == refId && r.IsActive)
                    .ToListAsync();
                foreach (var r in reservations) r.IsActive = false;

                job.IsDeleted = true;
                job.DeletedAt = nowUtc;
                job.DeletedBy = actor;
                job.ModifiedDate = nowUtc;
                job.ModifiedBy = actor;

                _context.ServiceJobHistories.Add(new ServiceJobHistory
                {
                    ServiceJobId = id,
                    JobStatusChange = job.Status,
                    TechnicianNote = "İş emri API üzerinden soft-delete edildi.",
                    Action = "Deleted",
                    Date = nowUtc,
                    PerformedAt = nowUtc,
                    PerformedBy = GetCurrentUserId(),
                    UserId = actor
                });

                await _context.SaveChangesAsync();
                if (transaction is not null) await transaction.CommitAsync();

                _logger.LogInformation("ServiceJob #{Id} soft-delete edildi (Actor={Actor})", id, actor);
                return NoContent();
            }, IsolationLevel.Serializable);
        }

        /// <summary>
        /// Servis işine parça (ürün) ekle
        /// </summary>
        [HttpPost("{id}/items")]
        public async Task<ActionResult<ServiceJobItem>> AddJobItem(int id, ServiceJobItem item)
        {
            if (id != item.ServiceJobId) item.ServiceJobId = id;

            var job = await _context.ServiceJobs.FindAsync(id);
            if (job == null) return NotFound(new { Message = "İş kaydı bulunamadı." });
            if (job.Status == JobStatus.Completed || job.IsStockDeducted)
                return Conflict(new { Message = "Tamamlanmış veya stoğu düşülmüş iş emrinde parça değiştirilemez." });

            _context.ServiceJobItems.Add(item);
            await _context.SaveChangesAsync();

            var savedItem = await _context.ServiceJobItems
                .AsNoTracking()
                .Include(i => i.Product)
                .FirstOrDefaultAsync(i => i.Id == item.Id);

            return Ok(savedItem);
        }

        /// <summary>
        /// Servis işinden parça çıkar
        /// </summary>
        [HttpDelete("{id}/items/{itemId}")]
        public async Task<IActionResult> RemoveJobItem(int id, int itemId)
        {
            var job = await _context.ServiceJobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id);
            if (job == null) return NotFound();
            if (job.Status == JobStatus.Completed || job.IsStockDeducted)
                return Conflict(new { Message = "Tamamlanmış veya stoğu düşülmüş iş emrinde parça değiştirilemez." });

            var item = await _context.ServiceJobItems.FirstOrDefaultAsync(i => i.Id == itemId && i.ServiceJobId == id);
            if (item == null) return NotFound();

            _context.ServiceJobItems.Remove(item);
            await _context.SaveChangesAsync();

            return NoContent();
        }

        /// <summary>
        /// Dashboard istatistikleri (500k ölçek: SQL GroupBy + sınırlı ortalama projeksiyonu)
        /// </summary>
        [HttpGet("stats")]
        public async Task<ActionResult<ServiceJobStatsResponse>> GetStats()
        {
            try
            {
                var now = DateTime.UtcNow;
                var todayStart = now.Date;

                var agg = await _context.ServiceJobs
                    .AsNoTracking()
                    .GroupBy(_ => 1)
                    .Select(g => new
                    {
                        TotalJobs = g.Count(),
                        PendingJobs = g.Count(j => j.Status == JobStatus.Pending),
                        InProgressJobs = g.Count(j => j.Status == JobStatus.InProgress),
                        CompletedJobs = g.Count(j => j.Status == JobStatus.Completed),
                        CancelledJobs = g.Count(j => j.Status == JobStatus.Cancelled),
                        WaitingForPartsJobs = g.Count(j => j.Status == JobStatus.WaitingForParts),
                        SlaBreachedJobs = g.Count(j => j.SlaDeadline.HasValue && j.SlaDeadline.Value < now &&
                                                       j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled &&
                                                       j.Status != JobStatus.Delivered),
                        TodayCreated = g.Count(j => j.CreatedDate >= todayStart)
                    })
                    .SingleOrDefaultAsync();

                var recentCompleted = await _context.ServiceJobs
                    .AsNoTracking()
                    .Where(j => j.Status == JobStatus.Completed && j.CompletedDate.HasValue)
                    .OrderByDescending(j => j.CompletedDate)
                    .Take(1000)
                    .Select(j => new { j.CreatedDate, j.CompletedDate })
                    .ToListAsync();

                double avgHours = recentCompleted.Count == 0
                    ? 0
                    : recentCompleted.Average(j => (j.CompletedDate!.Value - j.CreatedDate).TotalHours);

                var stats = new ServiceJobStatsResponse
                {
                    TotalJobs = agg?.TotalJobs ?? 0,
                    PendingJobs = agg?.PendingJobs ?? 0,
                    InProgressJobs = agg?.InProgressJobs ?? 0,
                    CompletedJobs = agg?.CompletedJobs ?? 0,
                    CancelledJobs = agg?.CancelledJobs ?? 0,
                    WaitingForPartsJobs = agg?.WaitingForPartsJobs ?? 0,
                    SlaBreachedJobs = agg?.SlaBreachedJobs ?? 0,
                    TodayCreated = agg?.TodayCreated ?? 0,
                    AvgCompletionHours = Math.Round(avgHours, 1)
                };

                return Ok(stats);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "ServiceJob istatistik alma hatası");
                return StatusCode(500, new { Message = "İstatistikler alınırken hata oluştu." });
            }
        }

        private int GetCurrentUserId()
        {
            var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier);
            return claim != null ? int.Parse(claim.Value) : 0;
        }
    }

    public class UpdateJobStatusRequest
    {
        public JobStatus Status { get; set; }
        public string? Notes { get; set; }
    }

    public class ServiceJobStatsResponse
    {
        public int TotalJobs { get; set; }
        public int PendingJobs { get; set; }
        public int InProgressJobs { get; set; }
        public int CompletedJobs { get; set; }
        public int CancelledJobs { get; set; }
        public int WaitingForPartsJobs { get; set; }
        public int SlaBreachedJobs { get; set; }
        public int TodayCreated { get; set; }
        public double AvgCompletionHours { get; set; }
    }
}
