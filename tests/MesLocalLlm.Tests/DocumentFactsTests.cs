using MesLocalLlm.Core;

namespace MesLocalLlm.Tests;

public sealed class DocumentFactsTests
{
    private static readonly DateOnly Today = new(2026, 12, 14);

    private static DocumentFacts Read(string text) => DocumentFacts.Read(text, Today);

    [Fact]
    public void Read_ValidPolicy_HasNoProblemsAndDisprovesFalseFindings()
    {
        var facts = Read("""
            Poliçe No: MSG-2026-K-884120
            Vade: 12.01.2026 - 12.01.2027
            Teminat Limiti: 1.450.000 TL | Prim Tutari: 24.800 TL
            Onay Durumu: Elektronik İmzalı ve Geçerli
            """);

        Assert.Equal("MSG-2026-K-884120", facts.PolicyNumber);
        Assert.Equal(24800m, facts.AmountTry);
        Assert.Equal(1450000m, facts.CoverageLimitTry);
        Assert.Empty(facts.Problems);
        Assert.True(facts.Disproves("Claimed amount exceeds policy coverage limit", isPolicyDocument: true));
        Assert.True(facts.Disproves("Missing insured signature", isPolicyDocument: true));
        Assert.True(facts.Disproves("Missing claim number", isPolicyDocument: true));
        Assert.True(facts.Disproves("Policy number is missing", isPolicyDocument: true));
        Assert.False(facts.Disproves("Sensitive IBAN data present", isPolicyDocument: true));
    }

    [Fact]
    public void Read_AmountOverLimitAndMissingSignature_AreReported()
    {
        var facts = Read("""
            Hasar Dosya No: HSR-2026-004912 | Police No: MSG-2026-K-884120
            Talep Edilen Toplam Onarim Tutari: 1.620.000 TL
            NOT: police teminat limitini (1.450.000 TL) asmakta
            Eksper Islak/E-Imza: EKSIK
            """);

        Assert.Equal("HSR-2026-004912", facts.ClaimNumber);
        Assert.True(facts.AmountExceedsLimit);
        Assert.False(facts.IsSigned);
        Assert.Equal(2, facts.Problems.Count);
        Assert.False(facts.Disproves("Claimed amount exceeds the coverage limit", isPolicyDocument: false));
    }

    [Fact]
    public void Read_FieldsMarkedMissing_AreReported()
    {
        var facts = Read("Vergi Kimlik No (VKN): [BELIRTILMEMIS]\nPolice No: [EKSIK]\nGenel Toplam: 54.000 TL");

        Assert.Null(facts.PolicyNumber);
        Assert.Equal(54000m, facts.AmountTry);
        Assert.Equal(2, facts.Problems.Count);
    }

    [Fact]
    public void Disproves_ClaimsTheDocumentCannotSupport()
    {
        var claim = Read("Tahmini Hasar Tutari: 42.500 TL");
        Assert.True(claim.Disproves("Claimed amount exceeds policy coverage limit", isPolicyDocument: false));
        Assert.True(claim.Disproves("Missing VKN/tax ID on invoices", isPolicyDocument: false));

        var invoice = Read("Onarim Faturasi\nVKN: [EKSIK]");
        Assert.False(invoice.Disproves("Missing VKN/tax ID on invoices", isPolicyDocument: false));
    }

    [Theory]
    [InlineData("Vade: 12.01.2025 - 12.01.2026")]
    [InlineData("Vade: 12.01.2027 - 12.01.2026")]
    [InlineData("Olay Tarihi: 05.03.2026 | Ihbar Tarihi: 04.03.2026")]
    [InlineData("Fatura Tarihi: 31.02.2026")]
    [InlineData("Olay Tarihi: 01.01.2030")]
    public void Read_BadDates_AreReported(string text) => Assert.Single(Read(text).Problems);

    [Theory]
    [InlineData("Eksper Imzasi: [EKSIK]", 1)]
    [InlineData("Eksper Imzasi:", 0)]
    [InlineData("Eksper Imzasi: ______", 0)]
    [InlineData("Eksper Imza Durumu: EKSIK", 1)]
    [InlineData("Eksper Imzasi EKSIK", 1)]
    [InlineData("Eksper Imzasi ______", 0)]
    [InlineData("Eksper Imzasi", 0)]
    [InlineData("Eksper Imzasi (Islak): EKSIK", 1)]
    [InlineData("Imza/Kase: yok", 1)]
    public void Read_OneUnsignedLine_KeepsTheMissingSignatureFinding(string line, int problems)
    {
        var facts = Read($"Sigortali Imzasi: Mevcut\n{line}");

        Assert.False(facts.IsSigned);
        Assert.Equal(problems, facts.Problems.Count);
        Assert.False(facts.Disproves("Missing adjuster signature", isPolicyDocument: false));
    }

    [Theory]
    [InlineData("Toplam Tutar: 900.000 TL\nPrim Tutari: 24.800 TL\nTeminat Limiti: 500.000 TL")]
    [InlineData("Tahmini Hasar Tutari: 900.000 TL\nTeminat Bedeli: 500.000 TL")]
    public void Disproves_KeepsOverLimitFinding_WhenItCannotBeProvedWrong(string text) =>
        Assert.False(Read(text).Disproves("Claimed amount exceeds the coverage limit", isPolicyDocument: false));

    [Theory]
    [InlineData("42500.50")]
    [InlineData("54,000.00")]
    public void Read_NonTurkishNumber_IsLeftUnread(string amount)
    {
        var facts = Read($"Genel Toplam: {amount} TL\nPrim Tutari: 100 TL");

        Assert.Null(facts.AmountTry);
    }

    [Fact]
    public void Read_SeveralDifferentLimits_AreNotCompared()
    {
        var facts = Read("Ikame Arac Teminat Limiti: 5.000 TL\nTeminat Limiti: 1.450.000 TL\nTahmini Hasar Tutari: 42.500 TL");

        Assert.Null(facts.CoverageLimitTry);
        Assert.False(facts.AmountExceedsLimit);
        Assert.False(facts.Disproves("Claimed amount exceeds the coverage limit", isPolicyDocument: false));
    }

    [Fact]
    public void Read_UnreadableAmount_IsReported() =>
        Assert.Contains("1,620,000.00", Assert.Single(Read("Genel Toplam: 1,620,000.00 TL").Problems));

    [Fact]
    public void Read_CompleteSignature_IsNotReportedMissing() => Assert.Empty(Read("Imza Durumu: Eksiksiz").Problems);

    [Fact]
    public void Read_AmountOverEveryLimit_IsReported()
    {
        var facts = Read("Ikame Arac Teminat Limiti: 5.000 TL\nTeminat Limiti: 1.450.000 TL\nGenel Toplam: 1.620.000 TL");

        Assert.True(facts.AmountExceedsLimit);
        Assert.Single(facts.Problems);
    }

    [Theory]
    [InlineData("1.620.000,- TL")]
    [InlineData("1 620 000 TL")]
    public void Read_OtherWaysOfWritingAnAmount_AreNotSkippedSilently(string amount) =>
        Assert.Single(Read($"Teminat Limiti: 1.450.000 TL\nGenel Toplam: {amount}").Problems);

    [Fact]
    public void Contains_RejectsNumbersTheDocumentDoesNotHave()
    {
        Assert.True(DocumentFacts.Contains("Dosya: ABC-123", "abc-123"));
        Assert.False(DocumentFacts.Contains("Dosya: ABC-123", "XYZ-999"));
    }
}
