using System.Globalization;

namespace KamatekCrm.ApplicationCore.Services;

public sealed record BulkQuotePasteEntry(string Code, int Quantity);

public sealed record BulkQuotePasteParseResult(
    IReadOnlyList<BulkQuotePasteEntry> Entries,
    int SkippedLineCount);

/// <summary>
/// Panodan kopyalanan Excel/CSV satırlarını (SKU/Barkod + opsiyonel Adet) deterministik biçimde ayrıştırır.
/// </summary>
public static class BulkQuotePasteParser
{
    private static readonly HashSet<string> HeaderTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "SKU", "BARKOD", "BARCODE", "KOD", "CODE", "URUN", "ÜRÜN", "URUN KODU", "ÜRÜN KODU", "PRODUCT"
    };

    private static readonly char[] Separators = ['\t', ';', ','];

    public static BulkQuotePasteParseResult Parse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return new BulkQuotePasteParseResult([], 0);

        var merged = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var skipped = 0;

        var lines = rawText.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0) continue;

            var parts = trimmed.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                skipped++;
                continue;
            }

            var code = parts[0].Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(code) || HeaderTokens.Contains(code))
            {
                skipped++;
                continue;
            }

            var qty = 1;
            if (parts.Length >= 2)
            {
                var qtyToken = parts[1].Trim().Trim('"');
                if (TryParsePositiveQuantity(qtyToken, out var parsedQty))
                {
                    qty = parsedQty;
                }
                else if (parts.Length >= 3 && TryParsePositiveQuantity(parts[2].Trim().Trim('"'), out var thirdQty))
                {
                    qty = thirdQty;
                }
            }

            if (merged.TryGetValue(code, out var existing))
            {
                merged[code] = existing + qty;
            }
            else
            {
                merged[code] = qty;
                order.Add(code);
            }
        }

        var entries = order.Select(code => new BulkQuotePasteEntry(code, merged[code])).ToList();
        return new BulkQuotePasteParseResult(entries, skipped);
    }

    private static bool TryParsePositiveQuantity(string token, out int quantity)
    {
        quantity = 1;
        if (string.IsNullOrWhiteSpace(token)) return false;

        if (int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var intVal) && intVal > 0)
        {
            quantity = intVal;
            return true;
        }

        var normalized = token.Replace(',', '.');
        if (decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var decVal) && decVal > 0m)
        {
            quantity = Math.Max(1, (int)Math.Ceiling(decVal));
            return true;
        }

        return false;
    }
}
