namespace EventGhostDotNet.Core.Macros;

/// <summary>
/// Exécute les demandes de macro et d'événement dans leur ordre d'arrivée. Une demande qui dépasse
/// <c>detachAfter</c> libère la file : elle continue en arrière-plan sans retenir les suivantes.
/// </summary>
public sealed class MacroExecutionQueue(TimeSpan? detachAfter = null, Action? onDetached = null)
{
    private readonly object _lock = new();
    private Task _tail = Task.CompletedTask;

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

            var running = execute();
            if (detachAfter is { } delay && !running.IsCompleted)
                _ = ReleaseWhenLongAsync(running, completed, delay, detachTimer.Token);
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
            onDetached?.Invoke();
    }
}
