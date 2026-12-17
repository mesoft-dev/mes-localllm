namespace MesLocalLlm.Core;

public static class TurkishText
{
    /// <summary>
    /// Lower-cases and drops Turkish accents so one pattern matches every spelling. Each character maps to
    /// exactly one character, so positions in the result are positions in the original.
    /// </summary>
    public static string Fold(string text) => string.Create(text.Length, text, static (span, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            span[i] = source[i] switch
            {
                'ç' or 'Ç' => 'c',
                'ğ' or 'Ğ' => 'g',
                'ı' or 'İ' => 'i',
                'ö' or 'Ö' => 'o',
                'ş' or 'Ş' => 's',
                'ü' or 'Ü' => 'u',
                var c => char.ToLowerInvariant(c)
            };
        }
    });
}
