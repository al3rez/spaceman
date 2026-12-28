using System.Runtime.InteropServices;
namespace Spaceman;

static partial class Native
{
    [DllImport(U)] static extern uint MapVirtualKeyExW(uint code, uint map, nint layout);
    internal static string? RecordedKey(uint vk)
    {
        if (vk is >= 48 and <= 57 or >= 65 and <= 90) return char.ToLowerInvariant((char)vk).ToString();
        if (vk is >= 112 and <= 123) return "f" + (vk - 111);
        var named = (Keys)vk switch
        {
            Keys.Back => "backspace",
            Keys.Delete => "forwarddelete",
            Keys.Space => "space",
            Keys.Tab => "tab",
            Keys.Left => "left",
            Keys.Right => "right",
            Keys.Up => "up",
            Keys.Down => "down",
            Keys.Enter => "return",
            Keys.Escape => "escape",
            Keys.Home => "home",
            Keys.End => "end",
            Keys.PageUp => "pageup",
            Keys.PageDown => "pagedown",
            _ => null
        };
        if (named != null) return named;
        if (vk is < 0xba or > 0xe2) return null;
        var layout = InputLayout;
        char c = (char)MapVirtualKeyExW(vk, 2, layout);
        return !char.IsControl(c) && !char.IsWhiteSpace(c) && Chord("ctrl+" + c, layout).Code == vk ? c.ToString() : null;
    }
}

record ShortcutItem(string Group, string Title, string Command, string[] Keys, string? Default);

sealed partial class SettingsWindow
{
    Action<uint, uint>? capture;
    internal bool Recording => capture != null;
    string shortcutGroup = "Workspaces";
    int shortcutScroll;

    internal bool CaptureShortcut(uint mods, uint key)
    {
        if (capture == null || IsDisposed) return false;
        capture(mods & 15, key); return true;
    }
    protected override void OnDeactivate(EventArgs e)
    {
        if (Recording) EndRecording();
        base.OnDeactivate(e);
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!Recording) return base.ProcessCmdKey(ref msg, keyData);
        if (((long)msg.LParam & (1L << 30)) != 0) return true;
        uint mods = (keyData.HasFlag(Keys.Alt) ? 1u : 0) | (keyData.HasFlag(Keys.Control) ? 2u : 0) |
            (keyData.HasFlag(Keys.Shift) ? 4u : 0) | (Native.Down(91) || Native.Down(92) ? 8u : 0);
        return CaptureShortcut(mods, (uint)(keyData & Keys.KeyCode));
    }
    static string KeyLabel(string key)
    {
        if (key == "") return "Not set";
        string Part(string s) => s switch
        {
            "cmd" => "Win",
            "ctrl" => "Ctrl",
            "alt" => "Alt",
            "shift" => "Shift",
            "forwarddelete" => "Delete",
            "escape" => "Esc",
            "return" => "Enter",
            "pageup" => "PgUp",
            "pagedown" => "PgDn",
            "" => "+",
            _ => char.ToUpperInvariant(s[0]) + s[1..]
        };
        return string.Join("+", (key.EndsWith("++") ? key[..^1] : key).Split('+').Select(Part));
    }

    void ShortcutList(string source, Preferences c)
    {
        var rows = Core.Call<ShortcutItem[]>(new { op = "shortcut-list", source });
        var pages = new[] { "Workspaces", "Windows", "Tabs", "Other", "Touchpad" };
        Bar(pages.Select(p =>
        {
            int width = p switch { "Workspaces" => 129, "Windows" or "Touchpad" => 110, _ => 78 };
            var b = Button(p, () => { shortcutGroup = p; SelectPage("Shortcuts"); }, width);
            b.Name = "Group " + p;
            if (shortcutGroup == p) { b.BackColor = selected; b.ForeColor = accent; }
            return b;
        }).ToArray());
        Mark("hotkeys", body.Controls[1]);
        if (shortcutGroup == "Touchpad")
        {
            var detection = Caption(Touchpad.Availability(Touchpad.Discover()), 365, 49);
            detection.Name = "Touchpad status";
            var probe = Button("Check again", () => detection.Text = Touchpad.Availability(Touchpad.Discover()), 144);
            probe.Name = "Check touchpad";
            Bar(detection, probe);
            Toggle("Precision Touchpad", "trackpad_swipe", c.Swipe);
            Choice("Fingers", "trackpad_swipe_fingers", c.Fingers.ToString(), "3", "4");
            Number("Travel threshold (%)", "trackpad_swipe_threshold", c.Percent, 40);
            TextLine("Swipe horizontally to switch workspaces. Turn on Swipe scrub in Labs to preview a workspace and lift your fingers to select it.", 75);
            TextLine("If Windows also switches desktops, choose Nothing for the matching swipe in Windows touchpad settings.", 65);
            return;
        }
        var message = Caption("Select any shortcut to record a replacement. Backspace clears it. Esc cancels.", 540, 53);
        message.Name = "Shortcut status";
        if (view.Paused) message.Text = "Tiling is paused. Changes take effect when you resume.";
        else if (keyboard?.Running is { } live && (live.Modifier != c.Modifier || !live.Keys.OrderBy(x => x.Key).SequenceEqual(c.Keys.OrderBy(x => x.Key))))
            message.Text = "The running shortcuts differ from the file. Check the status below after reload.";
        if (shortcutGroup == "Workspaces")
        {
            var presets = new[] { "ctrl+alt", "alt", "ctrl+alt+cmd", c.Modifier }.Distinct().ToArray();
            var options = Options("Base modifier", presets.Select(KeyLabel), KeyLabel(c.Modifier));
            options.Width = 160; options.Enabled = c.Defaults;
            var apply = Button("Apply", () =>
            {
                try
                {
                    var modifier = presets[options.SelectedIndex];
                    if (modifier != c.Modifier) SaveShortcut(source, new { op = "shortcut-plan", source, edit = "modifier", modifier });
                }
                catch (Exception e) { message.ForeColor = danger; message.Text = e.Message; }
            }, 85);
            apply.Enabled = c.Defaults;
            var reset = Button("Reset defaults", () => ConfirmDefaults(source), 148);
            Bar(Caption("Base keys", 106, 34), options, apply, reset);
            if (!c.Defaults) message.Text = "Built-in shortcuts are off. Assign custom shortcuts here or reset to Windows defaults.";
        }
        body.Controls.Add(message);
        Button Shortcut(ShortcutItem r, int width)
        {
            var text = r.Keys.Length == 0 ? "Not set" : string.Join("  /  ", r.Keys.Select(KeyLabel));
            var b = Button(text, () => RecordShortcut(source, r), width);
            b.Name = r.Command; b.AccessibleName = r.Title + "  " + text; b.AutoEllipsis = true; b.UseMnemonic = false;
            b.ForeColor = r.Keys.Length == 0 ? muted : accent; b.BackColor = rail;
            return b;
        }
        if (shortcutGroup is "Workspaces" or "Tabs")
        {
            bool tabs = shortcutGroup == "Tabs";
            if (tabs) TextLine("Send the active tab to a workspace. Send and follow switches there too. A single tab or an app without a detach command moves as a whole window.", 76);
            Label Head(string title, int width)
            {
                var label = Caption(title, width, 31);
                label.TextAlign = ContentAlignment.MiddleCenter;
                return label;
            }
            Bar(Head("Workspace", 102), Head(tabs ? "Send tab" : "Switch", 200), Head(tabs ? "Send and follow" : "Move window", 210));
            foreach (var desk in c.Desks)
            {
                var number = Head(desk.Name, 102);
                if (view.Current.Name == desk.Name) { number.ForeColor = accent; number.BackColor = selected; }
                var send = tabs ? "move-tab " + desk.Name : "switch " + desk.Name;
                var follow = tabs ? send + " --follow" : "move " + desk.Name;
                Bar(number, Shortcut(rows.First(x => x.Command == send), 200),
                    Shortcut(rows.First(x => x.Command == follow), 210));
            }
        }
        if (shortcutGroup == "Tabs") return;
        var groups = shortcutGroup switch { "Workspaces" => new[] { "Navigation" }, "Windows" => ["Windows"], _ => ["Custom", "Labs"] };
        foreach (string group in groups)
        {
            var items = rows.Where(r => r.Group == group).ToArray();
            if (items.Length == 0) continue;
            TextLine(group, 29);
            foreach (var r in items)
            {
                if (group == "Labs") { Row(r.Title, Caption(string.Join("  /  ", r.Keys.Select(KeyLabel)), 184)); continue; }
                Row(r.Title.Replace(" on display", ""), Shortcut(r, 192));
            }
        }
        if (shortcutGroup == "Other")
        {
            TextLine("Custom actions appear here when they have a binding in Config. Manage fixed Lab shortcuts in Labs.", 58);
            if (c.Lab("command_tab")) Row("Desk switcher", Caption(LabKey(keyboard?.PickerKey, "Ctrl+Alt+Space"), 185));
            if (c.Lab("alt_tab")) Row("Desk switcher", Caption(keyboard?.AltSuspended == true ? "Released to Windows" : "Alt+Tab  /  Alt+Shift+Tab", 185));
            if (c.Lab("window_overlay")) Row("Window actions", Caption(LabKey(keyboard?.OverlayKey, "Ctrl+Alt+O"), 185));
        }
    }

    void SaveShortcut(string source, object change)
    {
        var next = Core.Call<string>(change);
        keyboard?.CheckAvailable(Core.Parse(next), Core.Parse(source));
        store.BeginEdit();
        Core.Call<bool>(new { op = "save", before = source, source = next });
        EndRecording();
    }
    void EndRecording()
    {
        capture = null;
        SelectPage("Shortcuts");
        body.AutoScrollPosition = new Point(0, shortcutScroll);
        shortcutScroll = 0;
    }
    void ConfirmDefaults(string source)
    {
        shortcutScroll = -body.AutoScrollPosition.Y;
        Header("Reset shortcuts");
        TextLine("This removes custom keyboard bindings and restores the Windows shortcuts. Workspace assignments and touchpad preferences stay in place.", 78);
        Row("Workspace shortcuts", Caption("Ctrl+Alt+1 to 0", 186));
        Row("Previous workspace", Caption("Ctrl+Alt+Backspace", 186));
        var problem = Caption("", 535, 68); problem.ForeColor = danger;
        Bar(Primary("Reset shortcuts", () =>
        {
            try { SaveShortcut(source, new { op = "shortcut-plan", source, edit = "reset" }); }
            catch (Exception ex) { problem.Text = ex.Message; }
        }, 172), Button("Cancel", EndRecording));
        body.Controls.Add(problem); body.ResumeLayout(); body.AutoScrollPosition = Point.Empty;
    }
    void RecordShortcut(string source, ShortcutItem row)
    {
        shortcutScroll = -body.AutoScrollPosition.Y;
        Header("Record shortcut");
        var title = Caption(row.Title, 535, 38); title.ForeColor = ink; body.Controls.Add(title);
        TextLine("Current     " + (row.Keys.Length == 0 ? "Not set" : string.Join("  /  ", row.Keys.Select(KeyLabel))), 44);
        var label = Caption("Press a shortcut", 540, 84, true);
        label.BackColor = selected; label.ForeColor = accent; label.TextAlign = ContentAlignment.MiddleCenter;
        label.UseMnemonic = false; label.Name = "Captured key"; body.Controls.Add(label);
        var hint = Caption("Hold Ctrl, Alt or Win and press a key. Add Shift if needed. Press Backspace to unbind or Esc to cancel.", 536, 70);
        hint.Name = "Capture status"; hint.UseMnemonic = false; body.Controls.Add(hint);
        void Bind(string key)
        {
            try { SaveShortcut(source, new { op = "shortcut-plan", source, edit = "bind", command = row.Command, key }); }
            catch (Exception e) { hint.ForeColor = danger; hint.Text = e.Message; }
        }
        var cancel = Button("Cancel", EndRecording, 104);
        var unbind = Button("Unbind", () => Bind(""), 114); unbind.Enabled = row.Keys.Length > 0;
        var reset = Button(row.Default == null ? "Use default" : "Use " + KeyLabel(row.Default), () => Bind(row.Default!), 254);
        reset.Enabled = row.Default != null;
        Bar(cancel, unbind, reset);
        var manual = Button("Type a shortcut instead", () => { }, 222);
        manual.Click += (_, _) =>
        {
            capture = null;
            manual.Dispose();
            var input = new TextBox { Name = "Typed shortcut", AccessibleName = "Typed shortcut", Width = 325, BackColor = panel, ForeColor = ink };
            hint.ForeColor = muted; hint.Text = "Enter a shortcut such as ctrl+alt+h. Use cmd for the Windows key.";
            label.Text = "Type a shortcut";
            void Submit() { if (!string.IsNullOrWhiteSpace(input.Text)) Bind(input.Text.Trim()); }
            input.KeyDown += (_, e) =>
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Submit(); }
                else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; EndRecording(); }
            };
            Bar(input, Primary("Save", Submit));
            input.Focus();
        };
        body.Controls.Add(manual);
        if (row.Keys.Length > 1) TextLine("Recording one key replaces every shortcut assigned to this action.", 52);
        body.ResumeLayout(); body.AutoScrollPosition = Point.Empty; cancel.Focus();
        capture = (mods, vk) =>
        {
            if (vk == 27 && mods == 0) { EndRecording(); return; }
            if (vk == 8 && mods == 0) { Bind(""); return; }
            var parts = new List<string>();
            if ((mods & 2) != 0) parts.Add("ctrl");
            if ((mods & 1) != 0) parts.Add("alt");
            if ((mods & 4) != 0) parts.Add("shift");
            if ((mods & 8) != 0) parts.Add("cmd");
            if (vk is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165)
            {
                label.Text = parts.Count == 0 ? "Press a shortcut" : KeyLabel(string.Join("+", parts)) + " + …";
                return;
            }
            var name = Native.RecordedKey(vk);
            if (name == null || (mods & 11) == 0)
            {
                hint.ForeColor = danger;
                hint.Text = name == null ? "Choose a letter, number, punctuation, navigation key or F1 through F12." : "Include Ctrl, Alt or Win. Shift alone cannot be registered.";
                return;
            }
            parts.Add(name);
            var chord = string.Join("+", parts);
            label.Text = KeyLabel(chord);
            Bind(chord);
        };
    }
}
