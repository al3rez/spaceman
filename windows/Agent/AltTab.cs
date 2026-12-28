using System.Runtime.InteropServices;

namespace Spaceman;

// Only installed for an explicit labs.alt_tab opt-in. The message loop runs on
// the requesting desktop. Its only output is a forward/backward switch request.
sealed class AltTab : IDisposable
{
    internal const int MessageId = 0x8000 + 0x53;
    const int Tab = 9, AltDown = 0x20, Injected = 0x12;
    const int HookKeyboard = 13, Quit = 0x12;
    readonly nint target, desktop;
    readonly Thread thread;
    readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Filter callback;
    readonly int generation = Interlocked.Increment(ref serial);
    static int serial;
    volatile uint threadId;
    volatile bool stopped;
    long until;
    bool consumed;

    delegate nint Filter(int code, nint message, nint data);
    [DllImport("user32.dll")] static extern nint SetWindowsHookExW(int kind, Filter filter, nint module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint target, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern bool PostThreadMessageW(uint thread, int message, nint w, nint l);
    [DllImport("user32.dll")] static extern nint GetThreadDesktop(uint thread);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(nint desktop);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern nint GetModuleHandleW(string? name);
    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Window; public uint Message; public nint W, L; public uint Time; public Point Point; public uint Private; }
    [DllImport("user32.dll")] static extern int GetMessageW(out Msg msg, nint window, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PeekMessageW(out Msg msg, nint window, uint min, uint max, uint flags);

    public AltTab(nint target)
    {
        this.target = target;
        desktop = GetThreadDesktop(GetCurrentThreadId());
        callback = OnTab;
        thread = new Thread(Loop) { IsBackground = true, Name = "Spaceman Alt+Tab" };
    }
    public bool Start()
    {
        if (desktop == 0) return false;
        thread.Start();
        return ready.Task.Wait(1000) && ready.Task.Result;
    }
    void Loop()
    {
        nint hook = 0;
        try
        {
            if (!SetThreadDesktop(desktop)) return;
            PeekMessageW(out _, 0, 0, 0, 0);
            threadId = GetCurrentThreadId();
            if (stopped) return;
            hook = SetWindowsHookExW(HookKeyboard, callback, GetModuleHandleW(null), 0);
            if (hook == 0) return;
            ready.TrySetResult(true);
            while (!stopped && GetMessageW(out _, 0, 0, 0) > 0) { }
        }
        finally
        {
            if (hook != 0) UnhookWindowsHookEx(hook);
            stopped = true;
            threadId = 0;
            ready.TrySetResult(false);
        }
    }
    // Both the UI and the placement worker must be responsive. On a missed
    // heartbeat the next chord goes directly to the Windows task switcher.
    public void Heartbeat(long now, long published, bool enabled) =>
        Volatile.Write(ref until, enabled ? Math.Min(now + 600, published + 1200) : 0);
    internal bool Accept(long now) => !stopped && now < Volatile.Read(ref until);
    public bool Matches(nint token) => token == generation && Accept(Environment.TickCount64);

    nint OnTab(int code, nint message, nint data)
    {
        if (code == 0 && Marshal.ReadInt32(data) == Tab && !stopped &&
            TabEvent(Marshal.ReadInt32(data, 8), Native.Down(17), Native.Down(91) || Native.Down(92), Native.Down(16)))
            return 1;
        return CallNextHookEx(0, code, message, data);
    }
    internal bool TabEvent(int flags, bool control, bool win, bool shift)
    {
        if ((flags & Injected) != 0 || stopped) return false;
        bool up = (flags & 0x80) != 0;
        if (consumed)
        {
            if (up) consumed = false;
            return true;
        }
        if (up || control || win || (flags & AltDown) == 0 || !Accept(Environment.TickCount64)) return false;
        consumed = Queue(shift);
        return consumed;
    }
    internal bool Queue(bool backward) => PostMessageW(target, MessageId, generation, backward ? 1 : 0);
    internal bool Alive => thread.IsAlive && !stopped;
    public void Dispose()
    {
        stopped = true;
        uint id = threadId;
        if (id != 0) PostThreadMessageW(id, Quit, 0, 0);
        if (thread.IsAlive) thread.Join(750);
    }
}
