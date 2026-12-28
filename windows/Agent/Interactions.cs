namespace Spaceman;

partial class Manager
{
    DragSession? drag;
    // Invalidates stationary hover candidates on navigation, a pointer warp or a config change.
    public int PointerRevision;
    internal bool AcceptHover(string[] args)
    {
        if (!Config.Lab("focus_follows_mouse") || args.Length != 6 || !uint.TryParse(args[1], out var slot) ||
           !int.TryParse(args[2], out var x) || !int.TryParse(args[3], out var y) ||
           !nint.TryParse(args[4], out var front) || !int.TryParse(args[5], out int revision) ||
           PointerRevision != revision || front != Foreground() || Native.Pointer != new Point(x, y) ||
           drag != null || requested != null || HoverFocus.Busy()) return false;
        var hit = Native.GetAncestor(Native.WindowFromPoint(new Point(x, y)), 2);
        var w = Windows.Find(w => w.Slot == slot && w.H == hit && w.H != front && Visible(w) && !w.Floating && !w.Scratch);
        if (w == null || !Native.Same(w.H, w.Pid, w.Birth)) return false;
        requested = w; return true;
    }
    public Box? Preview;
    // The worker owns pointer state and layout changes. See Pointer.cs.
}
