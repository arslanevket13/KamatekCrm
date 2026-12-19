using System;
using System.Globalization;
using System.Windows.Data;
using KamatekCrm.Shared.Enums;

namespace KamatekCrm.Converters
{
    /// <summary>
    /// UI TextBox veya NumberBox girişlerinde boş dize (""), boşluk veya geçersiz sayı girildiğinde
    /// int.Parse kaynaklı System.FormatException hatasını önleyen güvenli dönüştürücü.
    /// </summary>
    public class SafeIntConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is int intVal)
            {
                return intVal.ToString(culture);
            }
            if (value is double dVal)
            {
                return ((int)Math.Round(dVal)).ToString(culture);
            }
            if (value is null)
            {
                return parameter?.ToString() ?? "1";
            }
            return value.ToString() ?? "1";
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            int defaultVal = 1;
            if (parameter is string paramStr && int.TryParse(paramStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pVal))
            {
                defaultVal = pVal;
            }

            if (value == null)
            {
                return defaultVal;
            }

            if (value is int iVal)
            {
                return iVal;
            }

            if (value is double doubleVal)
            {
                return Math.Max(defaultVal, (int)Math.Round(doubleVal));
            }

            var str = value.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(str))
            {
                return defaultVal;
            }

            if (int.TryParse(str, NumberStyles.Integer, culture, out int result) ||
                int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return Math.Max(defaultVal, result);
            }

            return defaultVal;
        }
    }

    /// <summary>
    /// Boş bırakılabilir tamsayı (int?) alanları için güvenli dönüştürücü.
    /// Boş dizede null döner, geçersiz girişte FormatException fırlatmaz.
    /// </summary>
    public class SafeNullableIntConverter : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is int intVal)
            {
                return intVal.ToString(culture);
            }
            return string.Empty;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value == null) return null;
            if (value is int iVal) return iVal;

            var str = value.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(str)) return null;

            if (int.TryParse(str, NumberStyles.Integer, culture, out int result) ||
                int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out result))
            {
                return result;
            }

            return null;
        }
    }

    /// <summary>
    /// Para veya miktar (decimal) alanları için güvenli dönüştürücü.
    /// Boş dizede 0m döner, FormatException fırlatmaz.
    /// Hem Türkçe virgül (125,50) hem uluslararası nokta (125.50) formatlarını güvenle ayrıştırır.
    /// </summary>
    public class SafeDecimalConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is decimal decVal)
            {
                return decVal.ToString("G", culture);
            }
            if (value is double dVal)
            {
                return dVal.ToString("G", culture);
            }
            return "0";
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            decimal defaultVal = 0m;
            if (parameter is string paramStr && decimal.TryParse(paramStr, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal pVal))
            {
                defaultVal = pVal;
            }

            if (value == null) return defaultVal;
            if (value is decimal dVal) return dVal;

            var str = value.ToString()?.Trim();
            if (string.IsNullOrWhiteSpace(str)) return defaultVal;

            // Hem virgül (Türkçe) hem nokta (uluslararası) ondalık ayracı desteği
            if (str.Contains(',') && str.Contains('.'))
            {
                if (str.LastIndexOf(',') > str.LastIndexOf('.'))
                {
                    // "1.250,50" -> "1250.50"
                    str = str.Replace(".", "").Replace(',', '.');
                }
                else
                {
                    // "1,250.50" -> "1250.50"
                    str = str.Replace(",", "");
                }
            }
            else if (str.Contains(','))
            {
                // "125,50" -> "125.50"
                str = str.Replace(',', '.');
            }

            if (decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal result))
            {
                return result;
            }

            if (decimal.TryParse(str, NumberStyles.Any, culture, out result))
            {
                return result;
            }

            return defaultVal;
        }
    }

    /// <summary>
    /// StructureType enum değerlerini merkezi olarak Türkçe kullanıcı metnine dönüştürür (0 ham emoji).
    /// </summary>
    public static class StructureTypeLocalization
    {
        public static string ToTurkish(StructureType? value) => value.HasValue ? ToTurkish(value.Value) : "Belirtilmedi";

        public static string ToTurkish(StructureType value) => value switch
        {
            StructureType.SingleUnit => "Müstakil Ev / Tekil Yapı",
            StructureType.Apartment => "Apartman (Tek Blok)",
            StructureType.Site => "Site (Çoklu Blok)",
            StructureType.Commercial => "Ticari / İş Yeri",
            StructureType.Building => "Bina",
            StructureType.Floor => "Kat",
            StructureType.Room => "Oda / Bölüm",
            StructureType.Outdoor => "Dış Mekan / Çevre",
            StructureType.Rack => "Sistem Odası / Rack Kabin",
            StructureType.Other => "Diğer",
            _ => "Diğer"
        };

        public static bool TryParseTurkish(string? text, out StructureType result)
        {
            result = StructureType.SingleUnit;
            if (string.IsNullOrWhiteSpace(text)) return false;
            if (text.Contains("Müstakil", StringComparison.OrdinalIgnoreCase) || text.Contains("Tekil", StringComparison.OrdinalIgnoreCase)) { result = StructureType.SingleUnit; return true; }
            if (text.Contains("Apartman", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Apartment; return true; }
            if (text.Contains("Site", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Site; return true; }
            if (text.Contains("Ticari", StringComparison.OrdinalIgnoreCase) || text.Contains("İş Yeri", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Commercial; return true; }
            if (text.Contains("Bina", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Building; return true; }
            if (text.Contains("Kat", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Floor; return true; }
            if (text.Contains("Oda", StringComparison.OrdinalIgnoreCase) || text.Contains("Bölüm", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Room; return true; }
            if (text.Contains("Dış Mekan", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Outdoor; return true; }
            if (text.Contains("Rack", StringComparison.OrdinalIgnoreCase) || text.Contains("Sistem Odası", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Rack; return true; }
            if (text.Contains("Diğer", StringComparison.OrdinalIgnoreCase)) { result = StructureType.Other; return true; }
            return Enum.TryParse(text, ignoreCase: true, out result);
        }
    }

    public sealed record StructureTypeOption(StructureType Value, string Label);

    /// <summary>
    /// StructureType enum değerini Türkçe anlaşılır kullanıcı metnine dönüştürür.
    /// </summary>
    public class StructureTypeDisplayConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is StructureType st)
            {
                return StructureTypeLocalization.ToTurkish(st);
            }
            return value?.ToString() ?? string.Empty;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is string s && StructureTypeLocalization.TryParseTurkish(s, out var parsed))
            {
                return parsed;
            }
            return Binding.DoNothing;
        }
    }
}
