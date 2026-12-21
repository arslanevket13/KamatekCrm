using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.Views
{
    public partial class PurchasingView : UserControl
    {
        public PurchasingView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
            PurchasingExplainDrawer.CloseRequested += (_, _) => PurchasingExplainDrawer.Visibility = Visibility.Collapsed;
        }

        private void OnExplainWhyClick(object sender, RoutedEventArgs e)
        {
            var explainService = App.ServiceProvider?.GetService<IExplainWhyService>();
            if (explainService == null) return;

            var vm = DataContext as PurchasingViewModel;
            var steps = new[]
            {
                new ExplainWhyFormulaStep("Kilit Eşiği", "|Yeni Fiyat - Mevcut Alış| / Mevcut Alış", "> %15 Manuel Onay"),
                new ExplainWhyFormulaStep("Aktif Taslak Sayısı", "Downloads\\KamatekInbox bekleyenler", $"{vm?.InboxPendingCount ?? 0} dosya")
            };

            var entityId = vm?.SelectedSupplier?.Id.ToString() ?? string.Empty;
            PurchasingExplainDrawer.Visibility = Visibility.Visible;
            PurchasingExplainDrawer.LoadAsync(explainService, "Satın Alma — Fiyat Koruması", "PurchaseOrder", entityId, steps)
                .SafeFireAndForget("PurchasingView.ExplainWhy");
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                // Yalnızca panoda görsel varsa yakala; normal metin yapıştırmayı ASLA bozma
                if (Clipboard.ContainsImage() && DataContext is PurchasingViewModel vm && vm.IsPartialReceiptOpen)
                {
                    var image = Clipboard.GetImage();
                    if (image != null)
                    {
                        using var ms = new MemoryStream();
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(image));
                        encoder.Save(ms);
                        vm.AttachWaybillImageBytesAsync(ms.ToArray()).SafeFireAndForget("PurchasingView.CtrlVWaybill");
                        e.Handled = true;
                    }
                }
            }
        }
    }
}
