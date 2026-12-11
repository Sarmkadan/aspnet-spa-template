#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Security.Claims;
using System.Text;
using AspNetSpaTemplate.Configuration;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Issues and validates HS256 JSON Web Tokens keyed by <see cref="AspnetSpaTemplateOptions.JwtSecret"/>.
/// Time is read from the injected <see cref="TimeProvider"/>, so expiry can be controlled in tests.
/// </summary>
public sealed class JwtTokenService : ITokenService
{
    private const int MinSecretBytes = 32;
    private const string SecretConfigurationKey = "AspnetSpaTemplate:JwtSecret";
    private static readonly TimeSpan ClockSkew = TimeSpan.FromSeconds(30);

    private readonly IOptions<AspnetSpaTemplateOptions> _options;
    private readonly TimeProvider _timeProvider;
    private readonly JsonWebTokenHandler _handler = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="JwtTokenService"/> class.
    /// </summary>
    /// <param name="options">The options holding the JWT secret and expiration in seconds.</param>
    /// <param name="timeProvider">The clock used for issue and expiry times.</param>
    public JwtTokenService(IOptions<AspnetSpaTemplateOptions> options, TimeProvider timeProvider)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public string CreateToken(User user)
    {
        ArgumentNullException.ThrowIfNull(user);

        var signingKey = CreateSigningKey();
        var now = _timeProvider.GetUtcNow();

        var descriptor = new SecurityTokenDescriptor
        {
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = user.Id.ToString(CultureInfo.InvariantCulture),
                [JwtRegisteredClaimNames.Email] = user.Email,
                [JwtRegisteredClaimNames.Jti] = Guid.NewGuid().ToString("N")
            },
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddSeconds(_options.Value.JwtExpiration).UtcDateTime,
            SigningCredentials = new SigningCredentials(signingKey, SecurityAlgorithms.HmacSha256)
        };

        return _handler.CreateToken(descriptor);
    }

    /// <inheritdoc />
    public bool TryValidate(string token, out ClaimsPrincipal? principal)
    {
        principal = null;

        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        var parameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = CreateSigningKey(),
            ValidAlgorithms = new[] { SecurityAlgorithms.HmacSha256 },
            ValidateIssuer = false,
            ValidateAudience = false,
            ValidateLifetime = true,
            LifetimeValidator = ValidateLifetime,
            RequireExpirationTime = true,
            RequireSignedTokens = true
        };

        var result = _handler.ValidateToken(token, parameters);
        if (!result.IsValid || result.ClaimsIdentity is null)
        {
            return false;
        }

        principal = new ClaimsPrincipal(result.ClaimsIdentity);
        return true;
    }

    private bool ValidateLifetime(DateTime? notBefore, DateTime? expires, SecurityToken securityToken, TokenValidationParameters validationParameters)
    {
        if (expires is null)
        {
            return false;
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (now > expires.Value + ClockSkew)
        {
            return false;
        }

        return notBefore is null || now >= notBefore.Value - ClockSkew;
    }

    private SymmetricSecurityKey CreateSigningKey()
    {
        var keyBytes = Encoding.UTF8.GetBytes(_options.Value.JwtSecret ?? string.Empty);
        if (keyBytes.Length < MinSecretBytes)
        {
            throw new ConfigurationException(
                SecretConfigurationKey,
                $"JWT secret must be set and at least {MinSecretBytes} bytes (UTF-8) long.");
        }

        return new SymmetricSecurityKey(keyBytes);
    }
}
