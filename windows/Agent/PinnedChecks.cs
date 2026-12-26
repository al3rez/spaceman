namespace Spaceman;

static partial class Verification
{
    static void VerifyDisplayedPin(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var second = new Display("PIN2", new(1260, 30, 955, 642), new(1250, 0, 990, 720));
        var store = new Store(Path.Combine(root, "shown-pin"));
        nint front = 0;
        var m = new Manager(store)
        {
            Testing = true,
            Displays = () => [main, second],
            Foreground = () => front,
            Enumerate = () => handles.ToList(),
            FocusWindow = _ => true
        };
        m.Start(); m.Tick(true);
        var w = m.Windows[0]; var id = w.Slot.ToString();
        void Select(string action) => m.Command(["selected", id, action]);
        Select("pin"); m.Command(["switch", "2"]); m.Tick(true);
        check(w.Desk == "1" && w.Pinned && m.Visible(w) && m.Current.Name == "2", "a manual pin remains visible when its home is hidden");
        front = w.H; m.Tick(true); m.Command(["float"]); m.Tick(true);
        check(!w.Pinned && !w.Floating && w.Desk == "2" && m.Current.Name == "2" &&
            !Native.Away(w.H, m.Screens) && Native.Frame(w.H).Near(main.Area),
            "Toggle Float on a focused pin tiles it on the workspace showing it without a detour to its old home");
        front = 0;
        Select("pin"); m.Command(["switch", "1"]); m.Tick(true);
        var position = new Box(1350, 90, 540, 420);
        check(Native.Place(w.H, position), "move a pinned float onto the second work area");
        front = w.H;
        m.Tick(true);
        check(w.Pinned && w.Desk == "2" && Native.Frame(w.H).Near(position) && m.Current.Name == "6",
            "a moved pin follows the focused display without changing its home or snapping back");
        Select("focus-selected");
        check(m.Current.Name == "6" && m.Active(0).Name == "1" && Native.Frame(w.H).Near(position),
            "the app strip focuses a pin on the display showing it");
        front = 0; Select("pin"); m.Tick(true);
        check(!w.Pinned && w.Floating && w.Desk == "6" && Native.Frame(w.H).Near(position),
            "unpin keeps the floating frame on the physical display that shows it");
        Select("pin"); m.Command(["switch", "7"]); m.Tick(true);
        Select("float"); m.Tick(true);
        check(!w.Pinned && !w.Floating && w.Desk == "7" && Native.Frame(w.H).Near(second.Area) && m.Active(0).Name == "1",
            "the window action tiles a pin on the second display without changing the first one");
        m.Command(["switch", "6"]); m.Tick(true);
        check(Native.Away(w.H, m.Screens), "a tiled former pin now parks with its new workspace");
        m.Command(["switch", "7"]); m.Tick(true);
        check(Native.Frame(w.H).Near(second.Area) && w.Slot.ToString() == id, "the former pin returns to its original slot on the next switch");
        Store.Atomic(store.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='pin'\n");
        m.Tick(true);
        var before = Core.Encode(w);
        bool rejected = false;
        try { Select("pin"); }
        catch (ArgumentException) { rejected = true; }
        check(rejected && w.Pinned && w.Floating && Core.Encode(w) == before, "a manual unpin cannot silently override a pin rule");
        m.Command(["pause"]);
    }
}
