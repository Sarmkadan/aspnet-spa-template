#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Net;
using AspNetSpaTemplate.DTOs;
using AspNetSpaTemplate.Exceptions;

namespace AspNetSpaTemplate.Middleware;

/// <summary>
/// Middleware for handling exceptions and returning standardized error responses.
/// </summary>
public sealed class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(logger);

        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            if (context.Response.HasStarted)
            {
                _logger.LogError(ex, "Exception occurred after the response had started; cannot write an error response.");
                throw;
            }

            await HandleExceptionAsync(context, ex);
        }
    }

    private Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        if (exception is OperationCanceledException && context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation("Request was cancelled by the client; no response is written.");
            return Task.CompletedTask;
        }

        var response = context.Response;
        response.ContentType = "application/json";

        var errorResponse = new ErrorResponse();

        switch (exception)
        {
            case NotFoundException notFound:
                response.StatusCode = (int)HttpStatusCode.NotFound;
                errorResponse = new ErrorResponse(
                    notFound.Message,
                    "NOT_FOUND",
                    (int)HttpStatusCode.NotFound
                );
                _logger.LogInformation("Not found exception: {Message}", notFound.Message);
                break;

            case ValidationException validation:
                response.StatusCode = (int)HttpStatusCode.BadRequest;
                errorResponse = new ErrorResponse(
                    validation.Message,
                    validation.Errors,
                    (int)HttpStatusCode.BadRequest
                ) { ErrorCode = "VALIDATION_ERROR" };
                _logger.LogWarning("Validation exception: {Message}", validation.Message);
                break;

            case BusinessException business:
                response.StatusCode = business.HttpStatusCode;
                errorResponse = new ErrorResponse(
                    business.Message,
                    business.ErrorCode ?? "BUSINESS_ERROR",
                    business.HttpStatusCode
                );
                _logger.LogWarning("Business exception: {Message}", business.Message);
                break;

            case UnauthorizedAccessException unauthorized:
                response.StatusCode = (int)HttpStatusCode.Forbidden;
                errorResponse = new ErrorResponse(
                    unauthorized.Message,
                    "FORBIDDEN",
                    (int)HttpStatusCode.Forbidden
                );
                _logger.LogWarning("Forbidden access: {Message}", unauthorized.Message);
                break;

            case InvalidOperationException invalidOperation:
                response.StatusCode = (int)HttpStatusCode.Conflict;
                errorResponse = new ErrorResponse(
                    invalidOperation.Message,
                    "INVALID_STATE",
                    (int)HttpStatusCode.Conflict
                );
                _logger.LogWarning("Invalid state: {Message}", invalidOperation.Message);
                break;

            case ArgumentException argument:
                response.StatusCode = (int)HttpStatusCode.BadRequest;
                errorResponse = new ErrorResponse(
                    argument.Message,
                    "INVALID_ARGUMENT",
                    (int)HttpStatusCode.BadRequest
                );
                _logger.LogWarning("Invalid argument: {Message}", argument.Message);
                break;

            case ExternalApiException externalApi:
                response.StatusCode = (int)HttpStatusCode.BadGateway;
                errorResponse = new ErrorResponse(
                    "An external service returned an invalid or failed response",
                    "EXTERNAL_API_ERROR",
                    (int)HttpStatusCode.BadGateway
                );
                _logger.LogError(externalApi, "External API exception: {Message}", externalApi.Message);
                break;

            default:
                response.StatusCode = (int)HttpStatusCode.InternalServerError;
                errorResponse = new ErrorResponse(
                    "An unexpected error occurred",
                    "INTERNAL_SERVER_ERROR",
                    (int)HttpStatusCode.InternalServerError
                );
                _logger.LogError(exception, "Unhandled exception: {Message}", exception.Message);
                break;
        }

        errorResponse.TraceId = context.TraceIdentifier;
        return response.WriteAsJsonAsync(errorResponse);
    }
}
