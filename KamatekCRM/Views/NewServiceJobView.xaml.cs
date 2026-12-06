using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class NewServiceJobView : UserControl
    {
        public NewServiceJobView()
        {
            InitializeComponent();

            AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(OnUserTextChanged), true);
            AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(OnUserSelectionChanged), true);
            AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnUserToggled), true);
            AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnUserToggled), true);
        }

        private void MarkDirtyIfWrapper()
        {
            if (Tag is NewServiceJobTabViewModel wrapper && !wrapper.IsSaved)
            {
                wrapper.IsDirty = true;
            }
        }

        private void OnUserTextChanged(object sender, TextChangedEventArgs e)
        {
            if (e.OriginalSource is TextBox tb && tb.IsKeyboardFocusWithin)
            {
                MarkDirtyIfWrapper();
            }
        }

        private void OnUserSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource is UIElement el && el.IsKeyboardFocusWithin)
            {
                MarkDirtyIfWrapper();
            }
        }

        private void OnUserToggled(object sender, RoutedEventArgs e)
        {
            if (e.OriginalSource is UIElement el && el.IsKeyboardFocusWithin)
            {
                MarkDirtyIfWrapper();
            }
        }

        private void PopOutToWindow_Click(object sender, RoutedEventArgs e)
        {
            if (DataContext is not ServiceJobViewModel vm) return;
            var window = new NewServiceJobWindow(vm)
            {
                Owner = null,
                Topmost = false,
                ShowInTaskbar = true
            };
            Services.WorkstationWindowRegistry.Register($"NewServiceJob:{System.Guid.NewGuid():N}", window);
            window.Show();

            if (Tag is NewServiceJobTabViewModel wrapper)
            {
                wrapper.IsSaved = true;
                wrapper.RequestCloseTab?.Invoke();
            }
        }
    }
}
