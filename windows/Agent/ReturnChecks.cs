namespace Spaceman;

static partial class Verification
{
    static void VerifyReturn(string root, List<nint> handles, Display area, Form controller, Action<bool, string> check)
    {
        var p = new Store(Path.Combine(root, "landing"));
        Store.Atomic(p.Config, Store.Template.Replace("scratchpad = false", "scratchpad = true"));
        var pair = handles.Take(2).ToList();
        nint front = 0;
        var m = new Manager(p) { Testing = true, Displays = () => [area], Enumerate = () => pair.ToList(), Foreground = () => front };
        m.Start(); m.Tick(true);
        var first = m.Windows.MinBy(w => w.Frame.X)!; var second = m.Windows.Single(w => w != first);
        int width = first.Frame.Width;
        var h = first.H;
        m.Command(["switch", "2"]);
        try
        {
            controller.Invoke(() =>
            {
                var f = (Form)Control.FromHandle(h)!;
                int border = f.Width - Native.Frame(h).Width;
                f.MinimumSize = new Size(width + 5 + border, 100);
            });
            m.Command(["switch", "1"]);
            var a = Native.Frame(first.H); var b = Native.Frame(second.H);
            check(a.Width == width + 5 && a.Rect.Right == b.X && b.Rect.Right == area.Area.Rect.Right && !m.Warning.Contains("pending"),
                $"a five-pixel minimum learned on return immediately moves the adjacent tile ({a.Width} + {b.Width}, gap {b.X - a.Rect.Right})");
            m.Command(["switch", "2"]); m.Command(["switch", "1"]);
            check(Native.Frame(first.H).Near(a) && Native.Frame(second.H).Near(b), "the corrected split holds on the next workspace round trip");
        }
        finally { controller.Invoke(() => ((Form)Control.FromHandle(h)!).MinimumSize = Size.Empty); }
        front = first.H; m.Tick(true);
        m.Command(["scratchpad", "mark"]); m.Command(["scratchpad", "toggle"]);
        var card = Native.Frame(first.H);
        check(card.Width == area.Area.Width * 3 / 4 && card.Height == area.Area.Height * 3 / 4 &&
            Math.Abs(card.Center.X - area.Area.Center.X) <= 1 && Math.Abs(card.Center.Y - area.Area.Center.Y) <= 1,
            "first scratchpad summon uses the shared three-quarter centered frame");
        var moved = card with { X = card.X + 70, Y = card.Y + 40, Width = card.Width - 60 };
        Native.Place(h, moved); m.Tick(true); m.Command(["scratchpad", "toggle"]); m.Command(["scratchpad", "toggle"]);
        var again = Native.Frame(h);
        check(again.Width == moved.Width && Math.Abs(again.Center.X - area.Area.Center.X) <= 1, "scratchpad recenters the user-resized card");
        m.Command(["scratchpad", "toggle"]); m.Command(["pause"]);
        check(!first.Scratch && !Native.Away(h, m.Screens), "pause clears transient scratchpad membership and recovers hidden cards");
        m.Command(["resume"]);
        front = second.H; m.Tick(true); m.Command(["move", "2"]);
        front = first.H; m.Tick(true);
        m.Command(["fullscreen"]);
        Native.Park(first.H); front = second.H; m.Tick(true);
        check(m.Current.Key == "1" && m.S.Get("1").Full && Native.Away(second.H, m.Screens),
            "minimizing the last tile does not activate another parked same-process window");
        Native.Restore(first.H); front = first.H; m.Tick(true);
        check(m.S.Get("1").Full && Native.Frame(h).Near(area.Area), "fullscreen survives a temporary minimize");
        front = second.H; m.Tick(true);
        check(m.Current.Key == "2" && !Native.Away(second.H, m.Screens), "a later intentional activation still switches to the parked sibling");
        m.Command(["switch", "1"]); front = first.H; m.Tick(true); m.Command(["move", "2"]);
        check(!m.S.Get("1").Full, "moving the final tile clears the old fullscreen stack");
        m.Command(["pause"]);
    }
}
