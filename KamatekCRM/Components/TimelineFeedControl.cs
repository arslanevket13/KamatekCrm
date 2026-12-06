using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KamatekCrm.Components
{
    /// <summary>
    /// Değiştirilemez zaman çizelgesi akışı + SmartNoteEditor ile hızlı not ekleme bileşeni.
    /// Tüm varlık detay ekranlarında (İş Emri, Müşteri, Teklif, Talep) ortak kullanılır.
    /// </summary>
    public class TimelineFeedControl : Control
    {
        public static readonly DependencyProperty ItemsSourceProperty =
            DependencyProperty.Register(nameof(ItemsSource), typeof(IEnumerable), typeof(TimelineFeedControl), new PropertyMetadata(null));

        public static readonly DependencyProperty QuickNoteTextProperty =
            DependencyProperty.Register(
                nameof(QuickNoteText),
                typeof(string),
                typeof(TimelineFeedControl),
                new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public static readonly DependencyProperty NotePlaceholderProperty =
            DependencyProperty.Register(nameof(NotePlaceholder), typeof(string), typeof(TimelineFeedControl), new PropertyMetadata("Zaman çizelgesine kalıcı not ekleyin..."));

        public static readonly DependencyProperty AddNoteCommandProperty =
            DependencyProperty.Register(nameof(AddNoteCommand), typeof(ICommand), typeof(TimelineFeedControl), new PropertyMetadata(null));

        public static readonly DependencyProperty HeaderTitleProperty =
            DependencyProperty.Register(nameof(HeaderTitle), typeof(string), typeof(TimelineFeedControl), new PropertyMetadata("Değiştirilemez Zaman Çizelgesi"));

        static TimelineFeedControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(TimelineFeedControl),
                new FrameworkPropertyMetadata(typeof(TimelineFeedControl)));
        }

        public IEnumerable? ItemsSource
        {
            get => (IEnumerable?)GetValue(ItemsSourceProperty);
            set => SetValue(ItemsSourceProperty, value);
        }

        public string QuickNoteText
        {
            get => (string)GetValue(QuickNoteTextProperty);
            set => SetValue(QuickNoteTextProperty, value);
        }

        public string NotePlaceholder
        {
            get => (string)GetValue(NotePlaceholderProperty);
            set => SetValue(NotePlaceholderProperty, value);
        }

        public ICommand? AddNoteCommand
        {
            get => (ICommand?)GetValue(AddNoteCommandProperty);
            set => SetValue(AddNoteCommandProperty, value);
        }

        public string HeaderTitle
        {
            get => (string)GetValue(HeaderTitleProperty);
            set => SetValue(HeaderTitleProperty, value);
        }
    }
}
