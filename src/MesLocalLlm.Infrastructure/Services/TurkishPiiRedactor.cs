using System.Text.RegularExpressions;
using MesLocalLlm.Core.Interfaces;

namespace MesLocalLlm.Infrastructure.Services;

/// <summary>
/// Redacts Turkish personal identifiable information (KVKK) before any optional Frontier LLM call.
/// Covers: TCKN (11-digit ID), Turkish IBAN, Turkish phone numbers, and email addresses.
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

        return new PiiRedactionResult(result, count, types.Order().ToList());
    }
}
