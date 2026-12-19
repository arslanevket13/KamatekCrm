using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Evrensel Tamir İstasyonu dinamik cihaz kategorisi, alt cihaz tipi ve sektör paketi yönetimi.
/// </summary>
public interface IRepairTaxonomyService
{
    Task<IReadOnlyList<RepairDeviceCategoryDto>> GetActiveTaxonomyAsync(CancellationToken ct = default);

    Task<IReadOnlyList<RepairDeviceCategoryDto>> GetAllTaxonomyForAdminAsync(CancellationToken ct = default);

    Task<Result<RepairDeviceCategoryDto>> QuickCreateCategoryAsync(
        string name,
        string sectorPack = "Ozel",
        IReadOnlyList<RepairCustomFieldSchema>? customFields = null,
        IReadOnlyList<string>? commonFaults = null,
        IReadOnlyList<string>? accessories = null,
        CancellationToken ct = default);

    Task<Result<RepairDeviceTypeDto>> QuickCreateDeviceTypeAsync(
        int categoryId,
        string name,
        CancellationToken ct = default);

    Task<Result<RepairDeviceCategoryDto>> SaveCategoryAsync(
        SaveRepairCategoryRequest request,
        CancellationToken ct = default);

    Task<Result<RepairDeviceTypeDto>> SaveDeviceTypeAsync(
        SaveRepairDeviceTypeRequest request,
        CancellationToken ct = default);

    Task<Result<int>> ToggleSectorPackAsync(
        string sectorPack,
        bool isActive,
        CancellationToken ct = default);

    Task<Result<bool>> SetCategoryActiveAsync(
        int id,
        bool isActive,
        CancellationToken ct = default);
}
