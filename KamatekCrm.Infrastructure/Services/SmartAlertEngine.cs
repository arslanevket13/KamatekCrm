using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Çakışma, montaj stok eksikliği, SLA/sıcak teklif ve tedarikçi eksik teslimat
/// risklerini proaktif tespit eden SmartAlertEngine uygulaması.
/// </summary>
public sealed class SmartAlertEngine : ISmartAlertEngine
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly ILogger<SmartAlertEngine> _logger;

    public SmartAlertEngine(
        IDbContextFactory<AppDbContext> dbContextFactory,
        ILogger<SmartAlertEngine> logger)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<ScheduleSlotCheckResult>> CheckTechnicianSlotAsync(
        int technicianId,
        DateTime proposedStartUtc,
        int durationMinutes = 120,
        int? excludeJobId = null,
        CancellationToken cancellationToken = default)
    {
        if (technicianId <= 0)
            return Result.Failure<ScheduleSlotCheckResult>("Geçerli bir teknisyen seçilmelidir.");

        int safeDuration = Math.Clamp(durationMinutes, 30, 480);
        var startUtc = proposedStartUtc.Kind == DateTimeKind.Utc
            ? proposedStartUtc
            : proposedStartUtc.ToUniversalTime();
        var endUtc = startUtc.AddMinutes(safeDuration);

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            var windowStart = startUtc.Date.AddDays(-1);
            var windowEnd = startUtc.Date.AddDays(3);

            var busyJobs = await context.ServiceJobs
                .AsNoTracking()
                .Where(j => !j.IsDeleted &&
                            (j.AssignedTechnicianId == technicianId || j.AssignedUserId == technicianId) &&
                            j.ScheduledDate.HasValue &&
                            j.ScheduledDate.Value >= windowStart &&
                            j.ScheduledDate.Value <= windowEnd &&
                            j.Status != JobStatus.Completed &&
                            j.Status != JobStatus.Delivered &&
                            j.Status != JobStatus.Cancelled &&
                            j.Status != JobStatus.Rejected)
                .Select(j => new
                {
                    j.Id,
                    Start = j.ScheduledDate!.Value,
                    Duration = j.EstimatedDuration.HasValue && j.EstimatedDuration.Value > 0 ? j.EstimatedDuration.Value : 120,
                    Title = string.IsNullOrWhiteSpace(j.Title) ? j.Description : j.Title
                })
                .ToListAsync(cancellationToken);

            var busyIntervals = busyJobs
                .Where(j => !excludeJobId.HasValue || j.Id != excludeJobId.Value)
                .Select(j => (j.Id, Start: j.Start, End: j.Start.AddMinutes(j.Duration), j.Title))
                .ToList();

            var conflicts = busyIntervals
                .Where(b => startUtc < b.End && endUtc > b.Start)
                .Select(b => $"İş #{b.Id} ({b.Start:HH:mm}-{b.End:HH:mm} UTC) — {b.Title}")
                .ToList();

            if (conflicts.Count == 0)
            {
                return Result.Success(new ScheduleSlotCheckResult(false, Array.Empty<string>(), Array.Empty<DateTime>()));
            }

            // Çakışma varsa aynı gün ve ertesi gün mesai saatleri (08:30..17:00) içinde 3 boş slot öner
            var suggestions = new List<DateTime>();
            var searchDay = startUtc.Date;
            for (int dayOffset = 0; dayOffset <= 2 && suggestions.Count < 3; dayOffset++)
            {
                var day = searchDay.AddDays(dayOffset);
                var candidate = day.AddHours(8).AddMinutes(30);
                var dayLimit = day.AddHours(17);

                while (candidate.AddMinutes(safeDuration) <= dayLimit && suggestions.Count < 3)
                {
                    if (candidate >= startUtc)
                    {
                        var candEnd = candidate.AddMinutes(safeDuration);
                        bool overlaps = busyIntervals.Any(b => candidate < b.End && candEnd > b.Start);
                        if (!overlaps)
                        {
                            suggestions.Add(DateTime.SpecifyKind(candidate, DateTimeKind.Utc));
                            candidate = candidate.AddMinutes(safeDuration);
                            continue;
                        }
                    }
                    candidate = candidate.AddMinutes(30);
                }
            }

            return Result.Success(new ScheduleSlotCheckResult(true, conflicts, suggestions));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Teknisyen slot kontrolü başarısız. TechId={TechId}", technicianId);
            return Result.Failure<ScheduleSlotCheckResult>("Teknisyen çakışma kontrolü yapılamadı.");
        }
    }

    public async Task<Result<IReadOnlyList<SmartAlertDto>>> EvaluateProactiveAlertsAsync(
        int installationStockLookaheadDays = 3,
        int hotQuoteHours = 48,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTime.UtcNow;
        var alerts = new List<SmartAlertDto>();

        try
        {
            await using var context = await _dbContextFactory.CreateDbContextAsync(cancellationToken);

            // 1. Montaja X gün kala stoğu eksik / tedarik bekleyen işler
            var horizon = now.AddDays(Math.Max(1, installationStockLookaheadDays));
            var upcomingInstallations = await context.InstallationOrders
                .AsNoTracking()
                .Include(i => i.Materials)
                .Where(i => i.CompletedAt == null &&
                            i.InstallationDate.HasValue &&
                            i.InstallationDate.Value <= horizon)
                .ToListAsync(cancellationToken);

            var neededProductIds = upcomingInstallations
                .SelectMany(i => i.Materials)
                .Where(m => m.ProductId.HasValue)
                .Select(m => m.ProductId!.Value)
                .Distinct()
                .ToList();

            var stockByProduct = neededProductIds.Count == 0
                ? new Dictionary<int, int>()
                : await context.Inventories
                    .AsNoTracking()
                    .Where(inv => inv.ProductId.HasValue && neededProductIds.Contains(inv.ProductId.Value))
                    .GroupBy(inv => inv.ProductId!.Value)
                    .Select(g => new { ProductId = g.Key, Qty = g.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ProductId, x => x.Qty, cancellationToken);

            foreach (var inst in upcomingInstallations)
            {
                var shortages = new List<string>();
                foreach (var mat in inst.Materials.Where(m => m.ProductId.HasValue && m.Quantity > 0))
                {
                    int avail = stockByProduct.TryGetValue(mat.ProductId!.Value, out var q) ? q : 0;
                    if (avail < mat.Quantity)
                    {
                        shortages.Add($"{mat.ProductName} (Gerekli: {mat.Quantity}, Stok: {avail})");
                    }
                }

                if (shortages.Count > 0)
                {
                    alerts.Add(new SmartAlertDto(
                        SmartAlertCategory.InstallationStockShortage,
                        SmartAlertSeverity.Critical,
                        "ServiceJob",
                        inst.ServiceJobId,
                        $"Montaj #{inst.ServiceJobId} için eksik stok",
                        string.Join(", ", shortages),
                        inst.InstallationDate,
                        "Satın alma siparişi oluştur veya montajı ertele"));
                }
            }

            // 2A. SLA aşan yanıtsız iletişim talepleri
            var staleInteractions = await context.CustomerInteractions
                .AsNoTracking()
                .Where(ci => ci.IsActive &&
                             ci.Status != InteractionStatus.Completed &&
                             ci.Status != InteractionStatus.Cancelled &&
                             (ci.Status == InteractionStatus.Overdue ||
                              (ci.SnoozedUntilUtc.HasValue && ci.SnoozedUntilUtc.Value < now) ||
                              (!ci.SnoozedUntilUtc.HasValue && ci.CreatedDate < now.AddHours(-24))))
                .Select(ci => new { ci.Id, ci.Subject, Due = ci.SnoozedUntilUtc ?? ci.CreatedDate.AddHours(24) })
                .Take(50)
                .ToListAsync(cancellationToken);

            foreach (var ci in staleInteractions)
            {
                alerts.Add(new SmartAlertDto(
                    SmartAlertCategory.SlaOrHotQuoteBreach,
                    SmartAlertSeverity.Critical,
                    "CustomerInteraction",
                    ci.Id,
                    $"Yanıtsız talep SLA aşımı (#{ci.Id})",
                    string.IsNullOrWhiteSpace(ci.Subject) ? "Müşteri talebi yanıt bekliyor." : ci.Subject,
                    ci.Due,
                    "Müşteriye dönüş yap veya görev devret"));
            }

            // 2B. Onay bekleyen sıcak teklifler
            var hotQuoteCutoff = now.AddHours(-Math.Max(1, hotQuoteHours));
            var hotQuotes = await context.WorkOrderQuotations
                .AsNoTracking()
                .Where(q => q.Status == QuotationStatus.Sent &&
                            q.SentDate.HasValue &&
                            q.SentDate.Value <= hotQuoteCutoff)
                .Select(q => new { q.Id, q.ServiceJobId, q.QuotationNumber, q.SentDate, q.TotalAmount })
                .Take(50)
                .ToListAsync(cancellationToken);

            foreach (var q in hotQuotes)
            {
                alerts.Add(new SmartAlertDto(
                    SmartAlertCategory.SlaOrHotQuoteBreach,
                    SmartAlertSeverity.Warning,
                    "WorkOrderQuotation",
                    q.Id,
                    $"Sıcak teklif onay bekliyor ({q.QuotationNumber})",
                    $"İş #{q.ServiceJobId} — {q.TotalAmount:N2} ₺ tutarlı teklif {hotQuoteHours}+ saattir yanıtsız.",
                    q.SentDate,
                    "Müşteriyi takip et veya revizyon sun"));
            }

            // 3. Tedarikçi eksik / yanlış / geciken teslimat uyarıları
            var poDelayCutoff = now.AddDays(-7);
            var problematicPos = await context.PurchaseOrders
                .AsNoTracking()
                .Where(po => !po.IsDeleted &&
                             (po.Status == PurchaseStatus.PartiallyReturned ||
                              po.Status == PurchaseStatus.Returned ||
                              ((po.Status == PurchaseStatus.Ordered || po.Status == PurchaseStatus.Shipped) && po.OrderDate <= poDelayCutoff)))
                .Select(po => new { po.Id, po.InvoiceNumber, po.Status, po.OrderDate })
                .Take(50)
                .ToListAsync(cancellationToken);

            foreach (var po in problematicPos)
            {
                bool isDiscrepancy = po.Status is PurchaseStatus.PartiallyReturned or PurchaseStatus.Returned;
                alerts.Add(new SmartAlertDto(
                    SmartAlertCategory.SupplierDeliveryDiscrepancy,
                    isDiscrepancy ? SmartAlertSeverity.Critical : SmartAlertSeverity.Warning,
                    "PurchaseOrder",
                    po.Id,
                    isDiscrepancy ? $"Tedarikçi eksik/yanlış teslimat (PO #{po.Id})" : $"Tedarikçi teslimatı gecikti (PO #{po.Id})",
                    isDiscrepancy
                        ? $"Sipariş #{po.Id} eksik/hatalı ürün nedeniyle kısmi veya tam iade durumunda."
                        : $"Sipariş #{po.Id} ({po.OrderDate:dd.MM.yyyy}) 7+ gündür teslim alınmadı.",
                    po.OrderDate,
                    "Tedarikçi ile eksik/geciken teslimatı doğrula"));
            }

            return Result.Success<IReadOnlyList<SmartAlertDto>>(
                alerts.OrderByDescending(a => a.Severity).ThenBy(a => a.DueDateUtc ?? DateTime.MaxValue).ToList());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Proaktif uyarılar hesaplanırken hata oluştu.");
            return Result.Failure<IReadOnlyList<SmartAlertDto>>("Proaktif uyarılar hesaplanamadı.");
        }
    }
}
