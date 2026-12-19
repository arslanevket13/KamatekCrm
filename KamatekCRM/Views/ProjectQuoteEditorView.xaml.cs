using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using KamatekCrm.Helpers;
using KamatekCrm.Shared.Models;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class ProjectQuoteEditorView : UserControl
    {
        public ProjectQuoteEditorView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
                return;

            if (DataContext is not ProjectQuoteEditorViewModel vm)
                return;

            try
            {
                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img is not null)
                    {
                        using var ms = new MemoryStream();
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(img));
                        encoder.Save(ms);
                        var fileName = $"Teklif_Kroki_{DateTime.UtcNow:yyyyMMdd_HHmmss}.png";
                        vm.PasteSketchOrSignedDocumentAsync(ms.ToArray(), fileName)
                            .SafeFireAndForget("ProjectQuoteEditorView.PasteClipboardImage");
                        e.Handled = true;
                        return;
                    }
                }

                // Metin kutusu odaktayken metin/dosya yapıştırmasına kesinlikle dokunma
                if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
                    return;

                if (Clipboard.ContainsFileDropList())
                {
                    var files = Clipboard.GetFileDropList();
                    if (files is not null && files.Count > 0)
                    {
                        foreach (string? path in files)
                        {
                            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
                            {
                                var bytes = File.ReadAllBytes(path);
                                vm.PasteSketchOrSignedDocumentAsync(bytes, Path.GetFileName(path))
                                    .SafeFireAndForget("ProjectQuoteEditorView.PasteClipboardFile");
                            }
                        }
                        e.Handled = true;
                    }
                }
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "Proje teklifi Ctrl+V pano işleme sırasında hata.");
            }
        }

        private void TreeView_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (DataContext is ProjectQuoteEditorViewModel viewModel && e.NewValue is ScopeNode selectedNode)
            {
                viewModel.SelectedNode = selectedNode;
            }
        }
    }
}
