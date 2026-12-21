using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using KamatekCrm.ApplicationCore.Common;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.Services.Messaging
{
    public enum QuickMessageTemplateKey
    {
        RepairReady,
        RepairReceived,
        QuoteReady,
        PaymentDueReminder,
        SupplierRmaFollowUp
    }

    public sealed record QuickMessageContext(
        string? CustomerName = null,
        string? CompanyName = null,
        string? JobNo = null,
        string? DeviceName = null,
        string? QuoteNo = null,
        decimal? Amount = null,
        DateTime? DueDateLocal = null,
        string? RmaNo = null);

    public sealed record QuickMessageDraft(string Subject, string Body);

    public interface IQuickMessageTemplateService
    {
        QuickMessageDraft BuildMessage(QuickMessageTemplateKey key, QuickMessageContext ctx);
        string? NormalizeTrPhoneForWhatsApp(string? phone);
        string? BuildWhatsAppUrl(string? phone, string message);

        Task<Result<string>> SendSmsAsync(
            string? phone,
            string message,
            int? customerId,
            string actorName,
            CancellationToken ct = default);

        Task<Result<string>> SendEmailAsync(
            string? email,
            string subject,
            string body,
            string? attachmentPath,
            int? customerId,
            string actorName,
            CancellationToken ct = default);
    }

    /// <summary>
    /// Merkezi 1-tık WhatsApp (wa.me) / SMS / E-posta mesaj şablon servisi (P5A).
    /// </summary>
    // @anchor: quick-message-template-service-p5a
    public sealed class QuickMessageTemplateService : IQuickMessageTemplateService
    {
        private readonly IDbContextFactory<AppDbContext> _dbContextFactory;
        private readonly SmsService? _smsService;
        private readonly EmailService? _emailService;

        public QuickMessageTemplateService(
            IDbContextFactory<AppDbContext> dbContextFactory,
            SmsService? smsService = null,
            EmailService? emailService = null)
        {
            _dbContextFactory = dbContextFactory ?? throw new ArgumentNullException(nameof(dbContextFactory));
            _smsService = smsService;
            _emailService = emailService;
        }

        public QuickMessageDraft BuildMessage(QuickMessageTemplateKey key, QuickMessageContext ctx)
        {
            var company = string.IsNullOrWhiteSpace(ctx.CompanyName)
                ? (AppSettings.GetBrandProfile().CompanyName ?? "Kamatek")
                : ctx.CompanyName.Trim();
            var customer = string.IsNullOrWhiteSpace(ctx.CustomerName) ? "Sayın Müşterimiz" : ctx.CustomerName.Trim();
            var jobNo = ctx.JobNo ?? "-";
            var device = ctx.DeviceName ?? "cihazınız";
            var quoteNo = ctx.QuoteNo ?? "-";
            var amount = ctx.Amount.HasValue ? $"{ctx.Amount.Value:N2} ₺" : "-";
            var due = ctx.DueDateLocal.HasValue ? ctx.DueDateLocal.Value.ToString("dd.MM.yyyy") : "-";
            var rma = ctx.RmaNo ?? "-";

            return key switch
            {
                QuickMessageTemplateKey.RepairReady => new QuickMessageDraft(
                    $"Cihazınız Teslime Hazır ({jobNo})",
                    $"Merhaba {customer}, {jobNo} numaralı servis kaydındaki {device} teslimata hazırdır. Tutar: {amount}. {company}"),
                QuickMessageTemplateKey.RepairReceived => new QuickMessageDraft(
                    $"Servis Kaydınız Alındı ({jobNo})",
                    $"Merhaba {customer}, {device} için {jobNo} numaralı servis kaydınız oluşturulmuştur. Gelişmeleri bildireceğiz. {company}"),
                QuickMessageTemplateKey.QuoteReady => new QuickMessageDraft(
                    $"Fiyat Teklifiniz Hazır ({quoteNo})",
                    $"Merhaba {customer}, {quoteNo} numaralı fiyat teklifiniz hazırlanmıştır. Toplam: {amount}. Sorularınız için bize ulaşabilirsiniz. {company}"),
                QuickMessageTemplateKey.PaymentDueReminder => new QuickMessageDraft(
                    "Ödeme Vadesi Hatırlatma",
                    $"Merhaba {customer}, {due} vade tarihli {amount} tutarındaki bakiyenizi hatırlatmak isteriz. Teşekkürler. {company}"),
                QuickMessageTemplateKey.SupplierRmaFollowUp => new QuickMessageDraft(
                    $"RMA / Garanti Takip ({rma})",
                    $"Merhaba, {rma} numaralı RMA / garanti kaydımızın güncel durumunu paylaşabilir misiniz? Teşekkürler. {company}"),
                _ => new QuickMessageDraft("Bilgilendirme", $"Merhaba {customer}, {company}")
            };
        }

        public string? NormalizeTrPhoneForWhatsApp(string? phone)
        {
            if (string.IsNullOrWhiteSpace(phone)) return null;
            var digits = new string(phone.Where(char.IsDigit).ToArray());
            if (digits.Length < 10) return null;

            if (digits.StartsWith("0090", StringComparison.Ordinal)) digits = digits[2..];
            if (digits.StartsWith("0", StringComparison.Ordinal) && digits.Length == 11) digits = "90" + digits[1..];
            else if (digits.Length == 10 && digits.StartsWith("5", StringComparison.Ordinal)) digits = "90" + digits;

            return digits.Length >= 10 ? digits : null;
        }

        public string? BuildWhatsAppUrl(string? phone, string message)
        {
            var encoded = Uri.EscapeDataString(message ?? string.Empty);
            var normalized = NormalizeTrPhoneForWhatsApp(phone);
            return string.IsNullOrWhiteSpace(normalized)
                ? $"https://wa.me/?text={encoded}"
                : $"https://wa.me/{normalized}?text={encoded}";
        }

        public async Task<Result<string>> SendSmsAsync(
            string? phone,
            string message,
            int? customerId,
            string actorName,
            CancellationToken ct = default)
        {
            var normalized = NormalizeTrPhoneForWhatsApp(phone);
            if (string.IsNullOrWhiteSpace(normalized))
                return Result.Failure<string>("Geçerli bir telefon numarası bulunamadı.");

            if (_smsService is null || string.IsNullOrWhiteSpace(_smsService.ResolvedApiKey))
                return Result.Failure<string>("SMS ağ geçidi yapılandırılmamış. Ayarlar bölümünden SMS bilgilerini girin veya WhatsApp bağlantısını kullanın.");

            try
            {
                var local10 = normalized.StartsWith("90", StringComparison.Ordinal) && normalized.Length == 12
                    ? normalized[2..]
                    : normalized;
                await _smsService.SendSmsAsync(local10, message, customerId);
                await LogDispatchAsync("Sms", local10, message, actorName, ct);
                return Result.Success("SMS başarıyla gönderildi.");
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"SMS gönderilemedi: {ex.Message}");
            }
        }

        public async Task<Result<string>> SendEmailAsync(
            string? email,
            string subject,
            string body,
            string? attachmentPath,
            int? customerId,
            string actorName,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
                return Result.Failure<string>("Geçerli bir e-posta adresi bulunamadı.");

            if (_emailService is null || string.IsNullOrWhiteSpace(_emailService.ResolvedSenderEmail))
                return Result.Failure<string>("E-posta (SMTP) yapılandırılmamış. Ayarlar bölümünden SMTP bilgilerini girin.");

            try
            {
                await _emailService.SendQuoteEmailAsync(email.Trim(), subject, body, attachmentPath, customerId);
                await LogDispatchAsync("Email", email.Trim(), subject, actorName, ct);
                return Result.Success("E-posta başarıyla gönderildi.");
            }
            catch (Exception ex)
            {
                return Result.Failure<string>($"E-posta gönderilemedi: {ex.Message}");
            }
        }

        private async Task LogDispatchAsync(string channel, string target, string summary, string actorName, CancellationToken ct)
        {
            try
            {
                await using var ctx = await _dbContextFactory.CreateDbContextAsync(ct);
                ctx.ActivityLogs.Add(new ActivityLog
                {
                    Action = "Create",
                    ActionType = "Create",
                    EntityName = $"QuickMessage:{channel}",
                    RecordId = target,
                    ReferenceId = channel,
                    Description = summary.Length > 180 ? summary[..180] : summary,
                    Username = string.IsNullOrWhiteSpace(actorName) ? "Sistem" : actorName.Trim(),
                    Timestamp = DateTime.UtcNow,
                    UserAgent = "WPF Client"
                });
                await ctx.SaveChangesAsync(ct);
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "QuickMessage ActivityLog skipped.");
            }
        }
    }
}
