using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using KamatekCrm.Services.Messaging;
using KamatekCrm.Settings;
using KamatekCrm.Shared.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: repair-list-qr-and-messaging-p5b
    public partial class RepairListViewModel
    {
        private bool CanActOnSelectedJob() => SelectedJob is not null;

        [RelayCommand(CanExecute = nameof(CanActOnSelectedJob))]
        private async Task PrintQrLabelAsync(string? templateKey)
        {
            var job = SelectedJob;
            if (job is null) return;

            try
            {
                var template = templateKey switch
                {
                    "58x40" => BarcodeLabelTemplate.Thermal58x40,
                    "A4" => BarcodeLabelTemplate.A4Grid24,
                    _ => BarcodeLabelTemplate.Thermal50x30
                };

                var deviceParts = $"{job.DeviceBrand} {job.DeviceModel}".Trim();
                var deviceLabel = string.IsNullOrWhiteSpace(deviceParts)
                    ? (string.IsNullOrWhiteSpace(job.Title) ? "Cihaz" : job.Title)
                    : deviceParts;

                var brand = AppSettings.GetBrandProfile();
                var companyName = string.IsNullOrWhiteSpace(brand.CompanyName) ? "Kamatek" : brand.CompanyName;

                var model = new ServiceJobQrLabelModel(
                    JobId: job.Id,
                    CustomerName: job.Customer?.FullName ?? job.CustomerFullName,
                    DeviceLabel: deviceLabel,
                    SerialNumber: job.SerialNumber,
                    CreatedAtUtc: job.CreatedDate,
                    CompanyName: companyName);

                var labelsDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "KamatekCrm",
                    "Labels");
                Directory.CreateDirectory(labelsDir);

                var fileName = $"qr-job-{job.Id}-{DateTime.UtcNow:yyyyMMddHHmmss}.pdf";
                var filePath = Path.Combine(labelsDir, fileName);

                await Task.Run(() => BarcodeLabelPdfService.GenerateServiceJobQrLabelPdf(model, template, filePath));

                Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                _toastService.ShowSuccess($"QR etiket hazırlandı: #{job.Id} ({templateKey ?? "50x30"}).");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"QR etiket oluşturulamadı: {ex.Message}");
            }
        }

        private QuickMessageDraft? BuildSelectedJobMessageDraft()
        {
            var job = SelectedJob;
            if (job is null) return null;

            var msgService = _serviceProvider.GetService<IQuickMessageTemplateService>();
            if (msgService is null)
            {
                _toastService.ShowWarning("Mesaj şablon servisi bulunamadı.");
                return null;
            }

            var isReady = job.Status == JobStatus.Completed
                          || job.RepairStatus == RepairStatus.ReadyForPickup;

            var templateKey = isReady
                ? QuickMessageTemplateKey.RepairReady
                : QuickMessageTemplateKey.RepairReceived;

            var deviceParts = $"{job.DeviceBrand} {job.DeviceModel}".Trim();
            var deviceLabel = string.IsNullOrWhiteSpace(deviceParts) ? job.Title : deviceParts;
            var amount = job.TotalAmount > 0 ? job.TotalAmount : (job.QuotedPrice ?? job.Price);

            var ctx = new QuickMessageContext(
                CustomerName: job.Customer?.FullName ?? job.CustomerFullName,
                CompanyName: AppSettings.GetBrandProfile().CompanyName,
                JobNo: $"#{job.Id}",
                DeviceName: string.IsNullOrWhiteSpace(deviceLabel) ? "cihazınız" : deviceLabel,
                Amount: amount > 0 ? amount : null);

            return msgService.BuildMessage(templateKey, ctx);
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelectedJob))]
        private void NotifyCustomerWhatsApp()
        {
            var job = SelectedJob;
            if (job is null) return;

            var msgService = _serviceProvider.GetService<IQuickMessageTemplateService>();
            var draft = BuildSelectedJobMessageDraft();
            if (msgService is null || draft is null) return;

            var phone = job.Customer?.PhoneNumber;
            var url = msgService.BuildWhatsAppUrl(phone, draft.Body);
            if (string.IsNullOrWhiteSpace(url))
            {
                _toastService.ShowWarning("Geçerli bir müşteri telefon numarası bulunamadı.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                _toastService.ShowInfo($"WhatsApp mesajı hazırlandı (#{job.Id}).");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelectedJob))]
        private async Task NotifyCustomerSmsAsync()
        {
            var job = SelectedJob;
            if (job is null) return;

            var msgService = _serviceProvider.GetService<IQuickMessageTemplateService>();
            var draft = BuildSelectedJobMessageDraft();
            if (msgService is null || draft is null) return;

            var actor = App.CurrentUser?.Username ?? "Sistem";
            var result = await msgService.SendSmsAsync(
                job.Customer?.PhoneNumber,
                draft.Body,
                job.CustomerId,
                actor);

            if (result.IsSuccess)
                _toastService.ShowSuccess(result.Value ?? "SMS gönderildi.");
            else
                _toastService.ShowWarning(result.Error ?? "SMS gönderilemedi.");
        }

        [RelayCommand(CanExecute = nameof(CanActOnSelectedJob))]
        private async Task NotifyCustomerEmailAsync()
        {
            var job = SelectedJob;
            if (job is null) return;

            var msgService = _serviceProvider.GetService<IQuickMessageTemplateService>();
            var draft = BuildSelectedJobMessageDraft();
            if (msgService is null || draft is null) return;

            var actor = App.CurrentUser?.Username ?? "Sistem";
            var result = await msgService.SendEmailAsync(
                job.Customer?.Email,
                draft.Subject,
                draft.Body,
                attachmentPath: null,
                customerId: job.CustomerId,
                actorName: actor);

            if (result.IsSuccess)
                _toastService.ShowSuccess(result.Value ?? "E-posta gönderildi.");
            else
                _toastService.ShowWarning(result.Error ?? "E-posta gönderilemedi.");
        }
    }
}
