namespace Spaceman;

static partial class Verification
{
    // #1031. Change real windows after Reveal but before their final placement.
    // Record focus requests without directing input to a different desktop.
    static void VerifySwitchLanding(string root, Display display, Form controller, Action<bool, string> check)
    {
        List<nint> handles = [], focused = [];
        nint front = 0;
        nint New()
        {
            var h = (nint)controller.Invoke(() =>
            {
                var f = new Form
                {
                    Text = "Landing",
                    Bounds = new Rectangle(72, 82, 500, 320),
                    StartPosition = FormStartPosition.Manual,
                    ShowInTaskbar = false
                };
                f.Show(); return f.Handle;
            })!;
            handles.Add(h); return h;
        }
        void Destroy(nint h)
        {
            controller.Invoke(() => Control.FromHandle(h)?.Dispose());
            handles.Remove(h);
        }
        Manager Setup(string name)
        {
            front = 0;
            var m = new Manager(new Store(Path.Combine(root, name)))
            {
                Testing = true,
                Displays = () => [display],
                Foreground = () => front,
                Enumerate = () => handles.Where(Native.IsWindowVisible).ToList(),
                FocusWindow = h => { focused.Add(h); front = h; return true; }
            };
            m.Start(); m.Tick(true); return m;
        }
        void Clear() { foreach (var h in handles.ToArray()) Destroy(h); }
        try
        {
            var away = New(); var healthy = New(); var lost = New();
            var m = Setup("landing-replace");
            Window Find(nint h) => m.Windows.Single(w => w.H == h);
            m.Command(["selected", Find(away).Slot.ToString(), "move", "2"]);
            front = lost; m.Tick(true); m.Command(["resize", "shrink"]);
            var old = Find(lost);
            var slot = old.Slot;
            var a = Native.Frame(healthy); var b = Native.Frame(lost);
            var tree = Core.Encode(m.S.Get("1").Tree!);
            var watched = m.Command(["snapshot"]);
            m.Command(["switch", "2"]); focused.Clear();
            bool priorStillVisible = false;
            m.TestAfterReveal = w =>
            {
                if (w != old) return;
                priorStillVisible = !Native.Away(away, m.Screens);
                Destroy(lost);
            };
            m.Command(["switch", "1"]); m.TestAfterReveal = null;
            check(priorStillVisible && m.Current.Key == "1" && Native.Away(away, m.Screens) && m.Saved[(uint)away].Parked,
                "a tile closing after reveal commits its switch only after a second tile lands");
            check(focused.SequenceEqual([healthy]) && !m.Saved[(uint)healthy].Parked && Native.Frame(healthy).Near(a),
                "the surviving tile receives focus once and stays in its original split");
            check(old.Suspended && m.Windows.Contains(old) && old.Slot == slot && Core.Encode(m.S.Get("1").Tree!) == tree,
                "a disappeared tile retains its logical slot and split while awaiting a replacement tab");
            var replacement = New();
            if (!Native.Place(replacement, b)) throw new Exception("Cannot place replacement");
            front = replacement; m.Tick(true);
            check(Find(replacement).Slot == slot && !m.Saved.ContainsKey((uint)lost) && Native.Frame(healthy).Near(a)
                && Native.Frame(replacement).Near(b) && Core.Encode(m.S.Get("1").Tree!) == tree,
                "a focused same-process replacement rebinds without shifting its neighbor or restoring a dead handle");
            var rebound = m.Command(["snapshot"]);
            var steps = ProbeCli(m.Store, ["watch-window", ((uint)lost).ToString(), "2"], 2, (args, i) =>
            {
                if (args is not ["snapshot"]) throw new Exception("A dry run attempted a native change");
                return i == 0 ? watched : rebound;
            }).GetProperty("steps");
            uint Observed(int n) => steps[n].GetProperty("observation").GetProperty("applications")[0]
                .GetProperty("windows").EnumerateArray().Single().GetProperty("id").GetProperty("window_id").GetUInt32();
            check(lost != replacement && Observed(0) == (uint)lost && Observed(1) == (uint)replacement,
                "packaged watch-window follows an actual handle replacement across the switch without selecting its sibling");
            m.Command(["switch", "2"]); m.Command(["switch", "1"]);
            check(Native.Frame(healthy).Near(a) && Native.Frame(replacement).Near(b) && Find(replacement).Slot == slot,
                "the replacement and its neighbor survive the next switch without reordering");
            m.Command(["pause"]); check(m.Saved.Count == 0, "replacement recovery releases all records");
            Clear();

            // Upstream #706, #718 and #763. The shell can report a new HWND
            // and its placement well before it reports foreground ownership.
            lost = New(); healthy = New();
            var lag = new Store(Path.Combine(root, "landing-lag"));
            Store.Atomic(lag.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='route'\nworkspace=6\nwindows='all'\n");
            m = Setup("landing-lag");
            long clock = Environment.TickCount64;
            m.Now = () => clock;
            foreach (var tile in m.Windows.ToArray()) m.Command(["selected", tile.Slot.ToString(), "move", "1"]);
            front = lost; m.Tick(true); m.Command(["resize", "shrink"]);
            old = Find(lost); a = Native.Frame(healthy); b = Native.Frame(lost);
            tree = Core.Encode(m.S.Get("1").Tree!);
            var beforeRecovery = m.Saved[old.Handle];
            Destroy(lost); front = 0; focused.Clear();
            replacement = New();
            if (!Native.Place(replacement, b)) throw new Exception("Cannot place a lagging replacement");
            for (int i = 0; i < 12; i++) m.Tick(true);
            clock += 999; m.Tick(true);
            check(m.Windows.Contains(old) && old.Suspended && m.Windows.Count == 2 &&
                Native.Frame(healthy).Near(a) && Native.Frame(replacement).Near(b),
                "rapid observations cannot expire the one-second native tab handoff or reroute its candidate");
            clock++; m.Tick(true);
            check(Find(replacement) == old && old.Desk == "1" && !old.Suspended && focused.Count == 0 &&
                m.Saved[old.Handle] == (beforeRecovery with { Handle = (uint)replacement }) &&
                Core.Encode(m.S.Get("1").Tree!) == tree && m.S.Get("1").Anchor == old.Slot,
                "even with lagging focus a sole replacement retains its manually moved slot, weight, recovery and focus intent");
            lost = replacement;
            replacement = New(); Native.Place(replacement, b); front = replacement;
            m.Tick(true);
            check(m.Windows.Count == 2 && !Native.Away(replacement, m.Screens) && Native.Frame(healthy).Near(a),
                "a route-all rule waits while the old window and its possible replacement overlap");
            Destroy(lost); m.Tick(true);
            check(Find(replacement) == old && old.Desk == "1" && Core.Encode(m.S.Get("1").Tree!) == tree,
                "a focused overlap takes the original slot as soon as the outgoing handle disappears");
            var sibling = New(); Native.Place(sibling, b); front = sibling;
            m.Tick(true); clock += 1000; m.Tick(true);
            check(Find(sibling).Desk == "6" && Find(sibling).Slot != old.Slot && Native.Away(sibling, m.Screens) &&
                old.Desk == "1" && Native.Frame(replacement).Near(b), "a surviving sibling at the same frame still follows its own route after settling");
            m.Command(["pause"]); Clear();

            lost = New(); healthy = New();
            m = Setup("landing-parked-replace");
            front = lost; m.Tick(true); m.Command(["resize", "shrink"]);
            old = Find(lost); a = Native.Frame(healthy); b = Native.Frame(lost);
            tree = Core.Encode(m.S.Get("1").Tree!);
            m.Command(["switch", "2"]); front = 0; focused.Clear();
            var parked = Native.Frame(lost);
            beforeRecovery = m.Saved[old.Handle];
            Destroy(lost); m.Tick(true);
            replacement = New();
            if (!Native.Place(replacement, parked)) throw new Exception("Cannot place an offscreen replacement");
            using (File.Open(m.Store.Recovery, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                m.Tick(true);
                check(old.H == lost && old.Suspended && m.Saved.ContainsKey((uint)lost) &&
                    !m.Saved.ContainsKey((uint)replacement) && Native.Outside(replacement, m.Screens),
                    "a blocked recovery write delays adoption of the parked replacement without revealing it");
            }
            m.Tick(true);
            var transferred = beforeRecovery with { Handle = (uint)replacement };
            check(Find(replacement) == old && !old.Suspended && old.Desk == "1" && m.Current.Key == "2" &&
                m.Saved[old.Handle] == transferred && m.Store.ReadRecovery().Contains(transferred) &&
                !m.Saved.ContainsKey((uint)lost) && Native.Outside(replacement, m.Screens) && focused.Count == 0,
                "a unique replacement at a witnessed parking position keeps the original recovery entry and stays off screen");
            m.Command(["switch", "1"]);
            check(m.Focused == old && Native.Frame(healthy).Near(a) && Native.Frame(replacement).Near(b) &&
                Core.Encode(m.S.Get("1").Tree!) == tree && !m.Saved[old.Handle].Parked,
                "the first switch restores the offscreen replacement in the same weighted split and slot");
            m.Command(["switch", "2"]); front = 0;
            nint RecreateParked(nint prior)
            {
                var position = Native.Frame(prior);
                Destroy(prior);
                var h = New();
                if (!Native.Place(h, position)) throw new Exception("Cannot place a replacement before a command");
                return h;
            }
            replacement = RecreateParked(replacement);
            // The worker observes immediately before a shortcut or strip click.
            m.Observe(); m.Command(["switch-target", "1", "--slot", old.Slot.ToString()]);
            check(old.H == replacement && m.Focused == old && Native.Frame(replacement).Near(b) && Native.Frame(healthy).Near(a),
                "a strip click before the next poll selects a freshly recreated parked tile by its original slot");
            m.Command(["switch", "2"]); front = 0;
            replacement = RecreateParked(replacement);
            m.Command(["restart"]);
            var session = Core.Read<State>(File.ReadAllText(m.Store.Session));
            check(Native.Frame(replacement).Near(beforeRecovery.Frame) && m.Saved.Count == 0 && !session.Paused &&
                session.Windows.Single(w => w.Slot == old.Slot).H == replacement,
                "restart between scans restores the new handle and keeps the saved running state and slot");
            m = Setup("landing-parked-replace");
            check(m.Current.Key == "2" && Find(replacement).Slot == old.Slot && Native.Outside(replacement, m.Screens),
                "restart resumes the same offscreen group after a last-moment binding change");
            replacement = RecreateParked(replacement);
            clock = Environment.TickCount64;
            m.Now = () => clock;
            using (File.Open(m.Store.Recovery, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                m.Command(["pause"]);
                check(m.Saved.Count > 0 && Native.Outside(replacement, m.Screens),
                    "pause retains ownership of a parked successor while the recovery file is locked");
            }
            clock += 1000; m.Tick(true);
            check(Native.Frame(replacement).Near(beforeRecovery.Frame) && m.Saved.Count == 0,
                "pause retries and recovers the replacement to the original on-screen frame, never its parking position");
            Clear();

            lost = New(); healthy = New();
            m = Setup("landing-ambiguous");
            old = Find(lost); b = Native.Frame(lost);
            Destroy(lost);
            var left = New(); var right = New();
            Native.Place(left, b); Native.Place(right, b);
            front = left; m.Tick(true);
            check(old.Suspended && old.H == lost && m.Windows.Count == 2 &&
                !m.Saved.ContainsKey((uint)left) && !m.Saved.ContainsKey((uint)right),
                "focus does not break a tie between two replacement candidates at the same tile");
            for (int i = 0; i < 4; i++) m.Tick(true);
            check(!m.Windows.Contains(old) && Find(left).Slot != old.Slot && Find(right).Slot != old.Slot &&
                Find(left).Slot != Find(right).Slot && m.Windows.Count == 3,
                "unresolved replacements become separate windows without inheriting the retired slot");
            m.Command(["pause"]); Clear();

            away = New(); lost = New();
            m = Setup("landing-last");
            m.Command(["selected", Find(lost).Slot.ToString(), "move", "2"]);
            m.Command(["switch", "3"]); m.Command(["switch", "1"]); focused.Clear();
            string selection() => Core.Encode(new { m.S.Current, m.S.Previous, m.S.Active, m.S.PreviousByDisplay });
            var before = selection();
            var prior = Native.Frame(away);
            m.TestAfterReveal = w => { if (w.H == lost) Destroy(lost); };
            bool cancelled = false;
            try { m.Command(["switch-target", "2", "--window", ((uint)lost).ToString()]); }
            catch (ArgumentException e) { cancelled = e.Message.Contains("disappeared"); }
            m.TestAfterReveal = null;
            check(cancelled && before == selection() && focused.Count == 0 && Native.Frame(away).Near(prior) && !m.Saved[(uint)away].Parked,
                "losing the only destination tile preserves the previous workspace, focus and per-display history");
            for (int i = 0; i < 5; i++) m.Tick(true);
            check(!m.Saved.ContainsKey((uint)lost) && m.Windows.All(w => w.H != lost), "an unmatched closed tile retires after the replacement grace period");
            m.Command(["back-and-forth"]);
            check(m.Current.Key == "3" && Native.Away(away, m.Screens), "an intentionally empty desk stays reachable through the unchanged history");
            m.Command(["pause"]); Clear();

            away = New(); lost = New();
            m = Setup("landing-hide");
            m.Command(["selected", Find(lost).Slot.ToString(), "move", "2"]);
            m.TestAfterReveal = w => { if (w.H == lost) controller.Invoke(() => Control.FromHandle(lost)!.Hide()); };
            try { m.Command(["switch", "2"]); } catch (ArgumentException e) when (e.Message.Contains("disappeared")) { }
            m.TestAfterReveal = null;
            m.Tick(true); m.Tick(true);
            check(m.Current.Key == "1" && !Native.IsWindowVisible(lost) && Find(lost).TrayHidden && Find(lost).Suspended &&
                m.Saved[(uint)lost].Parked && !Native.Away(away, m.Screens),
                "a hide during reveal is not forced open by a second placement or a later observation");
            controller.Invoke(() => Control.FromHandle(lost)!.Show());
            front = lost; m.Tick(true);
            check(m.Current.Key == "1" && Find(lost).Desk == "1" && !Native.Away(lost, m.Screens) &&
                !Find(lost).Suspended && !m.Saved[(uint)lost].Parked,
                "a self-hidden window reopened off screen rejoins the current desk on its first observation");
            m.Command(["pause"]); check(m.Saved.Count == 0, "the failed landing retains no orphaned recovery records");
            Clear();

            away = New(); lost = New();
            m = Setup("landing-minimize");
            m.Command(["selected", Find(lost).Slot.ToString(), "move", "2"]);
            m.TestAfterReveal = w =>
            {
                if (w.H == lost && !Native.Park(lost)) throw new Exception("Fixture minimize failed");
            };
            try { m.Command(["switch", "2"]); } catch (ArgumentException e) when (e.Message.Contains("disappeared")) { }
            m.TestAfterReveal = null;
            m.Tick(true); m.Tick(true);
            check(m.Current.Key == "1" && Native.IsIconic(lost) && Find(lost).Minimized && !m.Saved[(uint)lost].Parked,
                "a manual minimize during return stays minimized after subsequent observations");
            m.Command(["switch-target", "2", "--window", ((uint)lost).ToString()]);
            check(m.Current.Key == "2" && !Native.Away(lost, m.Screens) && !Find(lost).Minimized,
                "a deliberate selection brings the minimized tile back on screen in one switch");
            m.Command(["pause"]);
        }
        finally { Clear(); }
    }
}
