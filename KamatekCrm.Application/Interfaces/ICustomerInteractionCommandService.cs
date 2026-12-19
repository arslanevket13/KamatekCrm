using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

namespace KamatekCrm.ApplicationCore.Interfaces
{
    public interface ICustomerInteractionCommandService
    {
        Task<Result<CustomerInteractionDto>> CreateAsync(
            CreateCustomerInteractionDto dto,
            CancellationToken cancellationToken = default);

        Task<Result> UpdateStatusAsync(
            UpdateCustomerInteractionStatusDto dto,
            CancellationToken cancellationToken = default);

        Task<Result> RescheduleAsync(
            int interactionId,
            DateTime newFollowUpDateUtc,
            string? notes = null,
            CancellationToken cancellationToken = default);

        Task<Result> AssignUserAsync(
            int interactionId,
            int userId,
            string username,
            CancellationToken cancellationToken = default);

        Task<Result> ConvertToQuoteAsync(
            int interactionId,
            int quoteId,
            string quoteNumber,
            CancellationToken cancellationToken = default);

        Task<Result> ConvertToServiceJobAsync(
            int interactionId,
            int serviceJobId,
            string jobNo,
            CancellationToken cancellationToken = default);

        Task<Result> SaveDraftAsync(
            string draftJson,
            CancellationToken cancellationToken = default);

        Task<Result<string>> GetDraftAsync(
            CancellationToken cancellationToken = default);

        Task<Result> ClearDraftAsync(
            CancellationToken cancellationToken = default);

        Task<Result<CustomerInteractionDto>> AddThreadEntryAsync(
            int interactionId,
            AddThreadEntryDto dto,
            CancellationToken cancellationToken = default);

        Task<Result> ToggleChecklistItemAsync(
            int interactionId,
            Guid itemId,
            CancellationToken cancellationToken = default);

        Task<Result> AddChecklistItemAsync(
            int interactionId,
            string title,
            CancellationToken cancellationToken = default);

        Task<Result> DeleteChecklistItemAsync(
            int interactionId,
            Guid itemId,
            CancellationToken cancellationToken = default);

        Task<Result> SnoozeInteractionAsync(
            int interactionId,
            DateTime untilUtc,
            string? reason = null,
            CancellationToken cancellationToken = default);

        Task<Result<InteractionAttachmentDto>> AddAttachmentAsync(
            int interactionId,
            string sourceFilePath,
            string actorName,
            CancellationToken cancellationToken = default);

        Task<Result> SoftDeleteAttachmentAsync(
            long attachmentId,
            string actorName,
            CancellationToken cancellationToken = default);

        Task<Result<CustomerInteractionDto>> AddQuickInteractionLogAsync(
            int interactionId,
            string channel,
            string outcome,
            string text,
            string actorName,
            CancellationToken cancellationToken = default);

        Task<Result<LeadConversionResultDto>> ConvertLeadToCustomerAsync(
            int interactionId,
            string actorName,
            CancellationToken cancellationToken = default);

        Task<Result> RegisterConversionLinkAsync(
            int interactionId,
            string entityType,
            int entityId,
            string? entityNumber,
            string actorName,
            CancellationToken cancellationToken = default);
    }
}
