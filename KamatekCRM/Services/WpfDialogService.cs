using System.Linq;
using System.Windows;
using Microsoft.Win32;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.Services
{
    public class WpfDialogService : IDialogService
    {
        private static Window? GetActiveOwnerWindow()
        {
            return Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
                ?? Application.Current?.MainWindow;
        }

        public Task ShowMessageAsync(string message, string title = "Bilgi")
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                if (owner != null)
                    MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Information);
                else
                    MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information);
            });
            return Task.CompletedTask;
        }

        public Task ShowWarningAsync(string message, string title = "Uyarı")
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                if (owner != null)
                    MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
                else
                    MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            });
            return Task.CompletedTask;
        }

        public Task ShowErrorAsync(string message, string title = "Hata")
        {
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                if (owner != null)
                    MessageBox.Show(owner, message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                else
                    MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Error);
            });
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmationAsync(string message, string title = "Onay")
        {
            bool result = false;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                var dialogResult = owner != null
                    ? MessageBox.Show(owner, message, title, MessageBoxButton.YesNo, MessageBoxImage.Question)
                    : MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                result = dialogResult == MessageBoxResult.Yes;
            });
            return Task.FromResult(result);
        }

        public Task<string?> ShowInputAsync(string message, string title = "Bilgi Girişi", string? defaultValue = null)
        {
            string? result = null;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var value = Microsoft.VisualBasic.Interaction.InputBox(
                    message,
                    title,
                    defaultValue ?? string.Empty);
                result = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            });
            return Task.FromResult(result);
        }

        public Task<string?> ShowOpenFileDialogAsync(string title = "Dosya Seç", string filter = "Tüm Dosyalar (*.*)|*.*")
        {
            string? filePath = null;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                var dialog = new OpenFileDialog
                {
                    Title = title,
                    Filter = filter
                };
                if ((owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true)
                {
                    filePath = dialog.FileName;
                }
            });
            return Task.FromResult(filePath);
        }

        public Task<IReadOnlyList<string>> ShowOpenFilesDialogAsync(string title = "Dosya Seç", string filter = "Tüm Dosyalar (*.*)|*.*")
        {
            IReadOnlyList<string> filePaths = Array.Empty<string>();
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                var dialog = new OpenFileDialog
                {
                    Title = title,
                    Filter = filter,
                    Multiselect = true
                };
                if ((owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true)
                {
                    filePaths = dialog.FileNames;
                }
            });
            return Task.FromResult(filePaths);
        }

        public Task<string?> ShowSaveFileDialogAsync(string title = "Dosya Kaydet", string filter = "Tüm Dosyalar (*.*)|*.*", string? defaultFileName = null)
        {
            string? filePath = null;
            Application.Current?.Dispatcher.Invoke(() =>
            {
                var owner = GetActiveOwnerWindow();
                var dialog = new SaveFileDialog
                {
                    Title = title,
                    Filter = filter,
                    FileName = defaultFileName ?? string.Empty
                };
                if ((owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true)
                {
                    filePath = dialog.FileName;
                }
            });
            return Task.FromResult(filePath);
        }

        /// <summary>
        /// Yardımcı modül pencerelerini aktif sahip pencereye bağlayarak merkezi olarak açar (G08 uyumlu).
        /// </summary>
        public static bool? ShowModalWindow(Window window)
        {
            if (window == null) return null;

            bool? result = null;
            void Open()
            {
                if (window.Owner == null)
                {
                    var owner = GetActiveOwnerWindow();
                    if (owner != null && !ReferenceEquals(owner, window))
                        window.Owner = owner;
                }
                result = window.ShowDialog();
            }

            if (Application.Current?.Dispatcher != null && !Application.Current.Dispatcher.CheckAccess())
            {
                Application.Current.Dispatcher.Invoke(Open);
            }
            else
            {
                Open();
            }

            return result;
        }
    }
}
