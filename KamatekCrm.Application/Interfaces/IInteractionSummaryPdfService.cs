using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Talep 360 Özet Raporu A4 PDF üretici sözleşmesi.
/// </summary>
public interface IInteractionSummaryPdfService
{
    void GenerateInteractionSummaryPdf(InteractionSummaryPdfModel model, string filePath);
}
