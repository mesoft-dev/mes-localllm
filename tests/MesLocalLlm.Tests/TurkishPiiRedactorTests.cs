using MesLocalLlm.Infrastructure.Services;

namespace MesLocalLlm.Tests;

public sealed class TurkishPiiRedactorTests
{
    private readonly TurkishPiiRedactor _redactor = new();

    [Fact]
    public void Redact_MasksLabelledNamesAndHealthDetails_Everywhere()
    {
        const string input = """
            {"findings":["Zeynep Kaya did not sign","Kaya is the insured"]}
            Hasta Adı Soyadı: Zeynep Kaya | TCKN: 98765432109
            Hastane: Ozel Marmara Tip Merkezi | Tarih: 11.03.2026
            Tanı Kodu (ICD-10): M54.5 - Bel Agrisi
            Sigortali Imzasi: Mevcut
            """;

        var result = _redactor.Redact(input).RedactedText;

        Assert.DoesNotContain("Zeynep", result);
        Assert.DoesNotContain("Kaya", result);
        Assert.DoesNotContain("Marmara", result);
        Assert.DoesNotContain("Bel Agrisi", result);
        Assert.Contains("Tarih: 11.03.2026", result);
        Assert.Contains("Sigortali Imzasi: Mevcut", result);
    }

    [Theory]
    [InlineData("Sigortali: Ahmet Yilmaz TC Kimlik No: 12345678901")]
    [InlineData("Sigortali: Ahmet Yilmaz Adres: Istanbul")]
    [InlineData("Sigortali: Ahmet Yilmaz Ruhsat Sahibi: kendisi")]
    [InlineData("Sigortali: Ahmet YilmazTelefon: yok")]
    [InlineData("Sigortali: Ahmet Yilmaz - Adres: Istanbul")]
    [InlineData("Hasta: Ahmet O’Yilmaz")]
    [InlineData("Sigortali: Kâmil Yilmaz / Istanbul")]
    public void Redact_MasksNames_WhenOtherTextShareTheLine(string input)
    {
        var result = _redactor.Redact(input).RedactedText;

        Assert.DoesNotContain("Yilmaz", result);
        Assert.Contains("[REDACTED_NAME]", result);
    }

    [Fact]
    public void Redact_MasksLongHealthLine()
    {
        var diagnosis = string.Join(' ', Enumerable.Repeat("bel agrisi", 20));

        var result = _redactor.Redact($"Teshis: {diagnosis}").RedactedText;

        Assert.Equal("Teshis: [REDACTED_HEALTH]", result);
    }

    [Theory]
    [InlineData("Sigortali: Ayse Nur Fatma Yilmaz Kaya", "Kaya")]
    [InlineData("Sigortali: Anne Smith", "Smith")]
    [InlineData("Sigortali: Ahmet yilmaz", "yilmaz")]
    public void Redact_MasksEveryPartOfAName(string input, string secret) =>
        Assert.DoesNotContain(secret, _redactor.Redact(input).RedactedText);

    [Fact]
    public void Redact_MasksWrappedHealthLines_UpToTheNextField()
    {
        var result = _redactor.Redact("Teshis: Lomber disk hernisi,\nsag bacakta his kaybi\nTarih: 11.03.2026").RedactedText;

        Assert.Equal("Teshis: [REDACTED_HEALTH]\n[REDACTED_HEALTH]\nTarih: 11.03.2026", result);
    }

    [Theory]
    [InlineData("Sigortali: Police No: MSG-1\nPolice kapsami", "Police kapsami")]
    [InlineData("Musteri: Hasar Dosya No: 1\nHasar ozeti", "Hasar ozeti")]
    public void Redact_LeavesOrdinaryWords(string input, string kept) =>
        Assert.Contains(kept, _redactor.Redact(input).RedactedText);

    [Fact]
    public void Redact_MasksTcknIbanPhoneAndEmail()
    {
        const string input = """
            Sigortali: Zeynep Kaya | TCKN: 98765432109
            Telefon: +90 533 555 99 88 | E-posta: zeynep.kaya@example.com
            IBAN: TR12 0001 0017 4556 7890 1234 56
            """;

        var result = _redactor.Redact(input);

        Assert.Equal(5, result.RedactedCount);
        Assert.DoesNotContain("Zeynep", result.RedactedText);
        Assert.Contains("[REDACTED_TCKN]", result.RedactedText);
        Assert.Contains("[REDACTED_IBAN]", result.RedactedText);
        Assert.Contains("[REDACTED_PHONE]", result.RedactedText);
        Assert.Contains("[REDACTED_EMAIL]", result.RedactedText);
        Assert.DoesNotContain("98765432109", result.RedactedText);
        Assert.DoesNotContain("zeynep.kaya@example.com", result.RedactedText);
    }

    [Theory]
    [InlineData("TCKN: 98765432109Telefon", "98765432109")]
    [InlineData("IBANTR12 0001 0017 4556 7890 1234 56Hastane", "7890 1234 56")]
    [InlineData("Telefon: 0532-123-45-67", "123-45-67")]
    [InlineData("Telefon: (0532) 123 45 67", "123 45 67")]
    [InlineData("TCKN: 987 654 321 09", "654 321")]
    [InlineData("TCKN: 987-654-321-09", "654-321")]
    [InlineData("TCKN: 987.654.321.09", "654.321")]
    [InlineData("TCKN: 9 8 7 6 5 4 3 2 1 0 9", "6 5 4 3")]
    [InlineData("IBAN: TR12-0001-0017-4556-7890-1234-56", "7890-1234")]
    [InlineData("Telefon: 532 555 01 10", "555 01 10")]
    [InlineData("Telefon: 5325550110", "5325550110")]
    [InlineData("Telefon: 0090 532 555 01 10", "555 01 10")]
    [InlineData("Telefon: 90 532 555 01 10", "555 01 10")]
    [InlineData("Telefon: +90 (0) 532 555 01 10", "555 01 10")]
    [InlineData("Telefon: (212) 555 01 10", "555 01 10")]
    public void Redact_MasksValuesGluedToTextOrSeparated(string input, string secret)
    {
        var result = _redactor.Redact(input);

        Assert.Equal(1, result.RedactedCount);
        Assert.DoesNotContain(secret, result.RedactedText);
    }

    [Theory]
    [InlineData("Police No: MSG-2026-K-884120 | Tutar: 24.800 TL")]
    [InlineData("Vade: 12.01.2026 - 12.01.2027 | Teminat: 1.450.000 TL")]
    [InlineData("Vade: 12.01.2026-12.01.2027 | Saat: 14:30")]
    public void Redact_NoPii_ReturnsOriginalText(string input)
    {

        var result = _redactor.Redact(input);

        Assert.Equal(0, result.RedactedCount);
        Assert.Equal(input, result.RedactedText);
        Assert.Empty(result.DetectedTypes);
    }

    [Fact]
    public void Redact_MultiWordName_MatchesFullNameBeforePartsAndPreservesBoundaries()
    {
        const string input = """
            Sigortali Adi Soyadi: Zeynep Kaya
            Not: Zeynep Kaya basvuru yapti. Kaya ailesi ve Kayalar Sirketi ile Akkaya Mahallesi incelendi.
            """;

        var result = _redactor.Redact(input);

        Assert.Equal(3, result.RedactedCount);
        Assert.Equal(["NAME"], result.DetectedTypes);
        Assert.Equal("""
            Sigortali Adi Soyadi: [REDACTED_NAME]
            Not: [REDACTED_NAME] basvuru yapti. [REDACTED_NAME] ailesi ve Kayalar Sirketi ile Akkaya Mahallesi incelendi.
            """, result.RedactedText);
    }

    [Fact]
    public void Redact_PunctuatedNames_MaskedEverywhere()
    {
        const string input = """
            Hasta: Ahmet O’Yilmaz
            Sigortali: Ali-Veli Demir
            Ozet: Ahmet O’Yilmaz ve O’Yilmaz soyadli kisi ile Ali-Veli Demir gorustuler.
            """;

        var result = _redactor.Redact(input);

        Assert.DoesNotContain("O’Yilmaz", result.RedactedText);
        Assert.DoesNotContain("Ali-Veli", result.RedactedText);
        Assert.DoesNotContain("Ahmet", result.RedactedText);
        Assert.DoesNotContain("Demir", result.RedactedText);
        Assert.Equal(5, result.RedactedCount);
        Assert.Equal(["NAME"], result.DetectedTypes);
    }

    [Fact]
    public void Redact_AccentedTurkishNames_FoldedAcrossCasingAndDiacritics()
    {
        const string input = """
            Sigortali: Çağla Şahin
            Hasta: İbrahim Öztürk
            Not: CAGLA SAHIN, cagla, sahin, IBRAHIM OZTURK ve ozturk raporda geciyor.
            """;

        var result = _redactor.Redact(input);

        Assert.DoesNotContain("Çağla", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("CAGLA", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Şahin", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sahin", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("İbrahim", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("IBRAHIM", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Öztürk", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ozturk", result.RedactedText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(7, result.RedactedCount);
    }

    [Fact]
    public void Redact_OverlappingNameTokens_LongestSpanWins()
    {
        const string input = """
            Sigortali: Ahmet Mehmet
            Lehtar: Mehmet Yilmaz
            Beyan: Ahmet Mehmet Yilmaz dosyayi teslim etti.
            """;

        var result = _redactor.Redact(input);

        // "Ahmet Mehmet" (12 chars) starts at index 0 of the phrase and wins over "Ahmet",
        // then "Yilmaz" (6 chars) is redacted after it.
        Assert.Contains("Beyan: [REDACTED_NAME] [REDACTED_NAME] dosyayi teslim etti.", result.RedactedText);
        Assert.DoesNotContain("Ahmet", result.RedactedText);
        Assert.DoesNotContain("Mehmet", result.RedactedText);
        Assert.DoesNotContain("Yilmaz", result.RedactedText);
        Assert.Equal(4, result.RedactedCount);
    }

    [Fact]
    public void Redact_LargeDocumentWith30Names_RedactsAllOccurrences()
    {
        var names = new[]
        {
            "Ahmet Yilmaz", "Zeynep Kaya", "Mehmet Demir", "Ayse Celik", "Mustafa Sahin",
            "Fatma Yildiz", "Emre Ozturk", "Elif Aydin", "Burak Arslan", "Selin Dogan",
            "Caner Kilic", "Merve Aslan", "Omer Cetin", "Gamze Kara", "Hakan Koc",
            "Deniz Kurt", "Kamil O’Yilmaz", "Cagla Gunes", "Ibrahim Aksoy", "Umit Polat",
            "Buse Erdogan", "Onur Ozkan", "Derya Simsek", "Kerem Korkmaz", "Esra Yavuz",
            "Tolga Tekin", "Pinar Bulut", "Serkan Karaca", "Nihan Uysal", "Volkan Acar"
        };

        var sb = new System.Text.StringBuilder(110_000);
        for (var i = 0; i < names.Length; i++)
        {
            sb.AppendLine($"Sigortali Adi Soyadi: {names[i]} | TCKN: {10000000001L + i} | Tarih: 11.03.2026");
        }

        var chunk = 0;
        while (sb.Length < 100_000)
        {
            var name = names[chunk % names.Length];
            var parts = name.Split(' ');
            sb.AppendLine($"Police No: MSG-2026-{chunk:D5} | Inceleme notu: {name} dosyasi incelendi. {parts[^1]} tarafindan beyan edilen hasar tutari 12.450 TL olup, eksper raporu uygundur.");
            chunk++;
        }

        var result = _redactor.Redact(sb.ToString());

        Assert.Equal(["NAME", "TCKN"], result.DetectedTypes);
        Assert.True(result.RedactedCount > 1000);
        foreach (var name in names)
        {
            Assert.DoesNotContain(name, result.RedactedText);
            foreach (var part in name.Split(' '))
            {
                Assert.DoesNotContain(part, result.RedactedText);
            }
        }

        Assert.Contains("eksper raporu uygundur.", result.RedactedText);
    }
}
