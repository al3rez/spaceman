namespace Spaceman;

static partial class Verification
{
    static void VerifyPointer(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var portrait = new Display("TEST2", new(1260, 48, 740, 1030), new(1250, 0, 760, 1110));
        var start = handles.Select(Native.Frame).ToArray();
        var p = new Store(Path.Combine(root, "pointer"));
        var m = new Manager(p) { Testing = true, Displays = () => [main, portrait], Enumerate = () => handles.ToList(), Foreground = () => 0 };
        m.Start(); m.Tick(true);
        var a = m.Windows.First(); var b = m.Windows[1]; var c = m.Windows[2];
        var g = new DragSession(a, main.Area.Center, false, m.Screens, []);
        DropEdit Hit(Display d, int x, int y, DragSession? from = null, Box? tile = null, bool cross = false)
        {
            var at = new Point(x, y); var session = from ?? g; session.Extend(at);
            return Manager.HitDrop(d, m.Config, session, at, [(b.Slot, tile ?? d.Area)], cross);
        }
        check(Hit(main, 600, 33).Action == "nest up" && Hit(main, 600, 717).Action == "nest down",
            "landscape top and bottom nest into a tile instead of docking a full row");
        check(Hit(portrait, 1600, 2).Action == "dock up" && Hit(portrait, 1600, 1100).Action == "dock down" &&
            Hit(portrait, 1264, 5).Action == "dock left" && Hit(portrait, 1990, 1096).Action == "dock right",
            "portrait row bands cover taskbar strips with corners reserved for columns");
        var edge = new DragSession(a, new(1265, 190), false, m.Screens, []);
        check(!Hit(portrait, 1265, 4, edge).Action.StartsWith("dock") && !Hit(portrait, 1269, 300, edge).Action.StartsWith("dock"),
            "a path wholly inside the starting side and its corner never arms docking");
        edge.Extend(new(1600, 240));
        check(Hit(portrait, 1269, 300, edge).Action == "dock left", "leaving and reentering the same edge arms a column");
        check(Hit(main, 90, 420).Action == "dock left" && Hit(main, 94, 420).Action == "nest left" &&
            Hit(main, 320, 150, tile: new(300, 144, 400, 400)).Action == "nest up" &&
            Hit(main, 400, 315, tile: new(300, 144, 400, 400)).Action == "nest left",
            "drop uses shared 64-pixel bands and the closest quarter-edge on each tile");
        check(Hit(main, 500, 300, cross: true).Action == "nest right" && Hit(portrait, 1600, 430, cross: true).Action == "nest down",
            "center drops across displays use the destination tile aspect ratio");
        var carried = g.Start with { X = g.Start.X + 80, Width = g.Start.Width + 35 };
        check(g.Classify(carried, new(g.Press.X + 82, g.Press.Y)) == "move" &&
            g.Classify(carried with { X = g.Start.X }, new(g.Press.X + 35, g.Press.Y)) == "resize" &&
            g.Classify(g.Start with { X = g.Start.X + 4 }, g.Press) == "", "movement, app resizing while carried, and border resizing are distinct");
        bool Wait(Func<bool> ready)
        {
            for (int i = 0; i < 40; i++) { if (ready()) return true; Thread.Sleep(8); }
            return ready();
        }
        void Carry(Window w, Point to)
        {
            var press = w.Frame.Center;
            m.NativeDrag(new(w.H, press, true, true));
            var next = w.Frame with { X = w.Frame.X + to.X - press.X, Y = w.Frame.Y + to.Y - press.Y };
            if (!Native.Place(w.H, next)) throw new InvalidOperationException("Fixture carry failed");
            m.PreviewDrag(to);
        }
        void Release(Window w, Point to) => m.NativeDrag(new(w.H, to, false, false));
        Box[] Frames() => handles.Select(Native.Frame).ToArray();
        bool Same(Box[] boxes) => Frames().Select((f, i) => f.Near(boxes[i])).All(x => x);
        string Tree(string key) => Core.Encode(m.S.Get(key).Tree!);
        var saved = Tree("1"); var original = Frames(); var disk = File.ReadAllText(p.Session);
        m.BeginDrag(a.H, a.Frame.Center); m.PreviewDrag(b.Frame.Center);
        check(m.Preview == null && Same(original), "pointer motion inside a stationary app produces no drag preview");
        m.CancelDrag();
        var swap = b.Frame.Center;
        Carry(a, swap);
        check(m.Preview is { } outline && outline.Near(original[1]) && Wait(() => Native.Frame(b.H).Near(original[0])),
            "swap preview outlines the new slot and slides the sibling aside");
        check(Tree("1") == saved && File.ReadAllText(p.Session) == disk && p.ReadRecovery().Any(r => r.Handle == b.Handle),
            "preview geometry is reversible and protected by durable recovery without editing the split");
        m.CancelDrag(); m.Tick(true);
        check(Wait(() => Same(original)) && m.Preview == null && Tree("1") == saved, "aborting a drag restores all native frames and the original tree");
        Carry(a, swap); Release(a, swap);
        check(Native.Frame(a.H).Near(original[1]) && Native.Frame(b.H).Near(original[0]) && Tree("1") != saved,
            "swap release commits the displayed destination despite the preview moving its neighbor");
        var other = b.Frame;
        var nest = new Point(other.Center.X, other.Y + 12);
        Carry(a, nest);
        var split = m.Preview;
        Release(a, nest);
        check(split.HasValue && Native.Frame(a.H).Near(split.Value) && a.Frame.Y < b.Frame.Y && a.Frame.Width == b.Frame.Width,
            "quarter-edge split drops onto the exact preview rectangle");
        var dock = new Point(main.Area.Rect.Right - 4, main.Area.Center.Y);
        Carry(a, dock);
        var column = m.Preview;
        Release(a, dock);
        check(column.HasValue && Native.Frame(a.H).Near(column.Value) && a.Frame.Height == main.Area.Height &&
            a.Frame.Rect.Right == main.Area.Rect.Right, "column docking produces a full-height half of the work area");
        var prior = a.Frame;
        var seam = new Point(prior.X, prior.Center.Y);
        m.BeginDrag(a.H, seam);
        var resized = prior with { X = prior.X - 48, Width = prior.Width + 48 };
        Native.Place(a.H, resized); var finish = new Point(seam.X - 48, seam.Y);
        m.PreviewDrag(finish); var size = m.Preview; Release(a, finish);
        check(size.HasValue && Native.Frame(a.H).Near(size.Value) && a.Frame.Width > prior.Width,
            "border resize changes split weights and matches its live preview");
        var before = Tree("1");
        Carry(a, b.Frame.Center); m.Command(["layout"]); var edited = Tree("1");
        Release(a, b.Frame.Center); m.Tick(true);
        check(edited != before && Tree("1") == edited && !m.Dragging, "a keyboard edit supersedes a pending pointer release");
        m.Command(["selected", c.Slot.ToString(), "move", "6"]);
        var sourceTree = Tree("1"); var destTree = Tree("6"); var both = Frames();
        var row = new Point(portrait.Area.Center.X, portrait.Area.Y + 5);
        Carry(a, row);
        check(m.Preview is { } r && r.Width == portrait.Area.Width && r.Height == portrait.Area.Height / 2 &&
            Wait(() => Native.Frame(b.H).Near(main.Area) && Native.Frame(c.H).Y == r.Rect.Bottom),
            "cross-display row preview reflows both source and destination");
        m.CancelDrag(); m.Tick(true);
        check(Wait(() => Same(both)) && sourceTree == Tree("1") && destTree == Tree("6"), "cancel restores both simulated displays without changing their layouts");
        Carry(a, row); var landing = m.Preview; Release(a, row);
        check(a.Desk == "6" && landing.HasValue && Native.Frame(a.H).Near(landing.Value) && Native.Frame(b.H).Near(main.Area)
            && c.Frame.Y == a.Frame.Rect.Bottom, "cross-display drop keeps the exact preview and focuses the destination workspace");
        m.Command(["fullscreen"]);
        var stack = Tree("6"); Carry(a, new(portrait.Area.Center.X + 80, portrait.Area.Center.Y + 60)); Release(a, row);
        check(m.S.Get("6").Full && Tree("6") == stack && a.Frame.Near(portrait.Area), "same-display fullscreen movement restores the fullscreen frame");
        m.Command(["fullscreen"]);
        m.Command(["selected", a.Slot.ToString(), "float"]);
        var placed = a.Frame with { X = 160, Y = 205 }; m.BeginDrag(a.H, a.Frame.Center); Native.Place(a.H, placed);
        Release(a, placed.Center);
        check(a.Floating && a.Desk == "1" && Native.Frame(a.H).Near(placed), "a floating card follows its center to a different display at the dropped coordinates");
        m.Command(["pause"]);
        check(Same(start) && m.Saved.Count == 0, "all drag fixtures recover original native positions on pause");
    }
}
