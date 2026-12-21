using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su4a-u09-caller-card-lookup-service
public sealed class CallerCardLookupService : ICallerCardLookupService
{
    private const int MaxSafeWaUrlLength = 2000;
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IPersonalDataProtectionService? _pdp;
    private readonly IWorkstationDataChangeNotifier? _notifier;

    public CallerCardLookupService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IPersonalDataProtectionService? pdp = null,
        IWorkstationDataChangeNotifier? notifier = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _pdp = pdp;
        _notifier = notifier;
    }

    public async Task<Result<CallerCardDto?>> LookupByPhoneAsync(string? rawPhone, CancellationToken ct = default)
    {
        var digits = new string((rawPhone ?? string.Empty).Where(char.IsDigit).ToArray());
        if (digits.Length < 7)
            return Result.Failure<CallerCardDto?>("Geçerli bir telefon numarası girin (en az 7 rakam).");

        var last10 = digits.Length > 10 ? digits[^10..] : digits;
        var last7 = digits[^7..];

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var candidates = await ctx.Customers.AsNoTracking()
            .Where(c => !c.IsDeleted && c.PhoneNumber != null && c.PhoneNumber.Contains(last7))
            .Select(c => new { c.Id, c.FullName, c.PhoneNumber, c.DoNotContact })
            .Take(20)
            .ToListAsync(ct);

        var customer = candidates.FirstOrDefault(c =>
        {
            var cd = new string((c.PhoneNumber ?? string.Empty).Where(char.IsDigit).ToArray());
            return cd.EndsWith(last10, StringComparison.Ordinal) || cd.EndsWith(last7, StringComparison.Ordinal);
        });

        if (customer is null)
            return Result.Success<CallerCardDto?>(null);

        var nowUtc = DateTime.UtcNow;
        var openBalance = await ctx.Transactions.AsNoTracking()
            .Where(t => t.CustomerId == customer.Id && !t.IsReversed && t.Type == TransactionType.Debt && t.RemainingAmount > 0m)
            .SumAsync(t => (decimal?)t.RemainingAmount, ct) ?? 0m;

        var hasOverdue = await ctx.Transactions.AsNoTracking()
            .AnyAsync(t => t.CustomerId == customer.Id && !t.IsReversed && t.Type == TransactionType.Debt
                           && t.RemainingAmount > 0m && t.DueDateUtc.HasValue && t.DueDateUtc.Value < nowUtc, ct);

        var openJobs = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted && j.CustomerId == customer.Id
                        && j.Status != JobStatus.Completed && j.Status != JobStatus.Cancelled && j.Status != JobStatus.Delivered)
            .OrderByDescending(j => j.CreatedDate)
            .Select(j => new CallerCardJobSummaryDto(j.Id, j.Title, j.Status.ToString()))
            .Take(5)
            .ToListAsync(ct);

        var openQuotes = await ctx.Quotes.AsNoTracking()
            .Where(q => !q.IsDeleted && q.CustomerId == customer.Id && q.ConvertedSalesOrderId == null
                        && (q.Status == QuoteStatus.Draft || q.Status == QuoteStatus.Sent))
            .OrderByDescending(q => q.Date)
            .Select(q => new CallerCardQuoteSummaryDto(q.Id, q.QuoteNumber, q.GrandTotal, q.Status.ToString()))
            .Take(5)
            .ToListAsync(ct);

        var latestInt = await ctx.CustomerInteractions.AsNoTracking()
            .Where(i => i.IsActive && i.CustomerId == customer.Id)
            .OrderByDescending(i => i.CreatedDate)
            .Select(i => new { i.Subject, i.CreatedDate })
            .FirstOrDefaultAsync(ct);

        var phoneDisplay = _pdp is not null ? _pdp.Protect(customer.PhoneNumber, PersonalDataKind.Phone) : customer.PhoneNumber;
        var summary = latestInt is not null
            ? $"{latestInt.CreatedDate.ToLocalTime():dd.MM.yyyy}: {latestInt.Subject}"
            : null;

        return Result.Success<CallerCardDto?>(new CallerCardDto(
            customer.Id, customer.FullName, phoneDisplay, customer.DoNotContact,
            openBalance, hasOverdue, openJobs, openQuotes, summary));
    }

    public async Task<Result<IReadOnlyList<SegmentedDraftRowDto>>> GetSegmentedDraftQueueAsync(
        DraftSegmentType segment,
        int take = 50,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var limit = Math.Clamp(take, 1, 200);
        var rows = new List<SegmentedDraftRowDto>();
        var canViewPhone = _pdp?.CanView(PersonalDataKind.Phone) ?? true;

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        if (segment == DraftSegmentType.ExpiringWarranty)
        {
            var soonUtc = nowUtc.AddDays(30);
            var assets = await ctx.CustomerAssets.AsNoTracking()
                .Where(a => a.CustomerId.HasValue
                            && a.WarrantyEndDateUtc.HasValue
                            && a.WarrantyEndDateUtc.Value >= nowUtc.AddDays(-7)
                            && a.WarrantyEndDateUtc.Value <= soonUtc
                            && !a.Customer!.IsDeleted
                            && !a.Customer.DoNotContact)
                .OrderBy(a => a.WarrantyEndDateUtc)
                .Select(a => new
                {
                    CustomerId = a.CustomerId!.Value,
                    CustomerName = a.Customer!.FullName,
                    Phone = a.Customer.PhoneNumber,
                    a.Brand,
                    a.Model,
                    End = a.WarrantyEndDateUtc!.Value
                })
                .Take(limit)
                .ToListAsync(ct);

            foreach (var a in assets)
            {
                var msg = $"Merhaba {a.CustomerName}, {a.Brand} {a.Model} cihazınızın garanti süresi {a.End.ToLocalTime():dd.MM.yyyy} tarihinde sona ermektedir. Bakım için bize ulaşabilirsiniz.";
                rows.Add(BuildDraftRow(a.CustomerId, a.CustomerName, a.Phone, $"Garanti: {a.End.ToLocalTime():dd.MM.yyyy}", msg, canViewPhone));
            }
        }
        else if (segment == DraftSegmentType.Dormant60d)
        {
            var cutoff = nowUtc.AddDays(-60);
            var dormant = await ctx.Customers.AsNoTracking()
                .Where(c => !c.IsDeleted && !c.DoNotContact && c.TotalSpent > 0m
                            && (c.LastInteractionDate == null || c.LastInteractionDate < cutoff))
                .OrderByDescending(c => c.TotalSpent)
                .Select(c => new { c.Id, c.FullName, c.PhoneNumber, c.LastInteractionDate })
                .Take(limit)
                .ToListAsync(ct);

            foreach (var c in dormant)
            {
                var reason = c.LastInteractionDate.HasValue
                    ? $"{(int)(nowUtc - c.LastInteractionDate.Value).TotalDays} gündür pasif"
                    : "Etkileşim kaydı yok";
                var msg = $"Merhaba {c.FullName}, Kamatek olarak uzun süredir görüşemedik. Sistemlerinizin ücretsiz kontrolü için memnuniyetle yardımcı olabiliriz.";
                rows.Add(BuildDraftRow(c.Id, c.FullName, c.PhoneNumber, reason, msg, canViewPhone));
            }
        }
        else
        {
            var cutoff = nowUtc.AddDays(-3);
            var quotes = await ctx.Quotes.AsNoTracking()
                .Where(q => !q.IsDeleted && q.CustomerId.HasValue && q.ConvertedSalesOrderId == null
                            && (q.Status == QuoteStatus.Draft || q.Status == QuoteStatus.Sent)
                            && q.Date <= cutoff
                            && !q.Customer!.IsDeleted
                            && !q.Customer.DoNotContact)
                .OrderByDescending(q => q.GrandTotal)
                .Select(q => new
                {
                    CustomerId = q.CustomerId!.Value,
                    CustomerName = q.Customer!.FullName,
                    Phone = q.Customer.PhoneNumber,
                    q.QuoteNumber,
                    q.GrandTotal
                })
                .Take(limit)
                .ToListAsync(ct);

            foreach (var q in quotes)
            {
                var msg = $"Merhaba {q.CustomerName}, {q.QuoteNumber} numaralı ({q.GrandTotal:N2} ₺) teklifimiz hakkında sorularınız varsa memnuniyetle yanıtlayabiliriz.";
                rows.Add(BuildDraftRow(q.CustomerId, q.CustomerName, q.Phone, $"Teklif: {q.QuoteNumber}", msg, canViewPhone));
            }
        }

        return Result.Success<IReadOnlyList<SegmentedDraftRowDto>>(rows);
    }

    public async Task<Result<bool>> SetCustomerDoNotContactAsync(
        int customerId,
        bool doNotContact,
        string actorName,
        CancellationToken ct = default)
    {
        if (customerId <= 0)
            return Result.Failure<bool>("Geçerli bir müşteri seçilmelidir.");

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
        var customer = await ctx.Customers.FirstOrDefaultAsync(c => c.Id == customerId && !c.IsDeleted, ct);
        if (customer is null)
            return Result.Failure<bool>("Müşteri bulunamadı.");

        customer.DoNotContact = doNotContact;
        ctx.ActivityLogs.Add(new ActivityLog
        {
            Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
            ActionType = "DoNotContact",
            Action = doNotContact ? "İletişim İzni Kapatıldı" : "İletişim İzni Açıldı",
            EntityName = "Customer",
            RecordId = customerId.ToString(),
            Description = $"{customer.FullName} için DoNotContact={doNotContact}.",
            Timestamp = DateTime.UtcNow
        });

        await ctx.SaveChangesAsync(ct);
        _notifier?.NotifyChanged("Customers", customerId);
        _notifier?.NotifyChanged("Interactions", customerId);
        return Result.Success(doNotContact);
    }

    private SegmentedDraftRowDto BuildDraftRow(int customerId, string name, string rawPhone, string reason, string msg, bool canViewPhone)
    {
        var phoneDisplay = _pdp is not null ? _pdp.Protect(rawPhone, PersonalDataKind.Phone) : rawPhone;
        var norm = canViewPhone ? NormalizeTrPhone(rawPhone) : null;
        var encoded = Uri.EscapeDataString(msg);
        var url = string.IsNullOrWhiteSpace(norm) ? $"https://wa.me/?text={encoded}" : $"https://wa.me/{norm}?text={encoded}";

        var fallback = url.Length > MaxSafeWaUrlLength;
        if (fallback)
            url = string.IsNullOrWhiteSpace(norm) ? "https://wa.me/" : $"https://wa.me/{norm}";

        return new SegmentedDraftRowDto(customerId, name, phoneDisplay, reason, msg, url, fallback);
    }

    private static string? NormalizeTrPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (digits.Length < 10) return null;
        if (digits.StartsWith("0090", StringComparison.Ordinal)) digits = digits[2..];
        if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length == 11) digits = "90" + digits[1..];
        else if (digits.Length == 10 && digits.StartsWith("5", StringComparison.Ordinal)) digits = "90" + digits;
        return digits.Length >= 10 ? digits : null;
    }
}
