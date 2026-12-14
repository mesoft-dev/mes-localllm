using System.Text.RegularExpressions;
using MesLocalLlm.Core;
using MesLocalLlm.Core.Interfaces;

namespace MesLocalLlm.Infrastructure.Services;

/// <summary>
/// Redacts Turkish personal identifiable information (KVKK) before any optional Frontier LLM call.
/// Covers: TCKN (11-digit ID), Turkish IBAN, Turkish phone numbers, email addresses, and the names and
/// health details that follow a known label. Names and health details in free text are not found.
/// </summary>
public sealed partial class TurkishPiiRedactor : IPiiRedactor
{
    // Numbers are delimited by "no adjacent digit" rather than \b: PDF text can glue labels onto values.
    // Digit groups may be written with spaces, dots or hyphens.
    [GeneratedRegex(@"TR[\s.-]?\d{2}(?:[\s.-]?\d{4}){5}[\s.-]?\d{2}(?!\d)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex IbanRegex();

    // The second form covers dotted 3-3-3-2 grouping; dots are otherwise left alone so dates are not masked.
    [GeneratedRegex(@"(?<!\d)(?:[1-9](?:[\s-]?\d){10}|[1-9]\d{2}\.\d{3}\.\d{3}\.\d{2})(?!\d)", RegexOptions.Compiled)]
    private static partial Regex TcknRegex();

    // Without a 0 / +90 / 0090 prefix, only mobiles (5xx) and bracketed area codes count as phone numbers.
    [GeneratedRegex(@"(?<!\d)(?:(?:\+90|0090|90|0)[\s.-]?(?:\(0\)[\s.-]?)?\(?[2-58]\d{2}\)?|\(?5\d{2}\)?|\([2-4]\d{2}\))[\s.-]?\d{3}[\s.-]?\d{2}[\s.-]?\d{2}(?!\d)", RegexOptions.Compiled)]
    private static partial Regex PhoneRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled)]
    private static partial Regex EmailRegex();

    // Matched against accent-folded text; "value" is what gets masked.
    [GeneratedRegex(@"(?<![a-z])(?:sigortali(?: adi(?: soyadi)?)?|sigorta ettiren|hasta(?: adi(?: soyadi)?)?|ad[i]? soyad[i]?|eksper adi|musteri(?: adi)?|lehtar)[ \t]*:[ \t]*(?<value>[a-z][a-z .'-]{1,59}?)(?=[ \t]*(?:[|;,(\[\d]|tckn|telefon|\r|$))", RegexOptions.Multiline)]
    private static partial Regex NameFieldRegex();

    [GeneratedRegex(@"(?<![a-z])(?:tani(?: kodu)?(?: \(icd-10\))?|teshis|talep edilen islem|hastane)[ \t]*:[ \t]*(?<value>[^|\r\n]{2,120}?)(?=[ \t]*(?:[|\r]|$))", RegexOptions.Multiline)]
    private static partial Regex HealthFieldRegex();

    public PiiRedactionResult Redact(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new PiiRedactionResult(string.Empty, 0, []);
        }

        var count = 0;
        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var result = IbanRegex().Replace(text, _ =>
        {
            count++;
            types.Add("IBAN");
            return "[REDACTED_IBAN]";
        });

        result = EmailRegex().Replace(result, _ =>
        {
            count++;
            types.Add("EMAIL");
            return "[REDACTED_EMAIL]";
        });

        result = PhoneRegex().Replace(result, _ =>
        {
            count++;
            types.Add("PHONE");
            return "[REDACTED_PHONE]";
        });

        result = TcknRegex().Replace(result, _ =>
        {
            count++;
            types.Add("TCKN");
            return "[REDACTED_TCKN]";
        });

        // Last, so that an e-mail address containing a name has already been masked as a whole.
        result = RedactLabelledFields(result, types, ref count);

        return new PiiRedactionResult(result, count, types.Order().ToList());
    }

    private static string RedactLabelledFields(string text, HashSet<string> types, ref int count)
    {
        var folded = TurkishText.Fold(text);
        var spans = new List<(int Start, int Length, string Type)>();

        foreach (Match m in HealthFieldRegex().Matches(folded))
        {
            spans.Add((m.Groups["value"].Index, m.Groups["value"].Length, "HEALTH"));
        }

        // A name found once is masked wherever it appears, whole or in part.
        var names = NameFieldRegex().Matches(folded).Select(m => m.Groups["value"].Value.Trim()).ToList();
        var parts = names.SelectMany(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 3);
        foreach (var name in names.Concat(parts).Distinct().OrderByDescending(n => n.Length))
        {
            foreach (Match m in Regex.Matches(folded, $@"(?<![a-z]){Regex.Escape(name)}(?![a-z])"))
            {
                spans.Add((m.Index, m.Length, "NAME"));
            }
        }

        var result = new System.Text.StringBuilder();
        var end = 0;
        foreach (var (start, length, type) in spans.OrderBy(s => s.Start).ThenByDescending(s => s.Length))
        {
            if (start < end)
            {
                continue;
            }

            result.Append(text, end, start - end).Append("[REDACTED_").Append(type).Append(']');
            end = start + length;
            count++;
            types.Add(type);
        }

        return result.Append(text, end, text.Length - end).ToString();
    }
}
