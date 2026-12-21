using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record CustomerNbaItemDto(
    int PriorityScore,
    string CategoryKey,
    string Title,
    string DetailText,
    string SuggestedActionKey,
    int? TargetEntityId,
    string? SuggestedMessageText);

public sealed record ChurnRiskCustomerDto(
    int CustomerId,
    string FullName,
    string PhoneDisplay,
    decimal TotalSpent,
    DateTime? LastInteractionDateUtc,
    int DaysSinceLastActivity,
    string RiskLevel,
    string WinBackMessageText);

// @anchor: su2a-u06-customer-intelligence-interface
public interface ICustomerIntelligenceService
{
    Task<Result<IReadOnlyList<CustomerNbaItemDto>>> GetCustomerNextBestActionsAsync(
        int customerId,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<ChurnRiskCustomerDto>>> GetChurnRiskCustomersAsync(
        int inactiveDays = 180,
        int take = 50,
        CancellationToken ct = default);
}
