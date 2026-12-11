using System.Net;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Integration;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="ExternalApiClient"/> class.
/// Uses a stub <see cref="HttpMessageHandler"/> and a zero retry delay so retry behaviour is verified without waiting.
/// </summary>
public class ExternalApiClientUnitTests
{
    private const string Endpoint = "/items";

    [Fact]
    public async Task GetAsync_SuccessOnFirstAttempt_ReturnsDeserializedBody()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK, "{\"name\":\"widget\"}"));
        var sut = CreateClient(handler, new ExternalApiConfig { RetryBaseDelay = TimeSpan.Zero });

        var result = await sut.GetAsync<Payload>(Endpoint);

        result.Name.Should().Be("widget");
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task GetAsync_ServiceUnavailableThenOk_SucceedsAfterOneRetry()
    {
        var handler = new StubHandler(n => n == 1
            ? Respond(HttpStatusCode.ServiceUnavailable)
            : Respond(HttpStatusCode.OK, "{\"name\":\"widget\"}"));
        var sut = CreateClient(handler, new ExternalApiConfig { RetryBaseDelay = TimeSpan.Zero });

        var result = await sut.GetAsync<Payload>(Endpoint);

        result.Name.Should().Be("widget");
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task GetAsync_ThreeInternalServerErrors_ThrowsExternalApiExceptionWithStatus500AfterMaxRetries()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.InternalServerError));
        var config = new ExternalApiConfig { MaxRetries = 3, RetryBaseDelay = TimeSpan.Zero };
        var sut = CreateClient(handler, config);

        var exception = await Assert.ThrowsAsync<ExternalApiException>(() => sut.GetAsync<Payload>(Endpoint));

        exception.StatusCode.Should().Be(500);
        handler.Calls.Should().Be(config.MaxRetries);
    }

    [Fact]
    public async Task GetAsync_NotFound_IsNotRetried()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.NotFound));
        var sut = CreateClient(handler, new ExternalApiConfig { RetryBaseDelay = TimeSpan.Zero });

        var exception = await Assert.ThrowsAsync<ExternalApiException>(() => sut.GetAsync<Payload>(Endpoint));

        exception.StatusCode.Should().Be(404);
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PostAsync_ServerErrorWithDefaultConfig_IsNotRetried()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.ServiceUnavailable));
        var sut = CreateClient(handler, new ExternalApiConfig { RetryBaseDelay = TimeSpan.Zero });

        var exception = await Assert.ThrowsAsync<ExternalApiException>(() => sut.PostAsync<Payload>(Endpoint, new { Name = "widget" }));

        exception.StatusCode.Should().Be(503);
        handler.Calls.Should().Be(1);
    }

    [Fact]
    public async Task PostAsync_ServerErrorWhenRetryPostRequestsEnabled_SucceedsAfterOneRetry()
    {
        var handler = new StubHandler(n => n == 1
            ? Respond(HttpStatusCode.ServiceUnavailable)
            : Respond(HttpStatusCode.OK, "{\"name\":\"widget\"}"));
        var sut = CreateClient(handler, new ExternalApiConfig { RetryBaseDelay = TimeSpan.Zero, RetryPostRequests = true });

        var result = await sut.PostAsync<Payload>(Endpoint, new { Name = "widget" });

        result.Name.Should().Be("widget");
        handler.Calls.Should().Be(2);
    }

    [Fact]
    public async Task GetAsync_CancelledDuringAttempt_ThrowsOperationCanceledExceptionWithoutFurtherAttempts()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(_ =>
        {
            cts.Cancel();
            return Respond(HttpStatusCode.ServiceUnavailable);
        });
        var sut = CreateClient(handler, new ExternalApiConfig { MaxRetries = 3, RetryBaseDelay = TimeSpan.Zero });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sut.GetAsync<Payload>(Endpoint, cts.Token));

        handler.Calls.Should().Be(1);
    }

    [Fact]
    public void Constructor_MaxRetriesBelowOne_ThrowsArgumentOutOfRangeException()
    {
        var handler = new StubHandler(_ => Respond(HttpStatusCode.OK));

        var act = () => CreateClient(handler, new ExternalApiConfig { MaxRetries = 0 });

        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static ExternalApiClient CreateClient(StubHandler handler, ExternalApiConfig config)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        return new ExternalApiClient(httpClient, NullLogger<ExternalApiClient>.Instance, config);
    }

    private static HttpResponseMessage Respond(HttpStatusCode statusCode, string body = "")
    {
        return new HttpResponseMessage(statusCode) { Content = new StringContent(body) };
    }

    public sealed class Payload
    {
        public string Name { get; set; } = "";
    }

    /// <summary>
    /// Returns a response built by a delegate for each call and counts calls.
    /// </summary>
    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<int, HttpResponseMessage> _respond;

        public StubHandler(Func<int, HttpResponseMessage> respond)
        {
            _respond = respond;
        }

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_respond(Calls));
        }
    }
}
