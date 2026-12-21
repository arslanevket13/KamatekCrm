using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Suppliers;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    // @anchor: wf2b-w06-repair-rma-and-loaner
    public partial class RepairListViewModel
    {
        public ObservableCollection<ServiceJobLoanerDto> ActiveLoaners { get; } = new();

        [ObservableProperty]
        private string _newLoanerDescription = string.Empty;

        [ObservableProperty]
        private string _newLoanerSerialNumber = string.Empty;

        [ObservableProperty]
        private string _rmaDefectSummary = string.Empty;

        [ObservableProperty]
        private int _rmaSupplierId;

        [ObservableProperty]
        private int _rmaProductId;

        public bool HasActiveLoaners => ActiveLoaners.Count > 0;

        [RelayCommand]
        private async Task LoadActiveLoanersAsync()
        {
            ActiveLoaners.Clear();
            if (SelectedJob is null)
            {
                OnPropertyChanged(nameof(HasActiveLoaners));
                return;
            }

            var svc = _serviceProvider.GetService<ISupplier360Service>();
            if (svc is null) return;

            var res = await svc.GetActiveLoanersForJobAsync(SelectedJob.Id);
            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var l in res.Value) ActiveLoaners.Add(l);
            }
            OnPropertyChanged(nameof(HasActiveLoaners));
        }

        [RelayCommand]
        private async Task IssueLoanerForSelectedJobAsync()
        {
            if (SelectedJob is null || string.IsNullOrWhiteSpace(NewLoanerDescription))
            {
                _toastService.ShowWarning("İş emri ve ikame cihaz açıklaması zorunludur.");
                return;
            }

            var svc = _serviceProvider.GetService<ISupplier360Service>();
            if (svc is null) return;

            var actor = _serviceProvider.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
            var res = await svc.IssueLoanerDeviceAsync(new IssueLoanerDeviceRequest(
                ServiceJobId: SelectedJob.Id,
                DeviceDescription: NewLoanerDescription.Trim(),
                SerialNumber: string.IsNullOrWhiteSpace(NewLoanerSerialNumber) ? null : NewLoanerSerialNumber.Trim(),
                IssuedBy: actor));

            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowError(res.Error ?? "İkame cihaz zimmetlenemedi.");
                return;
            }

            ActiveLoaners.Insert(0, res.Value);
            OnPropertyChanged(nameof(HasActiveLoaners));
            NewLoanerDescription = string.Empty;
            NewLoanerSerialNumber = string.Empty;
            _toastService.ShowSuccess($"İkame cihaz zimmetlendi: {res.Value.DeviceDescription}");
        }

        [RelayCommand]
        private async Task ReturnLoanerDeviceAsync(ServiceJobLoanerDto? loaner)
        {
            if (loaner is null) return;
            var svc = _serviceProvider.GetService<ISupplier360Service>();
            if (svc is null) return;

            var actor = _serviceProvider.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
            var res = await svc.ReturnLoanerDeviceAsync(loaner.Id, actor);
            if (res.IsFailure)
            {
                _toastService.ShowError(res.Error ?? "İkame cihaz iade alınamadı.");
                return;
            }

            ActiveLoaners.Remove(loaner);
            OnPropertyChanged(nameof(HasActiveLoaners));
            _toastService.ShowSuccess($"İkame cihaz geri alındı: {loaner.DeviceDescription}");
        }

        [RelayCommand]
        private async Task SendSelectedJobToSupplierRmaAsync()
        {
            if (SelectedJob is null || RmaSupplierId <= 0 || RmaProductId <= 0)
            {
                _toastService.ShowWarning("RMA için iş emri, tedarikçi ve ürün ID seçilmelidir.");
                return;
            }

            var reason = string.IsNullOrWhiteSpace(RmaDefectSummary)
                ? (string.IsNullOrWhiteSpace(SelectedJob.Description) ? SelectedJob.Title : SelectedJob.Description)
                : RmaDefectSummary.Trim();

            var svc = _serviceProvider.GetService<ISupplier360Service>();
            if (svc is null) return;

            var actor = _serviceProvider.GetService<IAuthService>()?.CurrentUser?.Username ?? "Sistem";
            var res = await svc.CreateSupplierRmaFromServiceJobAsync(new CreateRmaFromJobRequest(
                ServiceJobId: SelectedJob.Id,
                SupplierId: RmaSupplierId,
                ProductId: RmaProductId,
                DefectReason: reason,
                SerialNumber: SelectedJob.SerialNumber,
                CreatedBy: actor));

            if (res.IsFailure || res.Value is null)
            {
                _toastService.ShowError(res.Error ?? "Tedarikçi RMA oluşturulamadı.");
                return;
            }

            RmaDefectSummary = string.Empty;
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("Suppliers", RmaSupplierId));
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", SelectedJob.Id));
            _toastService.ShowSuccess($"RMA #{res.Value.RmaNumber} oluşturuldu ve iş emrine bağlandı.");
        }
    }
}
