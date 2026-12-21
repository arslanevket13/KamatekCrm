using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.Settings;

namespace KamatekCrm.Services.Backup
{
    /// <summary>
    /// Gizli bilgiden arındırılmış ayar dışa/içe aktarım sözleşmesi (SERT ALLOWLIST).
    /// Bağlantı dizesi, parola, API anahtarı, JWT veya DPAPI belirteci ASLA içermez.
    /// </summary>
    public sealed record SafeSettingsTransferDto(
        int SchemaVersion,
        DateTime ExportedAtUtc,
        string CompanyName,
        string CompanySubtitle,
        string TaxOffice,
        string TaxNumber,
        string Phone,
        string Email,
        string Address,
        string IbanTry,
        string ThemeName,
        SystemAutomationRulesDto AutomationRules);

    public interface ISettingsTransferService
    {
        Task<Result<string>> ExportSafeJsonAsync(string filePath, CancellationToken ct = default);
        Task<Result<SafeSettingsTransferDto>> ImportSafeJsonAsync(string filePath, string actorName, CancellationToken ct = default);
    }

    // @anchor: settings-secret-free-json-transfer-ay3a
    public sealed class SettingsTransferService : ISettingsTransferService
    {
        private readonly IAutomationSettingsService _automationSettings;
        private readonly IApplicationAuthorizationService? _authorization;

        public SettingsTransferService(
            IAutomationSettingsService automationSettings,
            IApplicationAuthorizationService? authorization = null)
        {
            _automationSettings = automationSettings ?? throw new ArgumentNullException(nameof(automationSettings));
            _authorization = authorization;
        }

        public async Task<Result<string>> ExportSafeJsonAsync(string filePath, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return Result.Failure<string>("Hedef dosya yolu boş olamaz.");

            if (_authorization is not null)
            {
                var auth = _authorization.Authorize(ApplicationPermission.AccessSettings);
                if (auth.IsFailure) return Result.Failure<string>(auth.Error);
            }

            try
            {
                var brand = AppSettings.GetBrandProfile();
                var rulesRes = await _automationSettings.GetRulesAsync(ct);
                var rules = rulesRes.IsSuccess && rulesRes.Value is not null ? rulesRes.Value : new SystemAutomationRulesDto();

                var payload = new SafeSettingsTransferDto(
                    SchemaVersion: 1,
                    ExportedAtUtc: DateTime.UtcNow,
                    CompanyName: brand.CompanyName ?? string.Empty,
                    CompanySubtitle: brand.CompanySubtitle ?? string.Empty,
                    TaxOffice: brand.TaxOffice ?? string.Empty,
                    TaxNumber: brand.TaxNumber ?? string.Empty,
                    Phone: brand.Phone ?? string.Empty,
                    Email: brand.Email ?? string.Empty,
                    Address: brand.Address ?? string.Empty,
                    IbanTry: brand.IbanTry ?? string.Empty,
                    ThemeName: ThemeService.CurrentThemeName ?? "PremiumLight",
                    AutomationRules: rules);

                var dir = Path.GetDirectoryName(filePath);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);

                var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
                await File.WriteAllTextAsync(filePath, json, new UTF8Encoding(false), ct);
                return Result.Success(filePath);
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"Güvenli JSON dışa aktarılamadı: {ex.Message}");
            }
        }

        public async Task<Result<SafeSettingsTransferDto>> ImportSafeJsonAsync(
            string filePath,
            string actorName,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                return Result.Failure<SafeSettingsTransferDto>("Geçerli bir JSON dosyası bulunamadı.");

            if (_authorization is not null)
            {
                var auth = _authorization.Authorize(ApplicationPermission.AccessSettings);
                if (auth.IsFailure) return Result.Failure<SafeSettingsTransferDto>(auth.Error);
            }

            try
            {
                var json = await File.ReadAllTextAsync(filePath, ct);
                var dto = JsonSerializer.Deserialize<SafeSettingsTransferDto>(json);
                if (dto is null || dto.SchemaVersion < 1)
                    return Result.Failure<SafeSettingsTransferDto>("Ayar dosyası şeması geçersiz.");

                if (dto.AutomationRules is not null)
                    await _automationSettings.SaveRulesAsync(dto.AutomationRules, actorName, ct);

                return Result.Success(dto);
            }
            catch (Exception ex)
            {
                return Result.Failure<SafeSettingsTransferDto>($"Ayar dosyası okunamadı: {ex.Message}");
            }
        }
    }
}
