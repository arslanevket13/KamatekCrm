using KamatekCrm.ApplicationCore.DTOs.Finance;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Finans & Hazine 3 modlu PDF rapor sözleşmesi (Z-Raporu, Kasa/Banka Hareket Defteri, Kâr/Zarar Özeti).
/// </summary>
public interface IFinancePdfService
{
    void GenerateCashDayClosingZReportPdf(CashDayClosingZReportModel model, string filePath);
    void GenerateCashLedgerPdf(CashLedgerReportModel model, string filePath);
    void GenerateProfitLossSummaryPdf(ProfitLossReportModel model, string filePath);
}
