using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Analytics;

public sealed record AnalyticsKpiDto(
    string Key,
    string Title,
    decimal Value,
    decimal PreviousValue,
    decimal? DeltaPercent,
    string Unit,
    bool IsMasked = false);

public sealed record AnalyticsTrendPointDto(
    DateTime PeriodDateLocal,
    string Label,
    decimal Value,
    decimal SecondaryValue = 0m);

public sealed record AnalyticsBreakdownItemDto(
    string Key,
    string Label,
    decimal Value,
    int Count);

public sealed record AnalyticsWorkspaceDto(
    DateTime StartUtc,
    DateTime EndUtc,
    DateTime PreviousStartUtc,
    DateTime PreviousEndUtc,
    string ModuleKey,
    bool CostMasked,
    decimal NetSales,
    decimal PreviousNetSales,
    decimal? NetSalesDeltaPercent,
    decimal SalesReturnsTotal,
    decimal OperatingIncome,
    decimal OperatingExpense,
    decimal NetOperatingProfit,
    decimal? GrossCostOfGoods,
    decimal? GrossProfit,
    decimal? GrossMarginPercent,
    decimal? StockCostValue,
    decimal StockRetailValue,
    int TotalServiceJobs,
    int CompletedServiceJobs,
    double ServiceSuccessRate,
    IReadOnlyList<AnalyticsKpiDto> Kpis,
    IReadOnlyList<AnalyticsTrendPointDto> CompletedJobsTrend,
    IReadOnlyList<AnalyticsTrendPointDto> NetSalesTrend,
    IReadOnlyList<AnalyticsBreakdownItemDto> JobCategoryBreakdown,
    IReadOnlyList<AnalyticsBreakdownItemDto> TopTechnicians);
