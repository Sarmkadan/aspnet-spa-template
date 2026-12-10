#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Text.Json;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Unit tests for <see cref="ExceptionHandlingMiddleware"/> using <see cref="DefaultHttpContext"/>.
/// </summary>
public sealed class ExceptionHandlingMiddlewareUnitTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static TheoryData<Exception, int, string> MappedExceptions => new()
    {
        { new NotFoundException("Order", 1), StatusCodes.Status404NotFound, "NOT_FOUND" },
        { new ValidationException("Items", "Order must contain at least one item"), StatusCodes.Status400BadRequest, "VALIDATION_ERROR" },
        { new BusinessException("Order cannot be cancelled", "ORDER_NOT_CANCELLABLE"), StatusCodes.Status400BadRequest, "ORDER_NOT_CANCELLABLE" },
        { new UnauthorizedAccessException("You can only cancel your own orders"), StatusCodes.Status403Forbidden, "FORBIDDEN" },
        { new InvalidOperationException("Cannot cancel order with status Shipped"), StatusCodes.Status409Conflict, "INVALID_STATE" },
        { new ArgumentOutOfRangeException("id", "Order ID must be greater than 0"), StatusCodes.Status400BadRequest, "INVALID_ARGUMENT" },
        { new ArgumentException("Discount amount cannot be negative"), StatusCodes.Status400BadRequest, "INVALID_ARGUMENT" },
        { new ExternalApiException("payments", "Invalid JSON payload from payments"), StatusCodes.Status502BadGateway, "EXTERNAL_API_ERROR" },
    };

    [Theory]
    [MemberData(nameof(MappedExceptions))]
    public async Task InvokeAsync_MappedException_WritesExpectedStatusErrorCodeAndTraceId(
        Exception exception,
        int expectedStatusCode,
        string expectedErrorCode)
    {
        var context = CreateContext();
        var middleware = CreateMiddleware(_ => throw exception);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(expectedStatusCode);
        context.Response.ContentType.Should().StartWith("application/json");

        var error = await ReadErrorAsync(context);
        error.StatusCode.Should().Be(expectedStatusCode);
        error.ErrorCode.Should().Be(expectedErrorCode);
        error.TraceId.Should().Be(context.TraceIdentifier);
    }

    [Fact]
    public async Task InvokeAsync_UnhandledException_Returns500WithoutLeakingMessage()
    {
        var context = CreateContext();
        var middleware = CreateMiddleware(_ => throw new InvalidDataException("secret-internal-detail"));

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);

        var error = await ReadErrorAsync(context);
        error.ErrorCode.Should().Be("INTERNAL_SERVER_ERROR");
        error.Message.Should().Be("An unexpected error occurred");
        error.TraceId.Should().Be(context.TraceIdentifier);
    }

    [Fact]
    public async Task InvokeAsync_ClientAbortedRequest_WritesNoBody()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var context = CreateContext();
        context.RequestAborted = cts.Token;
        var middleware = CreateMiddleware(_ => throw new OperationCanceledException(cts.Token));

        await middleware.InvokeAsync(context);

        context.Response.Body.Length.Should().Be(0);
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_ResponseAlreadyStarted_RethrowsWithoutWritingErrorBody()
    {
        var context = CreateContext(new StartedResponseFeature());
        var exception = new InvalidOperationException("boom after headers");

        var middleware = CreateMiddleware(async ctx =>
        {
            await ctx.Response.WriteAsync("partial");
            throw exception;
        });

        var act = () => middleware.InvokeAsync(context);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .Which.Should().BeSameAs(exception);

        context.Response.Body.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(context.Response.Body);
        (await reader.ReadToEndAsync()).Should().Be("partial");
    }

    private static ExceptionHandlingMiddleware CreateMiddleware(RequestDelegate next) =>
        new(next, NullLogger<ExceptionHandlingMiddleware>.Instance);

    private static DefaultHttpContext CreateContext(IHttpResponseFeature? responseFeature = null)
    {
        var context = new DefaultHttpContext
        {
            TraceIdentifier = "test-trace-id"
        };
        if (responseFeature is not null)
        {
            context.Features.Set(responseFeature);
        }

        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<ErrorResponse> ReadErrorAsync(HttpContext context)
    {
        context.Response.Body.Seek(0, SeekOrigin.Begin);
        var error = await JsonSerializer.DeserializeAsync<ErrorResponse>(context.Response.Body, JsonOptions);
        return error ?? throw new InvalidOperationException("Response body was empty.");
    }

    /// <summary>
    /// Response feature that reports the response as already started, simulating headers sent.
    /// </summary>
    private sealed class StartedResponseFeature : HttpResponseFeature
    {
        public override bool HasStarted => true;
    }
}
