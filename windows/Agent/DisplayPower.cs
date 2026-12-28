using System.Runtime.InteropServices;

namespace Spaceman;

// A distinct object for each transition preserves a rapid off/on pair even
// if the worker is still placing windows when the screen wakes.
sealed class DisplayPhase(bool asleep)
{
    internal static readonly DisplayPhase Initial = new(false);
    internal readonly bool Asleep = asleep;
}

sealed class DisplayPower : NativeWindow, IDisposable
{
    [DllImport("user32.dll")] static extern nint RegisterPowerSettingNotification(nint recipient, in Guid setting, uint flags);
    [DllImport("user32.dll")] static extern bool UnregisterPowerSettingNotification(nint registration);
    [DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(nint recipient, uint flags);
    [DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(nint recipient);

    // GUID_SESSION_DISPLAY_STATUS refers to this session, including Remote
    // Desktop. The physical console can have a different display state.
    static readonly Guid SessionDisplay = new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    readonly Action<bool> changed;
    nint subscription;
    bool listening, off, locked;
    internal volatile DisplayPhase Phase = DisplayPhase.Initial;
    internal bool Subscribed => subscription != 0;
    internal bool WatchingSession => listening;

    public DisplayPower(Action<bool> changed)
    {
        this.changed = changed;
        CreateHandle(new CreateParams { Parent = new nint(-3) });
        // If a service is unavailable, leave observation enabled.
        subscription = RegisterPowerSettingNotification(Handle, SessionDisplay, 0);
        listening = WTSRegisterSessionNotification(Handle, 0);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x218 && m.WParam == 0x8013 && m.LParam != 0)
        {
            // POWERBROADCAST_SETTING is valid only during this callback.
            if (Marshal.PtrToStructure<Guid>(m.LParam) == SessionDisplay && Marshal.ReadInt32(m.LParam, 16) == 4)
            {
                var state = Marshal.ReadInt32(m.LParam, 20);
                if (state is 0 or 1 or 2) { off = state == 0; Notify(); }
            }
            m.Result = 1;
            return;
        }
        if (m.Msg == 0x2b1 && listening && m.WParam is 7 or 8) // WTS_SESSION_LOCK / UNLOCK, this session only
        {
            locked = m.WParam == 7;
            Notify();
            return;
        }
        base.WndProc(ref m);
    }

    void Notify()
    {
        bool asleep = off || locked;
        if (Phase.Asleep == asleep) return;
        Phase = new(asleep);
        changed(asleep);
    }

    public void Dispose()
    {
        if (subscription != 0) { UnregisterPowerSettingNotification(subscription); subscription = 0; }
        if (listening) { WTSUnRegisterSessionNotification(Handle); listening = false; }
        if (Handle != 0) DestroyHandle();
    }
}

partial class Manager
{
    internal DisplayPhase Phase { get; private set; } = DisplayPhase.Initial;
    internal bool DisplayNotifications, LockNotifications;
    bool NeedsMaintenance => WaitingRecovery || S.Paused && Saved.Count > 0 || pendingReturnSave || pendingSession != null;

    internal int PollDelay => Phase.Asleep ? (NeedsMaintenance ? 1000 : Timeout.Infinite) :
        S.Paused ? (BuiltinPaused ? 500 : 1000) : Dragging ? 20 : Native.Down(1) ? 40 : 175;

    internal void FirstDisplayPass(DisplayPhase current)
    {
        // A graceful upgrade releases every parked HWND first. Even if the
        // screen is already off, rebuild the bindings and park inactive desks
        // once before the worker can enter its event-only wait.
        Phase = current;
        Tick(true);
    }

    internal bool SetDisplayPhase(DisplayPhase next)
    {
        if (ReferenceEquals(Phase, next)) return false;
        Phase = next;
        intent = null;
        if (next.Asleep) Notice = null;
        // Drop the gesture, not its last preview into a possibly different
        // display arrangement. Wake reapplies the committed split once.
        drag = null; Preview = null; Scrub = null; waitForRelease = !Testing;
        Interlocked.Increment(ref PointerRevision);
        if (!next.Asleep) { nextDisplaySample = 0; Tick(true); }
        else if (!S.Paused && !first) SaveSession();
        return true;
    }

    internal bool Poll()
    {
        if (!Phase.Asleep) { Tick(); return true; }
        if (!NeedsMaintenance) return false;
        // An in-progress restore or file retry must not need a screen wake.
        if (pendingReturnSave) SaveRecovery();
        FlushSession();
        RetryStartup();
        if (S.Paused && Saved.Count > 0 && Now() >= nextRecovery) Restore("retry", 0);
        return true;
    }
}
