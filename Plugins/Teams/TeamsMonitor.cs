using System.Text.Json;
using EventGhostDotNet.PluginContracts;

namespace EventGhostDotNet.Plugins.Teams;

internal sealed class TeamsMonitor
{
    private readonly TeamsStateScanner _scanner;
    private readonly TeamsMonitorSettings _settings;
    private readonly IPluginHost _host;
    private CancellationTokenSource? _cancellation;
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
    }

    public async Task StopAsync()
    {
        _cancellation?.Cancel();
        if (_task is not null)
        {
            try
            {
                await _task;
            }
            catch (OperationCanceledException) { }
        }
        _cancellation?.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_settings.StatusRefreshMilliseconds));
        var nextCallsScan = DateTime.UtcNow;

        while (!cancellationToken.IsCancellationRequested)
        {
            var includeCalls = DateTime.UtcNow >= nextCallsScan;
            try
            {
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

            await timer.WaitForNextTickAsync(cancellationToken);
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
