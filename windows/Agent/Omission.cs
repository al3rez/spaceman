namespace Spaceman;

// Mirrors src/app/cycle/{omission,relist}. A live on-screen HWND can fall
// out of Native.Windows when its style changes, e.g. WS_EX_TOPMOST.
sealed class Omission(long now)
{
    public const int SettleMs = 2000;
    public readonly long ReleaseAt = now + SettleMs;
    public bool Released;
    public long? SteadyAt;
}

partial class Manager
{
    bool HoldsSlot(Window w) => absent.ContainsKey(w.Slot) || w.HostWaitUntil > Now() || w.Omitted is { Released: false };

    void ObserveOmission(Window w)
    {
        // Hidden, parked, minimized and foreign desktop windows each have
        // separate lifetime rules. Never forget their recovery positions.
        // A normal window absent from the current desktop subset is not
        // evidence that its app changed its eligibility.
        if (Native.TileableStyle(w.H) || w.Scratch || w.TrayHidden || w.Minimized || w.Exempt || Native.IsIconic(w.H) ||
            Saved.GetValueOrDefault(w.Handle)?.Parked == true || Native.Outside(w.H, Screens))
        {
            w.Omitted = null;
            return;
        }
        long now = Now();
        var record = w.Omitted ??= new(now);
        record.SteadyAt = null;
        if (record.Released || now < record.ReleaseAt) return;
        if (Saved.TryGetValue(w.Handle, out var old) && !Release(old, gone: true)) return;
        record.Released = true;
        w.Target = null;
        w.Pending = 0;
        w.Adjustment = null;
    }

    void ObserveRelisted(Window w, Box frame, int monitor)
    {
        var record = w.Omitted!;
        if (!record.Released || w.Scratch || w.RouteAll || w.RuleKind == "Tile" || !Screens[monitor].Bounds.Rect.Contains(frame.Center))
        {
            w.Omitted = null;
            return;
        }
        if (record.SteadyAt == null)
        {
            var destination = Active(monitor).Key;
            if (w.Desk != destination) w.TileMemory = null;
            w.Desk = destination;
            w.FloatFrame = frame;
            w.Target = null;
            if (w.StoredFloat || w.DefaultFloat || w.RuleKind is "Float" or "Pin")
            {
                w.Floating = true;
                return;
            }
        }
        bool sibling = Windows.Any(x => x != w && OnDesktop(x) && Instance(x) == Instance(w) &&
            !x.Floating && !x.Scratch && !x.Minimized && !x.Suspended);
        long now = Now();
        record.SteadyAt ??= now + Omission.SettleMs;
        if (!sibling || now >= record.SteadyAt)
        {
            w.Omitted = null;
            w.Target = null;
            w.Pending = 0;
        }
    }
}
