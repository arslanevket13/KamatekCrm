using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Shared.Models.Common;
using KamatekCrm.Shared.Repositories;
using Microsoft.Extensions.Logging;

namespace KamatekCrm.Infrastructure.Services;

/// <summary>
/// Unit of Work + Result tabanlı Kayıtlı Görünüm (SavedViews) servisi.
/// </summary>
public sealed class SavedViewService : ISavedViewService
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<SavedViewService> _logger;

    public SavedViewService(IUnitOfWork unitOfWork, ILogger<SavedViewService> logger)
    {
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<Result<IReadOnlyList<SavedViewDto>>> GetByModuleAsync(
        string moduleKey,
        string? currentUser = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleKey))
            return Result.Failure<IReadOnlyList<SavedViewDto>>("Modül anahtarı boş olamaz.");

        try
        {
            var repo = _unitOfWork.Repository<SavedView>();
            var user = (currentUser ?? string.Empty).Trim();
            var rows = await repo.FindAsync(v =>
                v.ModuleKey == moduleKey &&
                (v.IsShared || string.IsNullOrEmpty(user) || v.OwnerUser == user));

            var ordered = rows
                .OrderByDescending(v => v.IsDefault)
                .ThenBy(v => v.Name)
                .Select(Map)
                .ToList();

            return Result.Success<IReadOnlyList<SavedViewDto>>(ordered);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kayıtlı görünümler yüklenemedi. ModuleKey={ModuleKey}", moduleKey);
            return Result.Failure<IReadOnlyList<SavedViewDto>>("Kayıtlı görünümler yüklenemedi.");
        }
    }

    public async Task<Result<SavedViewDto>> SaveAsync(
        SaveViewRequest request,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.ModuleKey) || string.IsNullOrWhiteSpace(request.Name))
            return Result.Failure<SavedViewDto>("Modül anahtarı ve görünüm adı zorunludur.");

        try
        {
            var repo = _unitOfWork.Repository<SavedView>();
            SavedView entity;

            if (request.Id.HasValue && request.Id.Value > 0)
            {
                var existing = await repo.GetByIdAsync(request.Id.Value);
                if (existing is null)
                    return Result.Failure<SavedViewDto>("Kayıtlı görünüm bulunamadı.");

                existing.Name = request.Name.Trim();
                existing.FilterJson = string.IsNullOrWhiteSpace(request.FilterJson) ? "{}" : request.FilterJson;
                existing.SortColumn = request.SortColumn;
                existing.SortDescending = request.SortDescending;
                existing.ColumnsJson = string.IsNullOrWhiteSpace(request.ColumnsJson) ? "[]" : request.ColumnsJson;
                existing.IsDefault = request.IsDefault;
                existing.IsShared = request.IsShared;
                existing.UpdatedAtUtc = DateTime.UtcNow;
                repo.Update(existing);
                entity = existing;
            }
            else
            {
                entity = new SavedView
                {
                    ModuleKey = request.ModuleKey.Trim(),
                    Name = request.Name.Trim(),
                    OwnerUser = (request.OwnerUser ?? "Sistem").Trim(),
                    FilterJson = string.IsNullOrWhiteSpace(request.FilterJson) ? "{}" : request.FilterJson,
                    SortColumn = request.SortColumn,
                    SortDescending = request.SortDescending,
                    ColumnsJson = string.IsNullOrWhiteSpace(request.ColumnsJson) ? "[]" : request.ColumnsJson,
                    IsDefault = request.IsDefault,
                    IsShared = request.IsShared,
                    CreatedAtUtc = DateTime.UtcNow,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                await repo.AddAsync(entity);
            }

            await _unitOfWork.SaveChangesAsync();
            return Result.Success(Map(entity));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kayıtlı görünüm kaydedilemedi. ModuleKey={ModuleKey}, Name={Name}", request.ModuleKey, request.Name);
            return Result.Failure<SavedViewDto>("Kayıtlı görünüm kaydedilemedi.");
        }
    }

    public async Task<Result> DeleteAsync(int savedViewId, CancellationToken cancellationToken = default)
    {
        try
        {
            var repo = _unitOfWork.Repository<SavedView>();
            var existing = await repo.GetByIdAsync(savedViewId);
            if (existing is null)
                return Result.Failure("Kayıtlı görünüm bulunamadı.");

            repo.Remove(existing);
            await _unitOfWork.SaveChangesAsync();
            return Result.Success();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Kayıtlı görünüm silinemedi. Id={Id}", savedViewId);
            return Result.Failure("Kayıtlı görünüm silinemedi.");
        }
    }

    private static SavedViewDto Map(SavedView v) => new(
        v.Id, v.ModuleKey, v.Name, v.OwnerUser,
        v.FilterJson, v.SortColumn, v.SortDescending, v.ColumnsJson,
        v.IsDefault, v.IsShared);
}
