using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class ManagerAgendaView : UserControl
    {
        public ManagerAgendaView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        public ManagerAgendaView(ManagerAgendaViewModel viewModel)
        {
            InitializeComponent();
            DataContext = viewModel;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (DataContext is not ManagerAgendaViewModel vm) return;

            var isCtrl = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control;
            var isAlt = (Keyboard.Modifiers & ModifierKeys.Alt) == ModifierKeys.Alt;
            var isInputFocused = Keyboard.FocusedElement is TextBoxBase or ComboBox or ComboBoxItem;

            if (isCtrl && e.Key == Key.R)
            {
                if (vm.LoadAgendaCommand.CanExecute(null))
                    vm.LoadAgendaCommand.Execute(null);
                e.Handled = true;
            }
            else if (isCtrl && e.Key == Key.Enter)
            {
                if (vm.SendManagerInstructionCommand.CanExecute(null))
                {
                    vm.SendManagerInstructionCommand.Execute(null);
                    e.Handled = true;
                }
            }
            else if (e.Key == Key.Down && (!isInputFocused || isAlt))
            {
                vm.SelectNextAgendaItem();
                e.Handled = true;
            }
            else if (e.Key == Key.Up && (!isInputFocused || isAlt))
            {
                vm.SelectPreviousAgendaItem();
                e.Handled = true;
            }
        }
    }
}
