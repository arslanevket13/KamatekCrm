using System.Windows;
using System.Windows.Input;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;
using KamatekCrm.Views;
using Wpf.Ui.Controls;

namespace KamatekCrm
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : FluentWindow
    {
        private readonly NavigationService _navigationService;

        public MainWindow(NavigationService navigationService, ToastViewModel toastViewModel, LoadingViewModel loadingViewModel)
        {
            InitializeComponent();
            _navigationService = navigationService;

            // DataContext olarak NavigationService'i kullan (DI'dan gelen instance)
            DataContext = navigationService;
            
            // Toast ViewModel'i bağla
            ToastControl.DataContext = toastViewModel;
            
            // Loading ViewModel'i bağla
            LoadingControl.DataContext = loadingViewModel;

            // Pencere seviyesi global kısayollar (F2 / F3 / F4 / Ctrl+K)
            PreviewKeyDown += MainWindow_PreviewKeyDown;

            // Çoklu monitör konum kaydetme / geri yükleme + Diğer Ekrana Gönder butonu
            WindowPlacementService.Attach(this, "MainWindow");
            SendToScreenButton.Visibility = KamatekCrm.Helpers.MonitorHelper.HasMultipleMonitors
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e)
        {
            KamatekCrm.Helpers.MonitorHelper.SendToNextMonitor(this, maximize: true);
        }

        private void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (_navigationService.CurrentView is not MainViewModel mainVm) return;

            if (e.Key == Key.F2 && Keyboard.Modifiers == ModifierKeys.None)
            {
                mainVm.QuickNewInteractionCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.F3 && Keyboard.Modifiers == ModifierKeys.None)
            {
                mainVm.QuickNewServiceJobCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.F4 && Keyboard.Modifiers == ModifierKeys.None)
            {
                mainVm.QuickNewProjectQuoteCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control)
            {
                var contentView = FindVisualChild<MainContentView>(this);
                var searchBox = contentView?.FindName("GlobalSearchTextBox") as UIElement;
                if (searchBox is not null)
                {
                    searchBox.Focus();
                    e.Handled = true;
                }
            }
        }

        private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
        {
            int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T typed) return typed;
                var nested = FindVisualChild<T>(child);
                if (nested is not null) return nested;
            }
            return null;
        }
    }
}
