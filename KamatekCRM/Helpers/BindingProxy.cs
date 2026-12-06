using System.Windows;

namespace KamatekCrm.Helpers
{
    /// <summary>
    /// Visual tree dışındaki WPF öğelerinin (örn. DataGridColumn.Visibility)
    /// ViewModel DataContext'ine güvenle bağlanmasını sağlayan Freezable vekil sınıfı.
    /// </summary>
    public sealed class BindingProxy : Freezable
    {
        public static readonly DependencyProperty DataProperty =
            DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy), new UIPropertyMetadata(null));

        public object? Data
        {
            get => GetValue(DataProperty);
            set => SetValue(DataProperty, value);
        }

        protected override Freezable CreateInstanceCore() => new BindingProxy();
    }
}
