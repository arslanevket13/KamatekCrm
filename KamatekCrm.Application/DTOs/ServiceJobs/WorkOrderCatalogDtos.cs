using System;
using System.Collections.Generic;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.ApplicationCore.DTOs.ServiceJobs;

public sealed record WorkCategoryDto(
    int Id,
    string Name,
    string ColorHex,
    string DefaultChecklistJson,
    bool IsActive,
    int DisplayOrder);

public sealed record SaveWorkCategoryRequest(
    int? Id,
    string Name,
    string ColorHex,
    string? DefaultChecklistJson,
    bool IsActive,
    int DisplayOrder);

public sealed record MaterialKitItemInput(
    int ProductId,
    int Quantity,
    int SortOrder);

public sealed record SaveMaterialKitRequest(
    int? Id,
    string Name,
    string Description,
    int? CategoryId,
    bool IsActive,
    IReadOnlyList<MaterialKitItemInput> Items);

public sealed record PrioritySlaSuggestionDto(
    JobPriority Priority,
    int RecommendedSlaHours,
    DateTime SuggestedTargetDateUtc,
    string Summary);
