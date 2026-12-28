namespace Spaceman;

static partial class Verification
{
    static void VerifyLifecycle(string root, Form controller, Display spec, Action<bool, string> check)
    {
        var windows = new List<nint>();
        long now = 1000;
        nint focus = 0;
        var failures = new List<string>();
        void Expect(bool ok, string label)
        {
            if (!ok) failures.Add(label); else check(true, label);
        }
        nint Open(string text, bool fixedSize = false)
        {
            var h = controller.Invoke(() =>
            {
                var f = new Form
                {
                    Text = text,
                    Bounds = new Rectangle(180, 130, 460, 320),
                    StartPosition = FormStartPosition.Manual,
                    ShowInTaskbar = false,
                    FormBorderStyle = fixedSize ? FormBorderStyle.FixedSingle : FormBorderStyle.Sizable
                };
                f.Show(); return f.Handle;
            });
            windows.Add(h);
            return h;
        }
        void Close(nint h)
        {
            controller.Invoke(() => Control.FromHandle(h)!.Dispose());
            windows.Remove(h);
        }
        Manager Start(Store store)
        {
            var m = new Manager(store)
            {
                Testing = true,
                Displays = () => [spec],
                Enumerate = () => windows.Where(Native.IsWindowVisible).ToList(),
                Foreground = () => focus,
                Now = () => now
            };
            m.Start(); m.Tick(true); return m;
        }
        Store Seed(string name)
        {
            var store = new Store(Path.Combine(root, name));
            var h = Open("Main");
            var m = Start(store);
            m.Command(["move", "3"]); m.Tick(true);
            now += 11000; m.Tick(true);
            if (!File.Exists(Path.Combine(store.Root, "window-memory.json"))) throw new Exception("Missing fixture memory");
            m.Command(["pause"]); Close(h);
            File.Delete(store.Session);
            return store;
        }
        try
        {
            var store = new Store(Path.Combine(root, "destroy-tray"));
            var tray = Open("Tray app");
            var m = Start(store);
            var original = m.Windows.Single();
            controller.Invoke(() => Control.FromHandle(tray)!.Hide());
            m.Tick(true); m.Command(["switch", "2"]);
            Close(tray);
            for (int i = 0; i < 5; i++) m.Tick(true);
            Expect(m.Windows.Count == 0 && m.Saved.Count == 0 && !Native.IsWindow(tray),
                "a tray app may retire its hidden HWND without leaving a phantom tile or recovery record");
            var fresh = Open("Tray app"); focus = fresh;
            var before = Native.Frame(fresh);
            m.Tick(true);
            Expect(m.Windows.Single().Slot != original.Slot && m.Current.Key == "2" && m.Windows.Single().Desk == "2" &&
                !Native.Away(fresh, m.Screens) && m.Saved[(uint)fresh].Frame == before,
                "same-process tray recreation on the next workspace starts visible with a new recovery origin");
            controller.Invoke(() => Control.FromHandle(fresh)!.Hide());
            focus = 0; m.Tick(true); m.Command(["switch", "4"]);
            controller.Invoke(() => Control.FromHandle(fresh)!.Show());
            focus = fresh;
            var resumed = Start(store);
            Expect(resumed.Windows.Single().Desk == "4" && !Native.Away(fresh, resumed.Screens) &&
                resumed.ViewWindows().Single().Visible,
                "an app reopened between observations survives agent restart on the selected workspace");
            resumed.Command(["pause"]); Close(fresh); focus = 0;

            store = Seed("fixed-splash");
            var splash = Open("Splash", true);
            var launching = Start(store);
            Expect(launching.Windows.Single().Floating && launching.Windows.Single().Desk == "1" && !Native.Away(splash, launching.Screens),
                "a fixed-size splash cannot consume the remembered tile before the main window arrives");
            var main = Open("Main"); launching.Tick(true);
            Expect(launching.Windows.Single(w => w.H == main).Desk == "3" && Native.Away(main, launching.Screens),
                "a later resizable main window claims its saved tile after a fixed-size splash");
            launching.Command(["pause"]); Close(main); Close(splash);

            store = Seed("route-displacement");
            Store.Atomic(store.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='route'\nworkspace=2\n");
            main = Open("Main"); var routed = Start(store);
            var later = Open("Another window"); routed.Tick(true);
            Expect(routed.Windows.Single(w => w.H == main).Desk == "2" && routed.Windows.Single(w => w.H == later).Desk == "1" &&
                !Native.Away(later, routed.Screens), "a rule that changes the first destination cannot send a later window to the displaced workspace");
            routed.Command(["pause"]); Close(main); Close(later);

            store = Seed("launch-suppression");
            var pending = Start(store);
            pending.Reserve("fixture.exe", pending.Resolve("4"));
            main = Open("Main"); pending.Tick(true);
            later = Open("Another window"); pending.Tick(true);
            Expect(pending.Windows.Single(w => w.H == main).Desk == "4" && pending.Windows.Single(w => w.H == later).Desk == "1",
                "a pending workspace launch preempts the entire process recall instead of leaking into its second window");
            pending.Command(["pause"]); Close(main); Close(later);

            store = new Store(Path.Combine(root, "restored-memory"));
            main = Open("First"); later = Open("Second");
            var pair = Start(store);
            pair.Command(["resize", "shrink"]); pair.Tick(true);
            var split = pair.Windows.Select(w => w.TileMemory?.GetRawText()).ToArray();
            pair.Command(["switch", "2"]); pair.Tick(true);
            var restart = Start(store); now += 11000; restart.Tick(true);
            Expect(split.All(s => s != null) && restart.Windows.Select(w => w.TileMemory?.GetRawText()).SequenceEqual(split),
                "a restart with an inactive weighted split retains each parked tile's neighbor memory");
            restart.Command(["pause"]); Close(main); Close(later);
        }
        finally { foreach (var h in windows.ToArray()) if (Native.IsWindow(h)) Close(h); }
        if (failures.Count > 0) throw new Exception(string.Join(" | ", failures));
    }
}
