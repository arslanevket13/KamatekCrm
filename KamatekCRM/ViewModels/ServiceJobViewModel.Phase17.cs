using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels
{
    public sealed record QuickStatusChoice(JobStatus Status, string Label, bool RequiresFollowUp);

    public partial class ServiceJobViewModel
    {
        // ════════════════════════════════════════════════════════════════════
        // 1. RIGHT PEEK DRAWER + INLINE BLOKAJ / DURUM POPOVER (ZERO MODAL)
        // ════════════════════════════════════════════════════════════════════
        private bool _isPeekOpen;
        public bool IsPeekOpen
        {
            get => _isPeekOpen;
            set => SetProperty(ref _isPeekOpen, value);
        }

        private bool _isStatusPopoverOpen;
        public bool IsStatusPopoverOpen
        {
            get => _isStatusPopoverOpen;
            set => SetProperty(ref _isStatusPopoverOpen, value);
        }

        public ObservableCollection<QuickStatusChoice> QuickStatusChoices { get; } = new()
        {
            new(JobStatus.Pending, "Planlanacak", false),
            new(JobStatus.InProgress, "Sahada / Devam Ediyor", false),
            new(JobStatus.WaitingForParts, "Blokeli · Parça Bekleniyor", true),
            new(JobStatus.WaitingForApproval, "Blokeli · Onay Bekleniyor", true),
            new(JobStatus.InstallationCompleted, "Montaj Tamamlandı", false),
            new(JobStatus.Completed, "Tamamlandı", false)
        };

        private QuickStatusChoice? _selectedQuickStatus;
        public QuickStatusChoice? SelectedQuickStatus
        {
            get => _selectedQuickStatus;
            set
            {
                if (SetProperty(ref _selectedQuickStatus, value))
                {
                    OnPropertyChanged(nameof(RequiresBlockedFollowUp));
                    ApplyQuickStatusCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool RequiresBlockedFollowUp => SelectedQuickStatus?.RequiresFollowUp == true;

        private DateTime? _blockedFollowUpDate = DateTime.Today.AddDays(1);
        public DateTime? BlockedFollowUpDate
        {
            get => _blockedFollowUpDate;
            set
            {
                if (SetProperty(ref _blockedFollowUpDate, value))
                {
                    ApplyQuickStatusCommand.NotifyCanExecuteChanged();
                }
            }
        }

        private string _blockedNote = string.Empty;
        public string BlockedNote
        {
            get => _blockedNote;
            set => SetProperty(ref _blockedNote, value);
        }

        [RelayCommand]
        private void TogglePeek() => IsPeekOpen = !IsPeekOpen;

        [RelayCommand]
        private void ClosePeek()
        {
            IsPeekOpen = false;
            IsStatusPopoverOpen = false;
        }

        [RelayCommand]
        private void ToggleStatusPopover()
        {
            if (SelectedServiceJob is null) return;
            SelectedQuickStatus = QuickStatusChoices.FirstOrDefault(x => x.Status == SelectedServiceJob.Status)
                ?? QuickStatusChoices.First();
            BlockedFollowUpDate = SelectedServiceJob.NextFollowUpUtc?.ToLocalTime().Date ?? DateTime.Today.AddDays(1);
            BlockedNote = SelectedServiceJob.FollowUpNote ?? string.Empty;
            IsStatusPopoverOpen = !IsStatusPopoverOpen;
        }

        private bool CanApplyQuickStatus() =>
            SelectedServiceJob is not null &&
            SelectedQuickStatus is not null &&
            (!RequiresBlockedFollowUp || BlockedFollowUpDate.HasValue);

        [RelayCommand(CanExecute = nameof(CanApplyQuickStatus))]
        private async Task ApplyQuickStatusAsync()
        {
            if (SelectedServiceJob is null || SelectedQuickStatus is null) return;
            if (RequiresBlockedFollowUp && !BlockedFollowUpDate.HasValue)
            {
                _toastService?.ShowWarning("Blokeli durum için takip tarihi zorunludur.");
                return;
            }

            try
            {
                var result = await _serviceJobCommandService.ChangeStatusAsync(
                    SelectedServiceJob.Id,
                    SelectedQuickStatus.Status,
                    App.CurrentUser?.Username ?? "Sistem");

                if (result.IsFailure)
                {
                    _toastService?.ShowError(result.Error);
                    return;
                }

                IsStatusPopoverOpen = false;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
                _toastService?.ShowSuccess($"İş #{SelectedServiceJob.Id} durumu güncellendi: {SelectedQuickStatus.Label}");
                await RefreshList();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Hızlı durum güncelleme hatası. JobId={JobId}", SelectedServiceJob?.Id);
                _toastService?.ShowError("Durum güncellenemedi. Lütfen tekrar deneyin.");
            }
        }

        private bool CanPartialCancelJob() => SelectedServiceJob is not null && SelectedServiceJob.CanCancelJob;

        [RelayCommand(CanExecute = nameof(CanPartialCancelJob))]
        private async Task PartialCancelJobAsync()
        {
            if (SelectedServiceJob is null) return;
            var confirmed = await _dialogService.ShowConfirmationAsync(
                $"İş #{SelectedServiceJob.Id} için kısmi iptal / tasfiye işlemi uygulanacak. Onaylıyor musunuz?",
                "Kısmi İptal / Tasfiye");
            if (!confirmed) return;

            try
            {
                var result = await _serviceJobCommandService.ChangeStatusAsync(
                    SelectedServiceJob.Id,
                    JobStatus.Cancelled,
                    App.CurrentUser?.Username ?? "Sistem");
                if (result.IsFailure)
                {
                    _toastService?.ShowError(result.Error);
                    return;
                }

                IsStatusPopoverOpen = false;
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
                _toastService?.ShowSuccess($"İş #{SelectedServiceJob.Id} tasfiye / iptal edildi.");
                await RefreshList();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Kısmi iptal / tasfiye hatası. JobId={JobId}", SelectedServiceJob?.Id);
                _toastService?.ShowError("İşlem sırasında hata oluştu.");
            }
        }

        // ════════════════════════════════════════════════════════════════════
        // 2. SORT + KEYSET/PAGED SLICE + SEARCH CLEAR
        // ════════════════════════════════════════════════════════════════════
        public ObservableCollection<string> SortOptions { get; } = new()
        {
            "SLA / Aciliyet",
            "En Yeni",
            "Tutar (Yüksek)"
        };

        private string _selectedSortOption = "SLA / Aciliyet";
        public string SelectedSortOption
        {
            get => _selectedSortOption;
            set
            {
                if (SetProperty(ref _selectedSortOption, value))
                {
                    CurrentPage = 1;
                    RefreshPagedServiceJobs();
                }
            }
        }

        public const int DefaultPageSize = 50;
        private int _currentPage = 1;
        public int CurrentPage
        {
            get => _currentPage;
            set
            {
                if (SetProperty(ref _currentPage, Math.Max(1, value)))
                {
                    RefreshPagedServiceJobs();
                }
            }
        }

        private int _totalFilteredCount;
        public int TotalFilteredCount
        {
            get => _totalFilteredCount;
            private set
            {
                if (SetProperty(ref _totalFilteredCount, value))
                {
                    OnPropertyChanged(nameof(HasNoFilteredJobs));
                    OnPropertyChanged(nameof(PageRangeDisplay));
                    OnPropertyChanged(nameof(HasPreviousPage));
                    OnPropertyChanged(nameof(HasNextPage));
                    PreviousPageCommand.NotifyCanExecuteChanged();
                    NextPageCommand.NotifyCanExecuteChanged();
                }
            }
        }

        public bool HasNoFilteredJobs => TotalFilteredCount == 0;
        public bool HasPreviousPage => CurrentPage > 1;
        public bool HasNextPage => CurrentPage * DefaultPageSize < TotalFilteredCount;

        public string PageRangeDisplay
        {
            get
            {
                if (TotalFilteredCount == 0) return "0 / 0";
                int start = (CurrentPage - 1) * DefaultPageSize + 1;
                int end = Math.Min(CurrentPage * DefaultPageSize, TotalFilteredCount);
                return $"{start}–{end} / {TotalFilteredCount}";
            }
        }

        public ObservableCollection<ServiceJobRowDto> PagedServiceJobs { get; } = new();

        public void RefreshPagedServiceJobs()
        {
            IEnumerable<ServiceJobRowDto> filtered = ServiceJobs.Where(MatchesActiveRadarFilter);

            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                var q = SearchText.Trim();
                filtered = filtered.Where(r =>
                    r.Id.ToString(CultureInfo.InvariantCulture).Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (r.CustomerFullName?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (r.CustomerPhone?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (r.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            IOrderedEnumerable<ServiceJobRowDto> sorted = SelectedSortOption switch
            {
                "Tutar (Yüksek)" => filtered.OrderByDescending(r => r.TotalAmount).ThenByDescending(r => r.Id),
                "En Yeni" => filtered.OrderByDescending(r => r.CreatedDate).ThenByDescending(r => r.Id),
                _ => filtered.OrderByDescending(r => r.IsOverdue).ThenByDescending(r => r.IsBlocked).ThenByDescending(r => r.Id)
            };

            var list = sorted.ToList();
            int total = list.Count;
            int maxPage = Math.Max(1, (int)Math.Ceiling(total / (double)DefaultPageSize));
            if (_currentPage > maxPage) _currentPage = maxPage;

            PagedServiceJobs.Clear();
            foreach (var item in list.Skip((_currentPage - 1) * DefaultPageSize).Take(DefaultPageSize))
            {
                PagedServiceJobs.Add(item);
            }

            TotalFilteredCount = total;
            OnPropertyChanged(nameof(CurrentPage));
            OnPropertyChanged(nameof(PageRangeDisplay));
            OnPropertyChanged(nameof(HasPreviousPage));
            OnPropertyChanged(nameof(HasNextPage));
            PreviousPageCommand.NotifyCanExecuteChanged();
            NextPageCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand(CanExecute = nameof(HasPreviousPage))]
        private void PreviousPage() => CurrentPage--;

        [RelayCommand(CanExecute = nameof(HasNextPage))]
        private void NextPage() => CurrentPage++;

        [RelayCommand]
        private void ClearSearch()
        {
            SearchText = string.Empty;
            CurrentPage = 1;
            RefreshPagedServiceJobs();
        }

        // ════════════════════════════════════════════════════════════════════
        // 3. NEW SERVICE JOB: 500K DEBOUNCED LOOKUPS, SITE ADDRESS, DISCOVERY
        //    SUMMARY, LIVE PROFITABILITY, CONFLICT SUGGESTION & INLINE QTY
        // ════════════════════════════════════════════════════════════════════
        private CancellationTokenSource? _customerSearchCts;
        private CancellationTokenSource? _productSearchCts;

        private string _customerLookupQuery = string.Empty;
        public string CustomerLookupQuery
        {
            get => _customerLookupQuery;
            set
            {
                if (SetProperty(ref _customerLookupQuery, value))
                {
                    DebounceCustomerLookupAsync(value).SafeFireAndForget("ServiceJobViewModel.DebounceCustomerLookup");
                }
            }
        }

        public ObservableCollection<ServiceJobCustomerLookupDto> FilteredCustomers { get; } = new();

        private string _productLookupQuery = string.Empty;
        public string ProductLookupQuery
        {
            get => _productLookupQuery;
            set
            {
                if (SetProperty(ref _productLookupQuery, value))
                {
                    DebounceProductLookupAsync(value).SafeFireAndForget("ServiceJobViewModel.DebounceProductLookup");
                }
            }
        }

        public ObservableCollection<ServiceJobProductLookupDto> FilteredProducts { get; } = new();

        private async Task DebounceCustomerLookupAsync(string query)
        {
            _customerSearchCts?.Cancel();
            _customerSearchCts?.Dispose();
            _customerSearchCts = new CancellationTokenSource();
            var ct = _customerSearchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrWhiteSpace(query))
                {
                    RefreshFilteredCustomers(query);
                    return;
                }

                var result = await _serviceJobReadService.SearchCustomersLookupAsync(query, take: 50, cancellationToken: ct);
                if (ct.IsCancellationRequested || result.IsFailure || result.Value is null) return;

                FilteredCustomers.Clear();
                foreach (var c in result.Value) FilteredCustomers.Add(c);
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Müşteri hızlı arama iptal edildi.");
            }
        }

        private async Task DebounceProductLookupAsync(string query)
        {
            _productSearchCts?.Cancel();
            _productSearchCts?.Dispose();
            _productSearchCts = new CancellationTokenSource();
            var ct = _productSearchCts.Token;

            try
            {
                await Task.Delay(250, ct);
                if (ct.IsCancellationRequested) return;
                if (string.IsNullOrWhiteSpace(query))
                {
                    RefreshFilteredProducts(query);
                    return;
                }

                var result = await _serviceJobReadService.SearchProductsLookupAsync(query, take: 50, cancellationToken: ct);
                if (ct.IsCancellationRequested || result.IsFailure || result.Value is null) return;

                FilteredProducts.Clear();
                foreach (var p in result.Value) FilteredProducts.Add(p);
            }
            catch (OperationCanceledException ex)
            {
                Serilog.Log.Verbose(ex, "Ürün hızlı arama iptal edildi.");
            }
        }

        public void RefreshFilteredCustomers(string? query = null)
        {
            var q = (query ?? _customerLookupQuery ?? string.Empty).Trim();
            var matches = string.IsNullOrWhiteSpace(q)
                ? Customers.Take(30)
                : Customers.Where(c =>
                    c.FullName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    c.FullAddress.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(30);

            FilteredCustomers.Clear();
            foreach (var c in matches) FilteredCustomers.Add(c);
        }

        public void RefreshFilteredProducts(string? query = null)
        {
            var q = (query ?? _productLookupQuery ?? string.Empty).Trim();
            var matches = string.IsNullOrWhiteSpace(q)
                ? Products.Take(30)
                : Products.Where(p => p.ProductName.Contains(q, StringComparison.OrdinalIgnoreCase)).Take(30);

            FilteredProducts.Clear();
            foreach (var p in matches) FilteredProducts.Add(p);
        }

        private string _siteAddress = string.Empty;
        public string SiteAddress
        {
            get => _siteAddress;
            set => SetProperty(ref _siteAddress, value);
        }

        private decimal _discoveryFee;
        public decimal DiscoveryFee
        {
            get => _discoveryFee;
            set
            {
                if (SetProperty(ref _discoveryFee, Math.Max(0m, value)))
                {
                    NotifyPhase17FinancialProperties();
                }
            }
        }

        private bool _isMaterialsExpanded = true;
        public bool IsMaterialsExpanded
        {
            get => _isMaterialsExpanded;
            set => SetProperty(ref _isMaterialsExpanded, value);
        }

        [RelayCommand]
        private void ToggleMaterials() => IsMaterialsExpanded = !IsMaterialsExpanded;

        public bool CanViewCost =>
            _authorizationService?.IsAuthorized(KamatekCrm.ApplicationCore.Security.ApplicationPermission.ViewCosts) ?? false;

        public decimal MaterialCostTotal =>
            !CanViewCost || IsDiscoveryOnly ? 0m : FinancialCalculator.RoundMoney(CurrentJobItems.Sum(x => x.UnitCost * x.QuantityUsed));

        public decimal EffectiveSubTotal => IsDiscoveryOnly
            ? FinancialCalculator.RoundMoney(Math.Max(0m, DiscoveryFee))
            : FinancialCalculator.RoundMoney(Math.Max(0m, MaterialTotal + LaborCost - DiscountAmount));

        public decimal EffectiveKdvAmount => FinancialCalculator.RoundMoney(EffectiveSubTotal * KdvRate / 100m);
        public decimal EffectiveGrandTotal => FinancialCalculator.RoundMoney(EffectiveSubTotal + EffectiveKdvAmount);
        public decimal EstimatedGrossProfit => FinancialCalculator.RoundMoney(EffectiveSubTotal - MaterialCostTotal);
        public decimal EstimatedProfitMarginPercent => EffectiveSubTotal > 0m
            ? Math.Round(EstimatedGrossProfit / EffectiveSubTotal * 100m, 1)
            : 0m;

        public string ProfitMarginDisplay =>
            $"{EstimatedGrossProfit.ToString("N2", CultureInfo.GetCultureInfo("tr-TR"))} ₺ (%{EstimatedProfitMarginPercent:N1})";

        public bool IsFormReady => CanSaveServiceJob();

        public bool IsCustomerReady =>
            (!IsQuickAddCustomer && SelectedCustomer != null) ||
            (IsQuickAddCustomer &&
             !string.IsNullOrWhiteSpace(QuickCustomerName) &&
             !string.IsNullOrWhiteSpace(QuickCustomerPhone));

        public bool IsDescriptionReady => IsDiscoveryOnly || !string.IsNullOrWhiteSpace(Description);

        public bool IsCategoryReady =>
            GlobalWorkCategories.Any(c => c.IsSelected);

        public bool IsScheduleReady => !HasScheduleConflict;

        [RelayCommand]
        private void ToggleQuickCustomer()
        {
            IsQuickAddCustomer = !IsQuickAddCustomer;
            NotifyPhase17FinancialProperties();
        }

        public string ValidationHint
        {
            get
            {
                if (!IsCustomerReady)
                    return "Eksik: Lütfen bir müşteri seçin veya hızlı müşteri ekleyin.";
                if (!IsDescriptionReady)
                    return "Eksik: İş tanımı / arıza açıklaması zorunludur.";
                if (HasScheduleConflict)
                    return "Uyarı: Teknisyen saat çakışması mevcut (saati güncelleyebilir veya devam edebilirsiniz).";
                return "Tüm zorunlu alanlar hazır — Ctrl+S ile kaydedebilirsiniz.";
            }
        }

        public void NotifyPhase17FinancialProperties()
        {
            OnPropertyChanged(nameof(MaterialCostTotal));
            OnPropertyChanged(nameof(EffectiveSubTotal));
            OnPropertyChanged(nameof(EffectiveKdvAmount));
            OnPropertyChanged(nameof(EffectiveGrandTotal));
            OnPropertyChanged(nameof(EstimatedGrossProfit));
            OnPropertyChanged(nameof(EstimatedProfitMarginPercent));
            OnPropertyChanged(nameof(ProfitMarginDisplay));
            OnPropertyChanged(nameof(IsFormReady));
            OnPropertyChanged(nameof(IsCustomerReady));
            OnPropertyChanged(nameof(IsDescriptionReady));
            OnPropertyChanged(nameof(IsCategoryReady));
            OnPropertyChanged(nameof(IsScheduleReady));
            OnPropertyChanged(nameof(ValidationHint));
            SaveAsDraftCommand.NotifyCanExecuteChanged();
        }

        [RelayCommand]
        private async Task SuggestNextAvailableSlotAsync()
        {
            var baseDate = ScheduledDate ?? DateTime.Today;
            ScheduledDate = baseDate.AddDays(1);
            await CheckScheduleConflictAsync();
            NotifyPhase17FinancialProperties();
            _toastService?.ShowInfo($"Uygun sonraki tarih önerildi: {ScheduledDate:dd.MM.yyyy}");
        }

        private bool CanSaveAsDraft()
        {
            bool hasCustomer = (!IsQuickAddCustomer && SelectedCustomer != null) ||
                               (IsQuickAddCustomer &&
                                !string.IsNullOrWhiteSpace(QuickCustomerName) &&
                                !string.IsNullOrWhiteSpace(QuickCustomerPhone));
            return !IsSaving && hasCustomer;
        }

        [RelayCommand(CanExecute = nameof(CanSaveAsDraft))]
        private async Task SaveAsDraftAsync()
        {
            IsDiscoveryOnly = true;
            if (string.IsNullOrWhiteSpace(Description))
            {
                Description = "Taslak / Keşif Kaydı";
            }
            if (CanSaveServiceJob())
            {
                await SaveServiceJob();
            }
        }

        [RelayCommand]
        private void IncrementItemQuantity(ServiceJobMaterialDto? item)
        {
            if (item is null) return;
            var idx = CurrentJobItems.IndexOf(item);
            if (idx < 0) return;
            CurrentJobItems[idx] = new ServiceJobMaterialDto(
                item.Id, item.ProductId, item.ProductName, item.QuantityUsed + 1, item.UnitPrice, item.UnitCost);
            OnPropertyChanged(nameof(MaterialTotal));
            OnPropertyChanged(nameof(SubTotal));
            OnPropertyChanged(nameof(KdvAmount));
            OnPropertyChanged(nameof(GrandTotalWithKdv));
            NotifyPhase17FinancialProperties();
        }

        [RelayCommand]
        private void DecrementItemQuantity(ServiceJobMaterialDto? item)
        {
            if (item is null) return;
            var idx = CurrentJobItems.IndexOf(item);
            if (idx < 0) return;
            if (item.QuantityUsed <= 1)
            {
                CurrentJobItems.RemoveAt(idx);
            }
            else
            {
                CurrentJobItems[idx] = new ServiceJobMaterialDto(
                    item.Id, item.ProductId, item.ProductName, item.QuantityUsed - 1, item.UnitPrice, item.UnitCost);
            }
            OnPropertyChanged(nameof(MaterialTotal));
            OnPropertyChanged(nameof(SubTotal));
            OnPropertyChanged(nameof(KdvAmount));
            OnPropertyChanged(nameof(GrandTotalWithKdv));
            NotifyPhase17FinancialProperties();
        }

        // ════════════════════════════════════════════════════════════════════
        // 4. DETACHED WINDOW CALLBACK HELPERS (ZERO SHOWDIALOG)
        // ════════════════════════════════════════════════════════════════════
        private async Task PlanInstallationFromDetachedWindowAsync(int jobId, SchedulePlanningViewModel planVm)
        {
            try
            {
                _loadingService?.Show("Montaj emri hazırlanıyor...");
                var result = await _serviceJobCommandService.PlanInstallationAsync(
                    new PlanInstallationRequest(
                        jobId,
                        planVm.SelectedTechnicianId,
                        planVm.SelectedTechnicianName,
                        planVm.ScheduledDateUtc,
                        string.IsNullOrWhiteSpace(planVm.Notes) ? null : planVm.Notes.Trim(),
                        App.CurrentUser?.Username ?? "Sistem"));

                if (result.IsFailure || result.Value is null)
                {
                    _toastService?.ShowError(result.Error);
                    return;
                }

                _toastService?.ShowSuccess("Montaj başarıyla planlandı.");
                await RefreshList();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Montaj planlama hatası. JobId={JobId}", jobId);
                _toastService?.ShowError("Montaj planlanırken hata oluştu.");
            }
            finally
            {
                _loadingService?.Hide();
            }
        }

        private async Task RefreshAfterDeliveryWindowAsync(int jobId)
        {
            try
            {
                await LoadServiceJobs();
                await LoadWorkspace();
                await LoadDashboardAsync();
                EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teslimat sonrası liste yenileme hatası. JobId={JobId}", jobId);
            }
        }
    }
}
