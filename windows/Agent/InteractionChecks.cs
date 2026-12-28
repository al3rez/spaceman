namespace Spaceman;

static partial class Verification
{
    static void VerifyHover(View sample, Action<bool, string> check)
    {
        var tracker = new HoverFocus();
        int revision = 0;
        uint Step(int t, int x, uint id = 1, bool held = false, int fg = 99) => tracker.Sample(t, new Point(x, 20), id, fg, revision, held);
        check(Step(0, 10) == 0 && Step(300, 10) == 0, "no hover focus on startup without pointer motion");
        check(Step(310, 20) == 0 && Step(405, 45, 2) == 0 && Step(554, 45, 2) == 0 && Step(555, 45, 2) == 2 && Step(780, 45, 2) == 0,
            "hover waits 150 ms, picks the latest tile and fires only once");
        Step(800, 90); Step(849, 90, held: true);
        check(Step(1200, 90) == 0, "pointer buttons and open menus cancel focus until movement");
        Step(1300, 100); revision++;
        check(Step(1550, 100) == 0 && Step(1600, 100) == 0, "a keyboard change or pointer warp cancels stale focus");
        Step(1700, 101);
        check(Step(1860, 101, fg: 100) == 0, "foreground changes invalidate a pending hover");
        var w = sample.Windows[0] with { Handle = 10 };
        var view = sample with { Windows = [w, w with { Handle = 11, Floating = true }, w with { Handle = 12, Scratch = true }, w with { Handle = 13, Visible = false }] };
        check(HoverFocus.Tile(view, 10, 99) == w.Slot && new[] { 11, 12, 13, 14 }.All(h => HoverFocus.Tile(view, h, 99) == 0) &&
              HoverFocus.Tile(view, 10, 10) == 0, "hover excludes floats, scratchpad, other apps and inactive tiles");
    }
    static void VerifyDisplays(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var second = new Display("TEST2", new(1260, 30, 955, 642), new(1250, 0, 990, 720));
        var left = new Display("TEST3", new(-1000, 0, 990, 680), new(-1010, 0, 1010, 720));
        Display[] attached = [main, second];
        var original = handles.Select(Native.Frame).ToArray();
        var profile = new Store(Path.Combine(root, "multi"));
        nint front = 0;
        var m = new Manager(profile) { Testing = true, Displays = () => attached, Enumerate = () => handles.ToList(), Foreground = () => front };
        m.Start(); m.Tick(true);
        var tile = m.Windows.First();
        tile.Recent = ++m.S.Stamp;
        m.Command(["move", "6"]);
        check(tile.Desk == "6" && Native.Frame(tile.H).Near(second.Area) &&
            m.Windows.Skip(1).All(w => main.Area.Rect.Contains(Native.Frame(w.H).Rect)),
            "native tiles span two simulated work areas with different dimensions");
        front = tile.H; m.Tick(true);
        m.Command(["switch", "3"]); m.Tick(true);
        check(m.Current.Name == "3" && m.Focused == null && !Native.IsIconic(tile.H),
            "empty workspace stays selected when foreground remains on the other display");
        front = 0;
        m.Command(["switch", "1"]); m.Command(["fullscreen"]); m.Command(["move-workspace", "next"]);
        check(m.Active(0).Name == "3" && m.Active(1).Name == "1" && Native.Away(tile.H, m.Screens) &&
            m.Windows.Skip(1).All(w => Native.Frame(w.H).Near(second.Area)),
            "moving a fullscreen workspace restores the previous source lane and parks displaced windows");
        try { m.Command(["balance"]); throw new Exception("fullscreen balance accepted"); }
        catch (ArgumentException) { check(m.S.Get("1").Full, "fullscreen rejects split resizing without changing its layout"); }
        m.Command(["fullscreen"]);
        attached = [main]; m.Tick(true);
        check(m.DeskOf("1").Display == 0 && m.DeskOf("6").Display == 0 && m.S.Monitors["1"] == second.Name,
            "disconnected workspaces fall back to primary without overwriting monitor preferences");
        attached = [main, second]; m.Tick(true);
        check(m.DeskOf("1").Display == 1 && m.Active(1).Name == "1" && m.Windows.Skip(1).All(w => second.Area.Rect.Contains(Native.Frame(w.H).Rect)),
            "reconnected monitor reclaims the workspace and native tile frames");
        Store.Atomic(profile.Config, Store.Template + "\n[[workspaces]]\nworkspace = 1\nlaunch = 'notepad.exe'\n");
        m.Tick(true);
        check(m.DeskOf("1").Display == 1 && m.S.Monitors["1"] == second.Name && m.DeskOf("1").Launch.SequenceEqual(["notepad.exe"]),
            "changing launch apps retains a manually moved workspace on its display");
        m.Command(["switch", "6"]);
        Store.Atomic(profile.Config, Store.Template.Replace("per_display_workspaces = false", "per_display_workspaces = true"));
        m.Tick(true);
        check(m.Active(1).Name == "6" && tile.Desk == m.Resolve("6", 1).Key && m.Windows.Skip(1).All(w => w.Desk == m.Resolve("1", 1).Key),
            "switching to independent pools retains each window on the same physical display");
        m.Command(["switch-target", "6", "--slot", tile.Slot.ToString()]);
        m.Command(["move-workspace", "prev"]);
        check(m.Active(0).Name == "6" && tile.Desk == m.Resolve("6", 0).Key && Native.Frame(tile.H).Near(main.Area),
            "per-display move transfers members to the matching numbered workspace");
        attached = [main]; m.Tick(true);
        check(m.Windows.All(w => m.DeskOf(w.Desk).Display == 0 && w.Desk.EndsWith("@TEST1")),
            "unplugging a display rehomes independent numbered windows on primary");
        m.Command(["pause"]);
        check(handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(same => same) && m.Saved.Count == 0,
            "original frames recover after display pool and topology changes");
        var travel = new Manager(new Store(Path.Combine(root, "display-order"))) { Testing = true, Displays = () => [main, second, left], Enumerate = () => [] };
        travel.Start(); travel.Command(["move-workspace", "next"]);
        check(travel.Current.Display == 1, "next follows spatial order to the right");
        travel.Command(["move-workspace", "next"]);
        check(travel.Current.Display == 2, "rightmost display wraps to leftmost on a three-display layout");
        travel.Command(["move-workspace", "next"]);
        check(travel.Current.Display == 0, "display cycling returns from the left display to primary");
        travel.Command(["move-workspace", "next"]);
        travel.Command(["use-saved-display", "1"]);
        check(travel.DeskOf("1").Display == 0 && !travel.S.Monitors.ContainsKey("1"),
            "returning to the saved display clears a manual workspace move");
    }
}
