using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;

namespace KamatekCrm.ApplicationCore.Interfaces;

public sealed record FaultPartSuggestionDto(
    int ProductId,
    string ProductName,
    int UsageCount);

public sealed record FaultSuggestionResultDto(
    int SampleCount,
    int? MedianDurationMinutes,
    bool HasSufficientSamples,
    IReadOnlyList<string> CommonFaults,
    IReadOnlyList<FaultPartSuggestionDto> CommonParts);

public sealed record IntakeChecklistDto(
    bool HasCharger = false,
    bool HasCable = false,
    bool HasBagOrCase = false,
    bool HasLiquidDamage = false,
    bool HasScreenScratches = false,
    bool PowerOnTested = false,
    bool HasExistingPhotos = false,
    string? Notes = null);

public sealed record OverdueUnapprovedRepairDto(
    int ServiceJobId,
    string Title,
    string CustomerName,
    string? CustomerPhone,
    DateTime CreatedDateLocal,
    int WaitingHours);

// @anchor: su3a-u05-fault-suggestion-interface
public interface IFaultSuggestionService
{
    Task<Result<FaultSuggestionResultDto>> GetSuggestionsForIntakeAsync(
        string? category,
        string? brandOrModel,
        string? symptomText,
        CancellationToken ct = default);

    string SerializeChecklist(IntakeChecklistDto checklist);
    IntakeChecklistDto DeserializeChecklist(string? jsonOrText);

    Task<Result<IReadOnlyList<OverdueUnapprovedRepairDto>>> GetOverdueUnapprovedRepairsAsync(
        int thresholdHours = 48,
        CancellationToken ct = default);
}
