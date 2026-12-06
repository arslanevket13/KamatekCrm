using System.Windows;
using System.Windows.Controls.Primitives;

namespace KamatekCrm.Components
{
    /// <summary>
    /// Mikro gösterge (MicroKpiChip) semantik tonları — dekorasyon değil, yalnızca durum/risk bildirir.
    /// </summary>
    public enum KpiChipTone
    {
        Neutral = 0,
        Accent = 1,
        Success = 2,
        Warning = 3,
        Critical = 4,
        Info = 5,
        Blocked = 6
    }

    /// <summary>
    /// Büyük ve işlevsiz özet kartları yerine üst şeride yerleştirilebilen, dar, tıklanabilir
    /// ve filtre tetikleyebilen mikro gösterge bileşeni (ikon + kısa etiket + sayı + semantik ton).
    /// </summary>
    public class MicroKpiChip : ButtonBase
    {
        public static readonly DependencyProperty IconGlyphProperty =
            DependencyProperty.Register(
                nameof(IconGlyph),
                typeof(string),
                typeof(MicroKpiChip),
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty LabelProperty =
            DependencyProperty.Register(
                nameof(Label),
                typeof(string),
                typeof(MicroKpiChip),
                new PropertyMetadata(string.Empty));

        public static readonly DependencyProperty CountProperty =
            DependencyProperty.Register(
                nameof(Count),
                typeof(int?),
                typeof(MicroKpiChip),
                new PropertyMetadata(null, OnCountOrToneChanged));

        public static readonly DependencyProperty ValueTextProperty =
            DependencyProperty.Register(
                nameof(ValueText),
                typeof(string),
                typeof(MicroKpiChip),
                new PropertyMetadata("0"));

        public static readonly DependencyProperty ToneProperty =
            DependencyProperty.Register(
                nameof(Tone),
                typeof(KpiChipTone),
                typeof(MicroKpiChip),
                new PropertyMetadata(KpiChipTone.Neutral, OnCountOrToneChanged));

        public static readonly DependencyProperty SuppressAlertWhenZeroProperty =
            DependencyProperty.Register(
                nameof(SuppressAlertWhenZero),
                typeof(bool),
                typeof(MicroKpiChip),
                new PropertyMetadata(true, OnCountOrToneChanged));

        public static readonly DependencyProperty IsActiveProperty =
            DependencyProperty.Register(
                nameof(IsActive),
                typeof(bool),
                typeof(MicroKpiChip),
                new PropertyMetadata(false));

        private static readonly DependencyPropertyKey EffectiveTonePropertyKey =
            DependencyProperty.RegisterReadOnly(
                nameof(EffectiveTone),
                typeof(KpiChipTone),
                typeof(MicroKpiChip),
                new PropertyMetadata(KpiChipTone.Neutral));

        public static readonly DependencyProperty EffectiveToneProperty = EffectiveTonePropertyKey.DependencyProperty;

        static MicroKpiChip()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(MicroKpiChip),
                new FrameworkPropertyMetadata(typeof(MicroKpiChip)));
        }

        public string IconGlyph
        {
            get => (string)GetValue(IconGlyphProperty);
            set => SetValue(IconGlyphProperty, value);
        }

        public string Label
        {
            get => (string)GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public int? Count
        {
            get => (int?)GetValue(CountProperty);
            set => SetValue(CountProperty, value);
        }

        public string ValueText
        {
            get => (string)GetValue(ValueTextProperty);
            set => SetValue(ValueTextProperty, value);
        }

        public KpiChipTone Tone
        {
            get => (KpiChipTone)GetValue(ToneProperty);
            set => SetValue(ToneProperty, value);
        }

        public bool SuppressAlertWhenZero
        {
            get => (bool)GetValue(SuppressAlertWhenZeroProperty);
            set => SetValue(SuppressAlertWhenZeroProperty, value);
        }

        public bool IsActive
        {
            get => (bool)GetValue(IsActiveProperty);
            set => SetValue(IsActiveProperty, value);
        }

        public KpiChipTone EffectiveTone => (KpiChipTone)GetValue(EffectiveToneProperty);

        private static void OnCountOrToneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not MicroKpiChip chip) return;

            if (e.Property == CountProperty && chip.Count.HasValue)
            {
                chip.ValueText = chip.Count.Value.ToString();
            }

            var resolved = chip.Tone;
            if (chip.SuppressAlertWhenZero &&
                chip.Count is null or 0 &&
                (resolved == KpiChipTone.Critical || resolved == KpiChipTone.Warning || resolved == KpiChipTone.Blocked))
            {
                resolved = KpiChipTone.Neutral;
            }

            chip.SetValue(EffectiveTonePropertyKey, resolved);
        }
    }
}
