#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Security.Cryptography;
using AspNetSpaTemplate.Configuration;
using AspNetSpaTemplate.DTOs;
using Microsoft.Extensions.Options;

namespace AspNetSpaTemplate.Middleware;

/// <summary>
/// Middleware for API key and bearer token authentication.
/// Supports both header-based and query parameter API keys.
/// Sets up User principal for subsequent handlers.
/// </summary>
public sealed class AuthenticationMiddleware
{
    private const string AuthenticationType = "ApiKey";

    private readonly RequestDelegate _next;
    private readonly ILogger<AuthenticationMiddleware> _logger;
    private readonly string[] _validApiKeys;

    public AuthenticationMiddleware(
        RequestDelegate next,
        ILogger<AuthenticationMiddleware> logger,
        IOptions<AspnetSpaTemplateOptions> options)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);

        _next = next;
        _logger = logger;
        _validApiKeys = options.Value.ApiKeys
            .Where(key => !string.IsNullOrWhiteSpace(key))
            .ToArray();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            // Skip authentication for public endpoints
            if (IsPublicEndpoint(context.Request.Path))
            {
                await _next(context);
                return;
            }

            // Extract authentication token
            var token = ExtractAuthToken(context);

            if (string.IsNullOrEmpty(token))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new ErrorResponse
                {
                    ErrorCode = "UNAUTHORIZED",
                    Message = "Missing authentication token",
                    Timestamp = DateTime.UtcNow
                });
                return;
            }

            // Validate token (simplified - in production use JWT with proper signing)
            if (!ValidateToken(token))
            {
                _logger.LogWarning("Invalid authentication token attempted");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new ErrorResponse
                {
                    ErrorCode = "INVALID_TOKEN",
                    Message = "Invalid or expired authentication token",
                    Timestamp = DateTime.UtcNow
                });
                return;
            }

            // Set user in context for downstream handlers
            var userId = ExtractUserId(token);
            context.Items["UserId"] = userId;
            context.User = CreatePrincipal(userId);

            _logger.LogInformation("User authenticated successfully");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Authentication error occurred");
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new ErrorResponse
            {
                ErrorCode = "AUTH_ERROR",
                Message = "An error occurred during authentication"
            });
            return;
        }

        await _next(context);
    }

    /// <summary>
    /// Extracts authentication token from header or query string.
    /// Checks for: Authorization: Bearer {token} or ?api_key={token}
    /// </summary>
    private static string? ExtractAuthToken(HttpContext context)
    {
        // Check Authorization header first
        if (context.Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            var parts = authHeader.ToString().Split(' ');
            if (parts.Length == 2 && parts[0].Equals("Bearer", StringComparison.OrdinalIgnoreCase))
                return parts[1];
        }

        // Check for API key in query string (less secure, only for testing)
        if (context.Request.Query.TryGetValue("api_key", out var apiKey))
            return apiKey.ToString();

        return null;
    }

    /// <summary>
    /// Validates that the token is in the configured API key list.
    /// In production, verify JWT signature and expiration.
    /// </summary>
    private bool ValidateToken(string token)
    {
        // For development: simple API key validation
        var tokenBytes = Encoding.UTF8.GetBytes(token);

        foreach (var validKey in _validApiKeys)
        {
            var validKeyBytes = Encoding.UTF8.GetBytes(validKey);
            if (tokenBytes.Length == validKeyBytes.Length && CryptographicOperations.FixedTimeEquals(tokenBytes, validKeyBytes))
                return true;
        }

        // In production, implement JWT validation here:
        // - Verify signature using public key
        // - Check expiration (exp claim)
        // - Validate issuer and audience
        return false;
    }

    /// <summary>
    /// Creates an authenticated principal whose "sub" claim carries the user ID,
    /// which is the claim <c>ApiControllerBase.GetUserId()</c> reads.
    /// </summary>
    private static ClaimsPrincipal CreatePrincipal(int userId)
    {
        var identity = new ClaimsIdentity(
            new[] { new Claim("sub", userId.ToString(CultureInfo.InvariantCulture)) },
            AuthenticationType);

        return new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// Derives a stable user ID from the token.
    /// Uses a SHA-256 based derivation so the ID is deterministic across process
    /// restarts, unlike <see cref="string.GetHashCode()"/> which is randomized per process.
    /// In production, extract the ID from JWT claims instead.
    /// </summary>
    private static int ExtractUserId(string token)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(token));
        var value = BitConverter.ToInt32(hash, 0) & int.MaxValue; // non-negative
        return value % 100;
    }

    /// <summary>
    /// Determines if endpoint should skip authentication.
    /// Health checks, login endpoints, etc. don't require auth.
    /// Matches on path segments to avoid accidentally exempting paths that
    /// merely contain a public path as a substring.
    /// </summary>
    private static bool IsPublicEndpoint(PathString path)
    {
        var publicPaths = new[]
        {
            "/health",
            "/swagger",
            "/api/users/login",
            "/api/users/register",
            "/index.html"
        };

        return publicPaths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));
    }
}
