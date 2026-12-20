using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace ReferencePocket;

// Keep one hidden top-level HWND for shell broadcasts. The visible strips are
// Explorer children and disappear together with their parents during a restart.
internal sealed class TaskbarEvents : IDisposable
{
    private delegate void WindowEvent(IntPtr hook, uint type, IntPtr window, int objectId,
        int childId, uint thread, uint time);

    [DllImport("user32", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
    [DllImport("user32")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);
    [DllImport("user32")]
    private static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module,
        WindowEvent callback, uint process, uint thread, uint flags);
    [DllImport("user32")]
    private static extern bool UnhookWinEvent(IntPtr hook);

    private readonly WindowEvent _callback;
    private readonly Action _refresh;
    private readonly DispatcherTimer _timer;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private readonly Dictionary<uint, (IntPtr Move, IntPtr Visibility)> _hooks = new();
    private HashSet<IntPtr> _watched = new();
    private bool _disposed, _pending;
    private int _retries;
    internal IntPtr Listener { get; private set; }
    internal static readonly TimeSpan Fallback = TimeSpan.FromSeconds(8);

    internal TaskbarEvents(Dispatcher dispatcher, Action refresh)
    {
        _refresh = refresh;
        _callback = OnWindowEvent;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            _pending = false;
            if (_disposed) return;
            try { _refresh(); }
            finally { if (!_disposed && !_timer.IsEnabled) Arm(Fallback); }
        };
    }

    internal void Start(IntPtr module)
    {
        Listener = TaskbarInterop.CreateNotifier(TaskbarPocket.WindowClass, module);
        _refresh();
    }

    internal void OnMessage(uint message)
    {
        // Display, settings, resume, DPI, child DPI and shell recreation.
        if (message is 0x007E or 0x001A or 0x0218 or 0x02E0 or 0x02E3 ||
            (_taskbarCreated != 0 && message == _taskbarCreated))
            Schedule();
    }

    private void OnWindowEvent(IntPtr hook, uint type, IntPtr window, int objectId,
        int childId, uint thread, uint time)
    {
        // OBJID_WINDOW and CHILDID_SELF. Avoid responding to our own movement
        // or to unrelated Explorer accessibility events on the same thread.
        if (objectId == 0 && childId == 0 && _watched.Contains(window)) Schedule();
    }

    internal void Schedule()
    {
        if (_disposed || _pending) return;
        _pending = true;
        Arm(TimeSpan.FromMilliseconds(80));
    }

    private void Arm(TimeSpan interval)
    {
        _timer.Stop();
        _timer.Interval = interval;
        _timer.Start();
    }

    internal void Watch(HashSet<IntPtr> windows, bool ready)
    {
        if (_disposed) return;
        _watched = windows;
        var threads = new HashSet<uint>();
        foreach (var window in windows)
        {
            uint thread = GetWindowThreadProcessId(window, IntPtr.Zero);
            if (thread == 0 || !threads.Add(thread) || _hooks.ContainsKey(thread)) continue;
            // Out-of-context delivery to this dispatcher, scoped to the tray,
            // taskbars and adjacent controls. Never install a desktop-wide hook.
            var move = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, _callback, 0, thread, 0);
            var visibility = SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, _callback, 0, thread, 0);
            _hooks.Add(thread, (move, visibility));
        }
        foreach (var thread in _hooks.Keys.ToArray())
            if (!threads.Contains(thread)) Detach(thread);

        if (ready) _retries = 0;
        if (!_pending)
            Arm(!ready && _retries++ < 6 ? TimeSpan.FromMilliseconds(500) : Fallback);
    }

    private void Detach(uint thread)
    {
        var pair = _hooks[thread];
        if (pair.Move != IntPtr.Zero) UnhookWinEvent(pair.Move);
        if (pair.Visibility != IntPtr.Zero) UnhookWinEvent(pair.Visibility);
        _hooks.Remove(thread);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        foreach (var thread in _hooks.Keys.ToArray()) Detach(thread);
        _watched.Clear();
        if (Listener != IntPtr.Zero) TaskbarInterop.DestroyWindow(Listener);
        Listener = IntPtr.Zero;
    }
}
