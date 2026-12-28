namespace Spaceman;

static partial class Verification
{
    static void VerifyLaunchCards(string root, Action<bool, string> check)
    {
        using var card = new LaunchCard();
        check(LaunchCard.Classify(720, 480) == LaunchCard.Tier.Hero && LaunchCard.Classify(210, 175) == LaunchCard.Tier.Regular &&
            LaunchCard.Classify(112, 96) == LaunchCard.Tier.Compact && LaunchCard.Classify(111, 960) == LaunchCard.Tier.Micro,
            "launch card uses upstream size thresholds for the app name and progress line");
        var target = new Placeholder("notepad.exe", new Box(70, 100, 520, 338));
        foreach (bool light in new[] { false, true })
        {
            card.Present(target, light, 1.5f);
            using var image = new Bitmap(card.Width, card.Height);
            card.DrawToBitmap(image, card.ClientRectangle);
            image.Save(Path.Combine(root, light ? "launch-light.png" : "launch-dark.png"));
            var foreground = Enumerable.Range(160, 200).Where(x => Enumerable.Range(211, 20).Any(y =>
                Math.Abs(image.GetPixel(x, y).GetBrightness() - image.GetPixel(30, y).GetBrightness()) > .12f)).ToArray();
            check(foreground.Length > 42 && foreground.Last() - foreground.First() > 69 &&
                !card.LabelText.EndsWith(".exe", StringComparison.OrdinalIgnoreCase), "launch status text renders across the full line in " + (light ? "light" : "dark") + " mode");
            check(card.TransparentToInput && card.Visible && card.Bounds == target.Frame.Rect && card.HasArtwork &&
                !card.LabelText.Contains('\\') && card.Region != null && !card.Region.IsVisible(0, 0) &&
                (image.GetPixel(40, 40).GetBrightness() > .5f) == light && image.GetPixel(40, 40) != image.GetPixel(40, 280),
                "nonactivating launch preview uses the native icon, reserved frame and " + (light ? "light" : "dark") + " theme");
        }
        card.Present(new("missing-unregistered-fixture.exe", new Box(10, 10, 92, 110)), false, 1);
        using var micro = new Bitmap(card.Width, card.Height); card.DrawToBitmap(micro, card.ClientRectangle);
        check(!card.HasArtwork && card.LabelText == "Missing-unregistered-fixture" && card.TransparentToInput,
            "an unavailable icon uses the app initial without leaking artwork from a prior launch");
    }

    static void VerifyLaunches(string root, List<nint> handles, Display display, Action<bool, string> check)
    {
        var before = handles.Select(Native.Frame).ToArray();
        long now = 4000;
        List<nint> live = [];
        var calls = new List<string>();
        var store = new Store(Path.Combine(root, "launch-lifecycle"));
        var m = new Manager(store)
        {
            Testing = true,
            TestLauncher = app => { calls.Add(app); return true; },
            Displays = () => [display],
            Enumerate = () => live.ToList(),
            Foreground = () => 0,
            Now = () => now
        };
        m.Start(); m.Tick(true);
        void Configure(string name, params string[] apps)
        {
            var d = m.Resolve(name); m.Desks[m.Desks.IndexOf(d)] = d with { Launch = apps };
        }
        Configure("2", "fixture.exe", "later.exe", "CalculatorApp.exe");
        Configure("3", "later.exe");
        m.Command(["switch", "2"]);
        var frames = m.Placeholders();
        uint next = m.S.Next;
        check(calls.SequenceEqual(["fixture.exe", "later.exe", "CalculatorApp.exe"]) && frames.Length == 2 &&
            frames[0].Frame.Rect.Right == frames[1].Frame.X, "ordered workspace launch reserves only tiled applications");
        now += 1499; m.Command(["switch", "2"]);
        check(calls.Count == 3 && m.S.Next == next && m.Placeholders().SequenceEqual(frames), "repeated workspace launch is debounced for 1.5 seconds");
        now++; m.Command(["switch", "2"]);
        check(calls.Count == 6 && m.S.Next == next && m.Placeholders().SequenceEqual(frames),
            "a retry after the debounce reuses the same reserved slots without changing layout");
        m.Command(["switch", "3"]);
        check(calls.Count == 7 && m.Placeholders().Single().App == "later.exe", "a different workspace can immediately take over an unclaimed launch");
        m.Command(["switch", "1"]); live.Add(handles[0]); m.Tick(true);
        check(m.Windows.Single().Desk == "2" && Native.Outside(handles[0], m.Screens) && m.Placeholders().Length == 0,
            "a late window stays on its launch workspace after switching away");
        Configure("2", "fixture.exe"); m.Command(["switch", "2"]); m.Tick(true);
        check(calls.Count == 7 && m.Placeholders().Length == 0 && Native.Frame(handles[0]).Near(display.Area),
            "the old destination drops the displaced placeholder without launching a duplicate");
        live.Add(handles[1]); m.Tick(true);
        var named = m.Windows.First(); var other = m.Windows.Last();
        other.App = "other.exe"; other.Recent = ++m.S.Stamp;
        check(m.SwitchFocus(m.Current, null, false) == named && m.SwitchFocus(m.Current, other, false) == other,
            "switch prioritizes a configured live app while explicit icon selection wins");
        nint selected = 0;
        var previousFocus = m.FocusWindow;
        m.FocusWindow = h => { selected = h; return true; };
        m.Foreground = () => other.H;
        m.Command(["switch-target", "2"]);
        m.Observe();
        check(selected == other.H && m.Focused == other, "selecting the active workspace label keeps its focused window ahead of any configured launch app");
        m.Foreground = () => 0;
        m.FocusWindow = previousFocus;
        named.Recent = ++m.S.Stamp;
        check(m.SwitchFocus(m.Current, null, true) == other, "repeating the shortcut cycles past a configured launch app");
        m.Command(["switch", "3"]); now += 1500; m.Tick(true);
        check(m.Placeholders().Length == 1, "a displaced launch remains until its own deadline");
        now += 13500; m.Tick(true);
        check(m.Placeholders().Length == 0 && !File.ReadAllText(store.Session).Contains("later.exe"),
            "an unclaimed ghost expires at the 15 second boundary without durable window records");
        m.Command(["pause"]);
        check(handles.Select((h, i) => Native.Frame(h).Near(before[i])).All(x => x),
            "pending launch cleanup leaves all initial window frames intact");

        var routeStore = new Store(Path.Combine(root, "launch-route"));
        string route = Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='route'\nworkspace=5\nwindows='all'\n";
        Store.Atomic(routeStore.Config, route);
        live.Clear();
        var routeManager = new Manager(routeStore) { Testing = true, Displays = () => [display], Enumerate = () => live.ToList(), Foreground = () => 0 };
        routeManager.Start(); routeManager.Tick(true); routeManager.Reserve("fixture.exe", routeManager.Resolve("2"));
        live.Add(handles[0]); routeManager.Tick(true); routeManager.Tick(true);
        live.Add(handles[1]); routeManager.Tick(true);
        check(routeManager.Windows.First().Desk == "2" && routeManager.Windows.Last().Desk == "5",
            "explicit launch beats an app-wide destination only for the initial window");
        routeManager.Command(["pause"]);

        var specific = new Store(Path.Combine(root, "launch-title"));
        Store.Atomic(specific.Config, route.Replace("windows='all'", "title='" + Native.Title(handles[0]) + "'"));
        live.Clear();
        var titled = new Manager(specific) { Testing = true, Displays = () => [display], Enumerate = () => live.ToList(), Foreground = () => 0 };
        titled.Start(); titled.Tick(true); titled.Reserve("fixture.exe", titled.Resolve("2"));
        live.Add(handles[0]); titled.Tick(true);
        check(titled.Windows.Single().Desk == "5", "a title-specific destination takes priority over a workspace launch");
        titled.Command(["pause"]);
        var remembered = Enumerable.Range(0, 2).Select(i => new { workspace = "1", frame = display.Area, title = "test-" + i });
        var candidates = new[] { new { slot = 1, route = "1", pool = 1, frame = display.Area, title = "test-0" } };
        var pairs = Core.Call<uint[][]>(new { op = "claim", remembered, candidates, pools = new[] { 0, 1 } });
        check(pairs.Length == 1 && pairs[0][1] == 1, "a matching title on a different display cannot override a per-display numbered route");
        check(Manager.RegisteredPath(@"..\notepad.exe") == null && Manager.RegisteredPath("notepad.exe") != null,
            "workspace launch accepts system executable names and rejects relative paths");
    }
}
