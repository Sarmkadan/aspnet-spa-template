#nullable enable
using AspNetSpaTemplate.Constants;
using AspNetSpaTemplate.Data.Repositories;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
using AspNetSpaTemplate.Services;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="OrderService"/> class.
/// Tests various order-related operations including retrieval, creation, status updates,
/// discount application, and revenue calculations.
/// </summary>
public sealed class OrderServiceTests
{
    private readonly Mock<OrderRepository> _mockOrderRepository;
    private readonly Mock<ProductRepository> _mockProductRepository;
    private readonly Mock<IHttpContextAccessor> _mockHttpContextAccessor;
    private readonly OrderService _orderService;

    /// <summary>
    /// Initializes a new instance of the <see cref="OrderServiceTests"/> class.
    /// Sets up mock repositories and creates an instance of <see cref="OrderService"/> for testing.
    /// </summary>
    public OrderServiceTests()
    {
        _mockOrderRepository = new Mock<OrderRepository>();
        _mockProductRepository = new Mock<ProductRepository>();
        _mockHttpContextAccessor = new Mock<IHttpContextAccessor>();
        _orderService = new OrderService(_mockOrderRepository.Object, _mockProductRepository.Object, NullLogger<OrderService>.Instance, _mockHttpContextAccessor.Object);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.GetOrderByIdAsync"/> method with a valid order ID.
    /// Verifies that the service returns the correct order response when the order exists.
    /// </summary>
    [Fact]
    public async Task GetOrderByIdAsync_WithValidId_ReturnsOrderResponse()
    {
        // Arrange
        var orderId = 1;
        var order = new Order { Id = orderId, OrderNumber = "ORD-001", Status = OrderStatus.Pending, UserId = 10 };
        _mockOrderRepository.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);

        // Act
        var result = await _orderService.GetOrderByIdAsync(orderId);

        // Assert
        result.Should().NotBeNull();
        result?.OrderNumber.Should().Be("ORD-001");
        _mockOrderRepository.Verify(r => r.GetByIdAsync(orderId), Times.Once);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.GetOrderByIdAsync"/> method with an invalid order ID.
    /// Verifies that the service throws a <see cref="NotFoundException"/> when the order does not exist.
    /// </summary>
    [Fact]
    public async Task GetOrderByIdAsync_WithInvalidId_ThrowsNotFoundException()
    {
        // Arrange
        var orderId = 999;
        _mockOrderRepository.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync((Order?)null);

        // Act
        var act = () => _orderService.GetOrderByIdAsync(orderId);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    /// <summary>
    /// Tests the <see cref="OrderService.CreateOrderAsync"/> method with a valid request.
    /// Verifies that the service creates an order successfully with the correct calculations.
    /// </summary>
    [Fact]
    public async Task CreateOrderAsync_WithValidRequest_CreatesOrder()
    {
        // Arrange
        var userId = 5;
        var productId = 10;
        var product = new Product { Id = productId, Name = "Widget", Price = 100m, StockQuantity = 10, IsAvailable = true };
        var request = new CreateOrderRequest
        {
            Items = new List<OrderItemRequest> { new OrderItemRequest { ProductId = productId, Quantity = 2 } },
            ShippingAddress = "123 Main St",
            BillingAddress = "123 Main St",
            Notes = ""
        };

        _mockProductRepository.Setup(r => r.GetByIdAsync(productId)).ReturnsAsync(product);
        _mockOrderRepository.Setup(r => r.Add(It.IsAny<Order>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.CreateOrderAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.OrderNumber.Should().StartWith("ORD-");
        result.SubTotal.Should().Be(200m); // 100 * 2
        _mockOrderRepository.Verify(r => r.Add(It.IsAny<Order>()), Times.Once);
        _mockOrderRepository.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.CreateOrderAsync"/> method with an empty items list.
    /// Verifies that the service throws a <see cref="ValidationException"/> when no items are provided.
    /// </summary>
    [Fact]
    public async Task CreateOrderAsync_WithEmptyItems_ThrowsValidationException()
    {
        // Arrange
        var userId = 5;
        var request = new CreateOrderRequest { Items = new List<OrderItemRequest>() };

        // Act
        var act = () => _orderService.CreateOrderAsync(userId, request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    /// <summary>
    /// Tests the <see cref="OrderService.CreateOrderAsync"/> method with null items.
    /// Verifies that the service throws a <see cref="ValidationException"/> when items are null.
    /// </summary>
    [Fact]
    public async Task CreateOrderAsync_WithNullItems_ThrowsValidationException()
    {
        // Arrange
        var userId = 5;
        var request = new CreateOrderRequest { Items = null! };

        // Act
        var act = () => _orderService.CreateOrderAsync(userId, request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    /// <summary>
    /// Tests the <see cref="OrderService.CreateOrderAsync"/> method with insufficient stock.
    /// Verifies that the service throws a <see cref="BusinessException"/> when product stock is insufficient.
    /// </summary>
    [Fact]
    public async Task CreateOrderAsync_WithInsufficientStock_ThrowsBusinessException()
    {
        // Arrange
        var userId = 5;
        var productId = 10;
        var product = new Product { Id = productId, Name = "Widget", Price = 100m, StockQuantity = 1, IsAvailable = true };
        var request = new CreateOrderRequest
        {
            Items = new List<OrderItemRequest> { new OrderItemRequest { ProductId = productId, Quantity = 5 } },
            ShippingAddress = "123 Main St",
            BillingAddress = "123 Main St",
            Notes = ""
        };

        _mockProductRepository.Setup(r => r.GetByIdAsync(productId)).ReturnsAsync(product);

        // Act
        var act = () => _orderService.CreateOrderAsync(userId, request);

        // Assert
        await act.Should().ThrowAsync<BusinessException>().WithMessage("*Insufficient stock*");
    }

    /// <summary>
    /// Tests the <see cref="OrderService.UpdateOrderStatusAsync"/> method with a valid status.
    /// Verifies that the service updates the order status successfully.
    /// </summary>
    [Fact]
    public async Task UpdateOrderStatusAsync_WithValidStatus_UpdatesOrderStatus()
    {
        // Arrange
        var orderId = 1;
        var order = new Order { Id = orderId, Status = OrderStatus.Pending };
        var request = new UpdateOrderStatusRequest { Status = "Processing", TrackingNumber = null };

        _mockOrderRepository.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        _mockOrderRepository.Setup(r => r.Update(It.IsAny<Order>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.UpdateOrderStatusAsync(orderId, request);

        // Assert
        result.Should().NotBeNull();
        _mockOrderRepository.Verify(r => r.Update(It.IsAny<Order>()), Times.Once);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.ApplyDiscountAsync"/> method with a valid discount.
    /// Verifies that the service applies the discount to the order correctly.
    /// </summary>
    [Fact]
    public async Task ApplyDiscountAsync_WithValidDiscount_AppliesToOrder()
    {
        // Arrange
        var orderId = 1;
        var order = new Order { Id = orderId, SubTotal = 100m, TaxAmount = 10m, ShippingCost = 5m, Discount = 0m, Status = OrderStatus.Pending };
        var request = new ApplyDiscountRequest { DiscountAmount = 10m };

        _mockOrderRepository.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);
        _mockOrderRepository.Setup(r => r.Update(It.IsAny<Order>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.ApplyDiscountAsync(orderId, request);

        // Assert
        result.Should().NotBeNull();
        result.Discount.Should().Be(10m);
        _mockOrderRepository.Verify(r => r.Update(It.IsAny<Order>()), Times.Once);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.ApplyDiscountAsync"/> method on a finalized order.
    /// Verifies that the service throws a <see cref="BusinessException"/> when trying to apply discount to a delivered order.
    /// </summary>
    [Fact]
    public async Task ApplyDiscountAsync_ToFinalizedOrder_ThrowsBusinessException()
    {
        // Arrange
        var orderId = 1;
        var order = new Order { Id = orderId, Status = OrderStatus.Delivered };
        var request = new ApplyDiscountRequest { DiscountAmount = 10m };

        _mockOrderRepository.Setup(r => r.GetByIdAsync(orderId)).ReturnsAsync(order);

        // Act
        var act = () => _orderService.ApplyDiscountAsync(orderId, request);

        // Assert
        await act.Should().ThrowAsync<BusinessException>().WithMessage("*Cannot apply discount*");
    }

    /// <summary>
    /// Tests the <see cref="OrderService.GetUserOrdersAsync"/> method with a valid user ID.
    /// Verifies that the service returns the correct list of orders for the specified user.
    /// </summary>
    [Fact]
    public async Task GetUserOrdersAsync_WithValidUserId_ReturnsUserOrders()
    {
        // Arrange
        var userId = 5;
        var orders = new List<Order>
        {
            new Order { Id = 1, UserId = userId, Status = OrderStatus.Pending },
            new Order { Id = 2, UserId = userId, Status = OrderStatus.Processing }
        };
        _mockOrderRepository.Setup(r => r.GetUserOrdersAsync(userId, It.IsAny<int>(), It.IsAny<int>())).ReturnsAsync(orders);

        // Act
        var result = await _orderService.GetUserOrdersAsync(userId);

        // Assert
        result.Should().HaveCount(2);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.GetPendingOrdersAsync"/> method.
    /// Verifies that the service returns all orders with Pending status.
    /// </summary>
    [Fact]
    public async Task GetPendingOrdersAsync_ReturnsPendingOrders()
    {
        // Arrange
        var orders = new List<Order>
        {
            new Order { Id = 1, Status = OrderStatus.Pending },
            new Order { Id = 2, Status = OrderStatus.Pending }
        };
        _mockOrderRepository.Setup(r => r.GetPendingOrdersAsync()).ReturnsAsync(orders);

        // Act
        var result = await _orderService.GetPendingOrdersAsync();

        // Assert
        result.Should().HaveCount(2);
    }

    /// <summary>
    /// Tests the <see cref="OrderService.GetTotalRevenueAsync"/> method.
    /// Verifies that the service returns the correct total revenue amount.
    /// </summary>
    [Fact]
    public async Task GetTotalRevenueAsync_ReturnsCorrectTotal()
    {
        // Arrange
        var expectedRevenue = 1000m;
        _mockOrderRepository.Setup(r => r.GetTotalRevenueAsync()).ReturnsAsync(expectedRevenue);

        // Act
        var result = await _orderService.GetTotalRevenueAsync();

        // Assert
        result.Should().Be(expectedRevenue);
    }

    /// <summary>
    /// Tests that cancelling an order returns the stock of every order line to its product.
    /// </summary>
    [Fact]
    public async Task CancelOrderAsync_WithItems_RestoresStockForEveryLine()
    {
        // Arrange
        var userId = 10;
        var order = CreateOrderWithItems(1, userId, OrderStatus.Pending, (productId: 100, quantity: 2), (productId: 200, quantity: 3));
        var firstProduct = CreateProduct(100, stock: 8);
        var secondProduct = CreateProduct(200, stock: 5);

        _mockOrderRepository.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockProductRepository.Setup(r => r.GetByIdAsync(100)).ReturnsAsync(firstProduct);
        _mockProductRepository.Setup(r => r.GetByIdAsync(200)).ReturnsAsync(secondProduct);
        _mockOrderRepository.Setup(r => r.Update(It.IsAny<Order>()));
        _mockProductRepository.Setup(r => r.Update(It.IsAny<Product>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.CancelOrderAsync(order.Id, userId);

        // Assert
        result.Status.Should().Be(OrderStatus.Cancelled.ToDisplayName());
        firstProduct.StockQuantity.Should().Be(10);
        secondProduct.StockQuantity.Should().Be(8);
        _mockProductRepository.Verify(r => r.Update(firstProduct), Times.Once);
        _mockProductRepository.Verify(r => r.Update(secondProduct), Times.Once);
        _mockOrderRepository.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    /// <summary>
    /// Tests that cancelling an order through <see cref="OrderService.UpdateOrderStatusAsync"/> with status "Cancelled"
    /// returns the stock of every order line to its product.
    /// </summary>
    [Fact]
    public async Task UpdateOrderStatusAsync_WithCancelledStatus_RestoresStock()
    {
        // Arrange
        var order = CreateOrderWithItems(2, 10, OrderStatus.Processing, (productId: 100, quantity: 4));
        var product = CreateProduct(100, stock: 1);
        var request = new UpdateOrderStatusRequest { Status = "Cancelled" };

        _mockOrderRepository.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockProductRepository.Setup(r => r.GetByIdAsync(100)).ReturnsAsync(product);
        _mockOrderRepository.Setup(r => r.Update(It.IsAny<Order>()));
        _mockProductRepository.Setup(r => r.Update(It.IsAny<Product>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.UpdateOrderStatusAsync(order.Id, request);

        // Assert
        result.Status.Should().Be(OrderStatus.Cancelled.ToDisplayName());
        product.StockQuantity.Should().Be(5);
        _mockProductRepository.Verify(r => r.Update(product), Times.Once);
        _mockOrderRepository.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    /// <summary>
    /// Tests that a cancellation rejected by <see cref="Order.CanBeCancelled"/> does not change any product stock.
    /// </summary>
    [Fact]
    public async Task CancelOrderAsync_WhenNotCancellable_DoesNotTouchStock()
    {
        // Arrange
        var userId = 10;
        var order = CreateOrderWithItems(3, userId, OrderStatus.Delivered, (productId: 100, quantity: 2));
        var product = CreateProduct(100, stock: 8);

        _mockOrderRepository.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockProductRepository.Setup(r => r.GetByIdAsync(100)).ReturnsAsync(product);

        // Act
        var act = () => _orderService.CancelOrderAsync(order.Id, userId);

        // Assert
        await act.Should().ThrowAsync<BusinessException>();
        product.StockQuantity.Should().Be(8);
        _mockProductRepository.Verify(r => r.GetByIdAsync(It.IsAny<int>()), Times.Never);
        _mockProductRepository.Verify(r => r.Update(It.IsAny<Product>()), Times.Never);
        _mockOrderRepository.Verify(r => r.SaveChangesAsync(), Times.Never);
    }

    /// <summary>
    /// Tests that cancelling an order whose product no longer exists still cancels the order
    /// and restores stock for the remaining lines.
    /// </summary>
    [Fact]
    public async Task CancelOrderAsync_WithMissingProduct_StillCancelsOrder()
    {
        // Arrange
        var userId = 10;
        var order = CreateOrderWithItems(4, userId, OrderStatus.Pending, (productId: 100, quantity: 2), (productId: 200, quantity: 3));
        var existingProduct = CreateProduct(200, stock: 5);

        _mockOrderRepository.Setup(r => r.GetByIdAsync(order.Id)).ReturnsAsync(order);
        _mockProductRepository.Setup(r => r.GetByIdAsync(100)).ReturnsAsync((Product?)null);
        _mockProductRepository.Setup(r => r.GetByIdAsync(200)).ReturnsAsync(existingProduct);
        _mockOrderRepository.Setup(r => r.Update(It.IsAny<Order>()));
        _mockProductRepository.Setup(r => r.Update(It.IsAny<Product>()));
        _mockOrderRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _orderService.CancelOrderAsync(order.Id, userId);

        // Assert
        result.Status.Should().Be(OrderStatus.Cancelled.ToDisplayName());
        existingProduct.StockQuantity.Should().Be(8);
        _mockProductRepository.Verify(r => r.Update(It.IsAny<Product>()), Times.Once);
        _mockOrderRepository.Verify(r => r.SaveChangesAsync(), Times.Once);
    }

    private static Order CreateOrderWithItems(int orderId, int userId, OrderStatus status, params (int productId, int quantity)[] lines)
    {
        return new Order
        {
            Id = orderId,
            UserId = userId,
            OrderNumber = $"ORD-TEST-{orderId:D3}",
            Status = status,
            Items = lines.Select(l => new OrderItem { ProductId = l.productId, Quantity = l.quantity }).ToList()
        };
    }

    private static Product CreateProduct(int productId, int stock)
    {
        return new Product
        {
            Id = productId,
            Name = $"Product {productId}",
            Price = 10m,
            StockQuantity = stock,
            IsAvailable = true,
            Category = ProductCategory.Electronics
        };
    }
}