#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace AspNetSpaTemplate.Middleware;

/// <summary>
/// In-memory fixed-window request counters for <see cref="RateLimitingMiddleware"/>.
/// Register as a singleton so every request in the process shares one set of counters.
/// </summary>
public sealed class RateLimitStore
{
    private const int DefaultMaxClients = 100_000;
    private static readonly TimeSpan SecondWindow = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MinuteWindow = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan HourWindow = TimeSpan.FromHours(1);
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(30);

    private readonly TimeProvider _timeProvider;
    private readonly int _maxClients;
    private readonly Dictionary<string, ClientState> _clients = new(StringComparer.Ordinal);
    private readonly object _lock = new();
    private DateTimeOffset _nextCleanupAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Creates a store that reads the current time from <paramref name="timeProvider"/>.
    /// </summary>
    /// <param name="timeProvider">Clock used to start and expire windows.</param>
    /// <param name="maxClients">Maximum number of clients tracked at once; must be at least 1.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="timeProvider"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="maxClients"/> is less than 1.</exception>
    public RateLimitStore(TimeProvider timeProvider, int maxClients = DefaultMaxClients)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxClients, 1);

        _timeProvider = timeProvider;
        _maxClients = maxClients;
    }

    /// <summary>
    /// Number of client entries currently held in memory. Expired entries are removed
    /// periodically, so this can include clients whose windows have already ended.
    /// </summary>
    public int TrackedClientCount
    {
        get
        {
            lock (_lock)
            {
                return _clients.Count;
            }
        }
    }

    /// <summary>
    /// Counts one request for <paramref name="clientId"/> if no window of <paramref name="limits"/> is full.
    /// A rejected request is not counted in any window.
    /// </summary>
    /// <param name="clientId">Client identifier; must not be null or empty.</param>
    /// <param name="limits">Limits to enforce; the per-second, per-minute and per-hour values must be at least 1.</param>
    /// <param name="retryAfter">When rejected, time until the first full window resets; otherwise <see cref="TimeSpan.Zero"/>.</param>
    /// <returns><c>true</c> if the request was counted and may proceed; <c>false</c> if it was rejected.</returns>
    public bool TryConsume(string clientId, RateLimitConfig limits, out TimeSpan retryAfter)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientId);
        ArgumentNullException.ThrowIfNull(limits);

        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            RemoveExpiredIfDue(now);

            var isNew = !_clients.TryGetValue(clientId, out var state);
            state ??= new ClientState();

            if (IsWindowFull(state.Second, limits.BurstPerSecond, now, out retryAfter) ||
                IsWindowFull(state.Minute, limits.RequestsPerMinute, now, out retryAfter) ||
                IsWindowFull(state.Hour, limits.RequestsPerHour, now, out retryAfter))
            {
                return false;
            }

            if (isNew)
            {
                if (_clients.Count >= _maxClients)
                    Evict(now);

                _clients[clientId] = state;
            }

            Count(state.Second, SecondWindow, now);
            Count(state.Minute, MinuteWindow, now);
            Count(state.Hour, HourWindow, now);

            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>
    /// Returns how many requests <paramref name="clientId"/> may still make in the current minute window.
    /// </summary>
    /// <param name="clientId">Client identifier.</param>
    /// <param name="limit">Per-minute limit to subtract from.</param>
    /// <returns>A value from 0 to <paramref name="limit"/>; <paramref name="limit"/> when no window is active.</returns>
    public int GetRemainingInMinute(string clientId, int limit)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            if (_clients.TryGetValue(clientId, out var state) && IsActive(state.Minute, now))
                return Math.Max(0, limit - state.Minute.Count);

            return limit;
        }
    }

    /// <summary>
    /// Returns when the current minute window for <paramref name="clientId"/> ends.
    /// </summary>
    /// <param name="clientId">Client identifier.</param>
    /// <returns>The reset time in UTC; one minute from now when no window is active.</returns>
    public DateTimeOffset GetMinuteResetTime(string clientId)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            if (_clients.TryGetValue(clientId, out var state) && IsActive(state.Minute, now))
                return state.Minute.ResetTime;

            return now.Add(MinuteWindow);
        }
    }

    private static bool IsActive(FixedWindow window, DateTimeOffset now) => now < window.ResetTime;

    /// <summary>
    /// Returns true when <paramref name="window"/> is active and has reached <paramref name="limit"/>.
    /// </summary>
    private static bool IsWindowFull(FixedWindow window, int limit, DateTimeOffset now, out TimeSpan retryAfter)
    {
        if (IsActive(window, now) && window.Count >= limit)
        {
            retryAfter = window.ResetTime - now;
            return true;
        }

        retryAfter = TimeSpan.Zero;
        return false;
    }

    private static void Count(FixedWindow window, TimeSpan length, DateTimeOffset now)
    {
        if (IsActive(window, now))
        {
            window.Count++;
        }
        else
        {
            window.Count = 1;
            window.ResetTime = now.Add(length);
        }
    }

    /// <summary>
    /// Removes expired clients at most once per <see cref="CleanupInterval"/>.
    /// Must be called under <see cref="_lock"/>.
    /// </summary>
    private void RemoveExpiredIfDue(DateTimeOffset now)
    {
        if (now < _nextCleanupAt)
            return;

        RemoveExpired(now);
        _nextCleanupAt = now.Add(CleanupInterval);
    }

    /// <summary>
    /// Makes room for one new client when the store is at capacity: drops fully expired
    /// clients first, then the tenth of entries whose windows end soonest.
    /// Evicting a tenth at once keeps the O(n) scan from running on every new client.
    /// Must be called under <see cref="_lock"/>.
    /// </summary>
    private void Evict(DateTimeOffset now)
    {
        RemoveExpired(now);
        if (_clients.Count < _maxClients)
            return;

        var victims = _clients
            .OrderBy(pair => LatestReset(pair.Value))
            .Take(Math.Max(1, _maxClients / 10))
            .Select(pair => pair.Key)
            .ToList();

        foreach (var key in victims)
            _clients.Remove(key);
    }

    private void RemoveExpired(DateTimeOffset now)
    {
        var expired = _clients
            .Where(pair => LatestReset(pair.Value) <= now)
            .Select(pair => pair.Key)
            .ToList();

        foreach (var key in expired)
            _clients.Remove(key);
    }

    private static DateTimeOffset LatestReset(ClientState state) =>
        Max(state.Second.ResetTime, Max(state.Minute.ResetTime, state.Hour.ResetTime));

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b;

    private sealed class ClientState
    {
        public FixedWindow Second { get; } = new();
        public FixedWindow Minute { get; } = new();
        public FixedWindow Hour { get; } = new();
    }

    private sealed class FixedWindow
    {
        public int Count { get; set; }
        public DateTimeOffset ResetTime { get; set; } = DateTimeOffset.MinValue;
    }
}
