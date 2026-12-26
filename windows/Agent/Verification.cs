using System.Runtime.InteropServices;
using System.Text.Json;

namespace Spaceman;

static partial class Verification
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)] static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")] static extern bool CloseDesktop(nint desktop);
    public static int Run(string report)
    {
        var lines = new List<string>(); var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "test-" + Guid.NewGuid().ToString("N"));
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            lines.Add("PASS " + label);
        }
        nint desk = 0;
        List<nint> handles = [];
        Thread? thread = null;
        ApplicationContext? context = null;
        Form? controller = null;
        try
        {
            var store = new Store(root);
            var config = Core.Parse(Store.Template);
            var themes = new Store(Path.Combine(root, "themes"));
            Check(themes.Appearance == "system" && themes.LightHud == Store.WindowsLight(), "fresh profiles follow the Windows application theme");
            themes.SetAppearance("light"); themes.RefreshAppearance(false);
            Check(themes.LightHud && new Store(themes.Root).Appearance == "light", "manual light override survives dark mode and reload");
            themes.SetAppearance("dark"); themes.RefreshAppearance(true);
            Check(!themes.LightHud && new Store(themes.Root).Appearance == "dark", "manual dark override survives light mode and reload");
            themes.SetAppearance("system"); themes.RefreshAppearance(false);
            Check(config.Keys["ctrl+alt+1"] == "switch 1" && config.Desks.Length == 10, "default keymap and workspace order");
            var custom = Core.Parse(Store.Template.Replace("# \"ctrl+alt+b\"", "\"ctrl+alt+b\"") + "\n[[workspaces]]\nworkspace=\"W\"\nmonitor=\"main\"\n");
            Check(custom.Keys["ctrl+alt+b"] == "balance" && custom.Keys["ctrl+alt+w"] == "switch W", "custom binding and named workspace");
            try { Core.Parse("version=404"); throw new InvalidOperationException("Accepted invalid config"); } catch (ArgumentException) { lines.Add("PASS invalid config rejected"); }
            var rule = Core.Call<Rule>(new { op = "rule", source = "version=1\n[[rules]]\nbundle_id='demo.exe'\ntitle_contains='project'\naction='route'\nworkspace=3\n", title = "project", app = "demo.exe" });
            Check(rule.Home == "3" && rule.All, "title-specific routing");
            var spec = new Display("TEST1", new(30, 30, 1150, 690), new(0, 0, 1250, 770));
            var m = new Manager(store) { Testing = true, Enumerate = () => handles.ToList(), Displays = () => [spec] };
            m.Start(); Check(!m.S.Paused, "valid config starts tiling");
            m.Map([spec, spec with { Name = "TEST2" }]); Check(m.Active(1).Name == "6", "default secondary display");
            m.Config = Core.Parse(Store.Template.Replace("per_display_workspaces = false", "per_display_workspaces = true")); m.Map([spec, spec with { Name = "TEST2" }]);
            Check(m.Desks.Count == 20 && m.Resolve("2", 0) != m.Resolve("2", 1), "independent display pools");
            m.Config = config; m.Map([spec]);
            // Never attach, move or enumerate unrelated windows. No SwitchDesktop call.
            var desktopName = "SpacemanTest" + Guid.NewGuid().ToString("N");
            desk = CreateDesktopW(desktopName, 0, 0, 0, 0x01FF, 0);
            Check(desk != 0, "create non-interactive Win32 desktop (" + Marshal.GetLastWin32Error() + ")");
            var ready = new ManualResetEventSlim(); Exception? startup = null;
            thread = new Thread(() =>
            {
                try
                {
                    if (!SetThreadDesktop(desk)) throw new InvalidOperationException("Could not isolate desktop");
                    Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
                    context = new ApplicationContext();
                    for (int i = 0; i < 3; i++)
                    {
                        var f = new Form { Text = "Test " + i, Bounds = new Rectangle(80 + i * 25, 70 + i * 20, 400, 300), StartPosition = FormStartPosition.Manual, ShowInTaskbar = false };
                        f.Show(); handles.Add(f.Handle); controller = f;
                    }
                    ready.Set(); Application.Run(context);
                }
                catch (Exception e) { startup = e; ready.Set(); }
            })
            { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); if (!ready.Wait(5000) || startup != null) throw new Exception("Fixture startup", startup);
            VerifyHudAccess(controller!, m, Check);
            var original = handles.Select(Native.Frame).ToArray();
            m.Tick(true);
            Check(m.Windows.Count == 3, "observe three native windows");
            var debug = Core.Read<JsonElement>(m.Command(["debug"]));
            Check(debug.GetProperty("tiles").GetArrayLength() == 3 && debug.GetProperty("targets").EnumerateObject().Count() == 4 &&
                !debug.GetProperty("displays")[0].GetProperty("fullscreen_layout").GetBoolean(), "debug reports real display layout and directional targets");
            Check(handles.Select(Native.Frame).Distinct().Count() == 3 && m.Windows.All(w => w.Target?.Near(Native.Frame(w.H)) == true), "apply actual DWM-adjusted tiling");
            var a = m.Windows[0]; a.Recent = ++m.S.Stamp;
            m.Command(["resize", "shrink"]);
            var beforeSuspend = handles.Select(Native.Frame).ToArray();
            var treeBefore = Core.Encode(m.S.Get("1").Tree!);
            var initialPreview = m.ViewWindows();
            Check(initialPreview.All(w => w.PreviewFrame != null) && initialPreview.Select(w => w.PreviewIndex).Distinct().Count() == 3 &&
                initialPreview.Sum(w => w.PreviewFrame!.Value.Width * w.PreviewFrame!.Value.Height) == 1500 * 1100 &&
                initialPreview.Any(w => w.PreviewFrame!.Value.Width != 750) && Core.Encode(m.S.Get("1").Tree!) == treeBefore,
                "normalized Rust HUD preview preserves resized split weights and leaves the live tree untouched");
            Native.Park(handles[1]); m.Tick(true);
            Check(m.Windows[1].Minimized && m.S.Get("1").BeforeSuspend != null, "manual minimize reserves the nested split");
            Check(m.ViewWindows().Count(w => w.PreviewFrame != null) == 2 && m.ViewWindows().Single(w => w.Minimized).PreviewFrame == null,
                "manually minimized apps stay selectable without becoming ghost tiles in the layout");
            Native.Restore(handles[1]); m.Tick(true);
            Check(handles.Select((h, i) => Native.Frame(h).Near(beforeSuspend[i])).All(x => x) && Core.Encode(m.S.Get("1").Tree!) == treeBefore, "unminimize restores exact split weights and slots");
            m.Command(["balance"]);
            var initial = a.Frame; m.Command(["layout"]); Check(!a.Frame.Near(initial), "flip root axis");
            initial = a.Frame; m.Command(["resize", "shrink"]); Check(!a.Frame.Near(initial), "resize split");
            m.Command(["balance"]); Check(a.Frame.Near(initial), "balance split");
            m.Command(["fullscreen"]); Check(m.Windows.All(w => w.Frame.Near(spec.Area)), "fullscreen stack");
            m.Command(["fullscreen"]);
            m.Command(["float"]); Check(a.Floating, "float tile"); m.Command(["pin"]); Check(a.Pinned, "pin floating window");
            m.Command(["switch", "2"]); Check(!Native.Away(a.H, m.Screens) && handles.Skip(1).All(h => Native.Outside(h, m.Screens) && !Native.IsIconic(h)), "park off-screen without minimizing or disturbing pinned windows");
            Check(store.ReadRecovery().Count(x => x.Parked) == 2, "durable parked entries");
            m.Command(["switch", "1"]); Check(handles.All(h => !Native.IsIconic(h)), "restore inactive windows");
            m.Command(["pin"]); m.Command(["float"]); Check(!a.Floating, "unpin and retile");
            var sibling = m.Windows[1];
            m.Command(["point-at", sibling.Slot.ToString(), "float"]);
            Check(sibling.Floating && !a.Floating, "pointer action affects only the selected sibling");
            m.Command(["selected", sibling.Slot.ToString(), "float"]);
            try { m.Command(["selected", "4294967295", "float"]); throw new Exception("stale selection accepted"); }
            catch (ArgumentException) { Check(!sibling.Floating && !a.Floating, "closed switcher target cannot redirect an action"); }
            a.Recent = ++m.S.Stamp;
            Store.Atomic(store.Config, Store.Template.Replace("scratchpad = false", "scratchpad = true"));
            m.Tick(true);
            m.Command(["scratchpad", "mark"]); Check(a.Scratch && Native.Away(a.H, m.Screens), "mark scratchpad");
            m.Command(["scratchpad", "toggle"]); Check(!Native.IsIconic(a.H), "summon scratchpad");
            m.Command(["scratchpad", "mark"]); Check(!a.Scratch, "unmark scratchpad");
            m.Tick(true);

            m.Command(["move-direction", "right"]);
            Check(m.Windows.Select(w => w.Frame).Distinct().Count() == 3, "directional tile move preserves all tiles");
            Store.Atomic(store.Config, "version=81");
            m.Tick(true);
            Check(m.Config.Lab("scratchpad") && m.Error.Contains("Invalid config"), "invalid live edit retains working configuration");
            Store.Atomic(store.Config, Store.Template.Replace("dwindle", "columns").Replace("inner = 0", "inner = 12"));
            m.Tick(true);
            Check(m.Windows.All(w => w.Frame.Height == spec.Area.Height) && m.Windows.Sum(w => w.Frame.Width) == spec.Area.Width - 24, "live columns layout with inner gaps");
            a.Recent = ++m.S.Stamp;
            m.Command(["move", "3"]); Check(a.Desk == "3" && Native.Away(a.H, m.Screens), "move without following");
            m.Save(true);
            var second = new Manager(store) { Testing = true, Enumerate = () => handles.ToList(), Displays = () => [spec] };
            var parkedPositions = handles.Select(Native.Frame).ToArray();
            second.Start();
            Check(handles.Select((h, i) => Native.Frame(h).Near(parkedPositions[i])).All(x => x) && second.Saved.Count == m.Saved.Count &&
                Native.Outside(a.H, second.Screens), "a valid crash restart keeps original recovery records without briefly revealing inactive windows");
            second.Tick(true); Check(second.Windows.Any(w => w.Desk == "3" && w.Slot == a.Slot), "restore slot identity and workspace");
            second.Command(["pause"]); Check(handles.Select((h, i) => !Native.IsIconic(h) && Native.Frame(h).Near(original[i])).All(x => x) && second.Saved.Count == 0, "pause after a simulated crash restores every original position");
            Check(!File.ReadAllText(store.Session).Contains("Test 0") && !File.ReadAllText(Path.Combine(root, "journal.jsonl")).Contains("Test 0"), "title-free state and journal");
            var trial = handles[1];
            var initialNormal = Native.Normal(trial);
            Check(Native.Show(trial, 3, () => Native.IsZoomed(trial)), "maximize test window");
            second.Command(["resume"]);
            Check(!Native.IsZoomed(trial), "tile maximized window");
            Native.Park(handles[2]); second.Tick(true);
            second.Command(["pause"]);
            Check(Native.IsZoomed(trial) && Native.Normal(trial).Near(initialNormal), "restore maximized status and normal bounds");
            Check(Native.IsIconic(handles[2]), "preserve manual minimization");
            Check(second.Suggest().Count > 0, "onboarding plan");

            foreach (var h in handles) Native.Restore(h);
            var conflict = new Manager(new Store(Path.Combine(root, "hotkeys"))) { Testing = true, Displays = () => [spec], Enumerate = () => handles.ToList() };
            conflict.Start(); conflict.Tick(true);
            conflict.Bind = _ => new BindingResult(false, "Shortcut unavailable: simulated");
            conflict.RegisterBindings();
            Check(conflict.S.Paused && conflict.Saved.Count == 0 && handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(ok => ok),
                "shortcut registration failure pauses and restores all fixture windows");
            controller!.Invoke(() =>
            {
                using var keyboard = new Keyboard(_ => { });
                using var other = new Keyboard(_ => { });
                var map = config with { Keys = new() { { "ctrl+alt+shift+f21", "focus left" }, { "ctrl+alt+shift+f22", "focus right" } }, Swipe = false };
                var occupied = map with { Keys = new() { { "ctrl+alt+shift+f22", "focus up" } } };
                Check(other.Register(occupied).Active && !keyboard.Register(map).Active, "real Windows hotkey conflict rejects a partial plan");
                other.Clear();
                Check(other.Register(map).Active, "no partial hotkeys left registered after conflict");
                var invalidPlan = map with { Keys = new() { { "ctrl+alt+unavailable", "focus up" } } };
                Check(other.Register(invalidPlan) is { Active: true, Error.Length: > 0 } && !keyboard.Register(occupied).Active,
                    "unmappable replacement preserves existing registrations");
            });
            var blockedFrame = Native.Frame(trial);
            var blocked = new Original((uint)trial, Environment.ProcessId, Native.Identity(Environment.ProcessId)!.Value.Birth, blockedFrame, false, false, Native.Normal(trial));
            controller.Invoke(() => ((Form)Control.FromHandle(trial)!).MinimumSize = new Size(blockedFrame.Width + 180, 200));
            conflict.Saved.Add(blocked.Handle, blocked);
            Store.Atomic(conflict.Store.Recovery, Core.Encode(conflict.Saved.Values));
            conflict.Restore("test", 50);
            Check(conflict.Saved.Count == 1 && conflict.Store.ReadRecovery().Count == 1, "wrong restored size retains durable recovery entry");
            controller.Invoke(() => ((Form)Control.FromHandle(trial)!).MinimumSize = Size.Empty);
            conflict.Restore("test", 2000);
            Check(conflict.Saved.Count == 0 && conflict.Store.ReadRecovery().Count == 0 && Native.Frame(trial).Near(blockedFrame), "recovery retries once size constraint clears");
            VerifyModals(root, controller!, handles, spec, Check);
            VerifyLifecycle(root, controller!, spec, Check);
            VerifyHosted(root, handles, controller!, spec, Check);
            VerifyLaunches(root, handles, spec, Check);
            VerifyRegressions(root, desk, controller!, handles, spec, Check);
            VerifyReturnState(root, controller!, handles, spec, Check);
            VerifyTouchReports(root, spec, handles, Check);
            VerifyDisplayPower(root, controller!, handles, spec, Check);
            VerifyDisplayPolicy(root, handles, spec, Check);
            VerifyPoolMigration(root, handles, spec, Check);
            VerifyDisplayedPin(root, handles, spec, Check);
            VerifyDisplays(root, handles, spec, Check);
            VerifyDirections(root, handles, spec, Check);
            VerifySwitches(root, handles, spec, Check);
            VerifySwitcherActions(root, handles, spec, Check);
            VerifyReturn(root, handles, spec, controller!, Check);
            VerifySwitchLanding(root, spec, controller!, Check);
            VerifyActivation(root, handles, spec, Check);
            VerifyFocusLag(root, handles, spec, Check);
            VerifyParking(root, handles, spec, Check);
            VerifyOmissions(root, handles, spec, controller!, Check);
            VerifyStaleParking(root, handles, spec, controller!, Check);
            VerifyRecovery(root, handles, spec, controller!, Check);
            VerifyProbes(root, handles, spec, Check);
            VerifyDesktops(root, handles, spec, Check);
            VerifyParkedRules(root, handles[0], spec, Check);
            VerifyPointer(root, handles, spec, Check);
            VerifyPointerFollow(root, handles, spec, Check);
            VerifyTabMenus(root, controller!, spec, Check);
            VerifySetup(root, handles, spec, controller!, Check);
            if (Environment.GetEnvironmentVariable("SPACEMAN_TEST_CHROME") == "1")
                VerifyChrome(root, desktopName, desk, handles, spec, Check);
            var bindingStore = new Store(Path.Combine(root, "bindings"));
            var binding = new Manager(bindingStore) { Testing = true, Displays = () => [spec], Enumerate = () => handles.ToList(), Foreground = () => handles[0] };
            binding.Start(); binding.Tick(true);
            var oldSlot = binding.Windows[0].Slot;
            binding.Command(["resize", "shrink"]);
            var oldTree = Core.Encode(binding.S.Get("1").Tree!);
            var oldHandle = handles[0]; var oldTarget = Native.Frame(oldHandle);
            var recovery = binding.Saved[(uint)oldHandle];
            controller!.Invoke(() => ((Form)Control.FromHandle(oldHandle)!).Close());
            handles.RemoveAt(0);
            binding.Tick(true);
            Check(binding.Windows.Any(w => w.Slot == oldSlot && w.Suspended) && Core.Encode(binding.S.Get("1").Tree!) == oldTree, "hold a disappearing native binding through an incomplete observation");
            controller.Invoke(() =>
            {
                var f = new Form { Text = "Replacement", StartPosition = FormStartPosition.Manual, Bounds = oldTarget.Rect, ShowInTaskbar = false };
                f.Show(); handles.Insert(0, f.Handle);
            });
            Native.Place(handles[0], oldTarget);
            binding.Tick(true);
            Check(binding.Windows.Count == 3 && binding.Windows.Single(w => w.Slot == oldSlot).H == handles[0] && Core.Encode(binding.S.Get("1").Tree!) == oldTree, "native handle replacement keeps slot, nesting and weight");
            Check(binding.Saved[(uint)handles[0]].Frame == recovery.Frame && !binding.Saved.ContainsKey((uint)oldHandle), "replacement atomically transfers original recovery frame");
            binding.Command(["pause"]);
            Check(Native.Frame(handles[0]).Near(recovery.Frame), "pause restores the replacement window");
            var launchStore = new Store(Path.Combine(root, "launch"));
            long ticks = 2000;
            var staged = new Manager(launchStore) { Testing = true, Displays = () => [spec], Enumerate = () => [], Now = () => ticks };
            staged.Start();
            staged.Reserve("slow.exe", staged.Current); staged.Reserve("fixture.exe", staged.Current);
            staged.Tick(true);
            var expected = staged.Placeholders().Single(p => p.App == "fixture.exe").Frame;
            Check(staged.Placeholders().Length == 2 && staged.Windows.Count == 0 && staged.Saved.Count == 0, "ordered launch slots reserve geometry without creating fake windows");
            staged.Enumerate = () => [handles[0]]; staged.Tick(true);
            Check(staged.Placeholders().Length == 1 && Native.Frame(handles[0]).Near(expected), "faster second app lands in its reserved split");
            var savedSlots = Core.Call<uint[]>(new { op = "validate-tree", tree = staged.S.Get("1").Tree });
            Check(savedSlots.SequenceEqual([staged.Windows[0].Slot]) && !File.ReadAllText(launchStore.Session).Contains("slow.exe"), "launch placeholders never enter durable layout state");
            ticks += 15001; staged.Tick(true);
            Check(staged.Placeholders().Length == 0 && Native.Frame(handles[0]).Near(spec.Area), "unclaimed launch reservations expire after 15 seconds");
            var frameBefore = staged.Windows.Single().Frame;
            staged.Windows.Single().Frame = frameBefore with { X = frameBefore.X + 80 };
            staged.Diagnostics(); ticks += 2900; staged.Diagnostics();
            var diagnosticPath = Path.Combine(launchStore.Root, "journal.jsonl");
            Check(!File.ReadAllText(diagnosticPath).Contains("misplaced"), "short-lived layout disagreement stays out of doctor");
            ticks += 200; staged.Diagnostics();
            staged.Windows.Single().Frame = frameBefore;
            ticks += 300; staged.Diagnostics();
            var events = File.ReadLines(diagnosticPath).Where(row => row.Contains("misplaced")).Select(row => Core.Read<JsonElement>(row).GetProperty("state").GetString());
            Check(events.SequenceEqual(["begin", "end"]), "persistent misplacement records begin and end in doctor");
            staged.Command(["pause"]);
            var memoryStore = new Store(Path.Combine(root, "recall"));
            long clock = 100;
            Manager RecallManager() => new Manager(memoryStore) { Testing = true, Displays = () => [spec], Enumerate = () => handles.ToList(), Now = () => clock };
            foreach (var h in handles) Native.Restore(h);
            var remember = RecallManager();
            remember.Start(); remember.Tick(true);
            remember.Windows[0].Recent = ++remember.S.Stamp;
            remember.Command(["move", "4"]);
            clock += 10001; remember.Tick(true);
            string memoryFile = Path.Combine(memoryStore.Root, "window-memory.json");
            Check(File.Exists(memoryFile) && !File.ReadAllText(memoryFile).Contains("Test 0"), "settled placements are protected in a separate user-scoped file");
            remember.Command(["pause"]);
            File.Delete(memoryStore.Session);
            handles.Reverse();
            var recall = RecallManager();
            recall.Start(); recall.Tick(true);
            Check(recall.Windows.Count == 3 && recall.Windows.Single(w => w.Desk == "4").H == handles[2] && Native.Away(handles[2], recall.Screens), "matching restores a multi-window app in reverse enumeration order");
            Check(!Core.Encode(recall.Snapshot()).Contains("Test 0") && !File.ReadAllText(memoryStore.Session).Contains("Test 0") &&
                  !File.ReadAllText(Path.Combine(memoryStore.Root, "journal.jsonl")).Contains("Test 0"), "multi-window title matching stays out of IPC, workspace state and journal");
            recall.Command(["pause"]); handles.Reverse();
            Store.Atomic(memoryStore.Session, Core.Encode(new { next = 2, decks = new Dictionary<string, object> { { "1", new { tree = new { root = new { Leaf = 1 } } } } } }));
            Store.Atomic(memoryFile, "{}");
            var invalid = RecallManager(); invalid.Start();
            Check(invalid.S.Next == 1 && Directory.GetFiles(memoryStore.Root, "workspace-state.json.corrupt-*").Length == 1, "invalid layout is quarantined independently of malformed recall memory");
            var gestures = new List<int>();
            for (int i = 0; i < 7; i++)
            {
                double pos = 0.75 - i * .055;
                var result = Core.Call<Gesture>(new { op = "gesture", at = 1 + i * .03, points = new[] { new[] { pos, 0.3 }, new[] { pos, 0.5 }, new[] { pos, 0.7 } }, fingers = 3, percent = 15, scrub = false });
                if (result.Steps is int step) gestures.Add(step);
            }
            Check(gestures.SequenceEqual([1]), "three-finger swipe advances once");
            var view = new View(m.Current, m.Desks.ToArray(), [m.Current.Key], m.Screens, [], false, "", config, null, 0, null);
            controller!.Invoke(() =>
            {
                using var ui = new SettingsWindow(store, view, _ => { });
                foreach (var pane in new[] { "general", "layout", "shortcuts", "workspaces", "rules", "labs", "activity", "config" })
                {
                    ui.Open(pane); ui.Status(view, ""); ui.PerformLayout();
                    if (pane == "general" || pane == "layout")
                    {
                        using var bmp = new Bitmap(ui.Width, ui.Height);
                        ui.DrawToBitmap(bmp, new Rectangle(0, 0, ui.Width, ui.Height));
                        bmp.Save(Path.Combine(root, pane + ".png"));
                    }
                }
                var draft = ui.Controls.OfType<FlowLayoutPanel>().SelectMany(c => c.Controls.OfType<TextBox>()).Single(t => t.Multiline);
                draft.AppendText("\r\n# draft");
                ui.Recolor(true);
                bool lightWindow = ui.BackColor.GetBrightness() > .85f && draft.ForeColor.GetBrightness() < .3f;
                ui.Recolor(false);
                Check(lightWindow && ui.BackColor.GetBrightness() < .3f && draft.ForeColor.GetBrightness() > .8f &&
                    draft.Text.EndsWith("# draft") && !draft.IsDisposed, "settings recolors without discarding an unsaved configuration");
                ui.Open("spaceman://features/single-window-height"); Check(ui.Page == "Layout", "feature link resolves to the layout pane");
                ui.Open("spaceman://labs/window-overlay"); Check(ui.Page == "Labs", "Lab link resolves to the Labs pane");
                var first = new ViewWindow(5, 1, "editor.exe", view.Current.Key, spec.Area with { Width = 560 }, false, false, false, true, 5);
                var sample = view with
                {
                    Screens = [spec],
                    Windows = [first,first with {Slot=7,Recent=4,Frame=spec.Area with {X=610,Width=560}},
                    first with{Slot=8,App="browser.exe",Recent=3,Desk="2",Visible=false,Frame=spec.Area}]
                };
                VerifyHover(sample, Check);
                VerifyFrames(sample, Check);

                using var hud = new WorkspaceHud();
                hud.Build(sample, 0, false, 1, true);
                Check(hud.Presented && hud.Visible && hud.Row.Count == 2 && hud.Row[0].Apps.Length == 1, "nonactivating HUD surface presents a single icon for duplicate windows");
                var hit = hud.Hit(new PointF(hud.Row[0].IconX + 4, 22));
                Check(hit.app?.Slot == 5 && hud.Hit(new PointF(hud.Row[1].Bounds.X + 10, 22)).cell?.Desk.Name == "2" && hud.Hit(new PointF(-1, 5)).cell == null, "HUD hit testing distinguishes app, workspace and margin");
                string[] picked = [];
                using var picker = new Picker(sample, false, cmd => picked = cmd); picker.Show(); picker.PerformLayout();
                using (var bmp = new Bitmap(picker.Width, picker.Height)) { picker.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height)); bmp.Save(Path.Combine(root, "picker.png")); }
                picker.HandleKey(Keys.Tab); picker.HandleKey(Keys.M);
                Check(picked.SequenceEqual(["selected", "8", "bring"]), "switcher cycles distinct apps and brings exact slot");
                using var byDesk = new Picker(sample, false, cmd => picked = cmd); byDesk.Show();
                byDesk.HandleKey(Keys.D2); byDesk.HandleKey(Keys.Enter);
                Check(picked.SequenceEqual(["switch-target", "2"]), "keyboard workspace selection");
                using var card = new WindowOverlay(cmd => picked = cmd, () => themes.LightHud); card.Present(sample, first, 1.5f);
                using (var image = card.ImageAt()) image.Save(Path.Combine(root, "window-overlay.png"));
                Check(card.Presented && card.Items.Any(i => i.Text == "2") && card.Items.Any(i => i.Text == "→"), "action card renders workspace destinations and directional controls");
                var demo = sample with { Windows = Enumerable.Range(0, 7).Select(i => first with { Slot = (uint)(90 + i), Pid = 0, App = "example" + i + ".exe", Desk = new[] { "1", "1", "1", "2", "2", "3", "5" }[i] }).ToArray() };
                string[] apps = { "notepad.exe", "..\\explorer.exe", "calc.exe", "winver.exe", "Taskmgr.exe", "mstsc.exe", "charmap.exe" };
                for (int i = 0; i < apps.Length; i++)
                {
                    var path = Path.Combine(Environment.SystemDirectory, apps[i]);
                    using var appIcon = File.Exists(path) ? Effects.AppIcon(path) : null;
                    Effects.ExampleIcon((uint)(90 + i), 0, appIcon ?? SystemIcons.Information);
                }
                VerifyDeskOverlay(root, sample, demo, Check);
                VerifyAltTab(root, sample, Check);
                VerifyLinks(root, sample, Check);
                VerifyPreviews(root, demo, Check);
                VerifyHudMotion(root, demo, Check);
                VerifyHudTransitions(root, demo, Check);
                VerifyNotice(root, demo, Check);
                VerifyLaunchCards(root, Check);
                VerifyRuleMenu(demo, Check);
                using (var tray = new ContextMenuStrip())
                {
                    string choice = "";
                    TrayDesks.Add(tray, demo, key => choice = key);
                    var entries = tray.Items.OfType<TrayDesks.Entry>().ToArray();
                    Check(entries.Select(e => e.Desk.Key).SequenceEqual(["1", "2", "3", "4", "5"]) && entries[0].Checked &&
                        entries[0].Apps.Count == 3 && entries[0].ShortcutKeyDisplayString == "Ctrl+Alt+1" && entries[3].Text!.Contains("Empty"),
                        "tray shows active and occupied groups, shortcut hints and one empty workspace");
                    tray.Show(new Point(50, 60)); tray.PerformLayout();
                    foreach (bool bright in new[] { true, false })
                    {
                        TrayDesks.ApplyTheme(tray, bright);
                        using var image = new Bitmap(tray.Width, tray.Height);
                        tray.DrawToBitmap(image, new Rectangle(0, 0, tray.Width, tray.Height));
                        image.Save(Path.Combine(root, bright ? "tray-light.png" : "tray-dark.png"));
                        Check((image.GetPixel(4, 3).GetBrightness() > .5f) == bright, "tray app menu renders in " + (bright ? "light" : "dark") + " mode");
                    }
                    ((ToolStripMenuItem)tray.Items[5]).DropDownItems[0].PerformClick();
                    Check(choice == "6", "additional empty workspaces remain selectable in the tray");
                    tray.Close();
                }
                using (var tray = new ContextMenuStrip())
                {
                    var more = sample with
                    {
                        Screens = [spec, spec with { Name = "second" }],
                        Active = ["1", "7"],
                        Desks = sample.Desks.Select((d, i) => i >= 5 ? d with { Display = 1 } : d).ToArray()
                    };
                    TrayDesks.Add(tray, more, _ => { });
                    var entries = tray.Items.OfType<TrayDesks.Entry>().ToArray();
                    Check(entries.Select(e => e.Desk.Key).SequenceEqual(["1", "2", "3", "7"]) && entries[0].Apps.Count == 1 && entries[3].Checked,
                        "tray deduplicates repeated apps and keeps only the active empty desk on an unused display");
                }
                hud.Build(demo, 0, false, 2, true);
                using (var image = hud.ImageAt())
                {
                    image.Save(Path.Combine(root, "workspace-hud.png"));
                    Check(image.GetPixel(50, 61).A > 230 && image.GetPixel(49, 49).A < 135 &&
                        image.GetPixel(66, 74).R >= 44, "workspace strip and active selection retain rounded corners and straight sides at 200 percent");
                }
                Check(hud.Row.Count == 4 && hud.Row[0].Apps.Length == 3 && hud.Row[1].Apps.Length == 2 && hud.Presented, "app groups maintain workspace order at 200 percent DPI");
                Check(!card.IsLight && !hud.IsLight, "both overlay surfaces start dark under dark Windows app mode");
                themes.RefreshAppearance(true);
                card.Recolor(themes.LightHud);
                hud.Build(demo, 0, themes.LightHud, 2, true);
                using (var image = card.ImageAt())
                {
                    image.Save(Path.Combine(root, "window-light.png"));
                    Check(image.GetPixel(image.Width / 2, 40).R > 230 && card.IsLight && card.Presented, "open window action card repaints in light mode without closing");
                }
                using (var image = hud.ImageAt())
                    Check(image.GetPixel(image.Width / 2, 52).R > 230 && hud.IsLight && hud.Presented, "open app strip repaints in light mode without closing");
                themes.RefreshAppearance(false);
                card.Recolor(themes.LightHud);
                hud.Recolor(themes.LightHud);
                Check(!card.IsLight && !hud.IsLight && card.Visible && hud.Visible, "system mode switches both live overlays back to dark");
                hud.Recolor(true);
                using (var image = hud.ImageAt()) image.Save(Path.Combine(root, "workspace-light.png"));
                hud.Dismiss(true);
                var pin = card.Items.First(i => i.Text == "Pin");
                card.Pick(new PointF(pin.Box.X + 8, pin.Box.Y + 10));
                Check(!card.Visible && picked.SequenceEqual(["point-at", "5", "pin"]), "nonactivating overlay targets pointer slot and dismisses");
                using var effects = new Effects();
                var disabled = demo with { Config = demo.Config with { Hud = false } };
                effects.Update(disabled, true);
                Check(!effects.HudStatus().Contains("\"visible\":true"), "disabled automatic HUD keeps workspace switches quiet");
                effects.Update(disabled, false, true);
                Check(effects.HudStatus().Contains("\"visible\":true"), "manual HUD preview works independently of automatic display");
                effects.Hide();
                ui.Close();
            });
            lines.Add("PASS settings panes, switcher and overlay on isolated desktop");
            var valid = new Original((uint)handles[0], Environment.ProcessId, Native.Identity(Environment.ProcessId)!.Value.Birth, original[0], false, false);
            Store.Atomic(store.Recovery, "[" + Core.Encode(valid) + ",null,{}]");
            Check(store.ReadRecovery().Count == 1 && Directory.GetFiles(root, "*.corrupt-*.json").Length == 1, "salvage valid recovery records and quarantine corrupt input");
            Store.Atomic(store.Recovery, "{}");
            try { store.ReadRecovery(); throw new Exception("invalid recovery accepted"); }
            catch (InvalidOperationException) { Check(File.ReadAllText(store.Recovery) == "{}", "invalid recovery object stays untouched"); }
            Store.Atomic(store.Recovery, "[]");
            Environment.SetEnvironmentVariable("SPACEMAN_CONFIG", store.Config);
            var raw = File.ReadAllText(store.Config);
            Core.Call<bool>(new { op = "rebind", source = raw, old = "ctrl+alt+j", key = "ctrl+alt+f3", command = "focus down" });
            var rebound = Core.Parse(File.ReadAllText(store.Config));
            Check(!rebound.Keys.ContainsKey("ctrl+alt+j") && rebound.Keys["ctrl+alt+f3"] == "focus down", "shortcut editor saves through locked TOML writer");
            string ruleSource = File.ReadAllText(store.Config) + "\n# Keep title rule\n[[rules]]\nbundle_id='hud.exe'\ntitle='private'\naction='float'\n";
            Store.Atomic(store.Config, ruleSource);
            Core.Call<bool>(new { op = "hud-rule", source = ruleSource, app = "hud.exe", action = "route", workspace = "3" });
            var routed = File.ReadAllText(store.Config);
            Check(Core.Call<Rule>(new { op = "rule", source = routed, app = "hud.exe", title = "" }).Home == "3", "HUD creates a workspace rule");
            Core.Call<bool>(new { op = "hud-rule", source = routed, app = "hud.exe", action = "pin" });
            var pinned = File.ReadAllText(store.Config);
            Check(pinned.Contains("# Keep title rule") && Core.Call<Rule>(new { op = "rule", source = pinned, app = "hud.exe", title = "private" }).Kind == "Float" && Core.Call<Rule>(new { op = "rule", source = pinned, app = "hud.exe", title = "" }).Kind == "Pin", "HUD updates the app rule without replacing title overrides");
            try { Core.Call<bool>(new { op = "hud-rule", source = routed, app = "hud.exe", action = "tile" }); throw new Exception("stale config accepted"); }
            catch (ArgumentException) { Check(File.ReadAllText(store.Config) == pinned, "HUD rejects stale writes"); }
            var pinnedRule = Core.Call<HudRule>(new { op = "hud-rule", source = pinned, app = "HUD.exe", action = "inspect" });
            Check(pinnedRule.Kind == "pin" && pinnedRule.Home == null && HudRules.Choices("hud.exe", "1", pinnedRule, false)[1].Action == "float",
                "HUD reads the app-wide rule case-insensitively and offers Unpin to floating");
            Core.Call<bool>(new { op = "hud-rule", source = pinned, app = "hud.exe", action = "clear" });
            var cleared = File.ReadAllText(store.Config);
            Check(cleared.Contains("# Keep title rule") && Core.Call<Rule>(new { op = "rule", source = cleared, app = "hud.exe", title = "private" }).Kind == "Float" &&
                Core.Call<Rule>(new { op = "rule", source = cleared, app = "hud.exe", title = "ordinary" }).Kind == null,
                "clearing a checked HUD rule preserves earlier title overrides and comments");
            var decorated = pinned.Replace("hud = true", "hud = true # stay here");
            Store.Atomic(store.Config, decorated);
            Core.Call<bool>(new { op = "hud-enabled", source = decorated, enabled = false });
            var quiet = File.ReadAllText(store.Config);
            Check(!Core.Parse(quiet).Hud && quiet.Contains("hud = false # stay here") && quiet.Contains("# Keep title rule"),
                "tray preference edits only the HUD setting and keeps comments and rules");
            try { Core.Call<bool>(new { op = "hud-enabled", source = decorated, enabled = true }); throw new Exception("overwrote concurrent edits"); }
            catch (ArgumentException) { Check(File.ReadAllText(store.Config) == quiet, "tray HUD edits reject stale configuration"); }
            controller!.Invoke(() => VerifySettings(store, view, Check));
            controller.Invoke(() => VerifyRecorder(store, view, Check));
            VerifyJournal(store, spec, Check);
            controller.Invoke(() => VerifyActivity(store, view, Check));
            VerifyActivityWorker(store, view, controller, Check);
            VerifyReleases(store, spec, Check).GetAwaiter().GetResult();
            lines.Add("All checks passed."); return 0;
        }
        catch (Exception e) { lines.Add("FAIL " + e); return 1; }
        finally
        {
            if (controller != null && context != null && thread?.IsAlive == true)
            {
                controller.BeginInvoke(() => context.ExitThread()); thread.Join(2000);
            }
            if (desk != 0) CloseDesktop(desk);
            File.WriteAllLines(report, lines);
        }
    }
}
