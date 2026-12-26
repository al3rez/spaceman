namespace Spaceman;

static partial class Verification
{
    static void VerifyDesktops(string root, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var p = new Store(Path.Combine(root, "virtual-desktops"));
        var original = handles.Select(Native.Frame).ToArray();
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        Guid current = first;
        var one = handles[0]; var two = handles[1]; var three = handles[2];
        nint front = two;
        Guid? Identity(nint h) => (h == three ? second : first) == current ? current : Guid.Empty;
        Manager Open() => new Manager(p)
        {
            Testing = true,
            Displays = () => [spec],
            Enumerate = () => handles.ToList(),
            Foreground = () => front,
            ProbeDesktop = Identity
        };
        var m = Open(); m.Start(); m.Tick(true);
        check(m.Windows.Count == 2 && m.S.Desktop == first && Native.Frame(three).Near(original[2]),
            "native desktop identity filters a foreign window before its cloaking update");
        m.Command(["resize", "shrink"]); m.Tick(true);
        var layout = Core.Encode(m.S.Get("1").Tree!);
        var firstFrames = handles.Take(2).Select(Native.Frame).ToArray();
        m.Command(["fullscreen"]); m.Tick(true);
        var focus = m.Windows.Single(w => w.H == two).Slot;
        check(m.S.Get("1").Full && m.S.Get("1").Anchor == focus && Native.Frame(two).Near(spec.Area),
            "first virtual desktop holds a weighted split, fullscreen mode and focused tile");
        current = second; front = three; m.Tick(true);
        check(m.S.Desktop == second && m.Windows.Count == 3 && !m.S.Get("1").Full && m.Windows.Count(m.Visible) == 1 &&
            m.Windows.All(w => w.H == three || w.Suspended) && m.S.OtherDesktops.Single().Decks["1"].Full,
            "a new native desktop cannot inherit or clear the previous fullscreen layout");
        m.Command(["switch", "2"]); m.Tick(true);
        check(Native.Outside(three, m.Screens) && Native.Frame(two).Near(spec.Area) && Native.Frame(one).Near(spec.Area),
            "switching within one virtual desktop never parks the other desktop's tiles");
        current = first; front = 0; m.Tick(true);
        check(m.Current.Key == "1" && m.S.Get("1").Full && m.S.Get("1").Anchor == focus && m.Focused?.Slot == focus &&
            m.S.OtherDesktops.Single().Current == "2" && Native.Outside(three, m.Screens),
            "return restores virtual desktop workspace, fullscreen and focus without touching a foreign parked app");
        m.Command(["fullscreen"]); m.Tick(true);
        check(layout == Core.Encode(m.S.Get("1").Tree!) && handles.Take(2).Select((h, i) => Native.Frame(h).Near(firstFrames[i])).All(x => x),
            "leaving the restored stack recovers the original split weights and tile order");
        var stamps = m.ViewWindows().Select(w => (w.Slot, w.PreviewFrame)).ToArray();
        var serialized = File.ReadAllText(p.Session);
        var next = Open(); next.Start(); next.Tick(true);
        check(next.ViewWindows().Select(w => (w.Slot, w.PreviewFrame)).SequenceEqual(stamps) && stamps.Length == 2,
            "layout preview survives restart and excludes foreign desktop windows");
        current = second; next.Tick(true);
        check(next.Current.Key == "2" && next.S.Desktop == second && !next.S.Get("1").Full && Native.Outside(three, next.Screens),
            "virtual desktop contexts resume after a crash on a different active desktop");
        next.Command(["switch", "1"]); next.Tick(true);
        check(Native.Frame(three).Near(spec.Area) && next.Windows.Single(next.Visible).H == three,
            "the returning desktop can reveal its own parked window independently");
        next.ProbeDesktop = h => h == three ? second : first;
        next.Tick(true);
        check(next.S.Desktop == second && next.S.OtherDesktops.Count == 1 && next.Windows.Single(next.Visible).H == three &&
            next.Windows.Where(w => w.H != three).All(w => w.Desktop == first && w.Suspended),
            "conflicting shell identifiers never create a third desktop or select an arbitrary one");
        next.ProbeDesktop = h => h == three ? second : null; next.Tick(true);
        check(next.Windows.Single(next.Visible).H == three && next.Windows.Where(w => w.H != three).All(w => w.Desktop == first),
            "a failed shell lookup cannot transfer a known foreign window to the active desktop");
        next.ProbeDesktop = Identity; next.Tick(true);
        current = first; next.Tick(true);
        check(next.Current.Key == "1" && Core.Encode(next.S.Get("1").Tree!) == layout &&
            next.S.Get("1").Anchor == focus, "a second native desktop round trip preserves the saved tree and focus");
        next.Command(["pause"]);
        check(next.Saved.Count == 0 && handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(x => x),
            "Pause can recover every managed window after virtual desktop switches");
        var invalid = Core.Read<State>(serialized);
        invalid.OtherDesktops.Add(invalid.OtherDesktops[0]);
        Store.Atomic(p.Session, Core.Encode(invalid));
        var broken = Open(); broken.Start(true);
        check(broken.S.OtherDesktops.Count == 0 && Directory.GetFiles(p.Root, "workspace-state.json.corrupt-*").Length == 1,
            "duplicate saved desktop identifiers are rejected during session validation");

        var stack = new Store(Path.Combine(root, "retire-fullscreen"));
        var sleeping = new Manager(stack) { Testing = true, Displays = () => [spec], Enumerate = () => [one], Foreground = () => 0 };
        sleeping.Start(); sleeping.Tick(true); sleeping.Command(["fullscreen"]);
        if (!Native.Park(one)) throw new Exception("Fixture did not minimize");
        sleeping.Tick(true);
        check(sleeping.S.Get("1").Full && sleeping.S.Get("1").SleepingStack?.Length == 1,
            "an empty minimized stack holds fullscreen during the current run");
        var again = new Manager(stack) { Testing = true, Displays = () => [spec], Enumerate = () => [one], Foreground = () => 0 };
        again.Start(); again.Tick(true);
        check(!again.S.Get("1").Full && Native.IsIconic(one), "a stack that was entirely minimized retires fullscreen on restart without waking the app");
        Native.Restore(one); again.Tick(true); again.Command(["pause"]);
    }
}
