using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class SuppliersView : UserControl
    {
        public SuppliersView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
                return;

            if (DataContext is not SuppliersViewModel vm)
                return;

            // 1) Panoda görsel varsa metin yapıştırmayı etkilemeden doğrudan DMS'ye kaydet
            if (Clipboard.ContainsImage())
            {
                var image = Clipboard.GetImage();
                if (image != null)
                {
                    using var ms = new MemoryStream();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    encoder.Save(ms);
                    var fileName = $"belge-{DateTime.UtcNow:yyyyMMdd-HHmmss}.png";
                    vm.PasteDocumentBytesAsync(fileName, ms.ToArray(), "image/png").SafeFireAndForget("SuppliersView.CtrlVImage");
                    e.Handled = true;
                }
                return;
            }

            // 2) Odak bir metin/parola kutusu içinde DEĞİLSE panodaki dosyaları yükle
            if (e.OriginalSource is not TextBoxBase && e.OriginalSource is not PasswordBox && Clipboard.ContainsFileDropList())
            {
                var files = Clipboard.GetFileDropList();
                if (files != null && files.Count > 0)
                {
                    foreach (string? path in files)
                    {
                        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                        {
                            var bytes = File.ReadAllBytes(path);
                            vm.PasteDocumentBytesAsync(Path.GetFileName(path), bytes, "application/octet-stream")
                              .SafeFireAndForget("SuppliersView.CtrlVFile");
                        }
                    }
                    e.Handled = true;
                }
            }
        }
    }
}
