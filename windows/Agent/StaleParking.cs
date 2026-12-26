namespace Spaceman;

static partial class Native
{
    // No resize, activation, or change to Z order. Recheck the observed raw
    // position immediately before moving in case the app restored itself.
    internal static bool RescueAt(nint h, Box raw, Box frame, Point destination, Display[] screens)
    {
        if (!IsWindowVisible(h) || IsIconic(h) || IsZoomed(h) || Cloaked(h) || !TileableStyle(h) ||
            !Responsive(h) || Frame(h) != frame || SurfaceBounds(h) != raw) return false;
        return SetWindowPos(h, 0, destination.X + raw.X - frame.X, destination.Y + raw.Y - frame.Y, 0, 0, 0x4215) &&
            WaitFor(() => !Outside(h, screens) && Frame(h).Rect.IntersectsWith(new Rectangle(destination, frame.Rect.Size)));
    }
}

partial class Manager
{
    sealed record StaleRetry(int Pid, long Birth, Box Raw, long Next, int Delay);
    readonly Dictionary<nint, StaleRetry> staleRetries = [];

    // See src/app/stale_parked.rs. A new process can inherit coordinates
    // saved when its predecessor quit on a hidden workspace. Reconcile actual
    // replacement bindings first. Never rescue an HWND with a current owner.
    void RescueReopened(List<nint> handles, HashSet<nint> held)
    {
        if (!hasConfig || Error.StartsWith("Invalid config")) return;
        foreach (var h in staleRetries.Keys.ToArray())
            if (!handles.Contains(h) || Native.SurfaceBounds(h) != staleRetries[h].Raw)
                staleRetries.Remove(h);
        Dictionary<int, int>? offsets = null;
        foreach (var h in handles.Where(h => !held.Contains(h) && !Saved.ContainsKey((uint)h) &&
            !Windows.Any(w => w.H == h) && Native.Outside(h, Screens)).OrderBy(h => (uint)h))
        {
            if (Native.IsIconic(h) || Native.IsZoomed(h) || !Native.IsWindowVisible(h) || Native.Cloaked(h) ||
                !Native.TileableStyle(h)) continue;
            var raw = Native.SurfaceBounds(h);
            if (raw.Width < 60 || raw.Height < 40) continue;
            int column = Native.ParkingColumn(Screens, raw.Width);
            if (column <= -31000 || Math.Abs((long)raw.X - column) > 1) continue;
            // Parking only changes X. A window entirely above or below the
            // desktop was not moved here by ParkAway.
            int display = Enumerable.Range(0, Screens.Length)
                .Where(i => raw.Y < Screens[i].Bounds.Rect.Bottom && raw.Rect.Bottom > Screens[i].Bounds.Y)
                .OrderBy(i => Math.Abs((long)raw.X - Screens[i].Bounds.Center.X)).FirstOrDefault(-1);
            if (display < 0) continue;
            int pid = Native.Pid(h);
            if (Native.Identity(pid) is not { } owner) continue;
            long now = Now();
            var prior = staleRetries.GetValueOrDefault(h);
            if (prior != null && (prior.Pid != pid || prior.Birth != owner.Birth || prior.Raw != raw)) prior = null;
            if (prior?.Next > now) continue;
            void Retry()
            {
                int delay = Math.Min(32000, (prior?.Delay ?? 1000) * 2);
                staleRetries[h] = new(pid, owner.Birth, raw, now + delay, delay);
            }
            var frame = Native.Frame(h);
            if (frame.Width < 60 || frame.Height < 40) continue;
            string app = Testing && pid != TestBrowserPid ? "fixture.exe" : owner.App;
            if (SharedHost(app))
            {
                if (IdentifyChild(h, pid) is not { } child) { Retry(); continue; }
                app = child.App;
            }
            if (Excluded(app)) continue;
            string title = Native.Title(h);
            if (title.Length == 0) { Retry(); continue; }
            var rule = Core.Call<Rule>(new { op = "rule", source = Source, app, title });
            if (rule.Kind == "Ignore") { Retry(); continue; }
            offsets ??= [];
            int offset = offsets.GetValueOrDefault(display);
            var area = Screens[display].Area;
            if (offset + 60 >= Math.Min(area.Width, area.Height)) offset = 0;
            var point = new Point(area.X + offset, area.Y + offset);
            offsets[display] = offset + 24;
            if (!Native.Same(h, pid, owner.Birth) || !Native.RescueAt(h, raw, frame, point, Screens))
            { Retry(); continue; }
            staleRetries.Remove(h);
        }
    }
}
