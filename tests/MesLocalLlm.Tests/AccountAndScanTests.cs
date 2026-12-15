

using MesLocalLlm.Core;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;

namespace MesLocalLlm.Tests;

public sealed class AccountAndScanTests
{
    [Fact]
    public void PasswordHasher_AcceptsTheRightPasswordOnly()
    {
        var stored = PasswordHasher.Hash("correct horse battery");

        Assert.True(PasswordHasher.Verify("correct horse battery", stored));
        Assert.False(PasswordHasher.Verify("correct horse batterY", stored));
        Assert.DoesNotContain("correct horse", stored);
        Assert.NotEqual(stored, PasswordHasher.Hash("correct horse battery"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a hash")]
    [InlineData("pbkdf2-sha256$600000$!!!$???")]
    public void PasswordHasher_RejectsDamagedHashes(string stored) =>
        Assert.False(PasswordHasher.Verify("anything", stored));

    [Fact]
    public void LoginThrottle_LocksAfterFiveFailuresAndClearsOnSuccess()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < 4; i++) throttle.RecordFailure("Admin");
        Assert.False(throttle.IsLocked("admin", out _));

        throttle.RecordFailure("ADMIN");
        Assert.True(throttle.IsLocked("admin", out var remaining));
        Assert.True(remaining > TimeSpan.FromMinutes(4));
        Assert.False(throttle.IsLocked("someone-else", out _));

        throttle.RecordSuccess("admin");
        Assert.False(throttle.IsLocked("admin", out _));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  \n ", true)]
    [InlineData("Sayfa 2", true)]
    [InlineData("Police No: MSG-2026-K-884120", false)]
    public void IsBlankPage_SeparatesScansFromRealPages(string text, bool blank) =>
        Assert.Equal(blank, DocumentChecks.IsBlankPage(text));

    [Fact]
    public void JoinPages_MarksEveryPageButTheFirst()
    {
        var text = PdfExtractionResult.JoinPages(["first page text", "second page text", "third page text"]);

        Assert.StartsWith("first page text", text);
        Assert.Contains("--- Page 2 ---", text);
        Assert.Contains("--- Page 3 ---", text);
        Assert.DoesNotContain("--- Page 1 ---", text);
        Assert.True(DocumentChecks.HasReadableText(text));
    }
}
