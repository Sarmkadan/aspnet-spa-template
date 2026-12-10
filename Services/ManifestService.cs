#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Collections.Concurrent;
using Microsoft.Extensions.Primitives;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Builds the Web App Manifest from application configuration.
/// Built manifests are cached per request scheme and host (the service is registered
/// as a singleton). An entry is reused for up to 5 minutes and is discarded earlier
/// when the configuration reload token signals a change.
/// </summary>
public sealed class ManifestService : IManifestService
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);

    // The Host header is client-supplied, so the cache is bounded to prevent unbounded growth.
    private const int MaxCachedManifests = 16;

    private readonly IConfiguration _config;
    private readonly ILogger<ManifestService> _logger;
    private readonly ConcurrentDictionary<(string Scheme, string Host), CacheEntry> _cache = new();

    // Immutable defaults; can be overridden via the "Manifest" config section.
    private const string DefaultName = "AspNet SPA Template";
    private const string DefaultShortName = "SPA Template";
    private const string DefaultThemeColor = "#2563eb";
    private const string DefaultBackgroundColor = "#f8fafc";

    private const string Icon192File = "icon-192.png";
    private const string Icon512File = "icon-512.png";
    private const string PngMimeType = "image/png";

    private static readonly string[] DefaultCategories = new[] { "productivity", "utilities" };

    /// <inheritdoc/>
    public string ThemeColor => _config["Manifest:ThemeColor"] ?? DefaultThemeColor;

    /// <inheritdoc/>
    public string BackgroundColor => _config["Manifest:BackgroundColor"] ?? DefaultBackgroundColor;

    /// <summary>Initialises the service with configuration and a logger.</summary>
    public ManifestService(IConfiguration config, ILogger<ManifestService> logger)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(logger);
        _config = config;
        _logger = logger;
    }

    /// <inheritdoc/>
    public WebAppManifest BuildManifest(string requestScheme, string? requestHost = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestScheme);

        var key = (requestScheme, requestHost ?? string.Empty);
        var now = DateTimeOffset.UtcNow;

        if (_cache.TryGetValue(key, out var cached) && cached.IsValid(now))
        {
            return cached.Manifest;
        }

        var manifest = BuildManifestCore(requestScheme, requestHost);

        if (_cache.Count >= MaxCachedManifests)
        {
            _cache.Clear();
        }

        _cache[key] = new CacheEntry(manifest, _config.GetReloadToken(), now.Add(CacheLifetime));
        return manifest;
    }

    private WebAppManifest BuildManifestCore(string requestScheme, string? requestHost)
    {
        var baseUrl = BuildBaseUrl(requestScheme, requestHost);

        var manifest = new WebAppManifest
        {
            Name = _config["Manifest:Name"] ?? DefaultName,
            ShortName = _config["Manifest:ShortName"] ?? DefaultShortName,
            Description = _config["Manifest:Description"]
                ?? "A production-ready ASP.NET Core SPA with vanilla JavaScript frontend",
            StartUrl = "/",
            Scope = "/",
            Display = "standalone",
            Orientation = "portrait-primary",
            BackgroundColor = BackgroundColor,
            ThemeColor = ThemeColor,
            Lang = "en",
            Categories = DefaultCategories,
            PreferRelatedApplications = false,
            Icons = BuildIcons(baseUrl),
            Shortcuts = BuildShortcuts(baseUrl)
        };

        _logger.LogDebug("Web App Manifest built for {Host}", requestHost ?? "relative");
        return manifest;
    }

    private static string BuildBaseUrl(string scheme, string? host)
    {
        return string.IsNullOrWhiteSpace(host) ? string.Empty : $"{scheme}://{host}";
    }

    private sealed record CacheEntry(WebAppManifest Manifest, IChangeToken ReloadToken, DateTimeOffset ExpiresAt)
    {
        public bool IsValid(DateTimeOffset now) => now < ExpiresAt && !ReloadToken.HasChanged;
    }

    private static IReadOnlyList<ManifestIcon> BuildIcons(string baseUrl) =>
    [
        new ManifestIcon
        {
            Src = $"{baseUrl}/icons/{Icon192File}",
            Sizes = "192x192",
            Type = PngMimeType,
            Purpose = "any maskable"
        },
        new ManifestIcon
        {
            Src = $"{baseUrl}/icons/{Icon512File}",
            Sizes = "512x512",
            Type = PngMimeType,
            Purpose = "any maskable"
        }
    ];

    private static IReadOnlyList<ManifestShortcut> BuildShortcuts(string baseUrl) =>
    [
        new ManifestShortcut
        {
            Name = "Browse Products",
            ShortName = "Products",
            Description = "View the product catalogue",
            Url = "/?page=products",
            Icons =
            [
                new ManifestIcon { Src = $"{baseUrl}/icons/{Icon192File}", Sizes = "192x192" }
            ]
        },
        new ManifestShortcut
        {
            Name = "Shopping Cart",
            ShortName = "Cart",
            Description = "View your shopping cart",
            Url = "/?page=cart",
            Icons =
            [
                new ManifestIcon { Src = $"{baseUrl}/icons/{Icon192File}", Sizes = "192x192" }
            ]
        }
    ];
}
