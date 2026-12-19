using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

using KamatekCrm.Shared.Models.Common;

namespace KamatekCrm.ApplicationCore.Interfaces
{
    public interface ICustomerInteractionReadService
    {
        Task<Result<CustomerInteractionDto>> GetByIdAsync(
            int id,
            CancellationToken cancellationToken = default);

        Task<Result<PagedResult<CustomerInteractionDto>>> FilterAsync(
            CustomerInteractionFilterDto filter,
            CancellationToken cancellationToken = default);

        Task<Result<List<CustomerPhoneMatchResultDto>>> SearchByPhoneAsync(
            string phoneQuery,
            CancellationToken cancellationToken = default);

        Task<Result<List<CustomerInteractionDto>>> GetByCustomerIdAsync(
            int customerId,
            CancellationToken cancellationToken = default);

        Task<Result<CustomerInteractionSummaryDto>> GetSummaryMetricsAsync(
            CancellationToken cancellationToken = default);

        Task<Result<List<CustomerInteractionDto>>> GetManagerAgendaAsync(
            CancellationToken cancellationToken = default);

        Task<Result<List<CustomerInteractionDto>>> GetOverdueFollowUpsAsync(
            CancellationToken cancellationToken = default);

        Task<Result<CallerContextDto>> LookupCallerContextAsync(
            string phoneOrQuery,
            CancellationToken cancellationToken = default);

        Task<Result<List<CalendarDaySummaryDto>>> GetCalendarDayCountsAsync(
            int year,
            int month,
            CancellationToken cancellationToken = default);

        Task<Result<SmartPriorityQueuePageDto>> GetSmartPriorityQueueAsync(
            string? queueFilter = "Open",
            string? search = null,
            int? currentUserId = null,
            int page = 1,
            int pageSize = 40,
            CancellationToken cancellationToken = default);

        Task<Result<IReadOnlyList<InteractionAttachmentDto>>> GetAttachmentsAsync(
            int interactionId,
            CancellationToken cancellationToken = default);

        Task<Result<InteractionAgendaPulseDto>> GetInteractionPulseForAgendaAsync(
            int? currentUserId,
            int topUrgentTake = 8,
            CancellationToken cancellationToken = default);

        Task<Result<InteractionExportResultDto>> GetInteractionsForExportAsync(
            InteractionExportFilter filter,
            CancellationToken cancellationToken = default);
    }
}
