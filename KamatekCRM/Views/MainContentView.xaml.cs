using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace KamatekCrm.Views
{
    /// <summary>
    /// MainContentView.xaml code-behind
    /// </summary>
    public partial class MainContentView : UserControl
    {
        public MainContentView()
        {
            InitializeComponent();
            PreviewKeyDown += OnPreviewKeyDown;
        }

        /// <summary>
        /// Ctrl+F: aktif görünüm CustomersView ise yerel arama kutusuna, aksi hâlde global arama kutusuna odaklanır.
        /// (Ctrl+K hızlı ekleme, Ctrl+B kenar çubuğu, Ctrl+D tema kısayolları korunur.)
        /// </summary>
        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                var activeCustomersView = FindVisibleDescendant<CustomersView>(this);
                if (activeCustomersView != null)
                {
                    activeCustomersView.FocusSearchBox();
                    e.Handled = true;
                    return;
                }

                GlobalSearchBox.Focus();
                Keyboard.Focus(GlobalSearchBox);
                e.Handled = true;
            }
        }

        private static T? FindVisibleDescendant<T>(DependencyObject root) where T : FrameworkElement
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match && match.IsVisible)
                    return match;

                var nested = FindVisibleDescendant<T>(child);
                if (nested != null)
                    return nested;
            }

            return null;
        }
    }
}
