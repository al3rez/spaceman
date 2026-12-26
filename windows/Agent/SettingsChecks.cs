namespace Spaceman;

static partial class Verification
{
    static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control c in root.Controls)
        {
            yield return c;
            foreach (var child in Descendants(c)) yield return child;
        }
    }

    static void VerifySettings(Store store, View sourceView, Action<bool, string> check)
    {
        const string fixture = """
            version = 1
            # Keep these inline tables
            rules = [
                { bundle_id = "chrome.exe", action = "tile" },
                { bundle_id = "notepad.exe", action = "route", workspace = 2, windows = "all" },
                { bundle_id = "calc.exe", action = "float" },
            ]
            workspaces = [{workspace = 2, monitor = "secondary", launch = "notepad.exe"}]
            """;
        Store.Atomic(store.Config, fixture);
        var bounds = new Box(0, 0, 1920, 1080);
        var config = Core.Parse(fixture);
        var desks = config.Desks.Select(d => new Desk(d.Name, d.Name, 0, d.Launch)).ToArray();
        var view = sourceView with
        {
            Current = desks[0],
            Desks = desks,
            Active = ["1"],
            Screens = [new("DISPLAY1", bounds, bounds)],
            Config = config,
            Windows = [new(1, 1, "chrome.exe", "1", bounds, false, false, false, true, 1), new(2, 2, "notepad.exe", "2", bounds, false, false, false, false, 2)]
        };
        string[] sent = [];
        using var ui = new SettingsWindow(store, view, args => sent = args);
        void Click(string text, int index = 0) => Descendants(ui).OfType<Button>().Where(b => b.Text == text).ElementAt(index).PerformClick();
        T Find<T>(string id) where T : Control => Descendants(ui).OfType<T>().Single(c => c.Name == id);
        string Read() => File.ReadAllText(store.Config);
        SettingsRule[] Rules() => Core.Call<SettingsRule[]>(new { op = "settings-rules", source = Read() });
        void Render(string page)
        {
            ui.PerformLayout(); ui.Update();
            using var bmp = new Bitmap(ui.Width, ui.Height);
            ui.DrawToBitmap(bmp, new Rectangle(Point.Empty, ui.Size));
            using var content = bmp.Clone(new Rectangle(ui.PointToScreen(Point.Empty) - new Size(ui.Location), ui.ClientSize), bmp.PixelFormat);
            content.Save(Path.Combine(store.Root, page + ".png"));
        }
        ui.Open("workspaces"); ui.Status(view, ""); ui.Recolor(true);
        Click("Switch", 1);
        check(sent.SequenceEqual(["switch", "3"]), "workspace list targets the selected desktop key");
        Click("Edit", 1);
        var exe = Find<ComboBox>("Executable");
        exe.Text = "calc.exe"; Click("Add app"); Click("Move up");
        exe.Text = "CALC.exe"; Click("Add app");
        check(Find<ListBox>("Launch order").Items.Count == 2, "workspace editor keeps launch order and rejects duplicate executable names");
        ui.Recolor(false); ui.Recolor(true);
        check(!exe.IsDisposed && Find<ListBox>("Launch order").Items[0]?.ToString() == "calc.exe", "launch draft survives light and dark changes");
        Click("Save");
        var saved = Core.Parse(Read()).Desks.Single(d => d.Name == "2");
        check(saved.Launch.SequenceEqual(["calc.exe", "notepad.exe"]) && saved.Monitor == "secondary" && Read().Contains("# Keep these inline tables"),
            "workspace save keeps disconnected assignment, ordered launches and inline comments");
        Render("workspaces-light");
        Click("Add workspace"); Find<ComboBox>("Workspace").Text = "W"; Click("Save");
        check(Core.Parse(Read()).Desks.Any(d => d.Name == "W" && d.Monitor == "main"), "empty named workspace is enabled on its default display");
        Click("Edit"); Find<ComboBox>("Display").SelectedIndex = 2; Click("Save");
        check(Core.Parse(Read()).Desks[0].Monitor == "DISPLAY1", "workspace display editor stores the device name");
        Click("Edit"); exe = Find<ComboBox>("Executable"); exe.Text = @"..\app.exe";
        string before = Read(); Click("Save");
        check(!exe.IsDisposed && Read() == before, "invalid executable path leaves workspace draft and config intact");
        exe.Text = "calc.exe"; Store.Atomic(store.Config, before + "\n# external change"); Click("Save");
        check(!exe.IsDisposed && Read().EndsWith("# external change"), "stale workspace edit preserves external change");
        Click("Cancel");
        ui.Open("rules"); ui.Recolor(false);
        check(Rules()[1].All && Rules()[1].Home == "2", "rules pane reads all-window routes from inline tables");
        void NewRule(string app, string title)
        {
            Click("Add rule"); Find<ComboBox>("Application").Text = app; Find<TextBox>("Title filter").Text = title;
            Find<ComboBox>("Action").SelectedIndex = 4; Find<ComboBox>("Destination").Text = "W"; Click("Save");
        }
        NewRule("chrome.exe", "Planning");
        var rows = Rules();
        check(rows.Length == 4 && rows.First(r => r.App == "chrome.exe").Filter == "Planning" && rows.First(r => r.App == "chrome.exe").Home == "W",
            "new title rule takes precedence over an existing app-wide fallback");
        Render("rules-dark");
        NewRule("Chrome.exe", "PLANNING");
        check(Rules().Length == 4, "repeated app and title combination updates the existing rule");
        Click("Edit", Array.FindIndex(Rules(), r => r.Filter != null));
        var filter = Find<TextBox>("Title filter"); filter.Text = ""; before = Read(); Click("Save");
        check(!filter.IsDisposed && Read() == before, "conflicting fallback rejected without altering either rule");
        filter.Text = "Roadmap"; Find<ComboBox>("Action").SelectedIndex = 1; Click("Save");
        check(Core.Call<Rule>(new { op = "rule", source = Read(), app = "chrome.exe", title = "ROADMAP" }).Kind == "Pin"
            && Core.Call<Rule>(new { op = "rule", source = Read(), app = "chrome.exe", title = "" }).Kind == "Tile",
            "filter and placement edits apply together without changing the fallback");
        Click("Edit", Array.FindIndex(Rules(), r => r.Filter != null)); before = Read(); Click("Remove rule");
        check(Read() == before, "removing a rule requires confirmation");
        Click("Confirm removal");
        check(Rules().Length == 3 && Rules().All(r => r.Filter == null) && Read().Contains("# external change"), "removing one rule preserves unrelated rows and comments");
        Core.Call<bool>(new { op = "hud-rule", source = Read(), app = "chrome.exe", action = "route", workspace = "4" });
        check(Rules().Single(r => r.App == "chrome.exe") is { All: true, Home: "4" } && Read().Contains("rules = ["),
            "HUD writes all-window routes through the shared inline rule editor");
        Store.Atomic(store.Config, "version = 1\n[[rules]]\ntitle='Only this'\naction='float'\n");
        ui.Open("rules"); Click("Edit"); Find<ComboBox>("Action").SelectedIndex = 2; Click("Save");
        check(Rules().Single() is { Exact: "Only this", App: null, Kind: "tile" }, "editing an exact title-only action preserves the original predicate");
        Store.Atomic(store.Config, Store.Template);
        ui.Open("shortcuts"); ui.Recolor(true);
        Render("shortcuts-light");
        Find<Button>("Group Touchpad").PerformClick();
        Find<Button>("Check touchpad").PerformClick();
        check(Find<Label>("Touchpad status").Text == Touchpad.Availability(Touchpad.Discover()) && Read() == Store.Template,
            "checking connected touchpads from Settings preserves all gesture preferences");
        Render("touchpad-light");
        Find<Button>("Group Workspaces").PerformClick();
        Find<Button>("switch 1").PerformClick();
        ui.Recolor(false); Render("record-dark");
        check(ui.Recording && ui.CaptureShortcut(0, 65) && ui.Recording && Read() == Store.Template, "shortcut recorder requires a modifier and preserves the draft across themes");
        ui.CaptureShortcut(3, 50);
        check(ui.Recording && Find<Label>("Capture status").Text.Contains("switch 2") && Read() == Store.Template, "recording a conflicting workspace key leaves both actions unchanged");
        ui.CaptureShortcut(0, 27);
        check(!ui.Recording && Read() == Store.Template && !ui.CaptureShortcut(3, 51), "Escape cancels recording and stops consuming keys");
        Find<Button>("switch 1").PerformClick(); ui.CaptureShortcut(0, 8);
        check(!Core.Parse(Read()).Keys.ContainsKey("ctrl+alt+1") && Find<Button>("switch 1").Text == "Not set",
            "Backspace clears a shortcut and keeps the action available");
        Find<Button>("switch 1").PerformClick(); Click("Use Ctrl+Alt+1");
        check(Core.Parse(Read()).Keys["ctrl+alt+1"] == "switch 1", "restore an individual built-in workspace shortcut");
        Find<Button>("switch next").PerformClick(); ui.CaptureShortcut(6, 114);
        check(Core.Parse(Read()).Keys["ctrl+shift+f3"] == "switch next", "assign a previously unbound workspace step");
        Find<Button>("switch next").PerformClick(); Click("Type a shortcut instead");
        Find<TextBox>("Typed shortcut").Text = "ctrl+shift+forwarddelete"; Click("Save");
        check(Core.Parse(Read()).Keys["ctrl+shift+forwarddelete"] == "switch next" && Native.Chord("ctrl+shift+forwarddelete").Code == 46,
            "typed shortcut and native Delete agree with the shared parser");
        Find<Button>("switch next").PerformClick();
        before = Read() + "\n# another editor"; Store.Atomic(store.Config, before); ui.CaptureShortcut(7, 115);
        check(ui.Recording && Read() == before, "shortcut save refuses stale files and keeps recording");
        ui.CaptureShortcut(0, 27);
        Find<ComboBox>("Base modifier").SelectedIndex = 1; Click("Apply");
        var alt = Core.Parse(Read());
        check(alt.Modifier == "alt" && alt.Keys["alt+1"] == "switch 1" && alt.Keys["alt+backspace"] == "back-and-forth" && !alt.Keys.ContainsKey("alt+tab"),
            "base modifier moves number keys and Windows Backspace while leaving Alt+Tab alone");
        Click("Reset defaults"); before = Read(); Click("Cancel");
        check(Read() == before, "Windows defaults require explicit confirmation");
        Click("Reset defaults"); Click("Reset shortcuts");
        check(Core.Encode(Core.Parse(Read()).Keys) == Core.Encode(Core.Parse(Store.Template).Keys), "reset restores the exact default Windows bindings");
        Find<Button>("Group Windows").PerformClick(); Find<Button>("balance").PerformClick(); ui.CaptureShortcut(7, 66);
        check(Core.Parse(Read()).Keys["ctrl+alt+shift+b"] == "balance", "record an unbound layout action using all three modifiers");
        Find<Button>("Group Tabs").PerformClick();
        check(Find<Button>("move-tab 1").Text == "Not set" && Find<Button>("move-tab 1 --follow").Text == "Not set",
            "new tab shortcuts start unbound in both columns");
        Find<Button>("move-tab 2").PerformClick(); ui.CaptureShortcut(3, (uint)Keys.F6);
        Find<Button>("move-tab 3 --follow").PerformClick(); ui.CaptureShortcut(3, (uint)Keys.F7);
        var tabKeys = Core.Parse(Read()).Keys;
        check(tabKeys["ctrl+alt+f6"] == "move-tab 2" && tabKeys["ctrl+alt+f7"] == "move-tab 3 --follow" &&
            tabKeys["ctrl+alt+shift+2"] == "move 2", "recording both tab actions preserves the ordinary window move");
        ui.Recolor(false); Render("tabs-dark");
        ui.Recolor(true); Render("tabs-light");
        Find<Button>("move-tab 2").PerformClick(); ui.CaptureShortcut(0, (uint)Keys.Back);
        check(!Core.Parse(Read()).Keys.ContainsKey("ctrl+alt+f6") && Core.Parse(Read()).Keys["ctrl+alt+f7"] == "move-tab 3 --follow",
            "clearing Send tab retains the independent Send and follow shortcut");
        Find<Button>("Group Touchpad").PerformClick();
        check(Descendants(ui).OfType<NumericUpDown>().Any(), "touchpad controls remain accessible in Shortcuts");
    }
}
