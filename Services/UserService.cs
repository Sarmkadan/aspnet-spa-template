#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using AspNetSpaTemplate.Data.Repositories;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Models;
using Microsoft.Extensions.Logging;

namespace AspNetSpaTemplate.Services;

/// <summary>
/// Service for user-related business logic including registration, profile updates,
/// email uniqueness validation, and password hashing. Maps between domain entities
/// and DTOs for the API layer.
/// </summary>
public sealed class UserService
{
    private readonly UserRepository _userRepository;
    private readonly ILogger<UserService> _logger;
    private readonly ITokenService _tokenService;

    public UserService(UserRepository userRepository, ILogger<UserService> logger, ITokenService tokenService)
    {
        _userRepository = userRepository ?? throw new ArgumentNullException(nameof(userRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _tokenService = tokenService ?? throw new ArgumentNullException(nameof(tokenService));
    }

    /// <summary>
    /// Retrieves a user by their unique identifier and maps to a response DTO.
    /// </summary>
    /// <param name="id">The user's database identifier.</param>
    /// <returns>A <see cref="UserResponse"/> DTO.</returns>
    /// <exception cref="NotFoundException">Thrown when no user exists with the given ID.</exception>
    public async Task<UserResponse?> GetUserByIdAsync(int id)
    {
        _logger.LogDebug("Getting user by ID: {UserId}", id);

        var user = await _userRepository.GetByIdAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        if (user.IsDeleted())
        {
            _logger.LogWarning("User is deleted: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        _logger.LogInformation("Retrieved user: {UserId} - {FullName} ({Email})", user.Id, user.GetFullName(), user.Email);
        return MapToResponse(user);
    }

    /// <summary>
    /// Creates a new user after validating the request and checking email uniqueness.
    /// The password is hashed before storage.
    /// </summary>
    /// <param name="request">The user creation request with profile data and credentials.</param>
    /// <returns>A <see cref="UserResponse"/> DTO for the newly created user.</returns>
    /// <exception cref="ArgumentNullException">Thrown when request is null.</exception>
    /// <exception cref="ValidationException">Thrown when the email already exists or request data is invalid.</exception>
    public async Task<UserResponse> CreateUserAsync(CreateUserRequest request)
    {
        _logger.LogInformation("Creating new user: {Email}", request?.Email ?? "Unknown");

        if (request is null)
        {
            _logger.LogWarning("CreateUserAsync called with null request");
            throw new ArgumentNullException(nameof(request));
        }

        ValidateCreateUserRequest(request);

        if (await _userRepository.EmailExistsAsync(request.Email))
        {
            _logger.LogWarning("Email already exists: {Email}", request.Email);
            throw new ValidationException("Email", "Email already exists");
        }

        var user = new User
        {
            FirstName = request.FirstName,
            LastName = request.LastName,
            Email = request.Email.ToLower(),
            PasswordHash = HashPassword(request.Password),
            PhoneNumber = request.PhoneNumber,
            Address = request.Address,
            City = request.City,
            PostalCode = request.PostalCode,
            Country = request.Country,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };

        try
        {
            _userRepository.Add(user);
            await _userRepository.SaveChangesAsync();

            _logger.LogInformation("User created successfully: {UserId} - {FullName} ({Email})", user.Id, user.GetFullName(), user.Email);
            return MapToResponse(user);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to create user: {Email}", request.Email);
            throw new BusinessException("Failed to create user due to database error", "USER_CREATION_FAILED", 500).WithData(ex);
        }
    }

    /// <summary>
    /// Updates an existing user's profile fields. Does not modify email or password.
    /// </summary>
    /// <param name="id">The user's database identifier.</param>
    /// <param name="request">The profile update request with new field values.</param>
    /// <returns>The updated <see cref="UserResponse"/> DTO.</returns>
    /// <exception cref="NotFoundException">Thrown when no user exists with the given ID.</exception>
    public async Task<UserResponse> UpdateUserAsync(int id, UpdateUserRequest request)
    {
        _logger.LogInformation("Updating user profile: {UserId}", id);

        var user = await _userRepository.GetByIdAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found for update: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        user.UpdateProfile(
            request.FirstName,
            request.LastName,
            request.PhoneNumber,
            request.Address,
            request.City,
            request.PostalCode,
            request.Country
        );

        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User profile updated successfully: {UserId} - {FullName}", user.Id, user.GetFullName());
        return MapToResponse(user);
    }

    public async Task DeactivateUserAsync(int id)
    {
        _logger.LogInformation("Deactivating user: {UserId}", id);

        var user = await _userRepository.GetByIdAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found for deactivation: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        user.Deactivate();
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User deactivated: {UserId} - {FullName}", user.Id, user.GetFullName());
    }

    public async Task ActivateUserAsync(int id)
    {
        _logger.LogInformation("Activating user: {UserId}", id);

        var user = await _userRepository.GetByIdAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found for activation: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        user.Activate();
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User activated: {UserId} - {FullName}", user.Id, user.GetFullName());
    }

    public async Task SoftDeleteUserAsync(int id)
    {
        _logger.LogInformation("Soft deleting user: {UserId}", id);

        var user = await _userRepository.GetByIdAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found for soft delete: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        user.SoftDelete();
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User soft deleted: {UserId} - {FullName}", user.Id, user.GetFullName());
    }

    public async Task RestoreUserAsync(int id)
    {
        _logger.LogInformation("Restoring user: {UserId}", id);

        var user = await _userRepository.GetByIdIncludingDeletedAsync(id);
        if (user is null)
        {
            _logger.LogWarning("User not found for restore: {UserId}", id);
            throw new NotFoundException("User", id);
        }

        if (!user.IsDeleted())
        {
            _logger.LogWarning("User is not deleted, cannot restore: {UserId}", id);
            throw new BusinessException("User is not deleted", "USER_NOT_DELETED");
        }

        user.Restore();
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User restored: {UserId} - {FullName}", user.Id, user.GetFullName());
    }

    public async Task<LoginResponse> AuthenticateAsync(LoginRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        _logger.LogDebug("Authenticating user: {Email}", request.Email);

        var user = await _userRepository.GetByEmailAsync(request.Email);
        if (user is null)
        {
            _logger.LogWarning("Login failed - user not found: {Email}", request.Email);
            throw new BusinessException("Invalid email or password", "INVALID_CREDENTIALS");
        }

        if (!VerifyPassword(request.Password, user.PasswordHash))
        {
            _logger.LogWarning("Login failed - invalid password for user: {UserId} - {Email}", user.Id, user.Email);
            throw new BusinessException("Invalid email or password", "INVALID_CREDENTIALS");
        }

        if (!user.IsActive)
        {
            _logger.LogWarning("Login failed - inactive account: {UserId} - {Email}", user.Id, user.Email);
            throw new BusinessException("User account is inactive", "ACCOUNT_INACTIVE");
        }

        user.UpdateLastLogin();
        _userRepository.Update(user);
        await _userRepository.SaveChangesAsync();

        _logger.LogInformation("User logged in successfully: {UserId} - {FullName} ({Email})", user.Id, user.GetFullName(), user.Email);

        return new LoginResponse
        {
            UserId = user.Id,
            Email = user.Email,
            FullName = user.GetFullName(),
            Token = GenerateToken(user)
        };
    }

    public async Task<IEnumerable<UserResponse>> GetAllUsersAsync()
    {
        _logger.LogDebug("Getting all active users");
        var users = await _userRepository.GetActiveUsersAsync();
        var count = users.Count();
        _logger.LogInformation("Retrieved {UserCount} active users", count);
        return users.Select(MapToResponse).ToList();
    }

    public async Task<IEnumerable<UserResponse>> GetRecentlyActiveUsersAsync(int days = 30)
    {
        _logger.LogDebug("Getting users active in last {Days} days", days);
        var users = await _userRepository.GetRecentlyActiveAsync(days);
        var count = users.Count();
        _logger.LogInformation("Retrieved {UserCount} recently active users (last {Days} days)", count, days);
        return users.Select(MapToResponse).ToList();
    }

    private void ValidateCreateUserRequest(CreateUserRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.FirstName) || request.FirstName.Length < 2)
            throw new ValidationException("FirstName", "First name must be at least 2 characters");

        if (string.IsNullOrWhiteSpace(request.LastName) || request.LastName.Length < 2)
            throw new ValidationException("LastName", "Last name must be at least 2 characters");

        if (!request.Email.Contains("@") || request.Email.Length < 5)
            throw new ValidationException("Email", "Email is invalid");

        if (request.Password.Length < 8)
            throw new ValidationException("Password", "Password must be at least 8 characters");
    }

    private string HashPassword(string password)
    {
        // In production, use proper password hashing like bcrypt
        return BCrypt.Net.BCrypt.HashPassword(password);
    }

    private bool VerifyPassword(string password, string hash)
    {
        return BCrypt.Net.BCrypt.Verify(password, hash);
    }

    private string GenerateToken(User user)
    {
        return _tokenService.CreateToken(user);
    }

    private UserResponse MapToResponse(User user)
    {
        return new UserResponse
        {
            Id = user.Id,
            FirstName = user.FirstName,
            LastName = user.LastName,
            Email = user.Email,
            PhoneNumber = user.PhoneNumber,
            Address = user.Address,
            City = user.City,
            PostalCode = user.PostalCode,
            Country = user.Country,
            IsActive = user.IsActive,
            IsEmailVerified = user.IsEmailVerified,
            CreatedAt = user.CreatedAt,
            LastLoginAt = user.LastLoginAt,
            DeletedAt = user.DeletedAt
        };
    }
}
