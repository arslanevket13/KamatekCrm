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

// @anchor: su2a-u06-customer-intelligence-service
public sealed class CustomerIntelligenceService : ICustomerIntelligenceService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IPersonalDataProtectionService? _pdp;

    public CustomerIntelligenceService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IPersonalDataProtectionService? pdp = null)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
        _pdp = pdp;
    }

    public async Task<Result<IReadOnlyList<CustomerNbaItemDto>>> GetCustomerNextBestActionsAsync(
        int customerId,
        CancellationToken ct = default)
    {
        if (customerId <= 0)
            return Result.Success<IReadOnlyList<CustomerNbaItemDto>>(Array.Empty<CustomerNbaItemDto>());

        var actions = new List<CustomerNbaItemDto>();
        var nowUtc = DateTime.UtcNow;
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var customer = await ctx.Customers.AsNoTracking()
            .Where(c => c.Id == customerId && !c.IsDeleted)
            .Select(c => new { c.Id, c.FullName, c.TotalSpent, c.LastInteractionDate })
            .FirstOrDefaultAsync(ct);
        if (customer is null)
            return Result.Success<IReadOnlyList<CustomerNbaItemDto>>(Array.Empty<CustomerNbaItemDto>());

        // 1. Yaklaşan / yeni biten cihaz garantisi (30 gün)
        try
        {
            var soonUtc = nowUtc.AddDays(30);
            var pastUtc = nowUtc.AddDays(-30);
            var asset = await ctx.CustomerAssets.AsNoTracking()
                .Where(a => a.CustomerId == customerId
                            && a.WarrantyEndDateUtc.HasValue
                            && a.WarrantyEndDateUtc.Value >= pastUtc
                            && a.WarrantyEndDateUtc.Value <= soonUtc)
                .OrderBy(a => a.WarrantyEndDateUtc)
                .Select(a => new { a.Id, a.Brand, a.Model, a.WarrantyEndDateUtc })
                .FirstOrDefaultAsync(ct);

            if (asset is not null)
            {
                var endLocal = asset.WarrantyEndDateUtc!.Value.ToLocalTime().ToString("dd.MM.yyyy");
                var expired = asset.WarrantyEndDateUtc.Value < nowUtc;
                actions.Add(new CustomerNbaItemDto(
                    expired ? 80 : 70,
                    "Warranty",
                    expired ? "Garanti Yeni Bitti" : "Garanti Yakında Bitiyor",
                    $"{asset.Brand} {asset.Model} — {endLocal}",
                    "OpenInteraction",
                    asset.Id,
                    $"Merhaba {customer.FullName}, cihazınızın ({asset.Brand} {asset.Model}) garanti süresi {endLocal} tarihinde {(expired ? "sona ermiştir" : "dolacaktır")}. Bakım/uzatma için yardımcı olabiliriz."));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"NBA warranty check failed for customer {customerId}: {ex.Message}");
        }

        // 2. 3 günden eski açık teklifler
        try
        {
            var quoteCutoff = nowUtc.AddDays(-3);
            var openQuote = await ctx.Quotes.AsNoTracking()
                .Where(q => !q.IsDeleted
                            && q.CustomerId == customerId
                            && q.ConvertedSalesOrderId == null
                            && (q.Status == QuoteStatus.Draft || q.Status == QuoteStatus.Sent)
                            && q.Date <= quoteCutoff)
                .OrderByDescending(q => q.GrandTotal)
                .Select(q => new { q.Id, q.QuoteNumber, q.GrandTotal, q.Date })
                .FirstOrDefaultAsync(ct);

            if (openQuote is not null)
            {
                var ageDays = (int)(nowUtc - openQuote.Date).TotalDays;
                actions.Add(new CustomerNbaItemDto(
                    85,
                    "OpenQuote",
                    $"Açık Teklif Takibi ({openQuote.QuoteNumber})",
                    $"{ageDays} gündür bekliyor · {openQuote.GrandTotal:N2} ₺",
                    "OpenQuote",
                    openQuote.Id,
                    $"Merhaba {customer.FullName}, {openQuote.QuoteNumber} numaralı teklifimiz hakkında sorularınız varsa memnuniyetle yanıtlayabiliriz."));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"NBA quote check failed for customer {customerId}: {ex.Message}");
        }

        // 3. Geciken cari borç
        try
        {
            var overdue = await ctx.Transactions.AsNoTracking()
                .Where(t => t.CustomerId == customerId
                            && !t.IsReversed
                            && t.Type == TransactionType.Debt
                            && t.RemainingAmount > 0m
                            && t.DueDateUtc.HasValue
                            && t.DueDateUtc.Value < nowUtc)
                .SumAsync(t => (decimal?)t.RemainingAmount, ct) ?? 0m;

            if (overdue > 0m)
            {
                actions.Add(new CustomerNbaItemDto(
                    95,
                    "OverdueBalance",
                    "Gecikmiş Bakiye",
                    $"{overdue:N2} ₺ vadesi geçmiş alacak",
                    "CollectPayment",
                    customerId,
                    $"Merhaba {customer.FullName}, {overdue:N2} ₺ tutarındaki vadesi geçmiş bakiyenizi hatırlatmak isteriz."));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"NBA overdue check failed for customer {customerId}: {ex.Message}");
        }

        // 4. Pasif müşteri kazanım
        if (customer.TotalSpent > 0m && (!customer.LastInteractionDate.HasValue || customer.LastInteractionDate.Value < nowUtc.AddDays(-90)))
        {
            var days = customer.LastInteractionDate.HasValue ? (int)(nowUtc - customer.LastInteractionDate.Value).TotalDays : 999;
            actions.Add(new CustomerNbaItemDto(
                55,
                "Dormant",
                "Uzun Süredir İşlem Yok",
                days == 999 ? "Etkileşim tarihi kayıtlı değil" : $"{days} gündür yeni işlem yok",
                "OpenInteraction",
                customerId,
                $"Merhaba {customer.FullName}, uzun süredir görüşemedik. Sistemlerinizle ilgili bakım veya yeni ihtiyaçlarınız için buradayız."));
        }

        return Result.Success<IReadOnlyList<CustomerNbaItemDto>>(actions.OrderByDescending(a => a.PriorityScore).ToList());
    }

    public async Task<Result<IReadOnlyList<ChurnRiskCustomerDto>>> GetChurnRiskCustomersAsync(
        int inactiveDays = 180,
        int take = 50,
        CancellationToken ct = default)
    {
        // CustomersController.GetChurnRisk() ile aynı eşikler (varsayılan ~6 ay = 180 gün, >365 gün Yüksek risk)
        var nowUtc = DateTime.UtcNow;
        var cutoff = nowUtc.AddDays(-Math.Max(30, inactiveDays));
        var highRiskCutoff = nowUtc.AddYears(-1);
        var limit = Math.Clamp(take, 1, 200);

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var rows = await ctx.Customers.AsNoTracking()
            .Where(c => !c.IsDeleted
                        && c.TotalSpent > 0m
                        && (c.LastInteractionDate == null || c.LastInteractionDate < cutoff))
            .OrderByDescending(c => c.TotalSpent)
            .Take(limit)
            .Select(c => new
            {
                c.Id,
                c.FullName,
                c.PhoneNumber,
                c.TotalSpent,
                c.LastInteractionDate
            })
            .ToListAsync(ct);

        var result = rows.Select(c =>
        {
            var days = c.LastInteractionDate.HasValue ? (int)(nowUtc - c.LastInteractionDate.Value).TotalDays : 999;
            var risk = !c.LastInteractionDate.HasValue || c.LastInteractionDate.Value < highRiskCutoff ? "Yüksek" : "Orta";
            var phoneDisplay = _pdp is not null ? _pdp.Protect(c.PhoneNumber, PersonalDataKind.Phone) : c.PhoneNumber;
            var msg = $"Merhaba {c.FullName}, Kamatek olarak sizi yeniden aramızda görmekten mutluluk duyarız. Mevcut sistemleriniz için ücretsiz kontrol veya yeni ihtiyaçlarınızda özel teklif sunabiliriz.";
            return new ChurnRiskCustomerDto(c.Id, c.FullName, phoneDisplay, c.TotalSpent, c.LastInteractionDate, days, risk, msg);
        }).ToList();

        return Result.Success<IReadOnlyList<ChurnRiskCustomerDto>>(result);
    }
}
