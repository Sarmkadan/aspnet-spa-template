using System.Globalization;
using System.Net;
using AspNetSpaTemplate.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for <see cref="RateLimitingMiddleware"/> and <see cref="RateLimitStore"/>.
/// </summary>
public class RateLimitingMiddlewareTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task InvokeAsync_BurstLimitExceeded_Returns429WithRetryAfterOfAtLeastOneSecond()
    {
        var clock = new FakeTimeProvider(Start);
        var middleware = CreateMiddleware(new RateLimitConfig { BurstPerSecond = 3, RequestsPerMinute = 100 }, CreateStore(clock));

        for (var i = 0; i < 3; i++)
        {
            var allowed = await SendAsync(middleware);
            allowed.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }

        var rejected = await SendAsync(middleware);

        rejected.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        var retryAfter = int.Parse(rejected.Response.Headers["Retry-After"].ToString(), CultureInfo.InvariantCulture);
        retryAfter.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task InvokeAsync_RotatingUnauthenticatedBearerValues_FromSameIp_StillLimited()
    {
        var clock = new FakeTimeProvider(Start);
        var store = CreateStore(clock);
        var middleware = CreateMiddleware(new RateLimitConfig { BurstPerSecond = 3, RequestsPerMinute = 100 }, store);

        for (var i = 0; i < 3; i++)
        {
            var allowed = await SendAsync(middleware, authorization: $"Bearer random-{i}");
            allowed.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }

        var rejected = await SendAsync(middleware, authorization: "Bearer random-3");

        rejected.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
        store.TrackedClientCount.Should().Be(1);
    }

    [Fact]
    public async Task InvokeAsync_ExemptPath_IsNeverRateLimited()
    {
        var clock = new FakeTimeProvider(Start);
        var config = new RateLimitConfig { RequestsPerMinute = 2, BurstPerSecond = 2, ExemptPaths = new List<string> { "/health" } };
        var middleware = CreateMiddleware(config, CreateStore(clock));

        for (var i = 0; i < 20; i++)
        {
            var health = await SendAsync(middleware, path: "/health");
            health.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        }

        var nested = await SendAsync(middleware, path: "/health/live");
        nested.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_PathThatOnlySharesExemptPrefixText_IsStillRateLimited()
    {
        var clock = new FakeTimeProvider(Start);
        var config = new RateLimitConfig { RequestsPerMinute = 2, BurstPerSecond = 10, ExemptPaths = new List<string> { "/health" } };
        var middleware = CreateMiddleware(config, CreateStore(clock));

        await SendAsync(middleware, path: "/healthcheck");
        await SendAsync(middleware, path: "/healthcheck");
        var rejected = await SendAsync(middleware, path: "/healthcheck");

        rejected.Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);
    }

    [Fact]
    public async Task InvokeAsync_AfterMinuteWindowElapses_CounterResets()
    {
        var clock = new FakeTimeProvider(Start);
        var middleware = CreateMiddleware(new RateLimitConfig { RequestsPerMinute = 2, BurstPerSecond = 10 }, CreateStore(clock));

        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);

        clock.Advance(TimeSpan.FromMinutes(1));

        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_RejectedRequest_DoesNotConsumeOtherWindows()
    {
        var clock = new FakeTimeProvider(Start);
        var config = new RateLimitConfig { BurstPerSecond = 2, RequestsPerMinute = 4 };
        var middleware = CreateMiddleware(config, CreateStore(clock));

        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        // Rejected by the burst window; must not count toward the minute window.
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status429TooManyRequests);

        clock.Advance(TimeSpan.FromSeconds(1));

        // Minute window has used 2 of 4, so these two must still pass.
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
        (await SendAsync(middleware)).Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public void TryConsume_AtCapacityWithExpiredClients_EvictsThemAndStaysWithinCap()
    {
        var clock = new FakeTimeProvider(Start);
        var store = new RateLimitStore(clock, maxClients: 3);
        var config = new RateLimitConfig();

        for (var i = 0; i < 3; i++)
            store.TryConsume($"ip:{i}", config, out _).Should().BeTrue();
        store.TrackedClientCount.Should().Be(3);

        clock.Advance(TimeSpan.FromHours(2));

        for (var i = 3; i < 10; i++)
        {
            store.TryConsume($"ip:{i}", config, out _).Should().BeTrue();
            store.TrackedClientCount.Should().BeLessThanOrEqualTo(3);
        }
    }

    [Fact]
    public void TryConsume_AtCapacityWithActiveClients_StillBoundsTrackedClients()
    {
        var clock = new FakeTimeProvider(Start);
        var store = new RateLimitStore(clock, maxClients: 3);
        var config = new RateLimitConfig();

        for (var i = 0; i < 10; i++)
        {
            store.TryConsume($"ip:{i}", config, out _).Should().BeTrue();
            store.TrackedClientCount.Should().BeLessThanOrEqualTo(3);
        }
    }

    private static RateLimitStore CreateStore(TimeProvider clock) => new(clock);

    private static RateLimitingMiddleware CreateMiddleware(RateLimitConfig config, RateLimitStore store) =>
        new(_ => Task.CompletedTask, NullLogger<RateLimitingMiddleware>.Instance, store, Options.Create(config));

    private static async Task<HttpContext> SendAsync(
        RateLimitingMiddleware middleware,
        string ip = "203.0.113.5",
        string path = "/api/products",
        string? authorization = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        context.Request.Path = path;
        if (authorization is not null)
            context.Request.Headers.Authorization = authorization;

        await middleware.InvokeAsync(context);
        return context;
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
