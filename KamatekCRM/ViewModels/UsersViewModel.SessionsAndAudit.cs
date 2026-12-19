using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.Users;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    public partial class UsersViewModel
    {
        private readonly IIamAuditPdfService? _iamAuditPdfService;
        private CancellationTokenSource? _activityDebounceCts;

        public ObservableCollection<UserSessionDto> UserSessions { get; } = new();
        public ObservableCollection<UserActivityItemDto> UserActivities { get; } = new();

        public bool IsSessionsDrawerTab => ActiveDrawerTabIndex == 2 && DrawerMode == "EditProfile";
        public bool IsActivityDrawerTab => ActiveDrawerTabIndex == 3 && DrawerMode == "EditProfile";

        private string? _drawerAvatarPath;
        public string? DrawerAvatarPath
        {
            get => _drawerAvatarPath;
            set => SetProperty(ref _drawerAvatarPath, value);
        }

        private bool _drawerIsLockedOut;
        public bool DrawerIsLockedOut
        {
            get => _drawerIsLockedOut;
            set => SetProperty(ref _drawerIsLockedOut, value);
        }

        private bool _isForceLogoutConfirmVisible;
        public bool IsForceLogoutConfirmVisible
        {
            get => _isForceLogoutConfirmVisible;
            set => SetProperty(ref _isForceLogoutConfirmVisible, value);
        }

        private string _activitySearchText = string.Empty;
        public string ActivitySearchText
        {
            get => _activitySearchText;
            set
            {
                if (SetProperty(ref _activitySearchText, value))
                    TriggerDebouncedActivitySearch();
            }
        }

        private string? _lastExportedReportPath;
        public string? LastExportedReportPath
        {
            get => _lastExportedReportPath;
            set
            {
                if (SetProperty(ref _lastExportedReportPath, value))
                {
                    OnPropertyChanged(nameof(HasLastExportedReport));
                    OpenLastExportedReportCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _lastExportedReportBanner = string.Empty;
        public string LastExportedReportBanner
        {
            get => _lastExportedReportBanner;
            set => SetProperty(ref _lastExportedReportBanner, value);
        }

        public bool HasLastExportedReport => !string.IsNullOrWhiteSpace(LastExportedReportPath);

        private async Task LoadUserSessionsAndActivityAsync(int userId)
        {
            UserSessions.Clear();
            UserActivities.Clear();
            IsForceLogoutConfirmVisible = false;

            if (_userReadService is null || userId <= 0)
                return;

            var sessRes = await _userReadService.GetUserSessionsAsync(userId, 30);
            if (sessRes.IsSuccess && sessRes.Value is not null)
            {
                foreach (var s in sessRes.Value)
                    UserSessions.Add(s);
            }

            await LoadUserActivitiesCoreAsync(userId, ActivitySearchText, CancellationToken.None);
        }

        private void TriggerDebouncedActivitySearch()
        {
            _activityDebounceCts?.Cancel();
            _activityDebounceCts?.Dispose();
            var cts = new CancellationTokenSource();
            _activityDebounceCts = cts;
            DebouncedActivitySearchCoreAsync(cts.Token).SafeFireAndForget("UsersViewModel.DebouncedActivitySearch");
        }

        private async Task DebouncedActivitySearchCoreAsync(CancellationToken ct)
        {
            try
            {
                await Task.Delay(250, ct);
                if (_drawerTargetUserId > 0)
                    await LoadUserActivitiesCoreAsync(_drawerTargetUserId, ActivitySearchText, ct);
            }
            catch (OperationCanceledException)
            {
                // Yeni arama girişiyle iptal edildi.
            }
        }

        private async Task LoadUserActivitiesCoreAsync(int userId, string? search, CancellationToken ct)
        {
            if (_userReadService is null || userId <= 0)
                return;

            var res = await _userReadService.GetUserActivityTimelineAsync(userId, search, 50, ct);
            if (ct.IsCancellationRequested || !res.IsSuccess || res.Value is null)
                return;

            UserActivities.Clear();
            foreach (var item in res.Value)
                UserActivities.Add(item);
        }

        [RelayCommand]
        private async Task RefreshUserActivityAsync()
        {
            if (_drawerTargetUserId > 0)
                await LoadUserActivitiesCoreAsync(_drawerTargetUserId, ActivitySearchText, CancellationToken.None);
        }

        private bool CanManageDrawerTarget() => !IsBusy && IsAdmin && _drawerTargetUserId > 0 && _userCommandService is not null;

        [RelayCommand(CanExecute = nameof(CanManageDrawerTarget))]
        private async Task RevokeSessionAsync(UserSessionDto? session)
        {
            if (session is null || _userCommandService is null)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.RevokeSessionAsync(session.Id, CurrentUser?.Username ?? "Admin");
                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Oturum sonlandırılamadı." : res.Error;
                    return;
                }

                _toastService.ShowSuccess("Oturum Sonlandırıldı", $"#{session.Id} ({session.ClientType}) oturumu kapatıldı.");
                await LoadUserSessionsAndActivityAsync(_drawerTargetUserId);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanManageDrawerTarget))]
        private void RequestForceLogoutAll()
        {
            IsForceLogoutConfirmVisible = true;
        }

        [RelayCommand]
        private void CancelForceLogoutAll()
        {
            IsForceLogoutConfirmVisible = false;
        }

        [RelayCommand(CanExecute = nameof(CanManageDrawerTarget))]
        private async Task ConfirmForceLogoutAllAsync()
        {
            if (_userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.ForceLogoutAllSessionsAsync(_drawerTargetUserId, CurrentUser?.Username ?? "Admin");
                IsForceLogoutConfirmVisible = false;

                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Zorla çıkış uygulanamadı." : res.Error;
                    return;
                }

                _toastService.ShowSuccess("Zorla Çıkış Uygulandı", "Tüm aktif oturumlar sonlandırıldı ve SecurityStamp yenilendi.");
                DrawerStatusBanner = "Tüm aktif oturumlar sonlandırıldı ve oturum damgası yenilendi.";
                await LoadUserSessionsAndActivityAsync(_drawerTargetUserId);
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanManageDrawerTarget))]
        private async Task UnlockDrawerUserAsync()
        {
            if (_userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.UnlockUserAsync(_drawerTargetUserId, CurrentUser?.Username ?? "Admin");
                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Kilit açılamadı." : res.Error;
                    return;
                }

                DrawerIsLockedOut = false;
                _toastService.ShowSuccess("Kilit Açıldı", "Kullanıcı hesap kilidi kaldırıldı.");
                DrawerStatusBanner = "Hesap kilidi kaldırıldı.";
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task UploadDrawerAvatarAsync(string? sourceFilePath)
        {
            if (string.IsNullOrWhiteSpace(sourceFilePath) || _userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.UpdateUserAvatarAsync(_drawerTargetUserId, sourceFilePath, CurrentUser?.Username ?? "Admin");
                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Profil fotoğrafı yüklenemedi." : res.Error;
                    return;
                }

                DrawerAvatarPath = res.Value;
                _toastService.ShowSuccess("Fotoğraf Güncellendi", "Kullanıcı profil fotoğrafı kaydedildi.");
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task RemoveDrawerAvatarAsync()
        {
            if (_userCommandService is null || _drawerTargetUserId <= 0)
                return;

            IsBusy = true;
            try
            {
                var res = await _userCommandService.UpdateUserAvatarAsync(_drawerTargetUserId, null, CurrentUser?.Username ?? "Admin");
                if (!res.IsSuccess)
                {
                    DrawerStatusBanner = string.IsNullOrWhiteSpace(res.Error) ? "Fotoğraf kaldırılamadı." : res.Error;
                    return;
                }

                DrawerAvatarPath = null;
                _toastService.ShowSuccess("Fotoğraf Kaldırıldı", "Profil fotoğrafı temizlendi.");
                await LoadDirectoryUsersAsync(CancellationToken.None);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool CanExportAudit() => !IsBusy && IsAdmin && _userReadService is not null;

        [RelayCommand(CanExecute = nameof(CanExportAudit))]
        private async Task ExportSecurityAuditPdfAsync()
        {
            if (_userReadService is null || _iamAuditPdfService is null)
            {
                _toastService.ShowWarning("Uyarı", "Denetim PDF servisi yapılandırılmamış.");
                return;
            }

            IsBusy = true;
            try
            {
                var exportRes = await _userReadService.GetSecurityAuditExportAsync(CurrentUser?.Username ?? "Admin");
                if (!exportRes.IsSuccess || exportRes.Value is null)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(exportRes.Error) ? "Denetim verisi alınamadı." : exportRes.Error);
                    return;
                }

                var targetDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KamatekCRM", "Raporlar");
                Directory.CreateDirectory(targetDir);
                var filePath = Path.Combine(targetDir, $"IAM_Guvenlik_Denetim_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.pdf");

                await Task.Run(() => _iamAuditPdfService.GenerateSecurityAuditPdf(exportRes.Value, filePath));

                LastExportedReportPath = filePath;
                LastExportedReportBanner = $"Güvenlik Denetim PDF raporu oluşturuldu: {Path.GetFileName(filePath)}";
                _toastService.ShowSuccess("Denetim PDF Hazır", Path.GetFileName(filePath));
            }
            catch (Exception ex)
            {
                _toastService.ShowError("PDF Hatası", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanExportAudit))]
        private async Task ExportSecurityAuditCsvAsync()
        {
            if (_userReadService is null)
                return;

            IsBusy = true;
            try
            {
                var exportRes = await _userReadService.GetSecurityAuditExportAsync(CurrentUser?.Username ?? "Admin");
                if (!exportRes.IsSuccess || exportRes.Value is null)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(exportRes.Error) ? "Denetim verisi alınamadı." : exportRes.Error);
                    return;
                }

                var targetDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                    "KamatekCRM", "Raporlar");
                Directory.CreateDirectory(targetDir);
                var filePath = Path.Combine(targetDir, $"IAM_Guvenlik_Denetim_{DateTime.UtcNow.ToLocalTime():yyyyMMdd_HHmmss}.csv");

                await Task.Run(() => IamAuditCsvExporter.ExportToFile(exportRes.Value, filePath));

                LastExportedReportPath = filePath;
                LastExportedReportBanner = $"Güvenlik Denetim CSV raporu oluşturuldu: {Path.GetFileName(filePath)}";
                _toastService.ShowSuccess("Denetim CSV Hazır", Path.GetFileName(filePath));
            }
            catch (Exception ex)
            {
                _toastService.ShowError("CSV Hatası", ex.Message);
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool CanOpenLastExportedReport() => !string.IsNullOrWhiteSpace(LastExportedReportPath) && File.Exists(LastExportedReportPath);

        [RelayCommand(CanExecute = nameof(CanOpenLastExportedReport))]
        private void OpenLastExportedReport()
        {
            if (string.IsNullOrWhiteSpace(LastExportedReportPath) || !File.Exists(LastExportedReportPath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(LastExportedReportPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Dosya Açılamadı", ex.Message);
            }
        }

        [RelayCommand]
        private void DismissExportBanner()
        {
            LastExportedReportPath = null;
            LastExportedReportBanner = string.Empty;
        }
    }
}
