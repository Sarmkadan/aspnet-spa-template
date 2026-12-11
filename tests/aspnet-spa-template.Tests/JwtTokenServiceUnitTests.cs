#nullable enable
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text;
using AspNetSpaTemplate.Configuration;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
using AspNetSpaTemplate.Services;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="JwtTokenService"/> class covering issuing, validation,
/// expiry against an injected clock, signature and algorithm enforcement, and secret length checks.
/// </summary>
public sealed class JwtTokenServiceUnitTests
{
    private const int ExpirationSeconds = 3600;
    private static readonly DateTimeOffset Start = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly User _user = new() { Id = 42, Email = "jane@example.com", PasswordHash = "hash", IsActive = true };

    /// <summary>
    /// Tests that a token issued for a user validates and yields the same subject and email.
    /// </summary>
    [Fact]
    public void TryValidate_RoundTripOfCreatedToken_ReturnsSameSubAndEmail()
    {
        // Arrange
        var service = CreateService(NewSecret(), new FakeTimeProvider(Start));
        var token = service.CreateToken(_user);

        // Act
        var isValid = service.TryValidate(token, out var principal);

        // Assert
        isValid.Should().BeTrue();
        principal.Should().NotBeNull();
        principal!.FindFirst(JwtRegisteredClaimNames.Sub)?.Value.Should().Be("42");
        principal.FindFirst(JwtRegisteredClaimNames.Email)?.Value.Should().Be("jane@example.com");
    }

    /// <summary>
    /// Tests that a token presented after its expiry plus clock skew is rejected, using an injected clock.
    /// </summary>
    [Fact]
    public void TryValidate_TokenPastExpiry_ReturnsFalse()
    {
        // Arrange
        var clock = new FakeTimeProvider(Start);
        var service = CreateService(NewSecret(), clock);
        var token = service.CreateToken(_user);
        clock.Advance(TimeSpan.FromSeconds(ExpirationSeconds + 120));

        // Act
        var isValid = service.TryValidate(token, out var principal);

        // Assert
        isValid.Should().BeFalse();
        principal.Should().BeNull();
    }

    /// <summary>
    /// Tests that a token whose payload was altered after signing is rejected.
    /// </summary>
    [Fact]
    public void TryValidate_TamperedPayload_ReturnsFalse()
    {
        // Arrange
        var service = CreateService(NewSecret(), new FakeTimeProvider(Start));
        var parts = service.CreateToken(_user).Split('.');
        var forgedPayload = Base64UrlEncoder.Encode("{\"sub\":\"999\",\"email\":\"evil@example.com\",\"exp\":4102444800}");
        var tampered = $"{parts[0]}.{forgedPayload}.{parts[2]}";

        // Act
        var isValid = service.TryValidate(tampered, out var principal);

        // Assert
        isValid.Should().BeFalse();
        principal.Should().BeNull();
    }

    /// <summary>
    /// Tests that a token signed with a different secret is rejected.
    /// </summary>
    [Fact]
    public void TryValidate_SignedWithDifferentSecret_ReturnsFalse()
    {
        // Arrange
        var clock = new FakeTimeProvider(Start);
        var issuer = CreateService(NewSecret(), clock);
        var validator = CreateService(NewSecret(), clock);
        var token = issuer.CreateToken(_user);

        // Act
        var isValid = validator.TryValidate(token, out var principal);

        // Assert
        isValid.Should().BeFalse();
        principal.Should().BeNull();
    }

    /// <summary>
    /// Tests that an unsigned token declaring alg=none is rejected.
    /// </summary>
    [Fact]
    public void TryValidate_AlgNoneToken_ReturnsFalse()
    {
        // Arrange
        var service = CreateService(NewSecret(), new FakeTimeProvider(Start));
        var header = Base64UrlEncoder.Encode("{\"alg\":\"none\",\"typ\":\"JWT\"}");
        var payload = Base64UrlEncoder.Encode("{\"sub\":\"42\",\"email\":\"jane@example.com\",\"exp\":4102444800}");
        var unsigned = $"{header}.{payload}.";

        // Act
        var isValid = service.TryValidate(unsigned, out var principal);

        // Assert
        isValid.Should().BeFalse();
        principal.Should().BeNull();
    }

    /// <summary>
    /// Tests that a correctly keyed token signed with HS512 instead of HS256 is rejected.
    /// </summary>
    [Fact]
    public void TryValidate_Hs512SignedToken_ReturnsFalse()
    {
        // Arrange
        var secret = NewSecret();
        var service = CreateService(secret, new FakeTimeProvider(Start));
        var descriptor = new SecurityTokenDescriptor
        {
            Claims = new Dictionary<string, object>
            {
                [JwtRegisteredClaimNames.Sub] = "42",
                [JwtRegisteredClaimNames.Email] = "jane@example.com"
            },
            Expires = Start.AddSeconds(ExpirationSeconds).UtcDateTime,
            SigningCredentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret)),
                SecurityAlgorithms.HmacSha512)
        };
        var token = new JsonWebTokenHandler().CreateToken(descriptor);

        // Act
        var isValid = service.TryValidate(token, out var principal);

        // Assert
        isValid.Should().BeFalse();
        principal.Should().BeNull();
    }

    /// <summary>
    /// Tests that CreateToken rejects a missing or short secret with a ConfigurationException.
    /// </summary>
    /// <param name="secret">A secret that is empty or shorter than 32 bytes.</param>
    [Theory]
    [InlineData("")]
    [InlineData("short-secret")]
    [InlineData("0123456789012345678901234567890")]
    public void CreateToken_SecretShorterThan32Bytes_ThrowsConfigurationException(string secret)
    {
        // Arrange
        var service = CreateService(secret, new FakeTimeProvider(Start));

        // Act
        var act = () => service.CreateToken(_user);

        // Assert
        act.Should().Throw<ConfigurationException>();
    }

    /// <summary>
    /// Tests that a secret of exactly 32 bytes is accepted for issuing tokens.
    /// </summary>
    [Fact]
    public void CreateToken_SecretOf32Bytes_ReturnsToken()
    {
        // Arrange
        var service = CreateService(new string('s', 32), new FakeTimeProvider(Start));

        // Act
        var token = service.CreateToken(_user);

        // Assert
        token.Should().NotBeNullOrWhiteSpace();
    }

    private static string NewSecret() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));

    private static JwtTokenService CreateService(string secret, TimeProvider clock)
    {
        var options = Options.Create(new AspnetSpaTemplateOptions { JwtSecret = secret, JwtExpiration = ExpirationSeconds });
        return new JwtTokenService(options, clock);
    }

    /// <summary>
    /// A <see cref="TimeProvider"/> whose current time is set explicitly by the test.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
