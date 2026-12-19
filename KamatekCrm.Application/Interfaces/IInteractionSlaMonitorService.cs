using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

namespace KamatekCrm.ApplicationCore.Interfaces
{
    public interface IInteractionSlaMonitorService
    {
        /// <summary>
        /// Açık talepler için SLA yaklaşma uyarısını ve ihlal eskalasyonunu tek seferlik işler.
        /// </summary>
        Task<InteractionSlaMonitorResult> ProcessDueAsync(DateTime utcNow, CancellationToken cancellationToken = default);
    }
}
