using AspNetSpaTemplate.Events;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Integration;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="WebhookHandler"/> class.
/// Covers argument guards, payload parsing, per-provider routing and event publishing.
/// </summary>
public class WebhookHandlerTests
{
    private const string Signature = "test-signature";
    private readonly Mock<IEventBus> _eventBusMock;
    private readonly List<CustomEvent> _publishedEvents = new();
    private readonly WebhookHandler _sut;

    public WebhookHandlerTests()
    {
        _eventBusMock = new Mock<IEventBus>();
        _eventBusMock
            .Setup(bus => bus.PublishAsync(It.IsAny<CustomEvent>()))
            .Callback<CustomEvent>(e => _publishedEvents.Add(e))
            .Returns(Task.CompletedTask);

        _sut = new WebhookHandler(_eventBusMock.Object, NullLogger<WebhookHandler>.Instance);
    }

    [Theory]
    [InlineData(null, "{}", "sig", "provider")]
    [InlineData("", "{}", "sig", "provider")]
    [InlineData("payment-provider", null, "sig", "payload")]
    [InlineData("payment-provider", "", "sig", "payload")]
    [InlineData("payment-provider", "{}", null, "signature")]
    [InlineData("payment-provider", "{}", "", "signature")]
    public async Task HandleWebhookAsync_NullOrEmptyArgument_ThrowsArgumentException(
        string? provider, string? payload, string? signature, string parameterName)
    {
        Func<Task> act = () => _sut.HandleWebhookAsync(provider!, payload!, signature!);

        await act.Should().ThrowAsync<ArgumentException>().WithParameterName(parameterName);
        _publishedEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("   ", "{}", "sig")]
    [InlineData("payment-provider", "   ", "sig")]
    [InlineData("payment-provider", "{}", "   ")]
    public async Task HandleWebhookAsync_WhitespaceArgument_ReturnsFalse(
        string provider, string payload, string signature)
    {
        var result = await _sut.HandleWebhookAsync(provider, payload, signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[1,2,3]")]
    [InlineData("null")]
    public async Task HandleWebhookAsync_PayloadIsNotAJsonObject_ThrowsExternalApiException(string payload)
    {
        Func<Task> act = () => _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        await act.Should().ThrowAsync<ExternalApiException>();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_PaymentSucceeded_PublishesOnePaymentSucceededEvent()
    {
        const string payload = """{"event_type":"payment_succeeded","order_id":42,"amount":1999}""";

        var result = await _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeTrue();
        _eventBusMock.Verify(bus => bus.PublishAsync(It.IsAny<CustomEvent>()), Times.Once);
        _publishedEvents.Should().ContainSingle();

        var published = _publishedEvents[0];
        published.EventName.Should().Be("PaymentSucceeded");
        published.AggregateType.Should().Be("Payment");
        published.Data["event_type"].ToString().Should().Be("payment_succeeded");
        published.Data["order_id"].ToString().Should().Be("42");
    }

    [Theory]
    [InlineData("payment_failed", "PaymentFailed")]
    [InlineData("payment_refunded", "PaymentRefunded")]
    public async Task HandleWebhookAsync_PaymentEvent_PublishesMatchingEventName(string eventType, string expectedEventName)
    {
        var payload = $$"""{"event_type":"{{eventType}}","order_id":7}""";

        var result = await _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeTrue();
        _publishedEvents.Should().ContainSingle();
        _publishedEvents[0].EventName.Should().Be(expectedEventName);
        _publishedEvents[0].AggregateType.Should().Be("Payment");
    }

    [Fact]
    public async Task HandleWebhookAsync_PaymentWithoutEventType_ReturnsFalseAndPublishesNothing()
    {
        const string payload = """{"order_id":42}""";

        var result = await _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("\"abc\"")]
    [InlineData("\"12abc\"")]
    [InlineData("1.5")]
    public async Task HandleWebhookAsync_PaymentWithNonNumericOrderId_ReturnsFalseAndPublishesNothing(string orderIdJson)
    {
        var payload = $$"""{"event_type":"payment_succeeded","order_id":{{orderIdJson}}}""";

        var result = await _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_PaymentWithUnknownEventType_ReturnsFalseAndPublishesNothing()
    {
        const string payload = """{"event_type":"payment_disputed","order_id":42}""";

        var result = await _sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Theory]
    [InlineData("complaint")]
    [InlineData("delivered")]
    public async Task HandleWebhookAsync_EmailEventWithoutPublish_ReturnsTrueAndPublishesNothing(string eventType)
    {
        var payload = $$"""{"event":"{{eventType}}","email":"user@example.com"}""";

        var result = await _sut.HandleWebhookAsync("email-service", payload, Signature);

        result.Should().BeTrue();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_EmailBounce_PublishesEmailBouncedEvent()
    {
        const string payload = """{"event":"bounce","email":"user@example.com"}""";

        var result = await _sut.HandleWebhookAsync("email-service", payload, Signature);

        result.Should().BeTrue();
        _publishedEvents.Should().ContainSingle();
        _publishedEvents[0].EventName.Should().Be("EmailBounced");
        _publishedEvents[0].Data["email"].ToString().Should().Be("user@example.com");
    }

    [Theory]
    [InlineData("""{"event":"open","email":"user@example.com"}""")]
    [InlineData("""{"email":"user@example.com"}""")]
    public async Task HandleWebhookAsync_EmailUnknownOrMissingEventType_ReturnsFalseAndPublishesNothing(string payload)
    {
        var result = await _sut.HandleWebhookAsync("email-service", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_ShippingWithTrackingNumber_PublishesShippingStatusChangedEvent()
    {
        const string payload = """{"status":"in_transit","tracking_number":"1Z999AA10123456784"}""";

        var result = await _sut.HandleWebhookAsync("shipping-provider", payload, Signature);

        result.Should().BeTrue();
        _eventBusMock.Verify(bus => bus.PublishAsync(It.IsAny<CustomEvent>()), Times.Once);
        _publishedEvents.Should().ContainSingle();
        _publishedEvents[0].EventName.Should().Be("ShippingStatusChanged");
        _publishedEvents[0].AggregateType.Should().Be("Shipment");
        _publishedEvents[0].Data["tracking_number"].ToString().Should().Be("1Z999AA10123456784");
        _publishedEvents[0].Data["status"].ToString().Should().Be("in_transit");
    }

    [Theory]
    [InlineData("""{"status":"in_transit"}""")]
    [InlineData("""{"status":"in_transit","tracking_number":"   "}""")]
    public async Task HandleWebhookAsync_ShippingWithoutTrackingNumber_ReturnsFalseAndPublishesNothing(string payload)
    {
        var result = await _sut.HandleWebhookAsync("shipping-provider", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_ShippingWithUnrecognisedEventType_StillPublishesWhenTrackingNumberPresent()
    {
        // The shipping handler does not dispatch on event_type; only tracking_number is required.
        const string payload = """{"event_type":"something_else","tracking_number":"1Z999AA10123456784"}""";

        var result = await _sut.HandleWebhookAsync("shipping-provider", payload, Signature);

        result.Should().BeTrue();
        _publishedEvents.Should().ContainSingle();
        _publishedEvents[0].EventName.Should().Be("ShippingStatusChanged");
    }

    [Fact]
    public async Task HandleWebhookAsync_UnknownProvider_ReturnsFalseAndPublishesNothing()
    {
        const string payload = """{"event_type":"payment_succeeded","order_id":42}""";

        var result = await _sut.HandleWebhookAsync("unknown-provider", payload, Signature);

        result.Should().BeFalse();
        _publishedEvents.Should().BeEmpty();
    }

    [Fact]
    public async Task HandleWebhookAsync_PublishThrows_ReturnsFalseInsteadOfThrowing()
    {
        var failingBus = new Mock<IEventBus>();
        failingBus
            .Setup(bus => bus.PublishAsync(It.IsAny<CustomEvent>()))
            .ThrowsAsync(new InvalidOperationException("Event bus unavailable"));
        var sut = new WebhookHandler(failingBus.Object, NullLogger<WebhookHandler>.Instance);
        const string payload = """{"event_type":"payment_succeeded","order_id":42}""";

        var result = await sut.HandleWebhookAsync("payment-provider", payload, Signature);

        result.Should().BeFalse();
    }
}
