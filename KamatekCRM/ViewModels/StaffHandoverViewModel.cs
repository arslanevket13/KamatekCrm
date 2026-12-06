using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Repositories;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Personel izin/istifa görev devri penceresi ViewModel'i.
    /// </summary>
    public partial class StaffHandoverViewModel : ViewModelBase
    {
        private readonly IHandoverService _handoverService;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;

        public ObservableCollection<User> Users { get; } = new();

        private User? _fromUser;
        public User? FromUser
        {
            get => _fromUser;
            set
            {
                if (SetProperty(ref _fromUser, value))
                {
                    ExecuteHandoverCommand.NotifyCanExecuteChanged();
                    LoadPreviewAsync(value).SafeFireAndForget("StaffHandoverViewModel.LoadPreviewAsync");
                }
            }
        }

        private User? _toUser;
        public User? ToUser
        {
            get => _toUser;
            set
            {
                if (SetProperty(ref _toUser, value))
                {
                    ExecuteHandoverCommand.NotifyCanExecuteChanged();
                    RefreshConflictWarningsAsync().SafeFireAndForget("StaffHandoverViewModel.RefreshConflictWarnings");
                }
            }
        }

        private User? _secondaryToUser;
        public User? SecondaryToUser
        {
            get => _secondaryToUser;
            set
            {
                if (SetProperty(ref _secondaryToUser, value))
                {
                    ExecuteHandoverCommand.NotifyCanExecuteChanged();
                    RefreshConflictWarningsAsync().SafeFireAndForget("StaffHandoverViewModel.RefreshConflictWarnings");
                }
            }
        }

        public ObservableCollection<string> ConflictWarnings { get; } = new();
        public bool HasConflictWarnings => ConflictWarnings.Count > 0;

        private string _reason = string.Empty;
        public string Reason
        {
            get => _reason;
            set
            {
                if (SetProperty(ref _reason, value))
                {
                    ExecuteHandoverCommand.NotifyCanExecuteChanged();
                }
            }
        }

        [ObservableProperty]
        private int _openJobsCount;

        [ObservableProperty]
        private int _openInteractionsCount;

        [ObservableProperty]
        private int _openInstallationsCount;

        public event Action<bool>? RequestClose;

        public StaffHandoverViewModel(
            IHandoverService handoverService,
            IUnitOfWork unitOfWork,
            IDialogService dialogService,
            IToastService toastService)
        {
            _handoverService = handoverService ?? throw new ArgumentNullException(nameof(handoverService));
            _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
            _dialogService = dialogService ?? throw new ArgumentNullException(nameof(dialogService));
            _toastService = toastService ?? throw new ArgumentNullException(nameof(toastService));
        }

        public async Task InitializeAsync()
        {
            try
            {
                var all = await _unitOfWork.Repository<User>().GetAllAsync();
                Users.Clear();
                foreach (var u in all.Where(x => x.IsActive).OrderBy(x => x.AdSoyad))
                {
                    Users.Add(u);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Devir formu için personel listesi yüklenemedi.");
                _toastService.ShowError("Personel listesi yüklenemedi.");
            }
        }

        private async Task LoadPreviewAsync(User? user)
        {
            OpenJobsCount = 0;
            OpenInteractionsCount = 0;
            OpenInstallationsCount = 0;
            if (user is null) return;

            var res = await _handoverService.GetOpenWorkloadPreviewAsync(user.Id);
            if (res.IsSuccess && res.Value is not null)
            {
                OpenJobsCount = res.Value.TransferredServiceJobs;
                OpenInteractionsCount = res.Value.TransferredInteractions;
                OpenInstallationsCount = res.Value.TransferredInstallations;
            }
            await RefreshConflictWarningsAsync();
        }

        private async Task RefreshConflictWarningsAsync()
        {
            ConflictWarnings.Clear();
            OnPropertyChanged(nameof(HasConflictWarnings));

            if (FromUser is null || ToUser is null || FromUser.Id == ToUser.Id)
                return;

            var res = await _handoverService.GetConflictWarningsAsync(
                FromUser.Id,
                ToUser.Id,
                SecondaryToUser?.Id);

            if (res.IsSuccess && res.Value is not null)
            {
                foreach (var w in res.Value)
                {
                    ConflictWarnings.Add(w);
                }
                OnPropertyChanged(nameof(HasConflictWarnings));
            }
        }

        private bool CanExecuteHandover() =>
            FromUser is not null &&
            ToUser is not null &&
            FromUser.Id != ToUser.Id &&
            (SecondaryToUser is null || (SecondaryToUser.Id != FromUser.Id && SecondaryToUser.Id != ToUser.Id)) &&
            !string.IsNullOrWhiteSpace(Reason);

        [RelayCommand(CanExecute = nameof(CanExecuteHandover))]
        private async Task ExecuteHandoverAsync()
        {
            if (FromUser is null || ToUser is null) return;

            var targetDisplay = SecondaryToUser is null
                ? $"'{ToUser.AdSoyad}'"
                : $"'{ToUser.AdSoyad}' ve '{SecondaryToUser.AdSoyad}'";

            bool confirmed = await _dialogService.ShowConfirmationAsync(
                $"'{FromUser.AdSoyad}' personeline ait {OpenJobsCount} iş emri, {OpenInteractionsCount} talep ve {OpenInstallationsCount} montaj görevi {targetDisplay} personellerine devredilecek. Onaylıyor musunuz?",
                "Personel Görev Devri Onayı");
            if (!confirmed) return;

            var result = await _handoverService.ExecuteHandoverAsync(new HandoverRequest(
                FromUser.Id,
                ToUser.Id,
                Reason.Trim(),
                App.CurrentUser?.Username ?? "Sistem",
                SecondaryToUser?.Id));

            if (result.IsFailure || result.Value is null)
            {
                _toastService.ShowError(result.Error);
                return;
            }

            _toastService.ShowSuccess(
                $"Devir tamamlandı: {result.Value.TransferredServiceJobs} iş emri, {result.Value.TransferredInteractions} talep, {result.Value.TransferredInstallations} montaj devredildi.");
            RequestClose?.Invoke(true);
        }

        [RelayCommand]
        private void Cancel() => RequestClose?.Invoke(false);
    }
}
