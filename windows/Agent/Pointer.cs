namespace Spaceman;

record DropEdit(string Action, uint Other);
record DragSignal(nint Handle, Point At, bool Begin, bool Down);
sealed class DragSession(Window window, Point press, bool full, Display[] displays, Dictionary<uint, Box> frames)
{
    public readonly Window Window = window;
    public readonly nint Handle = window.H;
    public readonly string Desk = window.Desk;
    public readonly Point Press = press;
    public readonly bool StartedFull = full;
    public readonly Display[] Displays = displays;
    public readonly Box Start = window.Frame;
    public readonly Dictionary<uint, Box> Frames = frames;
    public readonly Dictionary<uint, Box> Moved = [];
    public int Left = press.X, Right = press.X, Top = press.Y, Bottom = press.Y;
    public Point? Last;
    public string? Target;
    public DropEdit? Edit;
    public bool IsPreviewing => Moved.Count != 0;
    public void Extend(Point p)
    {
        Left = Math.Min(Left, p.X); Top = Math.Min(Top, p.Y);
        Right = Math.Max(Right, p.X); Bottom = Math.Max(Bottom, p.Y);
    }
    public string Classify(Box b, Point p)
    {
        int x = b.X - Start.X, y = b.Y - Start.Y, dw = b.Width - Start.Width, dh = b.Height - Start.Height;
        bool Along(int a, int b, int delta) => Math.Abs(a) >= 6 && Math.Abs(b) >= 6 && Math.Abs(delta) >= 6 &&
            Math.Sign(a) == Math.Sign(delta) && Math.Sign(b) == Math.Sign(delta);
        // Crossing DPI boundaries or snapping to an edge can resize a carried
        // window. A border resize leaves one of the two opposite edges fixed.
        if (Along(x, x + dw, p.X - Press.X) || Along(y, y + dh, p.Y - Press.Y)) return "move";
        int size = Math.Max(Math.Abs(dw), Math.Abs(dh));
        if (size >= 6) return "resize";
        return size <= 2 && Math.Max(Math.Abs(x), Math.Abs(y)) >= 6 ? "move" : "";
    }
}

partial class Manager
{
    bool waitForRelease;
    internal bool Dragging => drag != null;
    internal void BeginDrag(nint h, Point p)
    {
        if (S.Paused || waitForRelease || drag != null) return;
        var w = Windows.Find(x => x.H == h && Visible(x));
        if (w == null || !Native.Same(h, w.Pid, w.Birth) || Native.IsIconic(h) || Native.Cloaked(h)) return;
        drag = new(w, p, S.Get(w.Desk).Full, Screens, Windows.Where(Visible).ToDictionary(x => x.Slot, x => x.Frame));
        Interlocked.Increment(ref PointerRevision);
    }
    bool Valid(DragSession g) => !S.Paused && g.Displays.SequenceEqual(Screens) &&
        Windows.Contains(g.Window) && g.Window.H == g.Handle && Visible(g.Window) && g.Window.Desk == g.Desk &&
        Native.Same(g.Handle, g.Window.Pid, g.Window.Birth) && !Native.IsIconic(g.Handle) &&
        Native.IsWindowVisible(g.Handle) && !Native.Cloaked(g.Handle);
    internal void CancelDrag()
    {
        if (drag is not { } g) return;
        drag = null; Preview = null; waitForRelease = !Testing && Native.Down(1);
        if (g.IsPreviewing) MoveSiblings(g, []);
    }
    internal void NativeDrag(DragSignal signal)
    {
        if (S.Paused) return;
        if (signal.Begin)
        {
            if (signal.Down) BeginDrag(signal.Handle, signal.At);
            return;
        }
        if (drag?.Handle == signal.Handle)
        {
            EndDrag(signal.At);
            waitForRelease = signal.Down;
        }
        if (!signal.Down) waitForRelease = false;
    }
    bool SamplePointer()
    {
        var p = Native.Pointer;
        if (!Native.Down(1))
        {
            waitForRelease = false;
            if (drag == null) return false;
            EndDrag(p);
            return true;
        }
        if (waitForRelease) return true;
        if (drag == null) BeginDrag(Native.GetAncestor(Native.WindowFromPoint(p), 2), p);
        if (drag != null)
        {
            if (Native.Down(27)) { CancelDrag(); return true; }
            PreviewDrag(p);
        }
        return true;
    }
    public static DropEdit HitDrop(Display screen, Preferences config, DragSession g, Point point,
        IEnumerable<(uint slot, Box frame)> tiles, bool cross) => Core.Call<DropEdit>(new
        {
            op = "drop-target",
            output = screen.Area,
            screen = screen.Bounds,
            spacing = config.Spacing,
            bounds = new { g.Left, g.Right, g.Top, g.Bottom },
            point = new[] { point.X, point.Y },
            tiles = tiles.Select(t => new { t.slot, t.frame }),
            cross,
            columns = config.Layout == "columns"
        });
    Window[] DragTiles(Desk d) => Windows.Where(x => x.Desk == d.Key && !x.Floating && !x.Scratch &&
        (!x.Suspended || absent.ContainsKey(x.Slot)) && !x.Minimized).ToArray();
    (Desk desk, DropEdit edit)? ResolveDrop(DragSession g, Point point, Box actual, bool release)
    {
        g.Extend(point);
        var w = g.Window;
        if (w.Floating || w.Scratch || w.Pinned) return null;
        string kind = g.Classify(actual, point);
        if (kind == "") return null;
        var source = DeskOf(g.Desk);
        var full = S.Get(source.Key).Full;
        if (g.StartedFull && !full) return null;
        if (kind == "resize") return full ? null : (source, new("drag-size", 0));
        int index = Array.FindIndex(Screens, s => s.Bounds.Rect.Contains(point));
        if (index < 0) return null;
        var dest = Active(index);
        bool cross = dest.Key != source.Key;
        if (!cross && full) return null;
        if (S.Get(dest.Key).Full) return (dest, new("", 0));
        var tiles = DragTiles(dest).Where(x => x != w && Visible(x)).ToArray();
        if (release && g.Last == point && g.Target == dest.Key && g.Edit is { } shown &&
            (shown.Other == 0 || tiles.Any(t => t.Slot == shown.Other)) &&
            tiles.All(t => g.Frames.ContainsKey(t.Slot))) return (dest, shown);
        var edit = HitDrop(Screens[index], Config, g, point,
            tiles.Select(x => (x.Slot, g.Frames.GetValueOrDefault(x.Slot, x.Frame))), cross);
        return edit.Action == "" && !cross ? null : (dest, edit);
    }
    Layout Candidate(Desk d, Window[] members, DropEdit edit, Window w, Box actual)
    {
        var pending = Launches.Where(p => p.Value.Key == d.Key && p.Value.Slot != 0 && p.Value.Until >= Now())
            .ToDictionary(p => p.Value.Slot, p => p.Key);
        return ComputeLayout(d, S.Get(d.Key), members, pending, edit.Action, w,
            members.FirstOrDefault(x => x.Slot == edit.Other), actual);
    }
    void MoveSiblings(DragSession g, Dictionary<uint, Box> targets)
    {
        foreach (var slot in g.Moved.Keys.Concat(targets.Keys).Distinct().ToArray())
        {
            if (!g.Frames.TryGetValue(slot, out var initial)) continue;
            var w = Windows.Find(x => x.Slot == slot);
            if (w == null || w == g.Window || w.Suspended || w.Minimized || w.Floating || w.Scratch || !Visible(w) ||
               Saved.GetValueOrDefault(w.Handle)?.Parked == true || !Native.Same(w.H, w.Pid, w.Birth)) continue;
            var target = targets.GetValueOrDefault(slot, initial);
            var previous = g.Moved.GetValueOrDefault(slot, initial);
            if (previous == target) continue;
            if (!Record(w, false) || !Native.PreviewMove(w.H, target)) continue;
            if (target == initial) g.Moved.Remove(slot); else g.Moved[slot] = target;
        }
    }
    internal void PreviewDrag(Point point)
    {
        if (drag is not { } g) return;
        if (!Valid(g)) { CancelDrag(); return; }
        var w = g.Window;
        var actual = Native.Frame(w.H);
        var plan = ResolveDrop(g, point, actual, false);
        g.Last = point; g.Target = plan?.desk.Key; g.Edit = plan?.edit;
        Preview = null;
        Dictionary<uint, Box> targets = [];
        if (plan is { } target)
        {
            var (d, edit) = target;
            bool cross = d.Key != g.Desk;
            if (cross && !S.Get(g.Desk).Full)
            {
                var src = DeskOf(g.Desk);
                var source = Candidate(src, DragTiles(src).Where(x => x != w).ToArray(), new("", 0), w, actual);
                foreach (var t in source.Tiles) targets[t.Slot] = t.Frame;
            }
            var members = DragTiles(d);
            if (cross) members = [.. members, w];
            var layout = Candidate(d, members, edit, w, actual);
            if (cross || layout.Changed)
            {
                foreach (var t in layout.Tiles)
                {
                    var frame = S.Get(d.Key).Full ? layout.Single : t.Frame;
                    if (t.Slot == w.Slot) Preview = frame;
                    else targets[t.Slot] = frame;
                }
            }
        }
        MoveSiblings(g, targets);
    }
    internal void EndDrag(Point point)
    {
        if (drag is not { } g) return;
        Preview = null; drag = null;
        var w = g.Window;
        bool valid = Valid(g);
        Observe();
        if (valid && Valid(g) && g.Classify(w.Frame, point) != "")
        {
            if (w.Floating && !w.Pinned && !w.Scratch)
            {
                int index = Array.FindIndex(Screens, s => s.Bounds.Rect.Contains(w.Frame.Center));
                if (index >= 0 && Active(index).Key != w.Desk)
                {
                    var dest = Active(index); Move(w, dest, false); Activate(dest); requested = w;
                    w.Target = null; w.FloatFrame = w.Frame;
                }
            }
            else if (ResolveDrop(g, point, w.Frame, true) is { } plan)
            {
                var (d, edit) = plan;
                if (d.Key != g.Desk) { Move(w, d, false); Activate(d); requested = w; }
                var other = Windows.FirstOrDefault(x => x.Slot == edit.Other && x.Desk == d.Key);
                LayoutFor(d, edit.Action, w, other, w.Frame);
            }
        }
        // Re-read sibling frames on release. Apply converges to the committed
        // tree even when the user returned to the start or the target closed.
        Apply(); Save(true);
    }
}
