# ExternalApiClient

`ExternalApiClient` is a typed wrapper around an injected `HttpClient` for making JSON `GET` and `POST` requests to external APIs. It provides logging, retries for selected transient failures, JSON serialization through `JsonSerializationHelper`, and consistent error wrapping with `ExternalApiException`.

The class is registered as a scoped service by the application. Configure the injected `HttpClient` (for example, its base address, headers, and timeout) when registering it.

## API

### `public ExternalApiClient(HttpClient httpClient, ILogger<ExternalApiClient> logger)`

Creates a client with the default retry policy: three total attempts, a linearly increasing delay of one second per retry number, and no retries for `POST`.

- `httpClient`: The client used to send requests. Relative endpoints are resolved using its `BaseAddress`.
- `logger`: Receives informational, warning, and error messages for request attempts and failures.

### `public ExternalApiClient(HttpClient httpClient, ILogger<ExternalApiClient> logger, ExternalApiConfig? config)`

Creates a client whose retry policy is read from `config` (`MaxRetries`, `RetryBaseDelay`, `RetryPostRequests`). A `null` config uses the `ExternalApiConfig` defaults.

- Throws `ArgumentOutOfRangeException` when `MaxRetries` is less than 1 or `RetryBaseDelay` is negative.
- `ExternalApiClient` does not change `HttpClient` settings such as `BaseAddress`, `Timeout` or headers; configure those on the `HttpClient` itself.

### `public Task<T> GetAsync<T>(string endpoint) where T : class`

Sends a `GET` request and deserializes a successful JSON response to `T`. Equivalent to `GetAsync<T>(endpoint, CancellationToken.None)`.

- `endpoint`: A relative or absolute request URI accepted by `HttpClient`.
- Returns: The deserialized response. A JSON `null` result is treated as an error.
- Retry behavior: HTTP `5xx` and `408 Request Timeout` responses and `HttpClient` timeouts are retried, up to `MaxRetries` total attempts (default three). Before retry N the client waits `RetryBaseDelay × N` (defaults: one and two seconds).

### `public Task<T> GetAsync<T>(string endpoint, CancellationToken cancellationToken) where T : class`

Same as the overload above, but the token is passed to every `HttpClient` call, to response reading and to the retry delay.

- Cancellation requested through `cancellationToken` surfaces as `OperationCanceledException`, is not wrapped in `ExternalApiException`, and stops further attempts.
- Errors: Failures are wrapped in `ExternalApiException`. Non-success responses eventually pass through `EnsureSuccessStatusCode`; client errors are not retried. Deserialization errors and null responses are also wrapped.

### `public Task<T> PostAsync<T>(string endpoint, object request) where T : class`

Serializes `request` as JSON, sends it as UTF-8 `application/json`, and deserializes a successful JSON response to `T`. Equivalent to `PostAsync<T>(endpoint, request, CancellationToken.None)`.

- `endpoint`: A relative or absolute request URI accepted by `HttpClient`.
- `request`: The value serialized as the request body.
- Returns: The deserialized response. A JSON `null` result is treated as an error.
- Retry behavior: `POST` is **not retried by default**. Retries (5xx, 408, timeouts) happen only when `ExternalApiConfig.RetryPostRequests` is `true`, because `POST` is not idempotent and a retry can repeat a side effect the server already applied. With the flag enabled, the same policy as `GET` applies.
- Errors: Failures are wrapped in `ExternalApiException`. Non-success responses eventually pass through `EnsureSuccessStatusCode`; client errors are not retried. Serialization, deserialization, and null-response errors are also wrapped.

### `public Task<T> PostAsync<T>(string endpoint, object request, CancellationToken cancellationToken) where T : class`

Same as the overload above, with the same cancellation behaviour as `GetAsync<T>(string, CancellationToken)`.

## ExternalApiConfig

`ExternalApiConfig` is a public configuration model. `ExternalApiClient` reads only its retry settings (`MaxRetries`, `RetryBaseDelay`, `RetryPostRequests`) through the constructor overload that takes it. The other properties are not read by `ExternalApiClient`; they can be used by application registration code to configure the `HttpClient` or related integration services.

### `public string BaseUrl { get; set; } = ""`

The external service's base URL.

### `public string ApiKey { get; set; } = ""`

The API key used by the external service.

### `public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30)`

The configured request timeout. The default is 30 seconds.

### `public int MaxRetries { get; set; } = 3`

The total number of attempts per request, including the first one. The default is 3, meaning one call plus up to two retries. Read by `ExternalApiClient` when passed to its constructor; must be at least 1.

### `public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(1)`

Base wait between attempts. Before retry N the client waits `RetryBaseDelay × N`. `TimeSpan.Zero` disables waiting; negative values are rejected by the constructor.

### `public bool RetryPostRequests { get; set; } = false`

When `true`, `POST` requests are retried on 5xx, 408 and timeouts, like `GET`. The default is `false` because `POST` is not idempotent.

### `public bool LogRequests { get; set; } = true`

Indicates whether requests should be logged. The default is `true`. The current `ExternalApiClient` always writes its request-attempt log messages and does not read this property directly.

### `public bool LogResponses { get; set; } = false`

Indicates whether responses should be logged. The default is `false`. The current `ExternalApiClient` does not read this property or log response bodies.

## Usage

```csharp
var httpClient = new HttpClient
{
    BaseAddress = new Uri("https://api.example.com"),
    Timeout = TimeSpan.FromSeconds(30)
};

var client = new ExternalApiClient(httpClient, logger);

var user = await client.GetAsync<User>("/users/42");

var request = new CreateOrderRequest { ProductId = 9, Quantity = 1 };
var order = await client.PostAsync<Order>("/orders", request);
```

## Notes

- `ExternalApiClient` does not implement `IDisposable`; ownership and lifetime of the injected `HttpClient` remain with the caller or dependency injection container.
- The client can be called concurrently when its injected `HttpClient` and logger are safe for concurrent use.
- Request attempts are logged at information level. Retryable GET server errors and timeout retries are logged at warning level, and terminal request failures are logged at error level.
- Error context may contain endpoint details and, for some POST failures, the request object. Avoid placing secrets in endpoints or request objects if exception context is recorded or exposed.
