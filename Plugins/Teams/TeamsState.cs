namespace EventGhostDotNet.Plugins.Teams;

public sealed record TeamsState(string? Status, string? IncomingCaller, string? OutgoingCallee)
{
    public bool IsIncomingCall => IncomingCaller is not null;
    public bool IsOutgoingCall => OutgoingCallee is not null;
}

internal sealed record TeamsMonitorSettings(
    int StatusRefreshMilliseconds,
    int CallsRefreshMilliseconds,
    bool DetectIncomingCalls,
    bool DetectOutgoingCalls,
    string EventPrefix,
    int? Version = null)
{
    public static TeamsMonitorSettings Default { get; } =
        new(60000, 300000, true, true, "Teams", 2);
}
