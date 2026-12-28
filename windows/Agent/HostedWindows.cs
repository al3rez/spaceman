namespace Spaceman;

partial class Manager
{
    internal record HostedOwner(string App, int Pid, long Birth);
    internal Func<nint, HostedOwner?>? TestHost;
    bool SharedHost(string process) => process == "applicationframehost.exe" || (Testing && TestHost != null);
    HostedOwner? IdentifyChild(nint h, int pid)
    {
        if (Testing && TestHost != null) return TestHost(h);
        var child = Native.HostedApp(h, pid);
        if (child == null || Native.Identity(child.Value.Pid) is not { } owner || owner.App != child.Value.App) return null;
        return new(owner.App, child.Value.Pid, owner.Birth);
    }
    bool SameHostedOwner(Window previous, nint candidate)
    {
        if (previous.HostedPid == 0) return Native.Identity(previous.Pid)?.App != "applicationframehost.exe";
        return IdentifyChild(candidate, previous.Pid) is { } child && child.App == previous.App &&
            previous.HostedPid == child.Pid && previous.HostedBirth == child.Birth;
    }

    // ApplicationFrameHost may detach a CoreWindow briefly. Until identified,
    // a visible frame is neither a target for writes nor a selectable app.
    // Hold the split briefly so unrelated windows do not jump into the gap.
    bool RefreshHost(ref Window? window, nint h, out HostedOwner? child)
    {
        child = null;
        if (window == null || !window.SharedHost) return true;
        var w = window;
        child = IdentifyChild(h, w.Pid);
        if (child == null)
        {
            // Windows can detach the child while minimized. Keep a managed
            // recovery entry reachable so revealing it can reconnect the app.
            if (Saved.GetValueOrDefault(w.Handle)?.Parked == true && Native.Away(h, Screens)) return true;
            if (w.HostWaitUntil == 0) w.HostWaitUntil = Now() + 1500;
            w.Suspended = true;
            return false;
        }
        w.HostWaitUntil = 0;
        if (w.App != child.App)
        {
            // Same physical frame, different application. Never transfer the
            // old rules, logical slot or pre-tiling frame to its new owner.
            if (Saved.TryGetValue(w.Handle, out var entry))
            {
                bool retire = !entry.Parked || !Native.Away(h, Screens);
                if (!Release(entry, retire)) { w.Suspended = true; return false; }
            }
            Windows.Remove(w); settling.Remove(w.App); window = null;
            return true;
        }
        w.HostedPid = child.Pid; w.HostedBirth = child.Birth;
        return true;
    }
}
