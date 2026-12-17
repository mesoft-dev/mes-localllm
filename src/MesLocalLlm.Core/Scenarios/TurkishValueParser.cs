using System.Globalization;
using System.Text.RegularExpressions;

namespace MesLocalLlm.Core.Scenarios;

/// <summary>
/// Parses Turkish and standard decimal numbers, currencies, and measurement units.
/// Never coerces missing or unreadable text into zero.
/// </summary>
public static partial class TurkishValueParser
{
    private static readonly HashSet<string> MissingMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "", "-", "—", "–", "n/a", "na", "null", "none", "?", "eksik", "[eksik]", "belirtilmemis",
        "[belirtilmemis]", "bilinmiyor", "unknown", "yok", "bos"
    };

    private static readonly Dictionary<string, string> KnownUnits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mm"] = "mm",
        ["cm"] = "cm",
        ["m"] = "m",
        ["um"] = "µm",
        ["µm"] = "µm",
        ["μm"] = "µm",
        ["in"] = "in",
        ["inch"] = "in",
        ["kg"] = "kg",
        ["g"] = "g",
        ["gr"] = "g",
        ["ton"] = "ton",
        ["adet"] = "adet",
        ["ad"] = "adet",
        ["ad."] = "adet",
        ["pcs"] = "adet",
        ["koli"] = "koli",
        ["box"] = "koli",
        ["palet"] = "palet",
        ["lt"] = "lt",
        ["l"] = "lt",
        ["ml"] = "ml",
        ["bar"] = "bar",
        ["mpa"] = "MPa",
        ["n"] = "N",
        ["%"] = "%"
    };

    [GeneratedRegex(@"[+-]?\d[\d\.,\s]*", RegexOptions.Compiled)]
    private static partial Regex NumberTokenRegex();

    public static bool IsMissing(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var folded = TurkishText.Fold(raw.Trim());
        return MissingMarkers.Contains(folded);
    }

    /// <summary>
    /// Parses Turkish decimal commas ("20,05"), Turkish thousands separators ("100.000", "112.000,50"),
    /// and standard dot decimals ("20.05", "92000"). Returns null if missing or unparseable.
    /// </summary>
    public static decimal? TryParseDecimal(string? raw)
    {
        if (IsMissing(raw))
        {
            return null;
        }

        var cleaned = raw!.Trim().Replace("±", string.Empty).Trim();
        var match = NumberTokenRegex().Match(cleaned);
        if (!match.Success)
        {
            return null;
        }

        var token = Regex.Replace(match.Value, @"\s+", string.Empty);
        var hasDot = token.Contains('.');
        var hasComma = token.Contains(',');

        string normalized;
        if (hasDot && hasComma)
        {
            // Whichever separator appears last is the decimal separator.
            var lastDot = token.LastIndexOf('.');
            var lastComma = token.LastIndexOf(',');
            normalized = lastComma > lastDot
                ? token.Replace(".", string.Empty).Replace(',', '.')
                : token.Replace(",", string.Empty);
        }
        else if (hasComma)
        {
            var parts = token.Split(',');
            if (parts.Length == 2)
            {
                // Single comma: decimal separator unless strictly 3 digits after comma AND >= 1000-style grouping?
                // In Turkish documents (e.g. "20,05", "0,05", "1,250"), comma is the decimal separator.
                normalized = token.Replace(',', '.');
            }
            else
            {
                // Multiple commas -> thousands separators (e.g. "1,450,000")
                normalized = token.Replace(",", string.Empty);
            }
        }
        else if (hasDot)
        {
            var parts = token.Split('.');
            if (parts.Length > 2)
            {
                // Multiple dots -> Turkish thousands separators (e.g. "1.450.000")
                normalized = token.Replace(".", string.Empty);
            }
            else if (parts.Length == 2 && parts[1].Length == 3 && parts[0].TrimStart('+', '-').Length is >= 1 and <= 3)
            {
                // Single dot followed by exactly 3 digits (e.g. "100.000", "90.000", "112.000") -> Turkish thousands
                normalized = token.Replace(".", string.Empty);
            }
            else
            {
                // Standard decimal point (e.g. "20.05", "0.05")
                normalized = token;
            }
        }
        else
        {
            normalized = token;
        }

        return decimal.TryParse(normalized, NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    public static string? ExtractCurrency(string? raw, string? explicitCurrency = null)
    {
        var candidate = !IsMissing(explicitCurrency) ? explicitCurrency : raw;
        if (IsMissing(candidate))
        {
            return null;
        }

        var text = candidate!.Trim().ToUpperInvariant();
        if (text.Contains("TRY") || text.Contains("₺") || Regex.IsMatch(text, @"(?:^|[\s\d])TL(?:\b|$)"))
        {
            return "TRY";
        }

        if (text.Contains("USD") || text.Contains('$'))
        {
            return "USD";
        }

        if (text.Contains("EUR") || text.Contains('€'))
        {
            return "EUR";
        }

        if (text.Contains("GBP") || text.Contains('£'))
        {
            return "GBP";
        }

        return null;
    }

    public static string? NormalizeUnit(string? raw)
    {
        if (IsMissing(raw))
        {
            return null;
        }

        var trimmed = raw!.Trim();
        if (KnownUnits.TryGetValue(trimmed, out var canonical))
        {
            return canonical;
        }

        // Try matching a trailing unit token inside a value like "20,05 mm".
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 1 && KnownUnits.TryGetValue(parts[^1], out var trailing))
        {
            return trailing;
        }

        return null;
    }

    public static string? NormalizeIdentifier(string? raw)
    {
        if (IsMissing(raw))
        {
            return null;
        }

        return Regex.Replace(raw!.Trim(), @"\s+", " ").ToUpperInvariant();
    }

    public static string FormatDecimalTr(decimal value) =>
        value.ToString("0.######", CultureInfo.GetCultureInfo("tr-TR"));
}
