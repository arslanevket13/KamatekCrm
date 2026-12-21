using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using CommunityToolkit.Mvvm.Input;
using KamatekCrm.Services;
using Microsoft.Extensions.DependencyInjection;

namespace KamatekCrm.ViewModels
{
    /// <summary>
    /// PurchasingViewModel gelen kutusu (InboxDropZone) taslak kuyruğu ve kontrol paneli.
    /// DB'ye otomatik yazım YOK; taslak yalnızca kullanıcı onayıyla forma aktarılır.
    /// </summary>
    // @anchor: purchasing-inbox-dropzone-h1b
    public partial class PurchasingViewModel
    {
        private IInboxDropZoneService? _inboxService;
        private bool _inboxSubscribed;
        private bool _isInboxDrawerOpen;
        private bool _isInboxWatching;
        private InboxDraftItem? _selectedInboxDraft;
        private int _inboxPendingCount;
        private string _inboxStatusBanner = string.Empty;

        private ICommand? _toggleInboxDrawerCommand;
        private ICommand? _toggleInboxWatchCommand;
        private ICommand? _applyInboxDraftCommand;
        private ICommand? _ignoreInboxDraftCommand;

        public ObservableCollection<InboxDraftItem> InboxDrafts { get; } = new();

        public bool IsInboxDrawerOpen
        {
            get => _isInboxDrawerOpen;
            set => SetProperty(ref _isInboxDrawerOpen, value);
        }

        public bool IsInboxWatching
        {
            get => _isInboxWatching;
            set => SetProperty(ref _isInboxWatching, value);
        }

        public int InboxPendingCount
        {
            get => _inboxPendingCount;
            set => SetProperty(ref _inboxPendingCount, value);
        }

        public string InboxStatusBanner
        {
            get => _inboxStatusBanner;
            set
            {
                if (SetProperty(ref _inboxStatusBanner, value))
                    OnPropertyChanged(nameof(HasInboxStatusBanner));
            }
        }

        public bool HasInboxStatusBanner => !string.IsNullOrWhiteSpace(_inboxStatusBanner);

        public InboxDraftItem? SelectedInboxDraft
        {
            get => _selectedInboxDraft;
            set => SetProperty(ref _selectedInboxDraft, value);
        }

        public ICommand ToggleInboxDrawerCommand =>
            _toggleInboxDrawerCommand ??= new RelayCommand(() =>
            {
                EnsureInboxService();
                RefreshInboxDrafts();
                IsInboxDrawerOpen = !IsInboxDrawerOpen;
            });

        public ICommand ToggleInboxWatchCommand =>
            _toggleInboxWatchCommand ??= new RelayCommand(ToggleInboxWatch);

        public ICommand ApplyInboxDraftCommand =>
            _applyInboxDraftCommand ??= new RelayCommand(ApplySelectedInboxDraft);

        public ICommand IgnoreInboxDraftCommand =>
            _ignoreInboxDraftCommand ??= new RelayCommand(IgnoreSelectedInboxDraft);

        private IInboxDropZoneService? EnsureInboxService()
        {
            if (_inboxService == null)
            {
                _inboxService = App.ServiceProvider?.GetService<IInboxDropZoneService>();
            }

            if (_inboxService != null && !_inboxSubscribed)
            {
                _inboxSubscribed = true;
                _inboxService.DraftsChanged += OnInboxDraftsChanged;
                IsInboxWatching = _inboxService.IsWatching;
            }

            return _inboxService;
        }

        private void OnInboxDraftsChanged(object? sender, EventArgs e)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.CheckAccess())
            {
                RefreshInboxDrafts();
            }
            else
            {
                dispatcher.BeginInvoke(RefreshInboxDrafts);
            }
        }

        private void RefreshInboxDrafts()
        {
            var service = _inboxService;
            if (service == null) return;

            var previousId = SelectedInboxDraft?.Id;
            InboxDrafts.Clear();
            foreach (var item in service.PendingDrafts)
            {
                InboxDrafts.Add(item);
            }

            InboxPendingCount = InboxDrafts.Count;
            IsInboxWatching = service.IsWatching;

            if (previousId.HasValue)
            {
                SelectedInboxDraft = InboxDrafts.FirstOrDefault(d => d.Id == previousId.Value) ?? InboxDrafts.FirstOrDefault();
            }
            else
            {
                SelectedInboxDraft = InboxDrafts.FirstOrDefault();
            }
        }

        private void ToggleInboxWatch()
        {
            var service = EnsureInboxService();
            if (service == null)
            {
                InboxStatusBanner = "Gelen kutusu servisi başlatılamadı.";
                return;
            }

            if (service.IsWatching)
            {
                service.Stop();
                IsInboxWatching = false;
                InboxStatusBanner = "Klasör izleme durduruldu.";
            }
            else
            {
                var ok = service.Start();
                IsInboxWatching = ok;
                InboxStatusBanner = ok
                    ? $"İzleniyor: {service.WatchFolder}"
                    : $"Klasör açılamadı: {service.WatchFolder}";
            }
        }

        private void ApplySelectedInboxDraft()
        {
            var service = EnsureInboxService();
            var draft = SelectedInboxDraft;
            if (service == null || draft == null) return;

            var lockedUnconfirmed = draft.Lines.Count(l => l.RequiresManualUnlock && !l.IsManualUnlockConfirmed);
            if (lockedUnconfirmed > 0)
            {
                InboxStatusBanner = $"%15 üzeri fiyat farkı olan {lockedUnconfirmed} satır için önce manuel onay kutusunu işaretleyin.";
                return;
            }

            foreach (var line in draft.Lines)
            {
                OrderItems.Add(new PurchasingLineItem
                {
                    ProductId = line.MatchedProductId,
                    ProductName = line.ProductName,
                    Quantity = Math.Max(1, (int)Math.Round(line.Quantity)),
                    UnitPrice = line.UnitPrice
                });
            }

            if (!service.MarkDraftProcessed(draft.Id, out var err) && !string.IsNullOrWhiteSpace(err))
            {
                InboxStatusBanner = $"Taslak aktarıldı ancak dosya taşınamadı: {err}";
            }
            else
            {
                InboxStatusBanner = $"{draft.Lines.Count} satır satın alma formuna aktarıldı.";
            }

            RefreshInboxDrafts();
        }

        private void IgnoreSelectedInboxDraft()
        {
            var service = EnsureInboxService();
            var draft = SelectedInboxDraft;
            if (service == null || draft == null) return;

            service.IgnoreDraft(draft.Id);
            InboxStatusBanner = $"{draft.FileName} yoksayıldı.";
            RefreshInboxDrafts();
        }
    }
}
