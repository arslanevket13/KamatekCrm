using KamatekCrm.Helpers;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ProjectQuotes;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.ApplicationCore.Security;
using KamatekCrm.ApplicationCore.Services;
using KamatekCrm.Services;
using KamatekCrm.Shared.Models;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.ViewModels;

/// <summary>
/// Proje teklifleri için liste, yaşam döngüsü ve belge orkestrasyonu.
/// Veri erişimi ve iş kuralları Application servislerindedir.
/// </summary>
public partial class QuoteListViewModel : ViewModelBase, IDisposable
{
    private readonly IProjectQuoteReadService _readService;
    private readonly IProjectQuoteCommandService _commandService;
    private readonly IProjectQuoteEditorLauncher _editorLauncher;
    private readonly IDialogService _dialogService;
    private readonly IToastService _toastService;
    private readonly PdfService _pdfService;
    private readonly ICustomerDocumentService? _customerDocumentService;
    private readonly IApplicationAuthorizationService? _authorizationService;
    private CancellationTokenSource? _searchDebounceCts;
    private bool _isDisposed;
    private readonly Dictionary<string, Guid> _operationKeys = new(StringComparer.Ordinal);

    public ObservableCollection<ProjectQuoteListItemDto> Quotes { get; } = [];

    private ICollectionView? _quotesView;
    public ICollectionView? QuotesView
    {
        get => _quotesView;
        private set => SetProperty(ref _quotesView, value);
    }

    private ProjectQuoteListItemDto? _selectedQuote;
    public ProjectQuoteListItemDto? SelectedQuote
    {
        get => _selectedQuote;
        set
        {
            if (SetProperty(ref _selectedQuote, value))
                NotifySelectionCommandsChanged();
        }
    }

    public bool HasSelectedQuote => SelectedQuote is not null;
    public bool CanDeleteSelectedQuote => SelectedQuote is { QuoteStatus: QuoteStatus.Draft };
    public bool CanMarkAsSent => SelectedQuote is { QuoteStatus: QuoteStatus.Draft or QuoteStatus.Revised };
    public bool CanMarkAsApproved => SelectedQuote is { QuoteStatus: QuoteStatus.Sent };
    public bool CanMarkAsRejected => SelectedQuote is { QuoteStatus: QuoteStatus.Sent };
    public bool CanConvertToWorkOrder => SelectedQuote is { QuoteStatus: QuoteStatus.Approved };

    private void NotifySelectionCommandsChanged()
    {
        OnPropertyChanged(nameof(HasSelectedQuote));
        OnPropertyChanged(nameof(CanDeleteSelectedQuote));
        OnPropertyChanged(nameof(CanMarkAsSent));
        OnPropertyChanged(nameof(CanMarkAsApproved));
        OnPropertyChanged(nameof(CanMarkAsRejected));
        OnPropertyChanged(nameof(CanConvertToWorkOrder));
        EditQuoteCommand.NotifyCanExecuteChanged();
        DuplicateQuoteCommand.NotifyCanExecuteChanged();
        DeleteQuoteCommand.NotifyCanExecuteChanged();
        ExportPdfCommand.NotifyCanExecuteChanged();
        MarkAsSentCommand.NotifyCanExecuteChanged();
        MarkAsApprovedCommand.NotifyCanExecuteChanged();
        MarkAsRejectedCommand.NotifyCanExecuteChanged();
        ConvertToWorkOrderCommand.NotifyCanExecuteChanged();
    }

    private string _searchText = string.Empty;
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                _currentPage = 1;
                OnPropertyChanged(nameof(CurrentPage));
                DebounceLoadPage();
            }
        }
    }

    private QuoteStatus? _statusFilter;
    public QuoteStatus? StatusFilter
    {
        get => _statusFilter;
        set
        {
            if (!SetProperty(ref _statusFilter, value)) return;
            OnPropertyChanged(nameof(StatusFilterDisplay));
            OnPropertyChanged(nameof(IsAllActive));
            OnPropertyChanged(nameof(IsDraftActive));
            OnPropertyChanged(nameof(IsSentActive));
            OnPropertyChanged(nameof(IsApprovedActive));
            OnPropertyChanged(nameof(IsRejectedActive));
            _currentPage = 1;
            OnPropertyChanged(nameof(CurrentPage));
            LoadPageAsync().SafeFireAndForget("QuoteListViewModel.LoadPageAsync");
        }
    }

    public string StatusFilterDisplay => StatusFilter.HasValue
        ? ProjectQuoteLifecyclePolicy.Display(StatusFilter.Value)
        : "Tümü";

    private int _totalQuoteCount;
    public int TotalQuoteCount { get => _totalQuoteCount; private set => SetProperty(ref _totalQuoteCount, value); }

    private int _draftCount;
    public int DraftCount { get => _draftCount; private set => SetProperty(ref _draftCount, value); }

    private int _sentCount;
    public int SentCount { get => _sentCount; private set => SetProperty(ref _sentCount, value); }

    private int _approvedCount;
    public int ApprovedCount { get => _approvedCount; private set => SetProperty(ref _approvedCount, value); }

    private int _rejectedCount;
    public int RejectedCount { get => _rejectedCount; private set => SetProperty(ref _rejectedCount, value); }

    private decimal _winRatePercent;
    public decimal WinRatePercent { get => _winRatePercent; private set { if (SetProperty(ref _winRatePercent, value)) OnPropertyChanged(nameof(WinRateDisplay)); } }
    public string WinRateDisplay => $"%{WinRatePercent:N1}";

    private decimal _totalApprovedAmount;
    public decimal TotalApprovedAmount { get => _totalApprovedAmount; private set { if (SetProperty(ref _totalApprovedAmount, value)) OnPropertyChanged(nameof(TotalApprovedAmountDisplay)); } }

    private decimal _totalPendingAmount;
    public decimal TotalPendingAmount { get => _totalPendingAmount; private set { if (SetProperty(ref _totalPendingAmount, value)) OnPropertyChanged(nameof(TotalPendingAmountDisplay)); } }

    public string TotalApprovedAmountDisplay => $"₺{TotalApprovedAmount:N2}";
    public string TotalPendingAmountDisplay => $"₺{TotalPendingAmount:N2}";

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private bool _isActionSuccessful;
    public bool IsActionSuccessful
    {
        get => _isActionSuccessful;
        set => SetProperty(ref _isActionSuccessful, value);
    }

    public QuoteListViewModel(
        IProjectQuoteReadService readService,
        IProjectQuoteCommandService commandService,
        IProjectQuoteEditorLauncher editorLauncher,
        IDialogService dialogService,
        IToastService toastService,
        PdfService pdfService,
        ICustomerDocumentService? customerDocumentService = null,
        IApplicationAuthorizationService? authorizationService = null)
    {
        _readService = readService;
        _commandService = commandService;
        _editorLauncher = editorLauncher;
        _dialogService = dialogService;
        _toastService = toastService;
        _pdfService = pdfService;
        _customerDocumentService = customerDocumentService;
        _authorizationService = authorizationService;
        EventAggregator.Instance.Subscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
        RefreshAsync().SafeFireAndForget("QuoteListViewModel.RefreshAsync");
    }

    private void OnWorkstationDataChanged(WorkstationDataChangedEvent evt)
    {
        if (evt.Scope is "Quote" or "ProjectQuote" or "ServiceJob")
        {
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(async () =>
            {
                await RefreshAsync();
            });
        }
    }

    public bool CanViewCost =>
        _authorizationService?.IsAuthorized(ApplicationPermission.ViewCosts) ?? false;

    public bool CanViewProfitMargins => CanViewCost;

    public bool IsAllActive => !StatusFilter.HasValue;
    public bool IsDraftActive => StatusFilter == QuoteStatus.Draft;
    public bool IsSentActive => StatusFilter == QuoteStatus.Sent;
    public bool IsApprovedActive => StatusFilter == QuoteStatus.Approved;
    public bool IsRejectedActive => StatusFilter == QuoteStatus.Rejected;

    public const int PageSize = 50;
    private int _currentPage = 1;
    public int CurrentPage
    {
        get => _currentPage;
        set
        {
            if (SetProperty(ref _currentPage, Math.Max(1, value)))
            {
                LoadPageAsync().SafeFireAndForget("QuoteListViewModel.LoadPageAsync");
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
                OnPropertyChanged(nameof(HasNoFilteredQuotes));
                OnPropertyChanged(nameof(PageRangeDisplay));
                OnPropertyChanged(nameof(HasPreviousPage));
                OnPropertyChanged(nameof(HasNextPage));
                PreviousPageCommand.NotifyCanExecuteChanged();
                NextPageCommand.NotifyCanExecuteChanged();
            }
        }
    }

    public bool HasNoFilteredQuotes => TotalFilteredCount == 0;
    public bool HasPreviousPage => CurrentPage > 1;
    public bool HasNextPage => CurrentPage * PageSize < TotalFilteredCount;
    public string PageRangeDisplay
    {
        get
        {
            if (TotalFilteredCount == 0) return "0 / 0";
            int start = (CurrentPage - 1) * PageSize + 1;
            int end = Math.Min(CurrentPage * PageSize, TotalFilteredCount);
            return $"{start}–{end} / {TotalFilteredCount}";
        }
    }

    public ObservableCollection<ProjectQuoteListItemDto> PagedQuotes { get; } = new();

    private void DebounceLoadPage()
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        _searchDebounceCts = new CancellationTokenSource();
        var ct = _searchDebounceCts.Token;

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250, ct);
                if (!ct.IsCancellationRequested && !_isDisposed)
                {
                    await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                        () => LoadPageAsync(ct).SafeFireAndForget("QuoteListViewModel.DebouncedLoadPage"));
                }
            }
            catch (OperationCanceledException cancelEx)
            {
                Serilog.Log.Debug(cancelEx, "Teklif listesi arama debounce iptal edildi.");
            }
        }, ct);
    }

    private async Task LoadPageAsync(CancellationToken cancellationToken = default)
    {
        var result = await _readService.GetPagedListAsync(
            SearchText, StatusFilter, _currentPage, PageSize, CanViewCost, cancellationToken);
        if (result.IsFailure || result.Value is null)
        {
            SetFailure(result.Error);
            return;
        }

        var pageData = result.Value;
        var selectedId = SelectedQuote?.Id;

        Quotes.Clear();
        PagedQuotes.Clear();
        foreach (var item in pageData.Items)
        {
            Quotes.Add(item);
            PagedQuotes.Add(item);
        }

        TotalFilteredCount = pageData.TotalFilteredCount;
        TotalQuoteCount = pageData.Kpi.TotalCount;
        DraftCount = pageData.Kpi.PendingCount;
        SentCount = pageData.Kpi.PendingCount;
        ApprovedCount = pageData.Kpi.ApprovedCount;
        RejectedCount = pageData.Kpi.RejectedCount;
        WinRatePercent = pageData.Kpi.WinRatePercent;
        TotalPendingAmount = pageData.Kpi.PendingVolume;
        TotalApprovedAmount = pageData.Kpi.ApprovedVolume;

        SelectedQuote = selectedId.HasValue
            ? PagedQuotes.FirstOrDefault(quote => quote.Id == selectedId.Value)
            : null;

        OnPropertyChanged(nameof(CurrentPage));
        OnPropertyChanged(nameof(PageRangeDisplay));
        OnPropertyChanged(nameof(HasPreviousPage));
        OnPropertyChanged(nameof(HasNextPage));
        OnPropertyChanged(nameof(CanViewCost));
        OnPropertyChanged(nameof(CanViewProfitMargins));
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
        NotifySelectionCommandsChanged();
    }

    [RelayCommand(CanExecute = nameof(HasPreviousPage))]
    private void PreviousPage() => CurrentPage--;

    [RelayCommand(CanExecute = nameof(HasNextPage))]
    private void NextPage() => CurrentPage++;

    [RelayCommand]
    private void ClearSearch() => SearchText = string.Empty;

    [RelayCommand]
    private void ClearFilters()
    {
        _searchText = string.Empty;
        _statusFilter = null;
        _currentPage = 1;
        OnPropertyChanged(nameof(SearchText));
        OnPropertyChanged(nameof(StatusFilter));
        OnPropertyChanged(nameof(StatusFilterDisplay));
        OnPropertyChanged(nameof(IsAllActive));
        OnPropertyChanged(nameof(IsDraftActive));
        OnPropertyChanged(nameof(IsSentActive));
        OnPropertyChanged(nameof(IsApprovedActive));
        OnPropertyChanged(nameof(IsRejectedActive));
        OnPropertyChanged(nameof(CurrentPage));
        LoadPageAsync().SafeFireAndForget("QuoteListViewModel.ClearFilters");
    }

    public void Dispose()
    {
        _isDisposed = true;
        _searchDebounceCts?.Cancel();
        _searchDebounceCts?.Dispose();
        EventAggregator.Instance.Unsubscribe<WorkstationDataChangedEvent>(OnWorkstationDataChanged);
    }

    [RelayCommand]
    private void FilterAll() => StatusFilter = null;

    [RelayCommand]
    private void FilterDraft() => StatusFilter = QuoteStatus.Draft;

    [RelayCommand]
    private void FilterSent() => StatusFilter = QuoteStatus.Sent;

    [RelayCommand]
    private void FilterApproved() => StatusFilter = QuoteStatus.Approved;

    [RelayCommand]
    private void FilterRejected() => StatusFilter = QuoteStatus.Rejected;

    [RelayCommand]
    private async Task RefreshAsync()
    {
        try
        {
            var expiry = await _commandService.ExpireOverdueAsync();
            if (expiry.IsFailure)
            {
                SetFailure(expiry.Error);
                return;
            }

            await LoadPageAsync();
            StatusMessage = expiry.Value!.ExpiredCount > 0
                ? $"{TotalQuoteCount} teklif ({TotalFilteredCount} filtrelenen); {expiry.Value.ExpiredCount} teklifin süresi doldu."
                : $"{TotalQuoteCount} teklif ({TotalFilteredCount} filtrelenen).";
            IsActionSuccessful = true;
        }
        catch (Exception exception)
        {
            Serilog.Log.Error(exception, "Teklif listesi yüklenirken hata oluştu.");
            SetFailure($"Teklifler yüklenemedi: {exception.GetBaseException().Message}");
        }
    }

    private bool _filterDiscoveryOnly;
    public bool FilterDiscoveryOnly
    {
        get => _filterDiscoveryOnly;
        set
        {
            if (SetProperty(ref _filterDiscoveryOnly, value))
            {
                QuotesView?.Refresh();
            }
        }
    }

    [RelayCommand]
    private void ToggleDiscoveryFilter() => FilterDiscoveryOnly = !FilterDiscoveryOnly;

    private bool FilterQuotes(object value)
    {
        if (value is not ProjectQuoteListItemDto quote) return false;
        if (FilterDiscoveryOnly && !quote.DiscoveryJobId.HasValue) return false;
        if (StatusFilter.HasValue && quote.QuoteStatus != StatusFilter.Value) return false;
        if (string.IsNullOrWhiteSpace(SearchText)) return true;

        var search = SearchText.Trim();
        return quote.Title.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
               quote.ProjectCode.Contains(search, StringComparison.OrdinalIgnoreCase) ||
               quote.CustomerName.Contains(search, StringComparison.CurrentCultureIgnoreCase) ||
               (quote.QuoteNumber?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    [RelayCommand]
    private async Task NewQuote()
    {
        try
        {
            _editorLauncher.ShowNew();
            await RefreshAsync();
        }
        catch (Exception exception)
        {
            Serilog.Log.Error(exception, "Yeni teklif penceresi açılırken hata oluştu.");
            SetFailure($"Yeni teklif açılamadı: {exception.GetBaseException().Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedQuote))]
    private async Task EditQuote()
    {
        if (SelectedQuote is null) return;
        try
        {
            _editorLauncher.ShowEdit(SelectedQuote.Id);
            await RefreshAsync();
        }
        catch (Exception exception)
        {
            Serilog.Log.Error(exception, "Teklif düzenleme penceresi açılırken hata oluştu. QuoteId={QuoteId}", SelectedQuote.Id);
            SetFailure($"Teklif düzenlenemedi: {exception.GetBaseException().Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelectedQuote))]
    private async Task DuplicateQuote()
    {
        if (SelectedQuote is null) return;
        if (!await _dialogService.ShowConfirmationAsync(
                $"'{SelectedQuote.Title}' teklifinden yeni bir taslak oluşturulsun mu?",
                "Teklifi Kopyala")) return;

        var operationName = $"{SelectedQuote.Id}:duplicate";
        var result = await _commandService.DuplicateAsync(new DuplicateProjectQuoteCommand(
            OperationKey(operationName), SelectedQuote.Id, SelectedQuote.RevisionNumber));
        if (result.IsFailure || result.Value is null)
        {
            SetFailure(result.Error);
            return;
        }

        CompleteOperation(operationName);
        _toastService.ShowSuccess($"Taslak oluşturuldu: {result.Value.QuoteNumber}");
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedQuote))]
    private async Task DeleteQuote()
    {
        if (SelectedQuote is null) return;
        if (!await _dialogService.ShowConfirmationAsync(
                $"'{SelectedQuote.Title}' taslağı silinsin mi? Gönderilmiş teklifler korunur.",
                "Taslak Teklifi Sil")) return;

        var operationName = $"{SelectedQuote.Id}:delete";
        var result = await _commandService.DeleteDraftAsync(new DeleteProjectQuoteCommand(
            OperationKey(operationName), SelectedQuote.Id, SelectedQuote.RevisionNumber,
            SelectedQuote.QuoteStatus));
        if (result.IsFailure)
        {
            SetFailure(result.Error);
            return;
        }

        CompleteOperation(operationName);
        _toastService.ShowSuccess("Taslak teklif silindi.");
        SelectedQuote = null;
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(HasSelectedQuote))]
    private async Task ExportPdf()
    {
        if (SelectedQuote is null) return;
        var export = await _readService.GetExportAsync(SelectedQuote.Id);
        if (export.IsFailure || export.Value is null)
        {
            SetFailure(export.Error);
            return;
        }

        var filePath = await _dialogService.ShowSaveFileDialogAsync(
            "Proje Teklifini Kaydet",
            "PDF Belgeleri (.pdf)|*.pdf",
            $"Teklif_{SanitizeFileName(SelectedQuote.Title)}_{DateTime.UtcNow:yyyyMMdd}.pdf");
        if (string.IsNullOrWhiteSpace(filePath)) return;

        try
        {
            var project = ToProject(export.Value);
            var nodes = ProjectScopeService.Deserialize(project.ProjectScopeJson);
            await Task.Run(() => _pdfService.GenerateProjectQuote(project, nodes, filePath));
            var archived = false;
            if (_customerDocumentService is not null && project.CustomerId is int customerId && customerId > 0)
            {
                var archiveRes = await _customerDocumentService.UploadFromFileAsync(
                    new CustomerDocumentUploadRequest
                    {
                        CustomerId = customerId,
                        Category = CustomerDocumentCategory.QuoteContract,
                        Title = string.IsNullOrWhiteSpace(project.Title)
                            ? $"Proje Teklifi ({DateTime.UtcNow:dd.MM.yyyy})"
                            : $"Proje Teklifi — {project.Title}",
                        Tags = "#teklif,#proje",
                        SourceModule = "QuoteList",
                        SourceEntityType = "ServiceProject",
                        SourceEntityId = project.Id > 0 ? project.Id : null
                    },
                    filePath);
                archived = archiveRes.IsSuccess;
            }
            if (await _dialogService.ShowConfirmationAsync(
                    "PDF oluşturuldu. Şimdi açmak ister misiniz?", "Teklif PDF'i Hazır"))
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath)
                {
                    UseShellExecute = true
                });
            SetSuccess(archived
                ? "PDF oluşturuldu ve müşteri belgelerine arşivlendi"
                : "PDF oluşturuldu.");
        }
        catch (Exception exception)
        {
            Serilog.Log.Error(exception, "Proje teklifi PDF oluşturulurken hata oluştu. QuoteId={QuoteId}", SelectedQuote.Id);
            SetFailure($"PDF oluşturulamadı: {exception.GetBaseException().Message}");
        }
    }

    [RelayCommand(CanExecute = nameof(CanMarkAsSent))]
    private async Task MarkAsSent() => await ChangeStatusAsync(
        QuoteStatus.Sent,
        null,
        "Teklif müşteriye gönderildi olarak işaretlenecek ve 30 gün geçerli olacak. Devam edilsin mi?");

    [RelayCommand(CanExecute = nameof(CanMarkAsApproved))]
    private async Task MarkAsApproved() => await ChangeStatusAsync(
        QuoteStatus.Approved,
        null,
        "Müşteri onayı kaydedilecek. Bu işlem teklifi iş emrine dönüştürülebilir hâle getirir. Devam edilsin mi?");

    [RelayCommand(CanExecute = nameof(CanMarkAsRejected))]
    private async Task MarkAsRejected()
    {
        if (SelectedQuote is null) return;
        var reason = await _dialogService.ShowInputAsync(
            "Müşterinin ret nedenini girin:", "Teklif Reddedildi", "Müşteri tarafından reddedildi");
        if (string.IsNullOrWhiteSpace(reason)) return;
        await ChangeStatusAsync(QuoteStatus.Rejected, reason, null);
    }

    private async Task ChangeStatusAsync(QuoteStatus targetStatus, string? reason, string? confirmation)
    {
        if (SelectedQuote is null) return;
        if (confirmation is not null &&
            !await _dialogService.ShowConfirmationAsync(confirmation, "Teklif Durumu")) return;

        var operationName = $"{SelectedQuote.Id}:status-{targetStatus}";
        var result = await _commandService.ChangeStatusAsync(new ChangeProjectQuoteStatusCommand(
            OperationKey(operationName), SelectedQuote.Id, SelectedQuote.RevisionNumber,
            SelectedQuote.QuoteStatus, targetStatus, reason));
        if (result.IsFailure)
        {
            SetFailure(result.Error);
            return;
        }

        CompleteOperation(operationName);
        _toastService.ShowSuccess(
            $"Teklif durumu: {ProjectQuoteLifecyclePolicy.Display(targetStatus)}");
        await RefreshAsync();
    }

    [RelayCommand(CanExecute = nameof(CanConvertToWorkOrder))]
    private async Task ConvertToWorkOrder()
    {
        if (SelectedQuote is null) return;
        if (!await _dialogService.ShowConfirmationAsync(
                "Onaylı tekliften kurulum iş emri oluşturulsun mu? Aynı teklif için ikinci iş emri oluşturulmaz.",
                "İş Emri Oluştur")) return;

        var operationName = $"{SelectedQuote.Id}:work-order";
        var result = await _commandService.ConvertApprovedToWorkOrderAsync(
            new ConvertApprovedQuoteToWorkOrderCommand(
                OperationKey(operationName), SelectedQuote.Id, SelectedQuote.RevisionNumber,
                SelectedQuote.QuoteStatus));
        if (result.IsFailure || result.Value is null)
        {
            SetFailure(result.Error);
            return;
        }

        CompleteOperation(operationName);
        _toastService.ShowSuccess(result.Value.WasAlreadyApplied
            ? $"Bu teklifin iş emri zaten mevcut: #{result.Value.WorkOrderId}"
            : $"Kurulum iş emri oluşturuldu: #{result.Value.WorkOrderId}");
        await RefreshAsync();
    }

    private Guid OperationKey(string operation)
    {
        if (_operationKeys.TryGetValue(operation, out var key)) return key;
        key = Guid.NewGuid();
        _operationKeys[operation] = key;
        return key;
    }

    private void CompleteOperation(string operation) => _operationKeys.Remove(operation);

    private void SetSuccess(string message)
    {
        StatusMessage = message;
        IsActionSuccessful = true;
    }

    private void SetFailure(string message)
    {
        StatusMessage = message;
        IsActionSuccessful = false;
        _toastService.ShowError(message);
    }

    private void NotifyKpiChanged()
    {
        OnPropertyChanged(nameof(TotalQuoteCount));
        OnPropertyChanged(nameof(DraftCount));
        OnPropertyChanged(nameof(SentCount));
        OnPropertyChanged(nameof(ApprovedCount));
        OnPropertyChanged(nameof(RejectedCount));
        OnPropertyChanged(nameof(TotalApprovedAmount));
        OnPropertyChanged(nameof(TotalPendingAmount));
        OnPropertyChanged(nameof(TotalApprovedAmountDisplay));
        OnPropertyChanged(nameof(TotalPendingAmountDisplay));
    }

    private static ServiceProject ToProject(ProjectQuoteExportDto export)
    {
        var source = export.Quote;
        return new ServiceProject
        {
            Id = source.Id,
            Title = source.Title,
            Name = source.Title,
            CustomerId = source.CustomerId,
            ProjectCode = source.ProjectCode,
            ProjectScopeJson = source.ProjectScopeJson,
            TotalBudget = source.TotalBudget,
            TotalCost = source.TotalCost,
            TotalProfit = source.TotalProfit,
            DiscountPercent = source.DiscountPercent,
            CreatedDate = source.CreatedDate,
            PipelineStage = source.PipelineStage,
            Status = source.Status,
            TotalUnitCount = source.TotalUnitCount,
            SurveyNotes = source.SurveyNotes,
            QuoteItemsJson = source.QuoteItemsJson,
            QuoteNumber = source.QuoteNumber,
            QuoteStatus = source.QuoteStatus,
            RevisionNumber = source.RevisionNumber,
            SentDate = source.SentDate,
            ValidUntil = source.ValidUntil,
            ApprovedDate = source.ApprovedDate,
            RejectedDate = source.RejectedDate,
            RejectionReason = source.RejectionReason,
            KdvRate = source.KdvRate,
            Notes = source.Notes,
            PaymentTerms = source.PaymentTerms,
            RevisionsJson = source.RevisionsJson,
            Customer = export.Customer is null ? null : new Customer
            {
                Id = export.Customer.Id,
                CustomerCode = export.Customer.CustomerCode,
                FullName = export.Customer.FullName,
                PhoneNumber = export.Customer.PhoneNumber,
                Email = export.Customer.Email,
                City = export.Customer.City,
                District = export.Customer.District,
                Neighborhood = export.Customer.Neighborhood,
                Street = export.Customer.Street,
                BuildingNo = export.Customer.BuildingNo,
                ApartmentNo = export.Customer.ApartmentNo
            }
        };
    }

    private static string SanitizeFileName(string value)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        return string.Concat(value.Trim().Select(character => invalid.Contains(character) ? '_' : character));
    }

    public static string GetStatusColor(QuoteStatus status) => status switch
    {
        QuoteStatus.Draft => "#9E9E9E",
        QuoteStatus.Sent => "#2196F3",
        QuoteStatus.Approved => "#4CAF50",
        QuoteStatus.Rejected => "#F44336",
        QuoteStatus.Expired => "#FF9800",
        QuoteStatus.Revised => "#9C27B0",
        _ => "#757575"
    };

    public static string GetStatusText(QuoteStatus status) =>
        ProjectQuoteLifecyclePolicy.Display(status);
}
