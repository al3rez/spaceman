namespace Spaceman;

partial class Manager
{
    enum PointerTarget { None, Window, Workspace }
    internal record PointerInput(Func<Point> Read, Func<bool> Busy, Func<Point, bool> Place);
    internal PointerInput? TestPointer;

    // A successful focus can land on a constrained tile, floating app or owned
    // dialog. Use its accepted bounds, including the actual monitor it landed on.
    void FollowPointer(Box? accepted)
    {
        if (Config.Mouse is not ("display" or "window") || Dragging) return;
        var input = Testing ? TestPointer : null;
        if (Testing && input == null) return;
        var target = accepted ?? Screens[Current.Display].Area;
        if (target.Width <= 0 || target.Height <= 0) return;
        var center = target.Center;
        var screen = Screens.FirstOrDefault(d => d.Bounds.Rect.Contains(center));
        if (screen == null || (input?.Busy() ?? HoverFocus.Busy())) return;
        var current = input?.Read() ?? Native.Pointer;
        if ((Config.Mouse == "display" ? screen.Bounds : target).Rect.Contains(current)) return;
        if (input?.Place(center) ?? Native.SetCursorPos(center.X, center.Y))
            Interlocked.Increment(ref PointerRevision);
    }
}
