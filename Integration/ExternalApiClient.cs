#nullable enable

// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using AspNetSpaTemplate.Exceptions;
using AspNetSpaTemplate.Utilities;

namespace AspNetSpaTemplate.Integration;

/// <summary>
/// Generic wrapper for consuming external APIs.
/// Handles common concerns: retries, timeouts, error handling, logging.
/// </summary>
public sealed class ExternalApiClient
{
	private readonly HttpClient _httpClient;
	private readonly ILogger<ExternalApiClient> _logger;
	private readonly int _maxRetries;
	private readonly TimeSpan _retryBaseDelay;
	private readonly bool _retryPostRequests;

	/// <summary>
	/// Initializes a client with the default retry policy: 3 attempts, a 1 second base delay and no POST retries.
	/// </summary>
	/// <param name="httpClient">The client used to send requests. Its BaseAddress, timeout and headers are not changed by this class.</param>
	/// <param name="logger">Receives request attempt, retry and failure messages.</param>
	public ExternalApiClient(HttpClient httpClient, ILogger<ExternalApiClient> logger)
		: this(httpClient, logger, null)
	{
	}

	/// <summary>
	/// Initializes a client whose retry policy is read from <paramref name="config"/>.
	/// </summary>
	/// <param name="httpClient">The client used to send requests. Its BaseAddress, timeout and headers are not changed by this class.</param>
	/// <param name="logger">Receives request attempt, retry and failure messages.</param>
	/// <param name="config">Retry settings (MaxRetries, RetryBaseDelay, RetryPostRequests). Null uses the <see cref="ExternalApiConfig"/> defaults.</param>
	/// <exception cref="ArgumentOutOfRangeException">MaxRetries is less than 1 or RetryBaseDelay is negative.</exception>
	public ExternalApiClient(HttpClient httpClient, ILogger<ExternalApiClient> logger, ExternalApiConfig? config)
	{
		_httpClient = httpClient;
		_logger = logger;

		var options = config ?? new ExternalApiConfig();
		if (options.MaxRetries < 1)
		{
			throw new ArgumentOutOfRangeException(nameof(config), options.MaxRetries, "MaxRetries must be at least 1.");
		}

		if (options.RetryBaseDelay < TimeSpan.Zero)
		{
			throw new ArgumentOutOfRangeException(nameof(config), options.RetryBaseDelay, "RetryBaseDelay must not be negative.");
		}

		_maxRetries = options.MaxRetries;
		_retryBaseDelay = options.RetryBaseDelay;
		_retryPostRequests = options.RetryPostRequests;
	}

	/// <summary>
	/// Gets data from external API with automatic retry on transient failures.
	/// Returns typed response or throws if all retries exhausted.
	/// </summary>
	public Task<T> GetAsync<T>(string endpoint) where T : class
	{
		return GetAsync<T>(endpoint, CancellationToken.None);
	}

	/// <summary>
	/// Gets data from external API with automatic retry on transient failures.
	/// A cancellation requested through <paramref name="cancellationToken"/> stops the call immediately,
	/// including a pending retry delay, and surfaces as <see cref="OperationCanceledException"/>
	/// (not wrapped in <see cref="ExternalApiException"/>).
	/// </summary>
	public Task<T> GetAsync<T>(string endpoint, CancellationToken cancellationToken) where T : class
	{
		return SendWithRetryAsync<T>(
			HttpMethod.Get,
			endpoint,
			() => new HttpRequestMessage(HttpMethod.Get, endpoint),
			retryAllowed: true,
			requestBody: null,
			cancellationToken);
	}

	/// <summary>
	/// Posts data to external API. Retries (5xx, 408, timeouts) happen only when
	/// <see cref="ExternalApiConfig.RetryPostRequests"/> is true; it defaults to false because POST is not
	/// idempotent and a retry may repeat a side effect the server already applied.
	/// </summary>
	public Task<T> PostAsync<T>(string endpoint, object request) where T : class
	{
		return PostAsync<T>(endpoint, request, CancellationToken.None);
	}

	/// <summary>
	/// Posts data to external API. Retry rules match <see cref="PostAsync{T}(string, object)"/>.
	/// A cancellation requested through <paramref name="cancellationToken"/> surfaces as
	/// <see cref="OperationCanceledException"/> and no further attempts are made.
	/// </summary>
	public Task<T> PostAsync<T>(string endpoint, object request, CancellationToken cancellationToken) where T : class
	{
		return SendWithRetryAsync<T>(
			HttpMethod.Post,
			endpoint,
			() => new HttpRequestMessage(HttpMethod.Post, endpoint)
			{
				Content = new StringContent(JsonSerializationHelper.Serialize(request), System.Text.Encoding.UTF8, "application/json")
			},
			retryAllowed: _retryPostRequests,
			requestBody: request,
			cancellationToken);
	}

	/// <summary>
	/// Single retry policy shared by GET and POST. Each attempt builds a fresh request via
	/// <paramref name="requestFactory"/>. Retries happen on 5xx, 408 and timeouts while attempts remain and
	/// <paramref name="retryAllowed"/> is true, with a wait of RetryBaseDelay x attempt number between attempts.
	/// </summary>
	private async Task<T> SendWithRetryAsync<T>(
		HttpMethod method,
		string endpoint,
		Func<HttpRequestMessage> requestFactory,
		bool retryAllowed,
		object? requestBody,
		CancellationToken cancellationToken) where T : class
	{
		string verb = method.Method;
		int maxAttempts = retryAllowed ? _maxRetries : 1;

		for (int attempt = 1; ; attempt++)
		{
			bool canRetry = attempt < maxAttempts;
			try
			{
				_logger.LogInformation("{Method} {Endpoint} (attempt {Attempt}/{MaxAttempts})", verb, endpoint, attempt, maxAttempts);

				using var request = requestFactory();
				using var response = await _httpClient.SendAsync(request, cancellationToken);

				if (response.IsSuccessStatusCode)
				{
					var json = await response.Content.ReadAsStringAsync(cancellationToken);
					return JsonSerializationHelper.Deserialize<T>(json) ?? throw new InvalidOperationException("Response was null");
				}

				if (!canRetry || !IsRetryableStatus(response.StatusCode))
				{
					// Throws HttpRequestException carrying the status code; mapped below.
					response.EnsureSuccessStatusCode();
				}

				_logger.LogWarning("Server error {StatusCode} on {Method} {Endpoint}, retrying...", (int)response.StatusCode, verb, endpoint);
			}
			catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
			{
				throw;
			}
			catch (Exception ex) when (IsTimeout(ex))
			{
				if (!canRetry)
				{
					_logger.LogError(ex, "Timeout calling {Method} {Endpoint}", verb, endpoint);
					throw new ExternalApiException(endpoint, verb, 408, attempt > 1 ? "Request timeout after retries" : "Request timeout")
						.WithContext("Endpoint", endpoint)
						.WithContext("Attempts", attempt);
				}

				_logger.LogWarning("Timeout on {Method} {Endpoint}, retrying...", verb, endpoint);
			}
			catch (HttpRequestException ex)
			{
				_logger.LogError(ex, "HTTP error calling {Method} {Endpoint}", verb, endpoint);
				var exception = new ExternalApiException(endpoint, verb, ex.StatusCode.HasValue ? (int)ex.StatusCode : 0,
					ex.Message ?? "HTTP request failed")
					.WithContext("Endpoint", endpoint)
					.WithContext("StatusCode", ex.StatusCode?.ToString() ?? "None")
					.WithContext("InnerException", ex.InnerException?.GetType().Name ?? "None");

				if (requestBody is not null)
				{
					exception.WithContext("RequestBody", requestBody);
				}

				throw exception;
			}
			catch (Exception ex)
			{
				_logger.LogError(ex, "Error calling {Method} {Endpoint}", verb, endpoint);
				throw new ExternalApiException(endpoint, ex);
			}

			await Task.Delay(_retryBaseDelay * attempt, cancellationToken);
		}
	}

	private static bool IsRetryableStatus(System.Net.HttpStatusCode statusCode)
	{
		return (int)statusCode >= 500 || statusCode == System.Net.HttpStatusCode.RequestTimeout;
	}

	private static bool IsTimeout(Exception ex)
	{
		return (ex is HttpRequestException || ex is TaskCanceledException) && ex.InnerException is TimeoutException;
	}
}

/// <summary>
/// Configuration for external API clients.
/// </summary>
public sealed class ExternalApiConfig
{
	public string BaseUrl { get; set; } = "";
	public string ApiKey { get; set; } = "";
	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>
	/// Total number of attempts per request, including the first one; 3 means one call plus up to two retries. Must be at least 1.
	/// </summary>
	public int MaxRetries { get; set; } = 3;

	/// <summary>
	/// Base wait between attempts. The wait before retry N is RetryBaseDelay x N (linear). Zero disables waiting; must not be negative.
	/// </summary>
	public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1);

	/// <summary>
	/// When true, POST requests are retried on 5xx, 408 and timeouts like GET requests. Defaults to false because POST is not
	/// idempotent; a retry can repeat a side effect the server already applied before the failure.
	/// </summary>
	public bool RetryPostRequests { get; set; } = false;

	public bool LogRequests { get; set; } = true;
	public bool LogResponses { get; set; } = false; // Be careful with sensitive data
}
