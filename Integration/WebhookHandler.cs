#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.Json;
using AspNetSpaTemplate.Events;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Utilities;

namespace AspNetSpaTemplate.Integration;

/// <summary>
/// Handler for incoming webhooks from external services.
/// Parses payloads and triggers internal events.
/// Signature validation is handled at the controller level.
/// </summary>
public sealed class WebhookHandler
{
    private const string PaymentProviderName = "payment-provider";
    private const string EmailServiceName = "email-service";
    private const string ShippingProviderName = "shipping-provider";

    private readonly IEventBus _eventBus;
    private readonly ILogger<WebhookHandler> _logger;

    public WebhookHandler(IEventBus eventBus, ILogger<WebhookHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(logger);
        _eventBus = eventBus;
        _logger = logger;
    }

    /// <summary>
    /// Processes incoming webhook from external service.
    /// Assumes signature has already been validated by the controller.
    /// </summary>
    /// <param name="provider">The webhook provider name.</param>
    /// <param name="payload">The webhook payload as JSON string.</param>
    /// <param name="signature">The HMAC signature for verification (validated by controller).</param>
    /// <returns>True if webhook was processed successfully, false otherwise.</returns>
    public async Task<bool> HandleWebhookAsync(string provider, string payload, string signature)
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(payload);
        ArgumentException.ThrowIfNullOrEmpty(signature);
        try
        {
            // Validate required parameters
            if (string.IsNullOrWhiteSpace(provider))
            {
                _logger.LogWarning("Webhook provider cannot be null or empty");
                return false;
            }

            if (string.IsNullOrWhiteSpace(payload))
            {
                _logger.LogWarning("Webhook payload cannot be null or empty for provider {Provider}", provider);
                return false;
            }

            if (string.IsNullOrWhiteSpace(signature))
            {
                _logger.LogWarning("Webhook signature cannot be null or empty for provider {Provider}", provider);
                return false;
            }

            // Parse and process webhook
            var webhookData = JsonSerializationHelper.Deserialize<Dictionary<string, object>>(payload);
            if (webhookData is null)
            {
                _logger.LogError("Failed to parse webhook payload from {Provider}", provider);
                throw new ExternalApiException(provider, $"Invalid webhook payload format from {provider}");
            }

            // Route webhook to appropriate handler
            return await RouteWebhookAsync(provider, webhookData);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException { InnerException: JsonException })
        {
            _logger.LogError(ex, "JSON parsing error for webhook from {Provider}", provider);
            throw new ExternalApiException(provider, $"Invalid JSON payload from {provider}")
                .WithContext("Provider", provider)
                .WithContext("ErrorType", "JSON");
        }
        catch (ExternalApiException ex)
        {
            _logger.LogError(ex, "External API error processing webhook from {Provider}", provider);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error handling webhook from {Provider}", provider);
            return false;
        }
    }

    /// <summary>
    /// Routes webhook to appropriate handler based on provider and event type.
    /// </summary>
    private async Task<bool> RouteWebhookAsync(string provider, Dictionary<string, object> data)
    {
        try
        {
            return provider switch
            {
                PaymentProviderName => await HandlePaymentWebhookAsync(data),
                EmailServiceName => await HandleEmailWebhookAsync(data),
                ShippingProviderName => await HandleShippingWebhookAsync(data),
                _ => HandleUnknownWebhookAsync(provider)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error routing webhook from {Provider}", provider);
            return false;
        }
    }

    /// <summary>
    /// Handles payment provider webhook (e.g., payment succeeded, failed, refunded).
    /// </summary>
    private async Task<bool> HandlePaymentWebhookAsync(Dictionary<string, object> data)
    {
        try
        {
            _logger.LogInformation("Processing payment webhook");

            // Extract payment details
            if (!data.TryGetValue("event_type", out var evt) || evt is null)
            {
                _logger.LogError("Missing event_type in payment webhook payload");
                return false;
            }

            var eventType = evt.ToString();
            if (string.IsNullOrWhiteSpace(eventType))
            {
                _logger.LogError("Invalid event_type in payment webhook payload");
                return false;
            }

            var orderId = data.TryGetValue("order_id", out var oid) ? int.Parse(oid.ToString()!) : 0;

            switch (eventType)
            {
                case "payment_succeeded":
                    // Publish order payment success event
                    await _eventBus.PublishAsync(new CustomEvent
                    {
                        EventName = "PaymentSucceeded",
                        Data = data,
                        AggregateType = "Payment"
                    });
                    break;

                case "payment_failed":
                    // Publish order payment failed event
                    await _eventBus.PublishAsync(new CustomEvent
                    {
                        EventName = "PaymentFailed",
                        Data = data,
                        AggregateType = "Payment"
                    });
                    break;

                case "payment_refunded":
                    // Publish order payment refunded event
                    await _eventBus.PublishAsync(new CustomEvent
                    {
                        EventName = "PaymentRefunded",
                        Data = data,
                        AggregateType = "Payment"
                    });
                    break;

                default:
                    _logger.LogWarning("Unknown payment event type: {EventType}", eventType);
                    return false;
            }

            return true;
        }
        catch (KeyNotFoundException ex)
        {
            _logger.LogError(ex, "Missing required field in payment webhook payload");
            return false;
        }
        catch (FormatException ex)
        {
            _logger.LogError(ex, "Invalid format in payment webhook payload");
            return false;
        }
        catch (OverflowException ex)
        {
            _logger.LogError(ex, "Numeric overflow in payment webhook payload");
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing payment webhook");
            return false;
        }
    }

    /// <summary>
    /// Handles email service webhook (e.g., delivery failures, bounces).
    /// </summary>
    private async Task<bool> HandleEmailWebhookAsync(Dictionary<string, object> data)
    {
        try
        {
            _logger.LogInformation("Processing email webhook");

            var eventType = data.TryGetValue("event", out var evt) ? evt.ToString() : "";
            var email = data.TryGetValue("email", out var em) ? em.ToString() : "";

            switch (eventType)
            {
                case "bounce":
                    _logger.LogWarning("Email bounced: {Email}", email);
                    await _eventBus.PublishAsync(new CustomEvent
                    {
                        EventName = "EmailBounced",
                        Data = data
                    });
                    break;

                case "complaint":
                    _logger.LogWarning("Email complaint: {Email}", email);
                    // Remove from mailing list
                    break;

                case "delivered":
                    _logger.LogInformation("Email delivered: {Email}", email);
                    break;

                default:
                    _logger.LogWarning("Unknown email event type: {EventType}", eventType);
                    return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing email webhook");
            return false;
        }
    }

    /// <summary>
    /// Handles shipping provider webhook (e.g., shipment tracking updates).
    /// </summary>
    private async Task<bool> HandleShippingWebhookAsync(Dictionary<string, object> data)
    {
        try
        {
            _logger.LogInformation("Processing shipping webhook");

            var status = data.TryGetValue("status", out var st) ? st.ToString() : "";
            var trackingNumber = data.TryGetValue("tracking_number", out var tn) ? tn.ToString() : "";

            if (string.IsNullOrWhiteSpace(trackingNumber))
            {
                _logger.LogError("Missing tracking_number in shipping webhook payload");
                return false;
            }

            // Publish shipping status event
            await _eventBus.PublishAsync(new CustomEvent
            {
                EventName = "ShippingStatusChanged",
                Data = data,
                AggregateType = "Shipment"
            });

            _logger.LogInformation("Shipment {TrackingNumber} status: {Status}", trackingNumber, status);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing shipping webhook");
            return false;
        }
    }

    /// <summary>
    /// Handles unknown webhook provider.
    /// </summary>
    private bool HandleUnknownWebhookAsync(string provider)
    {
        _logger.LogWarning("Unknown webhook provider: {Provider}", provider);
        return false;
    }
}

/// <summary>
/// Webhook request model for API endpoint.
/// </summary>
public sealed class WebhookRequest
{
    /// <summary>Name of the webhook provider that sent the request.</summary>
    public string Provider { get; set; } = "";
    /// <summary>Raw JSON payload string as received; the handler rejects null or empty values.</summary>
    public string Payload { get; set; } = "";
    /// <summary>HMAC signature sent by the provider; the handler rejects null or empty values.</summary>
    public string Signature { get; set; } = "";
}

/// <summary>
/// Webhook response model.
/// </summary>
public sealed class WebhookResponse
{
    /// <summary>Indicates whether the webhook payload was successfully processed.</summary>
    public bool Acknowledged { get; set; }
    /// <summary>Optional status message providing additional details about the result.</summary>
    public string? Message { get; set; }
    /// <summary>Error code indicating the failure reason; set only on failure.</summary>
    public string? ErrorCode { get; set; }
}