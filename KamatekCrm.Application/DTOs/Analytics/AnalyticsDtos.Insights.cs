using System;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.DTOs.Analytics;

public sealed record AnalyticsInsightItemDto(
    string Severity, // Critical | Warn | Opportunity
    string Category,
    string Title,
    string MetricBadge,
    string Recommendation,
    string DeepLinkType, // Product | Customer | Interactions | Repair | Finance
    int EntityId,
    string EntityLabel);

public sealed record AbcProductRowDto(
    int ProductId,
    string Sku,
    string ProductName,
    string AbcClass, // A | B | C
    decimal Revenue,
    decimal? Profit,
    decimal SharePercent,
    decimal CumulativePercent,
    int QuantitySold);

public sealed record AbcClassSummaryDto(
    string AbcClass,
    int ProductCount,
    decimal TotalRevenue,
    decimal SharePercent);

public sealed record RfmCustomerRowDto(
    int CustomerId,
    string CustomerName,
    string Segment, // Şampiyon | Sadık | Riskli | Kayıp Adayı
    int RecencyDays,
    int Frequency,
    decimal Monetary,
    DateTime? LastActivityUtc);

public sealed record RfmSegmentSummaryDto(
    string Segment,
    int CustomerCount,
    decimal TotalMonetary);

public sealed record AbcRfmResultDto(
    bool CostMasked,
    IReadOnlyList<AbcClassSummaryDto> AbcSummaries,
    IReadOnlyList<AbcProductRowDto> TopAbcProducts,
    IReadOnlyList<RfmSegmentSummaryDto> RfmSummaries,
    IReadOnlyList<RfmCustomerRowDto> ActionableRfmCustomers);

public sealed record TechnicianScorecardRowDto(
    string TechnicianName,
    int CompletedJobs,
    int SlaEvaluatedJobs,
    decimal? SlaCompliancePercent,
    decimal? AvgResolutionHours,
    int RepeatFaultCount,
    decimal RepeatFaultRatePercent);

public sealed record SalesChannelScorecardRowDto(
    string ChannelLabel,
    int CompletedOrders,
    decimal NetSales,
    decimal AvgBasket,
    decimal DiscountPercent,
    int ReturnCount,
    decimal ReturnAmount,
    decimal? EstimatedGrossProfit);

public sealed record StaffScorecardsResultDto(
    bool CostMasked,
    IReadOnlyList<TechnicianScorecardRowDto> Technicians,
    IReadOnlyList<SalesChannelScorecardRowDto> SalesChannels);
