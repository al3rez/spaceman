namespace Spaceman;

static partial class Verification
{
    static void VerifyPointerFollow(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        Point p = new(-800, 100);
        bool busy = false, allowed = true;
        int moves = 0;
        nint front = handles[0];
        var m = new Manager(new Store(Path.Combine(root, "follow")))
        {
            Testing = true,
            Displays = () => [main],
            Enumerate = () => handles.ToList(),
            Foreground = () => front,
            FocusWindow = h => { if (allowed) front = h; return allowed; },
            TestPointer = new(() => p, () => busy, to => { ++moves; p = to; return true; })
        };
        m.Start(); m.Tick(true);
        m.Command(["focus", "next"], true);
        check(moves == 0, "default pointer setting leaves keyboard focus alone");
        m.Config = m.Config with { Mouse = "window" };
        m.Command(["switch-target", "1", "--slot", m.Windows[0].Slot.ToString()]);
        m.Command(["switch", "2"]); m.Command(["switch", "1"]); m.Tick(true);
        check(moves == 0, "HUD icon and workspace clicks and passive observation never recenter the cursor");
        busy = true;
        m.Command(["focus", "next"], true);
        busy = false;
        allowed = false;
        m.Command(["focus", "next"], true);
        allowed = true;
        check(moves == 0, "a held button or refused focus prevents pointer follow");
        m.Command(["focus", "next"], true);
        check(moves == 1 && p == Native.Frame(front).Center, "keyboard focus follows the accepted window frame");
        p.Offset(2, 2);
        m.Command(["switch-target", "1", "--window", ((uint)front).ToString()], true);
        check(moves == 1, "existing pointer position inside a focused tile is preserved");
        m.Config = m.Config with { Mouse = "display" };
        m.Command(["focus", "next"], true);
        check(moves == 1, "display mode leaves the cursor anywhere on the destination monitor");
        p = new(-800, 100);
        m.Command(["switch", "2"], true);
        check(moves == 2 && p == main.Area.Center, "keyboard switch centers the pointer on an empty destination display");
        p = new(-800, 100);
        m.Command(["back-and-forth"], true);
        check(moves == 3 && p == Native.Frame(front).Center, "returning from another display centers the accepted app");
        p = new(-800, 100);
        m.Command(["move", "3"], true);
        check(moves == 3, "sending to an inactive workspace never warps to a replacement tile");
        m.Command(["pause"]);
    }
}
