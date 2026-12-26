using System.Runtime.InteropServices;

namespace Spaceman;

// Out-of-context WinEvents are delivered on the UI message loop. A hook
// only wakes the worker. Both the handle and geometry are checked there.
sealed class MoveEvents : IDisposable
{
    delegate void Callback(nint hook, uint kind, nint h, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")]
    static extern nint SetWinEventHook(uint first, uint last, nint module,
        Callback callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(nint hook);
    readonly Callback callback;
    nint hook;
    public MoveEvents(Action<DragSignal> send)
    {
        callback = (_, kind, h, obj, child, _, _) =>
        {
            if (h == 0 || obj != 0 || child != 0) return;
            send(new DragSignal(h, Native.Pointer, kind == 10, Native.Down(1)));
        };
        hook = SetWinEventHook(10, 11, 0, callback, 0, 0, 2);
    }
    public void Dispose()
    {
        if (hook != 0) { UnhookWinEvent(hook); hook = 0; }
        GC.KeepAlive(callback);
    }
}
