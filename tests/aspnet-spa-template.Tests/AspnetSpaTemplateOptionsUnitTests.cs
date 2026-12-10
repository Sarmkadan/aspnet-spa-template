#nullable enable
using AspNetSpaTemplate.Configuration;
using FluentAssertions;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="AspnetSpaTemplateOptions"/> and <see cref="WebhookOptions"/> string formatting.
/// </summary>
public sealed class AspnetSpaTemplateOptionsUnitTests
{
    /// <summary>
    /// Tests that <see cref="AspnetSpaTemplateOptions.ToString"/> does not expose the JWT secret or webhook secrets.
    /// </summary>
    [Fact]
    public void ToString_WithSecretsSet_DoesNotContainSecretValues()
    {
        // Arrange
        const string jwtSecret = "jwt-signing-secret-value-123";
        const string paymentSecret = "payment-secret-value-456";
        const string emailSecret = "email-secret-value-789";
        const string shippingSecret = "shipping-secret-value-012";

        var options = new AspnetSpaTemplateOptions
        {
            JwtSecret = jwtSecret,
            Webhooks = new WebhookOptions
            {
                PaymentProviderSecret = paymentSecret,
                EmailServiceSecret = emailSecret,
                ShippingProviderSecret = shippingSecret
            }
        };

        // Act
        var text = options.ToString();

        // Assert
        text.Should().NotContain(jwtSecret);
        text.Should().NotContain(paymentSecret);
        text.Should().NotContain(emailSecret);
        text.Should().NotContain(shippingSecret);
        text.Should().Contain("JwtSecret = [REDACTED]");
    }
}
