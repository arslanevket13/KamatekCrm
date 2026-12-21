using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Analitik &amp; Raporlar AN3A — Kayıtlı Rapor Şablonları CRUD ve Zamanlanmış Paket geçmişi.
/// </summary>
// @anchor: analytics-templates-an3a
public sealed partial class AnalyticsReadService
{
    public async Task<Result<IReadOnlyList<SavedReportTemplateDto>>> GetTemplatesAsync(CancellationToken ct = default)
    {
        try
        {
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            var rows = await ctx.SavedReportTemplates.AsNoTracking()
                .OrderByDescending(t => t.IsPinned)
                .ThenByDescending(t => t.CreatedAtUtc)
                .Take(100)
                .Select(t => new SavedReportTemplateDto(
                    t.Id, t.Name, t.ModuleKey, t.PeriodKey, t.FiltersJson, t.IsPinned, t.CreatedBy, t.CreatedAtUtc))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<SavedReportTemplateDto>>(rows);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<SavedReportTemplateDto>>($"Rapor şablonları okunamadı: {ex.Message}");
        }
    }

    public async Task<Result<SavedReportTemplateDto>> SaveTemplateAsync(
        SaveReportTemplateRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<SavedReportTemplateDto>("Şablon adı zorunludur.");

        try
        {
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            SavedReportTemplate entity;
            if (request.Id > 0)
            {
                entity = await ctx.SavedReportTemplates.SingleOrDefaultAsync(t => t.Id == request.Id, ct)
                    ?? throw new InvalidOperationException("Rapor şablonu bulunamadı.");
            }
            else
            {
                entity = new SavedReportTemplate
                {
                    CreatedBy = string.IsNullOrWhiteSpace(request.ActorName) ? "Sistem" : request.ActorName.Trim(),
                    CreatedAtUtc = DateTime.UtcNow
                };
                ctx.SavedReportTemplates.Add(entity);
            }

            entity.Name = request.Name.Trim();
            entity.ModuleKey = string.IsNullOrWhiteSpace(request.ModuleKey) ? "Summary" : request.ModuleKey.Trim();
            entity.PeriodKey = string.IsNullOrWhiteSpace(request.PeriodKey) ? "Month" : request.PeriodKey.Trim();
            entity.FiltersJson = string.IsNullOrWhiteSpace(request.FiltersJson) ? "{}" : request.FiltersJson;
            entity.IsPinned = request.IsPinned;

            await ctx.SaveChangesAsync(ct);
            return Result.Success(new SavedReportTemplateDto(
                entity.Id, entity.Name, entity.ModuleKey, entity.PeriodKey, entity.FiltersJson,
                entity.IsPinned, entity.CreatedBy, entity.CreatedAtUtc));
        }
        catch (Exception ex)
        {
            return Result.Failure<SavedReportTemplateDto>($"Rapor şablonu kaydedilemedi: {ex.Message}");
        }
    }

    public async Task<Result> TogglePinTemplateAsync(int templateId, CancellationToken ct = default)
    {
        try
        {
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            var entity = await ctx.SavedReportTemplates.SingleOrDefaultAsync(t => t.Id == templateId, ct);
            if (entity is null) return Result.Failure("Şablon bulunamadı.");
            entity.IsPinned = !entity.IsPinned;
            await ctx.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Şablon sabitleme güncellenemedi: {ex.Message}");
        }
    }

    public async Task<Result> DeleteTemplateAsync(int templateId, CancellationToken ct = default)
    {
        try
        {
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            var entity = await ctx.SavedReportTemplates.SingleOrDefaultAsync(t => t.Id == templateId, ct);
            if (entity is null) return Result.Failure("Şablon bulunamadı.");
            ctx.SavedReportTemplates.Remove(entity);
            await ctx.SaveChangesAsync(ct);
            return Result.Success();
        }
        catch (Exception ex)
        {
            return Result.Failure($"Şablon silinemedi: {ex.Message}");
        }
    }

    public async Task<Result<IReadOnlyList<ScheduledReportRunDto>>> GetRecentScheduledRunsAsync(
        int take = 20,
        CancellationToken ct = default)
    {
        try
        {
            var safeTake = Math.Clamp(take, 1, 100);
            await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
            var rows = await ctx.ScheduledReportRuns.AsNoTracking()
                .OrderByDescending(r => r.ExecutedAtUtc)
                .Take(safeTake)
                .Select(r => new ScheduledReportRunDto(
                    r.Id, r.TemplateId, r.PeriodStartUtc, r.PeriodEndUtc,
                    r.OutputFormat, r.FilePath, r.Status, r.ErrorMessage, r.ExecutedAtUtc))
                .ToListAsync(ct);
            return Result.Success<IReadOnlyList<ScheduledReportRunDto>>(rows);
        }
        catch (Exception ex)
        {
            return Result.Failure<IReadOnlyList<ScheduledReportRunDto>>($"Rapor çalışma geçmişi okunamadı: {ex.Message}");
        }
    }
}
