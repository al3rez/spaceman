namespace Spaceman;

static partial class Verification
{
    static void VerifyStaleParking(string root, List<nint> handles, Display display, Form controller, Action<bool, string> check)
    {
        long now = 1000;
        var before = handles.Select(Native.Frame).ToArray();
        var pair = handles.Take(2).OrderBy(h => (uint)h).ToArray();
        var a = pair[0]; var b = pair[1];
        var store = new Store(Path.Combine(root, "saved-position"));
        var m = new Manager(store)
        {
            Testing = true,
            Now = () => now,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [display],
            Enumerate = () => pair.Reverse().ToList()
        };
        void Strand(nint h)
        {
            if (!Native.ParkAway(h, [display]) || !Native.Outside(h, [display]) || Native.IsIconic(h))
                throw new InvalidOperationException("Private saved-position fixture failed");
        }
        const string rules = "\n[[rules]]\nbundle_id='fixture.exe'\naction=";
        Store.Atomic(store.Config, Store.Template + rules + "'ignore'\n");
        Strand(a); Strand(b);
        var oldA = Native.Frame(a); var oldB = Native.Frame(b);
        m.Start(); m.Tick(true);
        check(m.Windows.Count == 0 && Native.Frame(a) == oldA && Native.Frame(b) == oldB,
            "an ignore rule protects even exact saved parking coordinates");
        Store.Atomic(store.Config, Store.Template + rules + "'float'\n"); m.Reload();
        m.Observe();
        check(m.Windows.Count == 0 && Native.Frame(a) == oldA && Native.Frame(b) == oldB,
            "observation without a tiling tick never reveals windows at stale coordinates");
        m.Tick(true);
        check(m.Windows.Count == 2 && m.Windows.All(w => w.Floating && w.Desk == "1") &&
            Native.Frame(a).Near(oldA with { X = display.Area.X, Y = display.Area.Y }) &&
            Native.Frame(b).Near(oldB with { X = display.Area.X + 24, Y = display.Area.Y + 24 }),
            "two unowned windows reopened at the Windows parking column recover at distinct visible positions in handle order");
        check(m.Saved.Count == 0, "a saved off-screen location is never recorded as the original restore position");
        var recovered = Native.Frame(a);
        m.Command(["switch", "2"]); m.Tick(true);
        check(m.Saved.Count == 2 && m.Saved.Values.All(r => r.Parked && r.Frame.Rect.IntersectsWith(display.Area.Rect)) &&
            pair.All(h => Native.Outside(h, [display])), "ownership keeps parked windows off screen during later workspace switches");
        m.Command(["pause"]);
        check(Native.Frame(a).Near(recovered) && !Native.Outside(b, [display]), "pause restores rescued windows to reachable positions");

        store = new Store(Path.Combine(root, "near-column"));
        Store.Atomic(store.Config, Store.Template + rules + "'float'\n");
        m = new Manager(store)
        {
            Testing = true,
            Now = () => now,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [display],
            Enumerate = () => [a, b]
        };
        if (!Native.Place(a, oldA with { X = oldA.X + 1 }) || !Native.Place(b, oldB with { X = oldB.X + 3 }))
            throw new InvalidOperationException("Private parking tolerance fixture failed");
        m.Start(); m.Tick(true);
        check(m.Windows.Count == 1 && m.Windows[0].H == a && !Native.Outside(a, [display]) && Native.Outside(b, [display]),
            "one pixel of saved-position rounding is accepted while an unrelated off-screen location stays untouched");
        m.Command(["pause"]);
        // Simulate an app that appears before it has a readable title. Use a
        // private form so no process or title on the live desktop is queried.
        m = new Manager(new Store(Path.Combine(root, "stale-backoff")))
        {
            Testing = true,
            Now = () => now,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [display],
            Enumerate = () => [a]
        };
        var caption = Native.Title(a);
        void Caption(string value) => controller.Invoke(() => ((Form)Control.FromHandle(a)!).Text = value);
        Strand(a);
        try
        {
            Caption("");
            m.Start(); m.Tick(true);
            int[] delays = [2000, 4000, 8000, 16000, 32000, 32000];
            for (int index = 0; index < delays.Length; index++)
            {
                int wait = delays[index];
                Caption(caption); now += wait - 1; m.Tick(true);
                check(Native.Outside(a, [display]) && m.Windows.Count == 0,
                    $"unresolved saved window waits {wait} ms before recovery attempt {index + 2}");
                if (index == delays.Length - 1) break;
                Caption(""); now++; m.Tick(true);
            }
            Caption(caption); now++; m.Tick(true);
            check(m.Windows.Count == 1 && !Native.Away(a, [display]), "the capped retry can still adopt a late window after it becomes readable");
        }
        finally { Caption(caption); m.Command(["pause"]); }

        for (int i = 0; i < handles.Count; i++)
            if (!Native.Place(handles[i], before[i])) throw new Exception("Private saved-position reset failed");
    }
}
