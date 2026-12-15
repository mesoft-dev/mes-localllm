

using MesLocalLlm.Core;
using MesLocalLlm.Core.Enums;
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
    public void LoginThrottle_AllowsFiveAttemptsThenLocksAndClearsOnSuccess()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++)
        {
            Assert.True(throttle.TryBeginAttempt(i % 2 == 0 ? "Admin" : "ADMIN", out _));
        }

        Assert.False(throttle.TryBeginAttempt("admin", out var remaining));
        Assert.True(remaining > TimeSpan.FromMinutes(4));
        Assert.True(throttle.TryBeginAttempt("someone-else", out _));

        throttle.RecordSuccess("admin");
        Assert.True(throttle.TryBeginAttempt("admin", out _));
    }

    [Fact]
    public void LoginThrottle_LockFromOneAddressDoesNotLockOutAnother()
    {
        var throttle = new LoginThrottle();
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++)
        {
            throttle.TryBeginAttempt("admin", "10.0.0.66", out _);
        }

        Assert.False(throttle.TryBeginAttempt("admin", "10.0.0.66", out _));
        Assert.True(throttle.TryBeginAttempt("admin", "127.0.0.1", out _));
    }

    [Fact]
    public void LoginThrottle_ParallelAttemptsCannotPassTheLimit()
    {
        var throttle = new LoginThrottle();
        var allowed = 0;

        // Like a burst of login requests that all arrive before any password check has finished.
        Parallel.For(0, 500, new ParallelOptions { MaxDegreeOfParallelism = 16 }, attempt =>
        {
            if (throttle.TryBeginAttempt("admin", out _))
            {
                Interlocked.Increment(ref allowed);
            }
        });

        Assert.Equal(LoginThrottle.MaxAttempts, allowed);
    }

    [Fact]
    public void LoginThrottle_StartsCountingAgainWhenTheLockRunsOut()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++) throttle.TryBeginAttempt("admin", out _);
        Assert.False(throttle.TryBeginAttempt("admin", out _));

        clock.Now += LoginThrottle.LockTime + TimeSpan.FromSeconds(1);

        for (var i = 0; i < LoginThrottle.MaxAttempts; i++)
        {
            Assert.True(throttle.TryBeginAttempt("admin", out _));
        }

        Assert.False(throttle.TryBeginAttempt("admin", out _));
    }

    [Theory]
    [InlineData(RiskLevel.High, ComplianceStatus.Compliant, 0, true)]
    [InlineData(RiskLevel.Low, ComplianceStatus.NonCompliant, 0, true)]
    [InlineData(RiskLevel.Low, ComplianceStatus.Compliant, 1, true)]
    [InlineData(RiskLevel.Medium, ComplianceStatus.NeedsReview, 0, false)]
    [InlineData(RiskLevel.Low, ComplianceStatus.Compliant, 0, false)]
    public void WhyApprovalNeedsNote_CoversRiskVerdictAndUnreadPages(RiskLevel risk, ComplianceStatus compliance, int unread, bool needsNote) =>
        Assert.Equal(needsNote, DocumentChecks.WhyApprovalNeedsNote(risk, compliance, unread, ReadableText) is not null);

    [Fact]
    public void WhyApprovalNeedsNote_WhenNoTextCouldBeRead()
    {
        // Documents from before page counting have UnreadPages = 0 even when nothing was read.
        Assert.NotNull(DocumentChecks.WhyApprovalNeedsNote(RiskLevel.Low, ComplianceStatus.Compliant, 0, ""));
    }

    private const string ReadableText = "Police No: MSG-2026-K-884120, sigortali bilgileri ve teminatlar.";

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("  \n ", true)]
    [InlineData("Sayfa 2", true)]
    [InlineData("Police No: MSG-2026-K-884120", false)]
    public void IsBlankPage_SeparatesScansFromRealPages(string text, bool blank) =>
        Assert.Equal(blank, DocumentChecks.IsBlankPage(text));

    [Fact]
    public void ScannedPages_SkipsBlankPagesWithoutImages()
    {
        var result = new PdfExtractionResult("", 3, ["Police No: MSG-2026-K-884120", "", "Sayfa 3"], [false, false, true]);

        Assert.Equal([3], result.ScannedPages());
    }

    [Fact]
    public void ScannedPages_TreatsEveryBlankPageAsAScanWhenImagesAreUnknown()
    {
        var result = new PdfExtractionResult("", 2, ["", "Police No: MSG-2026-K-884120"]);

        Assert.Equal([1], result.ScannedPages());
    }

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
