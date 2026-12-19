using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class PurchasingView : UserControl
    {
        public PurchasingView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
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
