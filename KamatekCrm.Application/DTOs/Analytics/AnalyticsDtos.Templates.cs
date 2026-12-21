using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Analytics;

public sealed record SavedReportTemplateDto(
    int Id,
    string Name,
    string ModuleKey,
    string PeriodKey,
    string FiltersJson,
    bool IsPinned,
    string CreatedBy,
    DateTime CreatedAtUtc);

public sealed record SaveReportTemplateRequest(
    int Id,
    string Name,
    string ModuleKey,
    string PeriodKey,
    string FiltersJson = "{}",
    bool IsPinned = false,
    string ActorName = "Sistem");

public sealed record ScheduledReportRunDto(
    long Id,
    int? TemplateId,
    DateTime PeriodStartUtc,
    DateTime PeriodEndUtc,
    string OutputFormat,
    string FilePath,
    string Status,
    string? ErrorMessage,
    DateTime ExecutedAtUtc);

public sealed record AnalyticsExecutivePdfModel(
    string PeriodLabel,
    AnalyticsWorkspaceDto Workspace,
    DateTime GeneratedAtUtc,
    string GeneratedBy);
