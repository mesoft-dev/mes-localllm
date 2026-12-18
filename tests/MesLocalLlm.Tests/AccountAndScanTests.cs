

using MesLocalLlm.Core;
using MesLocalLlm.Core.Enums;
using MesLocalLlm.Core.Interfaces;
using MesLocalLlm.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;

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
    public void LoginThrottle_ParallelAttemptsCannotPassTheLimit_WhenTheTableIsAtItsCap()
    {
        // The cap, sweep and eviction paths run inside the same lock: parallel bursts on several names
        // that fill the table exactly must still each stop at the limit.
        const int names = 8;
        var throttle = new LoginThrottle(maxEntries: names);
        var allowed = new int[names];

        Parallel.For(0, names * 200, new ParallelOptions { MaxDegreeOfParallelism = 16 }, attempt =>
        {
            var name = attempt % names;
            if (throttle.TryBeginAttempt($"user{name}", "10.0.0.1", out _))
            {
                Interlocked.Increment(ref allowed[name]);
            }
        });

        Assert.All(allowed, count => Assert.Equal(LoginThrottle.MaxAttempts, count));
        Assert.Equal(names, throttle.TrackedEntryCount);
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

    [Fact]
    public void LoginThrottle_SweepsExpiredLockoutsAndStaleAttempts()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);

        // Lock one user and record a single failed attempt for another.
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++) throttle.TryBeginAttempt("locked-user", "127.0.0.1", out _);
        throttle.TryBeginAttempt("stale-user", "127.0.0.1", out _);
        Assert.Equal(2, throttle.TrackedEntryCount);

        // Past LockTime, the expired lockout is swept while the recent failed attempt remains.
        clock.Now += LoginThrottle.LockTime + TimeSpan.FromSeconds(1);
        Assert.True(throttle.TryBeginAttempt("trigger-1", "127.0.0.1", out _));
        Assert.Equal(2, throttle.TrackedEntryCount); // stale-user + trigger-1

        // Past idle expiration, stale-user and trigger-1 are swept too.
        clock.Now += LoginThrottle.DefaultIdleExpiration + TimeSpan.FromSeconds(1);
        Assert.True(throttle.TryBeginAttempt("trigger-2", "127.0.0.1", out _));
        Assert.Equal(1, throttle.TrackedEntryCount);
    }

    [Fact]
    public void LoginThrottle_ResetsStaleAttemptCountAfterIdleExpiration()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < LoginThrottle.MaxAttempts - 1; i++)
        {
            Assert.True(throttle.TryBeginAttempt("alice", "127.0.0.1", out _));
        }

        clock.Now += LoginThrottle.DefaultIdleExpiration + TimeSpan.FromSeconds(1);

        // Stale attempts expired, so alice gets a fresh set of MaxAttempts before locking.
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++)
        {
            Assert.True(throttle.TryBeginAttempt("alice", "127.0.0.1", out _));
        }

        Assert.False(throttle.TryBeginAttempt("alice", "127.0.0.1", out _));
    }

    [Fact]
    public void LoginThrottle_EvictsOldestLockoutWhenAllEntriesAreLocked()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock, maxEntries: 2);

        for (var i = 0; i < LoginThrottle.MaxAttempts; i++) throttle.TryBeginAttempt("first", "10.0.0.1", out _);
        clock.Now += TimeSpan.FromSeconds(10);
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++) throttle.TryBeginAttempt("second", "10.0.0.1", out _);

        Assert.Equal(2, throttle.TrackedEntryCount);

        clock.Now += TimeSpan.FromSeconds(10);
        Assert.True(throttle.TryBeginAttempt("third", "10.0.0.1", out _));
        Assert.Equal(2, throttle.TrackedEntryCount);
        // Second (newer lockout) remains locked, while first (oldest lockout) was evicted.
        Assert.False(throttle.TryBeginAttempt("second", "10.0.0.1", out _));
        Assert.True(throttle.TryBeginAttempt("first", "10.0.0.1", out _));
    }

    [Fact]
    public void LoginThrottle_ResolvesFromDependencyInjectionWithDefaults()
    {
        using var provider = new ServiceCollection()
            .AddSingleton<LoginThrottle>()
            .BuildServiceProvider();

        var throttle = provider.GetRequiredService<LoginThrottle>();
        Assert.True(throttle.TryBeginAttempt("admin", out _));
        Assert.Equal(1, throttle.TrackedEntryCount);
    }

    [Fact]
    public void LoginThrottle_CapsTrackedEntriesAndPreservesActiveLockouts()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock, maxEntries: 5);

        // Lock the target account first.
        for (var i = 0; i < LoginThrottle.MaxAttempts; i++) throttle.TryBeginAttempt("victim", "10.0.0.1", out _);
        Assert.False(throttle.TryBeginAttempt("victim", "10.0.0.1", out _));

        // Flood with more distinct usernames than maxEntries.
        for (var i = 0; i < 50; i++)
        {
            clock.Now += TimeSpan.FromMilliseconds(10);
            Assert.True(throttle.TryBeginAttempt($"flood-{i}", "10.0.0.1", out _));
        }

        Assert.Equal(5, throttle.TrackedEntryCount);
        // Active lockout must still be enforced because unlocked entries were evicted first.
        Assert.False(throttle.TryBeginAttempt("victim", "10.0.0.1", out _));
    }

    [Fact]
    public void LoginThrottle_BoundsAndReclaimsEntriesUnderLargeProbeBurst()
    {
        var clock = new FakeClock();
        var throttle = new LoginThrottle(clock);

        for (var i = 0; i < 100_000; i++)
        {
            Assert.True(throttle.TryBeginAttempt($"probe-user-{i:D8}-{new string('a', 44)}", "127.0.0.1", out _));
        }

        Assert.True(throttle.TrackedEntryCount <= LoginThrottle.DefaultMaxEntries);

        clock.Now += LoginThrottle.LockTime + TimeSpan.FromHours(2);
        Assert.True(throttle.TryBeginAttempt("post-expiry-trigger", "127.0.0.1", out _));

        Assert.Equal(1, throttle.TrackedEntryCount);
    }

    [Fact]
    public void LoginThrottle_RejectsInvalidConfiguration()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoginThrottle(maxEntries: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoginThrottle(maxEntries: -5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoginThrottle(idleExpiration: TimeSpan.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoginThrottle(idleExpiration: TimeSpan.FromSeconds(-1)));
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
