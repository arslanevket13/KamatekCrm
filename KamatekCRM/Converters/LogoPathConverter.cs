using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace KamatekCrm.Converters
{
    /// <summary>
    /// %ProgramData%\KamatekCRM\ altındaki göreli veya mutlak logo yolunu disk kilitlemeden
    /// (BitmapCacheOption.OnLoad) dondurulmuş BitmapImage'a dönüştürür.
    /// </summary>
    public sealed class LogoPathToImageSourceConverter : IValueConverter
    {
        private static readonly string MediaRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "KamatekCRM");

        public static BitmapImage? LoadBitmap(string? storedPath, int decodeWidth = 128)
        {
            if (string.IsNullOrWhiteSpace(storedPath))
                return null;

            try
            {
                var trimmed = storedPath.Trim();
                string fullPath;
                if (Path.IsPathRooted(trimmed))
                {
                    fullPath = Path.GetFullPath(trimmed);
                }
                else
                {
                    var normalized = trimmed.Replace('/', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                    fullPath = Path.GetFullPath(Path.Combine(MediaRoot, normalized));
                }

                if (!File.Exists(fullPath))
                    return null;

                var bitmap = new BitmapImage();
                bitmap.BeginInit();
                bitmap.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
                bitmap.CacheOption = BitmapCacheOption.OnLoad;
                bitmap.UriSource = new Uri(fullPath, UriKind.Absolute);
                if (decodeWidth > 0)
                {
                    bitmap.DecodePixelWidth = decodeWidth;
                }
                bitmap.EndInit();
                bitmap.Freeze();
                return bitmap;
            }
            catch
            {
                return null;
            }
        }

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not string path || string.IsNullOrWhiteSpace(path))
                return null;

            int decodeWidth = 128;
            if (parameter != null && int.TryParse(parameter.ToString(), out var parsed) && parsed > 0)
            {
                decodeWidth = parsed;
            }

            return LoadBitmap(path, decodeWidth);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }

    /// <summary>
    /// Ürün logosu -> Marka logosu -> null (monogram fallback) önceliğiyle BitmapImage üretir.
    /// </summary>
    public sealed class ProductDisplayLogoMultiConverter : IMultiValueConverter
    {
        public object? Convert(object[] values, Type targetType, object? parameter, CultureInfo culture)
        {
            int decodeWidth = 64;
            if (parameter != null && int.TryParse(parameter.ToString(), out var parsed) && parsed > 0)
            {
                decodeWidth = parsed;
            }

            if (values is null || values.Length == 0)
                return null;

            foreach (var v in values)
            {
                if (v is string s && !string.IsNullOrWhiteSpace(s))
                {
                    var img = LogoPathToImageSourceConverter.LoadBitmap(s, decodeWidth);
                    if (img is not null)
                        return img;
                }
            }

            return null;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }

    /// <summary>
    /// Ad metninden 1-2 harfli büyük harf monogram üretir (örn. "Hikvision" -> "HI", "ABC Elektronik" -> "AE").
    /// </summary>
    public sealed class MonogramConverter : IValueConverter
    {
        public static string BuildMonogram(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return "?";

            var parts = text.Trim()
                .Split(new[] { ' ', '-', '_', '.', '/' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length >= 2)
            {
                return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
            }

            var single = parts[0];
            return single.Length >= 2
                ? string.Concat(char.ToUpperInvariant(single[0]), char.ToUpperInvariant(single[1]))
                : char.ToUpperInvariant(single[0]).ToString();
        }

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
            => BuildMonogram(value as string);

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
