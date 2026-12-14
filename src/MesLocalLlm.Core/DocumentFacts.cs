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
    bool MentionsLimit,
    bool MentionsInvoice)
{
    // Most specific first: a document can carry several amounts.
    private static readonly string[] AmountLabels =
    [
        "talep edilen toplam onarim tutari", "genel toplam", "tahmini hasar tutari",
        "talep edilen tutar", "tahmini tutar", "prim tutari"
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

    [GeneratedRegex(@"imza[a-z]*\s*:\s*(?:eksik|yok)|imzasiz|(?:vkn|vergi kimlik no)[^:\r\n]*:\s*\[?(?:eksik|belirtilmemis|yok)\]?|police\s*no\s*:\s*\[?(?:eksik|belirtilmemis|yok)\]?")]
    private static partial Regex MarkedMissing();

    [GeneratedRegex(@"(?:elektronik|e-)\s*imzali|imza[a-z]*\s*:\s*mevcut")]
    private static partial Regex Signed();

    [GeneratedRegex(@"imza[a-z]*\s*:\s*(?:eksik|yok)|imzasiz")]
    private static partial Regex Unsigned();

    public static DocumentFacts Read(string text, DateOnly today)
    {
        var folded = TurkishText.Fold(text);

        string? Value(Regex regex) =>
            regex.Match(folded) is { Success: true } m ? text.Substring(m.Groups[1].Index, m.Groups[1].Length) : null;

        var amount = AmountLabels
            .Select(label => Regex.Match(folded, Regex.Escape(label) + @"\s*:\s*([\d.,]+)\s*(?:tl|try)"))
            .Where(m => m.Success)
            .Select(m => ParseAmount(m.Groups[1].Value))
            .FirstOrDefault(a => a is not null);
        var limit = Limit().Match(folded) is { Success: true } l ? ParseAmount(l.Groups[1].Value) : null;

        var problems = new List<string>();
        var exceeds = amount > limit;
        if (exceeds)
        {
            problems.Add($"The amount ({Money(amount!.Value)}) is higher than the coverage limit ({Money(limit!.Value)}).");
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
            folded.Contains("limit", StringComparison.Ordinal),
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

        // "Exceeds the limit" cannot be true of a document that states no limit, or whose amount is within it.
        return f.Contains("exceed") && f.Contains("limit") && (!MentionsLimit || AmountTry <= CoverageLimitTry);
    }

    /// <summary>Turkish notation: dots group thousands and a comma marks decimals.</summary>
    private static decimal? ParseAmount(string value)
    {
        var normalized = value.Trim('.', ',').Replace(".", string.Empty).Replace(',', '.');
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
