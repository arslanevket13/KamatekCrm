using System.Windows.Controls;
using System.Windows.Input;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class CustomerInteractionsView : UserControl
    {
        public CustomerInteractionsView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
            Unloaded += OnViewUnloaded;
        }

        public CustomerInteractionsView(CustomerInteractionsViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            PreviewKeyDown += OnPreviewKeyDown;
            Unloaded += OnViewUnloaded;
        }

        private void OnViewUnloaded(object sender, System.Windows.RoutedEventArgs e)
        {
            PreviewKeyDown -= OnPreviewKeyDown;
            Unloaded -= OnViewUnloaded;
        }

        private void PopOutButton_Click(object sender, System.Windows.RoutedEventArgs e)
        {
            Services.WorkstationWindowRegistry.PopOutModule(
                "CustomerInteractions",
                "İletişim & Talepler",
                () => new CustomerInteractionsView { DataContext = DataContext });
        }

        private void OnAttachmentDropZoneDragOver(object sender, System.Windows.DragEventArgs e)
        {
            if (e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop))
                e.Effects = System.Windows.DragDropEffects.Copy;
            else
                e.Effects = System.Windows.DragDropEffects.None;
            e.Handled = true;
        }

        private void OnAttachmentDropZoneDrop(object sender, System.Windows.DragEventArgs e)
        {
            if (DataContext is not CustomerInteractionsViewModel vm) return;
            if (!e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop)) return;
            if (e.Data.GetData(System.Windows.DataFormats.FileDrop) is not string[] files || files.Length == 0) return;

            foreach (var file in files)
            {
                if (!string.IsNullOrWhiteSpace(file) && vm.AddAttachmentFromFileCommand.CanExecute(file))
                {
                    vm.AddAttachmentFromFileCommand.Execute(file);
                }
            }
            e.Handled = true;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not CustomerInteractionsViewModel vm) return;

            var isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            var isAlt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
            var isInputFocused = Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase
                or ComboBox
                or ComboBoxItem;

            if (isCtrl && e.Key == Key.N)
            {
                if (vm.OpenComposerModeCommand.CanExecute(null))
                    vm.OpenComposerModeCommand.Execute(null);
                Dispatcher.BeginInvoke(() =>
                {
                    ComposerPhoneBox?.Focus();
                    ComposerPhoneBox?.SelectAll();
                });
                e.Handled = true;
            }
            else if (isCtrl && e.Key == Key.F)
            {
                QueueSearchBox?.Focus();
                QueueSearchBox?.SelectAll();
                e.Handled = true;
            }
            else if (isCtrl && e.Key == Key.R)
            {
                if (vm.LoadInteractionsCommand.CanExecute(null))
                    vm.LoadInteractionsCommand.Execute(null);
                e.Handled = true;
            }
            else if (isCtrl && e.Key == Key.Enter)
            {
                if (vm.IsComposerMode)
                {
                    if (vm.SaveComposerRequestCommand.CanExecute(null))
                    {
                        vm.SaveComposerRequestCommand.Execute(null);
                        e.Handled = true;
                    }
                }
                else if (vm.HasSelectedInteraction && vm.AddThreadEntryCommand.CanExecute(null))
                {
                    vm.AddThreadEntryCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Escape)
            {
                if (vm.IsConvertMenuOpen) { vm.IsConvertMenuOpen = false; e.Handled = true; }
                else if (vm.IsOutcomePopoverOpen) { vm.IsOutcomePopoverOpen = false; e.Handled = true; }
                else if (vm.IsSnoozePopoverOpen) { vm.IsSnoozePopoverOpen = false; e.Handled = true; }
                else if (vm.IsEscalationPopoverOpen) { vm.IsEscalationPopoverOpen = false; e.Handled = true; }
                else if (vm.IsClosurePopoverOpen) { vm.IsClosurePopoverOpen = false; e.Handled = true; }
                else if (vm.IsDrawerOpen) { vm.CloseDrawer(); e.Handled = true; }
            }
            else if ((e.Key == Key.Down && (!isInputFocused || isAlt)) && !vm.IsDrawerOpen)
            {
                vm.SelectNextInteraction();
                e.Handled = true;
            }
            else if ((e.Key == Key.Up && (!isInputFocused || isAlt)) && !vm.IsDrawerOpen)
            {
                vm.SelectPreviousInteraction();
                e.Handled = true;
            }
        }
    }
}
