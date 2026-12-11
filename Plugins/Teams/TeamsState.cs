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
    string EventPrefix)
{
    public static TeamsMonitorSettings Default { get; } =
        new(1000, 3000, true, true, "Teams");
}
