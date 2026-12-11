using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EventGhostDotNet.Plugins.Teams;

internal sealed class TeamsWinEventWatcher : IDisposable
{
    private const uint EventObjectCreate = 0x8000;
    private const uint EventObjectDestroy = 0x8001;
    private const uint EventObjectHide = 0x8003;
    private const uint EventObjectNameChange = 0x800C;
    private const uint WinEventOutOfContext = 0;
    private const uint WinEventSkipOwnProcess = 2;
    private const int ObjIdWindow = 0;

    private delegate void WinEventProc(
        IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime);

    private readonly WinEventProc _procedure;
    private readonly List<IntPtr> _hooks = [];
    private readonly Dictionary<uint, bool> _processCache = [];
    private readonly HashSet<IntPtr> _teamsWindows = [];
    private readonly Action _onActivity;

    public TeamsWinEventWatcher(Action onActivity)
    {
        _onActivity = onActivity;
        _procedure = OnWinEvent;
    }

    public bool Install()
    {
        AddHook(EventObjectCreate, EventObjectHide);
        AddHook(EventObjectNameChange, EventObjectNameChange);
        return _hooks.Count > 0;
    }

    public void Dispose()
    {
        foreach (var hook in _hooks)
            UnhookWinEvent(hook);
        _hooks.Clear();
        lock (_processCache)
        {
            _processCache.Clear();
            _teamsWindows.Clear();
        }
    }

    private void AddHook(uint first, uint last)
    {
        var hook = SetWinEventHook(
            first, last, IntPtr.Zero, _procedure, 0, 0,
            WinEventOutOfContext | WinEventSkipOwnProcess);
        if (hook != IntPtr.Zero)
            _hooks.Add(hook);
    }

    private void OnWinEvent(
        IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild,
        uint eventThread, uint eventTime)
    {
        try
        {
            if (hwnd == IntPtr.Zero || idObject != ObjIdWindow)
                return;
            if (eventType == EventObjectNameChange && idChild != 0)
                return;
            if (eventType == EventObjectDestroy)
            {
                lock (_processCache)
                {
                    if (!_teamsWindows.Remove(hwnd))
                        return;
                }
                _onActivity();
                return;
            }
            if (!IsTeamsWindow(hwnd))
                return;
            lock (_processCache)
                _teamsWindows.Add(hwnd);
            _onActivity();
        }
        catch { }
    }

    private bool IsTeamsWindow(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId == 0)
            return false;
        lock (_processCache)
        {
            if (_processCache.TryGetValue(processId, out var known))
                return known;
        }

        var isTeams = false;
        try
        {
            using var process = Process.GetProcessById((int)processId);
            isTeams = process.ProcessName.Equals("ms-teams", StringComparison.OrdinalIgnoreCase) ||
                      process.ProcessName.Equals("Teams", StringComparison.OrdinalIgnoreCase);
        }
        catch { }

        lock (_processCache)
        {
            if (_processCache.Count >= 128)
                _processCache.Clear();
            _processCache[processId] = isTeams;
        }
        return isTeams;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWinEventHook(
        uint first, uint last, IntPtr module, WinEventProc callback, uint processId, uint threadId,
        uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
}
