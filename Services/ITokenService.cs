#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Security.Claims;
using AspNetSpaTemplate.Models;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Issues and validates signed access tokens for authenticated users.
/// </summary>
public interface ITokenService
{
    /// <summary>
    /// Creates a signed token carrying the user's ID as <c>sub</c> and email as <c>email</c>.
    /// The token expires <c>JwtExpiration</c> seconds after issue.
    /// </summary>
    /// <param name="user">The authenticated user. Must not be null.</param>
    /// <returns>A compact serialized JWT signed with HMAC-SHA256.</returns>
    /// <exception cref="Exceptions.ConfigurationException">Thrown when the JWT secret is missing or shorter than 32 bytes (UTF-8).</exception>
    string CreateToken(User user);

    /// <summary>
    /// Checks a token's signature, algorithm (HS256 only) and lifetime. Allows 30 seconds of clock skew on expiry.
    /// </summary>
    /// <param name="token">The compact serialized token. Null, empty or whitespace input returns false.</param>
    /// <param name="principal">
    /// The authenticated principal when the method returns true; otherwise null.
    /// </param>
    /// <returns>True when the token is valid; false when it is malformed, tampered, expired or not HS256.</returns>
    /// <exception cref="Exceptions.ConfigurationException">Thrown when the JWT secret is missing or shorter than 32 bytes (UTF-8).</exception>
    bool TryValidate(string token, out ClaimsPrincipal? principal);
}
