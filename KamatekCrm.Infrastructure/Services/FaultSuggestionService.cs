using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Enums;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: su3a-u05-fault-suggestion-service
public sealed class FaultSuggestionService : IFaultSuggestionService
{
    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;

    public FaultSuggestionService(IDbContextFactory<AppDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
    }

    public async Task<Result<FaultSuggestionResultDto>> GetSuggestionsForIntakeAsync(
        string? category,
        string? brandOrModel,
        string? symptomText,
        CancellationToken ct = default)
    {
        var cutoffUtc = DateTime.UtcNow.AddDays(-365);
        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var query = ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted
                        && j.Status == JobStatus.Completed
                        && j.CompletedDate.HasValue
                        && j.CompletedDate.Value >= cutoffUtc);

        if (!string.IsNullOrWhiteSpace(brandOrModel))
        {
            var token = brandOrModel.Trim().ToUpperInvariant();
            query = query.Where(j =>
                (j.DeviceBrand != null && j.DeviceBrand.ToUpper().Contains(token))
                || (j.DeviceModel != null && j.DeviceModel.ToUpper().Contains(token)));
        }

        if (!string.IsNullOrWhiteSpace(symptomText))
        {
            var sym = symptomText.Trim().ToUpperInvariant();
            query = query.Where(j => j.Title.ToUpper().Contains(sym) || j.Description.ToUpper().Contains(sym));
        }

        var jobs = await query
            .OrderByDescending(j => j.CompletedDate)
            .Select(j => new { j.Id, j.Title, j.StartedAt, j.CompletedDate })
            .Take(120)
            .ToListAsync(ct);

        if (jobs.Count == 0)
            return Result.Success(new FaultSuggestionResultDto(0, null, false, Array.Empty<string>(), Array.Empty<FaultPartSuggestionDto>()));

        var durations = jobs
            .Where(j => j.StartedAt.HasValue && j.CompletedDate.HasValue)
            .Select(j => (int)(j.CompletedDate!.Value - j.StartedAt!.Value).TotalMinutes)
            .Where(m => m >= 5 && m <= 1440)
            .OrderBy(m => m)
            .ToList();

        int? median = durations.Count > 0 ? durations[durations.Count / 2] : null;

        var commonFaults = jobs
            .GroupBy(j => j.Title.Trim())
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Take(5)
            .ToList();

        var jobIds = jobs.Select(j => j.Id).ToList();
        var commonParts = await ctx.ServiceJobItems.AsNoTracking()
            .Where(i => i.ServiceJobId.HasValue && jobIds.Contains(i.ServiceJobId.Value) && i.ProductId.HasValue && i.Product != null)
            .GroupBy(i => new { ProductId = i.ProductId!.Value, i.Product!.ProductName })
            .Select(g => new FaultPartSuggestionDto(g.Key.ProductId, g.Key.ProductName, g.Count()))
            .OrderByDescending(p => p.UsageCount)
            .Take(5)
            .ToListAsync(ct);

        return Result.Success(new FaultSuggestionResultDto(
            jobs.Count,
            median,
            jobs.Count >= 2,
            commonFaults,
            commonParts));
    }

    public string SerializeChecklist(IntakeChecklistDto checklist)
        => JsonSerializer.Serialize(checklist ?? new IntakeChecklistDto());

    public IntakeChecklistDto DeserializeChecklist(string? jsonOrText)
    {
        if (string.IsNullOrWhiteSpace(jsonOrText))
            return new IntakeChecklistDto();

        try
        {
            if (jsonOrText.TrimStart().StartsWith("{", StringComparison.Ordinal))
                return JsonSerializer.Deserialize<IntakeChecklistDto>(jsonOrText) ?? new IntakeChecklistDto();
        }
        catch (JsonException)
        {
            // Eski düz metin aksesuar notu olarak devam et
        }

        return new IntakeChecklistDto(Notes: jsonOrText.Trim());
    }

    public async Task<Result<IReadOnlyList<OverdueUnapprovedRepairDto>>> GetOverdueUnapprovedRepairsAsync(
        int thresholdHours = 48,
        CancellationToken ct = default)
    {
        var nowUtc = DateTime.UtcNow;
        var cutoffUtc = nowUtc.AddHours(-Math.Max(1, thresholdHours));

        await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);

        var rows = await ctx.ServiceJobs.AsNoTracking()
            .Where(j => !j.IsDeleted
                        && j.Status == JobStatus.WaitingForApproval
                        && j.CreatedDate <= cutoffUtc)
            .OrderBy(j => j.CreatedDate)
            .Select(j => new
            {
                j.Id,
                j.Title,
                CustomerName = j.Customer != null ? j.Customer.FullName : "Bilinmiyor",
                CustomerPhone = j.Customer != null ? j.Customer.PhoneNumber : null,
                j.CreatedDate
            })
            .Take(100)
            .ToListAsync(ct);

        var result = rows.Select(r => new OverdueUnapprovedRepairDto(
            r.Id,
            r.Title,
            r.CustomerName,
            r.CustomerPhone,
            r.CreatedDate.ToLocalTime(),
            (int)(nowUtc - r.CreatedDate).TotalHours)).ToList();

        return Result.Success<IReadOnlyList<OverdueUnapprovedRepairDto>>(result);
    }
}
