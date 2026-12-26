using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Spaceman;

static partial class Verification
{
    static void VerifySwitches(string root, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var present = handles.ToList();
        nint foreground = 0;
        var p = new Store(Path.Combine(root, "roundtrip"));
        var m = new Manager(p) { Testing = true, Displays = () => [spec], Enumerate = () => present.ToList(), Foreground = () => foreground };
        m.Start(); m.Tick(true);
        var a = m.Windows.First();
        foreground = a.H;
        m.Tick(true); m.Command(["resize", "shrink"]);
        var original = m.Windows.Select(w => (w.H, w.Slot, w.Frame)).ToArray();
        var tree = Core.Encode(m.S.Get("1").Tree!);
        var edge = a.Target!.Value;
        var offset = edge with { Width = edge.Width + 2 };
        bool Settled(Box target)
        {
            for (int spin = 0; spin < 60; spin++)
            {
                if (Native.Frame(a.H) == target) return true;
                Thread.Sleep(5);
            }
            return false;
        }
        check(Native.PreviewMove(a.H, offset) && Settled(offset), "create a two-pixel overlap in an isolated native tile");
        m.Tick(true);
        check(Settled(edge) && Core.Encode(m.S.Get("1").Tree!) == tree, "correct a two-pixel overlap without changing the layout tree");
        if (!Native.PreviewMove(a.H, offset) || !Settled(offset)) throw new Exception("Fixture resize failed");
        m.Tick(true); m.Tick(true);
        check(a.Adjustment == (a.H, edge) && Native.Frame(a.H) == offset && !Native.PreviewMove(a.H, edge, edge),
            "an app that rounds its size back does not get an endless series of writes or a stale adjustment");
        if (!Native.PreviewMove(a.H, edge) || !Settled(edge)) throw new Exception("Fixture reset failed");
        m.Tick(true);
        check(a.Adjustment == null, "an exact shared edge clears the previous adjustment");
        m.Command(["switch", "2"]); m.Tick(true);
        check(m.Current.Key == "2" && handles.All(h => Native.Outside(h, m.Screens) && !Native.IsIconic(h)),
            "an outgoing foreground handle cannot undo a switch to an empty workspace");
        foreground = 0; m.Tick(true);
        foreground = a.H; m.Tick(true);
        check(m.Current.Key == "1" && !Native.Away(a.H, m.Screens), "a new foreground activation of a parked handle reveals its workspace");
        for (int i = 0; i < 4; i++)
        {
            present.Reverse();
            m.Command(["switch", "2"]); m.Tick(true); m.Command(["switch", "1"]); m.Tick(true);
        }
        check(original.SequenceEqual(m.Windows.Select(w => (w.H, w.Slot, w.Frame))) && Core.Encode(m.S.Get("1").Tree!) == tree,
             "repeated round trips keep every handle, position and split with reversed enumeration");
        present = [handles[0], handles[1]]; m.Tick(true);
        m.Command(["resize", "shrink"]);
        var first = Core.Encode(m.S.Get("1").Tree!);
        present = [handles[2]]; m.Tick(true);
        present = [handles[1], handles[2]]; m.Tick(true);
        m.Command(["layout"]);
        var second = Core.Encode(m.S.Get("1").Tree!);
        present = [handles[1], handles[0]]; m.Tick(true);
        check(Core.Encode(m.S.Get("1").Tree!) == first, "returning from a different desktop subset preserves custom split weights");
        m.Command(["pause"]);
        present = [handles[2], handles[1]];
        var reloaded = new Manager(p) { Testing = true, Displays = () => [spec], Enumerate = () => present.ToList(), Foreground = () => 0 };
        reloaded.Start(); reloaded.Command(["resume"]);
        check(Core.Encode(reloaded.S.Get("1").Tree!) == second, "alternate desktop layouts survive restart and a changed enumeration order");
        reloaded.Command(["pause"]);
    }

    static void VerifyFrames(View sample, Action<bool, string> check)
    {
        var config = sample.Config with { Fingers = 3, Percent = 15, Labs = new() { ["swipe_scrub"] = true } };
        var frames = new TouchFrames(); frames.Reset();
        var view = sample with { Config = config };
        var picker = new FingerPicker();
        var point = view.Screens[0].Area.Center;
        Contact C(uint id, double x) => new(id, true, true, x, .15 * id);
        Gesture? Packet(uint stamp, double x, bool reverse = false)
        {
            double t = 1 + stamp * .035;
            if (frames.Add(3, stamp, [C(1, x), C(2, x)], t, config, reverse) != null) throw new Exception("Partial contact frame emitted");
            return frames.Add(0, stamp, [C(3, x)], t + .001, config, reverse);
        }
        Packet(1, .8);
        var update = Packet(2, .68);
        var next = Packet(3, .56);
        check(update is { Preview: true, Progress: > 0 and < 1 } && next is { Preview: true, Steps: 1 }, "hybrid contact reports give a continuous scrub preview");
        check(picker.Feed(view, next!, point, 120) == null && picker.Selected == "2" && picker.Position != null, "scrub preview leaves the current workspace in place");
        var lift = frames.Add(0, 4, [], 1.14, config, false);
        check(lift != null && picker.Feed(view, lift, point, 150) == "2" && !picker.Current(view, 160), "finger lift commits exactly one workspace switch");
        picker.Feed(view, next!, point, 200);
        check(!picker.Current(view, 4200) && picker.Feed(view, lift!, point, 4210) == null, "stale touch selection cannot switch on a late lift");
        picker.Feed(view, next!, point, 5000);
        var changed = view with { Windows = view.Windows.Where(w => w.Desk != "2").ToArray() };
        check(!picker.Current(changed, 5050), "a change in occupied workspaces cancels a scrub preview");
        picker.Feed(view, next!, point, 5100);
        var redirected = picker.Selected;
        var stale = picker.Feed(view, lift!, point, 5200);
        check(redirected == null && stale == null, "the rest of a cancelled stroke cannot reopen the preview or commit on lift");
        picker.Feed(view, next!, point, 5300);
        check(picker.Feed(view, lift!, point, 5400) == "2", "a new stroke starts normally after a cancelled lift");

        frames.Reset(); Packet(1, .8); Packet(2, .68); Packet(3, .56);
        check(frames.Add(0, 4, [C(3, .3)], 1.14, config, false) is { Steps: 0, Preview: false },
            "an orphan hybrid continuation with an active finger cancels instead of committing a false lift");
        frames.Reset(); Packet(1, .8); Packet(2, .68); Packet(3, .56);
        check(frames.Add(3, 4, [C(4, .1), C(2, .1), C(3, .1)], 1.14, config, false) is { Steps: 0, Preview: false },
            "a substituted contact cannot jump the scrub marker to another workspace");
        frames.Reset(); Packet(1, .8, true); Packet(2, .68, true);
        check(Packet(3, .56, true) is { Steps: -1 }, "reversed scrolling reverses the scrub");
        frames.Reset();
        check(frames.Add(3, 1, [C(1, .5), C(1, .3)], 1, config, false) is { Preview: false, Steps: 0 }, "duplicate contact IDs cancel the gesture");
        frames.Reset();
        check(frames.Add(3, 1, [C(1, .5) with { Confident = false }], 1, config, false) is { Preview: false, Steps: 0 }, "low confidence touches cancel without switching");
        frames.Reset();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Startup
    {
        public int Size; public string? Reserved, Desktop, Title;
        public int X, Y, W, H, CX, CY, Attribute, Flags; public short Show, Extra;
        public nint Buffer, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Created { public nint Process, Thread; public int Pid, Tid; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string exe, StringBuilder args, nint pa, nint ta, bool inherit, uint flags, nint env, string cwd, ref Startup startup, out Created result);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(nint desktop, Native.Visitor visitor, nint param);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h, uint msg, nint w, nint l);

    // Optional integration check. Only address the private browser PID on this
    // randomly named desktop. Never use the default profile or enumerate the user's desktop.
    static void VerifyChrome(string root, string name, nint desktop, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Google\Chrome\Application\chrome.exe");
        var user = Path.Combine(root, "browser-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(user);
        var start = new Startup { Size = Marshal.SizeOf<Startup>(), Desktop = name };
        var args = new StringBuilder($"\"{exe}\" --user-data-dir=\"{user}\" --no-first-run --no-default-browser-check --disable-background-networking --disable-sync --disable-extensions --disable-component-update --no-proxy-server --host-resolver-rules=\"MAP * ~NOTFOUND\" --disable-background-mode --new-window about:blank");
        string blankCommand = args.ToString();
        var secondArgs = new StringBuilder(blankCommand);
        // Separate local files give Chrome three distinct tabs even on builds
        // that de-duplicate repeated about:blank command-line arguments.
        args.Replace("about:blank", string.Join(" ", Enumerable.Range(1, 3).Select(i =>
        {
            var file = Path.Combine(user, $"fixture-{i}.html");
            File.WriteAllText(file, "<!doctype html><p>Tab fixture</p>");
            return new Uri(file).AbsoluteUri;
        })));
        if (!CreateProcessW(exe, args, 0, 0, false, 0, 0, root, ref start, out var proc)) throw new Exception("Browser fixture launch failed");
        CloseHandle(proc.Thread); CloseHandle(proc.Process);
        using var chrome = Process.GetProcessById(proc.Pid);
        List<nint> Browser() => ForPid(proc.Pid);
        List<nint> ForPid(int targetPid)
        {
            var list = new List<nint>();
            EnumDesktopWindows(desktop, (h, _) =>
            {
                if (Native.Pid(h) == targetPid && Native.IsWindowVisible(h) && Native.Resizable(h) && Native.Frame(h).Width > 300) list.Add(h);
                return true;
            }, 0);
            return list;
        }
        try
        {
            for (int i = 0; i < 100 && Browser().Count == 0 && !chrome.HasExited; i++) Thread.Sleep(60);
            Thread.Sleep(600);
            var browser = Browser().Single();
            spec = spec with { Bounds = new Box(SystemInformation.VirtualScreen) };
            var group = new List<nint> { handles[0], browser, handles[1] };
            var m = new Manager(new Store(Path.Combine(root, "chrometest"))) { Testing = true, Displays = () => [spec], Enumerate = () => group.ToList(), Foreground = () => 0 };
            m.Start(); m.Tick(true);
            var w = m.Windows.Single(w => w.H == browser);
            m.Command(["selected", m.Windows.Last().Slot.ToString(), "move", "2"]);
            m.Tick(true); var expected = Native.Frame(browser); var slot = w.Slot;
            check(w.Target is { } target && expected.Near(target), "Chrome minimum width is applied before switching away");
            var tree = Core.Encode(m.S.Get("1").Tree!);
            int count = 0;
            for (int i = 0; i < 10; i++)
            {
                group.Reverse(); m.Command(["switch", "2"]); m.Tick(true);
                if (!Native.Outside(browser, m.Screens) || Native.IsIconic(browser)) throw new Exception("Chrome didn't stay parked offscreen");
                m.Command(["switch", "1"]); m.Tick(true);
                if (chrome.HasExited || !Browser().Contains(browser) || !Native.Frame(browser).Near(expected) ||
                   Core.Encode(m.S.Get("1").Tree!) != tree || m.Windows.Single(x => x.H == browser).Slot != slot || Native.IsIconic(browser)) break;
                count++;
            }
            check(count == 10, "isolated Chrome survives ten workspace round trips without minimizing, rebinding or reordering");
            m.Command(["pause"]); check(m.Saved.Count == 0, "isolated Chrome returns to its original placement");
            if (!CreateProcessW(exe, secondArgs, 0, 0, false, 0, 0, root, ref start, out var another)) throw new Exception("Second browser fixture launch failed");
            CloseHandle(another.Thread); CloseHandle(another.Process);
            for (int i = 0; i < 100 && Browser().Count < 2; i++) Thread.Sleep(60);
            Thread.Sleep(400);
            var other = Browser().Single(h => h != browser);
            group = [browser, handles[0], other, handles[1]];
            spec = spec with { Area = new Box(0, 100, 2400, 1400) };
            var both = new Manager(new Store(Path.Combine(root, "chrome-pair"))) { Testing = true, Displays = () => [spec], Enumerate = () => group.ToList(), Foreground = () => 0 };
            both.Start(); both.Tick(true);
            foreach (var handle in new[] { other, handles[1] }) both.Command(["selected", both.Windows.Single(x => x.H == handle).Slot.ToString(), "move", "2"]);
            both.Tick(true);
            var firstFrame = Native.Frame(browser); var slots = both.Windows.ToDictionary(x => x.H, x => x.Slot);
            both.Command(["switch", "2"]); both.Tick(true);
            var secondFrame = Native.Frame(other);
            bool stable = true;
            for (int i = 0; i < 5; i++)
            {
                group.Reverse();
                both.Command(["switch", "1"]); both.Tick(true);
                stable &= Native.Frame(browser).Near(firstFrame) && Native.Outside(other, both.Screens);
                both.Command(["switch", "2"]); both.Tick(true);
                stable &= Native.Frame(other).Near(secondFrame) && Native.Outside(browser, both.Screens);
                stable &= Browser().Count == 2 && !Native.IsIconic(browser) && !Native.IsIconic(other) &&
                    both.Windows.Count == 4 && both.Windows.All(x => slots[x.H] == x.Slot);
            }
            check(stable, "two real Chrome windows in one process keep separate workspace slots and bounds through five round trips");
            long afterSettle = Environment.TickCount64 + 2100;
            both.Now = () => afterSettle;
            if (!Native.Place(browser, firstFrame)) throw new Exception("Could not return private Chrome window");
            both.Tick(true);
            check(Native.Outside(browser, both.Screens) && !Native.IsIconic(browser) && Browser().Count == 2 &&
                both.Current.Key == "2" && Native.Frame(other).Near(secondFrame) && both.Windows.All(x => slots[x.H] == x.Slot),
                "Chrome moving itself back on screen preserves both workspace slots without minimizing or reordering");
            both.Now = () => Environment.TickCount64;
            nint foreground = other;
            both.Foreground = () => foreground;
            both.Tick(true);
            var originalFocus = both.FocusWindow;
            uint activity = 1;
            List<nint> attempts = [];
            both.TestInputStamp = () => activity;
            both.Now = () => afterSettle;
            both.FocusWindow = h => { attempts.Add(h); return true; };
            both.Command(["switch-target", "2", "--slot", slots[other].ToString()]);
            both.Tick(true); attempts.Clear();
            foreground = browser; afterSettle += 420; both.Tick(true);
            check(both.Current.Key == "2" && Native.Outside(browser, both.Screens) && attempts.SequenceEqual([other]) &&
                Native.Frame(other).Near(secondFrame) && !Native.IsIconic(other),
                "a delayed automatic Chrome sibling handoff cannot unexpectedly switch back to workspace 1");
            foreground = other; both.Tick(true);
            both.Command(["switch-target", "2", "--slot", slots[other].ToString()]);
            both.Tick(true); attempts.Clear();
            activity++; foreground = browser; afterSettle += 90; both.Tick(true);
            check(both.Current.Key == "1" && Native.Frame(browser).Near(firstFrame) && Native.Outside(other, both.Screens) &&
                attempts.All(h => h != other) && both.Windows.All(w => slots[w.H] == w.Slot),
                "a new input event allows deliberate activation of the parked Chrome sibling on the first report");
            both.Command(["switch", "2"]); foreground = other; both.Tick(true);
            both.FocusWindow = originalFocus;
            both.TestInputStamp = null;
            both.Now = () => Environment.TickCount64;
            if (!Native.Park(other)) throw new Exception("Browser minimize failed");
            foreground = browser; both.Tick(true);
            check(both.Current.Key == "2" && Native.IsIconic(other) && Native.Outside(browser, both.Screens),
                "automatic focus handoff after Chrome minimizes does not jump to a parked sibling");
            both.Command(["switch", "1"]); both.Tick(true);
            if (!Native.Restore(other)) throw new Exception("Browser restore failed");
            foreground = other; both.Tick(true);
            check(both.Current.Key == "2" && Native.Frame(other).Near(secondFrame) && !Native.IsIconic(other) &&
                Native.Outside(browser, both.Screens) && both.Windows.All(x => slots[x.H] == x.Slot),
                "external activation after manual minimization restores the other Chrome window in one observation");
            var resumed = new Manager(new Store(Path.Combine(root, "chrome-pair"))) { Testing = true, Displays = () => [spec], Enumerate = () => group.ToList(), Foreground = () => 0 };
            resumed.Start();
            check(Native.Outside(browser, resumed.Screens) && Native.Frame(other).Near(secondFrame),
                "restart adopts the parked Chrome sibling without displaying it on the wrong workspace");
            resumed.Tick(true);
            resumed.Command(["switch", "1"]); resumed.Tick(true);
            bool firstRestored = Native.Frame(browser).Near(firstFrame) && Native.Outside(other, resumed.Screens);
            resumed.Command(["switch", "2"]); resumed.Tick(true);
            check(firstRestored && Native.Outside(browser, resumed.Screens) && Native.Frame(other).Near(secondFrame) &&
                resumed.Windows.Count == 4 && resumed.Windows.All(w => slots[w.H] == w.Slot),
                "Chrome keeps both handles, slot assignments and tile bounds across a simulated crash and round trip");
            // An upgrade releases the old agent's ledger before creating the
            // new manager. Raw frames then reflect each HWND's pre-tiling bounds.
            // The saved logical tree, never those frames, must choose its landing.
            var previews = resumed.ViewWindows().OrderBy(w => w.Slot).Select(w => (w.Slot, w.PreviewFrame, w.PreviewIndex)).ToArray();
            var trees = new[] { "1", "2" }.Select(k => Core.Encode(resumed.S.Get(k).Tree!)).ToArray();
            resumed.Command(["restart"]);
            check(resumed.Saved.Count == 0 && !Native.Away(browser, resumed.Screens) && !Native.Away(other, resumed.Screens),
                "graceful restart releases both browser windows and clears recovery before replacement");
            group.Reverse();
            var updated = new Manager(resumed.Store) { Testing = true, Displays = () => [spec], Enumerate = () => group.ToList(), Foreground = () => 0 };
            updated.Start(); updated.Tick(true);
            check(updated.Current.Key == "2" && Native.Frame(other).Near(secondFrame) && Native.Outside(browser, updated.Screens) &&
                updated.ViewWindows().OrderBy(w => w.Slot).Select(w => (w.Slot, w.PreviewFrame, w.PreviewIndex)).SequenceEqual(previews),
                "restarting in reverse enumeration order keeps visible Chrome bounds and inactive preview order");
            updated.Command(["switch", "1"]); updated.Tick(true);
            bool firstLanding = Native.Frame(browser).Near(firstFrame) && Native.Outside(other, updated.Screens) && !Native.IsIconic(browser);
            updated.Command(["switch", "2"]); updated.Tick(true);
            check(firstLanding && Native.Frame(other).Near(secondFrame) && !Native.IsIconic(other) && Native.Outside(browser, updated.Screens)
                && updated.Windows.Count == 4 && updated.Windows.All(w => slots[w.H] == w.Slot)
                && new[] { "1", "2" }.Select(k => Core.Encode(updated.S.Get(k).Tree!)).SequenceEqual(trees),
                "first switch after graceful restart restores both Chrome frames, slots and split trees");
            updated.Command(["pause"]); check(updated.Saved.Count == 0, "both Chrome windows recover after the paired test");

            // A grouped icon must not bring a user-minimized browser back
            // into the split when its sibling is just parked on another desk.
            nint recent = other, requested = 0;
            var grouped = new Manager(new Store(Path.Combine(root, "chrome-grouped")))
            {
                Testing = true,
                Displays = () => [spec],
                Foreground = () => recent,
                Enumerate = () => [browser, other],
                FocusWindow = h => { requested = h; return true; }
            };
            grouped.Start(); grouped.Tick(true);
            if (!Native.Park(other)) throw new Exception("Browser minimize failed");
            recent = 0; grouped.Tick(true);
            var solo = Native.Frame(browser);
            grouped.Command(["switch", "2"]); grouped.Tick(true);
            var members = grouped.ViewWindows();
            var icon = PreviewLayout.Apps(members, null).Single();
            check(members.Length == 2 && members.Single(x => x.Handle == (uint)other).Minimized &&
                members.Single(x => x.Handle == (uint)other).Recent > icon.Recent && icon.Handle == (uint)browser,
                "an inactive workspace icon selects the parked Chrome window over its more recent minimized sibling");
            requested = 0;
            grouped.Command(["selected", icon.Slot.ToString(), "focus-selected"]); grouped.Tick(true);
            check(Native.IsIconic(other), "inactive Chrome sibling remains minimized when the strip is used");
            check(Native.Frame(browser).Near(solo), "Chrome retains its full tile when the strip is used");
            check(requested == browser, "grouped Chrome icon requests focus on the original tile");
            // Browser() filters by width, which excludes a minimized HWND.
            check(grouped.Windows.Count == 2 && grouped.Windows.All(x => Native.Same(x.H, x.Pid, x.Birth) &&
                members.Any(member => member.Slot == x.Slot && member.Handle == x.Handle)),
                "the Chrome icon round trip leaves both original browser windows in their own slots");
            if (!Native.Restore(other)) throw new Exception("Browser restore failed");
            check(Browser().ToHashSet().SetEquals([browser, other]), "both Chrome windows reappear after explicit restore");
            grouped.Tick(true); grouped.Command(["pause"]);
            VerifyChromeOmission(root, spec, proc.Pid, browser, other, check);

            // Simulate a background transition at the reveal/placement boundary
            // on a real isolated browser HWND. This does not drive Chrome tabs.
            group = [browser, other, handles[0]];
            var landing = new Manager(new Store(Path.Combine(root, "chrome-landing")))
            {
                Testing = true,
                Displays = () => [spec],
                Foreground = () => 0,
                Enumerate = () => group.Where(Native.IsWindowVisible).ToList()
            };
            landing.Start(); landing.Tick(true);
            landing.Command(["selected", landing.Windows.Single(x => x.H == handles[0]).Slot.ToString(), "move", "2"]);
            landing.Tick(true);
            var frames = new[] { browser, other }.ToDictionary(h => h, Native.Frame);
            var initial = Core.Encode(landing.S.Get("1").Tree!);
            var identities = landing.Windows.ToDictionary(w => w.H, w => w.Slot);
            landing.Command(["switch", "2"]); landing.Tick(true);
            List<nint> focus = [];
            landing.FocusWindow = h => { focus.Add(h); return true; };
            landing.TestAfterReveal = w =>
            {
                if (w.H == other && !Native.Show(other, 0, () => !Native.IsWindowVisible(other)))
                    throw new Exception("Chrome fixture did not hide");
            };
            try
            {
                landing.Command(["switch-target", "1", "--window", ((uint)other).ToString()]);
                check(landing.Current.Key == "1" && focus.SequenceEqual([browser]) && !Native.IsWindowVisible(other)
                    && Native.Frame(browser).Near(frames[browser]) && Native.Outside(handles[0], landing.Screens),
                    "hiding the selected Chrome frame after reveal focuses its surviving sibling in the original split");
            }
            finally
            {
                landing.TestAfterReveal = null;
                if (!Native.Show(other, 4, () => Native.IsWindowVisible(other))) throw new Exception("Chrome fixture did not reopen");
            }
            landing.Tick(true);
            check(Browser().Count == 2 && frames.All(p => Native.Frame(p.Key).Near(p.Value))
                && landing.Windows.All(w => w.Slot == identities[w.H]) && Core.Encode(landing.S.Get("1").Tree!) == initial,
                "reopening the hidden Chrome frame restores both bounds and the same logical split without swapping handles");
            landing.Command(["pause"]); check(landing.Saved.Count == 0, "Chrome interrupted return releases every recovery record");
            VerifyChromeTabs(root, proc.Pid, browser, other, Browser, spec, check);
            // Model an HWND handoff with real Chrome windows. Only the extra
            // blank window on this private desktop is replaced by the fixture.
            var profile = new Store(Path.Combine(root, "chrome-handoff"));
            Store.Atomic(profile.Config, Store.Template + "\n[[rules]]\nbundle_id='chrome.exe'\naction='route'\nworkspace=9\nwindows='all'\n");
            long clock = Environment.TickCount64;
            var next = new Manager(profile)
            {
                Testing = true,
                TestBrowserPid = proc.Pid,
                Foreground = () => 0,
                FocusWindow = _ => true,
                Enumerate = Browser,
                Displays = () => [spec],
                Now = () => clock
            };
            next.Start(); next.Observe();
            var targetWindow = next.Windows.Single(x => x.H == other);
            foreach (var tile in next.Windows.Where(x => x.H == browser || x.H == other).ToArray())
                next.Command(["selected", tile.Slot.ToString(), "move", "1"]);
            next.Tick(true);
            var accepted = Native.Frame(other);
            var neighbor = Native.Frame(browser);
            var originalSplit = Core.Encode(next.S.Get("1").Tree!);
            var retained = Browser().Where(h => h != other).ToArray();
            if (retained.Length != 3 || !Browser().Contains(other) || !Native.Same(other, proc.Pid, targetWindow.Birth))
                throw new Exception("Private Chrome identity changed");
            PostMessageW(other, 0x10, 0, 0);
            for (int i = 0; i < 100 && Native.IsWindow(other); i++) Thread.Sleep(35);
            if (Native.IsWindow(other) || !CreateProcessW(exe, new StringBuilder(blankCommand), 0, 0, false, 0, 0, root, ref start, out var successor))
                throw new Exception("Could not replace private blank browser frame");
            CloseHandle(successor.Thread); CloseHandle(successor.Process);
            for (int i = 0; i < 100 && Browser().Count < 4; i++) Thread.Sleep(60);
            Thread.Sleep(400);
            var incoming = Browser().Except(retained).Single();
            check(incoming != other && Native.Same(incoming, proc.Pid, targetWindow.Birth) && Native.Place(incoming, accepted),
                "an isolated blank Chrome window is recreated in the same process at the accepted tile position");
            for (int i = 0; i < 6; i++) next.Tick(true);
            check(targetWindow.Suspended && targetWindow.H == other && Native.Frame(incoming).Near(accepted) &&
                Native.Frame(browser).Near(neighbor), "the browser replacement stays on screen during six focusless observations under a route-all rule");
            clock += 1000; next.Tick(true);
            check(targetWindow.H == incoming && targetWindow.Desk == "1" && next.Windows.Count == 4 &&
                Core.Encode(next.S.Get("1").Tree!) == originalSplit && Native.Frame(browser).Near(neighbor),
                "a real Chrome frame inherits the moved workspace slot without changing its neighbor or the split tree");
            next.Command(["switch", "2"]); next.Observe(); next.Command(["switch", "1"]);
            check(Native.Frame(incoming).Near(accepted) && Native.Frame(browser).Near(neighbor) &&
                next.Windows.All(x => x.Desk != "9" || Native.Outside(x.H, next.Screens)) && Browser().Count == 4,
                "the first Chrome round trip after a replacement restores both local frames and leaves routed windows parked");
            next.Command(["pause"]);
            check(next.Saved.Count == 0 && Browser().All(h => !Native.Away(h, next.Screens)),
                "recovery restores all four private Chrome windows after a focusless handoff");

            // Capture a real parked location and leave a stale ledger, as when
            // the browser and agent both exit before observing the close.
            var restartStore = new Store(Path.Combine(root, "chrome-saved-position"));
            var former = new Manager(restartStore)
            {
                Testing = true,
                TestBrowserPid = proc.Pid,
                Foreground = () => 0,
                FocusWindow = _ => true,
                Enumerate = () => [incoming],
                Displays = () => [spec]
            };
            former.Start(); former.Tick(true); former.Command(["switch", "2"]); former.Tick(true);
            var offscreen = Native.Frame(incoming);
            check(Native.Outside(incoming, [spec]) && !Native.IsIconic(incoming) && former.Saved[(uint)incoming].Parked,
                "the test captures the private browser’s off-screen parking position before process exit");
            foreach (var h in Browser()) PostMessageW(h, 0x10, 0, 0);
            if (!chrome.WaitForExit(6500)) throw new Exception("Private browser did not exit for restart");
            if (!CreateProcessW(exe, new StringBuilder(blankCommand), 0, 0, false, 0, 0, root, ref start, out var restarted))
                throw new Exception("Private browser relaunch failed");
            CloseHandle(restarted.Thread); CloseHandle(restarted.Process);
            using var fresh = Process.GetProcessById(restarted.Pid);
            List<nint> Relaunched() => ForPid(restarted.Pid);
            try
            {
                for (int i = 0; i < 100 && Relaunched().Count == 0 && !fresh.HasExited; i++) Thread.Sleep(60);
                Thread.Sleep(500);
                var reopened = Relaunched().Single();
                // Chrome versions can clamp saved coordinates. Supply the exact
                // old frame on the new HWND to exercise the same return path.
                check(Native.Place(reopened, offscreen) && Native.Outside(reopened, [spec]) &&
                    Native.Identity(restarted.Pid)?.Birth != former.Windows.Single().Birth,
                    "a freshly relaunched Chrome process receives the former process's saved off-screen frame");
                var recovery = new Manager(restartStore)
                {
                    Testing = true,
                    TestBrowserPid = restarted.Pid,
                    Foreground = () => 0,
                    FocusWindow = _ => true,
                    Enumerate = Relaunched,
                    Displays = () => [spec]
                };
                recovery.Start(); recovery.Tick(true);
                check(recovery.Windows.Count == 1 && recovery.Windows[0].H == reopened && !Native.Away(reopened, [spec]) &&
                    recovery.Windows[0].Pid == restarted.Pid && recovery.Windows[0].Slot != former.Windows[0].Slot &&
                    recovery.Saved.Values.All(r => r.Pid == restarted.Pid && r.Frame.Rect.IntersectsWith(spec.Bounds.Rect)),
                    "stale recovery cannot hide a relaunched Chrome process or bind it to a dead window");
                var finalFrame = Native.Frame(reopened);
                string desk = recovery.Current.Name;
                recovery.Command(["switch", "3"]); recovery.Tick(true); recovery.Command(["switch", desk]); recovery.Tick(true);
                check(Native.Frame(reopened).Near(finalFrame) && !Native.Away(reopened, [spec]),
                    "the first workspace round trip after Chrome relaunch restores the newly recovered tile");
                recovery.Command(["pause"]);
                check(recovery.Saved.Count == 0 && !Native.Away(reopened, [spec]),
                    "pausing after Chrome relaunch cannot put the window back at stale coordinates");
            }
            finally
            {
                if (!fresh.HasExited)
                {
                    foreach (var h in Relaunched()) PostMessageW(h, 0x10, 0, 0);
                    if (!fresh.WaitForExit(4000)) fresh.Kill(true);
                }
            }
        }
        finally
        {
            if (!chrome.HasExited)
            {
                foreach (var h in Browser()) PostMessageW(h, 0x10, 0, 0);
                if (!chrome.WaitForExit(4000)) chrome.Kill(true);
            }
        }
    }
}
