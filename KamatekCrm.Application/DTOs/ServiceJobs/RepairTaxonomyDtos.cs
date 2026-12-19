using System.Collections.Generic;
using KamatekCrm.Shared.Models;

namespace KamatekCrm.ApplicationCore.DTOs.ServiceJobs;

public sealed record RepairDeviceTypeDto(
    int Id,
    int CategoryId,
    string Name,
    int SortOrder,
    bool IsActive,
    bool IsSystem,
    IReadOnlyList<RepairCustomFieldSchema> ExtraFields,
    IReadOnlyList<string> CommonFaults);

public sealed record RepairDeviceCategoryDto(
    int Id,
    string Name,
    string SectorPack,
    string IconKey,
    int SortOrder,
    bool IsActive,
    bool IsSystem,
    IReadOnlyList<RepairCustomFieldSchema> CustomFields,
    IReadOnlyList<string> CommonFaults,
    IReadOnlyList<string> DefaultAccessories,
    IReadOnlyList<RepairDeviceTypeDto> DeviceTypes);

public sealed record SaveRepairCategoryRequest(
    int? Id,
    string Name,
    string SectorPack,
    string? IconKey,
    int SortOrder,
    bool IsActive,
    IReadOnlyList<RepairCustomFieldSchema>? CustomFields = null,
    IReadOnlyList<string>? CommonFaults = null,
    IReadOnlyList<string>? DefaultAccessories = null);

public sealed record SaveRepairDeviceTypeRequest(
    int? Id,
    int CategoryId,
    string Name,
    int SortOrder,
    bool IsActive,
    IReadOnlyList<RepairCustomFieldSchema>? ExtraFields = null,
    IReadOnlyList<string>? CommonFaults = null);
