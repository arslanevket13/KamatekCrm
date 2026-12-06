using System;
using System.Windows;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using Wpf.Ui.Controls;

namespace KamatekCrm.Views
{
    public partial class DetachedModuleWindow : Window
    {
        public DetachedModuleWindow(string title, string placementKey, FrameworkElement content)
        {
            InitializeComponent();
            Title = $"{title} — Kamatek CRM";
            ModuleHeaderTitle.Text = title;
            ModuleContentHost.Content = content;

            SendToScreenButton.Visibility = MonitorHelper.HasMultipleMonitors
                ? Visibility.Visible
                : Visibility.Collapsed;

            WindowChromeFixHelper.Attach(this);
            WindowPlacementService.Attach(this, placementKey);

            StateChanged += DetachedModuleWindow_StateChanged;
            UpdateMaximizeRestoreVisual();
        }

        private void ReturnToMainButton_Click(object sender, RoutedEventArgs e)
        {
            // Kapatma, WorkspaceTabEngine tarafından sekmeyi ana pencereye geri bağlar.
            Close();
        }

        private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void MaximizeRestoreButton_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;

            UpdateMaximizeRestoreVisual();
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e)
        {
            MonitorHelper.SendToNextMonitor(this, maximize: true);
        }

        private void DetachedModuleWindow_StateChanged(object? sender, EventArgs e)
        {
            UpdateMaximizeRestoreVisual();
        }

        private void UpdateMaximizeRestoreVisual()
        {
            if (MaximizeRestoreButton is null || MaximizeRestoreIcon is null) return;

            var isMaximized = WindowState == WindowState.Maximized;
            MaximizeRestoreIcon.Symbol = isMaximized
                ? SymbolRegular.SquareMultiple16
                : SymbolRegular.Square12;
            MaximizeRestoreButton.ToolTip = isMaximized ? "Geri Yükle" : "Ekranı Kapla";
        }
    }
}
