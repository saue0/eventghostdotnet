using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Shared;

internal sealed class StartupTaskGroup
{
    private sealed record Entry(CancellationTokenSource Cancellation, Task Task);

    private readonly List<Entry> _entries = [];

    public void Start(
        Func<CancellationToken, Task> operation,
        CancellationToken sessionToken,
        IPluginHost host,
        string description)
    {
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var task = RunLoggedAsync(operation, cancellation.Token, host, description);
        _entries.Add(new Entry(cancellation, task));
    }

    public async Task StopAsync()
    {
        var entries = _entries.ToArray();
        foreach (var entry in entries)
            entry.Cancellation.Cancel();

        try
        {
            await Task.WhenAll(entries.Select(entry => entry.Task));
        }
        finally
        {
            foreach (var entry in entries)
                entry.Cancellation.Dispose();
            _entries.Clear();
        }
    }

    private static async Task RunLoggedAsync(
        Func<CancellationToken, Task> operation,
        CancellationToken cancellationToken,
        IPluginHost host,
        string description)
    {
        try
        {
            await operation(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            host.Log($"Erreur du plugin ({description}) : {exception.Message}", LogLevel.Error);
            throw;
        }
    }
}
