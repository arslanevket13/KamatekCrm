using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace KamatekCrm.Services
{
    /// <summary>
    /// Zero-Loss çalışma sekmeleri için DI ile enjekte edilebilir servis sözleşmesi.
    /// </summary>
    public interface IWorkspaceTabService
    {
        ObservableCollection<WorkspaceTabItem> Tabs { get; }

        WorkspaceTabItem? ActiveTab { get; }

        event Action<WorkspaceTabItem>? ActiveTabChanged;

        WorkspaceTabItem OpenOrFocus(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false);

        WorkspaceTabItem OpenAndTearOff(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false,
            bool forceSendToNextMonitor = false);

        Task<bool> CloseAsync(WorkspaceTabItem? tab, bool skipConfirm = false);

        WorkspaceTabItem RegisterExistingInstance(
            string tabKey,
            string title,
            string iconGlyph,
            object viewModel,
            bool isClosable = true,
            bool isPinned = false);

        void Activate(WorkspaceTabItem? tab);

        void Close(WorkspaceTabItem? tab);

        void CloseActiveTab();

        void ActivateNextTab();

        void ActivatePreviousTab();

        void PopOutToSecondMonitor(WorkspaceTabItem? tab);

        WorkspaceTabItem EnsurePinnedInboxTab(Func<object> inboxFactory);
    }

    /// <summary>
    /// <see cref="WorkspaceTabEngine.Instance"/> tekil motorunu saran servis.
    /// Mevcut çağrıcılar motoru doğrudan kullanmaya devam ederken DI tüketicileri arayüzü enjekte edebilir.
    /// </summary>
    public sealed class WorkspaceTabService : IWorkspaceTabService
    {
        public const string InboxTabKey = "Module:CustomerInteractionsViewModel";

        private readonly WorkspaceTabEngine _engine;

        public WorkspaceTabService()
            : this(WorkspaceTabEngine.Instance)
        {
        }

        public WorkspaceTabService(WorkspaceTabEngine engine)
        {
            _engine = engine ?? throw new ArgumentNullException(nameof(engine));
            _engine.ActiveTabChanged += OnEngineActiveTabChanged;
        }

        public ObservableCollection<WorkspaceTabItem> Tabs => _engine.Tabs;

        public WorkspaceTabItem? ActiveTab => _engine.ActiveTab;

        public event Action<WorkspaceTabItem>? ActiveTabChanged;

        public WorkspaceTabItem OpenOrFocus(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false)
        {
            return _engine.OpenOrActivate(tabKey, title, iconGlyph, viewModelFactory, isClosable, isPinned, isTransientForm);
        }

        public WorkspaceTabItem OpenAndTearOff(
            string tabKey,
            string title,
            string iconGlyph,
            Func<object> viewModelFactory,
            bool isClosable = true,
            bool isPinned = false,
            bool isTransientForm = false,
            bool forceSendToNextMonitor = false)
        {
            return _engine.OpenAndTearOff(tabKey, title, iconGlyph, viewModelFactory, isClosable, isPinned, isTransientForm, forceSendToNextMonitor);
        }

        public Task<bool> CloseAsync(WorkspaceTabItem? tab, bool skipConfirm = false)
        {
            return _engine.CloseAsync(tab, skipConfirm);
        }

        public WorkspaceTabItem RegisterExistingInstance(
            string tabKey,
            string title,
            string iconGlyph,
            object viewModel,
            bool isClosable = true,
            bool isPinned = false)
        {
            return _engine.RegisterExistingInstance(tabKey, title, iconGlyph, viewModel, isClosable, isPinned);
        }

        public void Activate(WorkspaceTabItem? tab) => _engine.Activate(tab);

        public void Close(WorkspaceTabItem? tab) => _engine.Close(tab);

        public void CloseActiveTab() => _engine.CloseActiveTab();

        public void ActivateNextTab() => _engine.ActivateNextTab();

        public void ActivatePreviousTab() => _engine.ActivatePreviousTab();

        public void PopOutToSecondMonitor(WorkspaceTabItem? tab) => _engine.TearOff(tab);

        public WorkspaceTabItem EnsurePinnedInboxTab(Func<object> inboxFactory)
        {
            if (inboxFactory is null) throw new ArgumentNullException(nameof(inboxFactory));

            return _engine.OpenOrActivate(
                InboxTabKey,
                "İletişim Kutusu",
                "\uE717",
                inboxFactory,
                isClosable: false,
                isPinned: true);
        }

        private void OnEngineActiveTabChanged(WorkspaceTabItem tab) => ActiveTabChanged?.Invoke(tab);
    }
}
