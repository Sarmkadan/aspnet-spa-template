#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace AspNetSpaTemplate.Middleware;

/// <summary>
/// Middleware for rate limiting API requests per client IP or API key.
/// Prevents DOS attacks and resource exhaustion.
/// Uses in-memory fixed windows (per second, minute and hour) held by <see cref="RateLimitStore"/>.
/// </summary>
public sealed class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly RateLimitStore _store;
    private readonly RateLimitConfig _config;
    private readonly PathString[] _exemptPaths;

    public RateLimitingMiddleware(
        RequestDelegate next,
        ILogger<RateLimitingMiddleware> logger,
        RateLimitStore store,
        IOptions<RateLimitConfig> options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(options);

        _next = next;
        _logger = logger;
        _store = store;
        _config = options.Value;
        _exemptPaths = _config.ExemptPaths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => new PathString(path.Trim().StartsWith('/') ? path.Trim() : "/" + path.Trim()))
            .ToArray();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (IsExempt(context.Request.Path))
        {
            await _next(context);
            return;
        }

        var clientId = GetClientIdentifier(context);

        if (_store.TryConsume(clientId, _config, out var retryAfter))
        {
            // Add rate limit headers to response
            context.Response.OnStarting(() =>
            {
                var remaining = _store.GetRemainingInMinute(clientId, _config.RequestsPerMinute);
                var reset = _store.GetMinuteResetTime(clientId);
                context.Response.Headers["X-RateLimit-Limit"] = _config.RequestsPerMinute.ToString(CultureInfo.InvariantCulture);
                context.Response.Headers["X-RateLimit-Remaining"] = remaining.ToString(CultureInfo.InvariantCulture);
                context.Response.Headers["X-RateLimit-Reset"] = reset.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
                return Task.CompletedTask;
            });

            _logger.LogDebug("InvokeAsync forwarding to next middleware for {ClientId}", clientId);
            await _next(context);
        }
        else
        {
            _logger.LogWarning("Rate limit exceeded for client {ClientId}", clientId);
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            var retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
            context.Response.Headers["Retry-After"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await context.Response.WriteAsync("Rate limit exceeded. Please try again later.");
        }
    }

    private bool IsExempt(PathString path)
    {
        foreach (var exempt in _exemptPaths)
        {
            if (path.StartsWithSegments(exempt, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Gets the identifier used to bucket a request. Only requests that authentication has
    /// accepted are keyed by their API key; anything else is keyed by remote IP, so rotating
    /// unvalidated Authorization values cannot create new buckets.
    /// When IP tracking is disabled, unauthenticated requests share one anonymous bucket.
    /// </summary>
    private string GetClientIdentifier(HttpContext context)
    {
        if (_config.EnableByApiKey && IsAuthenticated(context) && TryGetPresentedApiKey(context, out var apiKey))
        {
            var tokenHash = SHA256.HashData(Encoding.UTF8.GetBytes(apiKey));
            return $"key:{Convert.ToHexString(tokenHash)[..16]}";
        }

        if (!_config.EnableByIpAddress)
            return "anonymous";

        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return $"ip:{ip}";
    }

    /// <summary>
    /// True when <see cref="AuthenticationMiddleware"/> accepted this request.
    /// </summary>
    private static bool IsAuthenticated(HttpContext context) =>
        context.Items.ContainsKey("UserId") || context.User.Identity?.IsAuthenticated == true;

    /// <summary>
    /// Reads the API key the same way <see cref="AuthenticationMiddleware"/> does: the Bearer
    /// token from the Authorization header first, then the api_key query parameter.
    /// Only call this for requests that authentication has accepted.
    /// </summary>
    private static bool TryGetPresentedApiKey(HttpContext context, out string apiKey)
    {
        if (context.Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            var parts = authHeader.ToString().Split(' ');
            if (parts.Length == 2 && parts[0].Equals("Bearer", StringComparison.OrdinalIgnoreCase) && parts[1].Length > 0)
            {
                apiKey = parts[1];
                return true;
            }
        }

        if (context.Request.Query.TryGetValue("api_key", out var queryKey) && queryKey.ToString().Length > 0)
        {
            apiKey = queryKey.ToString();
            return true;
        }

        apiKey = string.Empty;
        return false;
    }
}

/// <summary>
/// Configuration for rate limiting, bound from the "RateLimiting" configuration section.
/// Limits are fixed windows per client. Requests rejected by any window do not count toward the others.
/// </summary>
public sealed class RateLimitConfig
{
    public const string SectionName = "RateLimiting";

    /// <summary>Maximum requests per client in a one-minute window. Also the value reported in X-RateLimit-Limit.</summary>
    [Range(1, int.MaxValue)]
    public int RequestsPerMinute { get; set; } = 60;

    /// <summary>Maximum requests per client in a one-hour window.</summary>
    [Range(1, int.MaxValue)]
    public int RequestsPerHour { get; set; } = 1000;

    /// <summary>Maximum requests per client in a one-second window (burst limit).</summary>
    [Range(1, int.MaxValue)]
    public int BurstPerSecond { get; set; } = 10;

    /// <summary>
    /// Path prefixes that are never rate limited. Matched by whole path segments, so "/health"
    /// exempts "/health" and "/health/live" but not "/healthcheck". Blank entries are ignored.
    /// </summary>
    public List<string> ExemptPaths { get; set; } = new();

    /// <summary>
    /// Whether unauthenticated requests are bucketed by remote IP address. When false they
    /// share a single anonymous bucket.
    /// </summary>
    public bool EnableByIpAddress { get; set; } = true;

    /// <summary>
    /// Whether authenticated requests are bucketed by their API key. When false they are
    /// bucketed by remote IP address like everything else.
    /// </summary>
    public bool EnableByApiKey { get; set; } = true;
}
