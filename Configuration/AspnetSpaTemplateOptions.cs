using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace AspNetSpaTemplate.Configuration;

/// <summary>
/// Configuration options for the AspNetSpaTemplate.
/// </summary>
public class AspnetSpaTemplateOptions
{
    public const string SectionName = "AspnetSpaTemplate";

    [Required]
    public string JwtSecret { get; set; } = string.Empty;

    [Range(60, 86400)]
    public int JwtExpiration { get; set; } = 3600;

    [Required]
    public string Environment { get; set; } = "Production";

    /// <summary>
    /// API keys accepted by the authentication middleware, compared in constant time.
    /// Empty by default, which rejects every key. Blank entries are ignored.
    /// </summary>
    public List<string> ApiKeys { get; set; } = new();

    public RequestLoggingOptions RequestLogging { get; set; } = new();
    public WebhookOptions Webhooks { get; set; } = new();

    public override string ToString()
    {
        return $"AspnetSpaTemplateOptions {{ JwtSecret = {SecretRedactor.Redact(JwtSecret)}, JwtExpiration = {JwtExpiration}, Environment = {Environment}, RequestLogging = {RequestLogging}, Webhooks = {Webhooks}, Enabled = {RequestLogging?.Enabled} }}";
    }
}

public class RequestLoggingOptions
{
    public bool Enabled { get; set; } = true;

    [Required]
    public string VerbosityLevel { get; set; } = "Standard";

    public bool LogRequestHeaders { get; set; } = false;
    public bool LogResponseHeaders { get; set; } = false;
    public bool LogRequestBody { get; set; } = false;
    public bool LogResponseBody { get; set; } = false;

    [Range(0, 10000)]
    public int SlowRequestThresholdMs { get; set; } = 1000;

    public List<string> ExcludedPaths { get; set; } = new();
}

public class WebhookOptions
{
    [Required]
    public string PaymentProviderSecret { get; set; } = string.Empty;

    [Required]
    public string EmailServiceSecret { get; set; } = string.Empty;

    [Required]
    public string ShippingProviderSecret { get; set; } = string.Empty;

    public override string ToString()
    {
        return $"WebhookOptions {{ PaymentProviderSecret = {SecretRedactor.Redact(PaymentProviderSecret)}, EmailServiceSecret = {SecretRedactor.Redact(EmailServiceSecret)}, ShippingProviderSecret = {SecretRedactor.Redact(ShippingProviderSecret)} }}";
    }
}

/// <summary>
/// Formats secret values for diagnostic output without revealing them.
/// </summary>
internal static class SecretRedactor
{
    /// <summary>
    /// Returns "[REDACTED]" for a non-empty value and "(not set)" for a null or empty one.
    /// </summary>
    internal static string Redact(string? value)
    {
        return string.IsNullOrEmpty(value) ? "(not set)" : "[REDACTED]";
    }
}
