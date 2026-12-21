using System;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services.Backup;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Ayarlar Stüdyosu P2-2B (AY3) — Akıllı Otomasyon Kuralları,
    /// Zamanlanmış Yedekleme &amp; Gizli Bilgisiz JSON Aktarım partial ViewModel'i.
    /// </summary>
    // @anchor: settings-vm-automation-ay3b
    public partial class SettingsViewModel
    {
        private bool _autoBackupEnabled = true;
        private string _autoBackupDailyTime = "23:00";
        private bool _backupOnAppExit;
        private string _ruleMirrorFolder = string.Empty;
        private int _ruleRetentionCount = 14;
        private int _lowStockAlertThreshold = 5;
        private bool _zReportReminderEnabled = true;
        private int _slaWarningMinutes = 120;
        private int _dueAlertDaysAhead = 3;

        public bool IsAutomationSection => SelectedSettingsSection == "Automation";

        public bool AutoBackupEnabled { get => _autoBackupEnabled; set => SetProperty(ref _autoBackupEnabled, value); }
        public string AutoBackupDailyTime { get => _autoBackupDailyTime; set => SetProperty(ref _autoBackupDailyTime, value); }
        public bool BackupOnAppExit { get => _backupOnAppExit; set => SetProperty(ref _backupOnAppExit, value); }
        public string RuleMirrorFolder { get => _ruleMirrorFolder; set => SetProperty(ref _ruleMirrorFolder, value); }
        public int RuleRetentionCount { get => _ruleRetentionCount; set => SetProperty(ref _ruleRetentionCount, Math.Clamp(value, 1, 365)); }
        public int LowStockAlertThreshold { get => _lowStockAlertThreshold; set => SetProperty(ref _lowStockAlertThreshold, Math.Clamp(value, 0, 10_000)); }
        public bool ZReportReminderEnabled { get => _zReportReminderEnabled; set => SetProperty(ref _zReportReminderEnabled, value); }
        public int SlaWarningMinutes { get => _slaWarningMinutes; set => SetProperty(ref _slaWarningMinutes, Math.Clamp(value, 15, 10_080)); }
        public int DueAlertDaysAhead { get => _dueAlertDaysAhead; set => SetProperty(ref _dueAlertDaysAhead, Math.Clamp(value, 0, 90)); }

        private IAutomationSettingsService? ResolveAutomationSettingsService() =>
            (_serviceProvider ?? App.ServiceProvider)?.GetService<IAutomationSettingsService>();

        private ISettingsTransferService? ResolveSettingsTransferService() =>
            (_serviceProvider ?? App.ServiceProvider)?.GetService<ISettingsTransferService>();

        [RelayCommand]
        private void SetBackupDailyTime(string? hhmm)
        {
            if (hhmm is "02:00" or "18:30" or "23:00")
                AutoBackupDailyTime = hhmm;
        }

        [RelayCommand]
        private void SetRetentionDays(string? daysText)
        {
            if (int.TryParse(daysText, out var days))
                RuleRetentionCount = days;
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task LoadAutomationRulesAsync()
        {
            var svc = ResolveAutomationSettingsService();
            if (svc is null) return;

            var res = await svc.GetRulesAsync();
            if (res.IsSuccess && res.Value is not null)
            {
                var r = res.Value;
                AutoBackupEnabled = r.AutoBackupEnabled;
                AutoBackupDailyTime = r.AutoBackupDailyTime;
                BackupOnAppExit = r.BackupOnAppExit;
                RuleMirrorFolder = r.BackupMirrorFolder;
                RuleRetentionCount = r.BackupRetentionCount;
                LowStockAlertThreshold = r.LowStockAlertThreshold;
                ZReportReminderEnabled = r.ZReportReminderEnabled;
                SlaWarningMinutes = r.SlaWarningMinutes;
                DueAlertDaysAhead = r.DueAlertDaysAhead;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SaveAutomationRulesAsync()
        {
            if (!EnsureSettingsAuthorized()) return;
            var svc = ResolveAutomationSettingsService();
            if (svc is null)
            {
                _toastService?.ShowError("Otomasyon Hatası", "Otomasyon ayar servisi kullanılamıyor.");
                return;
            }

            IsBusy = true;
            try
            {
                var dto = new SystemAutomationRulesDto(
                    AutoBackupEnabled,
                    AutoBackupDailyTime,
                    BackupOnAppExit,
                    RuleMirrorFolder,
                    RuleRetentionCount,
                    LowStockAlertThreshold,
                    ZReportReminderEnabled,
                    SlaWarningMinutes,
                    DueAlertDaysAhead);

                var res = await svc.SaveRulesAsync(dto, Environment.UserName);
                if (res.IsSuccess)
                    _toastService?.ShowSuccess("Otomasyon Kuralları Kaydedildi", $"Günlük yedek: {AutoBackupDailyTime} · Saklama: {RuleRetentionCount} gün");
                else
                    _toastService?.ShowError("Kayıt Hatası", res.Error ?? "Kurallar kaydedilemedi.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ExportSafeSettingsJsonAsync()
        {
            if (!EnsureSettingsAuthorized()) return;
            var transfer = ResolveSettingsTransferService();
            if (transfer is null || _dialogService is null)
            {
                _toastService?.ShowError("Dışa Aktarma Hatası", "Gerekli servisler kullanılamıyor.");
                return;
            }

            var path = await _dialogService.ShowSaveFileDialogAsync(
                "Güvenli Ayar Dosyasını Kaydet (Parola/DPAPI Hariç)",
                "JSON Dosyası (*.json)|*.json",
                $"KamatekAyarlar_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmm}.json");

            if (string.IsNullOrWhiteSpace(path)) return;

            var res = await transfer.ExportSafeJsonAsync(path);
            if (res.IsSuccess)
                _toastService?.ShowSuccess("Güvenli JSON Hazır", System.IO.Path.GetFileName(path));
            else
                _toastService?.ShowError("Dışa Aktarma Hatası", res.Error ?? "Başarısız.");
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ImportSafeSettingsJsonAsync()
        {
            if (!EnsureSettingsAuthorized()) return;
            var transfer = ResolveSettingsTransferService();
            if (transfer is null || _dialogService is null)
            {
                _toastService?.ShowError("İçe Aktarma Hatası", "Gerekli servisler kullanılamıyor.");
                return;
            }

            var path = await _dialogService.ShowOpenFileDialogAsync(
                "Güvenli Ayar Dosyasını Seçin (JSON)",
                "JSON Dosyası (*.json)|*.json");

            if (string.IsNullOrWhiteSpace(path)) return;

            var res = await transfer.ImportSafeJsonAsync(path, Environment.UserName);
            if (res.IsSuccess)
            {
                await LoadAutomationRulesAsync();
                _toastService?.ShowSuccess("Ayarlar İçe Aktarıldı", "Otomasyon kuralları güncellendi.");
            }
            else
            {
                _toastService?.ShowError("İçe Aktarma Hatası", res.Error ?? "Geçersiz dosya.");
            }
        }
    }
}
