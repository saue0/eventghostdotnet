using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace EventGhostDotNet.Plugins.Teams;

internal sealed class TeamsStateScanner : IDisposable
{
    private static readonly string[] ProcessNames = ["ms-teams", "Teams"];
    private readonly Lazy<UIA3Automation> _automation = new(() => new UIA3Automation());
    private readonly SemaphoreSlim _scanLock = new(1, 1);
    private AutomationElement? _cachedTeamsWindow;
    private bool _disposed;

    public async Task<TeamsState> ScanAsync(
        bool includeCalls,
        bool detectIncoming,
        bool detectOutgoing,
        CancellationToken cancellationToken)
    {
        await _scanLock.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Task.Run(
                () => ScanCore(includeCalls, detectIncoming, detectOutgoing, cancellationToken),
                cancellationToken);
        }
        finally
        {
            _scanLock.Release();
        }
    }

    private TeamsState ScanCore(
        bool includeCalls, bool detectIncoming, bool detectOutgoing, CancellationToken cancellationToken)
    {
        var status = GetStatus();
        if (!includeCalls)
            return new TeamsState(status, null, null);

        var calls = GetCalls(status, detectIncoming, detectOutgoing, cancellationToken);
        return new TeamsState(status, calls.Incoming, calls.Outgoing);
    }

    private string? GetStatus()
    {
        try
        {
            _cachedTeamsWindow ??= FindTeamsWindow();
            var element = _cachedTeamsWindow?.FindFirstDescendant(
                condition => condition
                    .ByName("Votre profil, statut ", PropertyConditionFlags.MatchSubstring)
                    .Or(condition.ByName("Your profile, status ", PropertyConditionFlags.MatchSubstring)));
            var name = element?.Properties.Name.ValueOrDefault;
            if (string.IsNullOrWhiteSpace(name))
            {
                _cachedTeamsWindow = null;
                return null;
            }

            foreach (var prefix in new[] { "Votre profil, statut ", "Your profile, status " })
            {
                if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return name[prefix.Length..].Trim();
            }
        }
        catch
        {
            _cachedTeamsWindow = null;
        }
        return null;
    }

    private TeamsIncomingCall? GetIncomingCall()
    {
        foreach (var window in GetTeamsWindows())
        {
            try
            {
                if (!window.Properties.IsOffscreen.ValueOrDefault &&
                    TryDetectIncomingCall(window, out var call))
                    return call;
            }
            catch { }
        }
        return null;
    }

    private (string? Incoming, string? Outgoing) GetCalls(
        string? status,
        bool detectIncoming,
        bool detectOutgoing,
        CancellationToken cancellationToken)
    {
        var skipOutgoing = IsMeetingStatus(status) || !detectOutgoing;

        foreach (var window in GetTeamsWindows())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (window.Properties.IsOffscreen.ValueOrDefault)
                    continue;
                if (!TryReadWindowLabels(window, out var windowName, out var buttons, out var texts))
                    continue;

                if (detectIncoming &&
                    buttons.Any(IsIncomingCallAcceptLabel) &&
                    buttons.Any(IsIncomingCallDeclineLabel))
                    return (ExtractCallerName(window), null);

                if (!skipOutgoing &&
                    IsOutgoingRingingWindow(windowName, buttons, texts))
                    return (null, ExtractCalleeName(window, texts));
            }
            catch { }
        }
        return (null, null);
    }

    private IEnumerable<AutomationElement> GetTeamsWindows()
    {
        foreach (var processName in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    AutomationElement[] windows;
                    try
                    {
                        windows = _automation.Value.GetDesktop()
                            .FindAllChildren(condition => condition.ByProcessId(process.Id));
                    }
                    catch
                    {
                        continue;
                    }
                    foreach (var window in windows)
                        yield return window;
                }
            }
        }
    }

    private AutomationElement? FindTeamsWindow()
    {
        foreach (var processName in ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(processName))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainWindowHandle == IntPtr.Zero)
                            continue;
                        var window = _automation.Value.FromHandle(process.MainWindowHandle);
                        if (window?.Properties.ClassName.ValueOrDefault == "TeamsWebView")
                            return window;
                        var embedded = window?.FindFirstDescendant(
                            condition => condition.ByClassName("TeamsWebView"));
                        if (embedded is not null)
                            return embedded;
                    }
                    catch { }
                }
            }
        }
        return null;
    }

    internal static bool IsOutgoingRingingWindow(
        string? windowName, IReadOnlyList<string> buttonLabels, IReadOnlyList<string> textLabels)
    {
        if (!string.IsNullOrWhiteSpace(windowName) &&
            (windowName.Contains("réunion", StringComparison.OrdinalIgnoreCase) ||
             windowName.Contains("meeting", StringComparison.OrdinalIgnoreCase)))
            return false;

        var hasEndButton = buttonLabels.Any(label => IsHangUpLabel(label) || IsLeaveLabel(label));
        if (!hasEndButton)
            return false;

        var ringing = false;
        var connecting = false;
        foreach (var label in textLabels)
        {
            if (IsCallDuration(label))
                return false;
            connecting |= label.Contains("--:--", StringComparison.Ordinal);
            ringing |= IsOutgoingRingingLabel(label);
        }
        return ringing || connecting;
    }

    internal static bool IsCallDuration(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is not (2 or 3))
            return false;
        foreach (var part in parts)
        {
            if (part.Length is < 1 or > 2 || part.Any(character => !char.IsDigit(character)))
                return false;
        }
        return true;
    }

    internal static bool IsIncomingCallAcceptLabel(string label)
    {
        if (label.StartsWith("accepter", StringComparison.OrdinalIgnoreCase) &&
            (label.Contains("appel", StringComparison.OrdinalIgnoreCase) ||
             label.Contains("avec", StringComparison.OrdinalIgnoreCase) ||
             label.Contains("vidéo", StringComparison.OrdinalIgnoreCase) ||
             label.Contains("video", StringComparison.OrdinalIgnoreCase) ||
             label.Contains("audio", StringComparison.OrdinalIgnoreCase)))
            return true;

        return label.Contains("accepter l'appel", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("répondre avec", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("repondre avec", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("accept call", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("accept video call", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("accept audio call", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("answer call", StringComparison.OrdinalIgnoreCase) ||
               label.Contains("answer with", StringComparison.OrdinalIgnoreCase) ||
               label.StartsWith("répondre", StringComparison.OrdinalIgnoreCase) ||
               label.StartsWith("repondre", StringComparison.OrdinalIgnoreCase) ||
               label.StartsWith("answer", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsIncomingCallDeclineLabel(string label) =>
        label.Contains("refus", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("déclin", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("declin", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("rejet", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("decline", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("reject", StringComparison.OrdinalIgnoreCase);

    private static bool TryDetectIncomingCall(
        AutomationElement window, out TeamsIncomingCall? call)
    {
        call = null;
        AutomationElement[] buttons;
        try
        {
            buttons = window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Button));
        }
        catch
        {
            return false;
        }

        var labels = ReadNames(buttons);
        if (!labels.Any(IsIncomingCallAcceptLabel) || !labels.Any(IsIncomingCallDeclineLabel))
            return false;
        call = new TeamsIncomingCall(ExtractCallerName(window));
        return true;
    }

    private static bool TryDetectOutgoingCall(
        AutomationElement window, out TeamsOutgoingCall? call)
    {
        call = null;
        string? windowName = null;
        try
        {
            windowName = window.Properties.Name.ValueOrDefault;
        }
        catch { }

        AutomationElement[] buttons;
        AutomationElement[] texts;
        try
        {
            buttons = window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Button));
            texts = window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Text));
        }
        catch
        {
            return false;
        }

        if (!IsOutgoingRingingWindow(windowName, ReadNames(buttons), ReadNames(texts)))
            return false;
        call = new TeamsOutgoingCall(ExtractCalleeName(window, texts));
        return true;
    }

    private static bool TryReadWindowLabels(
        AutomationElement window,
        out string? windowName,
        out List<string> buttons,
        out List<string> texts)
    {
        windowName = null;
        buttons = [];
        texts = [];
        try
        {
            windowName = window.Properties.Name.ValueOrDefault;
            buttons = ReadNames(window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Button)));
            texts = ReadNames(window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Text)));
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<string> ReadNames(IEnumerable<AutomationElement> elements)
    {
        var labels = new List<string>();
        foreach (var element in elements)
        {
            try
            {
                var name = element.Properties.Name.ValueOrDefault;
                if (!string.IsNullOrWhiteSpace(name))
                    labels.Add(name.Replace('’', '\'').Trim());
            }
            catch { }
        }
        return labels;
    }

    private static string ExtractCallerName(AutomationElement window)
    {
        try
        {
            var title = window.Properties.Name.ValueOrDefault?.Trim();
            if (!string.IsNullOrWhiteSpace(title) && !IsIncomingCallGenericText(title))
                return title;

            var texts = window.FindAllDescendants(
                condition => condition.ByControlType(ControlType.Text));
            foreach (var label in ReadNames(texts))
            {
                foreach (var marker in new[] { " vous appelle", " is calling" })
                {
                    var index = label.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (index > 0)
                        return label[..index].Trim();
                }
            }

            foreach (var label in ReadNames(texts))
            {
                if (label.Length <= 80 &&
                    !IsIncomingCallGenericText(label) &&
                    !IsIncomingCallAcceptLabel(label) &&
                    !IsIncomingCallDeclineLabel(label))
                    return label;
            }
        }
        catch { }
        return "Appel entrant";
    }

    private static string ExtractCalleeName(AutomationElement window, IEnumerable<AutomationElement> texts)
    {
        return ExtractCalleeName(window, ReadNames(texts));
    }

    private static string ExtractCalleeName(AutomationElement window, IReadOnlyList<string> texts)
    {
        try
        {
            var title = window.Properties.Name.ValueOrDefault?
                .Replace(" | Microsoft Teams", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Trim();
            if (!string.IsNullOrWhiteSpace(title) &&
                !IsGenericCallText(title) &&
                !IsOutgoingRingingLabel(title) &&
                !IsHangUpLabel(title))
                return title;
        }
        catch { }

        return texts
            .FirstOrDefault(label =>
                label.Length <= 80 &&
                !IsGenericCallText(label) &&
                !IsOutgoingRingingLabel(label) &&
                !IsHangUpLabel(label) &&
                !IsLeaveLabel(label)) ?? "Appel sortant";
    }

    private static bool IsMeetingStatus(string? status) =>
        !string.IsNullOrWhiteSpace(status) &&
        (status.Contains("réunion", StringComparison.OrdinalIgnoreCase) ||
         status.Contains("meeting", StringComparison.OrdinalIgnoreCase));

    private static bool IsHangUpLabel(string label) =>
        label.Contains("raccrocher", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("hang up", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("end call", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("terminer l'appel", StringComparison.OrdinalIgnoreCase);

    private static bool IsLeaveLabel(string label) =>
        label.Contains("quitter", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("leave", StringComparison.OrdinalIgnoreCase);

    private static bool IsOutgoingRingingLabel(string label) =>
        label.Contains("sonnerie", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("appel en cours", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("appel sortant", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("ringing", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("calling", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("connecting", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("connexion", StringComparison.OrdinalIgnoreCase) ||
        label.Contains("en attente", StringComparison.OrdinalIgnoreCase);

    private static bool IsIncomingCallGenericText(string value)
    {
        var normalized = value.Replace('’', '\'').Trim();
        return normalized.Equals("teams", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("microsoft teams", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("notification", StringComparison.OrdinalIgnoreCase) ||
               normalized.Equals("notifications", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("appel entrant", StringComparison.OrdinalIgnoreCase) ||
               normalized.Contains("incoming call", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsGenericCallText(string value) =>
        IsIncomingCallGenericText(value) ||
        value.Equals("appel", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("call", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("appel sortant", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("outgoing call", StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (_automation.IsValueCreated)
            _automation.Value.Dispose();
        _scanLock.Dispose();
    }

    private sealed record TeamsIncomingCall(string Caller);
    private sealed record TeamsOutgoingCall(string Callee);
}
