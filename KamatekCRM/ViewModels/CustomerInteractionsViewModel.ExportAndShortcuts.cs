using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public partial class CustomerInteractionsViewModel
    {
        private bool _isExportBusy;
        public bool IsExportBusy
        {
            get => _isExportBusy;
            set
            {
                if (SetProperty(ref _isExportBusy, value))
                {
                    ExportSelectedInteractionPdfCommand.NotifyCanExecuteChanged();
                    ExportQueueCsvCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string? _lastInteractionExportPath;
        public string? LastInteractionExportPath
        {
            get => _lastInteractionExportPath;
            set
            {
                if (SetProperty(ref _lastInteractionExportPath, value))
                {
                    OnPropertyChanged(nameof(HasLastInteractionExport));
                    OpenLastInteractionExportCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _lastInteractionExportBanner = string.Empty;
        public string LastInteractionExportBanner
        {
            get => _lastInteractionExportBanner;
            set => SetProperty(ref _lastInteractionExportBanner, value);
        }

        public bool HasLastInteractionExport => !string.IsNullOrWhiteSpace(LastInteractionExportPath);

        /// <summary>
        /// Ajanda veya Dashboard üzerinden derin bağlantı (deep-link) ile belirli bir talebi
        /// doğrudan Request 360 görünümünde açar (sayfa dışında kalsa bile DB'den yükler).
        /// </summary>
        public async Task FocusInteractionAsync(int interactionId, CancellationToken ct = default)
        {
            if (interactionId <= 0) return;

            try
            {
                var result = await _readService.GetByIdAsync(interactionId, ct);
                if (!result.IsSuccess || result.Value is null)
                {
                    _toastService.ShowWarning($"Talep #{interactionId} bulunamadı veya erişilemiyor.");
                    return;
                }

                SelectedInteraction = result.Value;
                IsComposerMode = false;
                OnPropertyChanged(nameof(ShowSelectedInteractionWorkspace));
                ExportSelectedInteractionPdfCommand.NotifyCanExecuteChanged();
            }
            catch (OperationCanceledException)
            {
                // İptal edildi
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Talep derin bağlantısı açılamadı. InteractionId={InteractionId}", interactionId);
                _toastService.ShowError($"Talep açılamadı: {ex.Message}");
            }
        }

        private bool CanExportSelectedInteractionPdf() => !IsExportBusy && SelectedInteraction is not null;

        [RelayCommand(CanExecute = nameof(CanExportSelectedInteractionPdf))]
        private async Task ExportSelectedInteractionPdfAsync()
        {
            var interaction = SelectedInteraction;
            if (interaction is null) return;

            var pdfService = _serviceProvider.GetService<IInteractionSummaryPdfService>();
            if (pdfService is null)
            {
                _toastService.ShowError("Talep PDF servisi kayıtlı değil.");
                return;
            }

            IsExportBusy = true;
            try
            {
                var detailResult = await _readService.GetByIdAsync(interaction.Id);
                var fullInteraction = detailResult.IsSuccess && detailResult.Value is not null
                    ? detailResult.Value
                    : interaction;

                var attachResult = await _readService.GetAttachmentsAsync(interaction.Id);
                var attachments = attachResult.IsSuccess && attachResult.Value is not null
                    ? attachResult.Value
                    : SelectedAttachments.ToList();

                var reportDir = EnsureInteractionReportDirectory();
                var safeNo = SanitizeExportFileToken(fullInteraction.InteractionNumber);
                var filePath = Path.Combine(
                    reportDir,
                    $"Talep_360_{safeNo}_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.pdf");

                var model = new InteractionSummaryPdfModel(
                    Interaction: fullInteraction,
                    Attachments: attachments,
                    GeneratedBy: _authService.CurrentUser?.AdSoyad ?? _authService.CurrentUser?.Username ?? "Sistem",
                    GeneratedAtUtc: DateTime.UtcNow);

                await Task.Run(() => pdfService.GenerateInteractionSummaryPdf(model, filePath));

                LastInteractionExportPath = filePath;
                LastInteractionExportBanner = $"Talep 360 PDF oluşturuldu: {Path.GetFileName(filePath)}";
                _toastService.ShowSuccess("Talep 360 PDF raporu kaydedildi.");
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Talep 360 PDF dışa aktarma hatası.");
                _toastService.ShowError($"PDF oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsExportBusy = false;
            }
        }

        private bool CanExportQueueCsv() => !IsExportBusy;

        [RelayCommand(CanExecute = nameof(CanExportQueueCsv))]
        private async Task ExportQueueCsvAsync()
        {
            IsExportBusy = true;
            try
            {
                var filter = new InteractionExportFilter(
                    QueueFilter: string.IsNullOrWhiteSpace(ActiveSmartQueueFilter) ? "All" : ActiveSmartQueueFilter,
                    Search: string.IsNullOrWhiteSpace(SearchText) ? null : SearchText.Trim(),
                    StartUtc: null,
                    EndUtc: null,
                    CurrentUserId: _authService.CurrentUser?.Id);

                var res = await _readService.GetInteractionsForExportAsync(filter);
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService.ShowError(res.Error ?? "Kuyruk dışa aktarma verisi alınamadı.");
                    return;
                }

                var reportDir = EnsureInteractionReportDirectory();
                var filePath = Path.Combine(
                    reportDir,
                    $"Talepler_Kuyruk_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.csv");

                await InteractionCsvExporter.WriteToFileAsync(res.Value.Items, filePath);

                LastInteractionExportPath = filePath;
                LastInteractionExportBanner = res.Value.Truncated
                    ? $"CSV oluşturuldu ({res.Value.Items.Count} / {res.Value.TotalMatched} kayıt — 10.000 sınırı): {Path.GetFileName(filePath)}"
                    : $"CSV oluşturuldu ({res.Value.Items.Count} kayıt): {Path.GetFileName(filePath)}";

                if (res.Value.Truncated)
                {
                    _toastService.ShowWarning($"Kuyruk 10.000 kayıt sınırında kesildi ({res.Value.TotalMatched} toplam eşleşme).");
                }
                else
                {
                    _toastService.ShowSuccess($"Kuyruk CSV kaydedildi ({res.Value.Items.Count} kayıt).");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Talep kuyruğu CSV dışa aktarma hatası.");
                _toastService.ShowError($"CSV oluşturulamadı: {ex.Message}");
            }
            finally
            {
                IsExportBusy = false;
            }
        }

        private bool CanOpenLastInteractionExport() => HasLastInteractionExport;

        [RelayCommand(CanExecute = nameof(CanOpenLastInteractionExport))]
        private void OpenLastInteractionExport()
        {
            if (string.IsNullOrWhiteSpace(LastInteractionExportPath) || !File.Exists(LastInteractionExportPath))
            {
                _toastService.ShowWarning("Dışa aktarılan dosya diskte bulunamadı.");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo(LastInteractionExportPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Dosya açılamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void DismissInteractionExportBanner()
        {
            LastInteractionExportPath = null;
            LastInteractionExportBanner = string.Empty;
        }

        private static string EnsureInteractionReportDirectory()
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                "KamatekCRM",
                "Raporlar");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string SanitizeExportFileToken(string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return "Kayit";
            var invalid = Path.GetInvalidFileNameChars();
            var cleaned = new string(value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
            return string.IsNullOrWhiteSpace(cleaned) ? "Kayit" : cleaned;
        }
    }
}
