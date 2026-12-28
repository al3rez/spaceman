namespace Spaceman;

static partial class Verification
{
    // Install only on the private test desktop. Feed the Tab-only decision path
    // directly and observe its posted window messages without injecting input.
    static void VerifyAltTab(string root, View sample, Action<bool, string> check)
    {
        var defaults = Core.Parse(Store.Template);
        var old = Core.Parse("version=1\n[shortcuts]\ndefaults=false\n[shortcuts.bindings]\n'ctrl+alt+shift+f8'='switch 1'\n[labs]\ncommand_tab=true\n");
        var source = "version=1\n[shortcuts]\ndefaults=false\n[shortcuts.bindings]\n'ctrl+alt+shift+f8'='switch 1'\n[labs]\nalt_tab=true\n";
        var opt = Core.Parse(source);
        var v = sample with { Focus = 5, Paused = false, Config = opt };
        bool held = false;
        int commands = 0;
        List<uint> selected = [];
        using var stage = new DeskOverlay(() => false, (_, w) => { if (w != null) selected.Add(w.Slot); })
        { Down = key => held && key == 18 };
        using var keyboard = new Keyboard(cmd =>
        {
            commands++;
            stage.Press(v, cmd is "tab-prev" or "tab-next", cmd == "tab-prev");
        });
        check(!defaults.Lab("alt_tab") && !old.Lab("alt_tab") && keyboard.Register(old).Active && keyboard.TabOverride == null,
            "default and existing Ctrl+Alt+Space profiles leave Windows Alt+Tab alone");
        check(opt.Lab("alt_tab") && !opt.Lab("command_tab") && keyboard.Register(opt) is { Active: true, Error: "" } &&
            keyboard.TabOverride?.Alive == true, "an independent Alt+Tab opt-in installs on the private Win32 desktop");
        var tab = keyboard.TabOverride!;
        void Beat(bool active = true)
        {
            long now = Environment.TickCount64;
            tab.Heartbeat(now, now, active);
        }
        bool Key(int flags = 32, bool ctrl = false, bool win = false, bool reverse = false) =>
            tab.TabEvent(flags, ctrl, win, reverse);
        void Tap(bool reverse = false)
        {
            Beat();
            if (!Key(reverse: reverse) || !Key(128)) throw new InvalidOperationException("Private tab event was lost");
            Application.DoEvents();
        }
        check(!Key(), "before the first valid view the shell retains its switcher");
        Beat();
        check(!Key(0) && !Key(ctrl: true) && !Key(win: true) && !Key(32 | 16) && !Key(32 | 2) && !Key(128),
            "plain Tab, Ctrl+Alt+Tab, Win+Tab, injected events and unmatched releases pass through");
        check(Key() && Key() && Key(128) && !Key(128), "Tab auto-repeat is consumed only until the matching key-up");
        Application.DoEvents();
        check(selected.SequenceEqual([7u]) && commands == 1 && !stage.Visible,
            "a single posted Alt+Tab tap commits the previous window without flashing a preview");
        Tap(true);
        check(selected.SequenceEqual([7u, 8u]) && !stage.Running,
            "a reverse quick tap chooses the last distinct app through the shared switcher");
        held = true; Tap();
        check(stage.Running && !stage.Visible, "holding Alt alone arms the desk switcher");
        Thread.Sleep(155); Application.DoEvents();
        check(stage.State is { Open: true, Slot: 7 } && stage.Visible,
            "the real overlay timer opens the preview with Alt held and Control up");
        Tap(true);
        check(stage.State is { Open: true, Slot: 8 }, "Shift+Alt+Tab reverses the selection in a held preview");
        held = false; Thread.Sleep(35); Application.DoEvents();
        check(!stage.Running && selected.SequenceEqual([7u, 8u, 8u]), "releasing Alt commits the selected window once");
        held = true; Tap(); stage.Sync(v with { Config = old });
        check(!stage.Running && selected.Count == 3, "disabling the override cancels an armed session without committing");
        Tap(); stage.Sync(v with { Paused = true });
        check(!stage.Running && selected.Count == 3, "pausing tiling cancels the held Alt session");
        long tick = Environment.TickCount64;
        tab.Heartbeat(tick - 601, tick, true);
        check(!Key(), "a stale UI heartbeat returns Alt+Tab to Windows");
        tab.Heartbeat(tick, tick - 1201, true);
        check(!Key(), "a stalled placement worker returns Alt+Tab to Windows");
        Beat(false);
        check(!Key(), "paused or blocked views fall through to the shell");
        Beat(); int sent = commands;
        Key(); Key(128);
        keyboard.Register(opt); Beat(); Application.DoEvents();
        check(!tab.Alive && !Key() && commands == sent && keyboard.TabOverride?.Alive == true,
            "reloading replaces the listener and ignores pending requests from the retired generation");
        var second = keyboard.TabOverride!;
        var fixture = new Store(Path.Combine(root, "restore-alt"));
        Store.Atomic(fixture.Config, source);
        using var releases = new Updates(fixture, _ => throw new Exception("Unexpected install"));
        bool login = false;
        using var setup = new SetupWindow(_ => throw new Exception("Unexpected arrangement"), _ => { }, () => login, b => login = b);
        bool Access()
        {
            if (!setup.Visible) setup.Begin(true, true);
            return setup.ShowAccess();
        }
        System.Text.Json.JsonElement Control(string cmd) =>
            ProbeCli(fixture, ["ctl", cmd], 1, (a, _) => a.Length == 1 && a[0] == cmd ?
                Host.UiCommand(cmd, keyboard, stage, releases, v, Access) : "error: Unexpected control");
        long now = Environment.TickCount64;
        second.Heartbeat(now, now, true);
        held = true; stage.Press(v, true);
        check(stage.Running && second.Queue(false), "private Alt session is armed with one additional event pending");
        var restore = Control("restore-alt-tab");
        Application.DoEvents();
        check(!restore.GetProperty("intercepting").GetBoolean() && restore.GetProperty("suspended").GetBoolean() &&
            !stage.Running && !second.Alive && !second.TabEvent(32, false, false, false) && keyboard.TabOverride == null &&
            selected.Count == 3 && commands == sent, "packaged CLI releases Alt+Tab, cancels the preview and drops queued events without selecting");
        check(keyboard.Register(opt).Active && keyboard.AltSuspended && keyboard.TabOverride == null,
            "editing another preference keeps Alt+Tab released");
        keyboard.Clear();
        check(keyboard.Register(opt).Active && keyboard.TabOverride == null && File.ReadAllText(fixture.Config) == source,
            "pause and rebind preserve the session override without editing the profile");
        check(keyboard.Register(old).Active && !keyboard.AltSuspended && keyboard.Register(opt).Active &&
            keyboard.TabOverride?.Alive == true, "turning the Alt+Tab Lab off and back on restores the listener");
        stage.OpenMenu(v);
        var alias = Control("restore-command-tab");
        check(stage.Running && !alias.GetProperty("intercepting").GetBoolean() && keyboard.TabOverride == null,
            "upstream restore-command-tab alias leaves the independently opened Desk menu intact");
        stage.Cancel();
        keyboard.Register(old);
        keyboard.Register(opt);
        var last = keyboard.TabOverride!;
        keyboard.Clear();
        check(!last.Alive && keyboard.TabOverride == null, "unbind releases the private desktop listener and message pump");
        foreach (var cmd in new[] { "restore-alt-tab", "restore-command-tab" })
        {
            var absent = ProbeCli(fixture, ["ctl", cmd], 0, (_, _) => throw new Exception("Unexpected pipe request"));
            check(absent.GetProperty("agent").GetString() == "offline" && !absent.GetProperty("intercepting").GetBoolean(),
                cmd + " works with no agent and no persistent change to the Windows shell");
        }
        check(Control("open-accessibility").GetProperty("page").GetString() == "window-access" &&
            setup.Step == 1 && setup.Visible && !login && Descendants(setup).Any(c => c.Text == "Window access"),
            "open-accessibility goes straight to the access instructions without arranging or changing login");
        setup.Close();
        if (ReleaseBuild.Current == null)
        {
            var update = Control("check-for-updates");
            check(!update.GetProperty("available").GetBoolean() && !update.GetProperty("working").GetBoolean() &&
                Control("update-status").GetProperty("status").GetString() == "Source build · manual updates" &&
                !Directory.Exists(Path.Combine(fixture.Root, "updates")),
                "portable CLI reports manual updates and leaves the network and update cache alone");
        }
        keyboard.Clear();

        using var busy = new Keyboard(_ => { });
        var options = old with { Labs = new() { { "command_tab", true }, { "window_overlay", true } } };
        // A failed probe means a live owner already has that key. Either way
        // these shortcuts are now unavailable to the private fixture.
        void Occupy(int id, string key)
        {
            var chord = Native.Chord(key);
            Native.RegisterHotKey(busy.Handle, id, chord.Mod, chord.Code);
        }
        Occupy(31, "ctrl+alt+space"); Occupy(32, "ctrl+alt+o");
        check(keyboard.Register(options).Active && keyboard.PickerKey is "Ctrl+Alt+F10" or "" &&
            keyboard.OverlayKey is "Ctrl+Alt+F11" or "" && keyboard.TabOverride == null,
            "busy Lab shortcuts fall back without installing Alt+Tab or pausing placement");
        keyboard.Clear();
        Occupy(33, "ctrl+alt+f10"); Occupy(34, "ctrl+alt+f11");
        check(keyboard.Register(options) is { Active: true, Error.Length: > 0 } &&
            keyboard.PickerKey == "" && keyboard.OverlayKey == "" && keyboard.Running == options,
            "when both backup shortcuts are busy the normal keymap stays active and both actions remain in the tray");
        keyboard.Clear();
        foreach (int id in new[] { 31, 32, 33, 34 }) Native.UnregisterHotKey(busy.Handle, id);

        var profile = new Store(Path.Combine(root, "tab-settings")); Store.Atomic(profile.Config, source);
        using var page = new SettingsWindow(profile, v, _ => { });
        page.Open("labs"); page.Status(v, "");
        var label = Descendants(page).OfType<Label>().Single(c => c.Text == "Replace Windows Alt + Tab");
        check(label.Parent!.Controls.OfType<CheckBox>().Single().Checked &&
            !Descendants(page).OfType<Label>().Single(c => c.Text.StartsWith("Desk switcher    ·")).Parent!.Controls.OfType<CheckBox>().Single().Checked,
            "Labs shows separate controls for the Windows override and the ordinary switcher shortcut");
        page.Recolor(true); page.PerformLayout(); page.Update();
        using var image = new Bitmap(page.Width, page.Height);
        page.DrawToBitmap(image, new Rectangle(Point.Empty, page.Size));
        using var client = image.Clone(new Rectangle(page.PointToScreen(Point.Empty) - new Size(page.Location), page.ClientSize), image.PixelFormat);
        client.Save(Path.Combine(root, "labs-light.png"));
    }
}
