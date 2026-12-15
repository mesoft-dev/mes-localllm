using System.Collections.Concurrent;

namespace MesLocalLlm.Infrastructure.Services;

/// <summary>Locks a user name for a while after repeated wrong passwords. Kept in memory, so a restart clears it.</summary>
public sealed class LoginThrottle
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<string, (int Failures, DateTimeOffset LockedUntil)> _state = new();

    public bool IsLocked(string username, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        if (_state.TryGetValue(Key(username), out var s) && s.LockedUntil > DateTimeOffset.UtcNow)
        {
            remaining = s.LockedUntil - DateTimeOffset.UtcNow;
            return true;
        }

        return false;
    }

    public void RecordFailure(string username)
    {
        _state.AddOrUpdate(
            Key(username),
            _ => (1, DateTimeOffset.MinValue),
            (_, s) =>
            {
                // A lock that has run out starts counting again from zero.
                var failures = s.LockedUntil != DateTimeOffset.MinValue && s.LockedUntil <= DateTimeOffset.UtcNow ? 1 : s.Failures + 1;
                return failures >= MaxFailures ? (0, DateTimeOffset.UtcNow + LockTime) : (failures, DateTimeOffset.MinValue);
            });
    }

    public void RecordSuccess(string username) => _state.TryRemove(Key(username), out _);

    private static string Key(string username) => username.Trim().ToLowerInvariant();
}
