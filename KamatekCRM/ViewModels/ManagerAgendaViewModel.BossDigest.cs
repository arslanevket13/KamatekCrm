using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using KamatekCrm.Services.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su1b-u11-boss-digest-vm
    public partial class ManagerAgendaViewModel
    {
        [ObservableProperty]
        private bool _isBossDigestOpen;

        [ObservableProperty]
        private bool _isBossDigestBusy;

        [ObservableProperty]
        private BossDigestDto? _bossDigest;

        [ObservableProperty]
        private string? _lastBossDigestPdfPath;

        public bool HasBossDigest => BossDigest is not null;
        public bool ShowBossDigestProfit => BossDigest is { CostMasked: false, GrossProfit: not null };
        public bool HasLastBossDigestPdf => !string.IsNullOrWhiteSpace(LastBossDigestPdfPath) && File.Exists(LastBossDigestPdfPath);

        public string BossDigestProfitDisplay => BossDigest is { CostMasked: false, GrossProfit: not null }
            ? $"{BossDigest.GrossProfit.Value:N2} ₺ (%{BossDigest.GrossMarginPct ?? 0m:N1})"
            : "Gizli (ViewCosts)";

        [RelayCommand]
        private async Task ToggleBossDigestAsync()
        {
            if (IsBossDigestOpen)
            {
                IsBossDigestOpen = false;
                return;
            }

            IsBossDigestOpen = true;
            await RefreshBossDigestAsync();
        }

        [RelayCommand]
        private async Task RefreshBossDigestAsync()
        {
            if (IsBossDigestBusy) return;
            var svc = _serviceProvider?.GetService<IBossDigestService>();
            if (svc is null)
            {
                _toastService.ShowError("Patron Özeti servisi bulunamadı.");
                return;
            }

            try
            {
                IsBossDigestBusy = true;
                var res = await svc.BuildTodayDigestAsync();
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Patron özeti üretilemedi.");
                    return;
                }

                BossDigest = res.Value;
                OnPropertyChanged(nameof(HasBossDigest));
                OnPropertyChanged(nameof(ShowBossDigestProfit));
                OnPropertyChanged(nameof(BossDigestProfitDisplay));
                await RefreshSmartTop5SignalsAsync();
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Özet hatası: {ex.Message}");
            }
            finally
            {
                IsBossDigestBusy = false;
            }
        }

        [RelayCommand]
        private async Task ExportBossDigestPdfAsync()
        {
            if (BossDigest is null)
                await RefreshBossDigestAsync();
            if (BossDigest is null) return;

            try
            {
                var pdf = _serviceProvider?.GetService<PdfService>();
                if (pdf is null)
                {
                    _toastService.ShowError("PDF servisi bulunamadı.");
                    return;
                }

                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KamatekCRM", "Reports");
                Directory.CreateDirectory(dir);
                var filePath = Path.Combine(dir, $"PatronAksamOzeti_{BossDigest.LocalDate:yyyyMMdd}_{DateTime.UtcNow:HHmmss}.pdf");
                pdf.GenerateBossDigestPdf(BossDigest, filePath);

                LastBossDigestPdfPath = filePath;
                OnPropertyChanged(nameof(HasLastBossDigestPdf));
                _toastService.ShowSuccess($"Patron Akşam Özeti PDF kaydedildi: {Path.GetFileName(filePath)}");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"PDF oluşturulamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenLastBossDigestPdf()
        {
            if (!HasLastBossDigestPdf || string.IsNullOrWhiteSpace(LastBossDigestPdfPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(LastBossDigestPdfPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"PDF açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task SendBossDigestWhatsAppAsync()
        {
            if (BossDigest is null)
                await RefreshBossDigestAsync();
            if (BossDigest is null) return;

            try
            {
                var quickMsg = _serviceProvider?.GetService<IQuickMessageTemplateService>();
                if (quickMsg is null)
                {
                    _toastService.ShowError("WhatsApp şablon servisi bulunamadı.");
                    return;
                }

                var built = BossDigestWhatsAppBuilder.Build(BossDigest, quickMsg);
                if (built.UsedClipboardFallback)
                {
                    Clipboard.SetText(built.Message);
                    _toastService.ShowInfo("Özet uzun olduğu için panoya kopyalandı; WhatsApp'ta yapıştırın.");
                }

                Process.Start(new ProcessStartInfo(built.WhatsAppUrl) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"WhatsApp açılamadı: {ex.Message}");
            }
        }
    }
}
