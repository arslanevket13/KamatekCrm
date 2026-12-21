using System;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.Shared.Services;
using KamatekCrm.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace KamatekCrm.Views
{
    /// <summary>
    /// RepairListView.xaml için etkileşim mantığı (Ctrl+V kanıt yapıştırma + offline WebView2 önce/sonra kaydırıcı).
    /// </summary>
    public partial class RepairListView : UserControl
    {
        private RepairListViewModel? _subscribedVm;
        private bool _compareWebViewReady;

        public RepairListView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_subscribedVm != null)
            {
                _subscribedVm.ComparePairLoaded -= OnComparePairLoaded;
            }

            _subscribedVm = DataContext as RepairListViewModel;
            if (_subscribedVm != null)
            {
                _subscribedVm.ComparePairLoaded += OnComparePairLoaded;
            }
        }

        private void OnComparePairLoaded(object? sender, RepairComparePair pair)
        {
            RenderComparePairAsync(pair).SafeFireAndForget("RepairListView.RenderComparePair");
        }

        private async Task RenderComparePairAsync(RepairComparePair pair)
        {
            if (!pair.HasBefore && !pair.HasAfter)
            {
                CompareFallbackText.Text = pair.StatusMessage;
                CompareFallbackBanner.Visibility = Visibility.Visible;
                CompareWebView.Visibility = Visibility.Collapsed;
                return;
            }

            try
            {
                if (!_compareWebViewReady)
                {
                    await CompareWebView.EnsureCoreWebView2Async();
                    var core = CompareWebView.CoreWebView2;

                    var assetDir = Path.Combine(AppContext.BaseDirectory, "Assets", "RepairCompare");
                    var mediaRoot = EvidenceStorageHelper.GetPortableRoot();

                    core.SetVirtualHostNameToFolderMapping("repaircompare.local", assetDir, CoreWebView2HostResourceAccessKind.DenyCors);
                    core.SetVirtualHostNameToFolderMapping("repairmedia.local", mediaRoot, CoreWebView2HostResourceAccessKind.DenyCors);

                    // Harici navigasyonu engelle (tamamen çevrimdışı)
                    core.NavigationStarting += (_, args) =>
                    {
                        if (!args.Uri.StartsWith("https://repaircompare.local/", StringComparison.OrdinalIgnoreCase) &&
                            !args.Uri.StartsWith("https://repairmedia.local/", StringComparison.OrdinalIgnoreCase))
                        {
                            args.Cancel = true;
                        }
                    };

                    var navTcs = new TaskCompletionSource<bool>();
                    void OnNavDone(object? s, CoreWebView2NavigationCompletedEventArgs ev)
                    {
                        core.NavigationCompleted -= OnNavDone;
                        navTcs.TrySetResult(ev.IsSuccess);
                    }

                    core.NavigationCompleted += OnNavDone;
                    core.Navigate("https://repaircompare.local/compare.html");
                    await navTcs.Task;

                    var theme = ResolveCompareThemeName();
                    await core.ExecuteScriptAsync($"window.setTheme({JsonSerializer.Serialize(theme)});");
                    _compareWebViewReady = true;
                }

                var root = Path.GetFullPath(EvidenceStorageHelper.GetPortableRoot());
                string beforeUrl = ToVirtualMediaUrl(root, pair.BeforePhotoPath);
                string afterUrl = ToVirtualMediaUrl(root, pair.AfterPhotoPath);
                string beforeCap = pair.BeforeCapturedAtLocal.HasValue
                    ? $"Giriş / Önce ({pair.BeforeCapturedAtLocal:dd.MM HH:mm})"
                    : "Giriş / Önce";
                string afterCap = pair.AfterCapturedAtLocal.HasValue
                    ? $"Teslim / Sonra ({pair.AfterCapturedAtLocal:dd.MM HH:mm})"
                    : "Teslim / Sonra";

                CompareFallbackBanner.Visibility = Visibility.Collapsed;
                CompareWebView.Visibility = Visibility.Visible;
                await CompareWebView.CoreWebView2.ExecuteScriptAsync(
                    $"window.setImages({JsonSerializer.Serialize(beforeUrl)}, {JsonSerializer.Serialize(afterUrl)}, {JsonSerializer.Serialize(beforeCap)}, {JsonSerializer.Serialize(afterCap)});");
            }
            catch (Exception ex)
            {
                CompareFallbackText.Text = $"Karşılaştırma bileşeni başlatılamadı (WebView2 çalışma zamanı gerekli): {ex.Message}";
                CompareFallbackBanner.Visibility = Visibility.Visible;
                CompareWebView.Visibility = Visibility.Collapsed;
            }
        }

        private static string ToVirtualMediaUrl(string portableRoot, string? fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath)) return string.Empty;
            var rel = Path.GetRelativePath(portableRoot, Path.GetFullPath(fullPath)).Replace('\\', '/');
            return $"https://repairmedia.local/{rel}";
        }

        private static string ResolveCompareThemeName()
        {
            var current = ThemeService.CurrentThemeName ?? string.Empty;
            if (current.Contains("Dark", StringComparison.OrdinalIgnoreCase)) return "dark";
            if (current.Contains("Glass", StringComparison.OrdinalIgnoreCase)) return "glass";
            return "light";
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
                    return;

                if (DataContext is RepairListViewModel { IsJobSelected: true } vm)
                {
                    e.Handled = true;
                    vm.PasteClipboardEvidenceAsync().SafeFireAndForget("RepairListView.PasteClipboardEvidence");
                }
            }
        }
    }
}
