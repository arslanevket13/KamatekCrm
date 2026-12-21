using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Infrastructure.Data;
using KamatekCrm.Services.SitePlan;
using Microsoft.EntityFrameworkCore;

namespace KamatekCrm.ViewModels
{
    // @anchor: sp1b-siteplan-studio-vm
    public partial class SitePlanStudioViewModel : ObservableObject
    {
        private const int MaxPngBytes = 10 * 1024 * 1024;

        private readonly IDbContextFactory<AppDbContext> _dbFactory;
        private readonly ISitePlanStorageService _storage;
        private readonly ISitePlanPdfService _pdfService;
        private readonly Services.IToastService? _toastService;

        private readonly List<SitePlanCatalogItem> _allCatalog = new();
        private SitePlanLaunchContext? _launchContext;
        private PendingExportAction _pendingExportAction = PendingExportAction.None;
        private bool _isUpdatingInspector;

        private enum PendingExportAction
        {
            None = 0,
            Pdf = 1,
            TransferToQuote = 2
        }

        public event Action? RequestCanvasExport;
        public event Action<string>? RequestCanvasTheme;
        public event Action<SitePlanCatalogItem?>? RequestCanvasPendingItem;
        public event Action<string, object>? RequestCanvasNodePatch;
        public event Action? RequestCanvasDeleteSelected;
        public event Action? RequestCanvasPickImage;
        public event Action<SitePlanDocument>? RequestCanvasLoadPlan;

        public ObservableCollection<SitePlanCatalogItem> FilteredCatalog { get; } = new();
        public ObservableCollection<string> Warnings { get; } = new();

        public IReadOnlyList<string> CategoryFilters { get; } = new[] { "Tümü", "Kamera", "NVR / Switch" };

        public SitePlanDocument Document { get; private set; } = new();
        public SitePlanCalculationResult Calculation { get; private set; } = new();

        [ObservableProperty]
        private bool _isBusy;

        [ObservableProperty]
        private string _planTitle = "Kat Planı Ön Keşif";

        [ObservableProperty]
        private string _searchText = string.Empty;

        [ObservableProperty]
        private string _selectedCategoryFilter = "Tümü";

        [ObservableProperty]
        private SitePlanCatalogItem? _selectedCatalogItem;

        [ObservableProperty]
        private int _totalCameras;

        [ObservableProperty]
        private int _recommendedNvrChannels;

        [ObservableProperty]
        private double _totalPoEWatts;

        [ObservableProperty]
        private double _recommendedPoeBudgetWatts;

        [ObservableProperty]
        private string _recommendedSwitchHint = "PoE switch gerekmiyor";

        [ObservableProperty]
        private double _totalCableWithSlackMeters;

        [ObservableProperty]
        private string _disclaimerText = SitePlanCalculator.DefaultDisclaimer;

        [ObservableProperty]
        private bool _hasWarnings;

        [ObservableProperty]
        private double _verticalDropMetersPerCamera = 3.5;

        [ObservableProperty]
        private double _cableSlackPercent = 15.0;

        [ObservableProperty]
        private string _ceilingNotes = string.Empty;

        [ObservableProperty]
        private string? _selectedNodeId;

        [ObservableProperty]
        private bool _hasSelectedNode;

        [ObservableProperty]
        private string _selectedNodeLabel = string.Empty;

        [ObservableProperty]
        private double _selectedNodeFovDeg = 90.0;

        [ObservableProperty]
        private double _selectedNodeIrDistanceM = 30.0;

        [ObservableProperty]
        private double _selectedNodePoeWatts = 7.0;

        [ObservableProperty]
        private bool _selectedNodeIsPoE = true;

        [ObservableProperty]
        private string _statusMessage = string.Empty;

        [ObservableProperty]
        private bool _hasStatusMessage;

        [ObservableProperty]
        private string? _lastExportedFilePath;

        [ObservableProperty]
        private bool _hasLastExportedFilePath;

        [ObservableProperty]
        private bool _isWebViewUnavailable;

        [ObservableProperty]
        private string _webViewFallbackMessage = string.Empty;

        public SitePlanStudioViewModel(
            IDbContextFactory<AppDbContext> dbFactory,
            ISitePlanStorageService storage,
            ISitePlanPdfService pdfService,
            Services.IToastService? toastService = null)
        {
            _dbFactory = dbFactory ?? throw new ArgumentNullException(nameof(dbFactory));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
            _toastService = toastService;
        }

        public bool CanRunActions => !IsBusy;

        public async Task InitializeAsync(SitePlanLaunchContext? context = null)
        {
            _launchContext = context ?? new SitePlanLaunchContext();
            PlanTitle = string.IsNullOrWhiteSpace(_launchContext.Title) ? "Kat Planı Ön Keşif" : _launchContext.Title.Trim();

            IsBusy = true;
            try
            {
                var loaded = await _storage.LoadPlanAsync(_launchContext.PlanKey);
                if (loaded is not null)
                {
                    Document = loaded;
                    PlanTitle = string.IsNullOrWhiteSpace(loaded.Title) ? PlanTitle : loaded.Title;
                    VerticalDropMetersPerCamera = loaded.VerticalDropMetersPerCamera;
                    CableSlackPercent = loaded.CableSlackPercent;
                    CeilingNotes = loaded.CeilingNotes ?? string.Empty;
                }
                else
                {
                    Document = new SitePlanDocument
                    {
                        Title = PlanTitle,
                        ProjectOrQuoteId = _launchContext.QuoteContextKey,
                        VerticalDropMetersPerCamera = VerticalDropMetersPerCamera,
                        CableSlackPercent = CableSlackPercent
                    };
                }

                var catalog = await SitePlanCalculator.BuildCatalogAsync(_dbFactory);
                _allCatalog.Clear();
                _allCatalog.AddRange(catalog);
                ApplyCatalogFilter();

                Recalculate();
                RequestCanvasLoadPlan?.Invoke(Document);
                RequestCanvasTheme?.Invoke(MapThemeName(Services.ThemeService.CurrentThemeName));
            }
            catch (Exception ex)
            {
                SetStatus($"Stüdyo başlatılırken uyarı: {ex.Message}", null);
            }
            finally
            {
                IsBusy = false;
            }
        }

        public static string MapThemeName(string? themeName) => themeName switch
        {
            "MidnightDark" => "dark",
            "Glassmorphism" => "glass",
            _ => "light"
        };

        partial void OnIsBusyChanged(bool value)
        {
            OnPropertyChanged(nameof(CanRunActions));
            SaveDraftCommand.NotifyCanExecuteChanged();
            RequestExportPdfCommand.NotifyCanExecuteChanged();
            RequestTransferToQuoteCommand.NotifyCanExecuteChanged();
            RequestPickImageCommand.NotifyCanExecuteChanged();
            DeleteSelectedNodeCommand.NotifyCanExecuteChanged();
        }

        partial void OnSearchTextChanged(string value) => ApplyCatalogFilter();

        partial void OnSelectedCategoryFilterChanged(string value) => ApplyCatalogFilter();

        partial void OnSelectedCatalogItemChanged(SitePlanCatalogItem? value)
        {
            RequestCanvasPendingItem?.Invoke(value);
        }

        partial void OnVerticalDropMetersPerCameraChanged(double value)
        {
            Document.VerticalDropMetersPerCamera = Math.Clamp(value, 0.0, 50.0);
            Recalculate();
        }

        partial void OnCableSlackPercentChanged(double value)
        {
            Document.CableSlackPercent = Math.Clamp(value, 0.0, 100.0);
            Recalculate();
        }

        partial void OnCeilingNotesChanged(string value)
        {
            Document.CeilingNotes = value ?? string.Empty;
        }

        partial void OnSelectedNodeLabelChanged(string value) => PushInspectorPatch("label", value ?? string.Empty);
        partial void OnSelectedNodeFovDegChanged(double value) => PushInspectorPatch("fovDeg", Math.Clamp(value, 15.0, 180.0));
        partial void OnSelectedNodeIrDistanceMChanged(double value) => PushInspectorPatch("irDistanceM", Math.Clamp(value, 0.0, 200.0));
        partial void OnSelectedNodePoeWattsChanged(double value) => PushInspectorPatch("poeWatts", Math.Clamp(value, 0.0, 120.0));
        partial void OnSelectedNodeIsPoEChanged(bool value) => PushInspectorPatch("isPoE", value);

        private void PushInspectorPatch(string property, object val)
        {
            if (_isUpdatingInspector || string.IsNullOrWhiteSpace(SelectedNodeId))
                return;

            var node = Document.Nodes.FirstOrDefault(n => n.Id == SelectedNodeId);
            if (node is null) return;

            switch (property)
            {
                case "label": node.Label = Convert.ToString(val) ?? string.Empty; break;
                case "fovDeg": node.FovDeg = Convert.ToDouble(val); break;
                case "irDistanceM": node.IrDistanceM = Convert.ToDouble(val); break;
                case "poeWatts": node.PoeWatts = Convert.ToDouble(val); break;
                case "isPoE": node.IsPoE = Convert.ToBoolean(val); break;
            }

            Recalculate();
            var patch = new Dictionary<string, object> { [property] = val };
            RequestCanvasNodePatch?.Invoke(SelectedNodeId, patch);
        }

        private void ApplyCatalogFilter()
        {
            FilteredCatalog.Clear();
            var query = (SearchText ?? string.Empty).Trim().ToLowerInvariant();

            foreach (var item in _allCatalog)
            {
                var catMatch = SelectedCategoryFilter switch
                {
                    "Kamera" => item.Kind == SitePlanNodeKind.Camera,
                    "NVR / Switch" => item.Kind is SitePlanNodeKind.Nvr or SitePlanNodeKind.Switch,
                    _ => true
                };

                if (!catMatch) continue;

                if (!string.IsNullOrEmpty(query) &&
                    !item.Name.ToLowerInvariant().Contains(query) &&
                    !item.Sku.ToLowerInvariant().Contains(query))
                    continue;

                FilteredCatalog.Add(item);
            }
        }

        public void ApplyPlanFromCanvas(SitePlanDocument? updated, string? selectedNodeId)
        {
            if (updated is null) return;

            var keepBg = Document.BackgroundImageDataUrl;
            Document = updated;
            Document.BackgroundImageDataUrl ??= keepBg;
            Document.Title = PlanTitle;
            Document.VerticalDropMetersPerCamera = Math.Clamp(VerticalDropMetersPerCamera, 0.0, 50.0);
            Document.CableSlackPercent = Math.Clamp(CableSlackPercent, 0.0, 100.0);
            Document.CeilingNotes = CeilingNotes;

            SyncInspector(selectedNodeId);
            Recalculate();
        }

        private void SyncInspector(string? nodeId)
        {
            _isUpdatingInspector = true;
            try
            {
                SelectedNodeId = nodeId;
                var node = !string.IsNullOrWhiteSpace(nodeId)
                    ? Document.Nodes.FirstOrDefault(n => n.Id == nodeId)
                    : null;

                HasSelectedNode = node is not null;
                if (node is null)
                {
                    SelectedNodeLabel = string.Empty;
                    return;
                }

                SelectedNodeLabel = node.Label;
                SelectedNodeFovDeg = node.FovDeg;
                SelectedNodeIrDistanceM = node.IrDistanceM;
                SelectedNodePoeWatts = node.PoeWatts;
                SelectedNodeIsPoE = node.IsPoE;
            }
            finally
            {
                _isUpdatingInspector = false;
            }
        }

        public void Recalculate()
        {
            Calculation = SitePlanCalculator.Calculate(Document);
            TotalCameras = Calculation.TotalCameras;
            RecommendedNvrChannels = Calculation.RecommendedNvrChannels;
            TotalPoEWatts = Calculation.TotalPoEWatts;
            RecommendedPoeBudgetWatts = Calculation.RecommendedPoeBudgetWatts;
            RecommendedSwitchHint = Calculation.RecommendedSwitchHint;
            TotalCableWithSlackMeters = Calculation.TotalCableWithSlackMeters;
            DisclaimerText = Calculation.DisclaimerText;

            Warnings.Clear();
            foreach (var w in Calculation.Warnings)
                Warnings.Add(w);
            HasWarnings = Warnings.Count > 0;

            RecalculateEngineering();
        }

        public async Task HandleExportResultAsync(SitePlanDocument? exportedDoc, string? pngDataUrl)
        {
            IsBusy = true;
            try
            {
                if (exportedDoc is not null)
                {
                    var keepBg = Document.BackgroundImageDataUrl;
                    Document = exportedDoc;
                    Document.BackgroundImageDataUrl ??= keepBg;
                    Document.Title = PlanTitle;
                    Document.VerticalDropMetersPerCamera = Math.Clamp(VerticalDropMetersPerCamera, 0.0, 50.0);
                    Document.CableSlackPercent = Math.Clamp(CableSlackPercent, 0.0, 100.0);
                    Document.CeilingNotes = CeilingNotes;
                }

                Recalculate();
                var key = _launchContext?.PlanKey ?? "draft-default";
                await _storage.SavePlanAsync(key, Document);

                string? pngPath = null;
                if (!string.IsNullOrWhiteSpace(pngDataUrl))
                {
                    var raw = pngDataUrl.Trim();
                    var commaIdx = raw.IndexOf(',');
                    if (commaIdx >= 0 && raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                        raw = raw[(commaIdx + 1)..];

                    var pngBytes = Convert.FromBase64String(raw);
                    if (pngBytes.Length > MaxPngBytes)
                    {
                        SetStatus("Dışa aktarılan PNG 10 MB güvenlik sınırını aştı.", null);
                        return;
                    }

                    pngPath = await _storage.SaveExportPngAsync(key, pngBytes);
                }

                if (_pendingExportAction == PendingExportAction.Pdf)
                {
                    var pdfPath = Path.ChangeExtension(_storage.GetExportPngFilePath(key), ".pdf");
                    var model = new SitePlanPdfModel
                    {
                        Title = PlanTitle,
                        CustomerName = _launchContext?.CustomerName ?? string.Empty,
                        ProjectLabel = _launchContext?.ProjectLabel ?? string.Empty,
                        GeneratedAtUtc = DateTime.UtcNow,
                        PlanPngFilePath = pngPath,
                        Document = Document,
                        Calculation = Calculation,
                        CeilingNotes = CeilingNotes
                    };

                    await Task.Run(() => _pdfService.GenerateSitePlanProposalPdf(model, pdfPath));
                    SetStatus("Kat planı PDF teklif eki oluşturuldu.", pdfPath);
                    _toastService?.ShowSuccess("PDF Hazır", "Kat planı teklif eki oluşturuldu.");
                }
                else if (_pendingExportAction == PendingExportAction.TransferToQuote)
                {
                    var payload = new SitePlanTransferPayload
                    {
                        QuoteContextKey = _launchContext?.QuoteContextKey,
                        Document = Document,
                        Calculation = Calculation,
                        ExportedPngPath = pngPath
                    };

                    if (_launchContext?.OnTransferToQuote is not null)
                    {
                        _launchContext.OnTransferToQuote.Invoke(payload);
                        SetStatus("BOM kalemleri proje teklifine aktarıldı (tek Ctrl+Z ile geri alınabilir).", pngPath);
                    }
                    else
                    {
                        SetStatus("Plan ve BOM hesaplandı. Doğrudan teklif bağlantısı için Proje Teklifi ekranından açın.", pngPath);
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus($"Dışa aktarım hatası: {ex.Message}", null);
                _toastService?.ShowWarning("SitePlan Hatası", ex.Message);
            }
            finally
            {
                _pendingExportAction = PendingExportAction.None;
                IsBusy = false;
            }
        }

        public void SetWebViewUnavailable(string message)
        {
            IsWebViewUnavailable = true;
            WebViewFallbackMessage = message;
            SetStatus(message, null);
        }

        public void SetCanvasError(string message)
        {
            SetStatus(message, null);
            _toastService?.ShowWarning("Kat Planı Uyarısı", message);
        }

        private void SetStatus(string message, string? filePath)
        {
            StatusMessage = message;
            HasStatusMessage = !string.IsNullOrWhiteSpace(message);
            LastExportedFilePath = filePath;
            HasLastExportedFilePath = !string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath);
        }

        [RelayCommand(CanExecute = nameof(CanRunActions))]
        private async Task SaveDraftAsync()
        {
            IsBusy = true;
            try
            {
                Document.Title = PlanTitle;
                Document.VerticalDropMetersPerCamera = Math.Clamp(VerticalDropMetersPerCamera, 0.0, 50.0);
                Document.CableSlackPercent = Math.Clamp(CableSlackPercent, 0.0, 100.0);
                Document.CeilingNotes = CeilingNotes;
                var key = _launchContext?.PlanKey ?? "draft-default";
                var savedPath = await _storage.SavePlanAsync(key, Document);
                SetStatus("Taslak kaydedildi.", savedPath);
                _toastService?.ShowSuccess("Taslak Kaydedildi", "Kat planı taslağı yerel diske yazıldı.");
            }
            catch (Exception ex)
            {
                SetStatus($"Taslak kaydedilemedi: {ex.Message}", null);
            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand(CanExecute = nameof(CanRunActions))]
        private void RequestPickImage() => RequestCanvasPickImage?.Invoke();

        [RelayCommand(CanExecute = nameof(CanRunActions))]
        private void RequestExportPdf()
        {
            if (IsWebViewUnavailable)
            {
                SetStatus("WebView2 kullanılabilir değil; PDF için plan görseli üretilemedi.", null);
                return;
            }

            _pendingExportAction = PendingExportAction.Pdf;
            RequestCanvasExport?.Invoke();
        }

        [RelayCommand(CanExecute = nameof(CanRunActions))]
        private void RequestTransferToQuote()
        {
            if (TotalCameras <= 0)
            {
                SetStatus("Teklife aktarmak için plana en az 1 kamera ekleyin.", null);
                return;
            }

            if (IsWebViewUnavailable)
            {
                _pendingExportAction = PendingExportAction.TransferToQuote;
                _ = HandleExportResultAsync(Document, null);
                return;
            }

            _pendingExportAction = PendingExportAction.TransferToQuote;
            RequestCanvasExport?.Invoke();
        }

        [RelayCommand(CanExecute = nameof(CanRunActions))]
        private void DeleteSelectedNode()
        {
            if (string.IsNullOrWhiteSpace(SelectedNodeId)) return;
            RequestCanvasDeleteSelected?.Invoke();
        }

        [RelayCommand]
        private void OpenLastExportedFile()
        {
            if (string.IsNullOrWhiteSpace(LastExportedFilePath) || !File.Exists(LastExportedFilePath))
                return;

            try
            {
                Process.Start(new ProcessStartInfo(LastExportedFilePath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                SetStatus($"Dosya açılamadı: {ex.Message}", LastExportedFilePath);
            }
        }
    }
}
