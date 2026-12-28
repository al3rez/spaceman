namespace Spaceman;

static partial class Verification
{
    static void VerifySetup(string root, List<nint> handles, Display screen, Form controller, Action<bool, string> check)
    {
        var path = Path.Combine(root, "first-run");
        List<nint> active = handles.ToList();
        var original = handles.Select(Native.Frame).ToArray();
        bool Unchanged() => handles.Select((h, i) => Native.Frame(h).Near(original[i]) && !Native.IsIconic(h)).All(x => x);
        Manager New(string where) => new(new Store(where)) { Testing = true, Displays = () => [screen], Enumerate = () => active.ToList(), Foreground = () => 0 };
        var first = New(path);
        first.Start(setup: true); first.Tick(true);
        var initial = first.PreviewSetup();
        check(initial.First && initial.Paused && initial.Rows.Length == 3 && initial.Rows.All(r => r.Lock == "") &&
            !Core.Encode(initial).Contains("Test 0") && first.Saved.Count == 0 && Unchanged(),
            "fresh interactive setup inventories open apps before any native write, without titles");
        first.Command(["quit"]);
        var m = New(path); m.Start(setup: true); m.Tick(true);
        check(!m.Store.Fresh && m.S.SetupPending && m.S.Paused && Unchanged(), "closing the tour preserves a paused first run across restarts");
        var plan = m.PreviewSetup();
        Dictionary<uint, string> Tiles(SetupPlan p) => p.Rows.Where(w => w.Lock == "").ToDictionary(w => w.Slot, w => w.Target);
        var changes = Tiles(plan);
        changes[plan.Rows[0].Slot] = "2"; changes[plan.Rows[1].Slot] = "float"; changes[plan.Rows[2].Slot] = "1";
        active.RemoveAt(0);
        try { m.AcceptSetup(plan.Token, changes); throw new Exception("Applied stale setup"); }
        catch (ArgumentException) { check(m.S.Paused && Unchanged(), "a window leaving the preview invalidates all proposed moves"); }
        active = handles.ToList();
        plan = m.PreviewSetup();
        try { m.AcceptSetup(plan.Token, new(changes) { { 200, "1" } }); throw new Exception("Unexpected slot accepted"); }
        catch (ArgumentException) { check(m.S.Paused && Unchanged(), "unlisted setup slots cannot receive assignments"); }
        m.Bind = _ => new(false, "Blocked chord");
        try { m.AcceptSetup(plan.Token, changes); throw new Exception("Shortcut failure ignored"); }
        catch (ArgumentException e)
        {
            check(m.S.Paused && m.S.SetupPending && Unchanged() && e.Message.Contains("Blocked chord"),
            "shortcut refusal keeps setup paused and leaves the original desktop intact");
        }
        m.Bind = null;
        var source = File.ReadAllText(m.Store.Config);
        m.AcceptSetup(plan.Token, changes);
        check(!m.S.Paused && !m.S.SetupPending && m.Windows[0].Desk == "2" && Native.Away(handles[0], m.Screens) &&
            m.Windows[1].Floating && m.Windows[2].Desk == "1" && !m.Windows[2].Floating &&
            Native.Frame(handles[2]).Near(screen.Area) && File.ReadAllText(m.Store.Config) == source,
            "per-window choices for one app apply exactly once without routing rules");
        m.Command(["switch", "2"]); m.Command(["undo"]);
        check(m.S.Paused && m.S.SetupPending && m.Saved.Count == 0 && m.Windows.All(w => w.Desk == "1" && !w.Floating) && Unchanged(),
            "Undo and restore returns original frames, slots and pending setup after a practice switch");
        var third = New(path); third.Start(); var skipped = third.PreviewSetup(); third.AcceptSetup(skipped.Token, [], true);
        check(!third.S.Paused && !third.S.SetupPending && third.Windows.All(w => w.Desk == "1") && handles.All(h => !Native.Away(h, third.Screens)),
            "Skip starts automatic tiling without accepting suggested destinations");
        third.Command(["resize", "shrink"]);
        var split = Core.Encode(third.S.Get("1").Tree!);
        var actual = handles.Select(Native.Frame).ToArray();
        var rerun = third.PreviewSetup(); third.AcceptSetup(rerun.Token, changes); third.Command(["undo"]);
        check(!third.S.Paused && split == Core.Encode(third.S.Get("1").Tree!) && handles.Select((h, i) => actual[i].Near(Native.Frame(h))).All(x => x),
            "rerunning setup while active restores the previous split weights on undo");
        third.Command(["pause"]);
        var direct = New(Path.Combine(root, "setup-direct")); direct.Start(setup: true); direct.Command(["resume"]);
        check(!direct.S.SetupPending && !direct.S.Paused, "direct resume clears the pending tour without applying its plan");
        direct.Command(["pause"]);
        var ruled = New(Path.Combine(root, "setup-rule"));
        Store.Atomic(ruled.Store.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='route'\nworkspace=4\nwindows='all'\n");
        ruled.Start(setup: true); var readOnly = ruled.PreviewSetup();
        check(readOnly.Rows.Length == 3 && readOnly.Rows.All(r => r.Lock == "Rule" && r.Target == "4") && Unchanged(),
            "route rules appear as locked assignments without moving the actual windows");
        var firstRule = New(Path.Combine(root, "setup-first"));
        var ruleConfig = Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='route'\nworkspace=4\n";
        Store.Atomic(firstRule.Store.Config, ruleConfig);
        var splash = controller.Invoke(() =>
        {
            var f = new Form
            {
                ShowInTaskbar = false,
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(110, 116, 270, 190),
                FormBorderStyle = FormBorderStyle.FixedDialog,
                Text = "Startup fixture"
            };
            f.Show(); return f;
        });
        try
        {
            var handle = controller.Invoke(() => splash.Handle);
            active.Insert(0, handle);
            firstRule.Start(setup: true);
            var grouped = firstRule.PreviewSetup();
            check(firstRule.Windows[0].Floating && !firstRule.Windows[0].HeldTile &&
                firstRule.Windows[1].Desk == "4" && firstRule.Windows[1].Route == "4" &&
                firstRule.Windows.Skip(2).All(w => w.Desk == "1" && w.Route == null) && grouped.Rows.Count(r => r.Lock == "") == 2,
                "an initial floating splash leaves the first route for the main window and the other tiles editable");
            Store.Atomic(firstRule.Store.Config, ruleConfig + "windows='all'\n");
            firstRule.Tick(true);
            try { firstRule.AcceptSetup(grouped.Token, Tiles(grouped)); throw new Exception("Accepted changed route"); }
            catch (ArgumentException) { check(firstRule.S.Paused && Unchanged(), "a changed rule blocks stale confirmation before any placement"); }
        }
        finally { active = handles.ToList(); controller.Invoke(() => splash.Dispose()); }
        var legacy = New(Path.Combine(root, "legacy-route"));
        Store.Atomic(legacy.Store.Config, ruleConfig);
        legacy.Start(true); legacy.Observe();
        var old = System.Text.Json.Nodes.JsonNode.Parse(Core.Encode(legacy.S))!.AsObject();
        old.Remove("setupPending");
        foreach (var item in old["windows"]!.AsArray()) { item!.AsObject().Remove("heldTile"); item.AsObject().Remove("tookRoute"); }
        Store.Atomic(legacy.Store.Session, old.ToJsonString());
        var migrated = New(legacy.Store.Root); migrated.Start(setup: true); var existing = migrated.PreviewSetup();
        check(!migrated.S.SetupPending && existing.Rows.Count(r => r.Lock == "Rule") == 1 && migrated.Windows[0].Desk == "4" &&
            migrated.Windows.All(w => w.HeldTile), "legacy workspace sessions retain their first-window route and bypass first-run setup");
        var inventory = New(Path.Combine(root, "inventory")); inventory.Start(true);
        string[] names = ["chrome.exe", "code.exe", "chatgpt.exe", "winword.exe", "spotify.exe", "unknown.exe", "calculatorapp.exe"];
        for (int i = 0; i < names.Length; i++) inventory.Windows.Add(new()
        {
            App = names[i],
            Desk = "1",
            Slot = (uint)(90 + i),
            Handle = (uint)handles[0],
            Frame = new(0, 0, i == 0 ? 320 : 900, i == 0 ? 260 : 650)
        });
        var targets = inventory.Suggest();
        check(names.Take(5).Select(n => targets[n][0]).SequenceEqual(["1", "2", "3", "4", "5"]) && targets["calculatorapp.exe"][0] == "float",
            "Windows browser, development, chat, document, media and utility roles reach their upstream homes");
        inventory.Config = inventory.Config with { PerDisplay = true }; inventory.Map([screen, screen with { Name = "TEST2" }]);
        var dual = inventory.Suggest();
        check(dual["chatgpt.exe"][0] == "1@TEST2" && dual["chrome.exe"][0] == "1@" + screen.Name,
            "setup preserves the display when two independent workspaces share a number");
        var geometry = SetupWindow.Measure(inventory.Desks.Take(6).ToArray(), [3, 0, 1, 1, 1, 1]);
        var mini = geometry.Cards[0];
        check(geometry.Cards.Length == 6 && geometry.Cards[5].Frame[1] > mini.Frame[1] &&
            mini.Tiles[0][3] > mini.Tiles[1][3] && mini.Tiles[1][0] == mini.Tiles[2][0] &&
            mini.Tiles[1][1] < mini.Tiles[2][1] && mini.Tiles[0][0] + mini.Tiles[0][2] < mini.Tiles[1][0],
            "upstream setup board draws Dwindle splits and wraps after the fifth card");
        var integrated = New(Path.Combine(root, "tour-worker"));
        integrated.Start(setup: true);
        var panel = controller.Invoke(() =>
        {
            var win = new SetupWindow(call => Task.Run(() => call(integrated)), _ => { }, () => false, _ => throw new Exception("unexpected login change"));
            win.Begin(false); return win;
        });
        void WaitFor(int step)
        {
            for (int tries = 0; tries < 240; tries++)
            {
                if (controller.Invoke(() => panel.Enabled && panel.Step == step)) return;
                Thread.Sleep(15);
            }
            throw new Exception("Setup did not reach step " + step);
        }
        try
        {
            WaitFor(2);
            check(Unchanged() && panel.Invoke(() => panel.Selection().Count) == 3, "paused preview reads real fixture inventory on a separate worker");
            var firstSlot = integrated.Windows[0].Slot;
            controller.Invoke(() =>
            {
                foreach (var w in integrated.Windows) panel.Choose(w.Slot, "1");
                var button = panel.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Panel>())
                    .SelectMany(box => box.Controls.OfType<Button>()).Single(b => b.Tag is uint id && id == firstSlot);
                button.PerformClick();
                check(panel.Selection()[firstSlot] == "2", "clicking an app icon advances that slot to the next miniature");
                panel.Advance();
            });
            WaitFor(3);
            check(!integrated.S.Paused && integrated.Windows[0].Desk == "2" && Native.Away(handles[0], integrated.Screens)
                && integrated.Windows.Skip(1).All(w => w.Desk == "1" && !Native.Away(w.H, integrated.Screens)),
                "confirming the rendered board applies its edited selection to the exact native windows");
            controller.Invoke(() => panel.Undo());
            WaitFor(2);
            check(integrated.S.Paused && integrated.S.SetupPending && Unchanged() && integrated.Saved.Count == 0,
                "the visible Undo action restores the private desktop and reloads its preview");
        }
        finally { controller.Invoke(() => panel.Dispose()); }
        controller.Invoke(() =>
        {
            string browser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Google", "Chrome", "Application", "chrome.exe");
            string editor = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe");
            string[] paths ={File.Exists(browser)?browser:"..\\explorer.exe", File.Exists(editor)?editor:"notepad.exe",
                "winver.exe","..\\explorer.exe","Taskmgr.exe","notepad.exe","calc.exe"};
            var sample = initial with { Rows = paths.Select((name, i) => new SetupRow((uint)(90 + i), 0, Path.GetFileName(name), targets[names[i]][0], "")).ToArray() };
            for (int i = 0; i < paths.Length; i++)
            {
                var file = Path.Combine(Environment.SystemDirectory, paths[i]);
                using var icon = File.Exists(file) ? Effects.AppIcon(file) : null;
                Effects.ExampleIcon((uint)(90 + i), 0, icon ?? SystemIcons.Information);
            }
            bool login = false;
            using var ui = new SetupWindow(_ => Task.FromResult(Core.Encode(sample)), _ => { }, () => login, b => login = b);
            ui.Begin(true); ui.Advance();
            check(ui.Step == 1, "interactive setup opens the Windows shortcut and login step");
            ui.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<CheckBox>()).Single().Checked = true;
            ui.Advance();
            check(ui.Step == 2 && ui.Choose(90, "4") && !ui.Choose(90, "invalid") && ui.Selection()[90] == "4" && !login,
                "board edits stay local until confirmation");
            check(!ui.ShowAccess() && ui.Step == 2 && ui.Selection()[90] == "4" && !login,
                "Window access cannot discard a setup board in progress");
            ui.Present(sample);
            foreach (bool light in new[] { true, false })
            {
                ui.Recolor(light); ui.PerformLayout(); ui.Refresh();
                using var bmp = new Bitmap(ui.ClientSize.Width, ui.ClientSize.Height);
                using (var full = new Bitmap(ui.Width, ui.Height))
                {
                    ui.DrawToBitmap(full, new Rectangle(0, 0, ui.Width, ui.Height));
                    var pos = ui.PointToScreen(Point.Empty);
                    using var g = Graphics.FromImage(bmp);
                    g.DrawImageUnscaled(full, ui.Left - pos.X, ui.Top - pos.Y);
                }
                bmp.Save(Path.Combine(root, light ? "setup-light.png" : "setup-dark.png"));
            }
            ui.Advance(); check(ui.Step == 3 && login, "Try it follows confirmation and commits the selected sign-in preference in a test double");
            ui.Undo(); check(ui.Step == 2 && !login, "Undo rolls back sign-in selection using an isolated test double");
            ui.Close();
        });
    }
}
