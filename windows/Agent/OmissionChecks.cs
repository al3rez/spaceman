namespace Spaceman;

static partial class Verification
{
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowPos")]
    static extern bool SetFixtureOrder(nint h, nint after, int x, int y, int width, int height, uint flags);

    static void VerifyChromeOmission(string root, Display display, int fixturePid, nint a, nint b, Action<bool, string> check)
    {
        long now = 10000;
        var manager = new Manager(new Store(Path.Combine(root, "chrome-style")))
        {
            Testing = true,
            TestBrowserPid = fixturePid,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [display],
            Now = () => now,
            Enumerate = () => new[] { a, b }.Where(Native.TileableStyle).ToList()
        };
        void SetTop(bool top)
        {
            if (Native.Pid(a) != fixturePid || !SetFixtureOrder(a, top ? -1 : -2, 0, 0, 0, 0, 0x4213))
                throw new Exception("Private browser style request failed");
            for (int i = 0; i < 100; i++)
            {
                if (Native.TileableStyle(a) != top) return;
                Thread.Sleep(10);
            }
            throw new Exception("Private browser style did not settle");
        }
        manager.Start(); manager.Tick(true);
        var first = manager.Windows.Single(w => w.H == a);
        var slots = manager.Windows.ToDictionary(w => w.H, w => w.Slot);
        var left = Native.Frame(a); var right = Native.Frame(b);
        var tree = Core.Encode(manager.S.Get("1").Tree!);
        try
        {
            SetTop(true); manager.Tick(true); now += 1950; manager.Tick(true);
            check(first.Suspended && Native.Frame(b).Near(right) && Native.Frame(a).Near(left),
                "real Chrome temporarily going topmost leaves its sibling in its exact tile");
            now += 50; manager.Tick(true);
            var extended = Native.Frame(b);
            check(!extended.Near(right) && !manager.Saved.ContainsKey(first.Handle),
                "the Chrome sibling expands only after a continuous exclusion");
            SetTop(false); manager.Tick(true); now += 1999; manager.Tick(true);
            check(first.Floating && Native.Frame(b).Near(extended) && Native.Frame(a).Near(left),
                "a Chrome window returning to normal style waits in place without moving the surviving tile");
            now++; manager.Tick(true);
            check(!first.Floating && Native.Frame(a).Near(left) && Native.Frame(b).Near(right) &&
                manager.Windows.Count == 2 && manager.Windows.All(w => slots[w.H] == w.Slot && !Native.IsIconic(w.H)) &&
                Core.Encode(manager.S.Get("1").Tree!) == tree,
                "two real Chrome windows retain identical handles, slots, bounds and split after a topmost round trip");
        }
        finally
        {
            if (Native.Pid(a) == fixturePid && !Native.TileableStyle(a)) SetTop(false);
            manager.Command(["pause"]);
        }
    }

    static void VerifyOmissions(string root, List<nint> handles, Display display, Form controller, Action<bool, string> check)
    {
        long now = 1000;
        var initial = handles.Select(Native.Frame).ToArray();
        var h = handles[0];

        void Overlay(bool value)
        {
            controller.Invoke(() =>
            {
                var form = (Form)Control.FromHandle(h)!;
                form.TopMost = value;
                if (form.TopMost != value) throw new Exception("Could not change private form style");
            });
            if (Native.TileableStyle(h) == value || !Native.IsWindowVisible(h)) throw new Exception("Private overlay style failed");
        }
        Manager Open(string name, int count = 3)
        {
            var agent = new Manager(new Store(Path.Combine(root, name)))
            {
                Testing = true,
                Foreground = () => 0,
                FocusWindow = _ => true,
                Displays = () => [display],
                Now = () => now,
                Enumerate = () => handles.Take(count).Where(Native.TileableStyle).ToList()
            };
            agent.Start(); agent.Tick(true);
            return agent;
        }
        void Finish(Manager agent)
        {
            Overlay(false);
            agent.Command(["pause"]);
            for (int i = 0; i < handles.Count; i++)
                if (!Native.Place(handles[i], initial[i])) throw new InvalidOperationException("Could not reset private form");
        }
        var m = Open("omission");
        var w = m.Windows.Single(x => x.H == h);
        var tree = Core.Encode(m.S.Get("1").Tree!);
        var positions = handles.Select(Native.Frame).ToArray();
        var appBox = new Box(140, 118, 409, 301);
        void Out(long elapsed = 2000)
        {
            Overlay(true); m.Tick(true);
            now += elapsed; m.Tick(true);
        }
        void Back()
        {
            if (!Native.Place(h, appBox)) throw new Exception("Private overlay move failed");
            Overlay(false); m.Tick(true);
        }
        Out(1999);
        check(w.Suspended && handles.Select(Native.Frame).SequenceEqual(positions) && Core.Encode(m.S.Get("1").Tree!) == tree,
            "a visible window temporarily excluded from tiling keeps its neighbors in place for the full two-second grace period");
        Overlay(false); m.Tick(true);
        check(!w.Floating && !w.Suspended && Native.Frame(h).Near(positions[0]), "an early return cancels the exclusion without a temporary float");
        Out();
        check(w.Suspended && !m.Saved.ContainsKey(w.Handle) && !Native.Frame(handles[1]).Near(positions[1]) &&
            Native.Frame(h).Near(positions[0]), "a settled exclusion releases space and the stale restore position without moving the excluded app");
        var neighbor = Native.Frame(handles[1]);
        Back();
        check(w.Floating && !w.Suspended && Native.Frame(h).Near(appBox) && Native.Frame(handles[1]).Near(neighbor),
            "a previously excluded window floats where it appeared while a sibling holds a tile");
        check(!Core.Read<Window>(Core.Encode(w)).Floating, "an automatic waiting float cannot become a permanent manual float after restart");
        now += 1999; m.Tick(true);
        check(w.Floating && Native.Frame(h).Near(appBox), "the waiting window cannot split its sibling one millisecond early");
        Out(100); Back(); now += 1999; m.Tick(true);
        check(w.Floating && Native.Frame(handles[1]).Near(neighbor), "a second exclusion restarts the uninterrupted observation interval");
        now++; m.Tick(true);
        check(!w.Floating && handles.Select(Native.Frame).SequenceEqual(positions) && Core.Encode(m.S.Get("1").Tree!) == tree,
            "the exact three-tile tree and positions return after two continuous seconds");
        Out(); Back();
        m.Command(["selected", w.Slot.ToString(), "float"]); now += 2200; m.Tick(true);
        check(!w.Floating && Native.Frame(h).Near(positions[0]), "toggle float tiles a waiting window immediately");
        Out(); Back();
        m.Command(["selected", w.Slot.ToString(), "pin"]); now += 2200; m.Tick(true);
        check(w.Pinned && w.Floating && Core.Read<Window>(Core.Encode(w)).Floating, "pinning a waiting float supersedes automatic tiling");
        Out(); Back(); now += 2100; m.Tick(true);
        check(w.Pinned && w.Floating && Native.Frame(h).Near(appBox), "a pinned manual float retains its pin and new physical position after exclusion");
        Finish(m);

        m = Open("omission-move");
        w = m.Windows.Single(x => x.H == h);
        Out(); Back();
        m.Command(["selected", w.Slot.ToString(), "move", "2"]); now += 2200; m.Command(["switch", "2"]); m.Tick(true);
        check(w.Desk == "2" && w.Floating && Native.Frame(h).Near(appBox), "moving a waiting window keeps it floating by hand on the chosen workspace");
        Finish(m);

        m = Open("omission-only", 1);
        w = m.Windows.Single(x => x.H == h);
        Out(); Back();
        check(!w.Floating && Native.Frame(h).Near(display.Area), "a returning window with no sibling tile rejoins the layout immediately");
        Finish(m);

        m = Open("omission-rule");
        w = m.Windows.Single(x => x.H == h);
        Out(); Back();
        Store.Atomic(m.Store.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='tile'\n");
        m.Tick(true);
        check(!w.Floating && Native.Frame(h).Near(positions[0]), "a tile rule takes priority during the return interval");
        Out(); Back();
        check(!w.Floating && Native.Frame(h).Near(positions[0]), "an existing tile rule skips the waiting interval");
        Finish(m);
    }
}
