namespace EventGhostDotNet.Core.Macros;

/// <summary>Exécute les demandes de macro et d'événement dans leur ordre d'arrivée.</summary>
public sealed class MacroExecutionQueue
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

    private static async Task ExecuteAsync(
        Task previous, TaskCompletionSource completed, Func<Task> execute, CancellationToken cancellationToken)
    {
        try
        {
            await previous;
            if (!cancellationToken.IsCancellationRequested)
                await execute();
        }
        finally
        {
            completed.SetResult();
        }
    }
}
