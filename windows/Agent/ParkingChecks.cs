namespace Spaceman;

static partial class Verification
{
    static void VerifyParking(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var before = handles.Select(Native.Frame).ToArray();
        long now = 20000;
        nint front = 0;
        Manager Open(string name)
        {
            var m = new Manager(new Store(Path.Combine(root, name)))
            {
                Testing = true,
                Now = () => now,
                Foreground = () => front,
                FocusWindow = _ => true,
                Enumerate = () => handles.ToList(),
                Displays = () => [main]
            };
            m.Start(); m.Tick(true);
            return m;
        }
        void Put(nint h, Box target)
        {
            if (!Native.Place(h, target) || !Native.Frame(h).Near(target))
                throw new InvalidOperationException("Could not position the private parking fixture");
        }
        void Reset(Manager m)
        {
            if (!m.S.Paused) m.Command(["pause"]);
            front = 0;
            for (int i = 0; i < handles.Count; i++) Put(handles[i], before[i]);
        }
        var drift = new Box(132, 146, 544, 372);
        var agent = Open("park-self-moving");
        var tile = agent.Windows[0];
        var slot = tile.Slot;
        void Aside() => agent.Command(["selected", tile.Slot.ToString(), "move", "2"]);
        void Undo() { now += 2100; Put(tile.H, drift); agent.Tick(true); }
        bool Away(Window w) => Native.Outside(w.H, agent.Screens) && !Native.IsIconic(w.H);
        Aside();
        var original = agent.Saved[tile.Handle];
        Undo();
        check(Away(tile) && tile.Desk == "2" && agent.Saved[tile.Handle] == original,
            "a background app moving on screen is parked again without minimizing or changing its recovery frame");
        Undo(); Undo();
        check(Away(tile) && !tile.Exempt && tile.Desk == "2", "the initial move does not consume one of three successful re-parks");
        using (File.Open(agent.Store.Recovery, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Undo();
            check(tile.Desk == "2" && !tile.Exempt && agent.Saved[tile.Handle] == original && Native.Frame(tile.H).Near(drift),
                "an unavailable recovery ledger prevents premature reassignment or another native move");
        }
        agent.Tick(true);
        check(tile.Slot == slot && tile.Desk == "1" && agent.Visible(tile) && !tile.Exempt &&
            agent.Saved[tile.Handle].Frame.Near(drift) && !agent.Saved[tile.Handle].Parked && Native.Frame(tile.H).Near(tile.Target!.Value),
            "a window undoing three confirmed re-parks rejoins the visible layout with its slot and a fresh recovery position");
        Aside();
        for (int i = 0; i < 4; i++) Undo();
        check(tile.Desk == "1" && tile.Exempt && agent.Command(["debug"]).Contains("\"parking_exempt\":[{"),
            "a second persistent return within five minutes exempts this physical window for the session");
        var held = Native.Frame(tile.H);
        agent.Command(["switch", "3"]); front = tile.H; agent.Tick(true);
        check(tile.Desk == "1" && agent.Current.Name == "3" && agent.Visible(tile) && Native.Frame(tile.H).Near(held) &&
            !agent.Saved[tile.Handle].Parked && agent.Windows.Skip(1).All(Away),
            "an exempt window remains visible without changing workspace, position or the parking of its neighbors");
        agent.Command(["switch", "1"]); agent.Command(["switch", "3"]);
        check(tile.Exempt && !Native.Away(tile.H, agent.Screens), "visiting the home workspace does not revoke the session exemption");
        agent.Command(["pause"]);
        check(Native.Frame(tile.H).Near(drift) && agent.Saved.Count == 0, "pause restores the last accepted on-screen position");
        Reset(agent);

        agent = Open("park-settling");
        tile = agent.Windows[0];
        var source = Native.Frame(tile.H);
        Aside(); Put(tile.H, source); now += 1999; agent.Tick(true);
        check(Native.Frame(tile.H).Near(source) && tile.Parking.Reparks == 0,
            "a stale pre-switch position does not trigger another move within the two-second grace period");
        now++; agent.Tick(true);
        check(Away(tile) && tile.Parking.Reparks == 1, "the same frame is re-parked once settling ends");
        now += 2000; agent.Tick(true);
        check(Away(tile) && tile.Parking.Reparks == 0, "a confirmed off-screen position clears the consecutive return count");
        agent.Command(["switch", "2"]); agent.Command(["switch", "1"]);
        Put(tile.H, drift with { X = source.X + 130 }); agent.Tick(true);
        check(Away(tile) && tile.Parking.Reparks == 1, "movement away from the initial position can be corrected before settling ends");
        Put(tile.H, drift); agent.Tick(true);
        check(!Away(tile) && tile.Parking.Reparks == 1, "a second move waits for the preceding re-park to settle");
        agent.Displays = () => [main with { Area = main.Area with { Height = main.Area.Height - 40 } }];
        agent.Map(agent.Displays()); front = tile.H; agent.Tick(true);
        check(Away(tile) && agent.Current.Name == "1" && tile.Parking.Reparks == 0,
            "a display change resets parking retries and does not treat a visible parked frame as user activation");
        Reset(agent);

        agent = Open("park-bulk");
        tile = agent.Windows[0];
        var other = agent.Windows[1];
        Aside(); agent.Command(["selected", other.Slot.ToString(), "move", "2"]);
        for (int i = 0; i < 6; i++)
        {
            Put(other.H, drift with { Y = 180 });
            Undo();
        }
        check(Away(tile) && Away(other) && !tile.Exempt && !other.Exempt && tile.Desk == "2" && other.Desk == "2",
            "a bulk return of two windows from one app never counts toward exemption or forces either window to minimize");
        Reset(agent);

        agent = Open("park-focus");
        tile = agent.Windows[0];
        Aside(); now += 2100; Put(tile.H, drift); front = tile.H;
        agent.Tick(true);
        check(agent.Current.Key == "1" && tile.Desk == "1" && agent.Focused == tile && !tile.Exempt,
            "a focused window that actually returned on screen joins the visible workspace instead of switching away");
        front = 0; Aside(); agent.Tick(true); front = tile.H; agent.Tick(true);
        check(agent.Current.Key == "2" && !Native.Away(tile.H, agent.Screens),
            "taskbar focus on a still-parked window continues to select its home workspace");
        Reset(agent);

        Put(handles[0], drift with { X = main.Bounds.Rect.Right + 300 });
        var hidden = Native.Frame(handles[0]);
        agent = Open("park-unowned");
        agent.Command(["switch", "2"]); agent.Tick(true);
        check(agent.Windows.Count == 2 && !agent.Saved.ContainsKey((uint)handles[0]) && Native.Frame(handles[0]) == hidden,
            "an unrelated app-created off-screen window is never enrolled, moved or recorded");
        Put(handles[0], drift); agent.Tick(true);
        check(agent.Windows.Single(w => w.H == handles[0]).Desk == "2",
            "a previously off-screen window can join the current workspace when its app shows it");
        Reset(agent);
    }
}
