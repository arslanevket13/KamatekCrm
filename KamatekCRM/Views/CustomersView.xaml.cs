using System.Windows.Controls;
using System.Windows.Input;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// Interaction logic for CustomersView.xaml
    /// </summary>
    public partial class CustomersView : UserControl
    {
        public CustomersView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        public void FocusSearchBox()
        {
            CustomerSearchBox.Focus();
            Keyboard.Focus(CustomerSearchBox);
            CustomerSearchBox.SelectAll();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                FocusSearchBox();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None &&
                DataContext is CustomersViewModel vm)
            {
                if (CustomerSearchBox.IsKeyboardFocusWithin && !string.IsNullOrEmpty(vm.SearchText))
                {
                    vm.SearchText = string.Empty;
                    e.Handled = true;
                }
                else if (vm.IsInspectorOpen)
                {
                    vm.IsInspectorOpen = false;
                    e.Handled = true;
                }
                else if (!string.IsNullOrEmpty(vm.SearchText))
                {
                    vm.SearchText = string.Empty;
                    e.Handled = true;
                }
            }
        }
    }
}
