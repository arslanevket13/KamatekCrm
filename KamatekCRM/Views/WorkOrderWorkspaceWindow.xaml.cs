using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using KamatekCrm.Helpers;
using KamatekCrm.Services;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    /// <summary>
    /// İş Emri Çalışma Alanı: 3 kolonlu satır içi kokpit (Sol Süreç Adımları | Orta Satır İçi Editör | Sağ Akıllı Asistan).
    /// Non-modal bağımsız iş istasyonu penceresi olarak çoklu monitörde çalışır.
    /// </summary>
    public partial class WorkOrderWorkspaceWindow : Window
    {
        private readonly WorkOrderWorkspaceViewModel _viewModel;
        private readonly Action<WorkstationDataChangedEvent> _onDataChanged;
        private bool _isCloseConfirmed;
        private bool _isClosePromptOpen;

        public WorkOrderWorkspaceWindow(WorkOrderWorkspaceViewModel viewModel)
        {
            InitializeComponent();
            WindowControlHelper.SetupWindowControls(this);

            _viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
            _viewModel.OwnerWindow = this;
            DataContext = _viewModel;

            _viewModel.RequestClose += OnCloseRequested;
            _viewModel.RequestBrowsePhotos += OnRequestBrowsePhotos;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;

            SendToScreenButton.Visibility = MonitorHelper.HasMultipleMonitors
                ? Visibility.Visible
                : Visibility.Collapsed;
            WindowPlacementService.Attach(this, "WorkOrderWorkspace");

            _onDataChanged = evt =>
            {
                if (evt.Scope is "ServiceJob" or "Quote" or "CustomerLedger")
                {
                    Dispatcher.InvokeAsync(async () =>
                    {
                        try { await _viewModel.InitializeAsync(); }
                        catch (Exception ex) { Serilog.Log.Debug(ex, "Çalışma alanı canlı senkron yenilemesi atlandı."); }
                    });
                }
            };
            EventAggregator.Instance.Subscribe(_onDataChanged);
        }

        private void SendToScreenButton_Click(object sender, RoutedEventArgs e)
        {
            MonitorHelper.SendToNextMonitor(this, maximize: true);
        }

        private IReadOnlyList<string>? OnRequestBrowsePhotos()
        {
            var dlg = new OpenFileDialog
            {
                Title = "Keşif Fotoğrafı / Belge Seç",
                Filter = "Görseller ve Belgeler|*.jpg;*.jpeg;*.png;*.webp;*.pdf|Tüm Dosyalar|*.*",
                Multiselect = true
            };
            return dlg.ShowDialog(this) == true ? dlg.FileNames : null;
        }

        private void OnPhotoAreaDrop(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            {
                _viewModel.AddDroppedPhotoPaths(files.Where(f => !string.IsNullOrWhiteSpace(f)));
            }
        }

        private bool _isClosed;

        private void OnCloseRequested()
        {
            if (_isClosed)
            {
                return;
            }

            _isCloseConfirmed = true;
            CloseWindowSafely(dialogResult: false);
        }

        private void CloseWindowSafely(bool dialogResult)
        {
            _ = Dispatcher.BeginInvoke(new Action(() =>
            {
                if (_isClosed || !IsLoaded)
                {
                    return;
                }

                if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
                {
                    try
                    {
                        DialogResult = dialogResult;
                        return;
                    }
                    catch (InvalidOperationException)
                    {
                        // Pencere modal değilse veya kapanış aşamasındaysa Close() ile devam et.
                    }
                }

                Close();
            }));
        }

        private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            System.Windows.Input.Keyboard.ClearFocus();

            if (_isCloseConfirmed || _isClosed || !_viewModel.IsDirty)
            {
                return;
            }

            e.Cancel = true;
            if (_isClosePromptOpen)
            {
                return;
            }

            _isClosePromptOpen = true;
            _ = Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var dialogService = App.ServiceProvider?.GetService(typeof(KamatekCrm.Shared.Services.IDialogService))
                        as KamatekCrm.Shared.Services.IDialogService;
                    bool confirm = dialogService == null || await dialogService.ShowConfirmationAsync(
                        "İş emri çalışma alanında kaydedilmemiş değişiklikler var. Pencereyi kapatmak istiyor musunuz?",
                        "Kaydedilmemiş Değişiklikler");
                    if (confirm)
                    {
                        _isCloseConfirmed = true;
                        CloseWindowSafely(dialogResult: false);
                    }
                }
                catch (Exception ex)
                {
                    Serilog.Log.Error(ex, "WorkOrderWorkspaceWindow kapatma onayı hatası.");
                }
                finally
                {
                    _isClosePromptOpen = false;
                }
            });
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            EventAggregator.Instance.Unsubscribe(_onDataChanged);
            EventAggregator.Instance.Publish(new WorkstationDataChangedEvent("ServiceJob"));
            _viewModel.RequestClose -= OnCloseRequested;
            _viewModel.RequestBrowsePhotos -= OnRequestBrowsePhotos;
            Closing -= OnWindowClosing;
            Closed -= OnWindowClosed;
        }
    }
}
