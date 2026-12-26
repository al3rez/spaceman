namespace Spaceman;

static partial class Verification
{
    static void VerifyChromeTabs(string root, int pid, nint source, nint sibling,
        Func<List<nint>> browser, Display spec, Action<bool, string> check)
    {
        ChromeTabs.Strip Read(nint h) => ChromeTabs.Inspect(h, pid) ?? throw new Exception("Chrome tab strip missing");
        check(ChromeTabs.Command(new Version(149, 0, 7827, 201)) == 34054 &&
            ChromeTabs.Command(new Version(150, 0, 7871, 189)) == 34056 &&
            ChromeTabs.Command(new Version(159, 0, 8000, 12)) == 0 && ChromeTabs.Command(new Version(200, 0, 2000, 0)) == 0,
            "the Chrome command table distinguishes old, current and unverified builds");
        var prior = new ChromeTabs.Strip(["one", "two"], "two");
        int reads = 0;
        ChromeTabs.Strip? DuringAttach(nint h, int _)
        {
            if (++reads == 2) throw new System.Windows.Automation.ElementNotAvailableException();
            return h == source ? new(["one"], "one") : new(["new"], "new");
        }
        bool Sample() => ChromeTabs.Confirm(prior, source, sibling, pid, Environment.TickCount64 + 800, DuringAttach);
        check(!Sample() && Sample() && reads == 4,
            "Chrome UIA node replacement discards the partial sample and rechecks both strips");
        check(!ChromeTabs.Confirm(prior, source, sibling, pid, Environment.TickCount64 + 800,
            (h, _) => h == source ? new(["two"], "two") : new(["new"], "new")),
            "a new Chrome frame cannot qualify when the selected tab remains in the source");
        var tabs = Read(source);
        var untouched = Read(sibling);
        check(tabs.Tabs.Count == 3 && untouched.Tabs.Count == 1 && browser().Count == 2,
            "Chrome exposes three real local tabs and a separate single-tab window on the isolated desktop");
        var store = new Store(Path.Combine(root, "chrome-tab-checks"));
        Store.Atomic(store.Config, Store.Template + "\n[[rules]]\nbundle_id='chrome.exe'\naction='route'\nworkspace=9\nwindows='all'\n");
        var manager = new Manager(store)
        {
            Testing = true,
            TestBrowserPid = pid,
            Enumerate = browser,
            Displays = () => [spec],
            Foreground = () => source
        };
        List<nint> focus = [];
        manager.FocusWindow = h => { focus.Add(h); return true; };
        manager.Start(); manager.Observe();
        check(manager.Windows.Count == 2 && manager.Windows.All(w => w.App == "chrome.exe" && w.Desk == "9" && w.Route == "9"),
            "the browser fixture's all-windows rule initially assigns both Chrome windows to workspace 9");
        manager.Command(["move-app", "chrome.exe", "1"]); manager.Tick(true);
        var original = manager.Windows.Single(w => w.H == source);
        var other = manager.Windows.Single(w => w.H == sibling);
        var positions = manager.Windows.ToDictionary(w => w.H, w => (w.Slot, w.Frame));
        var split = Core.Encode(manager.S.Get("1").Tree!);
        int checks = 0;
        try
        {
            ChromeTabs.Press(source, pid, original.Birth, () => ++checks == 1 ? source : sibling);
            throw new Exception("Changed source accepted");
        }
        catch (ArgumentException)
        {
            check(checks >= 2 && Read(source).Same(tabs) && browser().Count == 2,
                "a foreground change during the real Chrome selection check cancels the detach");
        }
        // The explicit action takes precedence over a generic route rule.
        manager.Command(["move-tab", "2"]); manager.Tick(true);
        var first = manager.Windows.Single(w => w.Desk == "2");
        var remaining = Read(source);
        check(first.Route == "9" && browser().Count == 3 && tabs.Detached(remaining, Read(first.H)) && remaining.Tabs.Count == 2 &&
            manager.Current.Key == "1" && focus.LastOrDefault() == source && Native.Away(first.H, manager.Screens),
            "move-tab detaches only the selected Chrome tab, parks it on workspace 2 and requests source focus");
        check(original.Desk == "1" && other.Desk == "1" && untouched.Same(Read(sibling)) &&
            positions.All(p => manager.Windows.Single(w => w.H == p.Key).Slot == p.Value.Slot && Native.Frame(p.Key).Near(p.Value.Frame)) &&
            Core.Encode(manager.S.Get("1").Tree!) == split, "Chrome detachment preserves the source split and neighboring browser window");
        manager.Command(["move-tab", "3", "--follow"]); manager.Tick(true);
        var second = manager.Windows.Single(w => w.Desk == "3");
        check(browser().Count == 4 && remaining.Detached(Read(source), Read(second.H)) && first.Desk == "2" &&
            manager.Current.Key == "3" && focus.LastOrDefault() == second.H && !Native.Away(second.H, manager.Screens) &&
            Native.Away(first.H, manager.Screens) && Native.Away(source, manager.Screens),
            "a second Chrome detach follows only the new tab to workspace 3");
        manager.Command(["switch", "1"]); manager.Tick(true);
        check(positions.All(p => Native.Frame(p.Key).Near(p.Value.Frame)) && untouched.Same(Read(sibling)) &&
            manager.Windows.Count == 4 && Read(source).Tabs.Count == 1,
            "the original Chrome window and sibling return in order on the first switch after detachment");
        manager.Command(["move-tab", "4", "--follow"]);
        check(browser().Count == 4 && manager.Current.Key == "4" && original.Desk == "4" && other.Desk == "1" &&
            !Native.Away(source, manager.Screens) && first.Desk == "2" && second.Desk == "3",
            "a verified single Chrome tab uses the upstream whole-window fallback without creating an extra window");
        manager.Command(["pause"]);
        check(manager.Saved.Count == 0 && browser().Count == 4 && browser().All(h => !Native.Away(h, manager.Screens)),
            "all four real Chrome windows recover after two detachments and a single-tab move");
    }
}
