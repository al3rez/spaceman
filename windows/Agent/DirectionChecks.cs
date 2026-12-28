using System.Text.Json;

namespace Spaceman;

static partial class Verification
{
    static void VerifyDirections(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var middle = new Display("MIDDLE", new(1260, 30, 945, 650), new(1250, 0, 995, 720));
        var far = new Display("FAR", new(2260, 30, 960, 1050), new(2245, 0, 1000, 1140));
        var first = handles[0];
        var second = handles[1];
        nint front = first;
        var cursor = main.Area.Center;
        var original = handles.Select(Native.Frame).ToArray();
        var store = new Store(Path.Combine(root, "directions"));
        var m = new Manager(store)
        {
            Testing = true,
            Displays = () => [main, middle, far],
            Enumerate = () => [first, second],
            Foreground = () => front,
            FocusWindow = h => { front = h; return true; },
            TestPointer = new(() => cursor, () => false, p => { cursor = p; return true; })
        };
        m.Start(); m.Tick(true);
        m.Config = m.Config with { Mouse = "display" };
        void Go(string direction) => m.Command(["focus", direction], true);
        var home = m.Active(0); var empty = m.Active(1); var right = m.Active(2);
        var a = m.Windows.Single(w => w.H == first);
        var b = m.Windows.Single(w => w.H == second);
        front = second; m.Tick(true);
        m.Command(["move", right.Key]);
        front = first; m.Tick(true);
        var state = Core.Read<JsonElement>(m.Command(["debug"]));
        check(state.GetProperty("targetWorkspaces").GetProperty("right").GetString() == empty.Key &&
            state.GetProperty("targets").GetProperty("right").ValueKind == JsonValueKind.Null,
            "debug resolves an empty middle display without reporting a placeholder as a real HWND");
        Go("right"); m.Tick(true);
        check(m.Current == empty && m.Focused == null && front == first && cursor == middle.Area.Center &&
            m.Visible(a) && m.Visible(b), "directional focus stops on the empty middle display despite stale foreground and a tile beyond");
        Go("up");
        check(m.Current == empty && m.Focused == null, "an empty display at its outer edge keeps focus without wrapping");
        Go("right");
        check(m.Current == right && m.Focused == b && front == second && cursor == Native.Frame(second).Center,
            "a second directional command leaves the empty display for the next window");
        Go("left"); Go("left");
        check(m.Current == home && m.Focused == a && front == first, "directional return crosses the empty monitor in reverse order");
        m.Command(["move-direction", "right"], true);
        check(m.Current == empty && a.Desk == empty.Key && m.Focused == a && cursor == middle.Area.Center &&
            Native.Frame(first).Near(middle.Area), "a tile at the boundary moves onto an empty adjacent display and takes focus");
        m.Command(["float"]);
        Go("right");
        check(m.Current == right && m.Focused == b, "directional focus leaves a floating app for the adjacent tiled display");
        Go("left");
        check(m.Current == empty && m.Focused == a && a.Floating, "a floating app takes focus on a display with no tiles");
        m.Command(["float"]);
        m.Command(["fullscreen"]);
        try { m.Command(["move-direction", "right"]); throw new Exception("Fullscreen reorder accepted"); }
        catch (ArgumentException) { check(a.Desk == empty.Key && m.S.Get(a.Desk).Full, "fullscreen rejects tile reordering across displays"); }
        m.Command(["fullscreen"]);
        m.Command(["move", home.Key, "--follow"]);
        m.Command(["pause"]);
        check(handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(ok => ok),
            "cross-display navigation restores the original private window frames");

        var below = new Display("BELOW", new(30, 800, 1150, 690), new(0, 770, 1250, 770));
        var split = new Manager(new Store(Path.Combine(root, "local-direction")))
        {
            Testing = true,
            Displays = () => [main, below],
            Enumerate = () => [first, second],
            Foreground = () => front,
            FocusWindow = h => { front = h; return true; }
        };
        front = first; split.Start(); split.Tick(true);
        split.Command(["move-direction", "down"], true);
        check(split.Windows.All(w => w.Desk == split.Active(0).Key) && Native.Frame(first).Y > Native.Frame(second).Y,
            "a perpendicular move nests locally before crossing onto a lower display");
        split.Command(["move-direction", "down"], true);
        check(split.Focused?.H == first && split.Current == split.Active(1) && Native.Frame(first).Near(below.Area),
            "another move at the bottom of the new split reaches the lower display");
        split.Command(["pause"]);
    }
}
