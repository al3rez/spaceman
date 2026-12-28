namespace Spaceman;

static partial class Verification
{
    static void VerifyFocusLag(string root, List<nint> handles, Display display, Action<bool, string> check)
    {
        long now = 5000;
        nint raw = handles[0];
        List<nint> issued = [];
        bool granted = true;
        var present = handles.ToList();
        Manager Open(string name, Display[] screens)
        {
            var m = new Manager(new Store(Path.Combine(root, name)))
            {
                Testing = true,
                Displays = () => screens,
                Now = () => now,
                Enumerate = () => present.ToList(),
                Foreground = () => raw,
                FocusWindow = h => { issued.Add(h); return granted; }
            };
            m.Start(); m.Tick(true);
            issued.Clear();
            return m;
        }
        var original = handles.Select(Native.Frame).ToArray();
        var agent = Open("activation-lag", [display]);
        Window[] Tiles() => agent.LayoutFor(agent.Current).Tiles.Select(t => agent.Windows.Single(w => w.Slot == t.Slot)).ToArray();
        var tiles = Tiles();
        var a = tiles[0]; var b = tiles[1]; var c = tiles[2];
        void Send(params string[] keys)
        {
            // The worker refreshes observations before every control command.
            agent.Observe();
            agent.Command(keys, true);
        }
        void Report(nint h, int delay = 0)
        {
            raw = h; now += delay;
            agent.Tick(true);
        }
        void Pick(Window w) => Send("switch-target", w.Desk, "--slot", w.Slot.ToString());
        Report(a.H);
        var tree = Core.Encode(agent.S.Get("1").Tree!);
        Send("switch", "1"); now += 65; Send("switch", "1");
        check(issued.SequenceEqual([b.H, c.H]) && agent.Focused == c,
            "quick repeated workspace presses advance twice while Windows still reports the first tile");
        Report(b.H, 70);
        check(agent.Focused == c && c.Recent > b.Recent && agent.S.Get("1").Anchor == c.Slot,
            "a superseded focus notification cannot overwrite the accepted tile or focus history");
        Report(0, 100);
        check(agent.Focused == c, "a transient empty foreground report preserves the latest focus request");
        Report(a.H, 79);
        check(agent.Focused == c, "the requested tile takes precedence through 249 ms of activation lag");
        Report(a.H, 1);
        check(agent.Focused == a, "the native foreground wins again exactly 250 ms after the request");
        Send("focus", "next"); Report(c.H, 10);
        check(agent.Focused == c, "an unrelated newly focused window takes precedence immediately");
        Report(a.H, 10);
        check(agent.Focused == a, "settled requests do not mask a later real activation");
        Send("focus", "next"); Report(b.H); Report(a.H);
        check(agent.Focused == a, "a confirmed target ends the grace period without waiting for a timer");
        granted = false; Send("focus", "next");
        check(agent.Focused == a && agent.Error.Contains("declined"), "a declined native focus request cannot redirect the next command");
        granted = true;
        Send("focus", "next"); Report(a.H, 15); Send("focus", "recent"); Send("focus", "recent");
        check(issued.TakeLast(3).SequenceEqual([b.H, a.H, b.H]) && agent.Current.Name == "1",
            "last-used focus toggles between accepted windows even before activation catches up");
        Report(a.H, 260);
        foreach (bool full in new[] { false, true })
        {
            Pick(b); Report(a.H, 15);
            if (full) Send("fullscreen");
            Send("switch", "2"); Send("switch", "1");
            check(Core.Encode(agent.S.Get("1").Tree!) == tree && agent.S.Get("1").Full == full &&
                agent.Focused == b && handles.All(h => !Native.Away(h, [display])),
                $"a quick workspace return preserves the selected tile and split during focus lag with fullscreen {full}");
            if (full) Send("fullscreen");
            Report(a.H, 300);
        }
        Pick(b); Report(a.H, 15); Send("move", "2");
        check(a.Desk == "1" && b.Desk == "2" && Native.Outside(b.H, [display]) && agent.Focused != b,
            "a quick move acts on the selected window and never moves the stale foreground instead");
        Send("selected", b.Slot.ToString(), "move", "1"); Report(a.H, 300);
        // Explicit moves are reinsertions at the destination anchor in
        // Workspace::move_window_with. A workspace switch above retains the tree.
        check(Tiles().ToHashSet().SetEquals(tiles) && tiles.All(w => w.Desk == "1" &&
            !Native.Away(w.H, [display]) && w.Target is Box target && Native.Frame(w.H).Near(target)),
            "explicitly moving a tile back reinserts the same slot and lands all three windows at the new split");
        Pick(b); Report(a.H, 10);
        if (!Native.Park(b.H)) throw new Exception("Private activation minimize failed");
        Report(a.H, 10);
        check(agent.Focused == a && b.Minimized, "manually minimizing a pending target invalidates its request immediately");
        if (!Native.Restore(b.H)) throw new Exception("Private activation restore failed");
        Report(a.H, 10); Pick(b); present.Remove(b.H); Report(a.H, 10);
        check(agent.Focused == a && b.Suspended, "a suspended focus target cannot be used for a following command");
        present.Add(b.H); Report(a.H, 10);
        check(agent.Focused == a, "the stale request does not return when its old target reappears");
        agent.Command(["pause"]);

        var second = display with
        {
            Name = "LAG2",
            Area = display.Area with { X = display.Bounds.Width + display.Area.X },
            Bounds = display.Bounds with { X = display.Bounds.Width }
        };
        raw = handles[0]; present = handles.ToList();
        agent = Open("activation-displays", [display, second]);
        var others = Tiles();
        a = others[0]; b = others[1]; c = others[2];
        Report(a.H); Send("selected", c.Slot.ToString(), "move", "6");
        Report(c.H, 300);
        check(agent.Current.Name == "6", "the second display starts with an independently focused workspace");
        issued.Clear();
        Send("switch", "1"); Report(c.H, 40); Send("switch", "1");
        check(issued.SequenceEqual([a.H, b.H]) && agent.Current.Name == "1" && agent.Focused == b &&
            agent.S.Previous == "6", "returning across displays focuses first and cycles second despite delayed activation");
        Report(c.H, 20); Send("switch-target", "1");
        check(issued.Last() == b.H, "selecting the active workspace in the strip keeps the pending tile");
        Report(b.H, 20);
        check(Native.InputStamp() != null, "Windows provides a session input timestamp without a keyboard or mouse hook");
        uint input = 15;
        agent.TestInputStamp = () => input;
        Pick(a); Report(a.H);
        issued.Clear();
        Report(c.H, 400);
        check(agent.Current.Name == "1" && agent.Focused == a && issued.SequenceEqual([a.H]),
            "a delayed handoff to a sibling on a second display is corrected once when no input intervenes");
        Report(c.H, 100);
        check(issued.Count == 1 && agent.Focused == a, "the same delayed report cannot cause a refocus loop");
        Report(a.H, 10); Report(c.H, 100);
        check(agent.Current.Name == "6" && agent.Focused == c && issued.Count == 1,
            "a second activation of a reclaimed sibling is respected");
        Pick(a); Report(a.H); issued.Clear();
        Report(0, 300); Report(c.H, 180);
        check(agent.Current.Name == "1" && issued.SequenceEqual([a.H]), "a brief foreground gap does not defeat the bounded sibling correction");
        input++; Report(c.H, 30);
        check(agent.Current.Name == "6" && agent.Focused == c && issued.Count == 1,
            "a user choice during the correction itself wins before the correction has settled");
        Pick(b); Report(b.H); input++; issued.Clear(); Report(c.H, 80);
        check(agent.Current.Name == "6" && issued.Count == 0,
            "new input permits immediate selection of a sibling on a different display");
        Pick(a); Report(a.H); issued.Clear(); Report(c.H, 1500);
        check(agent.Current.Name == "6" && issued.Count == 0, "after 1.5 seconds an external sibling activation wins without intervention");
        Pick(b); Report(b.H); issued.Clear(); granted = false; Report(c.H, 450); granted = true;
        check(agent.Current.Name == "6" && issued.SequenceEqual([b.H]), "a declined sibling correction follows the actual foreground");
        Pick(b); Report(b.H);
        Send("switch", "3"); Report(b.H, 20);
        check(agent.Current.Name == "3" && agent.Focused == null, "an empty workspace remains selected through a stale focus report");
        agent.Command(["pause"]);
        check(agent.Saved.Count == 0 && handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(x => x),
            "focus-lag fixtures release their private windows with the original geometry");
    }
}
