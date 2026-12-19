using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.Helpers;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    public partial class RepairListViewModel
    {
        // ===== 1. RBAC & MEVCUT ALANLAR (SECTION 4.3 / 4.4) =====

        public bool IsAdminOrManager =>
            string.Equals(App.CurrentUser?.Role, "Admin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(App.CurrentUser?.Role, "Manager", StringComparison.OrdinalIgnoreCase);

        public ObservableCollection<string> TechnicianFilterOptions { get; } = new() { "Tüm Teknisyenler" };

        private string _selectedTechnicianFilter = "Tüm Teknisyenler";
        public string SelectedTechnicianFilter
        {
            get => _selectedTechnicianFilter;
            set
            {
                if (SetProperty(ref _selectedTechnicianFilter, value))
                {
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    OnPropertyChanged(nameof(HasActiveFilters));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.TechnicianFilterChanged");
                }
            }
        }

        public string SelectedJobPriorityDisplay => SelectedJob == null ? string.Empty : SelectedJob.Priority switch
        {
            JobPriority.Critical => "Kritik",
            JobPriority.Urgent => "Acil",
            JobPriority.Low => "Düşük",
            _ => "Normal"
        };

        public string SelectedAssignedTechnicianDisplay =>
            string.IsNullOrWhiteSpace(SelectedJob?.AssignedTechnician) ? "Atanmadı" : SelectedJob.AssignedTechnician;

        public bool HasSelectedBlockReason => !string.IsNullOrWhiteSpace(SelectedJob?.BlockReason);
        public string SelectedBlockReasonDisplay => SelectedJob?.BlockReason ?? string.Empty;

        public string SelectedSlaSummary
        {
            get
            {
                if (SelectedJob?.SlaDeadline == null) return string.Empty;
                var deadlineUtc = SelectedJob.SlaDeadline.Value.Kind == DateTimeKind.Utc
                    ? SelectedJob.SlaDeadline.Value
                    : DateTime.SpecifyKind(SelectedJob.SlaDeadline.Value, DateTimeKind.Utc);
                if (SelectedJob.Status is JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered)
                    return $"SLA Tamamlandı ({deadlineUtc.ToLocalTime():dd.MM HH:mm})";
                var diff = deadlineUtc - DateTime.UtcNow;
                if (diff.TotalMinutes < 0)
                    return $"SLA Aşıldı ({Math.Abs((int)diff.TotalHours)}s gecikme)";
                if (diff.TotalHours < 24)
                    return $"SLA: {(int)diff.TotalHours}s {diff.Minutes}dk kaldı";
                return $"SLA: {(int)diff.TotalDays}g kaldı ({deadlineUtc.ToLocalTime():dd.MM HH:mm})";
            }
        }

        public bool HasSelectedSla => SelectedJob?.SlaDeadline != null;
        public bool IsSelectedSlaOverdue =>
            SelectedJob?.SlaDeadline != null &&
            SelectedJob.Status is not (JobStatus.Completed or JobStatus.Cancelled or JobStatus.Delivered) &&
            SelectedJob.SlaDeadline.Value < DateTime.UtcNow;

        // ===== 2. AKILLI "SONRAKİ ADIM" + DİĞER DURUMLAR MENÜSÜ =====

        public RepairStatus? PrimaryNextStatus => SelectedJob?.RepairStatus switch
        {
            RepairStatus.Registered or RepairStatus.Pending => RepairStatus.Diagnosing,
            RepairStatus.Diagnosing => RepairStatus.InRepair,
            RepairStatus.WaitingForParts => RepairStatus.InRepair,
            RepairStatus.SentToFactory => RepairStatus.ReturnedFromFactory,
            RepairStatus.ReturnedFromFactory => RepairStatus.Testing,
            RepairStatus.InProgress or RepairStatus.InRepair => RepairStatus.Testing,
            RepairStatus.Testing => RepairStatus.ReadyForPickup,
            RepairStatus.ReadyForPickup => RepairStatus.Delivered,
            _ => null
        };

        public bool HasPrimaryNextAction => PrimaryNextStatus.HasValue;

        public string PrimaryNextActionLabel => PrimaryNextStatus switch
        {
            RepairStatus.Diagnosing => "Sonraki: Arıza Tespitine Al",
            RepairStatus.InRepair => SelectedJob?.RepairStatus == RepairStatus.WaitingForParts
                ? "Sonraki: Parça Geldi · Tamire Başla"
                : "Sonraki: Tamire Başla",
            RepairStatus.ReturnedFromFactory => "Sonraki: Fabrikadan Geldi",
            RepairStatus.Testing => "Sonraki: Test / Burn-in",
            RepairStatus.ReadyForPickup => "Sonraki: Teslimata Hazır",
            RepairStatus.Delivered => "Sonraki: Teslim Et",
            _ => string.Empty
        };

        private bool _isOtherStatusMenuOpen;
        public bool IsOtherStatusMenuOpen
        {
            get => _isOtherStatusMenuOpen;
            set => SetProperty(ref _isOtherStatusMenuOpen, value);
        }

        [RelayCommand]
        private void ToggleOtherStatusMenu()
        {
            IsDocumentsMenuOpen = false;
            IsOtherStatusMenuOpen = !IsOtherStatusMenuOpen;
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ExecutePrimaryNextActionAsync()
        {
            if (!PrimaryNextStatus.HasValue) return;
            IsOtherStatusMenuOpen = false;
            await UpdateStatusAsync(PrimaryNextStatus.Value);
        }

        // ===== 3. TRİYAJ & TAKİP KUYRUĞU (B-03 & B-07) =====

        private bool _isTriageModeActive;
        public bool IsTriageModeActive
        {
            get => _isTriageModeActive;
            set
            {
                if (SetProperty(ref _isTriageModeActive, value))
                {
                    if (value) _isTodayFollowUpFilterActive = false;
                    OnPropertyChanged(nameof(IsTodayFollowUpFilterActive));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    OnPropertyChanged(nameof(HasActiveFilters));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.TriageModeChanged");
                }
            }
        }

        private bool _isTodayFollowUpFilterActive;
        public bool IsTodayFollowUpFilterActive
        {
            get => _isTodayFollowUpFilterActive;
            set
            {
                if (SetProperty(ref _isTodayFollowUpFilterActive, value))
                {
                    if (value) _isTriageModeActive = false;
                    OnPropertyChanged(nameof(IsTriageModeActive));
                    _currentPage = 1;
                    OnPropertyChanged(nameof(CurrentPage));
                    OnPropertyChanged(nameof(HasActiveFilters));
                    RefreshAsync().SafeFireAndForget("RepairListViewModel.TodayFollowUpChanged");
                }
            }
        }

        [RelayCommand]
        private void ToggleTriageMode() => IsTriageModeActive = !IsTriageModeActive;

        [RelayCommand]
        private void ToggleTodayFollowUpFilter() => IsTodayFollowUpFilterActive = !IsTodayFollowUpFilterActive;

        private bool _isFollowUpPopoverOpen;
        public bool IsFollowUpPopoverOpen
        {
            get => _isFollowUpPopoverOpen;
            set => SetProperty(ref _isFollowUpPopoverOpen, value);
        }

        private DateTime? _editFollowUpDate;
        public DateTime? EditFollowUpDate
        {
            get => _editFollowUpDate;
            set => SetProperty(ref _editFollowUpDate, value);
        }

        private string _editFollowUpNote = string.Empty;
        public string EditFollowUpNote
        {
            get => _editFollowUpNote;
            set => SetProperty(ref _editFollowUpNote, value);
        }

        private string _editBlockReason = string.Empty;
        public string EditBlockReason
        {
            get => _editBlockReason;
            set => SetProperty(ref _editBlockReason, value);
        }

        public bool HasFollowUpSummary => SelectedJob?.NextFollowUpUtc != null;
        public string FollowUpSummaryDisplay
        {
            get
            {
                if (SelectedJob?.NextFollowUpUtc == null) return string.Empty;
                var local = SelectedJob.NextFollowUpUtc.Value.Kind == DateTimeKind.Utc
                    ? SelectedJob.NextFollowUpUtc.Value.ToLocalTime()
                    : DateTime.SpecifyKind(SelectedJob.NextFollowUpUtc.Value, DateTimeKind.Utc).ToLocalTime();
                var notePart = string.IsNullOrWhiteSpace(SelectedJob.FollowUpNote) ? "" : $" — {SelectedJob.FollowUpNote}";
                return $"Takip: {local:dd.MM.yyyy HH:mm}{notePart}";
            }
        }

        [RelayCommand]
        private void ToggleFollowUpPopover()
        {
            if (SelectedJob == null) return;
            if (!IsFollowUpPopoverOpen)
            {
                EditFollowUpDate = SelectedJob.NextFollowUpUtc?.ToLocalTime().Date ?? DateTime.Today.AddDays(1);
                EditFollowUpNote = SelectedJob.FollowUpNote ?? string.Empty;
                EditBlockReason = SelectedJob.BlockReason ?? string.Empty;
            }
            IsFollowUpPopoverOpen = !IsFollowUpPopoverOpen;
        }

        [RelayCommand]
        private void SetFollowUpDays(object? param)
        {
            if (int.TryParse(param?.ToString(), out var days) && days > 0)
            {
                EditFollowUpDate = DateTime.Today.AddDays(days);
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SaveFollowUpAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                DateTime? followUpUtc = EditFollowUpDate.HasValue
                    ? DateTime.SpecifyKind(EditFollowUpDate.Value.Date.AddHours(10), DateTimeKind.Local).ToUniversalTime()
                    : null;

                var result = await _serviceJobCommandService.UpdateFollowUpAndApprovalAsync(
                    jobId,
                    followUpUtc,
                    EditFollowUpNote,
                    null,
                    EditBlockReason,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                IsFollowUpPopoverOpen = false;
                await LoadFullJobAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Takip hatırlatması ve bekleme notu kaydedildi.");
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"Takip kaydı hatası: {ex.Message}");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ===== 4. TELEFON KOPYALA & OPERATÖR ONAYLI WHATSAPP ŞABLONU =====

        private bool _isWhatsAppPopoverOpen;
        public bool IsWhatsAppPopoverOpen
        {
            get => _isWhatsAppPopoverOpen;
            set => SetProperty(ref _isWhatsAppPopoverOpen, value);
        }

        private string _whatsAppDraftMessage = string.Empty;
        public string WhatsAppDraftMessage
        {
            get => _whatsAppDraftMessage;
            set => SetProperty(ref _whatsAppDraftMessage, value);
        }

        [RelayCommand]
        private void CopyCustomerPhone()
        {
            var phone = SelectedJob?.Customer?.PhoneNumber?.Trim();
            if (string.IsNullOrWhiteSpace(phone))
            {
                _toastService.ShowWarning("Müşteriye ait kayıtlı telefon numarası bulunamadı.");
                return;
            }
            Clipboard.SetText(phone);
            _toastService.ShowSuccess($"Telefon kopyalandı: {phone}");
        }

        [RelayCommand]
        private void ToggleWhatsAppPopover()
        {
            if (SelectedJob == null) return;
            if (!IsWhatsAppPopoverOpen)
            {
                var customerName = SelectedJob.Customer?.FullName ?? "Sayın Müşterimiz";
                var device = $"{SelectedJob.DeviceBrand} {SelectedJob.DeviceModel}".Trim();
                var statusLabel = SelectedDisplayItem?.StatusDisplay ?? SelectedJob.RepairStatus.ToString();
                var totalPart = GrandTotal > 0m ? $" Güncel tutar: {GrandTotal:N2} TL." : string.Empty;
                WhatsAppDraftMessage = $"Merhaba {customerName}, #TK-{SelectedJob.Id:D4} numaralı {device} cihazınızın güncel servis durumu: {statusLabel}.{totalPart} Bilgi almak için bize yanıt verebilirsiniz.";
            }
            IsWhatsAppPopoverOpen = !IsWhatsAppPopoverOpen;
        }

        [RelayCommand]
        private void ConfirmOpenWhatsApp()
        {
            var rawPhone = SelectedJob?.Customer?.PhoneNumber;
            var digits = new string((rawPhone ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digits.Length < 10)
            {
                _toastService.ShowWarning("WhatsApp açmak için geçerli telefon numarası bulunamadı.");
                return;
            }
            if (digits.Length == 10 && digits.StartsWith("5", StringComparison.Ordinal))
                digits = "90" + digits;
            else if (digits.Length == 11 && digits.StartsWith("0", StringComparison.Ordinal))
                digits = "9" + digits;

            var url = $"https://wa.me/{digits}?text={Uri.EscapeDataString(WhatsAppDraftMessage ?? string.Empty)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            IsWhatsAppPopoverOpen = false;
        }

        // ===== 5. PARÇA HAZIRLIK & REZERVASYON NÖBETÇİSİ (B-04) =====

        private string _partReadinessLabel = "Parça Yok";
        public string PartReadinessLabel { get => _partReadinessLabel; set => SetProperty(ref _partReadinessLabel, value); }

        private string _partReadinessDetail = string.Empty;
        public string PartReadinessDetail { get => _partReadinessDetail; set => SetProperty(ref _partReadinessDetail, value); }

        private bool _hasMissingParts;
        public bool HasMissingParts
        {
            get => _hasMissingParts;
            set => SetProperty(ref _hasMissingParts, value);
        }

        private bool _isPartReadinessWarningOpen;
        public bool IsPartReadinessWarningOpen
        {
            get => _isPartReadinessWarningOpen;
            set => SetProperty(ref _isPartReadinessWarningOpen, value);
        }

        private async Task LoadPartReadinessAsync(int jobId, CancellationToken ct)
        {
            try
            {
                if (SelectedJob == null) return;
                if (SelectedJob.IsStockDeducted)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        PartReadinessLabel = "Stoktan Düşüldü";
                        PartReadinessDetail = "Kullanılan parçalar stoktan düşülmüş.";
                        HasMissingParts = false;
                    });
                    return;
                }

                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var nowUtc = DateTime.UtcNow;
                var refId = jobId.ToString(System.Globalization.CultureInfo.InvariantCulture);

                var jobItems = await ctx.ServiceJobItems.AsNoTracking()
                    .Include(i => i.Product)
                    .Where(i => i.ServiceJobId == jobId)
                    .ToListAsync(ct);

                if (ct.IsCancellationRequested) return;

                if (jobItems.Count == 0)
                {
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        PartReadinessLabel = "Parça Yok";
                        PartReadinessDetail = string.Empty;
                        HasMissingParts = false;
                    });
                    return;
                }

                // Süresi dolmuş rezervasyonları (ExpiresAt <= UtcNow) yoksay
                var activeReservations = await ctx.StockReservations.AsNoTracking()
                    .Where(r => r.ReferenceType == "ServiceJob" &&
                                r.ReferenceId == refId &&
                                r.IsActive &&
                                (r.ExpiresAt == null || r.ExpiresAt > nowUtc))
                    .ToListAsync(ct);

                var reservedByProduct = activeReservations
                    .GroupBy(r => r.ProductId)
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.Quantity));

                var missingNames = new List<string>();
                foreach (var item in jobItems)
                {
                    int reservedQty = item.ProductId is int productId && reservedByProduct.TryGetValue(productId, out var rq) ? rq : 0;
                    int availableStock = item.Product?.TotalStockQuantity ?? 0;
                    if (reservedQty < item.QuantityUsed && availableStock < item.QuantityUsed)
                    {
                        missingNames.Add($"{item.Product?.ProductName ?? $"#{item.ProductId}"} ({item.QuantityUsed} ad.)");
                    }
                }

                var hasPendingPo = await ctx.PurchaseOrders.AsNoTracking()
                    .AnyAsync(p => p.ServiceJobId == jobId &&
                                   (p.Status == PurchaseStatus.Pending || p.Status == PurchaseStatus.Ordered || p.Status == PurchaseStatus.Shipped), ct);

                if (ct.IsCancellationRequested) return;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    if (missingNames.Count > 0)
                    {
                        HasMissingParts = true;
                        PartReadinessLabel = hasPendingPo ? "Tedarikte" : "Eksik Parça";
                        PartReadinessDetail = $"Eksik / rezervesiz: {string.Join(", ", missingNames)}";
                    }
                    else
                    {
                        HasMissingParts = false;
                        PartReadinessLabel = reservedByProduct.Count > 0 ? "Stok Hazır / Rezerve" : "Stok Hazır";
                        PartReadinessDetail = string.Empty;
                    }
                });
            }
            catch (OperationCanceledException)
            {
                // Seçim değişti.
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Parça hazırlık kontrolü atlandı.");
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ForceStartRepairAsync()
        {
            IsPartReadinessWarningOpen = false;
            await ExecuteStatusChangeCoreAsync(RepairStatus.InRepair);
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SwitchToWaitingForPartsAsync()
        {
            IsPartReadinessWarningOpen = false;
            await ExecuteStatusChangeCoreAsync(RepairStatus.WaitingForParts);
        }

        [RelayCommand]
        private void OpenPurchasingDraft()
        {
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher != null)
            {
                launcher.OpenPurchasingTab();
                var hint = string.IsNullOrWhiteSpace(PartReadinessDetail) ? "" : $" ({PartReadinessDetail})";
                _toastService.ShowInfo($"Satın Alma sekmesi açıldı{hint}.");
            }
            else
            {
                _toastService.ShowWarning("Satın Alma sekmesi başlatıcısı bulunamadı.");
            }
        }

        // ===== 6. TESLİM KAPISI (DELIVERY GATE) & BELGELER MENÜSÜ (B-05) =====

        private string _deliveryOverrideReason = string.Empty;
        public string DeliveryOverrideReason
        {
            get => _deliveryOverrideReason;
            set => SetProperty(ref _deliveryOverrideReason, value);
        }

        public bool CheckHasEvidence => EvidenceItems.Count > 0;
        public bool CheckHasSerialNumber => !string.IsNullOrWhiteSpace(SelectedJob?.SerialNumber);
        public bool CheckIsCustomerApproved => SelectedJob?.IsCustomerApproved == true;
        public bool CheckHasAmountOrWarranty => GrandTotal > 0m || IsWarrantyFreeDelivery;
        public bool CheckHasReceiverName => !string.IsNullOrWhiteSpace(DeliveryReceiverName);

        public bool HasDeliveryGateWarnings =>
            !CheckHasEvidence || !CheckHasSerialNumber || !CheckIsCustomerApproved || !CheckHasAmountOrWarranty || !CheckHasReceiverName;

        public string DeliveryGateSummary =>
            HasDeliveryGateWarnings
                ? "Eksik kontrol kalemleri var. Teslimi tamamlamak için eksikleri giderin veya yetkili onay gerekçesi girin."
                : "Tüm teslim kapısı kontrolleri tamamlandı.";

        private void NotifyDeliveryChecklistChanged()
        {
            OnPropertyChanged(nameof(CheckHasEvidence));
            OnPropertyChanged(nameof(CheckHasSerialNumber));
            OnPropertyChanged(nameof(CheckIsCustomerApproved));
            OnPropertyChanged(nameof(CheckHasAmountOrWarranty));
            OnPropertyChanged(nameof(CheckHasReceiverName));
            OnPropertyChanged(nameof(HasDeliveryGateWarnings));
            OnPropertyChanged(nameof(DeliveryGateSummary));
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ToggleCustomerApprovedAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var newVal = !SelectedJob.IsCustomerApproved;
                var result = await _serviceJobCommandService.UpdateFollowUpAndApprovalAsync(
                    jobId,
                    null,
                    null,
                    newVal,
                    null,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.IsCustomerApproved = newVal;
                NotifyDeliveryChecklistChanged();
                await LoadHistoryAsync(jobId);
                _toastService.ShowSuccess(newVal ? "Müşteri onayı işaretlendi." : "Müşteri onayı kaldırıldı.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        private bool _isDocumentsMenuOpen;
        public bool IsDocumentsMenuOpen
        {
            get => _isDocumentsMenuOpen;
            set => SetProperty(ref _isDocumentsMenuOpen, value);
        }

        [RelayCommand]
        private void ToggleDocumentsMenu()
        {
            IsOtherStatusMenuOpen = false;
            IsDocumentsMenuOpen = !IsDocumentsMenuOpen;
        }

        [RelayCommand]
        private void GenerateDocument(string? docKind)
        {
            if (SelectedJob == null) return;
            IsDocumentsMenuOpen = false;

            var (title, prefix) = docKind switch
            {
                "Kabul" => ("CİHAZ KABUL FİŞİ", "CihazKabul"),
                "Teslim" => ("TESLİM VE GARANTİ TUTANAĞI", "TeslimTutanagi"),
                _ => ("TEKNİK SERVİS FORMU", "ServisFormu")
            };

            try
            {
                var saveDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = $"{title} Kaydet",
                    Filter = "PDF Dosyası (*.pdf)|*.pdf",
                    FileName = $"{prefix}_{SelectedJob.Id:D4}.pdf"
                };

                if (saveDialog.ShowDialog() == true)
                {
                    _pdfService.GenerateServiceForm(SelectedJob, saveDialog.FileName, CurrentJobItems, title);
                    Process.Start(new ProcessStartInfo(saveDialog.FileName) { UseShellExecute = true });
                    _toastService.ShowSuccess($"{title} PDF oluşturuldu.");
                }
            }
            catch (Exception ex)
            {
                _toastService.ShowError($"PDF oluşturma hatası: {ex.Message}");
            }
        }

        private async Task ArchiveDeliveryPdfAsync(ServiceJob deliveredJob, string actor)
        {
            try
            {
                var pdfBytes = _pdfService.GenerateServiceFormBytes(
                    deliveredJob,
                    CurrentJobItems,
                    "TESLİM VE GARANTİ TUTANAĞI");

                await _serviceJobCommandService.AddJobEvidenceAsync(
                    deliveredJob.Id,
                    ServiceJobEvidenceKind.ArchivedPdf,
                    pdfBytes,
                    $"TeslimTutanagi_{deliveredJob.Id:D4}.pdf",
                    null,
                    null,
                    "Teslimat anında otomatik arşivlenen teslim & garanti tutanağı",
                    actor);

                var docService = _serviceProvider.GetService(typeof(KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService))
                    as KamatekCrm.ApplicationCore.Interfaces.ICustomerDocumentService;
                if (docService is not null && deliveredJob.CustomerId > 0)
                {
                    await docService.UploadBytesAsync(
                        new KamatekCrm.ApplicationCore.Interfaces.CustomerDocumentUploadRequest
                        {
                            CustomerId = deliveredJob.CustomerId,
                            Category = CustomerDocumentCategory.ServiceDelivery,
                            Title = $"Teslim & Garanti Tutanağı (#{deliveredJob.Id:D4})",
                            Tags = string.IsNullOrWhiteSpace(deliveredJob.SerialNumber)
                                ? $"#teslim,#garanti,#is-{deliveredJob.Id}"
                                : $"#teslim,#garanti,#is-{deliveredJob.Id},#{deliveredJob.SerialNumber.Trim()}",
                            SourceModule = "RepairList",
                            SourceEntityType = "ServiceJob",
                            SourceEntityId = deliveredJob.Id,
                            CapturedByOverride = actor
                        },
                        pdfBytes,
                        $"TeslimTutanagi_{deliveredJob.Id:D4}.pdf");
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "Teslim PDF arşivi kaydedilemedi (kritik değil).");
            }
        }

        // ===== 7. MÜŞTERİ DMS ÖZET KARTI (B-06) =====

        private int _customerRecentJobsCount;
        public int CustomerRecentJobsCount { get => _customerRecentJobsCount; set => SetProperty(ref _customerRecentJobsCount, value); }

        private int _customerActiveWarrantyCount;
        public int CustomerActiveWarrantyCount { get => _customerActiveWarrantyCount; set => SetProperty(ref _customerActiveWarrantyCount, value); }

        private decimal _customerOpenBalance;
        public decimal CustomerOpenBalance { get => _customerOpenBalance; set => SetProperty(ref _customerOpenBalance, value); }

        private bool _hasCustomerOverdueRisk;
        public bool HasCustomerOverdueRisk { get => _hasCustomerOverdueRisk; set => SetProperty(ref _hasCustomerOverdueRisk, value); }

        private int _customerArchivedDocsCount;
        public int CustomerArchivedDocsCount { get => _customerArchivedDocsCount; set => SetProperty(ref _customerArchivedDocsCount, value); }

        private async Task LoadCustomerDmsSummaryAsync(int customerId, CancellationToken ct)
        {
            if (customerId <= 0) return;
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var nowUtc = DateTime.UtcNow;

                var recentJobs = await ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.CustomerId == customerId)
                    .OrderByDescending(j => j.CreatedDate)
                    .Take(5)
                    .Select(j => new { j.Id, j.WarrantyEndDateUtc })
                    .ToListAsync(ct);

                var activeWarranties = await ctx.ServiceJobs.AsNoTracking()
                    .CountAsync(j => j.CustomerId == customerId && j.WarrantyEndDateUtc != null && j.WarrantyEndDateUtc >= nowUtc, ct);

                var openBalRaw = await ctx.Transactions.AsNoTracking()
                    .Where(t => t.CustomerId == customerId && t.RemainingAmount > 0m)
                    .SumAsync(t => (decimal?)t.RemainingAmount, ct) ?? 0m;
                var openBal = FinancialCalculator.RoundMoney(openBalRaw);
                var overdue = await ctx.Transactions.AsNoTracking()
                    .AnyAsync(t => t.CustomerId == customerId && t.RemainingAmount > 0m && t.DueDateUtc != null && t.DueDateUtc < nowUtc, ct);

                var dmsShaList = await ctx.CustomerDocuments.AsNoTracking()
                    .Where(d => d.CustomerId == customerId && !d.IsDeleted)
                    .Select(d => d.Sha256)
                    .ToListAsync(ct);

                var legacyEvidenceHashes = await (
                    from e in ctx.ServiceJobEvidence.AsNoTracking()
                    join j in ctx.ServiceJobs.AsNoTracking() on e.ServiceJobId equals j.Id
                    where j.CustomerId == customerId
                    select e.Sha256)
                    .Distinct()
                    .ToListAsync(ct);

                var dmsHashSet = new HashSet<string>(
                    dmsShaList.Where(s => !string.IsNullOrWhiteSpace(s)),
                    StringComparer.OrdinalIgnoreCase);
                var legacyOnlyCount = legacyEvidenceHashes.Count(
                    h => !string.IsNullOrWhiteSpace(h) && !dmsHashSet.Contains(h));
                var archivedCount = dmsShaList.Count + legacyOnlyCount;

                if (ct.IsCancellationRequested) return;

                Application.Current.Dispatcher.Invoke(() =>
                {
                    CustomerRecentJobsCount = recentJobs.Count;
                    CustomerActiveWarrantyCount = activeWarranties;
                    CustomerOpenBalance = openBal;
                    HasCustomerOverdueRisk = overdue;
                    CustomerArchivedDocsCount = archivedCount;
                });
            }
            catch (OperationCanceledException)
            {
                // Seçim değişti.
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Müşteri DMS özeti yüklenemedi.");
            }
        }

        [RelayCommand]
        private void OpenCustomerCardTab()
        {
            if (SelectedJob == null || SelectedJob.CustomerId <= 0) return;
            var launcher = _serviceProvider.GetService<IWorkspaceTabLauncher>();
            if (launcher != null)
            {
                launcher.OpenCustomerDetailTab(SelectedJob.CustomerId, SelectedCustomerFullName);
            }
            else
            {
                _toastService.ShowWarning("Müşteri kartı sekme başlatıcısı bulunamadı.");
            }
        }

        private async Task LoadTechnicianFilterOptionsAsync()
        {
            try
            {
                using var scope = _serviceProvider.CreateScope();
                var ctx = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var techs = await ctx.ServiceJobs.AsNoTracking()
                    .Where(j => j.WorkOrderType == WorkOrderType.Repair && j.AssignedTechnician != null && j.AssignedTechnician != "")
                    .Select(j => j.AssignedTechnician!)
                    .Distinct()
                    .OrderBy(t => t)
                    .Take(50)
                    .ToListAsync();

                Application.Current.Dispatcher.Invoke(() =>
                {
                    var current = SelectedTechnicianFilter;
                    TechnicianFilterOptions.Clear();
                    TechnicianFilterOptions.Add("Tüm Teknisyenler");
                    foreach (var t in techs) TechnicianFilterOptions.Add(t);
                    if (!TechnicianFilterOptions.Contains(current))
                        _selectedTechnicianFilter = "Tüm Teknisyenler";
                    OnPropertyChanged(nameof(SelectedTechnicianFilter));
                });
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Teknisyen filtresi yüklenemedi.");
            }
        }

        private void HydrateB2FieldsFromJob(ServiceJob? job)
        {
            IsOtherStatusMenuOpen = false;
            IsDocumentsMenuOpen = false;
            IsFollowUpPopoverOpen = false;
            IsWhatsAppPopoverOpen = false;
            IsPartReadinessWarningOpen = false;
            DeliveryOverrideReason = string.Empty;

            OnPropertyChanged(nameof(SelectedJobPriorityDisplay));
            OnPropertyChanged(nameof(SelectedAssignedTechnicianDisplay));
            OnPropertyChanged(nameof(HasSelectedBlockReason));
            OnPropertyChanged(nameof(SelectedBlockReasonDisplay));
            OnPropertyChanged(nameof(SelectedSlaSummary));
            OnPropertyChanged(nameof(HasSelectedSla));
            OnPropertyChanged(nameof(IsSelectedSlaOverdue));
            OnPropertyChanged(nameof(PrimaryNextStatus));
            OnPropertyChanged(nameof(HasPrimaryNextAction));
            OnPropertyChanged(nameof(PrimaryNextActionLabel));
            OnPropertyChanged(nameof(HasFollowUpSummary));
            OnPropertyChanged(nameof(FollowUpSummaryDisplay));
            HydrateR2AFieldsFromJob(job);
            NotifyDeliveryChecklistChanged();
        }

        // ===== 8. R2-01: SATIR İÇİ DÜZENLEME (IN-PLACE EDIT + ISDIRTY + FİNANSAL KİLİT) =====

        private bool _isEditingJobDetails;
        public bool IsEditingJobDetails
        {
            get => _isEditingJobDetails;
            set => SetProperty(ref _isEditingJobDetails, value);
        }

        private bool _hasUnsavedJobEdits;
        public bool HasUnsavedJobEdits
        {
            get => _hasUnsavedJobEdits;
            private set
            {
                if (SetProperty(ref _hasUnsavedJobEdits, value))
                {
                    OnPropertyChanged(nameof(IsDirty));
                    SaveJobDetailsCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool IsJobFinanciallyLocked =>
            SelectedJob != null &&
            (SelectedJob.Status == JobStatus.Completed ||
             SelectedJob.RepairStatus == RepairStatus.Delivered ||
             SelectedJob.IsStockDeducted);

        public bool CanEditFinancialFields => !IsJobFinanciallyLocked;

        private string _editDeviceBrand = string.Empty;
        public string EditDeviceBrand
        {
            get => _editDeviceBrand;
            set { if (SetProperty(ref _editDeviceBrand, value)) RecalculateJobEditDirty(); }
        }

        private string _editDeviceModel = string.Empty;
        public string EditDeviceModel
        {
            get => _editDeviceModel;
            set { if (SetProperty(ref _editDeviceModel, value)) RecalculateJobEditDirty(); }
        }

        private string _editSerialNumber = string.Empty;
        public string EditSerialNumber
        {
            get => _editSerialNumber;
            set { if (SetProperty(ref _editSerialNumber, value)) RecalculateJobEditDirty(); }
        }

        private string _editDescription = string.Empty;
        public string EditDescription
        {
            get => _editDescription;
            set { if (SetProperty(ref _editDescription, value)) RecalculateJobEditDirty(); }
        }

        private string _editJobAccessories = string.Empty;
        public string EditJobAccessories
        {
            get => _editJobAccessories;
            set { if (SetProperty(ref _editJobAccessories, value)) RecalculateJobEditDirty(); }
        }

        private decimal _editLaborCost;
        public decimal EditLaborCost
        {
            get => _editLaborCost;
            set { if (SetProperty(ref _editLaborCost, Math.Max(0m, value))) RecalculateJobEditDirty(); }
        }

        private decimal _editDiscountAmount;
        public decimal EditDiscountAmount
        {
            get => _editDiscountAmount;
            set { if (SetProperty(ref _editDiscountAmount, Math.Max(0m, value))) RecalculateJobEditDirty(); }
        }

        private bool CanSaveJobDetails() => CanRunStatusAction() && IsEditingJobDetails && HasUnsavedJobEdits;

        private void RecalculateJobEditDirty()
        {
            if (SelectedJob == null || !IsEditingJobDetails)
            {
                HasUnsavedJobEdits = false;
                return;
            }

            var dirty =
                !string.Equals((_editDeviceBrand ?? string.Empty).Trim(), (SelectedJob.DeviceBrand ?? string.Empty).Trim(), StringComparison.Ordinal) ||
                !string.Equals((_editDeviceModel ?? string.Empty).Trim(), (SelectedJob.DeviceModel ?? string.Empty).Trim(), StringComparison.Ordinal) ||
                !string.Equals((_editSerialNumber ?? string.Empty).Trim(), (SelectedJob.SerialNumber ?? string.Empty).Trim(), StringComparison.Ordinal) ||
                !string.Equals((_editDescription ?? string.Empty).Trim(), (SelectedJob.Description ?? string.Empty).Trim(), StringComparison.Ordinal) ||
                !string.Equals((_editJobAccessories ?? string.Empty).Trim(), (SelectedJob.Accessories ?? string.Empty).Trim(), StringComparison.Ordinal) ||
                (!IsJobFinanciallyLocked && (Math.Abs(_editLaborCost - SelectedJob.LaborCost) > 0.001m ||
                                             Math.Abs(_editDiscountAmount - SelectedJob.DiscountAmount) > 0.001m));

            HasUnsavedJobEdits = dirty;
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private void ToggleEditJobDetails()
        {
            if (SelectedJob == null) return;
            if (IsEditingJobDetails)
            {
                CancelEditJobDetails();
                return;
            }

            HydrateJobEditFieldsFromJob(SelectedJob);
            IsEditingJobDetails = true;
            RecalculateJobEditDirty();
            SaveJobDetailsCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand]
        private void CancelEditJobDetails()
        {
            IsEditingJobDetails = false;
            HydrateJobEditFieldsFromJob(SelectedJob);
            HasUnsavedJobEdits = false;
        }

        [RelayCommand(CanExecute = nameof(CanSaveJobDetails))]
        private async Task SaveJobDetailsAsync()
        {
            if (IsBusy || SelectedJob == null || !IsEditingJobDetails) return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var request = new RepairDetailsUpdateRequest(
                    JobId: jobId,
                    DeviceBrand: EditDeviceBrand,
                    DeviceModel: EditDeviceModel,
                    SerialNumber: EditSerialNumber,
                    Description: EditDescription,
                    Accessories: EditJobAccessories,
                    LaborCost: IsJobFinanciallyLocked ? SelectedJob.LaborCost : EditLaborCost,
                    DiscountAmount: IsJobFinanciallyLocked ? SelectedJob.DiscountAmount : EditDiscountAmount,
                    ChangedBy: actor);

                var result = await _serviceJobCommandService.UpdateRepairDetailsAsync(request);
                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                var updated = result.Value;
                SelectedJob.DeviceBrand = updated.DeviceBrand;
                SelectedJob.DeviceModel = updated.DeviceModel;
                SelectedJob.SerialNumber = updated.SerialNumber;
                SelectedJob.Description = updated.Description;
                SelectedJob.Accessories = updated.Accessories;
                SelectedJob.LaborCost = updated.LaborCost;
                SelectedJob.DiscountAmount = updated.DiscountAmount;
                SelectedJob.TotalAmount = updated.TotalAmount;
                SelectedJob.Price = updated.Price;

                EditAccessories = updated.Accessories ?? string.Empty;
                IsEditingJobDetails = false;
                HasUnsavedJobEdits = false;

                OnPropertyChanged(nameof(SelectedJob));
                OnPropertyChanged(nameof(GrandTotal));
                NotifyDeliveryChecklistChanged();

                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Tamir kaydı bilgileri güncellendi.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ===== 9. R2-02: 2 AŞAMALI ARIZA TESPİTİ -> MÜŞTERİ FİYAT ONAYI İZ KAYDI =====

        private bool _isDiagnosisQuoteSectionOpen;
        public bool IsDiagnosisQuoteSectionOpen
        {
            get => _isDiagnosisQuoteSectionOpen;
            set => SetProperty(ref _isDiagnosisQuoteSectionOpen, value);
        }

        [RelayCommand]
        private void ToggleDiagnosisQuoteSection() => IsDiagnosisQuoteSectionOpen = !IsDiagnosisQuoteSectionOpen;

        private string _editDiagnosisSummary = string.Empty;
        public string EditDiagnosisSummary
        {
            get => _editDiagnosisSummary;
            set => SetProperty(ref _editDiagnosisSummary, value);
        }

        private decimal _editQuotedPrice;
        public decimal EditQuotedPrice
        {
            get => _editQuotedPrice;
            set => SetProperty(ref _editQuotedPrice, Math.Max(0m, value));
        }

        public bool HasCustomerQuoteApproval => SelectedJob?.IsCustomerApproved == true;

        public string CustomerQuoteApprovalBadgeText
        {
            get
            {
                if (SelectedJob == null) return string.Empty;
                if (!SelectedJob.IsCustomerApproved) return "Müşteri Onayı Bekliyor";

                var amount = SelectedJob.QuoteApprovedAmount ?? SelectedJob.QuotedPrice ?? GrandTotal;
                var channel = SelectedJob.QuoteApprovalChannel switch
                {
                    "YuzYuze" => "Yüz Yüze",
                    "Telefon" => "Telefon",
                    "WhatsApp" => "WhatsApp",
                    _ => "Onaylı"
                };
                var utc = SelectedJob.QuoteApprovedAtUtc ?? SelectedJob.ApprovalDate;
                var timePart = utc.HasValue
                    ? $" · {(utc.Value.Kind == DateTimeKind.Utc ? utc.Value.ToLocalTime() : DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime()):dd.MM HH:mm}"
                    : string.Empty;
                return $"Onaylandı: {amount:N2} ₺ · {channel}{timePart}";
            }
        }

        private bool _isQuoteWhatsAppPreviewOpen;
        public bool IsQuoteWhatsAppPreviewOpen
        {
            get => _isQuoteWhatsAppPreviewOpen;
            set => SetProperty(ref _isQuoteWhatsAppPreviewOpen, value);
        }

        private string _quoteWhatsAppDraftText = string.Empty;
        public string QuoteWhatsAppDraftText
        {
            get => _quoteWhatsAppDraftText;
            set => SetProperty(ref _quoteWhatsAppDraftText, value);
        }

        private bool _isQuoteApprovalFormOpen;
        public bool IsQuoteApprovalFormOpen
        {
            get => _isQuoteApprovalFormOpen;
            set => SetProperty(ref _isQuoteApprovalFormOpen, value);
        }

        private decimal _editApprovedAmount;
        public decimal EditApprovedAmount
        {
            get => _editApprovedAmount;
            set => SetProperty(ref _editApprovedAmount, Math.Max(0m, value));
        }

        public ObservableCollection<string> QuoteApprovalChannels { get; } = new() { "WhatsApp", "Telefon", "Yüz Yüze" };

        private string _selectedQuoteApprovalChannel = "WhatsApp";
        public string SelectedQuoteApprovalChannel
        {
            get => _selectedQuoteApprovalChannel;
            set => SetProperty(ref _selectedQuoteApprovalChannel, value);
        }

        private string _editQuoteApprovalNote = string.Empty;
        public string EditQuoteApprovalNote
        {
            get => _editQuoteApprovalNote;
            set => SetProperty(ref _editQuoteApprovalNote, value);
        }

        private bool _isUnapprovedRepairWarningOpen;
        public bool IsUnapprovedRepairWarningOpen
        {
            get => _isUnapprovedRepairWarningOpen;
            set => SetProperty(ref _isUnapprovedRepairWarningOpen, value);
        }

        private string _unapprovedRepairOverrideReason = string.Empty;
        public string UnapprovedRepairOverrideReason
        {
            get => _unapprovedRepairOverrideReason;
            set => SetProperty(ref _unapprovedRepairOverrideReason, value);
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SaveDiagnosisQuoteAsync()
        {
            if (IsBusy || SelectedJob == null) return;
            if (string.IsNullOrWhiteSpace(EditDiagnosisSummary))
            {
                _toastService.ShowWarning("Lütfen arıza tespit özetini girin.");
                return;
            }

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var result = await _serviceJobCommandService.RecordDiagnosisQuoteAsync(
                    jobId,
                    EditDiagnosisSummary,
                    EditQuotedPrice,
                    actor);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.DiagnosisSummary = result.Value.DiagnosisSummary;
                SelectedJob.QuotedPrice = result.Value.QuotedPrice;
                if (EditApprovedAmount <= 0m && result.Value.QuotedPrice.HasValue)
                {
                    EditApprovedAmount = result.Value.QuotedPrice.Value;
                }

                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Arıza tespiti ve teklif tutarı kaydedildi.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void OpenQuoteWhatsAppPreview()
        {
            if (SelectedJob == null) return;

            var customerName = SelectedJob.Customer?.FullName ?? "Sayın Müşterimiz";
            var device = $"{SelectedJob.DeviceBrand} {SelectedJob.DeviceModel}".Trim();
            var diagnosis = string.IsNullOrWhiteSpace(EditDiagnosisSummary)
                ? (SelectedJob.DiagnosisSummary ?? "Arıza tespiti tamamlandı")
                : EditDiagnosisSummary.Trim();
            var price = EditQuotedPrice > 0m ? EditQuotedPrice : (SelectedJob.QuotedPrice ?? GrandTotal);

            QuoteWhatsAppDraftText =
                $"Merhaba {customerName}, #TK-{SelectedJob.Id:D4} numaralı {device} cihazınız için arıza tespiti tamamlandı. " +
                $"Tespit: {diagnosis}. Tahmini onarım tutarı: {price:N2} TL. Onayınız halinde onarıma başlayabiliriz.";

            IsQuoteWhatsAppPreviewOpen = true;
        }

        [RelayCommand]
        private void CancelQuoteWhatsAppPreview() => IsQuoteWhatsAppPreviewOpen = false;

        [RelayCommand]
        private void ConfirmOpenQuoteWhatsApp()
        {
            var rawPhone = SelectedJob?.Customer?.PhoneNumber;
            var normalized = CustomerValidationHelper.NormalizePhoneNumber(rawPhone);
            var e164 = normalized.Length == 11 && normalized.StartsWith("0", StringComparison.Ordinal)
                ? "9" + normalized
                : normalized;

            if (string.IsNullOrWhiteSpace(e164) || e164.Length < 10)
            {
                _toastService.ShowWarning("WhatsApp teklif taslağı için geçerli müşteri telefonu bulunamadı.");
                return;
            }

            var url = $"https://wa.me/{e164}?text={Uri.EscapeDataString(QuoteWhatsAppDraftText ?? string.Empty)}";
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            IsQuoteWhatsAppPreviewOpen = false;
        }

        [RelayCommand]
        private void ToggleQuoteApprovalForm()
        {
            if (SelectedJob == null) return;
            if (!IsQuoteApprovalFormOpen)
            {
                EditApprovedAmount = SelectedJob.QuoteApprovedAmount
                    ?? (EditQuotedPrice > 0m ? EditQuotedPrice : (SelectedJob.QuotedPrice ?? GrandTotal));
                SelectedQuoteApprovalChannel = SelectedJob.QuoteApprovalChannel == "YuzYuze"
                    ? "Yüz Yüze"
                    : (SelectedJob.QuoteApprovalChannel ?? "WhatsApp");
                EditQuoteApprovalNote = string.Empty;
            }
            IsQuoteApprovalFormOpen = !IsQuoteApprovalFormOpen;
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task SaveCustomerQuoteApprovalAsync()
        {
            if (IsBusy || SelectedJob == null) return;

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";
                var channelCode = SelectedQuoteApprovalChannel == "Yüz Yüze" ? "YuzYuze" : SelectedQuoteApprovalChannel;

                var result = await _serviceJobCommandService.RecordCustomerQuoteApprovalAsync(
                    jobId,
                    EditApprovedAmount,
                    channelCode,
                    EditQuoteApprovalNote,
                    actor);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                SelectedJob.IsCustomerApproved = true;
                SelectedJob.ApprovalDate = result.Value.ApprovalDate;
                SelectedJob.QuoteApprovedAtUtc = result.Value.QuoteApprovedAtUtc;
                SelectedJob.QuoteApprovedAmount = result.Value.QuoteApprovedAmount;
                SelectedJob.QuoteApprovalChannel = result.Value.QuoteApprovalChannel;

                IsQuoteApprovalFormOpen = false;
                IsUnapprovedRepairWarningOpen = false;
                OnPropertyChanged(nameof(HasCustomerQuoteApproval));
                OnPropertyChanged(nameof(CustomerQuoteApprovalBadgeText));
                NotifyDeliveryChecklistChanged();

                await LoadHistoryAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                _toastService.ShowSuccess("Müşteri fiyat onayı iz kaydı kaydedildi.");
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private void OpenApprovalFromUnapprovedWarning()
        {
            IsUnapprovedRepairWarningOpen = false;
            IsDiagnosisQuoteSectionOpen = true;
            if (!IsQuoteApprovalFormOpen)
            {
                ToggleQuoteApprovalForm();
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ForceStartUnapprovedRepairAsync()
        {
            if (string.IsNullOrWhiteSpace(UnapprovedRepairOverrideReason))
            {
                _toastService.ShowWarning("Onaysız onarıma başlamak için gerekçe girmelisiniz.");
                return;
            }

            var reason = UnapprovedRepairOverrideReason.Trim();
            IsUnapprovedRepairWarningOpen = false;
            UnapprovedRepairOverrideReason = string.Empty;
            await ExecuteStatusChangeCoreAsync(RepairStatus.InRepair, $"[ONAYSIZ DEVAM GEREKÇESİ] {reason}");
        }

        private void HydrateJobEditFieldsFromJob(ServiceJob? job)
        {
            _editDeviceBrand = job?.DeviceBrand ?? string.Empty;
            _editDeviceModel = job?.DeviceModel ?? string.Empty;
            _editSerialNumber = job?.SerialNumber ?? string.Empty;
            _editDescription = job?.Description ?? string.Empty;
            _editJobAccessories = job?.Accessories ?? string.Empty;
            _editLaborCost = job?.LaborCost ?? 0m;
            _editDiscountAmount = job?.DiscountAmount ?? 0m;

            OnPropertyChanged(nameof(EditDeviceBrand));
            OnPropertyChanged(nameof(EditDeviceModel));
            OnPropertyChanged(nameof(EditSerialNumber));
            OnPropertyChanged(nameof(EditDescription));
            OnPropertyChanged(nameof(EditJobAccessories));
            OnPropertyChanged(nameof(EditLaborCost));
            OnPropertyChanged(nameof(EditDiscountAmount));
            OnPropertyChanged(nameof(IsJobFinanciallyLocked));
            OnPropertyChanged(nameof(CanEditFinancialFields));
        }

        private void HydrateR2AFieldsFromJob(ServiceJob? job)
        {
            IsEditingJobDetails = false;
            HasUnsavedJobEdits = false;
            HydrateJobEditFieldsFromJob(job);

            _editDiagnosisSummary = job?.DiagnosisSummary ?? string.Empty;
            _editQuotedPrice = job?.QuotedPrice ?? 0m;
            _editApprovedAmount = job?.QuoteApprovedAmount ?? job?.QuotedPrice ?? 0m;
            _selectedQuoteApprovalChannel = job?.QuoteApprovalChannel == "YuzYuze"
                ? "Yüz Yüze"
                : (job?.QuoteApprovalChannel ?? "WhatsApp");
            _editQuoteApprovalNote = string.Empty;

            IsQuoteWhatsAppPreviewOpen = false;
            IsQuoteApprovalFormOpen = false;
            IsUnapprovedRepairWarningOpen = false;
            UnapprovedRepairOverrideReason = string.Empty;

            OnPropertyChanged(nameof(EditDiagnosisSummary));
            OnPropertyChanged(nameof(EditQuotedPrice));
            OnPropertyChanged(nameof(EditApprovedAmount));
            OnPropertyChanged(nameof(SelectedQuoteApprovalChannel));
            OnPropertyChanged(nameof(EditQuoteApprovalNote));
            OnPropertyChanged(nameof(HasCustomerQuoteApproval));
            OnPropertyChanged(nameof(CustomerQuoteApprovalBadgeText));

            IsPartReturnPopoverOpen = false;
            PartReturnTargetItem = null;
            PartReturnReason = string.Empty;
            OnPropertyChanged(nameof(CanShowPartReturnAction));
            NotifyBenchAndBurnInChanged();
        }

        // ===== 10. R2-04b: TAMAMLANMIŞ / STOK DÜŞÜLMÜŞ İŞTE GÜVENLİ PARÇA İADE / TELAFİ =====

        public bool CanShowPartReturnAction => SelectedJob != null && !CanModifyParts;

        private bool _isPartReturnPopoverOpen;
        public bool IsPartReturnPopoverOpen
        {
            get => _isPartReturnPopoverOpen;
            set => SetProperty(ref _isPartReturnPopoverOpen, value);
        }

        private ServiceJobItem? _partReturnTargetItem;
        public ServiceJobItem? PartReturnTargetItem
        {
            get => _partReturnTargetItem;
            set
            {
                if (SetProperty(ref _partReturnTargetItem, value))
                {
                    OnPropertyChanged(nameof(PartReturnTargetName));
                    OnPropertyChanged(nameof(PartReturnMaxQuantity));
                }
            }
        }

        public string PartReturnTargetName => PartReturnTargetItem?.Product?.ProductName ?? "Seçili Parça";
        public int PartReturnMaxQuantity => PartReturnTargetItem?.QuantityUsed ?? 0;

        private decimal _partReturnQuantity = 1m;
        public decimal PartReturnQuantity
        {
            get => _partReturnQuantity;
            set => SetProperty(ref _partReturnQuantity, Math.Max(1m, value));
        }

        private string _partReturnReason = string.Empty;
        public string PartReturnReason
        {
            get => _partReturnReason;
            set => SetProperty(ref _partReturnReason, value);
        }

        [RelayCommand]
        private void OpenPartReturnPopover(ServiceJobItem? item)
        {
            if (item == null || SelectedJob == null) return;
            PartReturnTargetItem = item;
            PartReturnQuantity = Math.Max(1, item.QuantityUsed);
            PartReturnReason = string.Empty;
            IsPartReturnPopoverOpen = true;
        }

        [RelayCommand]
        private void CancelPartReturnPopover()
        {
            IsPartReturnPopoverOpen = false;
            PartReturnTargetItem = null;
            PartReturnReason = string.Empty;
        }

        [RelayCommand(CanExecute = nameof(CanRunStatusAction))]
        private async Task ConfirmPartReturnAsync()
        {
            if (IsBusy || SelectedJob == null || PartReturnTargetItem == null) return;
            if (string.IsNullOrWhiteSpace(PartReturnReason) || PartReturnReason.Trim().Length < 5)
            {
                _toastService.ShowWarning("Parça iade/telafi için en az 5 karakterlik gerekçe girmelisiniz.");
                return;
            }

            IsBusy = true;
            try
            {
                var jobId = SelectedJob.Id;
                var customerId = SelectedJob.CustomerId;
                var itemId = PartReturnTargetItem.Id;
                var actor = App.CurrentUser?.Username ?? "Sistem";

                var result = await _serviceJobCommandService.ReturnOrAdjustJobPartAsync(
                    jobId,
                    itemId,
                    PartReturnQuantity,
                    PartReturnReason,
                    actor);

                if (result.IsFailure || result.Value is null)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                IsPartReturnPopoverOpen = false;
                PartReturnTargetItem = null;
                PartReturnReason = string.Empty;

                await LoadFullJobAsync(jobId);
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob", jobId));
                if (customerId > 0)
                {
                    EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("CustomerLedger", customerId));
                }
                _toastService.ShowSuccess("Parça iade/telafi işlendi; stok ve cari hareketleri güncellendi.");
            }
            finally
            {
                IsBusy = false;
            }
        }
    }
}
