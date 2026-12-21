using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public enum DraftSegmentType
{
    ExpiringWarranty,
    Dormant60d,
    OpenQuote
}

public sealed record CallerCardJobSummaryDto(int ServiceJobId, string Title, string Status);
public sealed record CallerCardQuoteSummaryDto(int QuoteId, string QuoteNumber, decimal GrandTotal, string Status);

public sealed record CallerCardDto(
    int CustomerId,
    string FullName,
    string PhoneDisplay,
    bool DoNotContact,
    decimal OpenReceivableBalance,
    bool HasOverdueBalance,
    IReadOnlyList<CallerCardJobSummaryDto> OpenJobs,
    IReadOnlyList<CallerCardQuoteSummaryDto> OpenQuotes,
    string? LatestInteractionSummary);

public sealed record SegmentedDraftRowDto(
    int CustomerId,
    string CustomerName,
    string PhoneDisplay,
    string SegmentReason,
    string DraftMessage,
    string WhatsAppUrl,
    bool UsedClipboardFallback);

// @anchor: su4a-u09-caller-card-lookup-interface
public interface ICallerCardLookupService
{
    Task<Result<CallerCardDto?>> LookupByPhoneAsync(
        string? rawPhone,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<SegmentedDraftRowDto>>> GetSegmentedDraftQueueAsync(
        DraftSegmentType segment,
        int take = 50,
        CancellationToken ct = default);

    Task<Result<bool>> SetCustomerDoNotContactAsync(
        int customerId,
        bool doNotContact,
        string actorName,
        CancellationToken ct = default);
}
