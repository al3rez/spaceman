namespace Spaceman;

// This history follows one physical window, never its replacement. A normal
// visit clears the short retry streak but not a confirmed session exemption.
sealed class ParkingHistory
{
    public long SettleUntil, RetryAt;
    public long? LastAdoption;
    public Box? From;
    public int Reparks;
    public bool Exempt, DisplaysChanged, Defer, CountRetry;

    public void ResetWrites()
    {
        SettleUntil = RetryAt = 0;
        Reparks = 0;
        From = null;
        CountRetry = Defer = DisplaysChanged = false;
    }
}

partial class Manager
{
    sealed record ParkingLimits(int Settle, int Repeat, int Unhide);
    static readonly ParkingLimits limits = Core.Call<ParkingLimits>(new { op = "parking-limits" });
    readonly Dictionary<(string app, int pid, long birth), long> recentlyHidden = [];

    // Count simultaneous returns before changing any one window's ownership.
    // An Electron app can bring several siblings back in the same frame.
    HashSet<(string app, int pid, long birth)> BulkReturns(long now)
    {
        foreach (var key in recentlyHidden.Where(p => p.Value <= now).Select(p => p.Key).ToArray())
            recentlyHidden.Remove(key);
        HashSet<(string app, int pid, long birth)> seen = [], bulk = [];
        foreach (var w in Windows)
        {
            if (!OnDesktop(w)) continue;
            if (w.HiddenWhileParked || w.TrayHidden) recentlyHidden[Instance(w)] = now + limits.Unhide;
            if (w.Suspended || w.Scratch || w.Pinned || w.Exempt || w.Parking.DisplaysChanged ||
                Saved.GetValueOrDefault(w.Handle)?.Parked != true || Native.Away(w.H, Screens)) continue;
            if (!seen.Add(Instance(w))) bulk.Add(Instance(w));
        }
        return bulk;
    }

    void StayedParked(Window w)
    {
        var p = w.Parking;
        p.DisplaysChanged = p.CountRetry = p.Defer = false;
        if (Now() >= p.SettleUntil) p.ResetWrites();
    }

    // Handle a *physically on-screen* return before layout and focus decisions.
    // A taskbar activation of an off-screen HWND follows its existing workspace.
    void ObserveReturn(Window w, Box frame, bool focused, bool bulk)
    {
        var p = w.Parking;
        p.Defer = p.CountRetry = false;
        if (w.Scratch || w.Pinned || Visible(w) || w.ParkingFrame == null || p.DisplaysChanged) return;
        if (Phase.Asleep) { p.Defer = true; return; }
        long now = Now();
        bool settling = now < p.SettleUntil;
        bool moved = p.From is { } from && (Math.Abs((long)frame.X - from.X) > 64 || Math.Abs((long)frame.Y - from.Y) > 64);
        var plan = Core.Call<string>(new
        {
            op = "parking-drift",
            settling,
            moved,
            group = bulk || recentlyHidden.ContainsKey(Instance(w)),
            reparks = p.Reparks
        });
        if (plan == "Wait" || focused && settling) { p.Defer = true; return; }
        int monitor = Array.FindIndex(Screens, s => s.Area.Rect.Contains(frame.Center));
        if ((!focused && plan != "Adopt") || monitor < 0)
        {
            p.CountRetry = plan == "Repark";
            return;
        }
        // Commit the new physical baseline before adopting the logical slot.
        // A locked file leaves the old owner and recovery record intact.
        if (!Native.Same(w.H, w.Pid, w.Birth) || Native.Away(w.H, Screens) || !Native.Frame(w.H).Near(frame) ||
            !Saved.TryGetValue(w.Handle, out var prior)) { p.Defer = true; return; }
        Box normal;
        try { normal = Native.Normal(w.H); }
        catch (InvalidOperationException) { p.Defer = true; return; }
        var baseline = new Original(w.Handle, w.Pid, w.Birth, frame, Native.IsZoomed(w.H), false, normal);
        Saved[w.Handle] = baseline;
        if (!SaveRecovery())
        {
            Saved[w.Handle] = prior;
            p.Defer = true;
            return;
        }
        confirmed.Remove(w.Handle);
        p.Exempt = p.LastAdoption is long at && now - at < limits.Repeat;
        p.LastAdoption = now;
        p.ResetWrites();
        w.ParkingFrame = null; w.ParkedMaximized = w.IgnoreParkedFocus = false;
        w.Target = null; w.TileMemory = null; w.Pending = w.RetryRestore = 0;
        w.Desk = Active(monitor).Key;
        if (w.Floating) w.FloatFrame = frame;
    }

    bool ParkWindow(Window w, nint front)
    {
        var p = w.Parking;
        if (w.ExternalRestoreUntil > Now() || p.Defer || w.Exempt && !w.Scratch ||
            Native.IsIconic(w.H) || !Native.IsWindowVisible(w.H) ||
            Saved.GetValueOrDefault(w.Handle)?.Parked == true && Native.Outside(w.H, Screens)) return true;
        if (Now() < p.RetryAt) return false;
        w.IgnoreParkedFocus = front == w.H;
        if (!Native.Responsive(w.H)) { p.RetryAt = Now() + 600; return false; }
        if (!Record(w, true)) return false;
        w.ParkedMaximized = Saved[w.Handle].ParkZoom ?? (w.Floating && Native.IsZoomed(w.H));
        w.RetryRestore = 0;
        bool modal = Native.BlockingDialog(w.H) != 0;
        if (!(modal ? Native.Park(w.H) : Native.ParkAway(w.H, Screens)))
        {
            p.RetryAt = Now() + 600;
            return false;
        }
        w.Pending = p.RetryAt = 0;
        bool outside = !Native.IsIconic(w.H) && Native.IsWindowVisible(w.H) && Native.Outside(w.H, Screens);
        w.ParkingFrame = outside ? Native.Frame(w.H) : null;
        p.From = w.ParkingFrame != null && p.Reparks == 0 && !p.CountRetry ? w.Frame : null;
        if (outside && p.CountRetry) p.Reparks++;
        p.SettleUntil = Now() + limits.Settle;
        p.CountRetry = p.DisplaysChanged = false;
        return true;
    }
}
