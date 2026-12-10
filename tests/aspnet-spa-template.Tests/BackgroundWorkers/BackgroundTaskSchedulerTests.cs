#nullable enable
using AspNetSpaTemplate.BackgroundWorkers;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AspNetSpaTemplate.Tests.BackgroundWorkers;

/// <summary>
/// Contains tests for <see cref="BackgroundTaskScheduler"/> and <see cref="BackgroundTaskExtensions"/>:
/// DI resolution, duplicate registration, overlap protection, shutdown behaviour and failure accounting.
/// </summary>
public sealed class BackgroundTaskSchedulerTests : IDisposable
{
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(10);

    private readonly BackgroundTaskScheduler _scheduler =
        new(NullLogger<BackgroundTaskScheduler>.Instance);

    /// <summary>
    /// Disposes the scheduler created for the test.
    /// </summary>
    public void Dispose()
    {
        _scheduler.Dispose();
    }

    [Fact]
    public void AddBackgroundTask_Resolved_AsIBackgroundTaskReturnsSameInstance()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackgroundTaskScheduler();
        services.AddBackgroundTask<FakeBackgroundTask>();

        using var provider = services.BuildServiceProvider();

        var concrete = provider.GetRequiredService<FakeBackgroundTask>();
        var registered = provider.GetServices<IBackgroundTask>().ToList();

        registered.Should().ContainSingle().Which.Should().BeSameAs(concrete);

        var scheduler = provider.GetRequiredService<IBackgroundTaskScheduler>();
        foreach (var task in registered)
        {
            scheduler.RegisterTask(task);
        }

        scheduler.GetStatus().Should().ContainSingle(s => s.TaskName == concrete.TaskName);
    }

    [Fact]
    public void RegisterTask_DuplicateTaskName_ThrowsInvalidOperationException()
    {
        _scheduler.RegisterTask(new FakeBackgroundTask("same-name", null));

        var act = () => _scheduler.RegisterTask(new FakeBackgroundTask("same-name", null));

        act.Should().Throw<InvalidOperationException>().WithMessage("*same-name*");
        _scheduler.GetStatus().Should().ContainSingle(s => s.TaskName == "same-name");
    }

    [Fact]
    public async Task TriggerTaskAsync_TaskAlreadyRunning_DoesNotExecuteConcurrently()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var task = new FakeBackgroundTask("overlap", null)
        {
            Body = async _ =>
            {
                entered.TrySetResult();
                await release.Task;
            }
        };
        _scheduler.RegisterTask(task);

        var first = _scheduler.TriggerTaskAsync("overlap");
        await entered.Task.WaitAsync(WaitLimit);

        // Second trigger while the first is in flight must be skipped, not run in parallel.
        await _scheduler.TriggerTaskAsync("overlap").WaitAsync(WaitLimit);

        release.SetResult();
        await first.WaitAsync(WaitLimit);

        task.InvocationCount.Should().Be(1);
        task.MaxConcurrent.Should().Be(1);
    }

    [Fact]
    public async Task StopAsync_InFlightExecution_WaitsForCompletion()
    {
        var entered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var task = new FakeBackgroundTask("slow", TimeSpan.FromHours(1))
        {
            // Ignores cancellation on purpose: shutdown must wait for it to finish.
            Body = async _ =>
            {
                entered.TrySetResult();
                await release.Task;
            }
        };
        _scheduler.RegisterTask(task);

        await _scheduler.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(WaitLimit);

        var stop = _scheduler.StopAsync();
        await Task.Delay(200);
        stop.IsCompleted.Should().BeFalse();

        release.SetResult();
        await stop.WaitAsync(WaitLimit);

        _scheduler.GetStatus().Single().ExecutionCount.Should().Be(1);
    }

    [Fact]
    public async Task StopAsync_ExecutionCancelledByShutdown_IsNotCountedAsFailure()
    {
        var entered = new TaskCompletionSource();
        var task = new FakeBackgroundTask("cancellable", TimeSpan.FromHours(1))
        {
            Body = async ct =>
            {
                entered.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
        };
        _scheduler.RegisterTask(task);

        await _scheduler.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(WaitLimit);

        await _scheduler.StopAsync().WaitAsync(WaitLimit);

        var status = _scheduler.GetStatus().Single();
        status.FailureCount.Should().Be(0);
        status.LastError.Should().BeNull();
        status.ExecutionCount.Should().Be(0);
    }

    [Fact]
    public async Task TriggerTaskAsync_ExecutionThrows_CountsFailure()
    {
        var task = new FakeBackgroundTask("failing", null)
        {
            Body = _ => throw new InvalidOperationException("boom")
        };
        _scheduler.RegisterTask(task);

        await _scheduler.TriggerTaskAsync("failing").WaitAsync(WaitLimit);

        var status = _scheduler.GetStatus().Single();
        status.FailureCount.Should().Be(1);
        status.LastError.Should().Be("boom");
        status.ExecutionCount.Should().Be(0);
    }

    [Fact]
    public async Task TriggerTaskAsync_UnknownTaskName_ThrowsKeyNotFoundException()
    {
        var act = () => _scheduler.TriggerTaskAsync("missing");

        await act.Should().ThrowAsync<KeyNotFoundException>();
    }

    /// <summary>
    /// Test double for <see cref="IBackgroundTask"/> that records invocations and concurrency.
    /// Has a public parameterless constructor so it can be registered through DI.
    /// </summary>
    public sealed class FakeBackgroundTask : IBackgroundTask
    {
        private readonly object _gate = new();
        private int _running;

        /// <summary>
        /// Initializes a task named "FakeBackgroundTask" with a one-hour interval.
        /// </summary>
        public FakeBackgroundTask()
            : this("FakeBackgroundTask", TimeSpan.FromHours(1))
        {
        }

        /// <summary>
        /// Initializes a new fake task.
        /// </summary>
        /// <param name="taskName">The unique task name.</param>
        /// <param name="executionInterval">The periodic interval, or null for on-demand only.</param>
        public FakeBackgroundTask(string taskName, TimeSpan? executionInterval)
        {
            TaskName = taskName;
            ExecutionInterval = executionInterval;
        }

        /// <inheritdoc />
        public string TaskName { get; }

        /// <inheritdoc />
        public TimeSpan? ExecutionInterval { get; }

        /// <summary>
        /// Gets or sets the delegate executed by <see cref="ExecuteAsync"/>.
        /// </summary>
        public Func<CancellationToken, Task> Body { get; set; } = _ => Task.CompletedTask;

        /// <summary>
        /// Gets the number of times <see cref="ExecuteAsync"/> was entered.
        /// </summary>
        public int InvocationCount { get; private set; }

        /// <summary>
        /// Gets the highest number of simultaneous <see cref="ExecuteAsync"/> calls observed.
        /// </summary>
        public int MaxConcurrent { get; private set; }

        /// <inheritdoc />
        public async Task ExecuteAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                InvocationCount++;
                _running++;
                MaxConcurrent = Math.Max(MaxConcurrent, _running);
            }

            try
            {
                await Body(cancellationToken);
            }
            finally
            {
                lock (_gate)
                {
                    _running--;
                }
            }
        }

        /// <inheritdoc />
        public BackgroundTaskStatus GetStatus() => new() { TaskName = TaskName };
    }
}
