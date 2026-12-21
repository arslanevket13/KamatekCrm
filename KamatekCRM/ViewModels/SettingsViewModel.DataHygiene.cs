using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: su1b-u12-data-hygiene-vm
    public partial class SettingsViewModel
    {
        public ObservableCollection<DataHygieneCategorySummaryDto> HygieneCategories { get; } = new();
        public ObservableCollection<DataHygieneFindingDto> HygieneFindings { get; } = new();
        private DataHygieneReportDto? _lastHygieneReport;

        [ObservableProperty]
        private bool _isHygieneBusy;

        [ObservableProperty]
        private string _hygieneStatusMessage = "Veritabanı anomalilerini kontrol etmek için 'Veritabanını Tara' butonuna basın.";

        [ObservableProperty]
        private string _selectedHygieneCategoryKey = "All";

        [RelayCommand]
        private async Task RunDataHygieneScanAsync()
        {
            if (IsHygieneBusy) return;
            var svc = (_serviceProvider ?? App.ServiceProvider)?.GetService<IDataHygieneService>();
            if (svc is null)
            {
                _toastService?.ShowError("Veri Hijyeni servisi bulunamadı.");
                return;
            }

            try
            {
                IsHygieneBusy = true;
                var res = await svc.RunDiagnosticScanAsync();
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "Tarama başarısız.");
                    return;
                }

                _lastHygieneReport = res.Value;
                HygieneCategories.Clear();
                HygieneCategories.Add(new DataHygieneCategorySummaryDto("All", "Tümü", res.Value.TotalIssueCount, res.Value.CriticalCount > 0 ? "Critical" : "Ok"));
                foreach (var c in res.Value.Categories)
                    HygieneCategories.Add(c);

                ApplyHygieneFilter("All");
                HygieneStatusMessage = $"Son tarama ({res.Value.ScannedAtUtc.ToLocalTime():HH:mm}): Toplam {res.Value.TotalIssueCount} bulgu ({res.Value.CriticalCount} kritik).";
                _toastService?.ShowSuccess(HygieneStatusMessage);
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Tarama hatası: {ex.Message}");
            }
            finally
            {
                IsHygieneBusy = false;
            }
        }

        [RelayCommand]
        private void FilterHygieneCategory(DataHygieneCategorySummaryDto? category)
            => ApplyHygieneFilter(category?.CategoryKey ?? "All");

        private void ApplyHygieneFilter(string categoryKey)
        {
            SelectedHygieneCategoryKey = categoryKey;
            HygieneFindings.Clear();
            if (_lastHygieneReport is null) return;

            var items = categoryKey == "All"
                ? _lastHygieneReport.Findings
                : _lastHygieneReport.Findings.Where(f => f.CategoryKey == categoryKey);

            foreach (var f in items)
                HygieneFindings.Add(f);
        }

        [RelayCommand]
        private void OpenHygieneFinding(DataHygieneFindingDto? finding)
        {
            if (finding is null) return;
            var launcher = (_serviceProvider ?? App.ServiceProvider)?.GetService<IWorkspaceTabLauncher>();
            if (launcher is null)
            {
                _toastService?.ShowInfo($"{finding.EntityType} #{finding.EntityId} — ilgili modülden açabilirsiniz.");
                return;
            }

            switch (finding.EntityType)
            {
                case "Customer":
                    launcher.OpenCustomerDetailTab(finding.EntityId);
                    break;
                default:
                    _toastService?.ShowInfo($"{finding.EntityType} #{finding.EntityId}: {finding.DisplayTitle}");
                    break;
            }
        }
    }
}
