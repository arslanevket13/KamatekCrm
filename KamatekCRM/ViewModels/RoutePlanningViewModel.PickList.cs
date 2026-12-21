using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf3b-w09-route-planning-picklist
    public partial class RoutePlanningViewModel
    {
        public ObservableCollection<Warehouse> PickListSourceWarehouses { get; } = new();
        public ObservableCollection<Warehouse> PickListVehicleWarehouses { get; } = new();
        public ObservableCollection<PickListLineDto> PickListLines { get; } = new();

        [ObservableProperty]
        private Warehouse? _selectedSourceWarehouse;

        [ObservableProperty]
        private Warehouse? _selectedVehicleWarehouse;

        [ObservableProperty]
        private bool _isPickListBusy;

        [ObservableProperty]
        private string? _pickListStatusMessage;

        [ObservableProperty]
        private string? _lastPickListPdfPath;

        public bool HasPickListLines => PickListLines.Count > 0;
        public bool HasPickListPdf => !string.IsNullOrWhiteSpace(LastPickListPdfPath) && File.Exists(LastPickListPdfPath);

        [RelayCommand]
        private async Task LoadPickListWarehousesAsync()
        {
            try
            {
                var factory = App.ServiceProvider?.GetService<IDbContextFactory<AppDbContext>>();
                if (factory is null) return;

                await using var ctx = await factory.CreateDbContextAsync();
                var list = await ctx.Warehouses.AsNoTracking()
                    .Where(w => w.IsActive && !w.IsQuarantine)
                    .OrderBy(w => w.Name)
                    .ToListAsync();

                PickListSourceWarehouses.Clear();
                PickListVehicleWarehouses.Clear();
                foreach (var w in list)
                {
                    if (w.Type == WarehouseType.Vehicle)
                        PickListVehicleWarehouses.Add(w);
                    else
                        PickListSourceWarehouses.Add(w);
                }

                SelectedSourceWarehouse ??= PickListSourceWarehouses.FirstOrDefault();
                if (SelectedTechnician?.VehicleWarehouseId is > 0)
                {
                    SelectedVehicleWarehouse = PickListVehicleWarehouses.FirstOrDefault(w => w.Id == SelectedTechnician.VehicleWarehouseId.Value)
                        ?? SelectedVehicleWarehouse
                        ?? PickListVehicleWarehouses.FirstOrDefault();
                }
                else
                {
                    SelectedVehicleWarehouse ??= PickListVehicleWarehouses.FirstOrDefault();
                }
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Depo listesi yüklenemedi: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task CalculateMorningPickListAsync()
        {
            if (IsPickListBusy) return;
            if (SelectedSourceWarehouse is null)
            {
                await LoadPickListWarehousesAsync();
                if (SelectedSourceWarehouse is null)
                {
                    _toastService?.ShowWarning("Kaynak depo seçilmelidir.");
                    return;
                }
            }

            var jobIds = RoutePoints
                .Where(r => r.ServiceJobId.HasValue)
                .Select(r => r.ServiceJobId!.Value)
                .Distinct()
                .ToList();
            if (jobIds.Count == 0)
            {
                PickListLines.Clear();
                PickListStatusMessage = "Rotada atanmış iş emri bulunmuyor.";
                OnPropertyChanged(nameof(HasPickListLines));
                return;
            }

            var svc = App.ServiceProvider?.GetService<IFieldLogisticsService>();
            if (svc is null)
            {
                _toastService?.ShowError("Saha lojistik servisi bulunamadı.");
                return;
            }

            IsPickListBusy = true;
            try
            {
                var res = await svc.BuildDailyPickListAsync(
                    SelectedTechnician?.Id,
                    jobIds,
                    SelectedSourceWarehouse.Id,
                    SelectedVehicleWarehouse?.Id);

                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "Pick-List hesaplanamadı.");
                    return;
                }

                PickListLines.Clear();
                foreach (var line in res.Value.Lines) PickListLines.Add(line);
                PickListStatusMessage = $"{PickListLines.Count} ürün satırı hesaplandı ({res.Value.TotalShortageLines} eksik stok).";
                OnPropertyChanged(nameof(HasPickListLines));
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"Pick-List hatası: {ex.Message}");
            }
            finally
            {
                IsPickListBusy = false;
            }
        }

        [RelayCommand]
        private async Task TransferPickListToVehicleAsync()
        {
            if (IsPickListBusy) return;
            if (SelectedSourceWarehouse is null || SelectedVehicleWarehouse is null)
            {
                _toastService?.ShowWarning("Kaynak depo ve araç deposu seçilmelidir.");
                return;
            }

            var jobIds = RoutePoints.Where(r => r.ServiceJobId.HasValue).Select(r => r.ServiceJobId!.Value).Distinct().ToList();
            var svc = App.ServiceProvider?.GetService<IFieldLogisticsService>();
            if (svc is null) return;

            IsPickListBusy = true;
            try
            {
                var actor = App.ServiceProvider?.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
                var res = await svc.TransferPickListToVehicleAsync(new TransferPickListRequest(
                    SelectedTechnician?.Id, jobIds, SelectedSourceWarehouse.Id, SelectedVehicleWarehouse.Id, actor));

                if (res.IsFailure || res.Value is null)
                {
                    _toastService?.ShowError(res.Error ?? "Araç deposu transferi başarısız.");
                    return;
                }

                PickListStatusMessage = $"{res.Value.TransferredProductLines} kalem ({res.Value.TotalUnitsTransferred} adet) araç deposuna aktarıldı.";
                _toastService?.ShowSuccess(PickListStatusMessage);
                await CalculateMorningPickListAsync();
            }
            finally
            {
                IsPickListBusy = false;
            }
        }

        [RelayCommand]
        private async Task ExportPickListPdfAsync()
        {
            if (PickListLines.Count == 0)
            {
                await CalculateMorningPickListAsync();
                if (PickListLines.Count == 0) return;
            }

            try
            {
                var pdf = App.ServiceProvider?.GetService<PdfService>();
                if (pdf is null)
                {
                    _toastService?.ShowError("PDF servisi bulunamadı.");
                    return;
                }

                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "KamatekCRM", "Reports");
                Directory.CreateDirectory(dir);
                var filePath = Path.Combine(dir, $"PickList_{DateTime.UtcNow:yyyyMMdd_HHmmss}.pdf");
                var jobsSummary = string.Join(", ", RoutePoints.Where(r => r.ServiceJobId.HasValue).Select(r => $"#{r.ServiceJobId!.Value}").Distinct());

                pdf.GenerateTechnicianPickListPdf(new TechnicianPickListPdfModel(
                    SelectedTechnician?.AdSoyad ?? SelectedTechnician?.Ad ?? "Teknisyen",
                    SelectedDate,
                    SelectedSourceWarehouse?.Name ?? "Ana Depo",
                    SelectedVehicleWarehouse?.Name ?? "Seçilmedi",
                    string.IsNullOrWhiteSpace(jobsSummary) ? "-" : jobsSummary,
                    PickListLines.ToList()), filePath);

                LastPickListPdfPath = filePath;
                OnPropertyChanged(nameof(HasPickListPdf));
                PickListStatusMessage = $"Pick-List PDF kaydedildi: {Path.GetFileName(filePath)}";
                _toastService?.ShowSuccess("Sabah Çıkış Pick-List PDF oluşturuldu.");
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"PDF oluşturulamadı: {ex.Message}");
            }
        }

        [RelayCommand]
        private void OpenLastPickListPdf()
        {
            if (!HasPickListPdf || string.IsNullOrWhiteSpace(LastPickListPdfPath)) return;
            try
            {
                Process.Start(new ProcessStartInfo(LastPickListPdfPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService?.ShowError($"PDF açılamadı: {ex.Message}");
            }
        }
    }
}
