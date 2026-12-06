using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Services;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Montaj ve Keşif randevu planlama penceresi için ViewModel.
    /// Takvim (DatePicker), saat dilimi seçici (08:30..18:00 + serbest giriş) ve
    /// canlı teknisyen çakışma kontrolü sağlar.
    /// </summary>
    public partial class SchedulePlanningViewModel : ViewModelBase
    {
        private readonly IServiceJobReadService _readService;
        private readonly IFieldChaosService? _chaosService;
        private readonly ISmartAlertEngine? _alertEngine;
        private readonly IToastService? _toastService;
        private readonly int _jobId;
        private CancellationTokenSource? _conflictCts;

        public ObservableCollection<PlanningQueueItemDto> ApprovedPlanningQueue { get; } = new();
        public bool HasPlanningQueue => ApprovedPlanningQueue.Count > 0;

        [ObservableProperty]
        private bool _hasStockShortage;

        [ObservableProperty]
        private string _stockShortageWarning = string.Empty;

        [ObservableProperty]
        private string _chaosActionFeedback = string.Empty;

        public string DialogTitle { get; }
        public string Subtitle { get; }
        public string ConfirmButtonText { get; }

        public ObservableCollection<ServiceJobTechnicianLookupDto> Technicians { get; } = new();
        public ObservableCollection<string> TimeSlots { get; } = new(new[]
        {
            "08:30", "09:00", "09:30", "10:00", "10:30", "11:00", "11:30", "12:00",
            "13:00", "13:30", "14:00", "14:30", "15:00", "15:30", "16:00", "16:30",
            "17:00", "17:30", "18:00"
        });

        public ObservableCollection<string> ConflictItems { get; } = new();

        private DateTime? _selectedDate;
        public DateTime? SelectedDate
        {
            get => _selectedDate;
            set
            {
                if (SetProperty(ref _selectedDate, value))
                {
                    ConfirmCommand.NotifyCanExecuteChanged();
                    TriggerConflictCheck();
                }
            }
        }

        private string _selectedTimeText = "09:30";
        public string SelectedTimeText
        {
            get => _selectedTimeText;
            set
            {
                if (SetProperty(ref _selectedTimeText, value))
                {
                    OnPropertyChanged(nameof(IsTimeValid));
                    OnPropertyChanged(nameof(TimeValidationMessage));
                    ConfirmCommand.NotifyCanExecuteChanged();
                    TriggerConflictCheck();
                }
            }
        }

        private ServiceJobTechnicianLookupDto? _selectedTechnician;
        public ServiceJobTechnicianLookupDto? SelectedTechnician
        {
            get => _selectedTechnician;
            set
            {
                if (SetProperty(ref _selectedTechnician, value))
                {
                    TriggerConflictCheck();
                }
            }
        }

        [ObservableProperty]
        private string _notes = string.Empty;

        [ObservableProperty]
        private bool _hasConflict;

        [ObservableProperty]
        private bool _isSlotAvailable;

        [ObservableProperty]
        private bool _isCheckingConflict;

        [ObservableProperty]
        private string _conflictSummary = string.Empty;

        public bool IsTimeValid => TryParseTime(SelectedTimeText, out _);
        public string TimeValidationMessage => IsTimeValid ? string.Empty : "Saat formatı SS:dd olmalıdır (ör. 09:30).";

        public DateTime? ScheduledDateUtc => BuildScheduledDateUtc();
        public int? SelectedTechnicianId => SelectedTechnician?.Id;
        public string? SelectedTechnicianName => SelectedTechnician?.FullName;

        public event Action<bool>? RequestClose;

        public SchedulePlanningViewModel(
            IServiceJobReadService readService,
            int jobId,
            string dialogTitle = "Montaj Planlama",
            string subtitle = "Tarih, saat aralığı ve teknisyen seçin.",
            string confirmButtonText = "Planla ve Kaydet",
            DateTime? initialDateLocal = null,
            string? initialNotes = null,
            IFieldChaosService? chaosService = null,
            ISmartAlertEngine? alertEngine = null,
            IToastService? toastService = null)
        {
            _readService = readService ?? throw new ArgumentNullException(nameof(readService));
            _chaosService = chaosService;
            _alertEngine = alertEngine;
            _toastService = toastService;
            _jobId = jobId;
            DialogTitle = dialogTitle;
            Subtitle = subtitle;
            ConfirmButtonText = confirmButtonText;

            var baseDate = initialDateLocal ?? DateTime.Today.AddDays(1).AddHours(9).AddMinutes(30);
            _selectedDate = baseDate.Date;
            _selectedTimeText = baseDate.TimeOfDay == TimeSpan.Zero ? "09:30" : baseDate.ToString("HH:mm", CultureInfo.InvariantCulture);
            _notes = initialNotes ?? string.Empty;

            ApprovedPlanningQueue.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPlanningQueue));
        }

        public async Task InitializeAsync(string? preferredTechnicianName = null)
        {
            try
            {
                var workspace = await _readService.GetWorkspaceAsync();
                if (workspace.IsSuccess && workspace.Value is not null)
                {
                    Technicians.Clear();
                    foreach (var tech in workspace.Value.Technicians)
                    {
                        Technicians.Add(tech);
                    }

                    if (!string.IsNullOrWhiteSpace(preferredTechnicianName))
                    {
                        SelectedTechnician = Technicians.FirstOrDefault(t =>
                            string.Equals(t.FullName, preferredTechnicianName, StringComparison.OrdinalIgnoreCase));
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Planlama penceresi teknisyen listesi yüklenemedi. JobId={JobId}", _jobId);
            }

            await LoadPlanningQueueAndStockAlertAsync();
            await CheckConflictAsync();
        }

        private async Task LoadPlanningQueueAndStockAlertAsync()
        {
            if (_chaosService == null) return;
            try
            {
                var qRes = await _chaosService.GetApprovedPlanningQueueAsync();
                ApprovedPlanningQueue.Clear();
                if (qRes.IsSuccess && qRes.Value != null)
                {
                    foreach (var item in qRes.Value)
                    {
                        ApprovedPlanningQueue.Add(item);
                    }

                    var currentJobItem = qRes.Value.FirstOrDefault(x => x.ServiceJobId == _jobId);
                    if (currentJobItem != null && currentJobItem.HasStockShortage)
                    {
                        HasStockShortage = true;
                        StockShortageWarning = $"Stok Eksiği: {currentJobItem.StockShortageSummary}";
                    }
                    else
                    {
                        HasStockShortage = false;
                        StockShortageWarning = string.Empty;
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Planlama kuyruğu ve stok uyarısı yüklenemedi.");
            }
        }

        [RelayCommand]
        private async Task ReportCustomerAbsentAsync()
        {
            if (_chaosService == null || _jobId <= 0) return;
            var targetUtc = ScheduledDateUtc ?? DateTime.UtcNow.AddDays(1);
            var res = await _chaosService.ReportCustomerAbsentAndRescheduleAsync(
                _jobId, targetUtc, App.CurrentUser?.Username ?? "Sistem", Notes);
            if (res.IsSuccess && res.Value != null)
            {
                ChaosActionFeedback = res.Value.Summary;
                _toastService?.ShowWarning(res.Value.Summary);
                RequestClose?.Invoke(true);
            }
            else
            {
                _toastService?.ShowError(res.Error ?? "Erteleme kaydedilemedi.");
            }
        }

        [RelayCommand]
        private async Task ReportMissingMaterialAsync()
        {
            if (_chaosService == null || _jobId <= 0) return;
            var detail = string.IsNullOrWhiteSpace(Notes) ? "Sahada eksik/yanlış malzeme tespit edildi" : Notes;
            var res = await _chaosService.ReportMissingOrWrongMaterialAsync(
                _jobId, detail, App.CurrentUser?.Username ?? "Sistem");
            if (res.IsSuccess && res.Value != null)
            {
                ChaosActionFeedback = res.Value.Summary;
                _toastService?.ShowWarning(res.Value.Summary);
                RequestClose?.Invoke(true);
            }
            else
            {
                _toastService?.ShowError(res.Error ?? "Malzeme bildirimi kaydedilemedi.");
            }
        }

        [RelayCommand]
        private async Task ReportCustomerCancelledAsync()
        {
            if (_chaosService == null || _jobId <= 0) return;
            var reason = string.IsNullOrWhiteSpace(Notes) ? "Müşteri montajdan caydı" : Notes;
            var res = await _chaosService.ReportCustomerCancelledAsync(
                _jobId, reason, App.CurrentUser?.Username ?? "Sistem");
            if (res.IsSuccess && res.Value != null)
            {
                ChaosActionFeedback = res.Value.Summary;
                _toastService?.ShowWarning(res.Value.Summary);
                RequestClose?.Invoke(true);
            }
            else
            {
                _toastService?.ShowError(res.Error ?? "İptal kaydedilemedi.");
            }
        }

        [RelayCommand]
        private async Task ReassignToTeamAsync()
        {
            if (_chaosService == null || _jobId <= 0 || SelectedTechnician == null)
            {
                _toastService?.ShowWarning("Devretmek için önce hedef teknisyeni seçin.");
                return;
            }
            var res = await _chaosService.ReassignToTeamAsync(
                _jobId, SelectedTechnician.Id, App.CurrentUser?.Username ?? "Sistem", Notes);
            if (res.IsSuccess && res.Value != null)
            {
                ChaosActionFeedback = res.Value.Summary;
                _toastService?.ShowSuccess(res.Value.Summary);
                RequestClose?.Invoke(true);
            }
            else
            {
                _toastService?.ShowError(res.Error ?? "Ekibe devir yapılamadı.");
            }
        }

        private bool CanConfirm() => SelectedDate.HasValue && IsTimeValid;

        [RelayCommand(CanExecute = nameof(CanConfirm))]
        private void Confirm()
        {
            RequestClose?.Invoke(true);
        }

        [RelayCommand]
        private void Cancel()
        {
            RequestClose?.Invoke(false);
        }

        private void TriggerConflictCheck()
        {
            _conflictCts?.Cancel();
            _conflictCts?.Dispose();
            _conflictCts = new CancellationTokenSource();
            var token = _conflictCts.Token;

            _ = RunConflictCheckDebouncedAsync(token);
        }

        private async Task RunConflictCheckDebouncedAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(180, token);
                if (token.IsCancellationRequested) return;
                await CheckConflictAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Yeni seçim geldiğinde önceki kontrol iptal edilir.
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teknisyen çakışma kontrolü sırasında hata oluştu. JobId={JobId}", _jobId);
            }
        }

        private async Task CheckConflictAsync(CancellationToken token = default)
        {
            ConflictItems.Clear();
            HasConflict = false;
            IsSlotAvailable = false;
            ConflictSummary = string.Empty;

            var scheduledUtc = BuildScheduledDateUtc();
            if (SelectedTechnician is null || !scheduledUtc.HasValue) return;

            IsCheckingConflict = true;
            try
            {
                var res = await _readService.CheckTechnicianConflictAsync(
                    SelectedTechnician.Id,
                    scheduledUtc.Value,
                    _jobId,
                    token);

                if (token.IsCancellationRequested) return;
                if (res.IsFailure || res.Value is null) return;

                if (res.Value.Count > 0)
                {
                    HasConflict = true;
                    ConflictSummary = $"{SelectedTechnician.FullName} için seçilen saat aralığında (±2 saat) {res.Value.Count} çakışan iş emri var:";
                    foreach (var job in res.Value)
                    {
                        var timeStr = job.ScheduledDate.HasValue
                            ? job.ScheduledDate.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
                            : "Saatsiz";
                        ConflictItems.Add($"#{job.Id} — {job.CustomerFullName} ({timeStr})");
                    }
                }
                else
                {
                    IsSlotAvailable = true;
                    ConflictSummary = $"{SelectedTechnician.FullName} seçilen tarih ve saat aralığında müsait.";
                }
            }
            catch (OperationCanceledException)
            {
                // İptal edildi.
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teknisyen çakışma sorgusu başarısız. TechId={TechId}", SelectedTechnician.Id);
            }
            finally
            {
                IsCheckingConflict = false;
            }
        }

        private DateTime? BuildScheduledDateUtc()
        {
            if (!SelectedDate.HasValue || !TryParseTime(SelectedTimeText, out var time)) return null;
            var localDt = DateTime.SpecifyKind(SelectedDate.Value.Date.Add(time), DateTimeKind.Local);
            return localDt.ToUniversalTime();
        }

        private static bool TryParseTime(string? text, out TimeSpan time)
        {
            time = default;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var trimmed = text.Trim();
            return TimeSpan.TryParseExact(trimmed, new[] { @"hh\:mm", @"h\:mm" }, CultureInfo.InvariantCulture, out time)
                   && time.TotalHours >= 0 && time.TotalHours < 24;
        }
    }
}
