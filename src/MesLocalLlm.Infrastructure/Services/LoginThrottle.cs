namespace MesLocalLlm.Infrastructure.Services;

/// <summary>
/// Locks a user name for a while after repeated wrong passwords from one client address. Kept in memory,
/// so a restart clears it. Keying on the address too means a stranger's wrong passwords lock only the
/// stranger out, not the account's owner on another machine.
/// </summary>
/// <remarks>
/// An attempt is counted when it starts, before the slow password check, so attempts sent at the same
/// moment cannot all slip past the limit. A right password clears the count.
/// </remarks>
public sealed class LoginThrottle
{
    public const int MaxAttempts = 5;
    public const int DefaultMaxEntries = 10_000;
    public static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DefaultIdleExpiration = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(1);

    private readonly TimeProvider _time;
    private readonly int _maxEntries;
    private readonly TimeSpan _idleExpiration;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _state = [];
    private readonly LinkedList<string> _unlockedOrder = new();
    private readonly LinkedList<string> _lockedOrder = new();
    private DateTimeOffset _lastSweepUtc = DateTimeOffset.MinValue;

    public LoginThrottle(
        TimeProvider? timeProvider = null,
        int maxEntries = DefaultMaxEntries,
        TimeSpan? idleExpiration = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
        var idle = idleExpiration ?? DefaultIdleExpiration;
        if (idle <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(idleExpiration), "Idle expiration must be positive.");
        }

        _time = timeProvider ?? TimeProvider.System;
        _maxEntries = maxEntries;
        _idleExpiration = idle;
    }

    /// <summary>
    /// Number of currently tracked (username, client) entries.
    /// </summary>
    public int TrackedEntryCount
    {
        get
        {
            lock (_gate)
            {
                return _state.Count;
            }
        }
    }

    /// <summary>
    /// Counts one attempt for the user name. Returns false, with the time left, while the name is locked.
    /// The attempt that reaches the limit is still allowed, and starts the lock.
    /// </summary>
    public bool TryBeginAttempt(string username, out TimeSpan remaining) => TryBeginAttempt(username, null, out remaining);

    /// <inheritdoc cref="TryBeginAttempt(string, out TimeSpan)"/>
    /// <param name="client">The caller's address; attempts from different addresses are counted apart.</param>
    public bool TryBeginAttempt(string username, string? client, out TimeSpan remaining)
    {
        remaining = TimeSpan.Zero;
        var key = Key(username, client);
        var now = _time.GetUtcNow();
        lock (_gate)
        {
            if (_state.Count > 0 && now - _lastSweepUtc >= SweepInterval)
            {
                SweepExpired(now);
            }

            var attempts = 0;
            LinkedListNode<string> node;
            if (_state.TryGetValue(key, out var existing))
            {
                if (existing.LockedUntil > now)
                {
                    remaining = existing.LockedUntil - now;
                    return false;
                }

                // A lock that has run out or an idle entry starts counting again from zero.
                attempts = IsExpired(existing, now) ? 0 : existing.Attempts;
                node = existing.Node;
                node.List?.Remove(node);
            }
            else
            {
                if (_state.Count >= _maxEntries)
                {
                    SweepExpired(now);
                    while (_state.Count >= _maxEntries)
                    {
                        EvictOldest();
                    }
                }

                node = new LinkedListNode<string>(key);
            }

            attempts++;
            var lockedUntil = attempts >= MaxAttempts ? now + LockTime : DateTimeOffset.MinValue;
            var targetList = lockedUntil != DateTimeOffset.MinValue ? _lockedOrder : _unlockedOrder;
            targetList.AddLast(node);
            _state[key] = new Entry(attempts, lockedUntil, now, node);
            return true;
        }
    }

    public void RecordSuccess(string username, string? client = null)
    {
        lock (_gate)
        {
            if (_state.Remove(Key(username, client), out var entry))
            {
                entry.Node.List?.Remove(entry.Node);
            }
        }
    }

    private bool IsExpired(Entry entry, DateTimeOffset now) =>
        entry.LockedUntil != DateTimeOffset.MinValue
            ? entry.LockedUntil <= now
            : now - entry.LastAttemptUtc >= _idleExpiration;

    private void SweepExpired(DateTimeOffset now)
    {
        SweepList(_unlockedOrder, now);
        SweepList(_lockedOrder, now);
        _lastSweepUtc = now;
        if (_state.Count == 0)
        {
            _state.TrimExcess();
        }
    }

    private void SweepList(LinkedList<string> order, DateTimeOffset now)
    {
        while (order.First is { } node &&
               _state.TryGetValue(node.Value, out var entry) &&
               IsExpired(entry, now))
        {
            order.RemoveFirst();
            _state.Remove(node.Value);
        }
    }

    private void EvictOldest()
    {
        // Prefer evicting non-locked entries first so flooding random usernames cannot clear active lockouts.
        var victim = _unlockedOrder.First ?? _lockedOrder.First;
        if (victim is null)
        {
            return;
        }

        victim.List!.Remove(victim);
        _state.Remove(victim.Value);
    }

    private static string Key(string username, string? client) => $"{username.Trim().ToLowerInvariant()}|{client}";

    private readonly record struct Entry(
        int Attempts,
        DateTimeOffset LockedUntil,
        DateTimeOffset LastAttemptUtc,
        LinkedListNode<string> Node);
}
