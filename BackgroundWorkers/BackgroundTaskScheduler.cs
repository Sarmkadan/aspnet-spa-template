#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace AspNetSpaTemplate.BackgroundWorkers;

/// <summary>
/// Scheduler for managing background tasks.
/// Runs periodic tasks at specified intervals.
/// Suitable for single-server deployments (use Hangfire/Quartz for distributed).
/// </summary>
/// <summary>
/// Scheduler for managing background tasks.
/// Runs periodic tasks at specified intervals.
/// Suitable for single-server deployments (use Hangfire/Quartz for distributed).
/// </summary>
public class BackgroundTaskScheduler : IBackgroundTaskScheduler, IDisposable
{
    public override string ToString() => $"BackgroundTaskScheduler {{ TaskName = null, IsRunning = false, LastExecutedAt = null, NextExecutionAt = null, LastExecutionDuration = null, ExecutionCount = 0 }}";
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(30);
    private readonly object _lock = new();
    private readonly List<IBackgroundTask> _tasks = new();
    private readonly List<Task> _executions = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, BackgroundTaskState> _taskStates = new();
    private readonly ILogger<BackgroundTaskScheduler> _logger;
    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _schedulerTask;

    /// <summary>
    /// Initializes a new instance of the <see cref="BackgroundTaskScheduler"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    /// <summary>
    /// Initializes a new instance of the <see cref="BackgroundTaskScheduler"/> class.
    /// </summary>
    /// <param name="logger">The logger instance.</param>
    public BackgroundTaskScheduler(ILogger<BackgroundTaskScheduler> logger)
    {
        _logger = logger;
    }

    /// <summary>
    /// Registers a background task to be managed by the scheduler.
    /// </summary>
    /// <param name="task">The background task to register.</param>
    /// <summary>
    /// Registers a background task to be managed by the scheduler.
    /// </summary>
    /// <param name="task">The background task to register.</param>
    /// <exception cref="ArgumentNullException">Thrown if <paramref name="task"/> is null.</exception>
    public void RegisterTask(IBackgroundTask task)
    {
        if (task is null)
            throw new ArgumentNullException(nameof(task));

        lock (_lock)
        {
            if (!_taskStates.TryAdd(task.TaskName, new BackgroundTaskState { TaskName = task.TaskName }))
                throw new InvalidOperationException($"A background task named '{task.TaskName}' is already registered.");

            _tasks.Add(task);
        }

        _logger.LogInformation($"Registered background task: {task.TaskName}");
    }

    /// <summary>
    /// Starts the background task scheduler.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <summary>
    /// Starts the background task scheduler.
    /// </summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <exception cref="InvalidOperationException">Thrown if the scheduler is already running.</exception>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_schedulerTask is not null)
            throw new InvalidOperationException("Scheduler is already running");

        _cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _logger.LogInformation($"Starting background task scheduler with {GetTasksSnapshot().Length} tasks");

        _schedulerTask = RunSchedulerAsync(_cancellationTokenSource.Token);
        await Task.CompletedTask;
    }

    /// <summary>
    /// Stops the background task scheduler.
    /// </summary>
    /// <summary>
    /// Stops the background task scheduler.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    public async Task StopAsync()
    {
        _logger.LogInformation("Stopping background task scheduler");
        _cancellationTokenSource?.Cancel();

        if (_schedulerTask is not null)
        {
            try
            {
                await _schedulerTask;
            }
            catch (OperationCanceledException)
            {
                // Expected when cancellation is requested
            }
        }

        // Give in-flight executions a bounded window to observe cancellation and finish.
        Task[] executions;
        lock (_lock)
        {
            executions = _executions.ToArray();
        }

        if (executions.Length == 0)
            return;

        var all = Task.WhenAll(executions);
        if (await Task.WhenAny(all, Task.Delay(ShutdownTimeout)) != all)
            _logger.LogWarning($"Background task executions did not finish within {ShutdownTimeout.TotalSeconds:F0}s during shutdown");
    }

    /// <summary>
    /// Gets the current status of all managed background tasks.
    /// </summary>
    /// <returns>A collection of <see cref="BackgroundTaskStatus"/> objects.</returns>
    /// <summary>
    /// Gets the current status of all managed background tasks.
    /// </summary>
    /// <returns>A collection of <see cref="BackgroundTaskStatus"/> objects.</returns>
    public IEnumerable<BackgroundTaskStatus> GetStatus()
    {
        return _taskStates.Values.Select(s => new BackgroundTaskStatus
        {
            TaskName = s.TaskName,
            IsRunning = s.IsRunning,
            LastExecutedAt = s.LastExecutedAt,
            NextExecutionAt = s.NextExecutionAt,
            LastExecutionDuration = s.LastExecutionDuration,
            ExecutionCount = s.ExecutionCount,
            FailureCount = s.FailureCount,
            LastError = s.LastError
        });
    }

    /// <summary>
    /// Manually triggers a specific background task to execute immediately.
    /// </summary>
    /// <param name="taskName">The name of the task to trigger.</param>
    /// <summary>
    /// Manually triggers a specific background task to execute immediately.
    /// </summary>
    /// <param name="taskName">The name of the task to trigger.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="KeyNotFoundException">Thrown if the task is not found.</exception>
    public async Task TriggerTaskAsync(string taskName)
    {
        ArgumentNullException.ThrowIfNull(taskName);

        var task = GetTasksSnapshot().FirstOrDefault(t => t.TaskName == taskName);
        if (task is null)
            throw new KeyNotFoundException($"Task not found: {taskName}");

        _logger.LogInformation($"Manually triggering task: {taskName}");
        var execution = ExecuteTaskAsync(task, _cancellationTokenSource?.Token ?? CancellationToken.None);
        TrackExecution(execution);
        await execution;
    }

    private IBackgroundTask[] GetTasksSnapshot()
    {
        lock (_lock)
        {
            return _tasks.ToArray();
        }
    }

    private void TrackExecution(Task execution)
    {
        lock (_lock)
        {
            // Drop finished executions so the list only holds work that StopAsync may need to wait for.
            _executions.RemoveAll(t => t.IsCompleted);
            _executions.Add(execution);
        }
    }

    private async Task RunSchedulerAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                foreach (var task in GetTasksSnapshot())
                {
                    // Skip tasks that don't have interval (one-time tasks)
                    if (task.ExecutionInterval is null)
                        continue;

                    var state = _taskStates[task.TaskName];
                    var now = DateTime.UtcNow;

                    // Check if it's time to execute
                    if (state.NextExecutionAt is null || state.NextExecutionAt <= now)
                    {
                        // Execute without blocking scheduler
                        TrackExecution(ExecuteTaskAsync(task, cancellationToken));
                    }
                }

                // Check every second if tasks need to run
                await Task.Delay(1000, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _logger.LogInformation("Background task scheduler cancelled");
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error in background task scheduler");
            }
        }
    }

    private async Task ExecuteTaskAsync(IBackgroundTask task, CancellationToken cancellationToken)
    {
        var state = _taskStates[task.TaskName];

        // Atomic claim: the scheduler loop and TriggerTaskAsync can race here,
        // so a plain bool check-then-set would allow double execution.
        if (Interlocked.CompareExchange(ref state.RunningFlag, 1, 0) != 0)
            return;

        var startTime = DateTime.UtcNow;

        try
        {
            _logger.LogInformation($"Starting background task: {task.TaskName}");
            await task.ExecuteAsync(cancellationToken);

            var duration = DateTime.UtcNow - startTime;
            state.LastExecutedAt = startTime;
            state.LastExecutionDuration = duration;
            Interlocked.Increment(ref state.ExecutionCount);
            state.LastError = null;

            _logger.LogInformation($"Background task completed: {task.TaskName} (duration: {duration.TotalSeconds:F1}s)");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Stopped by scheduler shutdown or a cancelled trigger: not a failure, counters stay unchanged.
            _logger.LogInformation($"Background task cancelled: {task.TaskName}");
        }
        catch (Exception ex)
        {
            Interlocked.Increment(ref state.FailureCount);
            state.LastError = ex.Message;
            _logger.LogError(ex, $"Error executing background task: {task.TaskName}");
        }
        finally
        {
            // Schedule the next run for successes AND failures. Previously the
            // next execution time was only advanced on success, so a task that
            // threw was retried by the 1s scheduler tick in a hot loop.
            if (task.ExecutionInterval.HasValue)
            {
                state.NextExecutionAt = DateTime.UtcNow.Add(task.ExecutionInterval.Value);
            }

            Interlocked.Exchange(ref state.RunningFlag, 0);
        }
    }

    /// <summary>
    /// Disposes of the resources used by the scheduler.
    /// </summary>
    /// <summary>
    /// Disposes of the resources used by the scheduler.
    /// </summary>
    public void Dispose()
    {
        _cancellationTokenSource?.Dispose();
    }

    /// <summary>
    /// Internal state tracking for a background task.
    /// </summary>
    /// <summary>
    /// Internal state tracking for a background task.
    /// </summary>
    private class BackgroundTaskState
    {
        /// <summary>1 while the task is executing; toggled via Interlocked.</summary>
        public int RunningFlag;

        public string TaskName { get; set; } = "";
        public bool IsRunning => Volatile.Read(ref RunningFlag) == 1;
        public DateTime? LastExecutedAt { get; set; }
        public DateTime? NextExecutionAt { get; set; }
        public TimeSpan? LastExecutionDuration { get; set; }
        public int ExecutionCount;
        public int FailureCount;
        public string? LastError { get; set; }
    }
}

/// <summary>
/// Extension methods for registering background tasks in DI container.
/// </summary>
/// <summary>
/// Extension methods for registering background tasks in DI container.
/// </summary>
public static class BackgroundTaskExtensions
{
    /// <summary>
    /// Adds the background task scheduler to the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The updated service collection.</returns>
    /// <summary>
    /// Adds the background task scheduler to the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The updated service collection.</returns>
    public static IServiceCollection AddBackgroundTaskScheduler(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IBackgroundTaskScheduler, BackgroundTaskScheduler>();
        return services;
    }

    /// <summary>
    /// Adds a background task type to the service collection.
    /// </summary>
    /// <typeparam name="T">The type of the background task.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The updated service collection.</returns>
    /// <summary>
    /// Adds a background task type to the service collection.
    /// </summary>
    /// <typeparam name="T">The type of the background task.</typeparam>
    /// <param name="services">The service collection.</param>
    /// <returns>The updated service collection.</returns>
    public static IServiceCollection AddBackgroundTask<T>(this IServiceCollection services) where T : class, IBackgroundTask
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<T>();
        services.AddSingleton<IBackgroundTask>(sp => sp.GetRequiredService<T>());
        return services;
    }

    /// <summary>
    /// Configures the application to use the background task scheduler.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The updated application builder.</returns>
    /// <summary>
    /// Configures the application to use the background task scheduler.
    /// </summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The updated application builder.</returns>
    public static async Task<IApplicationBuilder> UseBackgroundTaskScheduler(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var scheduler = app.ApplicationServices.GetRequiredService<IBackgroundTaskScheduler>();

        // Register all IBackgroundTask implementations
        var tasks = app.ApplicationServices.GetServices<IBackgroundTask>();
        foreach (var task in tasks)
        {
            scheduler.RegisterTask(task);
        }

        // Start scheduler
        var appLifetime = app.ApplicationServices.GetRequiredService<IHostApplicationLifetime>();
        await scheduler.StartAsync(appLifetime.ApplicationStopping);

        // Stop scheduler on app shutdown
        appLifetime.ApplicationStopping.Register(() => {
            scheduler.StopAsync().GetAwaiter().GetResult();
        });

        return app;
    }
}
