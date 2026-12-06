using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KamatekCrm.Components
{
    /// <summary>
    /// Yoğun veri listeleri için ortak çalışma alanı (workspace) iskeleti:
    /// üst arama şeridi, filtre/kayıtlı görünüm yuvaları, ince KPI şeridi,
    /// sanallaştırılmış ana içerik ve sağdaki inceleme çekmecesi.
    /// Yuvalar (slot) doğrudan sayfa içeriğiyle doldurulur; bileşen iş mantığı taşımaz.
    /// </summary>
    public class SmartDataWorkspace : Control
    {
        public static readonly DependencyProperty SearchTextProperty =
            DependencyProperty.Register(
                nameof(SearchText),
                typeof(string),
                typeof(SmartDataWorkspace),
                new FrameworkPropertyMetadata(
                    string.Empty,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public static readonly DependencyProperty SearchPlaceholderProperty =
            DependencyProperty.Register(
                nameof(SearchPlaceholder),
                typeof(string),
                typeof(SmartDataWorkspace),
                new PropertyMetadata("Kayıt ara..."));

        public static readonly DependencyProperty KpiSlotProperty =
            DependencyProperty.Register(
                nameof(KpiSlot),
                typeof(object),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        public static readonly DependencyProperty FilterSlotProperty =
            DependencyProperty.Register(
                nameof(FilterSlot),
                typeof(object),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        public static readonly DependencyProperty SavedViewsSlotProperty =
            DependencyProperty.Register(
                nameof(SavedViewsSlot),
                typeof(object),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        public static readonly DependencyProperty GridContentProperty =
            DependencyProperty.Register(
                nameof(GridContent),
                typeof(object),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        public static readonly DependencyProperty DrawerContentProperty =
            DependencyProperty.Register(
                nameof(DrawerContent),
                typeof(object),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        public static readonly DependencyProperty IsDrawerOpenProperty =
            DependencyProperty.Register(
                nameof(IsDrawerOpen),
                typeof(bool),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(false));

        public static readonly DependencyProperty IsLoadingMoreProperty =
            DependencyProperty.Register(
                nameof(IsLoadingMore),
                typeof(bool),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(false));

        public static readonly DependencyProperty HasMoreItemsProperty =
            DependencyProperty.Register(
                nameof(HasMoreItems),
                typeof(bool),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(true));

        public static readonly DependencyProperty LoadMoreCommandProperty =
            DependencyProperty.Register(
                nameof(LoadMoreCommand),
                typeof(ICommand),
                typeof(SmartDataWorkspace),
                new PropertyMetadata(null));

        static SmartDataWorkspace()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(SmartDataWorkspace),
                new FrameworkPropertyMetadata(typeof(SmartDataWorkspace)));
        }

        /// <summary>Üst şeritteki arama metni (varsayılan olarak iki yönlü bağlanır).</summary>
        public string SearchText
        {
            get => (string)GetValue(SearchTextProperty);
            set => SetValue(SearchTextProperty, value);
        }

        /// <summary>Arama alanı boşken gösterilen ipucu metni.</summary>
        public string SearchPlaceholder
        {
            get => (string)GetValue(SearchPlaceholderProperty);
            set => SetValue(SearchPlaceholderProperty, value);
        }

        /// <summary>İnce KPI şeridine yerleştirilecek içerik (ör. MicroKpiChip grubu).</summary>
        public object? KpiSlot
        {
            get => GetValue(KpiSlotProperty);
            set => SetValue(KpiSlotProperty, value);
        }

        /// <summary>Üst şeritteki filtre kontrolleri.</summary>
        public object? FilterSlot
        {
            get => GetValue(FilterSlotProperty);
            set => SetValue(FilterSlotProperty, value);
        }

        /// <summary>Kayıtlı görünümler (saved views) açılır listesi.</summary>
        public object? SavedViewsSlot
        {
            get => GetValue(SavedViewsSlotProperty);
            set => SetValue(SavedViewsSlotProperty, value);
        }

        /// <summary>Ana veri yüzeyi (genellikle DsVirtualizedDataGrid).</summary>
        public object? GridContent
        {
            get => GetValue(GridContentProperty);
            set => SetValue(GridContentProperty, value);
        }

        /// <summary>Sağdaki InspectorDrawer içine yerleşecek detay içeriği.</summary>
        public object? DrawerContent
        {
            get => GetValue(DrawerContentProperty);
            set => SetValue(DrawerContentProperty, value);
        }

        /// <summary>İnceleme çekmecesi açık mı?</summary>
        public bool IsDrawerOpen
        {
            get => (bool)GetValue(IsDrawerOpenProperty);
            set => SetValue(IsDrawerOpenProperty, value);
        }

        /// <summary>Ek sayfa yükleniyor mu? (Daha Fazla Yükle düğmesini kilitler.)</summary>
        public bool IsLoadingMore
        {
            get => (bool)GetValue(IsLoadingMoreProperty);
            set => SetValue(IsLoadingMoreProperty, value);
        }

        /// <summary>Yüklenecek başka sayfa var mı? (alt düğmenin görünürlüğü.)</summary>
        public bool HasMoreItems
        {
            get => (bool)GetValue(HasMoreItemsProperty);
            set => SetValue(HasMoreItemsProperty, value);
        }

        /// <summary>Sonraki sayfayı isteyen komut.</summary>
        public ICommand? LoadMoreCommand
        {
            get => (ICommand?)GetValue(LoadMoreCommandProperty);
            set => SetValue(LoadMoreCommandProperty, value);
        }
    }
}
