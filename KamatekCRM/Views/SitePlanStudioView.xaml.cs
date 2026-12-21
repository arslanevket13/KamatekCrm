using System;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using KamatekCrm.Services;
using KamatekCrm.Services.SitePlan;
using KamatekCrm.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace KamatekCrm.Views
{
    // @anchor: sp1b-siteplan-studio-view
    public partial class SitePlanStudioView : UserControl
    {
        private const string VirtualHost = "siteplan.local";
        private const string VirtualOrigin = "https://siteplan.local/";
        private const int MaxMessageChars = 14 * 1024 * 1024; // ~10 MB base64 PNG üst sınırı

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private bool _isWebViewReady;
        private SitePlanStudioViewModel? _vm;

        public SitePlanStudioView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            ThemeService.ThemeChanged += OnThemeChanged;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_isWebViewReady) return;
            await InitializeWebViewAsync();
        }

        private async System.Threading.Tasks.Task InitializeWebViewAsync()
        {
            try
            {
                var assetsFolder = Path.Combine(AppContext.BaseDirectory, "Assets", "SitePlan");
                var htmlPath = Path.Combine(assetsFolder, "siteplan.html");
                if (!File.Exists(htmlPath))
                {
                    _vm?.SetWebViewUnavailable("Kat planı tuval dosyası (Assets\\SitePlan\\siteplan.html) bulunamadı.");
                    return;
                }

                await StudioWebView.EnsureCoreWebView2Async(null);
                var core = StudioWebView.CoreWebView2;
                if (core is null)
                {
                    _vm?.SetWebViewUnavailable("WebView2 motoru başlatılamadı.");
                    return;
                }

                core.Settings.AreHostObjectsAllowed = false;
#if !DEBUG
                core.Settings.AreDevToolsEnabled = false;
                core.Settings.AreDefaultContextMenusEnabled = false;
#endif
                core.SetVirtualHostNameToFolderMapping(
                    VirtualHost,
                    assetsFolder,
                    CoreWebView2HostResourceAccessKind.DenyCors);

                core.NavigationStarting += OnNavigationStarting;
                core.WebMessageReceived += OnWebMessageReceived;
                StudioWebView.Source = new Uri($"{VirtualOrigin}siteplan.html");
                _isWebViewReady = true;
            }
            catch (Exception ex)
            {
                _vm?.SetWebViewUnavailable($"Microsoft Edge WebView2 Runtime başlatılamadı: {ex.Message}");
            }
        }

        private void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(e.Uri) ||
                !e.Uri.StartsWith(VirtualOrigin, StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
            }
        }

        private async void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (_vm is null) return;

            try
            {
                var raw = e.TryGetWebMessageAsString();
                if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxMessageChars)
                {
                    _vm.SetCanvasError("Geçersiz veya aşırı büyük tuval mesajı reddedildi.");
                    return;
                }

                using var jsonDoc = JsonDocument.Parse(raw);
                var root = jsonDoc.RootElement;
                if (!root.TryGetProperty("type", out var typeProp))
                    return;

                var type = typeProp.GetString();
                var payload = root.TryGetProperty("payload", out var payloadProp) ? payloadProp : default;

                switch (type)
                {
                    case "READY":
                        await PushThemeAsync(SitePlanStudioViewModel.MapThemeName(ThemeService.CurrentThemeName));
                        await PushPlanAsync(_vm.Document);
                        break;

                    case "PLAN_CHANGED":
                        if (payload.ValueKind == JsonValueKind.Object)
                        {
                            SitePlanDocument? updated = null;
                            if (payload.TryGetProperty("document", out var docEl))
                                updated = JsonSerializer.Deserialize<SitePlanDocument>(docEl.GetRawText(), JsonOptions);

                            var selId = payload.TryGetProperty("selectedNodeId", out var selEl) ? selEl.GetString() : null;
                            _vm.ApplyPlanFromCanvas(updated, selId);
                        }
                        break;

                    case "EXPORT_RESULT":
                        if (payload.ValueKind == JsonValueKind.Object)
                        {
                            SitePlanDocument? exported = null;
                            if (payload.TryGetProperty("document", out var expDocEl))
                                exported = JsonSerializer.Deserialize<SitePlanDocument>(expDocEl.GetRawText(), JsonOptions);

                            var pngDataUrl = payload.TryGetProperty("pngDataUrl", out var pngEl) ? pngEl.GetString() : null;
                            await _vm.HandleExportResultAsync(exported, pngDataUrl);
                        }
                        break;

                    case "ERROR":
                        var msg = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("message", out var msgEl)
                            ? msgEl.GetString() ?? "Bilinmeyen tuval hatası."
                            : "Bilinmeyen tuval hatası.";
                        _vm.SetCanvasError(msg);
                        break;
                }
            }
            catch (Exception ex)
            {
                _vm.SetCanvasError($"Tuval mesajı işlenemedi: {ex.Message}");
            }
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_vm is not null)
                DetachVm(_vm);

            _vm = e.NewValue as SitePlanStudioViewModel;
            if (_vm is not null)
                AttachVm(_vm);
        }

        private void AttachVm(SitePlanStudioViewModel vm)
        {
            vm.RequestCanvasExport += HandleRequestExport;
            vm.RequestCanvasTheme += HandleRequestTheme;
            vm.RequestCanvasPendingItem += HandleRequestPendingItem;
            vm.RequestCanvasNodePatch += HandleRequestNodePatch;
            vm.RequestCanvasDeleteSelected += HandleRequestDeleteSelected;
            vm.RequestCanvasPickImage += HandleRequestPickImage;
            vm.RequestCanvasLoadPlan += HandleRequestLoadPlan;
        }

        private void DetachVm(SitePlanStudioViewModel vm)
        {
            vm.RequestCanvasExport -= HandleRequestExport;
            vm.RequestCanvasTheme -= HandleRequestTheme;
            vm.RequestCanvasPendingItem -= HandleRequestPendingItem;
            vm.RequestCanvasNodePatch -= HandleRequestNodePatch;
            vm.RequestCanvasDeleteSelected -= HandleRequestDeleteSelected;
            vm.RequestCanvasPickImage -= HandleRequestPickImage;
            vm.RequestCanvasLoadPlan -= HandleRequestLoadPlan;
        }

        private void OnThemeChanged(object? sender, string themeName)
        {
            _ = PushThemeAsync(SitePlanStudioViewModel.MapThemeName(themeName));
        }

        private void HandleRequestExport() => _ = ExecScriptAsync("window.sitePlanHost && window.sitePlanHost.requestExport();");
        private void HandleRequestTheme(string theme) => _ = PushThemeAsync(theme);
        private void HandleRequestPendingItem(SitePlanCatalogItem? item) =>
            _ = ExecScriptAsync($"window.sitePlanHost && window.sitePlanHost.setPendingCatalogItem({JsonSerializer.Serialize(item, JsonOptions)});");
        private void HandleRequestNodePatch(string nodeId, object patch) =>
            _ = ExecScriptAsync($"window.sitePlanHost && window.sitePlanHost.updateNode({JsonSerializer.Serialize(nodeId)}, {JsonSerializer.Serialize(patch, JsonOptions)});");
        private void HandleRequestDeleteSelected() => _ = ExecScriptAsync("window.sitePlanHost && window.sitePlanHost.deleteSelected();");
        private void HandleRequestPickImage() => _ = ExecScriptAsync("window.sitePlanHost && window.sitePlanHost.openFilePicker();");
        private void HandleRequestLoadPlan(SitePlanDocument doc) => _ = PushPlanAsync(doc);

        private System.Threading.Tasks.Task PushThemeAsync(string theme) =>
            ExecScriptAsync($"window.sitePlanHost && window.sitePlanHost.setTheme({JsonSerializer.Serialize(theme)});");

        private System.Threading.Tasks.Task PushPlanAsync(SitePlanDocument doc) =>
            ExecScriptAsync($"window.sitePlanHost && window.sitePlanHost.loadPlan({JsonSerializer.Serialize(doc, JsonOptions)});");

        private async System.Threading.Tasks.Task ExecScriptAsync(string script)
        {
            if (!_isWebViewReady || StudioWebView.CoreWebView2 is null) return;
            try
            {
                await Dispatcher.InvokeAsync(async () =>
                {
                    if (StudioWebView.CoreWebView2 is not null)
                        await StudioWebView.CoreWebView2.ExecuteScriptAsync(script);
                });
            }
            catch (Exception ex)
            {
                _vm?.SetCanvasError($"Tuval komutu çalıştırılamadı: {ex.Message}");
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ThemeService.ThemeChanged -= OnThemeChanged;
            if (_vm is not null)
                DetachVm(_vm);

            if (StudioWebView.CoreWebView2 is not null)
            {
                StudioWebView.CoreWebView2.NavigationStarting -= OnNavigationStarting;
                StudioWebView.CoreWebView2.WebMessageReceived -= OnWebMessageReceived;
            }
        }
    }
}
