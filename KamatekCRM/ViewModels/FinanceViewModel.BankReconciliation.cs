using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public sealed partial class BankCsvSelectableRow : ObservableObject
    {
        public BankCsvPreviewRowDto Row { get; }
        [ObservableProperty] private bool _isSelected;

        public BankCsvSelectableRow(BankCsvPreviewRowDto row)
        {
            Row = row;
            _isSelected = !row.AlreadyImported && row.MatchType != "Unmatched";
        }
    }

    // @anchor: su3b-u07-finance-bank-reconciliation-vm
    public partial class FinanceViewModel
    {
        public ObservableCollection<BankCsvSelectableRow> BankCsvRows { get; } = new();
        public ObservableCollection<RecurringExpenseDriftDto> ExpenseDrifts { get; } = new();

        [ObservableProperty] private DailyBreakEvenStatusDto? _dailyBreakEven;
        [ObservableProperty] private string? _bankCsvFilePath;
        [ObservableProperty] private string? _bankCsvFileHash;
        [ObservableProperty] private string? _bankReconcileStatus;
        [ObservableProperty] private string? _lastAccountantZipPath;
        [ObservableProperty] private bool _isBankReconcileBusy;

        public bool HasBankCsvRows => BankCsvRows.Count > 0;
        public bool HasExpenseDrifts => ExpenseDrifts.Count > 0;
        public bool HasDailyBreakEven => DailyBreakEven is not null;
        public bool HasAccountantZip => !string.IsNullOrWhiteSpace(LastAccountantZipPath) && File.Exists(LastAccountantZipPath);
        public string DailyBreakEvenDisplay => DailyBreakEven is { CostMasked: false } d
            ? $"Net: {d.NetRevenueToday:N0} ₺ / Hedef: {d.BreakEvenRevenueRequired ?? 0m:N0} ₺ (%{d.ProgressPercent ?? 0m:N0})"
            : "Maliyet yetkisi gereklidir";

        [RelayCommand]
        private async Task LoadBreakEvenAndDriftAsync()
        {
            var svc = App.ServiceProvider?.GetService<IBankCsvMatcherService>();
            if (svc is null) return;

            try
            {
                var be = await svc.GetDailyBreakEvenStatusAsync();
                if (be.IsSuccess && be.Value is not null)
                {
                    DailyBreakEven = be.Value;
                    OnPropertyChanged(nameof(HasDailyBreakEven));
                    OnPropertyChanged(nameof(DailyBreakEvenDisplay));
                }

                var drift = await svc.GetRecurringExpenseDriftAsync();
                ExpenseDrifts.Clear();
                if (drift.IsSuccess && drift.Value is not null)
                {
                    foreach (var d in drift.Value)
                        ExpenseDrifts.Add(d);
                }
                OnPropertyChanged(nameof(HasExpenseDrifts));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Başabaş / sapma hatası: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task PreviewBankCsvFileAsync(string? csvPath)
        {
            if (IsBankReconcileBusy) return;
            var svc = App.ServiceProvider?.GetService<IBankCsvMatcherService>();
            if (svc is null) return;

            var path = csvPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "CSV Dosyaları (*.csv)|*.csv|Tüm Dosyalar (*.*)|*.*" };
                if (dlg.ShowDialog() != true) return;
                path = dlg.FileName;
            }

            try
            {
                IsBankReconcileBusy = true;
                var res = await svc.PreviewBankCsvAsync(path, 0);
                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "CSV önizleme başarısız.");
                    return;
                }

                BankCsvFilePath = path;
                BankCsvFileHash = res.Value.FileHashSha256;
                BankCsvRows.Clear();
                foreach (var r in res.Value.Rows)
                    BankCsvRows.Add(new BankCsvSelectableRow(r));
                OnPropertyChanged(nameof(HasBankCsvRows));
                BankReconcileStatus = $"{res.Value.TotalRows} satır | Kesin: {res.Value.ExactCount} | Olası: {res.Value.ProbableCount} | Önceden İşli: {res.Value.AlreadyImportedCount}";
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"CSV hatası: {ex.Message}");
            }
            finally
            {
                IsBankReconcileBusy = false;
            }
        }

        [RelayCommand]
        private async Task ApplySelectedBankMatchesAsync()
        {
            if (IsBankReconcileBusy || string.IsNullOrWhiteSpace(BankCsvFilePath) || string.IsNullOrWhiteSpace(BankCsvFileHash)) return;
            var svc = App.ServiceProvider?.GetService<IBankCsvMatcherService>();
            if (svc is null) return;

            var selected = BankCsvRows
                .Where(x => x.IsSelected && !x.Row.AlreadyImported)
                .Select(x => new ApplyBankMatchLineRequest(
                    x.Row.RowHashSha256, x.Row.TransactionDateLocal, x.Row.Amount, x.Row.Description, x.Row.MatchType, x.Row.MatchedEntityId))
                .ToList();

            if (selected.Count == 0)
            {
                _toastService?.ShowWarning("İşlenecek satır seçilmedi.");
                return;
            }

            try
            {
                IsBankReconcileBusy = true;
                var req = new ApplyBankMatchesRequest(0, Path.GetFileName(BankCsvFilePath), BankCsvFileHash, selected);
                var res = await svc.ApplyMatchedBankRowsAsync(req, Environment.UserName);
                if (res.IsSuccess)
                {
                    _toastService?.ShowSuccess($"{res.Value} banka hareketi işlendi.");
                    BankReconcileStatus = $"{res.Value} satır başarıyla kaydedildi.";
                }
                else
                {
                    _toastService?.ShowError(res.Error ?? "Banka mutabakatı işlenemedi.");
                }
            }
            finally
            {
                IsBankReconcileBusy = false;
            }
        }

        [RelayCommand]
        private async Task ExportAccountantZipAsync()
        {
            if (IsBankReconcileBusy) return;
            var svc = App.ServiceProvider?.GetService<IBankCsvMatcherService>();
            if (svc is null) return;

            try
            {
                IsBankReconcileBusy = true;
                var now = DateTime.UtcNow.AddHours(3);
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KamatekCRM", "Reports");
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, $"MuhasebeciPaketi_{now.Year}_{now.Month:D2}_{DateTime.UtcNow:HHmmss}.zip");

                var res = await svc.ExportMonthEndAccountantZipAsync(now.Year, now.Month, path, Environment.UserName);
                if (res.IsSuccess && !string.IsNullOrWhiteSpace(res.Value))
                {
                    LastAccountantZipPath = res.Value;
                    OnPropertyChanged(nameof(HasAccountantZip));
                    _toastService?.ShowSuccess($"Muhasebeci ZIP hazır: {Path.GetFileName(res.Value)}");
                }
                else
                {
                    _toastService?.ShowError(res.Error ?? "ZIP oluşturulamadı.");
                }
            }
            finally
            {
                IsBankReconcileBusy = false;
            }
        }

        [RelayCommand]
        private void OpenLastAccountantZip()
        {
            if (!HasAccountantZip || string.IsNullOrWhiteSpace(LastAccountantZipPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(LastAccountantZipPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"ZIP açılamadı: {ex.Message}");
            }
        }
    }
}
