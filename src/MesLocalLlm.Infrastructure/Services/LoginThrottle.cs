namespace MesLocalLlm.Infrastructure.Services;

/// <summary>Locks a user name for a while after repeated wrong passwords. Kept in memory, so a restart clears it.</summary>
/// <remarks>
/// An attempt is counted when it starts, before the slow password check, so attempts sent at the same
/// moment cannot all slip past the limit. A right password clears the count.
/// </remarks>
public sealed class LoginThrottle(TimeProvider? timeProvider = null)
{
    public const int MaxAttempts = 5;
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Attempts, DateTimeOffset LockedUntil)> _state = [];

    /// <summary>
    /// Counts one attempt for the user name. Returns false, with the time left, while the name is locked.
    /// The attempt that reaches the limit is still allowed, and starts the lock.
    /// </summary>
    public bool TryBeginAttempt(string username, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        var key = Key(username);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            var attempts = 0;
            if (_state.TryGetValue(key, out var s))
            {
                if (s.LockedUntil > now)
                {
                    remaining = s.LockedUntil - now;
                    return false;
                }

                // A lock that has run out starts counting again from zero.
                attempts = s.LockedUntil == DateTimeOffset.MinValue ? s.Attempts : 0;
            }

            attempts++;
            _state[key] = (attempts, attempts >= MaxAttempts ? now + LockTime : DateTimeOffset.MinValue);
            return true;
        }
    }

    public void RecordSuccess(string username)
    {
        lock (_gate)
        {
            _state.Remove(Key(username));
        }
    }

    private static string Key(string username) => username.Trim().ToLowerInvariant();
}
