using System.Net;
using System.Text.RegularExpressions;
using AspNetSpaTemplate.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="CorrelationIdMiddleware"/> class and its
/// <see cref="CorrelationIdExtensions"/> and <see cref="CorrelationContext"/> helpers.
/// </summary>
public class CorrelationIdMiddlewareTests
{
    private const string HeaderName = "X-Correlation-Id";
    private const string ItemKey = "CorrelationId";
    private static readonly Regex GeneratedIdShape = new("^[0-9a-f]+-[A-Za-z0-9]{8}$", RegexOptions.CultureInvariant);

    [Fact]
    public async Task InvokeAsync_WithoutHeader_GeneratesIdInExpectedShape()
    {
        var context = CreateContext();

        await InvokeAsync(context, _ => Task.CompletedTask);

        var id = context.GetCorrelationId();
        id.Should().MatchRegex(GeneratedIdShape);
    }

    [Fact]
    public async Task InvokeAsync_TwoRequestsWithoutHeader_GetDifferentIds()
    {
        var first = CreateContext();
        var second = CreateContext();

        await InvokeAsync(first, _ => Task.CompletedTask);
        await InvokeAsync(second, _ => Task.CompletedTask);

        first.GetCorrelationId().Should().NotBeEmpty();
        second.GetCorrelationId().Should().NotBeEmpty();
        first.GetCorrelationId().Should().NotBe(second.GetCorrelationId());
    }

    [Theory]
    [InlineData("abc123")]
    [InlineData("req-42-ABC")]
    [InlineData("a")]
    public async Task InvokeAsync_WithValidHeader_ReusesIdVerbatim(string incoming)
    {
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().Be(incoming);
    }

    [Fact]
    public async Task InvokeAsync_WithSixtyFourCharacterHeader_KeepsIt()
    {
        var incoming = new string('a', 64);
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().Be(incoming);
    }

    [Fact]
    public async Task InvokeAsync_WithSixtyFiveCharacterHeader_ReplacesIt()
    {
        var incoming = new string('a', 65);
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().NotBe(incoming).And.MatchRegex(GeneratedIdShape);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public async Task InvokeAsync_WithEmptyOrWhitespaceHeader_ReplacesIt(string incoming)
    {
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().MatchRegex(GeneratedIdShape);
    }

    // Log-injection / header-injection defence: forbidden characters must never reach Items or the response header.
    [Theory]
    [InlineData("abc def")]
    [InlineData("abc\r\nSet-Cookie: x=1")]
    [InlineData("abc\ninjected")]
    [InlineData("abc<script>")]
    [InlineData("abc;drop")]
    [InlineData("abc_def")]
    [InlineData("abc.def")]
    public async Task InvokeAsync_WithForbiddenCharacters_DiscardsHeaderAndGeneratesId(string incoming)
    {
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().NotBe(incoming).And.MatchRegex(GeneratedIdShape);
    }

    // char.IsLetterOrDigit accepts non-ASCII letters, but the value is written to a response header,
    // so the middleware must accept ASCII letters and digits only.
    [Fact]
    public async Task InvokeAsync_WithNonAsciiLetters_DiscardsHeaderAndGeneratesId()
    {
        const string incoming = "идентификатор";
        var context = CreateContext(incoming);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.GetCorrelationId().Should().NotBe(incoming).And.MatchRegex(GeneratedIdShape);
    }

    [Fact]
    public async Task InvokeAsync_ResponseHeader_IsSetToContextIdWhenResponseStarts()
    {
        var context = CreateContext();
        var feature = new StartableResponseFeature();
        context.Features.Set<IHttpResponseFeature>(feature);

        await InvokeAsync(context, _ => Task.CompletedTask);

        context.Response.Headers.ContainsKey(HeaderName).Should().BeFalse();

        await feature.FireOnStartingAsync();

        context.Response.Headers[HeaderName].ToString().Should().Be(context.GetCorrelationId());
    }

    [Fact]
    public async Task InvokeAsync_CallsNextExactlyOnce_WithIdAlreadyInItems()
    {
        var context = CreateContext("trace-1");
        var callCount = 0;
        string? idSeenByNext = null;

        await InvokeAsync(context, ctx =>
        {
            callCount++;
            idSeenByNext = ctx.Items[ItemKey] as string;
            return Task.CompletedTask;
        });

        callCount.Should().Be(1);
        idSeenByNext.Should().Be("trace-1");
    }

    [Fact]
    public async Task InvokeAsync_WhenNextThrows_PropagatesException()
    {
        var context = CreateContext();

        Func<Task> act = () => InvokeAsync(context, _ => throw new InvalidOperationException("boom"));

        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
    }

    [Fact]
    public void GetCorrelationId_WhenItemAbsent_ReturnsEmptyString()
    {
        var context = new DefaultHttpContext();

        context.GetCorrelationId().Should().BeEmpty();
    }

    [Fact]
    public void SetCorrelationId_OverridesExistingValue()
    {
        var context = new DefaultHttpContext();
        context.Items[ItemKey] = "original";

        context.SetCorrelationId("replacement");

        context.GetCorrelationId().Should().Be("replacement");
    }

    [Fact]
    public void CorrelationContext_FromHttpContext_CopiesIdIpAndUserAgent()
    {
        var context = new DefaultHttpContext();
        context.SetCorrelationId("ctx-123");
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        context.Request.Headers["User-Agent"] = "TestAgent/1.0";

        var result = CorrelationContext.FromHttpContext(context);

        result.CorrelationId.Should().Be("ctx-123");
        result.ClientIp.Should().Be("203.0.113.7");
        result.UserAgent.Should().Be("TestAgent/1.0");
    }

    [Fact]
    public void CorrelationContext_FromHttpContext_WhenRemoteIpNull_UsesUnknown()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = null;

        var result = CorrelationContext.FromHttpContext(context);

        result.ClientIp.Should().Be("unknown");
    }

    private static DefaultHttpContext CreateContext(string? correlationIdHeader = null)
    {
        var context = new DefaultHttpContext();
        if (correlationIdHeader is not null)
            context.Request.Headers[HeaderName] = correlationIdHeader;
        return context;
    }

    private static Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var middleware = new CorrelationIdMiddleware(next, NullLogger<CorrelationIdMiddleware>.Instance);
        return middleware.InvokeAsync(context);
    }

    /// <summary>
    /// Response feature that records OnStarting callbacks so the test can fire them the way the server
    /// does just before headers are sent (<see cref="HttpResponseFeature"/> itself never runs them).
    /// </summary>
    private sealed class StartableResponseFeature : HttpResponseFeature
    {
        private readonly List<(Func<object, Task> Callback, object State)> _onStarting = new();

        public override void OnStarting(Func<object, Task> callback, object state)
        {
            _onStarting.Add((callback, state));
        }

        public async Task FireOnStartingAsync()
        {
            for (var i = _onStarting.Count - 1; i >= 0; i--)
            {
                await _onStarting[i].Callback(_onStarting[i].State);
            }
        }
    }
}
