using System.Globalization;
using System.Text.RegularExpressions;

namespace MesLocalLlm.Core;

/// <summary>
/// Facts read from labelled fields by code. Small local models get numbers, dates and comparisons wrong,
/// so what code can read here takes precedence over what the model says.
/// </summary>
public sealed partial record DocumentFacts(
    string? PolicyNumber,
    string? ClaimNumber,
    decimal? AmountTry,
    decimal? CoverageLimitTry,
    bool IsSigned,
    IReadOnlyList<string> Problems,
    bool AmountExceedsLimit,
    bool AmountIsClaim,
    bool MentionsCoverage,
    bool MentionsInvoice)
{
    private const string PremiumLabel = "prim tutari";

    // Most specific first: a document can carry several amounts.
    private static readonly string[] AmountLabels =
    [
        "talep edilen toplam onarim tutari", "genel toplam", "tahmini hasar tutari",
        "talep edilen tutar", "tahmini tutar", PremiumLabel
    ];

    [GeneratedRegex(@"police\s*(?:no|numarasi)\s*:\s*(?=[a-z/-]*\d)([a-z0-9][a-z0-9/-]{4,40})")]
    private static partial Regex Policy();

    [GeneratedRegex(@"hasar\s+dosya\s*(?:no|numarasi)\s*:\s*(?=[a-z/-]*\d)([a-z0-9][a-z0-9/-]{4,40})")]
    private static partial Regex Claim();

    [GeneratedRegex(@"teminat\s+limiti(?:ni)?\s*[:(]\s*([\d.,]+)\s*(?:tl|try)")]
    private static partial Regex Limit();

    [GeneratedRegex(@"vade\s*:\s*(\d{1,2}\.\d{1,2}\.\d{4})\s*-\s*(\d{1,2}\.\d{1,2}\.\d{4})")]
    private static partial Regex Period();

    [GeneratedRegex(@"(olay|ihbar|fatura|inceleme|tanzim)\s+tarihi\s*:\s*(\d{1,2}\.\d{1,2}\.\d{4})")]
    private static partial Regex LabelledDate();

    // "Short text" between a label and its colon stays on one line and in one column.
    [GeneratedRegex(@"imza(?!li)[^:|;,\r\n]{0,40}:\s*\[?\s*(?:eksik(?:tir)?|belirtilmemis|yok(?:tur)?)(?![a-z])\]?|imza[a-z]*[ \t]+\[?(?:eksik|yok)(?![a-z])\]?|imzasiz|(?:vkn|vergi kimlik no)[^:\r\n]*:\s*\[?(?:eksik(?:tir)?|belirtilmemis|yok(?:tur)?)(?![a-z])\]?|police\s*no\s*:\s*\[?(?:eksik(?:tir)?|belirtilmemis|yok(?:tur)?)(?![a-z])\]?")]
    private static partial Regex MarkedMissing();

    [GeneratedRegex(@"(?:elektronik|e-)\s*imzali|imza[^:|;,\r\n]{0,40}:\s*mevcut")]
    private static partial Regex Signed();

    // Any signature line that does not say it is signed, including a blank one, with or without a colon.
    // A signature date line says nothing either way.
    [GeneratedRegex(@"imza(?!li)(?![^:|;,\r\n]{0,40}tarih)[^:|;,\r\n]{0,40}:(?![ \t]*(?:mevcut|var(?![a-z])|elektronik|e-imza))|imza[a-z]*[ \t]*(?:[_.]{3,}|\[?(?:eksik|yok)(?![a-z]))|imzasi[ \t]*\r?$|imzasiz", RegexOptions.Multiline)]
    private static partial Regex Unsigned();

    public static DocumentFacts Read(string text, DateOnly today)
    {
        var folded = TurkishText.Fold(text);

        string? Value(Regex regex) =>
            regex.Match(folded) is { Success: true } m ? text.Substring(m.Groups[1].Index, m.Groups[1].Length) : null;

        // Only the most specific label counts: if it cannot be read, a less specific amount is not a stand-in.
        var (amountLabel, amountMatch) = AmountLabels
            .Select(label => (label, match: Regex.Match(folded, Regex.Escape(label) + @"\s*:\s*([^|\r\n]+)")))
            .FirstOrDefault(x => x.match.Success);
        var amount = amountMatch is null ? null : ParseAmount(AmountValue().Match(amountMatch.Groups[1].Value).Groups["number"].Value);
        // With several different limits, code cannot tell which one applies to the amount.
        var limits = Limit().Matches(folded).Select(m => ParseAmount(m.Groups[1].Value)).Distinct().ToList();
        var limit = limits.Count == 1 ? limits[0] : null;

        var problems = new List<string>();
        if (amountMatch is not null && amount is null)
        {
            var written = text.Substring(amountMatch.Groups[1].Index, amountMatch.Groups[1].Length).Trim();
            problems.Add($"Could not read the amount '{written}'.");
        }

        var exceeds = amount > limit;
        if (exceeds)
        {
            problems.Add($"The amount ({Money(amount!.Value)}) is higher than the coverage limit ({Money(limit!.Value)}).");
        }

        // Above every one of several limits is over the limit whichever applies.
        if (limits.Count > 1 && limits.All(l => l is not null) && amount > limits.Max())
        {
            exceeds = true;
            problems.Add($"The amount ({Money(amount!.Value)}) is higher than every coverage limit in the document.");
        }

        if (Period().Match(folded) is { Success: true } period)
        {
            var start = ParseDate(period.Groups[1].Value, problems);
            var end = ParseDate(period.Groups[2].Value, problems);
            if (end < start)
            {
                problems.Add("The policy period ends before it starts.");
            }
            else if (end < today)
            {
                problems.Add($"The policy period ended on {end:yyyy-MM-dd}.");
            }
        }

        var dates = new Dictionary<string, DateOnly>();
        foreach (Match m in LabelledDate().Matches(folded))
        {
            if (ParseDate(m.Groups[2].Value, problems) is { } date)
            {
                dates.TryAdd(m.Groups[1].Value, date);
                if (date > today)
                {
                    problems.Add($"A date is in the future: {date:yyyy-MM-dd}.");
                }
            }
        }

        if (dates.TryGetValue("olay", out var incident) && dates.TryGetValue("ihbar", out var reported) && reported < incident)
        {
            problems.Add("The claim was reported before the incident happened.");
        }

        foreach (Match m in MarkedMissing().Matches(folded))
        {
            problems.Add($"The document marks this as missing: '{text.Substring(m.Index, m.Length).Trim()}'.");
        }

        return new DocumentFacts(
            Value(Policy()),
            Value(Claim()),
            amount,
            limit,
            Signed().IsMatch(folded) && !Unsigned().IsMatch(folded),
            problems.Distinct().ToList(),
            exceeds,
            amount is not null && amountLabel != PremiumLabel,
            folded.Contains("limit", StringComparison.Ordinal) || folded.Contains("teminat", StringComparison.Ordinal),
            folded.Contains("fatura", StringComparison.Ordinal) || folded.Contains("invoice", StringComparison.Ordinal));
    }

    /// <summary>True when the text the model returned really is in the document.</summary>
    public static bool Contains(string documentText, string value) =>
        TurkishText.Fold(documentText).Contains(TurkishText.Fold(value.Trim()), StringComparison.Ordinal);

    /// <summary>True when a finding from the model is disproved by what code read.</summary>
    public bool Disproves(string finding, bool isPolicyDocument)
    {
        var f = finding.ToLowerInvariant();
        var saysMissing = f.Contains("missing") || f.Contains("not provided") || f.Contains("not present");

        if (saysMissing && f.Contains("signature") && IsSigned)
        {
            return true;
        }

        if (saysMissing && (f.Contains("policy number") || f.Contains("policynumber")) && PolicyNumber is not null)
        {
            return true;
        }

        // A policy document has no claim yet.
        if (saysMissing && (f.Contains("claim number") || f.Contains("claimnumber")) && (ClaimNumber is not null || isPolicyDocument))
        {
            return true;
        }

        // A tax number is only mandatory on invoices.
        if (saysMissing && (f.Contains("vkn") || f.Contains("tax id")) && !MentionsInvoice)
        {
            return true;
        }

        if (!f.Contains("exceed") || !f.Contains("limit"))
        {
            return false;
        }

        // Dropping a true finding is worse than keeping a false one, so this needs proof: the document says
        // nothing about coverage, it is a policy with no claim on it, or the claimed amount is within the limit.
        return !MentionsCoverage
            || (isPolicyDocument && ClaimNumber is null && !AmountIsClaim)
            || (AmountIsClaim && AmountTry <= CoverageLimitTry);
    }

    // The number within a labelled value: without the currency, a ",-" ending or whatever follows the currency.
    [GeneratedRegex(@"^\s*(?:(?:tl|try|₺)\s*)?(?<number>.*?)\s*(?:[.,]-)?\s*(?:(?:tl|try)(?![a-z])|₺|$)")]
    private static partial Regex AmountValue();

    // Dots group thousands in threes and a comma marks decimals.
    [GeneratedRegex(@"^(?:\d{1,3}(?:\.\d{3})+|\d+)(?:,\d{1,2})?$")]
    private static partial Regex TurkishAmount();

    /// <summary>Reads Turkish notation only; anything else is left unread rather than guessed.</summary>
    private static decimal? ParseAmount(string value)
    {
        var trimmed = value.Trim('.', ',');
        if (!TurkishAmount().IsMatch(trimmed))
        {
            return null;
        }

        var normalized = trimmed.Replace(".", string.Empty).Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            ? amount
            : null;
    }

    private static DateOnly? ParseDate(string value, List<string> problems)
    {
        if (DateOnly.TryParseExact(value, "d.M.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return date;
        }

        problems.Add($"'{value}' is not a real date.");
        return null;
    }

    private static string Money(decimal value) => value.ToString("#,0.##", CultureInfo.GetCultureInfo("tr-TR")) + " TL";
}
