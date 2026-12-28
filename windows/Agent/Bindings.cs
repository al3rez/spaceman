namespace Spaceman;

partial class Manager
{
    public Func<nint> Foreground = Native.GetForegroundWindow;
    readonly Dictionary<uint, int> absent = [];

    // Match TAB_HANDOFF_SETTLE in src/app/cycle/tab_handoff.rs. A forced
    // refresh or a burst of window events cannot shorten this interval.
    const long HandoffMs = 1000;
    readonly Dictionary<(uint Slot, nint Incoming), long> handoffs = [];

    bool Settled(Window old, nint incoming)
    {
        long now = Now();
        var key = (old.Slot, incoming);
        if (!handoffs.TryGetValue(key, out long until)) handoffs[key] = until = now + HandoffMs;
        return now >= until;
    }

    bool HoldRoutedOverlap(nint h, int pid, long birth, Box frame, string route)
    {
        // The old HWND may still be visible on the first observation. A
        // route-all rule must not park a tab in the middle of that handoff.
        var matches = Windows.Where(w => w.Pid == pid && w.Birth == birth && !w.Floating &&
            !w.Scratch && !w.Pinned && Visible(w) && OnDesktop(w) && DeskOf(w.Desk).Name != route &&
            w.Frame.Near(frame) && Native.IsWindowVisible(w.H) && !Native.IsIconic(w.H) &&
            Native.Frame(w.H).Near(frame) && SameHostedOwner(w, h)).Take(2).ToArray();
        return matches.Length == 1 && !Settled(matches[0], h);
    }

    bool TransferBinding(Window w, nint incoming, bool parked)
    {
        if (!Native.Same(incoming, w.Pid, w.Birth) || Saved.ContainsKey((uint)incoming)) return false;
        if (Saved.Remove(w.Handle, out var original))
        {
            // Persist the new physical binding before making any native writes.
            Saved[(uint)incoming] = parked ? original with { Handle = (uint)incoming }
                : original with { Handle = (uint)incoming, Parked = false, ParkFrame = null, ParkZoom = null };
            if (!SaveRecovery())
            {
                Saved.Remove((uint)incoming);
                Saved[w.Handle] = original;
                return false;
            }
            confirmed.Remove(w.Handle);
        }
        uint previous = w.Handle;
        w.Handle = (uint)incoming;
        w.Parking = new();
        w.Omitted = null;
        w.Suspended = w.HiddenWhileParked = w.IgnoreParkedFocus = false;
        w.Pending = w.RetryRestore = w.ExternalRestoreUntil = 0;
        w.HasRule = false;
        if (!parked) { w.ParkingFrame = null; w.ParkedMaximized = false; }
        absent.Remove(w.Slot);
        if (!S.Paused) SaveSession();
        else
        {
            // A pause for restart or failure must not overwrite the user's
            // saved running state. Patch only the binding in the last snapshot.
            var snapshot = pendingSession ?? lastState;
            if (snapshot.Length > 0)
            {
                var saved = Core.Read<State>(snapshot);
                var prior = saved.Windows.Find(x => x.Slot == w.Slot && x.Handle == previous &&
                    x.Pid == w.Pid && x.Birth == w.Birth);
                if (prior != null)
                {
                    prior.Handle = w.Handle;
                    pendingSession = Core.Encode(saved);
                    FlushSession();
                }
            }
        }
        return true;
    }

    // A physical window may be recreated while the logical tile survives.
    // Require a one-to-one match in the same process and, for a shared
    // ApplicationFrameHost, the same hosted application lifetime.
    HashSet<nint> RefreshBindings(List<nint> handles, nint focus)
    {
        List<Window> missing = [];
        var existing = Windows.Select(w => w.H).ToHashSet();
        var fresh = handles.Where(h => !existing.Contains(h) && !Native.IsIconic(h) && !Native.Cloaked(h)).ToArray();
        foreach (var key in handoffs.Keys.ToArray())
            if (!fresh.Contains(key.Incoming) || !Windows.Any(w => w.Slot == key.Slot &&
                Native.Pid(key.Incoming) == w.Pid && w.Frame.Near(Native.Frame(key.Incoming)))) handoffs.Remove(key);
        foreach (var w in Windows)
        {
            var identity = Native.Identity(w.Pid);
            if (!Native.IsWindow(w.H) || Native.Pid(w.H) != w.Pid || identity != null && identity.Value.Birth != w.Birth)
            {
                w.Omitted = null;
                missing.Add(w);
                w.Suspended = true;
                continue;
            }
            absent.Remove(w.Slot);
            w.SharedHost = identity is { } process && SharedHost(process.App);
            if (foreign.Contains(w.H) || Native.Cloaked(w.H)) { w.Omitted = null; w.HiddenWhileParked = false; w.Suspended = true; w.HostWaitUntil = 0; continue; }
            if (handles.Contains(w.H) && S.Desktop != Guid.Empty)
            {
                if (!OnDesktop(w)) { w.TileMemory = null; w.Pending = 0; w.Target = null; }
                w.Desktop = S.Desktop;
            }
            if (!OnDesktop(w)) { w.Omitted = null; w.HiddenWhileParked = false; w.Suspended = true; continue; }
            bool hidden = !Native.IsWindowVisible(w.H);
            bool managedHide = !w.TrayHidden && (hidden || Native.IsIconic(w.H)) && Saved.GetValueOrDefault(w.Handle)?.Parked == true;
            // Moving an HWND off screen never clears WS_VISIBLE. An app can
            // subsequently hide itself there and reopen at that same position.
            if (hidden) w.HiddenWhileParked = managedHide && !w.Scratch && !w.Pinned;
            if (hidden && !managedHide) w.TrayHidden = true;
            w.Suspended = identity == null || (!managedHide && (hidden || !handles.Contains(w.H)));
            if (w.Suspended) w.HostWaitUntil = 0;
            if (identity != null && !managedHide && w.Suspended && !hidden) ObserveOmission(w);
            else if (hidden || managedHide || Native.IsIconic(w.H)) w.Omitted = null;
            else if (w.Omitted != null && !w.Suspended && w.Omitted.SteadyAt == null) w.HasRule = false;
        }
        return ReconcileMissing(missing, fresh, focus);
    }

    // Pause, restart and worker shutdown bypass the normal pre-command scan.
    // A just-recreated parked HWND must be restored too, without admitting
    // unrelated apps or reconciling an entire workspace during shutdown.
    HashSet<uint> RebindForRestore()
    {
        var pending = Windows.Where(w => w.ParkingFrame.HasValue && OnDesktop(w) &&
            Saved.GetValueOrDefault(w.Handle)?.Parked == true &&
            (!Native.IsWindow(w.H) || Native.Pid(w.H) != w.Pid) && Native.Identity(w.Pid)?.Birth == w.Birth).ToList();
        if (pending.Count == 0) return [];
        HashSet<uint> retry = [];
        try
        {
            var read = ProbeDesktop ?? probe.Read;
            var fresh = Enumerate().Where(h => !Windows.Any(w => w.H == h) && !Native.IsIconic(h) &&
                Native.IsWindowVisible(h) && !Native.Cloaked(h) && Native.Outside(h, Screens) &&
                (S.Desktop == Guid.Empty || read(h) == S.Desktop)).ToArray();
            ReconcileMissing(pending, fresh, 0, retry);
        }
        catch (DesktopUnavailableException) { return pending.Select(w => w.Handle).ToHashSet(); }
        return retry;
    }

    HashSet<nint> ReconcileMissing(List<Window> missing, nint[] fresh, nint focus, HashSet<uint>? restoring = null)
    {
        var held = new HashSet<nint>();
        foreach (var group in missing.GroupBy(w => (w.Pid, w.Birth)))
        {
            var (pid, birth) = group.Key;
            bool alive = Native.Identity(pid)?.Birth == birth;
            var candidates = alive ? fresh.Where(h => Native.Pid(h) == pid && Native.Title(h).Length != 0).ToArray() : [];
            Box? Expected(Window w)
            {
                if (!alive || !OnDesktop(w) || w.Minimized || w.TrayHidden || w.Scratch || w.HiddenWhileParked ||
                    w.Frame.Width <= 0 || w.Frame.Height <= 0 || Native.IsWindow(w.H)) return null;
                if (Saved.GetValueOrDefault(w.Handle)?.Parked == true && w.ParkingFrame is { } parked &&
                    (restoring != null || !Visible(DeskOf(w.Desk)))) return parked;
                if (restoring != null) return null;
                return Visible(DeskOf(w.Desk)) || handoffs.Keys.Any(k => k.Slot == w.Slot) ? w.Frame : null;
            }
            var expected = group.ToDictionary(w => w.Slot, Expected);
            var frames = candidates.ToDictionary(h => h, Native.Frame);
            foreach (var w in group)
            {
                var frame = expected[w.Slot];
                bool parked = frame.HasValue && frame == w.ParkingFrame;
                var close = frame is { } target ? candidates.Where(h =>
                    (parked ? frames[h] == target && Native.Outside(h, Screens) : frames[h].Near(target)) &&
                    SameHostedOwner(w, h)).ToArray() : [];
                if (close.Length == 1 && expected.Values.Count(b => b?.Near(frames[close[0]]) == true) == 1 &&
                    !Saved.ContainsKey((uint)close[0]))
                {
                    var h = close[0];
                    // Parking coordinates were directly observed after our own
                    // native move. A background recreation there need not focus
                    // or expose the window to validate its recovery record.
                    bool ready = parked || h == focus ||
                        !w.Floating && (!Visible(DeskOf(w.Desk)) || Settled(w, h));
                    if (ready || !w.Floating)
                    {
                        if (!ready || !TransferBinding(w, h, parked))
                        {
                            held.Add(h);
                            if (restoring != null) restoring.Add(w.Handle);
                            else absent.TryAdd(w.Slot, 0);
                        }
                        continue;
                    }
                }
                if (restoring != null) continue;
                if (frame.HasValue && absent.GetValueOrDefault(w.Slot) < 3)
                {
                    absent[w.Slot] = absent.GetValueOrDefault(w.Slot) + 1;
                    foreach (var candidate in close) held.Add(candidate);
                    continue;
                }
                absent.Remove(w.Slot);
                if (Saved.TryGetValue(w.Handle, out var r) && !Release(r, true)) continue;
                Windows.Remove(w);
                settling.Remove(w.App);
            }
        }
        return held;
    }
}
