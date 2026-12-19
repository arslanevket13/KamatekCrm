using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Infrastructure.Services;

// @anchor: repair-taxonomy-service
/// <summary>
/// Evrensel Tamir İstasyonu dinamik kategori/cihaz tipi/sektör paketi servisi.
/// Geçmiş tamir kayıtlarını korumak için yalnızca soft-deactivate uygular.
/// </summary>
public sealed class RepairTaxonomyService : IRepairTaxonomyService
{
    private const string EventScope = "RepairTaxonomy";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
    private readonly IWorkstationDataChangeNotifier? _workstationNotifier;

    public RepairTaxonomyService(
        IDbContextFactory<AppDbContext> dbContextFactory,
        IWorkstationDataChangeNotifier? workstationNotifier = null)
    {
        _dbContextFactory = dbContextFactory;
        _workstationNotifier = workstationNotifier;
    }

    public async Task<IReadOnlyList<RepairDeviceCategoryDto>> GetActiveTaxonomyAsync(CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var categories = await db.RepairDeviceCategories
            .AsNoTracking()
            .Where(c => c.IsActive)
            .Include(c => c.DeviceTypes.Where(t => t.IsActive))
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .ToListAsync(ct);

        return categories.Select(c => MapCategory(c, activeTypesOnly: true)).ToList();
    }

    public async Task<IReadOnlyList<RepairDeviceCategoryDto>> GetAllTaxonomyForAdminAsync(CancellationToken ct = default)
    {
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var categories = await db.RepairDeviceCategories
            .AsNoTracking()
            .Include(c => c.DeviceTypes)
            .OrderBy(c => c.SortOrder)
            .ThenBy(c => c.Name)
            .ToListAsync(ct);

        return categories.Select(c => MapCategory(c, activeTypesOnly: false)).ToList();
    }

    public async Task<Result<RepairDeviceCategoryDto>> QuickCreateCategoryAsync(
        string name,
        string sectorPack = "Ozel",
        IReadOnlyList<RepairCustomFieldSchema>? customFields = null,
        IReadOnlyList<string>? commonFaults = null,
        IReadOnlyList<string>? accessories = null,
        CancellationToken ct = default)
    {
        var cleanName = name?.Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return Result.Failure<RepairDeviceCategoryDto>("Kategori adı boş olamaz.");
        }

        if (cleanName.Length > 120)
        {
            cleanName = cleanName[..120];
        }

        var cleanPack = string.IsNullOrWhiteSpace(sectorPack) ? "Ozel" : sectorPack.Trim();

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var existing = await db.RepairDeviceCategories
            .Include(c => c.DeviceTypes)
            .FirstOrDefaultAsync(c => EF.Functions.ILike(c.Name, cleanName), ct);

        if (existing is not null)
        {
            if (!existing.IsActive)
            {
                existing.IsActive = true;
                await db.SaveChangesAsync(ct);
                _workstationNotifier?.NotifyChanged(EventScope, existing.Id);
            }

            return Result.Success(MapCategory(existing, activeTypesOnly: true));
        }

        var maxSort = await db.RepairDeviceCategories.Select(c => (int?)c.SortOrder).MaxAsync(ct) ?? 0;
        var entity = new RepairDeviceCategory
        {
            Name = cleanName,
            SectorPack = cleanPack,
            IconKey = "Wrench24",
            SortOrder = maxSort + 10,
            IsActive = true,
            IsSystem = false,
            CustomFieldsJson = SerializeList(customFields),
            CommonFaultsJson = SerializeStrings(commonFaults),
            DefaultAccessoriesJson = SerializeStrings(accessories),
            CreatedAtUtc = DateTime.UtcNow
        };

        db.RepairDeviceCategories.Add(entity);
        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope, entity.Id);

        return Result.Success(MapCategory(entity, activeTypesOnly: true));
    }

    public async Task<Result<RepairDeviceTypeDto>> QuickCreateDeviceTypeAsync(
        int categoryId,
        string name,
        CancellationToken ct = default)
    {
        if (categoryId <= 0)
        {
            return Result.Failure<RepairDeviceTypeDto>("Önce geçerli bir kategori seçilmelidir.");
        }

        var cleanName = name?.Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return Result.Failure<RepairDeviceTypeDto>("Cihaz tipi adı boş olamaz.");
        }

        if (cleanName.Length > 120)
        {
            cleanName = cleanName[..120];
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var categoryExists = await db.RepairDeviceCategories.AnyAsync(c => c.Id == categoryId, ct);
        if (!categoryExists)
        {
            return Result.Failure<RepairDeviceTypeDto>("Seçilen kategori bulunamadı.");
        }

        var existing = await db.RepairDeviceTypes
            .FirstOrDefaultAsync(t => t.CategoryId == categoryId && EF.Functions.ILike(t.Name, cleanName), ct);

        if (existing is not null)
        {
            if (!existing.IsActive)
            {
                existing.IsActive = true;
                await db.SaveChangesAsync(ct);
                _workstationNotifier?.NotifyChanged(EventScope, categoryId);
            }

            return Result.Success(MapDeviceType(existing));
        }

        var maxSort = await db.RepairDeviceTypes
            .Where(t => t.CategoryId == categoryId)
            .Select(t => (int?)t.SortOrder)
            .MaxAsync(ct) ?? 0;

        var entity = new RepairDeviceType
        {
            CategoryId = categoryId,
            Name = cleanName,
            SortOrder = maxSort + 10,
            IsActive = true,
            IsSystem = false,
            ExtraFieldsJson = "[]",
            CommonFaultsJson = "[]",
            CreatedAtUtc = DateTime.UtcNow
        };

        db.RepairDeviceTypes.Add(entity);
        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope, categoryId);

        return Result.Success(MapDeviceType(entity));
    }

    public async Task<Result<RepairDeviceCategoryDto>> SaveCategoryAsync(
        SaveRepairCategoryRequest request,
        CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Name))
        {
            return Result.Failure<RepairDeviceCategoryDto>("Kategori adı zorunludur.");
        }

        var cleanName = request.Name.Trim();
        if (cleanName.Length > 120) cleanName = cleanName[..120];
        var cleanPack = string.IsNullOrWhiteSpace(request.SectorPack) ? "Ozel" : request.SectorPack.Trim();
        var cleanIcon = string.IsNullOrWhiteSpace(request.IconKey) ? "Wrench24" : request.IconKey.Trim();

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);

        RepairDeviceCategory entity;
        if (request.Id.HasValue && request.Id.Value > 0)
        {
            var found = await db.RepairDeviceCategories
                .Include(c => c.DeviceTypes)
                .FirstOrDefaultAsync(c => c.Id == request.Id.Value, ct);
            if (found is null)
            {
                return Result.Failure<RepairDeviceCategoryDto>("Güncellenecek kategori bulunamadı.");
            }

            var duplicate = await db.RepairDeviceCategories
                .AnyAsync(c => c.Id != found.Id && EF.Functions.ILike(c.Name, cleanName), ct);
            if (duplicate)
            {
                return Result.Failure<RepairDeviceCategoryDto>($"'{cleanName}' adında başka bir kategori zaten mevcut.");
            }

            entity = found;
            entity.Name = cleanName;
            entity.SectorPack = cleanPack;
            entity.IconKey = cleanIcon;
            entity.SortOrder = request.SortOrder;
            entity.IsActive = request.IsActive;
            if (request.CustomFields is not null) entity.CustomFieldsJson = SerializeList(request.CustomFields);
            if (request.CommonFaults is not null) entity.CommonFaultsJson = SerializeStrings(request.CommonFaults);
            if (request.DefaultAccessories is not null) entity.DefaultAccessoriesJson = SerializeStrings(request.DefaultAccessories);
        }
        else
        {
            var duplicate = await db.RepairDeviceCategories
                .AnyAsync(c => EF.Functions.ILike(c.Name, cleanName), ct);
            if (duplicate)
            {
                return Result.Failure<RepairDeviceCategoryDto>($"'{cleanName}' kategorisi zaten mevcut.");
            }

            entity = new RepairDeviceCategory
            {
                Name = cleanName,
                SectorPack = cleanPack,
                IconKey = cleanIcon,
                SortOrder = request.SortOrder,
                IsActive = request.IsActive,
                IsSystem = false,
                CustomFieldsJson = SerializeList(request.CustomFields),
                CommonFaultsJson = SerializeStrings(request.CommonFaults),
                DefaultAccessoriesJson = SerializeStrings(request.DefaultAccessories),
                CreatedAtUtc = DateTime.UtcNow
            };
            db.RepairDeviceCategories.Add(entity);
        }

        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope, entity.Id);
        return Result.Success(MapCategory(entity, activeTypesOnly: false));
    }

    public async Task<Result<RepairDeviceTypeDto>> SaveDeviceTypeAsync(
        SaveRepairDeviceTypeRequest request,
        CancellationToken ct = default)
    {
        if (request is null || request.CategoryId <= 0 || string.IsNullOrWhiteSpace(request.Name))
        {
            return Result.Failure<RepairDeviceTypeDto>("Kategori ve cihaz tipi adı zorunludur.");
        }

        var cleanName = request.Name.Trim();
        if (cleanName.Length > 120) cleanName = cleanName[..120];

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);

        RepairDeviceType entity;
        if (request.Id.HasValue && request.Id.Value > 0)
        {
            var found = await db.RepairDeviceTypes.FirstOrDefaultAsync(t => t.Id == request.Id.Value, ct);
            if (found is null)
            {
                return Result.Failure<RepairDeviceTypeDto>("Güncellenecek cihaz tipi bulunamadı.");
            }

            var duplicate = await db.RepairDeviceTypes
                .AnyAsync(t => t.Id != found.Id && t.CategoryId == request.CategoryId && EF.Functions.ILike(t.Name, cleanName), ct);
            if (duplicate)
            {
                return Result.Failure<RepairDeviceTypeDto>($"'{cleanName}' cihaz tipi bu kategoride zaten mevcut.");
            }

            entity = found;
            entity.Name = cleanName;
            entity.SortOrder = request.SortOrder;
            entity.IsActive = request.IsActive;
            if (request.ExtraFields is not null) entity.ExtraFieldsJson = SerializeList(request.ExtraFields);
            if (request.CommonFaults is not null) entity.CommonFaultsJson = SerializeStrings(request.CommonFaults);
        }
        else
        {
            var duplicate = await db.RepairDeviceTypes
                .AnyAsync(t => t.CategoryId == request.CategoryId && EF.Functions.ILike(t.Name, cleanName), ct);
            if (duplicate)
            {
                return Result.Failure<RepairDeviceTypeDto>($"'{cleanName}' cihaz tipi bu kategoride zaten mevcut.");
            }

            entity = new RepairDeviceType
            {
                CategoryId = request.CategoryId,
                Name = cleanName,
                SortOrder = request.SortOrder,
                IsActive = request.IsActive,
                IsSystem = false,
                ExtraFieldsJson = SerializeList(request.ExtraFields),
                CommonFaultsJson = SerializeStrings(request.CommonFaults),
                CreatedAtUtc = DateTime.UtcNow
            };
            db.RepairDeviceTypes.Add(entity);
        }

        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope, entity.CategoryId);
        return Result.Success(MapDeviceType(entity));
    }

    public async Task<Result<int>> ToggleSectorPackAsync(
        string sectorPack,
        bool isActive,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sectorPack))
        {
            return Result.Failure<int>("Sektör paketi anahtarı boş olamaz.");
        }

        var cleanPack = sectorPack.Trim();
        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var categories = await db.RepairDeviceCategories
            .Where(c => EF.Functions.ILike(c.SectorPack, cleanPack))
            .ToListAsync(ct);

        if (categories.Count == 0)
        {
            return Result.Success(0);
        }

        foreach (var cat in categories)
        {
            cat.IsActive = isActive;
        }

        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope);
        return Result.Success(categories.Count);
    }

    public async Task<Result<bool>> SetCategoryActiveAsync(
        int id,
        bool isActive,
        CancellationToken ct = default)
    {
        if (id <= 0)
        {
            return Result.Failure<bool>("Geçersiz kategori kimliği.");
        }

        await using var db = await _dbContextFactory.CreateDbContextAsync(ct);
        var category = await db.RepairDeviceCategories.FirstOrDefaultAsync(c => c.Id == id, ct);
        if (category is null)
        {
            return Result.Failure<bool>("Kategori bulunamadı.");
        }

        category.IsActive = isActive;
        await db.SaveChangesAsync(ct);
        _workstationNotifier?.NotifyChanged(EventScope, id);
        return Result.Success(true);
    }

    private static RepairDeviceCategoryDto MapCategory(RepairDeviceCategory c, bool activeTypesOnly)
    {
        var types = (c.DeviceTypes ?? Enumerable.Empty<RepairDeviceType>())
            .Where(t => !activeTypesOnly || t.IsActive)
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.Name)
            .Select(MapDeviceType)
            .ToList();

        return new RepairDeviceCategoryDto(
            c.Id,
            c.Name,
            c.SectorPack,
            c.IconKey,
            c.SortOrder,
            c.IsActive,
            c.IsSystem,
            DeserializeFields(c.CustomFieldsJson),
            DeserializeStrings(c.CommonFaultsJson),
            DeserializeStrings(c.DefaultAccessoriesJson),
            types);
    }

    private static RepairDeviceTypeDto MapDeviceType(RepairDeviceType t) => new(
        t.Id,
        t.CategoryId,
        t.Name,
        t.SortOrder,
        t.IsActive,
        t.IsSystem,
        DeserializeFields(t.ExtraFieldsJson),
        DeserializeStrings(t.CommonFaultsJson));

    private static IReadOnlyList<RepairCustomFieldSchema> DeserializeFields(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<RepairCustomFieldSchema>();
        try
        {
            return JsonSerializer.Deserialize<List<RepairCustomFieldSchema>>(json, JsonOptions)
                ?? (IReadOnlyList<RepairCustomFieldSchema>)Array.Empty<RepairCustomFieldSchema>();
        }
        catch (JsonException)
        {
            return Array.Empty<RepairCustomFieldSchema>();
        }
    }

    private static IReadOnlyList<string> DeserializeStrings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<string>();
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json, JsonOptions)
                ?? (IReadOnlyList<string>)Array.Empty<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }

    private static string SerializeList(IReadOnlyList<RepairCustomFieldSchema>? fields) =>
        fields is { Count: > 0 } ? JsonSerializer.Serialize(fields) : "[]";

    private static string SerializeStrings(IReadOnlyList<string>? items)
    {
        if (items is null || items.Count == 0) return "[]";
        var cleaned = items
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return cleaned.Count > 0 ? JsonSerializer.Serialize(cleaned) : "[]";
    }
}
