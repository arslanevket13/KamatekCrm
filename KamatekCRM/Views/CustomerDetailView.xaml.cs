using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// Interaction logic for CustomerDetailView.xaml
    /// </summary>
    public partial class CustomerDetailView : UserControl
    {
        public CustomerDetailView()
        {
            InitializeComponent();
        }

        private CustomerDocumentsViewModel? GetDocumentsVm() =>
            (DataContext as CustomerDetailViewModel)?.DocumentsTab;

        private CustomerNotesViewModel? GetNotesVm() =>
            (DataContext as CustomerDetailViewModel)?.NotesTab;

        private void FinanceTab_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not CustomerDetailViewModel vm) return;

            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            if (ctrl && e.Key == Key.V && Clipboard.ContainsImage() && vm.FinanceDrawer is { IsOpen: true } drawer)
            {
                // Metin yapıştırmayı bozmadan yalnızca panoda görsel varsa dekontu DMS'e ekle
                e.Handled = true;
                drawer.PasteReceiptImageFromClipboardAsync().SafeFireAndForget("CustomerDetailView.FinanceCtrlV");
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (vm.IsStornoPopoverOpen)
                {
                    vm.CancelStornoPopoverCommand.Execute(null);
                    e.Handled = true;
                }
                else if (vm.IsPromiseToPayOpen)
                {
                    vm.TogglePromiseToPayCommand.Execute(null);
                    e.Handled = true;
                }
                else if (vm.FinanceDrawer is { IsOpen: true } openDrawer)
                {
                    openDrawer.CloseDrawerCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }

        private void NotesTab_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            var vm = GetNotesVm();
            if (vm is null) return;

            var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;

            if (ctrl && e.Key == Key.Enter)
            {
                if (vm.SaveNewNoteCommand.CanExecute(null))
                {
                    e.Handled = true;
                    vm.SaveNewNoteCommand.Execute(null);
                }
                return;
            }

            if (ctrl && e.Key == Key.V && Clipboard.ContainsImage())
            {
                // Metin yapıştırmayı bozmadan yalnızca panoda görsel varsa DMS'e ekle
                e.Handled = true;
                vm.PasteImageFromClipboardAsync().SafeFireAndForget("CustomerDetailView.NotesCtrlV");
                return;
            }

            if (e.Key == Key.Escape)
            {
                foreach (var note in vm.Notes)
                {
                    if (note.IsEditing)
                    {
                        note.CancelEdit();
                        e.Handled = true;
                    }
                }
            }
        }

        private void DocumentsDropZone_DragEnter(object sender, DragEventArgs e)
        {
            var vm = GetDocumentsVm();
            if (vm is null) return;

            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
                vm.IsDragOver = true;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void DocumentsDropZone_DragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Copy;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void DocumentsDropZone_DragLeave(object sender, DragEventArgs e)
        {
            var vm = GetDocumentsVm();
            if (vm is not null)
                vm.IsDragOver = false;
        }

        private void DocumentsDropZone_Drop(object sender, DragEventArgs e)
        {
            var vm = GetDocumentsVm();
            if (vm is null) return;

            vm.IsDragOver = false;
            if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
                e.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Length > 0)
            {
                vm.HandleDroppedFilesAsync(files).SafeFireAndForget("CustomerDetailView.DropFiles");
                e.Handled = true;
            }
        }

        private void DocumentsTab_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.V || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
                return;

            // GUARD: Odak bir metin giriş alanındaysa (TextBox, PasswordBox, ComboBox metin kutusu) normal yapıştırmayı bozma
            if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
                return;

            var vm = GetDocumentsVm();
            if (vm is null)
                return;

            vm.PasteFromClipboardAsync().SafeFireAndForget("CustomerDetailView.CtrlVPaste");
            e.Handled = true;
        }

        private void DocumentsWorkbenchGrid_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            // 1366x768 ve dar ekranlarda sağ önizleme panelini temiz şekilde daralt
            if (DocumentsPreviewColumn is null || DocumentsPreviewPanel is null)
                return;

            if (e.NewSize.Width < 1040)
            {
                DocumentsPreviewPanel.Visibility = Visibility.Collapsed;
                DocumentsPreviewColumn.Width = new GridLength(0);
            }
            else
            {
                DocumentsPreviewPanel.Visibility = Visibility.Visible;
                DocumentsPreviewColumn.Width = new GridLength(310);
            }
        }
    }
}
