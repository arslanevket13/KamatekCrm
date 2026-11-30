using System;
using System.Windows;
using KamatekCrm.Helpers;
using KamatekCrm.Services;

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

            WindowPlacementService.Attach(this, placementKey);
        }

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e)
        {
            MonitorHelper.SendToNextMonitor(this, maximize: true);
        }
    }
}
