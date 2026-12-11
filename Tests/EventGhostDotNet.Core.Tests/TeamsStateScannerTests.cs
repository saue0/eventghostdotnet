using EventGhostDotNet.Plugins.Teams;
using Xunit;

namespace EventGhostDotNet.Core.Tests;

public sealed class TeamsStateScannerTests
{
    [Fact]
    public void MigratesOldDefaultPollingIntervals()
    {
        const string oldSettings =
            """{"StatusRefreshMilliseconds":1000,"CallsRefreshMilliseconds":3000,"DetectIncomingCalls":true,"DetectOutgoingCalls":true,"EventPrefix":"Teams"}""";

        var settings = TeamsModule.ReadSettings(oldSettings);

        Assert.Equal(60000, settings.StatusRefreshMilliseconds);
        Assert.Equal(300000, settings.CallsRefreshMilliseconds);
        Assert.Equal(2, settings.Version);
    }

    [Theory]
    [InlineData("0:12")]
    [InlineData("01:23:45")]
    [InlineData("9:05")]
    public void IsCallDurationRecognizesTeamsTimers(string value) =>
        Assert.True(TeamsStateScanner.IsCallDuration(value));

    [Theory]
    [InlineData("--:--")]
    [InlineData("appel")]
    [InlineData("01:234")]
    [InlineData("12.34")]
    public void IsCallDurationRejectsOtherLabels(string value) =>
        Assert.False(TeamsStateScanner.IsCallDuration(value));

    [Fact]
    public void DetectsConnectingOutgoingCall()
    {
        var result = TeamsStateScanner.IsOutgoingRingingWindow(
            "Alice",
            ["Raccrocher"],
            ["Temps écoulé --:--", "Alice"]);

        Assert.True(result);
    }

    [Fact]
    public void RejectsEstablishedOrMeetingCall()
    {
        Assert.False(TeamsStateScanner.IsOutgoingRingingWindow(
            "Alice", ["Hang up"], ["01:24"]));
        Assert.False(TeamsStateScanner.IsOutgoingRingingWindow(
            "Daily meeting", ["Leave"], ["--:--"]));
    }

    [Theory]
    [InlineData("Accepter avec l'audio")]
    [InlineData("Accept video call")]
    [InlineData("Answer call")]
    public void RecognizesIncomingCallAcceptance(string label) =>
        Assert.True(TeamsStateScanner.IsIncomingCallAcceptLabel(label));

    [Theory]
    [InlineData("Refuser l'appel")]
    [InlineData("Decline call")]
    [InlineData("Rejeter")]
    public void RecognizesIncomingCallDecline(string label) =>
        Assert.True(TeamsStateScanner.IsIncomingCallDeclineLabel(label));

    [Fact]
    public void DoesNotConfuseMeetingResponseWithCallAcceptance() =>
        Assert.False(TeamsStateScanner.IsIncomingCallAcceptLabel("Accepter"));
}
