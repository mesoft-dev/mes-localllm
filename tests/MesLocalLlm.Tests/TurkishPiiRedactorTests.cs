using MesLocalLlm.Infrastructure.Services;

namespace MesLocalLlm.Tests;

public sealed class TurkishPiiRedactorTests
{
    private readonly TurkishPiiRedactor _redactor = new();

    [Fact]
    public void Redact_MasksTcknIbanPhoneAndEmail()
    {
        const string input = """
            Sigortali: Zeynep Kaya | TCKN: 98765432109
            Telefon: +90 533 555 99 88 | E-posta: zeynep.kaya@example.com
            IBAN: TR12 0001 0017 4556 7890 1234 56
            """;

        var result = _redactor.Redact(input);

        Assert.Equal(4, result.RedactedCount);
        Assert.Contains("[REDACTED_TCKN]", result.RedactedText);
        Assert.Contains("[REDACTED_IBAN]", result.RedactedText);
        Assert.Contains("[REDACTED_PHONE]", result.RedactedText);
        Assert.Contains("[REDACTED_EMAIL]", result.RedactedText);
        Assert.DoesNotContain("98765432109", result.RedactedText);
        Assert.DoesNotContain("zeynep.kaya@example.com", result.RedactedText);
    }

    [Fact]
    public void Redact_NoPii_ReturnsOriginalText()
    {
        const string input = "Police No: MSG-2026-K-884120 | Tutar: 24.800 TL";

        var result = _redactor.Redact(input);

        Assert.Equal(0, result.RedactedCount);
        Assert.Equal(input, result.RedactedText);
        Assert.Empty(result.DetectedTypes);
    }
}
