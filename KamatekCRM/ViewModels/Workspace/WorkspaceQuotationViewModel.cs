using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.ApplicationCore.DTOs.ServiceJobs;
using KamatekCrm.ApplicationCore.Interfaces;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Enums;
using KamatekCrm.Shared.Services;
using KamatekCrm.Views;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// Teklif sekmesi: teklif durumu kartı, kalemler ve teklif işlemleri.
    /// Buton aktifliği AllowedActions'tan gelir (EditQuotation, SendQuotation,
    /// AcceptQuotation, RejectQuotation, ReviseQuotation, PlanInstallation, CreateQuotation).
    /// </summary>
    public partial class WorkspaceQuotationViewModel : WorkspaceTabViewModelBase
    {
        private readonly int _jobId;
        private readonly IServiceJobReadService _readService;
        private readonly IServiceJobCommandService _commandService;
        private readonly PdfService _pdfService;
        private readonly IDialogService _dialogService;
        private readonly IToastService _toastService;
        private readonly Func<Task> _refresh;
        private readonly Func<Window?> _ownerProvider;

        public WorkspaceQuotationViewModel(
            int jobId,
            IServiceJobReadService readService,
            IServiceJobCommandService commandService,
            PdfService pdfService,
            IDialogService dialogService,
            IToastService toastService,
            Func<WorkOrderAction, Task> executeAction,
            Func<Task> refresh,
            Func<Window?> ownerProvider)
            : base(executeAction)
        {
            _jobId = jobId;
            _readService = readService;
            _commandService = commandService;
            _pdfService = pdfService;
            _dialogService = dialogService;
            _toastService = toastService;
            _refresh = refresh;
            _ownerProvider = ownerProvider;
        }

        private int _quotationId;
        private QuotationStatus? _quotationStatus;

        public bool HasQuotation { get; private set; }
        public string NumberDisplay { get; private set; } = "—";
        public string RevisionDisplay { get; private set; } = "—";
        public string StatusDisplay { get; private set; } = "—";
        public string IssuedDisplay { get; private set; } = "—";
        public string ValidUntilDisplay { get; private set; } = "—";
        public string SentDisplay { get; private set; } = "—";
        public string AcceptedDisplay { get; private set; } = "—";
        public string RejectedDisplay { get; private set; } = "—";
        public string RejectionReason { get; private set; } = "—";
        public string LaborDisplay { get; private set; } = "—";
        public string ShippingDisplay { get; private set; } = "—";
        public string DiscountDisplay { get; private set; } = "—";
        public string TaxDisplay { get; private set; } = "—";
        public string TotalDisplay { get; private set; } = "—";

        public bool CanEdit { get; private set; }
        public bool IsReadOnly => !CanEdit;
        public bool CanCreateQuotation => !HasQuotation && IsActionEnabled(WorkOrderAction.CreateQuotation, out _);
        public bool CanAcceptQuotation => HasQuotation && _quotationStatus != QuotationStatus.Accepted && IsActionEnabled(WorkOrderAction.AcceptQuotation, out _);

        public override void ApplyActions(IReadOnlyList<WorkOrderActionInfo>? allowedActions)
        {
            base.ApplyActions(allowedActions);
            CanEdit = IsActionEnabled(WorkOrderAction.EditQuotation, out _);
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(IsReadOnly));
            NotifyCommandStates();
        }

        private void NotifyCommandStates()
        {
            OnPropertyChanged(nameof(CanCreateQuotation));
            OnPropertyChanged(nameof(CanAcceptQuotation));
            CreateQuotationCommand.NotifyCanExecuteChanged();
            EditQuotationCommand.NotifyCanExecuteChanged();
            ExportPdfCommand.NotifyCanExecuteChanged();
            AcceptAndPlanInstallationCommand.NotifyCanExecuteChanged();
        }

        public ObservableCollection<QuotationItemDto> Items { get; } = new();

        protected override bool IsRelevantAction(WorkOrderAction action) => action is
            WorkOrderAction.CreateQuotation or
            WorkOrderAction.EditQuotation or
            WorkOrderAction.SendQuotation or
            WorkOrderAction.AcceptQuotation or
            WorkOrderAction.RejectQuotation or
            WorkOrderAction.ReviseQuotation or
            WorkOrderAction.PlanInstallation;

        public void ApplyData(WorkOrderQuotationDto? quote)
        {
            Items.Clear();
            HasQuotation = quote is not null;
            if (quote is null)
            {
                _quotationId = 0;
                _quotationStatus = null;
                NumberDisplay = "Teklif oluşturulmadı";
                StatusDisplay = "Bekliyor";
                LaborDisplay = "0,00 ₺";
                DiscountDisplay = "0,00 ₺";
                TaxDisplay = "0,00 ₺";
                TotalDisplay = "0,00 ₺";
                OnPropertyChanged(nameof(HasQuotation));
                OnPropertyChanged(nameof(NumberDisplay));
                OnPropertyChanged(nameof(StatusDisplay));
                OnPropertyChanged(nameof(LaborDisplay));
                OnPropertyChanged(nameof(DiscountDisplay));
                OnPropertyChanged(nameof(TaxDisplay));
                OnPropertyChanged(nameof(TotalDisplay));
                NotifyCommandStates();
                return;
            }

            _quotationId = quote.Id;
            _quotationStatus = quote.Status;
            NumberDisplay = quote.QuotationNumber;
            RevisionDisplay = $"Revizyon {quote.RevisionNumber}";
            StatusDisplay = QuotationStatusLabels.Map(quote.Status);
            IssuedDisplay = quote.IssuedDate.ToString("dd.MM.yyyy");
            ValidUntilDisplay = quote.ValidUntil?.ToString("dd.MM.yyyy") ?? "—";
            SentDisplay = quote.SentDate?.ToString("dd.MM.yyyy HH:mm") ?? "Gönderilmedi";
            AcceptedDisplay = quote.AcceptedAt?.ToString("dd.MM.yyyy HH:mm") ?? "Kabul edilmedi";
            RejectedDisplay = quote.RejectedAt?.ToString("dd.MM.yyyy HH:mm") ?? "Reddedilmedi";
            RejectionReason = string.IsNullOrWhiteSpace(quote.RejectionReason) ? "—" : quote.RejectionReason;
            LaborDisplay = $"{quote.LaborCost:N2} ₺";
            ShippingDisplay = $"{quote.ShippingCost:N2} ₺";
            DiscountDisplay = $"{quote.DiscountAmount:N2} ₺";
            TaxDisplay = $"{quote.TaxAmount:N2} ₺";
            TotalDisplay = $"{quote.TotalAmount:N2} ₺";
            foreach (var item in quote.Items) Items.Add(item);

            OnPropertyChanged(nameof(HasQuotation));
            OnPropertyChanged(nameof(NumberDisplay));
            OnPropertyChanged(nameof(RevisionDisplay));
            OnPropertyChanged(nameof(StatusDisplay));
            OnPropertyChanged(nameof(IssuedDisplay));
            OnPropertyChanged(nameof(ValidUntilDisplay));
            OnPropertyChanged(nameof(SentDisplay));
            OnPropertyChanged(nameof(AcceptedDisplay));
            OnPropertyChanged(nameof(RejectedDisplay));
            OnPropertyChanged(nameof(RejectionReason));
            OnPropertyChanged(nameof(LaborDisplay));
            OnPropertyChanged(nameof(ShippingDisplay));
            OnPropertyChanged(nameof(DiscountDisplay));
            OnPropertyChanged(nameof(TaxDisplay));
            OnPropertyChanged(nameof(TotalDisplay));
            NotifyCommandStates();
        }

        [RelayCommand(CanExecute = nameof(CanCreateQuotation))]
        private async Task CreateQuotationAsync()
        {
            if (ExecuteAction is not null)
            {
                await ExecuteAction(WorkOrderAction.CreateQuotation);
            }
        }

        [RelayCommand(CanExecute = nameof(HasQuotation))]
        private async Task EditQuotationAsync()
        {
            await OpenEditorAsync();
        }

        [RelayCommand(CanExecute = nameof(HasQuotation))]
        private async Task ExportPdfAsync()
        {
            if (!HasQuotation || _quotationId <= 0)
            {
                _toastService.ShowWarning("Bu iş emri için teklif oluşturulmamış.");
                return;
            }

            try
            {
                var workflowRes = await _readService.GetWorkOrderWorkflowAsync(_jobId);
                var document = await _readService.GetDocumentAsync(_jobId);
                if (workflowRes.IsFailure || workflowRes.Value?.Quotation is null || document.IsFailure || document.Value is null)
                {
                    _toastService.ShowError(document.IsFailure ? document.Error : (workflowRes.IsFailure ? workflowRes.Error : "Teklif belgesi hazırlanamadı."));
                    return;
                }

                var defaultFileName = WorkOrderPdfFileNameBuilder.Build(document.Value, "Fiyat Teklifi");
                var filePath = await _dialogService.ShowSaveFileDialogAsync(
                    "Fiyat Teklifi — Kaydet",
                    "PDF Dosyası (*.pdf)|*.pdf",
                    defaultFileName);
                if (string.IsNullOrWhiteSpace(filePath)) return;

                await Task.Run(() => _pdfService.GenerateWorkOrderQuotationPdf(workflowRes.Value.Quotation, document.Value, filePath));

                _toastService.ShowSuccess("Fiyat Teklifi PDF oluşturuldu.");
                if (await _dialogService.ShowConfirmationAsync("Teklif PDF dosyası oluşturuldu. Şimdi açmak ister misiniz?", "PDF Hazır"))
                {
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teklif PDF oluşturulurken hata oluştu. JobId={JobId}, QuotationId={QuotationId}", _jobId, _quotationId);
                _toastService.ShowError($"Teklif PDF oluşturulamadı: {ex.GetBaseException().Message}");
            }
        }

        [RelayCommand(CanExecute = nameof(CanAcceptQuotation))]
        private async Task AcceptAndPlanInstallationAsync()
        {
            await AcceptAndProceedToInstallationAsync();
        }

        /// <summary>
        /// Teklifi onaylar ve kullanıcı onaylarsa doğrudan Montaj Planlama adımına geçirir.
        /// </summary>
        public async Task AcceptAndProceedToInstallationAsync()
        {
            if (!HasQuotation || _quotationId <= 0)
            {
                _toastService.ShowWarning("Bu iş emri için teklif oluşturulmamış.");
                return;
            }

            bool confirmed = await _dialogService.ShowConfirmationAsync(
                "Teklif müşteri tarafından onaylandı olarak işaretlenecek. Devam edilsin mi?",
                "Teklifi Onayla");
            if (!confirmed) return;

            try
            {
                var result = await _commandService.AcceptQuotationAsync(
                    _quotationId, App.CurrentUser?.Username ?? "Sistem");
                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                _toastService.ShowSuccess("Teklif onaylandı — montaj aşaması aktif.");
                await _refresh();

                if (ExecuteAction is not null &&
                    await _dialogService.ShowConfirmationAsync(
                        "Teklif onaylandı. Şimdi montaj tarihini ve teknisyenini planlamak ister misiniz?",
                        "Montaja Geç"))
                {
                    await ExecuteAction(WorkOrderAction.PlanInstallation);
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teklif onaylanırken hata oluştu. JobId={JobId}, QuotationId={QuotationId}", _jobId, _quotationId);
                _toastService.ShowError($"Teklif onaylanamadı: {ex.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// Teklifi müşteriye gönderilmiş olarak işaretler (Draft → Sent). "Teklifi Gönder"
        /// action'ının gerçek uygulaması: onay sonrası komut servisi çağrılır, iş tazelenir.
        /// </summary>
        public async Task SendQuotationAsync()
        {
            if (!HasQuotation || _quotationId <= 0)
            {
                _toastService.ShowWarning("Bu iş emri için teklif oluşturulmamış.");
                return;
            }

            bool confirmed = await _dialogService.ShowConfirmationAsync(
                "Teklif müşteriye gönderilmiş olarak işaretlenecek. Devam edilsin mi?", "Teklifi Gönder");
            if (!confirmed) return;

            try
            {
                var result = await _commandService.SendQuotationAsync(
                    _quotationId, App.CurrentUser?.Username ?? "Sistem");
                if (result.IsFailure)
                {
                    _toastService.ShowError(result.Error);
                    return;
                }

                _toastService.ShowSuccess("Teklif gönderildi — müşteri cevabı (kabul/ret) artık kaydedilebilir.");
                await _refresh();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teklif gönderilirken hata oluştu. JobId={JobId}, QuotationId={QuotationId}", _jobId, _quotationId);
                _toastService.ShowError($"Teklif gönderilemedi: {ex.GetBaseException().Message}");
            }
        }

        /// <summary>
        /// Teklif editörünü açar. EditQuotation / Reject / Revise işlemlerinin
        /// tam akışı editör içinde yürütülür ve pencere kapanınca çalışma alanı daima tazelenir.
        /// </summary>
        public async Task OpenEditorAsync()
        {
            if (!HasQuotation)
            {
                _toastService.ShowWarning("Bu iş emri için teklif oluşturulmamış.");
                return;
            }

            try
            {
                var vm = new WorkOrderQuotationViewModel(
                    _jobId, _readService, _commandService, _pdfService, _dialogService, _toastService);
                if (!await vm.InitializeAsync())
                {
                    _toastService.ShowError("Teklif verileri yüklenemedi.");
                    return;
                }

                var window = new WorkOrderQuotationWindow(vm) { Owner = _ownerProvider() };
                WpfDialogService.ShowModalWindow(window);
                await _refresh();
            }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Teklif ekranı açılırken hata oluştu. JobId={JobId}", _jobId);
                _toastService.ShowError($"Teklif ekranı açılamadı: {ex.GetBaseException().Message}");
            }
        }
    }
}
