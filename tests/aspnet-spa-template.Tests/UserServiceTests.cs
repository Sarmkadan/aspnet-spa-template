#nullable enable
using AspNetSpaTemplate.Data.Repositories;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
using AspNetSpaTemplate.Services;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace AspNetSpaTemplate.Tests;

/// <summary>
/// Contains unit tests for the <see cref="UserService"/> class.
/// Tests user management operations including retrieval, creation, update, authentication, and activation/deactivation.
/// </summary>
public sealed class UserServiceTests
{
    private readonly Mock<UserRepository> _mockUserRepository;
    private readonly Mock<ITokenService> _mockTokenService;
    private readonly UserService _userService;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserServiceTests"/> class.
    /// Sets up mock repository, mock token service and UserService instance for testing.
    /// </summary>
    public UserServiceTests()
    {
        _mockUserRepository = new Mock<UserRepository>();
        _mockTokenService = new Mock<ITokenService>();
        _mockTokenService.Setup(t => t.CreateToken(It.IsAny<User>())).Returns("signed-test-token");
        _userService = new UserService(_mockUserRepository.Object, NullLogger<UserService>.Instance, _mockTokenService.Object);
    }

    [Fact]
    /// <summary>
    /// Tests that GetUserByIdAsync returns a user when a valid ID is provided.
    /// Verifies that the service correctly retrieves and returns user data from the repository.
    /// </summary>
    public async Task GetUserByIdAsync_WithValidId_ReturnsUser()
    {
        // Arrange
        var userId = 1;
        var user = new User { Id = userId, FirstName = "John", LastName = "Doe", Email = "john@example.com", IsActive = true };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(user);

        // Act
        var result = await _userService.GetUserByIdAsync(userId);

        // Assert
        result.Should().NotBeNull();
        result?.FirstName.Should().Be("John");
        result?.LastName.Should().Be("Doe");
    }

    [Fact]
    /// <summary>
    /// Tests that GetUserByIdAsync throws NotFoundException when an invalid ID is provided.
    /// Verifies that the service properly handles non-existent user IDs.
    /// </summary>
    public async Task GetUserByIdAsync_WithInvalidId_ThrowsNotFoundException()
    {
        // Arrange
        var userId = 999;
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync((User?)null);

        // Act
        var act = () => _userService.GetUserByIdAsync(userId);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync successfully creates a user with valid request data.
    /// Verifies user creation flow including email validation, repository interaction, and return value.
    /// </summary>
    public async Task CreateUserAsync_WithValidRequest_CreatesUser()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            Email = "jane@example.com",
            Password = "SecurePassword123!",
            PhoneNumber = "1234567890",
            Address = "123 Main St",
            City = "Boston",
            PostalCode = "02101",
            Country = "USA"
        };
        _mockUserRepository.Setup(r => r.EmailExistsAsync(request.Email)).ReturnsAsync(false);
        _mockUserRepository.Setup(r => r.Add(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _userService.CreateUserAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.FirstName.Should().Be("Jane");
        result.LastName.Should().Be("Smith");
        result.Email.Should().Be("jane@example.com");
        _mockUserRepository.Verify(r => r.Add(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync throws ValidationException when email already exists.
    /// Verifies email uniqueness validation before user creation.
    /// </summary>
    public async Task CreateUserAsync_WithExistingEmail_ThrowsValidationException()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            Email = "existing@example.com",
            Password = "SecurePassword123!",
            PhoneNumber = null,
            Address = null,
            City = null,
            PostalCode = null,
            Country = null
        };
        _mockUserRepository.Setup(r => r.EmailExistsAsync(request.Email)).ReturnsAsync(true);

        // Act
        var act = () => _userService.CreateUserAsync(request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync throws ValidationException when first name is too short.
    /// Verifies first name length validation rules.
    /// </summary>
    public async Task CreateUserAsync_WithShortFirstName_ThrowsValidationException()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "A",
            LastName = "Smith",
            Email = "jane@example.com",
            Password = "SecurePassword123!",
            PhoneNumber = null,
            Address = null,
            City = null,
            PostalCode = null,
            Country = null
        };

        // Act
        var act = () => _userService.CreateUserAsync(request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync throws ValidationException when email format is invalid.
    /// Verifies email format validation rules.
    /// </summary>
    public async Task CreateUserAsync_WithInvalidEmail_ThrowsValidationException()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "John",
            LastName = "Doe",
            Email = "invalid",
            Password = "SecurePassword123!",
            PhoneNumber = null,
            Address = null,
            City = null,
            PostalCode = null,
            Country = null
        };

        // Act
        var act = () => _userService.CreateUserAsync(request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync throws ValidationException when password is too short.
    /// Verifies password strength validation rules.
    /// </summary>
    public async Task CreateUserAsync_WithShortPassword_ThrowsValidationException()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "John",
            LastName = "Doe",
            Email = "john@example.com",
            Password = "short",
            PhoneNumber = null,
            Address = null,
            City = null,
            PostalCode = null,
            Country = null
        };

        // Act
        var act = () => _userService.CreateUserAsync(request);

        // Assert
        await act.Should().ThrowAsync<ValidationException>();
    }

    [Fact]
    /// <summary>
    /// Tests that UpdateUserAsync successfully updates user profile with valid request.
    /// Verifies user update flow including repository interaction and return value.
    /// </summary>
    public async Task UpdateUserAsync_WithValidRequest_UpdatesProfile()
    {
        // Arrange
        var userId = 1;
        var user = new User { Id = userId, FirstName = "John", LastName = "Doe" };
        var request = new UpdateUserRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            PhoneNumber = "9999999999",
            Address = "456 Oak Ave",
            City = "NYC",
            PostalCode = "10001",
            Country = "USA"
        };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(user);
        _mockUserRepository.Setup(r => r.Update(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _userService.UpdateUserAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        _mockUserRepository.Verify(r => r.Update(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that UpdateUserAsync throws NotFoundException when user ID does not exist.
    /// Verifies proper handling of non-existent user IDs during update operations.
    /// </summary>
    public async Task UpdateUserAsync_WithNonExistentId_ThrowsNotFoundException()
    {
        // Arrange
        var userId = 999;
        var request = new UpdateUserRequest
        {
            FirstName = "Updated",
            LastName = "Name"
        };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync((User?)null);

        // Act
        var act = () => _userService.UpdateUserAsync(userId, request);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    /// <summary>
    /// Tests that GetUserByIdAsync throws NotFoundException when user is deleted.
    /// Verifies that deleted users are treated as not found.
    /// </summary>
    public async Task GetUserByIdAsync_WithDeletedUser_ThrowsNotFoundException()
    {
        // Arrange
        var userId = 1;
        var deletedUser = new User { Id = userId, FirstName = "John", LastName = "Doe", Email = "john@example.com", IsActive = false, DeletedAt = DateTime.UtcNow };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(deletedUser);

        // Act
        var act = () => _userService.GetUserByIdAsync(userId);

        // Assert
        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    /// <summary>
    /// Tests that UpdateUserAsync successfully updates user profile with minimal valid request.
    /// Verifies user update flow with minimal required fields.
    /// </summary>
    public async Task UpdateUserAsync_WithMinimalValidRequest_UpdatesProfile()
    {
        // Arrange
        var userId = 1;
        var user = new User { Id = userId, FirstName = "John", LastName = "Doe" };
        var request = new UpdateUserRequest
        {
            FirstName = "Jane",
            LastName = "Smith"
        };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(user);
        _mockUserRepository.Setup(r => r.Update(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _userService.UpdateUserAsync(userId, request);

        // Assert
        result.Should().NotBeNull();
        result.FirstName.Should().Be("Jane");
        result.LastName.Should().Be("Smith");
        _mockUserRepository.Verify(r => r.Update(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that CreateUserAsync converts email to lowercase.
    /// Verifies email normalization during user creation.
    /// </summary>
    public async Task CreateUserAsync_WithMixedCaseEmail_ConvertsToLowercase()
    {
        // Arrange
        var request = new CreateUserRequest
        {
            FirstName = "Jane",
            LastName = "Smith",
            Email = "Jane@Example.COM",
            Password = "SecurePassword123!",
            PhoneNumber = null,
            Address = null,
            City = null,
            PostalCode = null,
            Country = null
        };
        _mockUserRepository.Setup(r => r.EmailExistsAsync(request.Email.ToLower())).ReturnsAsync(false);
        _mockUserRepository.Setup(r => r.Add(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _userService.CreateUserAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.Email.Should().Be("jane@example.com");
    }

    [Fact]
    /// <summary>
    /// Tests that AuthenticateAsync returns token when valid credentials are provided.
    /// Verifies successful authentication flow including password hashing and token generation.
    /// </summary>
    public async Task AuthenticateAsync_WithValidCredentials_ReturnsToken()
    {
        // Arrange
        var password = "TestPassword123!";
        var hashedPassword = BCrypt.Net.BCrypt.HashPassword(password);
        var user = new User { Id = 1, Email = "test@example.com", PasswordHash = hashedPassword, IsActive = true };
        var request = new LoginRequest { Email = "test@example.com", Password = password };

        _mockUserRepository.Setup(r => r.GetByEmailAsync(request.Email)).ReturnsAsync(user);
        _mockUserRepository.Setup(r => r.Update(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        var result = await _userService.AuthenticateAsync(request);

        // Assert
        result.Should().NotBeNull();
        result.UserId.Should().Be(1);
        result.Token.Should().NotBeEmpty();
        _mockUserRepository.Verify(r => r.Update(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that AuthenticateAsync throws BusinessException when password is invalid.
    /// Verifies password validation during authentication.
    /// </summary>
    public async Task AuthenticateAsync_WithInvalidPassword_ThrowsBusinessException()
    {
        // Arrange
        var password = "TestPassword123!";
        var hashedPassword = BCrypt.Net.BCrypt.HashPassword(password);
        var user = new User { Id = 1, Email = "test@example.com", PasswordHash = hashedPassword, IsActive = true };
        var request = new LoginRequest { Email = "test@example.com", Password = "WrongPassword" };

        _mockUserRepository.Setup(r => r.GetByEmailAsync(request.Email)).ReturnsAsync(user);

        // Act
        var act = () => _userService.AuthenticateAsync(request);

        // Assert
        await act.Should().ThrowAsync<BusinessException>();
    }

    [Fact]
    /// <summary>
    /// Tests that AuthenticateAsync throws BusinessException when user does not exist.
    /// Verifies handling of non-existent user accounts during login.
    /// </summary>
    public async Task AuthenticateAsync_WithNonExistentUser_ThrowsBusinessException()
    {
        // Arrange
        var request = new LoginRequest { Email = "nonexistent@example.com", Password = "Password123!" };
        _mockUserRepository.Setup(r => r.GetByEmailAsync(request.Email)).ReturnsAsync((User?)null);

        // Act
        var act = () => _userService.AuthenticateAsync(request);

        // Assert
        await act.Should().ThrowAsync<BusinessException>();
    }

    [Fact]
    /// <summary>
    /// Tests that AuthenticateAsync throws BusinessException when user account is inactive.
    /// Verifies that inactive users cannot authenticate.
    /// </summary>
    public async Task AuthenticateAsync_WithInactiveUser_ThrowsBusinessException()
    {
        // Arrange
        var password = "TestPassword123!";
        var hashedPassword = BCrypt.Net.BCrypt.HashPassword(password);
        var user = new User { Id = 1, Email = "test@example.com", PasswordHash = hashedPassword, IsActive = false };
        var request = new LoginRequest { Email = "test@example.com", Password = password };

        _mockUserRepository.Setup(r => r.GetByEmailAsync(request.Email)).ReturnsAsync(user);

        // Act
        var act = () => _userService.AuthenticateAsync(request);

        // Assert
        await act.Should().ThrowAsync<BusinessException>().WithMessage("*inactive*");
    }

    [Fact]
    /// <summary>
    /// Tests that DeactivateUserAsync successfully deactivates an active user.
    /// Verifies user deactivation flow including repository interaction.
    /// </summary>
    public async Task DeactivateUserAsync_WithValidId_DeactivatesUser()
    {
        // Arrange
        var userId = 1;
        var user = new User { Id = userId, IsActive = true };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(user);
        _mockUserRepository.Setup(r => r.Update(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        await _userService.DeactivateUserAsync(userId);

        // Assert
        _mockUserRepository.Verify(r => r.Update(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that ActivateUserAsync successfully activates an inactive user.
    /// Verifies user activation flow including repository interaction.
    /// </summary>
    public async Task ActivateUserAsync_WithValidId_ActivatesUser()
    {
        // Arrange
        var userId = 1;
        var user = new User { Id = userId, IsActive = false };
        _mockUserRepository.Setup(r => r.GetByIdAsync(userId)).ReturnsAsync(user);
        _mockUserRepository.Setup(r => r.Update(It.IsAny<User>()));
        _mockUserRepository.Setup(r => r.SaveChangesAsync()).ReturnsAsync(1);

        // Act
        await _userService.ActivateUserAsync(userId);

        // Assert
        _mockUserRepository.Verify(r => r.Update(It.IsAny<User>()), Times.Once);
    }

    [Fact]
    /// <summary>
    /// Tests that GetAllUsersAsync returns only active users.
    /// Verifies that the service filters users by active status.
    /// </summary>
    public async Task GetAllUsersAsync_ReturnsActiveUsers()
    {
        // Arrange
        var users = new List<User>
        {
            new User { Id = 1, FirstName = "John", IsActive = true },
            new User { Id = 2, FirstName = "Jane", IsActive = true }
        };
        _mockUserRepository.Setup(r => r.GetActiveUsersAsync()).ReturnsAsync(users);

        // Act
        var result = await _userService.GetAllUsersAsync();

        // Assert
        result.Should().HaveCount(2);
    }
}
