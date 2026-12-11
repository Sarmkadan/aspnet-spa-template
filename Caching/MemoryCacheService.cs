#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using System.Threading;

namespace AspNetSpaTemplate.Caching;

/// <summary>
/// In-memory cache service implementation.
/// Suitable for single-server deployments. For distributed setups, use RedisCacheService.
/// Uses distributed lock approach for GetOrSet to prevent cache stampedes.
/// </summary>
public sealed class MemoryCacheService : ICacheService
{
    private readonly ConcurrentDictionary<string, CacheEntry> _cache;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _semaphores;
    private readonly ILogger<MemoryCacheService> _logger;
    private readonly TimeProvider _timeProvider;

    // Counters are updated with Interlocked because GetAsync runs concurrently.
    private long _totalRequests;
    private long _cacheHits;
    private long _cacheMisses;

    public MemoryCacheService(ILogger<MemoryCacheService> logger, TimeProvider? timeProvider = null)
    {
        _cache = new ConcurrentDictionary<string, CacheEntry>();
        _semaphores = new ConcurrentDictionary<string, SemaphoreSlim>();
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<T?> GetAsync<T>(string key) where T : class
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _logger.LogInformation("Getting value from cache for key: {Key}", key);
        Interlocked.Increment(ref _totalRequests);

        if (_cache.TryGetValue(key, out var entry))
        {
            // Check if expired
            if (entry.ExpiresAt.HasValue && entry.ExpiresAt < _timeProvider.GetUtcNow().UtcDateTime)
            {
                _cache.TryRemove(key, out _);
                Interlocked.Increment(ref _cacheMisses);
                return null;
            }

            // A value stored under a different type is a miss for this caller.
            if (entry.Value is T value)
            {
                Interlocked.Increment(ref _cacheHits);
                return value;
            }
        }

        Interlocked.Increment(ref _cacheMisses);
        return null;
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan? ttl = null) where T : class
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(value);
        _logger.LogInformation("Setting value in cache for key: {Key} (TTL: {Ttl}s)", key, ttl?.TotalSeconds);
        var expiresAt = ttl.HasValue ? _timeProvider.GetUtcNow().UtcDateTime.Add(ttl.Value) : (DateTime?)null;
        var entry = new CacheEntry { Value = value, ExpiresAt = expiresAt };

        _cache[key] = entry;
    }

    public async Task RemoveAsync(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _logger.LogInformation("Removing key from cache: {Key}", key);
        if (_cache.TryRemove(key, out _))
        {
        }
    }

    public async Task RemoveByPatternAsync(string pattern)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        _logger.LogInformation("Removing keys from cache matching pattern: {Pattern}", pattern);
        var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");
        var keysToRemove = _cache.Keys.Where(k => regex.IsMatch(k)).ToList();

        foreach (var key in keysToRemove)
        {
            _cache.TryRemove(key, out _);
        }

        _logger.LogInformation("Removed {Count} items matching pattern: {Pattern}", keysToRemove.Count, pattern);
    }

    public async Task<bool> ExistsAsync(string key)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _logger.LogInformation("Checking if key exists in cache: {Key}", key);
        if (!_cache.TryGetValue(key, out var entry))
            return false;

        // Check expiration
        if (entry.ExpiresAt.HasValue && entry.ExpiresAt < _timeProvider.GetUtcNow().UtcDateTime)
        {
            _cache.TryRemove(key, out _);
            return false;
        }

        return true;
    }

    public async Task<T> GetOrSetAsync<T>(string key, Func<Task<T>> factory, TimeSpan? ttl = null) where T : class
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        ArgumentNullException.ThrowIfNull(factory);
        _logger.LogInformation("GetOrSetAsync called for key: {Key}", key);
        // Fast path: check if exists
        var existing = await GetAsync<T>(key);
        if (existing is not null)
            return existing;

        // Use semaphore to prevent cache stampede (multiple concurrent factory calls)
        var semaphore = _semaphores.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync();
        try
        {
            // Double-check after acquiring semaphore
            existing = await GetAsync<T>(key);
            if (existing is not null)
                return existing;

            // Generate value
            var value = await factory();
            if (value is not null)
            {
                await SetAsync(key, value, ttl);
            }

            return value!;
        }
        finally
        {
            semaphore.Release();

            // Drop the per-key semaphore once the guarded section completes so
            // the dictionary does not grow without bound (one SemaphoreSlim per
            // distinct key, forever). Waiters already queued on this instance
            // still proceed normally; late arrivals just create a fresh one and
            // hit the cached value via the double-check above.
            if (semaphore.CurrentCount == 1)
            {
                _semaphores.TryRemove(new KeyValuePair<string, SemaphoreSlim>(key, semaphore));
            }
        }
    }

    public Task<int> RemoveExpiredAsync()
    {
        _logger.LogInformation("Removing expired cache entries");
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var removed = 0;

        foreach (var pair in _cache)
        {
            if (pair.Value.ExpiresAt.HasValue && pair.Value.ExpiresAt < now)
            {
                // Remove only if the entry is still the one we inspected, so a
                // concurrent SetAsync with a fresh value is not evicted.
                if (((ICollection<KeyValuePair<string, CacheEntry>>)_cache)
                        .Remove(new KeyValuePair<string, CacheEntry>(pair.Key, pair.Value)))
                {
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            _logger.LogInformation("Cache sweep removed {Count} expired entries", removed);
        }

        return Task.FromResult(removed);
    }

    /// <summary>
    /// Adds <paramref name="increment"/> to a numeric counter. A missing or expired key starts from
    /// <paramref name="increment"/>. A key holding a non-<see cref="long"/> value is overwritten with
    /// <paramref name="increment"/> and its TTL is dropped.
    /// </summary>
    public async Task<long> IncrementAsync(string key, long increment = 1)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _logger.LogInformation("Incrementing value for key: {Key} by: {Increment}", key, increment);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        // AddOrUpdate makes the read-modify-write atomic; the old TryGetValue/set
        // sequence could lose increments under concurrent callers.
        var entry = _cache.AddOrUpdate(
            key,
            _ => new CacheEntry { Value = increment, ExpiresAt = null },
            (_, existing) => existing.Value is long current && !IsExpired(existing, now)
                ? new CacheEntry { Value = current + increment, ExpiresAt = existing.ExpiresAt }
                : new CacheEntry { Value = increment, ExpiresAt = null });

        return (long)entry.Value;
    }

    /// <summary>
    /// Sets a new TTL on an existing, unexpired entry. Returns false if the key is missing or already expired;
    /// an expired entry is not revived.
    /// </summary>
    public async Task<bool> ExpireAsync(string key, TimeSpan ttl)
    {
        ArgumentException.ThrowIfNullOrEmpty(key);
        _logger.LogInformation("Setting TTL for key: {Key} to: {Ttl}s", key, ttl.TotalSeconds);
        while (true)
        {
            if (!_cache.TryGetValue(key, out var entry))
                return false;

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            if (IsExpired(entry, now))
                return false;

            // Replace the entry instead of mutating the shared instance so readers
            // never observe a torn/intermediate ExpiresAt.
            var updated = new CacheEntry { Value = entry.Value, ExpiresAt = now.Add(ttl) };
            if (_cache.TryUpdate(key, updated, entry))
                return true;

            // The entry was replaced concurrently; retry so the TTL is applied to the current value.
        }
    }

    public async Task<IEnumerable<string>> GetKeysAsync(string pattern)
    {
        ArgumentException.ThrowIfNullOrEmpty(pattern);
        _logger.LogInformation("Getting keys matching pattern: {Pattern}", pattern);
        var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$");
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return _cache.Where(p => regex.IsMatch(p.Key) && !IsExpired(p.Value, now))
            .Select(p => p.Key)
            .ToList();
    }

    public async Task FlushAllAsync()
    {
        _logger.LogInformation("Flushing all cache entries");
        _cache.Clear();
        _semaphores.Clear();
        _logger.LogWarning("Cache FLUSH_ALL executed");
    }

    public async Task<CacheStatistics> GetStatisticsAsync()
    {
        _logger.LogInformation("Getting cache statistics");
        return new CacheStatistics
        {
            TotalRequests = Interlocked.Read(ref _totalRequests),
            CacheHits = Interlocked.Read(ref _cacheHits),
            CacheMisses = Interlocked.Read(ref _cacheMisses),
            ItemCount = _cache.Count
        };
    }

    public override string ToString()
    {
        var firstEntry = _cache.FirstOrDefault();
        object? value = null;
        DateTime? expiresAt = null;
        if (firstEntry.Value != null)
        {
            value = firstEntry.Value.Value;
            expiresAt = firstEntry.Value.ExpiresAt;
        }
        return $"MemoryCacheService {{ Value = {value}, ExpiresAt = {expiresAt} }}";
    }

    private static bool IsExpired(CacheEntry entry, DateTime now) =>
        entry.ExpiresAt.HasValue && entry.ExpiresAt < now;

    /// <summary>
    /// Internal cache entry wrapper with expiration metadata.
    /// </summary>
    private sealed class CacheEntry
    {
        public object Value { get; set; } = null!;
        public DateTime? ExpiresAt { get; set; }
    }
}
