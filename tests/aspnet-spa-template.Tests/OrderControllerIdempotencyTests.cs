#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =====================================================================

using AspNetSpaTemplate.Caching;
using AspNetSpaTemplate.Controllers;
using AspNetSpaTemplate.Data;
using AspNetSpaTemplate.Data.Repositories;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using System;
using System.Security.Claims;
using System.Threading;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Tests for order creation idempotency functionality.
/// Uses a real <see cref="MemoryCacheService"/> so that the per-key creation lock is exercised,
/// and a mocked <see cref="OrderService"/> whose <c>CreateOrderAsync</c> is virtual.
/// </summary>
public sealed class OrderControllerIdempotencyTests
{
    private const string Created = "Order created successfully";
    private const string Replayed = "Order created successfully (idempotent)";

    private readonly Mock<OrderService> _orderServiceMock;
    private readonly MemoryCacheService _cacheService;

    public OrderControllerIdempotencyTests()
    {
        // OrderService is mocked through its virtual CreateOrderAsync; its constructor needs real repositories.
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var dbContext = new AppDbContext(dbOptions);

        _orderServiceMock = new Mock<OrderService>(
            new OrderRepository(dbContext),
            new ProductRepository(dbContext),
            NullLogger<OrderService>.Instance,
            new Mock<IHttpContextAccessor>().Object);
        _cacheService = new MemoryCacheService(NullLogger<MemoryCacheService>.Instance);
    }

    /// <summary>
    /// Creates a controller for the given user whose request carries the optional Idempotency-Key header.
    /// Each call gets its own HttpContext, so controllers can be used from parallel tasks.
    /// </summary>
    private OrdersController CreateController(int userId, string? idempotencyKey)
    {
        var httpContext = new DefaultHttpContext
        {
            // Controller reads the user id from the "sub" claim.
            User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", userId.ToString()) }, "Test"))
        };

        if (idempotencyKey is not null)
            httpContext.Request.Headers["Idempotency-Key"] = idempotencyKey;

        return new OrdersController(_orderServiceMock.Object, _cacheService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext
            }
        };
    }

    private static CreateOrderRequest CreateRequest() => new()
    {
        Items = new List<OrderItemRequest> { new() { ProductId = 1, Quantity = 2 } },
        ShippingAddress = "123 Test St"
    };

    private static OrderResponse CreateOrderResponse(int id) => new()
    {
        Id = id,
        OrderNumber = $"ORD-{id:000}",
        Status = "Pending",
        Total = 100m,
        Items = new List<OrderItemResponse> { new() { ProductId = 1, Quantity = 2, Total = 100m } }
    };

    private static string CacheKey(int userId, string idempotencyKey) => $"idempotency:order:{userId}:{idempotencyKey}";

    private static SuccessResponse<OrderResponse> SuccessBody(IActionResult result)
    {
        var objectResult = result as ObjectResult;
        objectResult.Should().NotBeNull();
        objectResult!.StatusCode.Should().Be(StatusCodes.Status201Created);
        return (SuccessResponse<OrderResponse>)objectResult.Value!;
    }

    /// <summary>
    /// Tests that CreateOrder returns cached response when idempotency key is provided and response exists in cache.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithValidIdempotencyKey_WhenResponseCached_ReturnsCachedResponse()
    {
        // Arrange
        var request = CreateRequest();
        var cachedOrder = CreateOrderResponse(1);
        var idempotencyKey = Guid.NewGuid().ToString();

        await _cacheService.SetAsync(CacheKey(1, idempotencyKey), cachedOrder, TimeSpan.FromHours(24));
        var controller = CreateController(1, idempotencyKey);

        // Act
        var result = await controller.CreateOrder(request);

        // Assert
        var body = SuccessBody(result);
        body.Should().BeEquivalentTo(new SuccessResponse<OrderResponse>(cachedOrder, Replayed));
        _orderServiceMock.Verify(o => o.CreateOrderAsync(It.IsAny<int>(), It.IsAny<CreateOrderRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    /// <summary>
    /// Tests that CreateOrder stores response in cache when idempotency key is provided.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithValidIdempotencyKey_StoresResponseInCache()
    {
        // Arrange
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(1);
        var idempotencyKey = Guid.NewGuid().ToString();

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdOrder);
        var controller = CreateController(1, idempotencyKey);

        // Act
        var result = await controller.CreateOrder(request);

        // Assert
        var body = SuccessBody(result);
        body.Message.Should().Be(Created);
        body.Data.Should().BeSameAs(createdOrder);

        var cached = await _cacheService.GetAsync<OrderResponse>(CacheKey(1, idempotencyKey));
        cached.Should().BeSameAs(createdOrder);
    }

    /// <summary>
    /// Tests that CreateOrder works normally when no idempotency key is provided.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithoutIdempotencyKey_WorksNormally()
    {
        // Arrange
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(1);

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdOrder);
        var controller = CreateController(1, idempotencyKey: null);

        // Act
        var result = await controller.CreateOrder(request);

        // Assert
        var body = SuccessBody(result);
        body.Should().BeEquivalentTo(new SuccessResponse<OrderResponse>(createdOrder, Created));
        _orderServiceMock.Verify(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()), Times.Once);
        (await _cacheService.GetKeysAsync("idempotency:*")).Should().BeEmpty();
    }

    /// <summary>
    /// Tests that CreateOrder works with empty idempotency key.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithEmptyIdempotencyKey_WorksNormally()
    {
        // Arrange
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(1);

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdOrder);
        var controller = CreateController(1, string.Empty);

        // Act
        var result = await controller.CreateOrder(request);

        // Assert
        var body = SuccessBody(result);
        body.Message.Should().Be(Created);
        _orderServiceMock.Verify(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()), Times.Once);
        (await _cacheService.GetKeysAsync("idempotency:*")).Should().BeEmpty();
    }

    /// <summary>
    /// Tests that concurrent CreateOrder calls sharing one idempotency key create the order exactly once
    /// and every caller receives that same order.
    /// </summary>
    [Fact]
    public async Task CreateOrder_ConcurrentCallsWithSameKey_CreatesOnceAndReturnsSameOrder()
    {
        // Arrange
        const int callers = 20;
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(42);
        var idempotencyKey = Guid.NewGuid().ToString();
        var creations = 0;

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .Returns(async (int userId, CreateOrderRequest r, CancellationToken ct) =>
            {
                Interlocked.Increment(ref creations);
                // Hold the creation long enough that the other callers arrive while it is in flight.
                await Task.Delay(100, ct);
                return createdOrder;
            });

        // Act
        var results = await Task.WhenAll(Enumerable.Range(0, callers)
            .Select(_ => Task.Run(() => CreateController(1, idempotencyKey).CreateOrder(request))));

        // Assert
        creations.Should().Be(1);
        _orderServiceMock.Verify(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()), Times.Once);

        var bodies = results.Select(SuccessBody).ToList();
        bodies.Should().OnlyContain(b => b.Data!.Id == createdOrder.Id);
        bodies.Count(b => b.Message == Created).Should().Be(1);
        bodies.Count(b => b.Message == Replayed).Should().Be(callers - 1);
    }

    /// <summary>
    /// Tests that the same idempotency key used by two different users does not share a result.
    /// </summary>
    [Fact]
    public async Task CreateOrder_SameKeyDifferentUsers_DoesNotShareResults()
    {
        // Arrange
        var request = CreateRequest();
        var orderForUser1 = CreateOrderResponse(101);
        var orderForUser2 = CreateOrderResponse(202);
        var idempotencyKey = Guid.NewGuid().ToString();

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>())).ReturnsAsync(orderForUser1);
        _orderServiceMock.Setup(o => o.CreateOrderAsync(2, request, It.IsAny<CancellationToken>())).ReturnsAsync(orderForUser2);

        // Act
        var first = await CreateController(1, idempotencyKey).CreateOrder(request);
        var second = await CreateController(2, idempotencyKey).CreateOrder(request);

        // Assert
        var firstBody = SuccessBody(first);
        var secondBody = SuccessBody(second);
        firstBody.Data!.Id.Should().Be(101);
        firstBody.Message.Should().Be(Created);
        secondBody.Data!.Id.Should().Be(202);
        secondBody.Message.Should().Be(Created);

        _orderServiceMock.Verify(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()), Times.Once);
        _orderServiceMock.Verify(o => o.CreateOrderAsync(2, request, It.IsAny<CancellationToken>()), Times.Once);
    }

    /// <summary>
    /// Tests that a creation which throws is not cached, so a retry with the same key creates the order normally.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WhenCreationThrows_IsNotCached_AndRetryCreatesOrder()
    {
        // Arrange
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(7);
        var idempotencyKey = Guid.NewGuid().ToString();

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Insufficient stock"));

        // Act
        var failing = () => CreateController(1, idempotencyKey).CreateOrder(request);

        // Assert
        await failing.Should().ThrowAsync<InvalidOperationException>();
        (await _cacheService.ExistsAsync(CacheKey(1, idempotencyKey))).Should().BeFalse();

        // Retry with the same key after the failure succeeds and is a fresh creation.
        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdOrder);

        var retry = await CreateController(1, idempotencyKey).CreateOrder(request);

        var body = SuccessBody(retry);
        body.Message.Should().Be(Created);
        body.Data!.Id.Should().Be(createdOrder.Id);
        _orderServiceMock.Verify(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    /// <summary>
    /// Tests that an idempotency key longer than 128 characters is rejected with 400 and nothing is cached.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithIdempotencyKeyOver128Characters_ReturnsBadRequest()
    {
        // Arrange
        var request = CreateRequest();
        var tooLongKey = new string('k', 129);

        // Act
        var result = await CreateController(1, tooLongKey).CreateOrder(request);

        // Assert
        var objectResult = result as ObjectResult;
        objectResult.Should().NotBeNull();
        objectResult!.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        _orderServiceMock.Verify(o => o.CreateOrderAsync(It.IsAny<int>(), It.IsAny<CreateOrderRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        (await _cacheService.GetKeysAsync("idempotency:*")).Should().BeEmpty();
    }

    /// <summary>
    /// Tests that an idempotency key of exactly 128 characters is accepted.
    /// </summary>
    [Fact]
    public async Task CreateOrder_WithIdempotencyKeyOf128Characters_IsAccepted()
    {
        // Arrange
        var request = CreateRequest();
        var createdOrder = CreateOrderResponse(9);
        var maxKey = new string('k', 128);

        _orderServiceMock.Setup(o => o.CreateOrderAsync(1, request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(createdOrder);

        // Act
        var result = await CreateController(1, maxKey).CreateOrder(request);

        // Assert
        SuccessBody(result).Message.Should().Be(Created);
    }
}
