using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Analytics;
using KamatekCrm.Helpers;
using KamatekCrm.Services.Analytics;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Analitik &amp; Raporlar P2-1B (AN3) — Kayıtlı Rapor Şablonları ve
    /// Yönetici Paketi (PDF + UTF-8 BOM CSV) çalışma geçmişi.
    /// </summary>
    // @anchor: analytics-vm-templates-an3b
    public partial class AnalyticsViewModel
    {
        private string _newTemplateName = string.Empty;
        private string? _lastPackFolderPath;

        public ObservableCollection<SavedReportTemplateDto> SavedTemplates { get; } = new();
        public ObservableCollection<SavedReportTemplateDto> PinnedTemplates { get; } = new();
        public ObservableCollection<ScheduledReportRunDto> ScheduledRuns { get; } = new();

        public bool IsTemplatesSubTab => SelectedSubTabIndex == 4;

        public string NewTemplateName
        {
            get => _newTemplateName;
            set => SetProperty(ref _newTemplateName, value);
        }

        public string? LastPackFolderPath
        {
            get => _lastPackFolderPath;
            private set
            {
                if (SetProperty(ref _lastPackFolderPath, value))
                    OnPropertyChanged(nameof(HasLastPackFolder));
            }
        }

        public bool HasLastPackFolder => !string.IsNullOrWhiteSpace(LastPackFolderPath);

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task SaveCurrentAsTemplateAsync()
        {
            var name = string.IsNullOrWhiteSpace(NewTemplateName)
                ? $"{SelectedModule} · {SelectedPeriodDisplay}"
                : NewTemplateName.Trim();

            var res = await _analyticsReadService.SaveTemplateAsync(new SaveReportTemplateRequest(
                0, name, SelectedModule, SelectedPeriod, "{}", IsPinned: true, ActorName: Environment.UserName));

            if (res.IsSuccess)
            {
                NewTemplateName = string.Empty;
                await LoadTemplatesAndRunsAsync();
                _toastService?.ShowSuccess("Şablon Kaydedildi", name);
            }
            else
            {
                _toastService?.ShowError("Şablon Hatası", res.Error ?? "Şablon kaydedilemedi.");
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task ApplyTemplateAsync(SavedReportTemplateDto? tpl)
        {
            if (tpl is null) return;
            SelectedModule = tpl.ModuleKey;
            SelectedPeriod = tpl.PeriodKey;
            SelectedSubTabIndex = 0;
            await RefreshAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task TogglePinTemplateAsync(SavedReportTemplateDto? tpl)
        {
            if (tpl is null) return;
            var res = await _analyticsReadService.TogglePinTemplateAsync(tpl.Id);
            if (res.IsSuccess)
                await LoadTemplatesAndRunsAsync();
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task DeleteTemplateAsync(SavedReportTemplateDto? tpl)
        {
            if (tpl is null) return;
            var res = await _analyticsReadService.DeleteTemplateAsync(tpl.Id);
            if (res.IsSuccess)
            {
                await LoadTemplatesAndRunsAsync();
                _toastService?.ShowInfo("Şablon Silindi", tpl.Name);
            }
        }

        [RelayCommand(CanExecute = nameof(IsNotBusy))]
        private async Task RunExecutivePackNowAsync()
        {
            var runner = App.ServiceProvider?.GetService<IScheduledReportRunner>();
            if (runner is null)
            {
                _toastService?.ShowError("Paket Hatası", "Rapor paketleyici servisi kullanılamıyor.");
                return;
            }

            IsBusy = true;
            try
            {
                var (localStart, localEnd) = GetLocalDateRange();
                var res = await runner.RunPackNowAsync(null, localStart, localEnd, CanViewCost, Environment.UserName);
                if (res.IsSuccess && res.Value is not null)
                {
                    LastPackFolderPath = res.Value.OutputFolder;
                    await LoadTemplatesAndRunsAsync();
                    _toastService?.ShowSuccess("Yönetici Paketi Hazır", "PDF ve UTF-8 BOM CSV oluşturuldu.");
                }
                else
                {
                    _toastService?.ShowError("Paket Hatası", res.Error ?? "Paket oluşturulamadı.");
                }
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void OpenLastPackFolder()
        {
            if (string.IsNullOrWhiteSpace(LastPackFolderPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(LastPackFolderPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError("Klasör Açılamadı", ex.Message);
            }
        }

        private async Task LoadTemplatesAndRunsAsync()
        {
            var tplRes = await _analyticsReadService.GetTemplatesAsync();
            SavedTemplates.Clear();
            PinnedTemplates.Clear();
            if (tplRes.IsSuccess && tplRes.Value is not null)
            {
                foreach (var t in tplRes.Value)
                {
                    SavedTemplates.Add(t);
                    if (t.IsPinned) PinnedTemplates.Add(t);
                }
            }

            var runRes = await _analyticsReadService.GetRecentScheduledRunsAsync(20);
            ScheduledRuns.Clear();
            if (runRes.IsSuccess && runRes.Value is not null)
            {
                foreach (var r in runRes.Value)
                    ScheduledRuns.Add(r);
            }
        }
    }
}
