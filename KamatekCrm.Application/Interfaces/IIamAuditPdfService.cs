using KamatekCrm.ApplicationCore.DTOs.Users;

namespace KamatekCrm.ApplicationCore.Interfaces;

/// <summary>
/// Kurumsal IAM 360 Güvenlik & Yetki Denetim Raporu PDF üretici sözleşmesi.
/// </summary>
public interface IIamAuditPdfService
{
    void GenerateSecurityAuditPdf(SecurityAuditExportDto model, string filePath);
}
