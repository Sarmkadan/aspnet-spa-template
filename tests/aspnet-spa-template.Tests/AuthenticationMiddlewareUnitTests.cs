#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Security.Claims;
using System.Text.Json;
using AspNetSpaTemplate.Configuration;
using AspNetSpaTemplate.Middleware;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Unit tests for <see cref="AuthenticationMiddleware"/> using <see cref="DefaultHttpContext"/>.
/// </summary>
public sealed class AuthenticationMiddlewareUnitTests
{
    private const string ConfiguredKey = "test-only-api-key";

    [Fact]
    public async Task InvokeAsync_MissingToken_Returns401WithUnauthorizedCode()
    {
        var context = CreateContext();

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await ReadErrorCodeAsync(context)).Should().Be("UNAUTHORIZED");
    }

    [Fact]
    public async Task InvokeAsync_WrongKey_Returns401WithInvalidTokenCode()
    {
        var context = CreateContext(authorization: "Bearer wrong-key");

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await ReadErrorCodeAsync(context)).Should().Be("INVALID_TOKEN");
    }

    [Fact]
    public async Task InvokeAsync_NoKeysConfigured_RejectsPreviouslyHardcodedKey()
    {
        var context = CreateContext(authorization: "Bearer sk-dev-key-12345");

        var nextCalled = await InvokeAsync(context);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await ReadErrorCodeAsync(context)).Should().Be("INVALID_TOKEN");
    }

    [Fact]
    public async Task InvokeAsync_ConfiguredKey_SetsAuthenticatedUserPrincipal()
    {
        var context = CreateContext(authorization: $"Bearer {ConfiguredKey}");

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeTrue();
        context.User.Identity.Should().NotBeNull();
        context.User.Identity!.IsAuthenticated.Should().BeTrue();
        context.User.Identity.AuthenticationType.Should().Be("ApiKey");

        var sub = context.User.FindFirst("sub")?.Value;
        int.TryParse(sub, out var subUserId).Should().BeTrue();
        subUserId.Should().BeGreaterThanOrEqualTo(0);
        context.Items["UserId"].Should().Be(subUserId);
    }

    [Fact]
    public async Task InvokeAsync_ConfiguredKey_DoesNotStoreRawTokenInItems()
    {
        var context = CreateContext(authorization: $"Bearer {ConfiguredKey}");

        await InvokeAsync(context, ConfiguredKey);

        context.Items.ContainsKey("AuthToken").Should().BeFalse();
    }

    [Fact]
    public async Task InvokeAsync_ConfiguredKeyInQuery_SetsAuthenticatedUserPrincipal()
    {
        var context = CreateContext(path: "/api/orders", query: $"?api_key={ConfiguredKey}");

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeTrue();
        context.User.Identity!.IsAuthenticated.Should().BeTrue();
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    [InlineData("/api/users/login")]
    public async Task InvokeAsync_PublicPath_BypassesAuthentication(string path)
    {
        var context = CreateContext(path: path);

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeTrue();
        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task InvokeAsync_HealthcheckPrivatePath_IsNotTreatedAsPublic()
    {
        var context = CreateContext(path: "/healthcheck-private");

        var nextCalled = await InvokeAsync(context, ConfiguredKey);

        nextCalled.Should().BeFalse();
        context.Response.StatusCode.Should().Be(StatusCodes.Status401Unauthorized);
        (await ReadErrorCodeAsync(context)).Should().Be("UNAUTHORIZED");
    }

    private static DefaultHttpContext CreateContext(
        string path = "/api/orders",
        string? authorization = null,
        string? query = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Path = path;
        context.Request.QueryString = new QueryString(query ?? string.Empty);
        if (authorization is not null)
            context.Request.Headers["Authorization"] = authorization;
        context.Response.Body = new MemoryStream();
        return context;
    }

    private static async Task<bool> InvokeAsync(HttpContext context, params string[] apiKeys)
    {
        var options = new AspnetSpaTemplateOptions();
        options.ApiKeys.AddRange(apiKeys);

        var nextCalled = false;
        var middleware = new AuthenticationMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            NullLogger<AuthenticationMiddleware>.Instance,
            Options.Create(options));

        await middleware.InvokeAsync(context);
        return nextCalled;
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body);
        return document.RootElement.GetProperty("errorCode").GetString();
    }
}
