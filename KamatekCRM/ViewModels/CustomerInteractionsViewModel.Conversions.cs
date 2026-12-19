using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.CustomerInteractions;
using KamatekCrm.Events;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public partial class CustomerInteractionsViewModel
    {
        public ObservableCollection<InteractionAttachmentDto> SelectedAttachments { get; } = new();

        public ObservableCollection<string> QuickLogChannels { get; } = new()
        {
            "Telefon", "WhatsApp", "E-posta", "Not"
        };

        public ObservableCollection<string> QuickLogOutcomes { get; } = new()
        {
            "Ulaşıldı", "Ulaşılamadı", "Fiyat Verildi", "Randevu Alındı"
        };

        public ObservableCollection<string> RequestSnoozePills { get; } = new()
        {
            "+2 Saat", "Bugün 17:00", "Yarın 10:00", "Haftaya"
        };

        private bool _isConversionBusy;
        public bool IsConversionBusy
        {
            get => _isConversionBusy;
            set
            {
                if (SetProperty(ref _isConversionBusy, value))
                {
                    NotifyConversionCommands();
                }
            }
        }

        private string _selectedQuickLogChannel = "Telefon";
        public string SelectedQuickLogChannel
        {
            get => _selectedQuickLogChannel;
            set => SetProperty(ref _selectedQuickLogChannel, value);
        }

        private string _selectedQuickLogOutcome = "Ulaşıldı";
        public string SelectedQuickLogOutcome
        {
            get => _selectedQuickLogOutcome;
            set => SetProperty(ref _selectedQuickLogOutcome, value);
        }

        private string _quickLogNoteText = string.Empty;
        public string QuickLogNoteText
        {
            get => _quickLogNoteText;
            set => SetProperty(ref _quickLogNoteText, value);
        }

        public bool IsSelectedLead => SelectedInteraction is not null && (!SelectedInteraction.CustomerId.HasValue || SelectedInteraction.CustomerId.Value <= 0);
        public bool HasConvertedRecord => SelectedInteraction is not null && SelectedInteraction.RelatedEntityId.HasValue && SelectedInteraction.RelatedEntityId.Value > 0;
        public string ConvertedRecordBadgeText => HasConvertedRecord
            ? $"Bağlı Kayıt: {SelectedInteraction!.RelatedEntityType} {SelectedInteraction.RelatedEntityNumber ?? "#" + SelectedInteraction.RelatedEntityId}"
            : string.Empty;

        public string ActiveStageDisplay => SelectedInteraction?.Status switch
        {
            InteractionStatus.New => "Yeni",
            InteractionStatus.Seen or InteractionStatus.Assigned or InteractionStatus.InProgress => "İşlemde",
            InteractionStatus.WaitingCustomer => "Müşteri Bekleniyor",
            InteractionStatus.WaitingManager => "Yönetici Onayı",
            InteractionStatus.Completed => "Tamamlandı",
            InteractionStatus.Scheduled => "Planlandı",
            InteractionStatus.Cancelled => "İptal",
            _ => "-"
        };

        private void OnSelectedInteractionChangedForC2(CustomerInteractionDto? value)
        {
            OnPropertyChanged(nameof(IsSelectedLead));
            OnPropertyChanged(nameof(HasConvertedRecord));
            OnPropertyChanged(nameof(ConvertedRecordBadgeText));
            OnPropertyChanged(nameof(ActiveStageDisplay));
            NotifyConversionCommands();

            SelectedAttachments.Clear();
            if (value is not null && value.Id > 0)
            {
                LoadSelectedAttachmentsAsync(value.Id).SafeFireAndForget("CustomerInteractionsViewModel.LoadSelectedAttachments");
            }
        }

        private void NotifyConversionCommands()
        {
            SetRequestStageCommand.NotifyCanExecuteChanged();
            QuickSnoozeRequestCommand.NotifyCanExecuteChanged();
            SubmitQuickLogCommand.NotifyCanExecuteChanged();
            ConvertLeadToCustomerCommand.NotifyCanExecuteChanged();
            ConvertToRepairCommand.NotifyCanExecuteChanged();
            ConvertToMaterialQuoteCommand.NotifyCanExecuteChanged();
            ConvertToProjectQuoteCommand.NotifyCanExecuteChanged();
            OpenConvertedRecordCommand.NotifyCanExecuteChanged();
        }

        private async Task LoadSelectedAttachmentsAsync(int interactionId)
        {
            var res = await _readService.GetAttachmentsAsync(interactionId);
            if (!res.IsSuccess || res.Value is null) return;

            SelectedAttachments.Clear();
            foreach (var att in res.Value)
                SelectedAttachments.Add(att);
        }

        private bool CanRunSelectedRequestAction() => !IsConversionBusy && SelectedInteraction is not null;

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private async Task SetRequestStageAsync(string? stageKey)
        {
            if (SelectedInteraction is null || string.IsNullOrWhiteSpace(stageKey)) return;

            var status = stageKey switch
            {
                "New" => InteractionStatus.New,
                "InProgress" => InteractionStatus.InProgress,
                "WaitingCustomer" => InteractionStatus.WaitingCustomer,
                "WaitingManager" => InteractionStatus.WaitingManager,
                "Completed" => InteractionStatus.Completed,
                _ => SelectedInteraction.Status
            };

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.UpdateStatusAsync(new UpdateCustomerInteractionStatusDto
                {
                    InteractionId = SelectedInteraction.Id,
                    NewStatus = status,
                    Reason = $"Aşama güncellendi: {stageKey}"
                });

                if (!res.IsSuccess)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Aşama güncellenemedi." : res.Error);
                    return;
                }

                await RefreshSelectedInteractionAndQueueAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess("Aşama Güncellendi", $"Talep durumu '{ActiveStageDisplay}' olarak işaretlendi.");
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private async Task QuickSnoozeRequestAsync(string? preset)
        {
            if (SelectedInteraction is null || string.IsNullOrWhiteSpace(preset)) return;

            var localNow = DateTime.UtcNow.ToLocalTime();
            DateTime untilUtc = preset switch
            {
                "+2 Saat" => DateTime.UtcNow.AddHours(2),
                "Bugün 17:00" => new DateTime(localNow.Year, localNow.Month, localNow.Day, 17, 0, 0, DateTimeKind.Local).ToUniversalTime(),
                "Yarın 10:00" => new DateTime(localNow.Year, localNow.Month, localNow.Day, 10, 0, 0, DateTimeKind.Local).AddDays(1).ToUniversalTime(),
                "Haftaya" => DateTime.UtcNow.AddDays(7),
                _ => DateTime.UtcNow.AddHours(2)
            };

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.SnoozeInteractionAsync(SelectedInteraction.Id, untilUtc, $"Hızlı erteleme: {preset}");
                if (!res.IsSuccess)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Erteleme yapılamadı." : res.Error);
                    return;
                }

                await RefreshSelectedInteractionAndQueueAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess("Ertelendi", $"Geri arama '{preset}' olarak güncellendi.");
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        [RelayCommand]
        private void SelectQuickLogChannel(string? channel)
        {
            if (!string.IsNullOrWhiteSpace(channel))
                SelectedQuickLogChannel = channel;
        }

        [RelayCommand]
        private void SelectQuickLogOutcome(string? outcome)
        {
            if (!string.IsNullOrWhiteSpace(outcome))
                SelectedQuickLogOutcome = outcome;
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private async Task SubmitQuickLogAsync()
        {
            if (SelectedInteraction is null) return;

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.AddQuickInteractionLogAsync(
                    SelectedInteraction.Id,
                    SelectedQuickLogChannel,
                    SelectedQuickLogOutcome,
                    QuickLogNoteText,
                    _authService.CurrentUser?.Username ?? "Sistem");

                if (!res.IsSuccess)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "İletişim kaydı eklenemedi." : res.Error);
                    return;
                }

                QuickLogNoteText = string.Empty;
                await RefreshSelectedInteractionAndQueueAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess("Log Eklendi", $"{SelectedQuickLogChannel} — {SelectedQuickLogOutcome} zaman çizelgesine işlendi.");
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        // ======================== DRAG & DROP ATTACHMENTS (0 ShowDialog) ========================

        [RelayCommand]
        private async Task AddAttachmentFromFileAsync(string? sourceFilePath)
        {
            if (SelectedInteraction is null || string.IsNullOrWhiteSpace(sourceFilePath)) return;

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.AddAttachmentAsync(
                    SelectedInteraction.Id,
                    sourceFilePath,
                    _authService.CurrentUser?.Username ?? "Sistem");

                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService.ShowError("Ek Hatası", string.IsNullOrWhiteSpace(res.Error) ? "Dosya eklenemedi." : res.Error);
                    return;
                }

                await LoadSelectedAttachmentsAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess("Dosya Eklendi", res.Value.FileName);
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        [RelayCommand]
        private void OpenAttachment(InteractionAttachmentDto? att)
        {
            if (att is null || string.IsNullOrWhiteSpace(att.RelativePath)) return;

            try
            {
                var mediaRoot = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "KamatekCRM");
                var normalized = att.RelativePath.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                var fullPath = Path.GetFullPath(Path.Combine(mediaRoot, normalized));

                if (!File.Exists(fullPath))
                {
                    _toastService.ShowWarning("Dosya Bulunamadı", "Ek dosya diskte bulunamadı.");
                    return;
                }

                Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _toastService.ShowError("Açılamadı", ex.Message);
            }
        }

        [RelayCommand]
        private async Task RemoveAttachmentAsync(InteractionAttachmentDto? att)
        {
            if (att is null || SelectedInteraction is null) return;

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.SoftDeleteAttachmentAsync(att.Id, _authService.CurrentUser?.Username ?? "Sistem");
                if (!res.IsSuccess)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Ek kaldırılamadı." : res.Error);
                    return;
                }

                await LoadSelectedAttachmentsAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess("Ek Kaldırıldı", $"{att.FileName} pasife alındı.");
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        // ======================== 1-CLICK ERP CONVERSION BRIDGES ========================

        private bool CanConvertLead() => !IsConversionBusy && IsSelectedLead;

        [RelayCommand(CanExecute = nameof(CanConvertLead))]
        private async Task ConvertLeadToCustomerAsync()
        {
            if (SelectedInteraction is null) return;

            IsConversionBusy = true;
            try
            {
                var res = await _commandService.ConvertLeadToCustomerAsync(
                    SelectedInteraction.Id,
                    _authService.CurrentUser?.Username ?? "Sistem");

                if (!res.IsSuccess || res.Value is null)
                {
                    _toastService.ShowError("Hata", string.IsNullOrWhiteSpace(res.Error) ? "Müşteriye çevrilemedi." : res.Error);
                    return;
                }

                await RefreshSelectedInteractionAndQueueAsync(SelectedInteraction.Id);
                _toastService.ShowSuccess(
                    res.Value.WasExistingCustomer ? "Müşteri Eşleştirildi" : "Müşteri Oluşturuldu",
                    $"{res.Value.CustomerName} ({res.Value.CustomerCode}) talebe bağlandı.");
            }
            finally
            {
                IsConversionBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private void ConvertToRepair()
        {
            if (SelectedInteraction is null) return;
            if (HasConvertedRecord)
            {
                _toastService.ShowWarning("Mükerrer Dönüşüm Engellendi", $"{ConvertedRecordBadgeText} zaten mevcut.");
                return;
            }

            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is null) return;

            var interactionId = SelectedInteraction.Id;
            var actor = _authService.CurrentUser?.Username ?? "Sistem";

            launcher.OpenFaultTicketPrefilledTab(
                SelectedInteraction.CustomerId,
                string.IsNullOrWhiteSpace(SelectedInteraction.CustomerName) ? SelectedInteraction.CallerName : SelectedInteraction.CustomerName,
                SelectedInteraction.CallerPhone,
                SelectedInteraction.Subject,
                $"{SelectedInteraction.Summary}\n{SelectedInteraction.DetailedNotes}".Trim(),
                onSaved: jobId =>
                {
                    RegisterConversionAfterCreateAsync(interactionId, "Repair", jobId, $"ARZ-{jobId}", actor)
                        .SafeFireAndForget("CustomerInteractionsViewModel.RegisterRepairConversion");
                });
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private async Task ConvertToMaterialQuoteAsync()
        {
            if (SelectedInteraction is null) return;
            if (HasConvertedRecord)
            {
                _toastService.ShowWarning("Mükerrer Dönüşüm Engellendi", $"{ConvertedRecordBadgeText} zaten mevcut.");
                return;
            }

            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is null) return;

            await launcher.OpenQuotationTabAsync(SelectedInteraction.CustomerId);
            _toastService.ShowInfo("Malzeme Teklifi Açıldı", $"{SelectedInteraction.InteractionNumber} için teklif sekmesi açıldı.");
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private void ConvertToProjectQuote()
        {
            if (SelectedInteraction is null) return;
            if (HasConvertedRecord)
            {
                _toastService.ShowWarning("Mükerrer Dönüşüm Engellendi", $"{ConvertedRecordBadgeText} zaten mevcut.");
                return;
            }

            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is null) return;

            launcher.OpenProjectQuoteTab(null, () =>
            {
                LoadSmartPriorityQueueAsync(CancellationToken.None).SafeFireAndForget("CustomerInteractionsViewModel.PostProjectQuoteRefresh");
            });
            _toastService.ShowInfo("Proje Teklifi Açıldı", $"{SelectedInteraction.InteractionNumber} için proje teklifi sekmesi açıldı.");
        }

        [RelayCommand(CanExecute = nameof(CanRunSelectedRequestAction))]
        private async Task OpenConvertedRecordAsync()
        {
            if (SelectedInteraction is null || !HasConvertedRecord) return;

            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher is null) return;

            var type = SelectedInteraction.RelatedEntityType ?? string.Empty;
            var id = SelectedInteraction.RelatedEntityId!.Value;

            if (type.Equals("Quote", StringComparison.OrdinalIgnoreCase) || type.Equals("StandardQuote", StringComparison.OrdinalIgnoreCase))
            {
                await launcher.OpenMaterialQuoteTabAsync(id);
            }
            else if (type.Equals("ProjectQuote", StringComparison.OrdinalIgnoreCase))
            {
                launcher.OpenProjectQuoteTab(id);
            }
            else if (SelectedInteraction.CustomerId.HasValue && SelectedInteraction.CustomerId.Value > 0)
            {
                launcher.OpenCustomerDetailTab(SelectedInteraction.CustomerId.Value, SelectedInteraction.CustomerName);
            }
        }

        private async Task RegisterConversionAfterCreateAsync(int interactionId, string entityType, int entityId, string entityNo, string actor)
        {
            var res = await _commandService.RegisterConversionLinkAsync(interactionId, entityType, entityId, entityNo, actor);
            if (res.IsSuccess)
            {
                await RefreshSelectedInteractionAndQueueAsync(interactionId);
                _toastService.ShowSuccess("Dönüşüm Bağlandı", $"{entityType} ({entityNo}) talebe bağlandı.");
            }
        }

        private async Task RefreshSelectedInteractionAndQueueAsync(int interactionId)
        {
            var refreshed = await _readService.GetByIdAsync(interactionId);
            if (refreshed.IsSuccess && refreshed.Value is not null)
            {
                SelectedInteraction = refreshed.Value;
            }

            await LoadSmartPriorityQueueAsync(CancellationToken.None);
        }
    }
}
