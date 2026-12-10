#nullable enable

using AspNetSpaTemplate.Caching;
using AspNetSpaTemplate.Constants;
using AspNetSpaTemplate.Controllers;
using AspNetSpaTemplate.Data;
using AspNetSpaTemplate.Data.Repositories;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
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

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Tests that order endpoints enforce authentication and ownership.
/// </summary>
public sealed class OrderControllerOwnershipTests
{
    private const int OwnerUserId = 1;
    private const int OtherUserId = 2;

    private readonly OrderService _orderService;
    private readonly OrdersController _controller;
    private readonly int _orderId;

    public OrderControllerOwnershipTests()
    {
        var dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        var dbContext = new AppDbContext(dbOptions);

        // Real service so the ownership check in GetOrderForUserAsync is exercised.
        _orderService = new OrderService(
            new OrderRepository(dbContext),
            new ProductRepository(dbContext),
            NullLogger<OrderService>.Instance,
            new Mock<IHttpContextAccessor>().Object);

        var order = new Order
        {
            UserId = OwnerUserId,
            OrderNumber = "ORD-OWN-001",
            Status = OrderStatus.Pending,
            Total = 100m,
            OrderedAt = DateTime.UtcNow
        };
        dbContext.Orders.Add(order);
        dbContext.SaveChanges();
        _orderId = order.Id;

        _controller = new OrdersController(_orderService, new Mock<ICacheService>().Object);
        _controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
    }

    /// <summary>
    /// Sets the caller on the controller. A null userId produces an unauthenticated principal.
    /// </summary>
    private void SignIn(int? userId)
    {
        var identity = userId.HasValue
            ? new ClaimsIdentity(new[] { new Claim("sub", userId.Value.ToString()) }, "Test")
            : new ClaimsIdentity();

        _controller.ControllerContext.HttpContext.User = new ClaimsPrincipal(identity);
    }

    /// <summary>
    /// Tests that GetOrder returns 401 when the caller is anonymous.
    /// </summary>
    [Fact]
    public async Task GetOrder_AnonymousCaller_ReturnsUnauthorized()
    {
        // Arrange
        SignIn(null);

        // Act
        var result = await _controller.GetOrder(_orderId);

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
    }

    /// <summary>
    /// Tests that GetOrder returns the order to its owner.
    /// </summary>
    [Fact]
    public async Task GetOrder_OwnerCaller_ReturnsOk()
    {
        // Arrange
        SignIn(OwnerUserId);

        // Act
        var result = await _controller.GetOrder(_orderId);

        // Assert
        var okResult = result as ObjectResult;
        okResult.Should().NotBeNull();
        okResult?.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    /// <summary>
    /// Tests that GetOrder reports another user's order as not found, so existence is not leaked.
    /// The exception is mapped to 404 by ExceptionHandlingMiddleware.
    /// </summary>
    [Fact]
    public async Task GetOrder_DifferentUser_ThrowsNotFound()
    {
        // Arrange
        SignIn(OtherUserId);

        // Act
        Func<Task> act = () => _controller.GetOrder(_orderId);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    /// <summary>
    /// Tests that GetUserOrders returns 401 when the caller is anonymous.
    /// </summary>
    [Fact]
    public async Task GetUserOrders_AnonymousCaller_ReturnsUnauthorized()
    {
        // Arrange
        SignIn(null);

        // Act
        var result = await _controller.GetUserOrders(OwnerUserId);

        // Assert
        result.Should().BeOfType<UnauthorizedResult>();
    }

    /// <summary>
    /// Tests that GetUserOrders returns 403 when a user requests another user's order list.
    /// </summary>
    [Fact]
    public async Task GetUserOrders_DifferentUser_ReturnsForbidden()
    {
        // Arrange
        SignIn(OtherUserId);

        // Act
        var result = await _controller.GetUserOrders(OwnerUserId);

        // Assert
        result.Should().BeOfType<ForbidResult>();
    }

    /// <summary>
    /// Tests that GetUserOrders returns the list to the user it belongs to.
    /// </summary>
    [Fact]
    public async Task GetUserOrders_OwnerCaller_ReturnsOk()
    {
        // Arrange
        SignIn(OwnerUserId);

        // Act
        var result = await _controller.GetUserOrders(OwnerUserId);

        // Assert
        var okResult = result as ObjectResult;
        okResult.Should().NotBeNull();
        okResult?.StatusCode.Should().Be(StatusCodes.Status200OK);
    }
}
