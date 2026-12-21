using System;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using System.Collections.Generic;

namespace KamatekCrm.ApplicationCore.Interfaces;

public interface IAnalyticsReadService
{
    Task<Result<AnalyticsWorkspaceDto>> GetAnalyticsWorkspaceAsync(
        DateTime localStart,
        DateTime localEnd,
        string moduleKey = "Summary",
        bool canViewCost = false,
        CancellationToken ct = default);

    Task<Result<IReadOnlyList<AnalyticsInsightItemDto>>> GetAnomaliesAndOpportunitiesAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default);

    Task<Result<AbcRfmResultDto>> GetAbcAndRfmAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default);

    Task<Result<StaffScorecardsResultDto>> GetStaffScorecardsAsync(
        DateTime localStart,
        DateTime localEnd,
        bool canViewCost = false,
        CancellationToken ct = default);

    // P2-1A (AN3): Kayıtlı Rapor Şablonları & Zamanlanmış Paket Geçmişi
    Task<Result<IReadOnlyList<SavedReportTemplateDto>>> GetTemplatesAsync(CancellationToken ct = default);
    Task<Result<SavedReportTemplateDto>> SaveTemplateAsync(SaveReportTemplateRequest request, CancellationToken ct = default);
    Task<Result> TogglePinTemplateAsync(int templateId, CancellationToken ct = default);
    Task<Result> DeleteTemplateAsync(int templateId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<ScheduledReportRunDto>>> GetRecentScheduledRunsAsync(int take = 20, CancellationToken ct = default);
}
