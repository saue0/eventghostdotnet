using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Teams;

internal sealed class TeamsMonitor
{
    private readonly TeamsStateScanner _scanner;
    private readonly TeamsMonitorSettings _settings;
    private readonly IPluginHost _host;
    private readonly ManualResetEventSlim _activity = new(false);
    private CancellationTokenSource? _cancellation;
    private TeamsWinEventWatcher? _watcher;
    private Task? _task;
    private TeamsState _state = new(null, null, null);
    private bool _initialized;

    public TeamsMonitor(
        TeamsStateScanner scanner, TeamsMonitorSettings settings, IPluginHost host)
    {
        _scanner = scanner;
        _settings = settings;
        _host = host;
    }

    public string EventPrefix => _settings.EventPrefix;

    public void Start(CancellationToken sessionToken)
    {
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        _task = RunAsync(_cancellation.Token);
        _watcher = new TeamsWinEventWatcher(_activity.Set);
        if (_watcher.Install())
            _host.Log("Surveillance événementielle des fenêtres Teams activée.", LogLevel.Debug);
        else
            _host.Log("Hooks de fenêtres Teams indisponibles ; surveillance périodique conservée.",
                LogLevel.Warning);
    }

    public async Task StopAsync()
    {
        _cancellation?.Cancel();
        _activity.Set();
        if (_task is not null)
        {
            try
            {
                await _task;
            }
            catch (OperationCanceledException) { }
        }
        _cancellation?.Dispose();
        _watcher?.Dispose();
        _activity.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var nextCallsScan = DateTime.UtcNow;
        var nextActivityScan = DateTime.UtcNow;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var activity = false;
                if (_state.Status is not null || _initialized)
                {
                    activity = await Task.Run(
                        () => _activity.Wait(_settings.StatusRefreshMilliseconds, cancellationToken),
                        cancellationToken);
                    if (activity)
                    {
                        await Task.Delay(800, cancellationToken);
                        _activity.Reset();
                        if (DateTime.UtcNow < nextActivityScan)
                            continue;
                        nextActivityScan = DateTime.UtcNow.AddSeconds(5);
                    }
                }

                var includeCalls = DateTime.UtcNow >= nextCallsScan || activity;
                var state = await _scanner.ScanAsync(
                    includeCalls,
                    _settings.DetectIncomingCalls,
                    _settings.DetectOutgoingCalls,
                    cancellationToken);
                if (includeCalls)
                    nextCallsScan = DateTime.UtcNow.AddMilliseconds(_settings.CallsRefreshMilliseconds);
                PublishChanges(state, includeCalls);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _host.Log($"Erreur de lecture Microsoft Teams : {exception.Message}", LogLevel.Warning);
            }

        }
    }

    private void PublishChanges(TeamsState current, bool callsScanned)
    {
        var previous = _state;
        if (!_initialized)
        {
            _state = current;
            _initialized = true;
            Raise("State", JsonSerializer.Serialize(current));
            return;
        }

        var next = new TeamsState(
            current.Status,
            current.IncomingCaller ?? (callsScanned ? null : previous.IncomingCaller),
            current.OutgoingCallee ?? (callsScanned ? null : previous.OutgoingCallee));

        if (!string.Equals(previous.Status, next.Status, StringComparison.Ordinal))
        {
            Raise("PresenceChanged", next.Status);
            _host.Log($"Présence Microsoft Teams : {next.Status ?? "indisponible"}.");
        }

        PublishCallChange(previous.IncomingCaller, next.IncomingCaller, "IncomingCallStarted",
            "IncomingCallEnded");
        PublishCallChange(previous.OutgoingCallee, next.OutgoingCallee, "OutgoingCallStarted",
            "OutgoingCallEnded");

        if (previous != next)
            Raise("StateChanged", JsonSerializer.Serialize(next));
        _state = next;
    }

    private void PublishCallChange(string? previous, string? current, string startedEvent, string endedEvent)
    {
        if (previous == current)
            return;
        if (current is not null)
            Raise(startedEvent, current);
        else
            Raise(endedEvent, previous);
    }

    private void Raise(string suffix, string? payload) =>
        _host.RaiseEvent($"{_settings.EventPrefix}.{suffix}", payload);
}
