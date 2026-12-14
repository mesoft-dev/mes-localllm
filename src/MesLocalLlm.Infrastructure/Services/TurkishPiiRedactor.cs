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
    [GeneratedRegex(@"(?<![a-z])(?:sigortali(?: adi(?: soyadi)?)?|sigorta ettiren|hasta(?: adi(?: soyadi)?)?|ad[i]? soyad[i]?|eksper adi|musteri(?: adi)?|lehtar)[ \t]*:[ \t]*(?<value>\p{L}[\p{L} .'’‘-]{1,79})", RegexOptions.Multiline)]
    private static partial Regex NameFieldRegex();

    [GeneratedRegex(@"(?<![a-z])(?:tani(?: kodu)?(?: \(icd-10\))?|teshis|talep edilen islem|hastane)[ \t]*:[ \t]*(?<value>[^|\r\n]{2,}?)(?=[ \t]*(?:[|\r]|$))", RegexOptions.Multiline)]
    private static partial Regex HealthFieldRegex();

    // A line that starts a new field or page, so it does not continue the value above it.
    [GeneratedRegex(@"^\s*(?:[\p{L} ()/.\-]{2,40}:|--- page )")]
    private static partial Regex NewFieldLine();

    // Second words that show the first one belonged to a label, as in "Police No" or "Hasar Dosya".
    private static readonly HashSet<string> LabelSecondWords = ["no", "numarasi", "dosya", "kimlik", "kodu", "tarihi", "yeri"];

    // Words that start the next field when two fields share a line.
    private static readonly HashSet<string> NextFieldWords =
    [
        "tc", "t.c", "t.c.", "tckn", "kimlik", "telefon", "tel", "gsm", "cep", "adres", "adresi", "e-posta", "eposta",
        "email", "e-mail", "iban", "police", "plaka", "dogum", "vergi", "vkn", "imza", "imzasi", "tarih", "tarihi",
        "hasar", "musteri", "sigortali", "hasta", "baba", "anne", "meslek", "cinsiyet", "uyruk", "lisans", "no"
    ];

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
            spans.AddRange(WrappedLines(folded, m.Index + m.Length).Select(line => (line.Index, line.Length, "HEALTH")));
        }

        // A name found once is masked wherever it appears, whole or in part.
        var names = new List<string>();
        foreach (Match m in NameFieldRegex().Matches(folded))
        {
            var found = ReadName(folded, m.Groups["value"]);
            if (found.Length >= 2)
            {
                // Masked here even if glued to the next label, which the search below would not match.
                spans.Add((m.Groups["value"].Index, found.Length, "NAME"));
                names.Add(found);
            }
        }

        var parts = names.SelectMany(n => n.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length >= 3);
        foreach (var name in names.Concat(parts).Distinct().OrderByDescending(n => n.Length))
        {
            foreach (Match m in Regex.Matches(folded, $@"(?<!\p{{L}}){Regex.Escape(name)}(?!\p{{L}})"))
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

    /// <summary>The lines a wrapped value continues on, up to the next field, blank line or column break.</summary>
    private static IEnumerable<(int Index, int Length)> WrappedLines(string folded, int valueEnd)
    {
        var newline = folded.IndexOf('\n', valueEnd);
        if (newline < 0 || !string.IsNullOrWhiteSpace(folded[valueEnd..newline]))
        {
            yield break;
        }

        for (var start = newline + 1; start < folded.Length;)
        {
            var end = folded.IndexOf('\n', start);
            end = end < 0 ? folded.Length : end;
            var line = folded[start..end].TrimEnd();
            if (line.Length == 0 || line.Contains('|') || NewFieldLine().IsMatch(line))
            {
                yield break;
            }

            yield return (start, line.Length);
            start = end + 1;
        }
    }

    /// <summary>
    /// Cuts what follows a name label down to the name. It prefers masking too much to missing part of a name.
    /// </summary>
    private static string ReadName(string folded, Group value)
    {
        var text = value.Value;

        // PDF text can glue the next label onto the name.
        var cut = false;
        foreach (var glued in new[] { "tckn", "telefon" })
        {
            var at = text.IndexOf(glued, StringComparison.Ordinal);
            if (at >= 0)
            {
                text = text[..at];
                cut = true;
            }
        }

        // Positions are kept so that the result is exactly the start of the captured value.
        var words = Regex.Matches(text, @"\S+").ToList();
        var beforeLabel = !cut && folded.AsSpan(value.Index + value.Length).StartsWith(":");

        // An empty field followed by the next one, as in "Sigortali: Police No: ...".
        if (beforeLabel && words.Count > 0 && NextFieldWords.Contains(words[0].Value)
            && (words.Count == 1 || NextFieldWords.Contains(words[1].Value) || LabelSecondWords.Contains(words[1].Value)))
        {
            return string.Empty;
        }

        // The first word is always part of the name: "Anne" is a field word and also a name.
        var keep = words.Count > 1 ? words.FindIndex(1, w => NextFieldWords.Contains(w.Value)) : -1;
        if (keep < 0)
        {
            // Before an unknown label, at least the last word is not part of the name.
            keep = beforeLabel && words.Count > 1 ? words.Count - 1 : words.Count;
        }

        return keep == 0 ? string.Empty : text[..(words[keep - 1].Index + words[keep - 1].Length)].TrimEnd(' ', '.', '-', '\'');
    }
}
