using System;
using System.Windows;
using System.Windows.Controls;

namespace KamatekCrm.Components
{
    /// <summary>
    /// Uzun notlar, keşif detayları ve açıklamalar için içeriğe göre otomatik büyüyen (Auto-Grow)
    /// ve MaxAutoHeight eşiğinden sonra dikey kaydırma açan temiz metin editörü.
    /// </summary>
    public class SmartNoteEditor : TextBox
    {
        private ScrollViewer? _contentHost;

        public static readonly DependencyProperty PlaceholderProperty =
            DependencyProperty.Register(
                nameof(Placeholder),
                typeof(string),
                typeof(SmartNoteEditor),
                new PropertyMetadata("Not veya açıklama girin..."));

        public static readonly DependencyProperty MaxAutoHeightProperty =
            DependencyProperty.Register(
                nameof(MaxAutoHeight),
                typeof(double),
                typeof(SmartNoteEditor),
                new PropertyMetadata(220.0, OnMaxAutoHeightChanged));

        public static readonly DependencyProperty ShowCharacterCountProperty =
            DependencyProperty.Register(
                nameof(ShowCharacterCount),
                typeof(bool),
                typeof(SmartNoteEditor),
                new PropertyMetadata(false));

        private static readonly DependencyPropertyKey HasTextPropertyKey =
            DependencyProperty.RegisterReadOnly(
                nameof(HasText),
                typeof(bool),
                typeof(SmartNoteEditor),
                new PropertyMetadata(false));

        public static readonly DependencyProperty HasTextProperty = HasTextPropertyKey.DependencyProperty;

        private static readonly DependencyPropertyKey CharacterCountTextPropertyKey =
            DependencyProperty.RegisterReadOnly(
                nameof(CharacterCountText),
                typeof(string),
                typeof(SmartNoteEditor),
                new PropertyMetadata("0"));

        public static readonly DependencyProperty CharacterCountTextProperty = CharacterCountTextPropertyKey.DependencyProperty;

        static SmartNoteEditor()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(SmartNoteEditor),
                new FrameworkPropertyMetadata(typeof(SmartNoteEditor)));
        }

        public SmartNoteEditor()
        {
            AcceptsReturn = true;
            TextWrapping = TextWrapping.Wrap;
            VerticalContentAlignment = VerticalAlignment.Top;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
            MaxHeight = MaxAutoHeight;
        }

        public string Placeholder
        {
            get => (string)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }

        public double MaxAutoHeight
        {
            get => (double)GetValue(MaxAutoHeightProperty);
            set => SetValue(MaxAutoHeightProperty, value);
        }

        public bool ShowCharacterCount
        {
            get => (bool)GetValue(ShowCharacterCountProperty);
            set => SetValue(ShowCharacterCountProperty, value);
        }

        public bool HasText => (bool)GetValue(HasTextProperty);

        public string CharacterCountText => (string)GetValue(CharacterCountTextProperty);

        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _contentHost = GetTemplateChild("PART_ContentHost") as ScrollViewer;
            UpdateMetricsAndScrollMode();
        }

        protected override void OnTextChanged(TextChangedEventArgs e)
        {
            base.OnTextChanged(e);
            UpdateMetricsAndScrollMode();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateScrollBarVisibility();
        }

        private static void OnMaxAutoHeightChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SmartNoteEditor editor && e.NewValue is double maxH && maxH > 0)
            {
                editor.MaxHeight = maxH;
                editor.UpdateScrollBarVisibility();
            }
        }

        private void UpdateMetricsAndScrollMode()
        {
            var text = Text ?? string.Empty;
            SetValue(HasTextPropertyKey, text.Length > 0);
            SetValue(
                CharacterCountTextPropertyKey,
                MaxLength > 0 ? $"{text.Length}/{MaxLength}" : text.Length.ToString());

            Dispatcher.BeginInvoke(new Action(UpdateScrollBarVisibility), System.Windows.Threading.DispatcherPriority.Background);
        }

        private void UpdateScrollBarVisibility()
        {
            if (_contentHost is null) return;
            double verticalChrome = Padding.Top + Padding.Bottom + BorderThickness.Top + BorderThickness.Bottom + 6;
            bool exceedsMax = (_contentHost.ExtentHeight + verticalChrome) > MaxAutoHeight;
            var desired = exceedsMax ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
            if (VerticalScrollBarVisibility != desired)
            {
                VerticalScrollBarVisibility = desired;
            }
        }
    }
}
