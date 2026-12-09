#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;

namespace AspNetSpaTemplate.Services;

/// <summary>Provides asset versioning and live-change notification for the offline-first SPA.</summary>
public interface IAssetVersioningService
{
    /// <summary>Returns a mapping of asset paths to their short content-hash versions.</summary>
    Task<IReadOnlyDictionary<string, string>> GetAssetManifestAsync(CancellationToken cancellationToken = default);

    /// <summary>Yields the relative path of each asset that changes while the caller holds a subscription.</summary>
    IAsyncEnumerable<string> WatchForChangesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Computes truncated SHA-256 content hashes for wwwroot assets, exposes them as an asset
/// manifest for the service worker, and in development mode watches the file system to
/// broadcast changes to all active HMR subscribers via async channels.
/// </summary>
public sealed class AssetVersioningService : IAssetVersioningService, IHostedService, IDisposable
{
    private static readonly string[] WatchedExtensions =
        [".js", ".css", ".html", ".json", ".ico", ".png", ".svg", ".webp", ".woff2"];

    private readonly IWebHostEnvironment _environment;
    private readonly ILogger<AssetVersioningService> _logger;
    private readonly ConcurrentDictionary<string, string> _manifest = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, Channel<string>> _subscribers = new();
    private readonly Channel<string> _changedFiles = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _pumpCts;
    private Task? _pump;

    /// <summary>Initializes the service with the web hosting environment and a logger.</summary>
    public AssetVersioningService(IWebHostEnvironment environment, ILogger<AssetVersioningService> logger)
    {
        System.ArgumentNullException.ThrowIfNull(environment);
        System.ArgumentNullException.ThrowIfNull(logger);
        _environment = environment;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> GetAssetManifestAsync(CancellationToken cancellationToken = default)
    {
        if (_manifest.IsEmpty)
            await BuildManifestAsync(cancellationToken);

        return _manifest;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<string> WatchForChangesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleWriter = false });
        _subscribers.TryAdd(id, channel);

        try
        {
            await foreach (var path in channel.Reader.ReadAllAsync(cancellationToken))
                yield return path;
        }
        finally
        {
            _subscribers.TryRemove(id, out _);
        }
    }

    /// <summary>Builds the initial manifest and, in development, starts watching for file changes.</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await BuildManifestAsync(cancellationToken);

        if (!_environment.IsDevelopment())
            return;

        var root = _environment.WebRootPath;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        _pumpCts = new CancellationTokenSource();
        _pump = ProcessChangesAsync(_pumpCts.Token);

        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName,
            EnableRaisingEvents = true
        };

        _watcher.Changed += OnFileChanged;
        _watcher.Created += OnFileChanged;
        _watcher.Renamed += (s, e) => OnFileChanged(s, e);

        _logger.LogInformation("HMR file watcher active for {WebRoot}", root);
    }

    /// <summary>Stops the watcher and completes all active subscriber channels.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _watcher?.Dispose();

        _pumpCts?.Cancel();
        if (_pump is not null)
            await _pump.WaitAsync(cancellationToken);

        foreach (var (_, ch) in _subscribers)
            ch.Writer.TryComplete();
    }

    private async Task BuildManifestAsync(CancellationToken cancellationToken)
    {
        var root = _environment.WebRootPath;
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            return;

        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => WatchedExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));

        foreach (var file in files)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            try
            {
                var hash = await ComputeHashAsync(file, cancellationToken);
                var key = "/" + Path.GetRelativePath(root, file).Replace('\\', '/');
                _manifest[key] = hash;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not hash asset {File}", file);
            }
        }

        _logger.LogDebug("Asset manifest ready: {Count} entries", _manifest.Count);
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        if (!WatchedExtensions.Contains(Path.GetExtension(e.FullPath), StringComparer.OrdinalIgnoreCase))
            return;

        _changedFiles.Writer.TryWrite(e.FullPath);
    }

    /// <summary>
    /// Consumes raw file-system events. Each wake-up waits out the debounce window, drains
    /// everything queued meanwhile, and processes each distinct path once.
    /// </summary>
    private async Task ProcessChangesAsync(CancellationToken cancellationToken)
    {
        var reader = _changedFiles.Reader;

        try
        {
            await foreach (var first in reader.ReadAllAsync(cancellationToken))
            {
                await Task.Delay(120, cancellationToken); // absorb rapid successive saves

                var batch = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { first };
                while (reader.TryRead(out var next))
                    batch.Add(next);

                foreach (var fullPath in batch)
                {
                    try
                    {
                        await ApplyChangeAsync(fullPath, cancellationToken);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Error processing change for {File}", fullPath);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown requested via StopAsync.
        }
    }

    private async Task ApplyChangeAsync(string fullPath, CancellationToken cancellationToken)
    {
        var hash = await ComputeHashAsync(fullPath, cancellationToken);
        var root = _environment.WebRootPath;
        var key = "/" + Path.GetRelativePath(root, fullPath).Replace('\\', '/');

        if (_manifest.TryGetValue(key, out var current) && current == hash)
            return; // content unchanged — skip broadcast

        _manifest[key] = hash;
        _logger.LogDebug("Asset updated: {Path} ({Hash})", key, hash);

        foreach (var (_, ch) in _subscribers)
            ch.Writer.TryWrite(key);
    }

    private static async Task<string> ComputeHashAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        var bytes = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(bytes)[..8].ToLowerInvariant();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _watcher?.Dispose();
        _pumpCts?.Dispose();
    }
}
