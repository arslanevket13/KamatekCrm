using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using KamatekCrm.Helpers;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// RepairListView.xaml için etkileşim mantığı (Ctrl+V kanıt yapıştırma destekli).
    /// </summary>
    public partial class RepairListView : UserControl
    {
        public RepairListView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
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
