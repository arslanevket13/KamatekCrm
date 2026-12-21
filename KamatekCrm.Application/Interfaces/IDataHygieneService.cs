using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record DataHygieneFindingDto(
    string CategoryKey,
    string CategoryTitle,
    string EntityType,
    int EntityId,
    string DisplayTitle,
    string DetailText,
    string Severity);

public sealed record DataHygieneCategorySummaryDto(
    string CategoryKey,
    string CategoryTitle,
    int TotalCount,
    string Severity);

public sealed record DataHygieneReportDto(
    DateTime ScannedAtUtc,
    int TotalIssueCount,
    int CriticalCount,
    bool CostMasked,
    IReadOnlyList<DataHygieneCategorySummaryDto> Categories,
    IReadOnlyList<DataHygieneFindingDto> Findings);

// @anchor: su1a-u12-data-hygiene-interface
public interface IDataHygieneService
{
    Task<Result<DataHygieneReportDto>> RunDiagnosticScanAsync(CancellationToken ct = default);
}
