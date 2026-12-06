using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace KamatekCrm.Components
{
    /// <summary>
    /// Kayıt detaylarını sayfadan ayrılmadan sağ kenarda gösteren, sol kenarından
    /// sürüklenerek genişletilebilen inceleme çekmecesi (Inspector Drawer).
    /// Escape tuşu veya kapat düğmesi <see cref="CloseCommand"/> varsa onu çalıştırır,
    /// yoksa <see cref="IsOpen"/> değerini false yapar.
    /// </summary>
    public class InspectorDrawer : ContentControl
    {
        /// <summary>Varsayılan çekmece genişliği (px).</summary>
        private const double DefaultDrawerWidthValue = 420d;

        /// <summary>Varsayılan en küçük çekmece genişliği (px).</summary>
        private const double DefaultMinDrawerWidthValue = 320d;

        /// <summary>Varsayılan en büyük çekmece genişliği (px).</summary>
        private const double DefaultMaxDrawerWidthValue = 720d;

        public static readonly DependencyProperty IsOpenProperty =
            DependencyProperty.Register(
                nameof(IsOpen),
                typeof(bool),
                typeof(InspectorDrawer),
                new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public static readonly DependencyProperty TitleProperty =
            DependencyProperty.Register(
                nameof(Title),
                typeof(string),
                typeof(InspectorDrawer),
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty SubtitleProperty =
            DependencyProperty.Register(
                nameof(Subtitle),
                typeof(string),
                typeof(InspectorDrawer),
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty DrawerWidthProperty =
            DependencyProperty.Register(
                nameof(DrawerWidth),
                typeof(double),
                typeof(InspectorDrawer),
                new FrameworkPropertyMetadata(
                    DefaultDrawerWidthValue,
                    FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                    null,
                    CoerceDrawerWidth));

        public static readonly DependencyProperty MinDrawerWidthProperty =
            DependencyProperty.Register(
                nameof(MinDrawerWidth),
                typeof(double),
                typeof(InspectorDrawer),
                new PropertyMetadata(DefaultMinDrawerWidthValue, OnDrawerWidthBoundsChanged, CoerceDrawerWidthBound));

        public static readonly DependencyProperty MaxDrawerWidthProperty =
            DependencyProperty.Register(
                nameof(MaxDrawerWidth),
                typeof(double),
                typeof(InspectorDrawer),
                new PropertyMetadata(DefaultMaxDrawerWidthValue, OnDrawerWidthBoundsChanged, CoerceDrawerWidthBound));

        public static readonly DependencyProperty ExpandToTabCommandProperty =
            DependencyProperty.Register(
                nameof(ExpandToTabCommand),
                typeof(ICommand),
                typeof(InspectorDrawer),
                new PropertyMetadata(null));

        public static readonly DependencyProperty ExpandToTabCommandParameterProperty =
            DependencyProperty.Register(
                nameof(ExpandToTabCommandParameter),
                typeof(object),
                typeof(InspectorDrawer),
                new PropertyMetadata(null));

        public static readonly DependencyProperty CloseCommandProperty =
            DependencyProperty.Register(
                nameof(CloseCommand),
                typeof(ICommand),
                typeof(InspectorDrawer),
                new PropertyMetadata(null));

        private Thumb? _resizeThumb;
        private ButtonBase? _closeButton;
        private Window? _hostWindow;

        static InspectorDrawer()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(InspectorDrawer),
                new FrameworkPropertyMetadata(typeof(InspectorDrawer)));
        }

        public InspectorDrawer()
        {
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string Subtitle
        {
            get => (string)GetValue(SubtitleProperty);
            set => SetValue(SubtitleProperty, value);
        }

        public double DrawerWidth
        {
            get => (double)GetValue(DrawerWidthProperty);
            set => SetValue(DrawerWidthProperty, value);
        }

        public double MinDrawerWidth
        {
            get => (double)GetValue(MinDrawerWidthProperty);
            set => SetValue(MinDrawerWidthProperty, value);
        }

        public double MaxDrawerWidth
        {
            get => (double)GetValue(MaxDrawerWidthProperty);
            set => SetValue(MaxDrawerWidthProperty, value);
        }

        public ICommand? ExpandToTabCommand
        {
            get => (ICommand?)GetValue(ExpandToTabCommandProperty);
            set => SetValue(ExpandToTabCommandProperty, value);
        }

        public object? ExpandToTabCommandParameter
        {
            get => GetValue(ExpandToTabCommandParameterProperty);
            set => SetValue(ExpandToTabCommandParameterProperty, value);
        }

        public ICommand? CloseCommand
        {
            get => (ICommand?)GetValue(CloseCommandProperty);
            set => SetValue(CloseCommandProperty, value);
        }

        /// <summary>
        /// Çekmeceyi kapatır: <see cref="CloseCommand"/> çalıştırılabilir ise onu çalıştırır,
        /// aksi halde <see cref="IsOpen"/> değerini false yapar.
        /// </summary>
        public void RequestClose()
        {
            var command = CloseCommand;
            if (command is not null && command.CanExecute(null))
            {
                command.Execute(null);
                return;
            }

            SetCurrentValue(IsOpenProperty, false);
        }

        public override void OnApplyTemplate()
        {
            DetachTemplateHandlers();
            base.OnApplyTemplate();

            _resizeThumb = GetTemplateChild("PART_ResizeThumb") as Thumb;
            if (_resizeThumb is not null)
            {
                _resizeThumb.DragDelta += OnResizeThumbDragDelta;
            }

            _closeButton = GetTemplateChild("PART_CloseButton") as ButtonBase;
            if (_closeButton is not null)
            {
                _closeButton.Click += OnCloseButtonClick;
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            base.OnPreviewKeyDown(e);
            HandleEscape(e);
        }

        private static object CoerceDrawerWidth(DependencyObject d, object baseValue)
        {
            if (d is not InspectorDrawer drawer)
            {
                return baseValue;
            }

            return drawer.ClampWidth(baseValue is double width ? width : DefaultDrawerWidthValue);
        }

        private static object CoerceDrawerWidthBound(DependencyObject d, object baseValue)
        {
            if (d is not InspectorDrawer || baseValue is not double value)
            {
                return baseValue;
            }

            return value < 0d ? 0d : value;
        }

        private static void OnDrawerWidthBoundsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is InspectorDrawer drawer)
            {
                drawer.CoerceValue(DrawerWidthProperty);
            }
        }

        private double ClampWidth(double width)
        {
            if (double.IsNaN(width) || double.IsInfinity(width))
            {
                width = DefaultDrawerWidthValue;
            }

            var min = MinDrawerWidth <= 0d ? DefaultMinDrawerWidthValue : MinDrawerWidth;
            var max = MaxDrawerWidth <= 0d ? DefaultMaxDrawerWidthValue : MaxDrawerWidth;
            if (max < min)
            {
                max = min;
            }

            return Math.Min(max, Math.Max(min, width));
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            AttachToHostWindow(Window.GetWindow(this));
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            AttachToHostWindow(null);
        }

        private void AttachToHostWindow(Window? window)
        {
            if (ReferenceEquals(_hostWindow, window))
            {
                return;
            }

            if (_hostWindow is not null)
            {
                _hostWindow.PreviewKeyDown -= OnHostWindowPreviewKeyDown;
            }

            _hostWindow = window;

            if (_hostWindow is not null)
            {
                _hostWindow.PreviewKeyDown += OnHostWindowPreviewKeyDown;
            }
        }

        private void OnHostWindowPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Handled)
            {
                return;
            }

            HandleEscape(e);
        }

        private void HandleEscape(KeyEventArgs e)
        {
            // Kapatma yalnızca çekmece açıkken anlamlıdır; Escape diğer kontrollere bırakılır.
            if (e.Key != Key.Escape || !IsOpen)
            {
                return;
            }

            RequestClose();
            e.Handled = true;
        }

        private void OnCloseButtonClick(object sender, RoutedEventArgs e)
        {
            RequestClose();
            e.Handled = true;
        }

        private void OnResizeThumbDragDelta(object sender, DragDeltaEventArgs e)
        {
            // Sağ kenar sabittir: tutamak sola çekildiğinde (negatif değişim) çekmece genişler.
            SetCurrentValue(DrawerWidthProperty, DrawerWidth - e.HorizontalChange);
            e.Handled = true;
        }

        private void DetachTemplateHandlers()
        {
            if (_resizeThumb is not null)
            {
                _resizeThumb.DragDelta -= OnResizeThumbDragDelta;
                _resizeThumb = null;
            }

            if (_closeButton is not null)
            {
                _closeButton.Click -= OnCloseButtonClick;
                _closeButton = null;
            }
        }
    }
}
