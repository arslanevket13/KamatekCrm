using System;
using System.Windows;
using System.Windows.Interop;
using KamatekCrm.ViewModels;

namespace KamatekCrm.Views
{
    public partial class WorkCategoryManagerWindow : Window
    {
        private readonly WorkCategoryManagerViewModel _viewModel;
        private bool _isClosed;

        public WorkCategoryManagerWindow(WorkCategoryManagerViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = viewModel;
            _viewModel.RequestClose += OnRequestClose;
            Closed += OnWindowClosed;
        }

        private void OnRequestClose()
        {
            if (_isClosed || !IsLoaded)
            {
                return;
            }

            if (ComponentDispatcher.IsThreadModal)
            {
                try
                {
                    DialogResult = _viewModel.HasChanges;
                    return;
                }
                catch (InvalidOperationException)
                {
                    // Pencere modal değilse veya zaten kapanıyorsa Close() ile devam et.
                }
            }

            Close();
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _isClosed = true;
            _viewModel.RequestClose -= OnRequestClose;
            Closed -= OnWindowClosed;
        }
    }
}
