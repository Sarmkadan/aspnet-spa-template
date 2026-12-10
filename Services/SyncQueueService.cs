#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using System.Collections.Concurrent;
using System.Threading.Channels;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Thread-safe in-process queue service that uses <see cref="Channel{T}"/> for coordination.
/// Entries are stored in a <see cref="System.Collections.Concurrent.ConcurrentDictionary{TKey,TValue}"/> and are evicted
/// automatically after a configurable retention window (default 72 hours) to
/// prevent unbounded memory growth.
/// </summary>
public sealed class SyncQueueService : ISyncQueueService, IDisposable
{
    private static readonly TimeSpan DefaultRetention = TimeSpan.FromHours(72);
    private static readonly int DefaultCapacity = 10_000;
    private static readonly TimeSpan EvictionInterval = TimeSpan.FromSeconds(60);

    private readonly ConcurrentDictionary<int, SyncQueueEntry> _store = new();
    private readonly ConcurrentDictionary<(int UserId, string ClientRequestId), int> _idempotency = new();
    private readonly ILogger<SyncQueueService> _logger;
    private readonly Channel<int> _completionChannel;
    private readonly CancellationTokenSource _cts = new();
    private int _completionQueueDepth;
    private int _sequence;
    private DateTime _lastEvictionUtc;
    private volatile bool _disposed;

    /// <summary>Initialises the service with a logger.</summary>
    /// <param name="logger">The logger instance.</param>
    /// <exception cref="ArgumentNullException"><paramref name="logger"/> is <see langword="null"/></exception>
    public SyncQueueService(ILogger<SyncQueueService> logger)
    {
        ArgumentNullException.ThrowIfNull(logger);

        _logger = logger;
        _completionChannel = Channel.CreateBounded<int>(
            new BoundedChannelOptions(DefaultCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = false,
            });

        // Start background consumer
        _ = ConsumeEntriesAsync(_cts.Token);
    }

    /// <summary>
    /// Background consumer that processes completed entries from the channel.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token for graceful shutdown.</param>
    private async ValueTask ConsumeEntriesAsync(CancellationToken cancellationToken)
    {
        await foreach (var id in _completionChannel.Reader.ReadAllAsync(cancellationToken))
        {
            var queueDepth = Interlocked.Decrement(ref _completionQueueDepth);
            try
            {
                if (_store.TryGetValue(id, out var entry))
                {
                    lock (entry)
                    {
                        if (entry.Status == SyncEntryStatus.Pending)
                        {
                            entry.Status = SyncEntryStatus.Completed;
                            entry.ResolvedAt = DateTime.UtcNow;
                        }
                    }
                    _logger.LogInformation(
                        "Background consumer completed sync entry {EntryId}; completion queue depth is {QueueDepth}",
                        id,
                        queueDepth);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error consuming sync entry {EntryId}", id);
            }
        }
    }

    /// <inheritdoc/>
    public int Enqueue(
        int userId,
        string clientRequestId,
        string method,
        string relativePath,
        string? bodyJson = null)
    {
        ArgumentNullException.ThrowIfNull(clientRequestId);
        ArgumentNullException.ThrowIfNull(method);
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentException.ThrowIfNullOrEmpty(method);
        ArgumentException.ThrowIfNullOrEmpty(relativePath);

        _logger.LogInformation("Enqueue called for user={UserId} path={RelativePath}", userId, relativePath);

        int id;
        bool replayed;

        // The idempotency lookup and the insert share one lock so that concurrent calls with the same
        // (userId, clientRequestId) cannot both miss the lookup and create two entries.
        lock (_store)
        {
            // Evict first so an expired key cannot be replayed.
            EvictIfDue();

            if (_idempotency.TryGetValue((userId, clientRequestId), out var existingId))
            {
                id = existingId;
                replayed = true;
            }
            else
            {
                replayed = false;
                id = Interlocked.Increment(ref _sequence);
                _store[id] = new SyncQueueEntry
                {
                    Id = id,
                    UserId = userId,
                    ClientRequestId = clientRequestId,
                    Method = method.ToUpperInvariant(),
                    RelativePath = relativePath,
                    BodyJson = bodyJson,
                    Status = SyncEntryStatus.Pending,
                    QueuedAt = DateTime.UtcNow
                };
                _idempotency[(userId, clientRequestId)] = id;
            }
        }

        if (replayed)
        {
            _logger.LogInformation(
                "Idempotent sync enqueue hit for {IdempotencyKey}; returning existing entry {EntryId}; queue depth is {QueueDepth}",
                clientRequestId,
                id,
                _store.Count);
            return id;
        }

        _logger.LogInformation(
            "Sync entry {EntryId} enqueued for user {UserId} with idempotency key {IdempotencyKey}; queue depth is {QueueDepth}",
            id,
            userId,
            clientRequestId,
            _store.Count);

        return id;
    }

    /// <inheritdoc/>
    public IReadOnlyList<SyncQueueEntry> GetPending(int userId)
    {
        _logger.LogInformation("GetPending called for user={UserId}", userId);
        var result = _store.Values
            .Where(e => e.UserId == userId && e.Status == SyncEntryStatus.Pending)
            .OrderBy(e => e.QueuedAt)
            .ToList();
        _logger.LogInformation("GetPending returned {Count} entries for user={UserId}", result.Count, userId);
        return result;
    }

    /// <inheritdoc/>
    public bool Complete(int id)
    {
        _logger.LogInformation("Complete called for entry={Id}", id);
        if (!_store.TryGetValue(id, out var entry))
            return false;

        lock (entry)
        {
            // Check if already completed or failed
            if (entry.Status != SyncEntryStatus.Pending)
                return false;

            entry.Status = SyncEntryStatus.Completed;
            entry.ResolvedAt = DateTime.UtcNow;
        }

        // Signal completion to background consumer
        var queueDepth = Volatile.Read(ref _completionQueueDepth);
        if (queueDepth >= DefaultCapacity * 9 / 10)
        {
            _logger.LogWarning(
                "Completion queue is near capacity for entry {EntryId}; queue depth is {QueueDepth} of {QueueCapacity}",
                id,
                queueDepth,
                DefaultCapacity);
        }

        Interlocked.Increment(ref _completionQueueDepth);
        if (!_completionChannel.Writer.TryWrite(id))
        {
            queueDepth = Interlocked.Decrement(ref _completionQueueDepth);
            _logger.LogWarning(
                "Completion queue write could not proceed for entry {EntryId}; queue depth is {QueueDepth} of {QueueCapacity}",
                id,
                queueDepth,
                DefaultCapacity);
        }

        _logger.LogDebug("Sync entry {Id} completed", id);
        return true;
    }

    /// <inheritdoc/>
    public bool Fail(int id, string error)
    {
        _logger.LogInformation("Fail called for entry={Id}", id);
        ArgumentNullException.ThrowIfNull(error);
        ArgumentException.ThrowIfNullOrEmpty(error);

        if (!_store.TryGetValue(id, out var entry))
            return false;

        lock (entry)
        {
            // Check if already completed or failed
            if (entry.Status != SyncEntryStatus.Pending)
                return false;

            entry.Status = SyncEntryStatus.Failed;
            entry.LastError = error;
            entry.ResolvedAt = DateTime.UtcNow;
        }

        _logger.LogWarning("Sync entry {Id} failed: {Error}", id, error);
        return true;
    }

    /// <inheritdoc/>
    public int PendingCount(int userId)
    {
        _logger.LogInformation("PendingCount called for user={UserId}", userId);
        var count = _store.Values.Count(e => e.UserId == userId && e.Status == SyncEntryStatus.Pending);
        _logger.LogInformation("PendingCount returned {Count} for user={UserId}", count, userId);
        return count;
    }

    /// <summary>
    /// Runs <see cref="Evict"/> only if at least <see cref="EvictionInterval"/> has passed since the last pass.
    /// Must be called while holding the <c>_store</c> lock.
    /// </summary>
    private void EvictIfDue()
    {
        var now = DateTime.UtcNow;
        if (now - _lastEvictionUtc < EvictionInterval)
            return;

        _lastEvictionUtc = now;
        Evict(now);
    }

    /// <summary>
    /// Removes completed and failed entries older than <see cref="DefaultRetention"/>, together with their
    /// idempotency keys. Must be called while holding the <c>_store</c> lock.
    /// </summary>
    /// <param name="now">The reference time used to compute the retention cutoff.</param>
    private void Evict(DateTime now)
    {
        var cutoff = now - DefaultRetention;
        var stale = _store.Values
            .Where(e => e.Status != SyncEntryStatus.Pending && e.ResolvedAt < cutoff)
            .Select(e => e.Id)
            .ToList();

        var evictedCount = 0;
        foreach (var id in stale)
        {
            if (_store.TryRemove(id, out var removed))
            {
                _idempotency.TryRemove((removed.UserId, removed.ClientRequestId), out _);
                evictedCount++;
            }
        }

        if (evictedCount > 0)
        {
            _logger.LogInformation(
                "Evicted {EvictedCount} sync entries older than retention window {RetentionWindow}",
                evictedCount,
                DefaultRetention);
        }
    }

    /// <summary>
    /// Disposes the service and cancels the background consumer.
    /// </summary>
    /// <param name="disposing">True if called from Dispose, false if called from finalizer.</param>
    private void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        if (disposing)
        {
            _logger.LogInformation(
                "Disposing sync queue service with {QueueDepth} stored entries and {CompletionQueueDepth} queued completions",
                _store.Count,
                Volatile.Read(ref _completionQueueDepth));
            _cts.Cancel();
            _completionChannel.Writer.Complete();
            _cts.Dispose();
        }

        _disposed = true;
    }

    /// <summary>Disposes the service and cancels the background consumer.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
