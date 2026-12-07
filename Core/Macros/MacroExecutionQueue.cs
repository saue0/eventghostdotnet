namespace EventGhostDotNet.Core.Macros;

/// <summary>
/// Exécute les demandes de macro et d'événement dans leur ordre d'arrivée. Une demande qui dépasse
/// <c>detachAfter</c> libère la file : elle continue en arrière-plan sans retenir les suivantes.
/// </summary>
public sealed class MacroExecutionQueue(TimeSpan? detachAfter = null, Action? onDetached = null)
{
    private readonly object _lock = new();
    private Task _tail = Task.CompletedTask;
    private TimeSpan? _detachAfter = ValidateDelay(detachAfter);

    public event Action<TimeSpan>? LongExecutionDetached;

    /// <summary>Le délai est relevé au démarrage de chaque demande, pas pendant son exécution.</summary>
    public TimeSpan? DetachAfter
    {
        get { lock (_lock) return _detachAfter; }
        set { lock (_lock) _detachAfter = ValidateDelay(value); }
    }

    private static TimeSpan? ValidateDelay(TimeSpan? delay)
    {
        if (delay is { } value && (value < TimeSpan.Zero || value.TotalMilliseconds > uint.MaxValue - 1))
            throw new ArgumentOutOfRangeException(nameof(delay));
        return delay;
    }

    public Task EnqueueAsync(Func<Task> execute, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execute);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_lock)
        {
            previous = _tail;
            _tail = completed.Task;
        }
        return ExecuteAsync(previous, completed, execute, cancellationToken);
    }

    public Task WhenIdleAsync()
    {
        lock (_lock)
            return _tail;
    }

    private async Task ExecuteAsync(
        Task previous, TaskCompletionSource completed, Func<Task> execute, CancellationToken cancellationToken)
    {
        using var detachTimer = new CancellationTokenSource();
        try
        {
            await previous;
            if (cancellationToken.IsCancellationRequested)
                return;

            var delay = DetachAfter;
            var running = execute();
            if (delay is { } timeout && !running.IsCompleted)
                _ = ReleaseWhenLongAsync(running, completed, timeout, detachTimer.Token);
            await running;
        }
        finally
        {
            detachTimer.Cancel();
            completed.TrySetResult();
        }
    }

    private async Task ReleaseWhenLongAsync(
        Task running, TaskCompletionSource completed, TimeSpan delay, CancellationToken stop)
    {
        try
        {
            await Task.Delay(delay, stop);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!running.IsCompleted && completed.TrySetResult())
        {
            onDetached?.Invoke();
            LongExecutionDetached?.Invoke(delay);
        }
    }
}
