using System.Diagnostics;

namespace Spaceman;

class PanelForm : Form
{
    static readonly (Color Dark, Color Light)[] swatches = [
        (Color.FromArgb(27,30,36),Color.FromArgb(246,247,249)),
        (Color.FromArgb(237,240,245),Color.FromArgb(29,32,39)),
        (Color.FromArgb(171,180,193),Color.FromArgb(74,83,95)),
        (Color.FromArgb(152,209,251),Color.FromArgb(9,78,148)),
        (Color.FromArgb(43,48,57),Color.FromArgb(255,255,255)),
        (Color.FromArgb(35,39,47),Color.FromArgb(235,238,243)),
        (Color.FromArgb(54,72,92),Color.FromArgb(213,229,248)),
        (Color.FromArgb(61,73,89),Color.FromArgb(226,236,249)),
        (Color.LightSalmon,Color.FromArgb(164,35,18))
    ];
    bool light = Store.WindowsLight();
    Color Shade(int i) => light ? swatches[i].Light : swatches[i].Dark;
    protected Color ink => Shade(1);
    protected Color muted => Shade(2);
    protected Color accent => Shade(3);
    protected Color panel => Shade(4);
    protected Color rail => Shade(5);
    protected Color selected => Shade(6);
    protected Color danger => Shade(8);

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint h, int attr, ref int value, int bytes);
    void TitleBar()
    {
        if (!IsHandleCreated) return;
        int dark = light ? 0 : 1;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); TitleBar(); }
    internal void Recolor(bool bright)
    {
        if (light == bright || IsDisposed) return;
        // Change colors in place to preserve unsaved config and selection.
        Color Map(Color c)
        {
            foreach (var pair in swatches)
                if (c == (bright ? pair.Dark : pair.Light)) return bright ? pair.Light : pair.Dark;
            return c;
        }
        void Apply(Control c)
        {
            var back = Map(c.BackColor); var fore = Map(c.ForeColor);
            if (c.BackColor != back) c.BackColor = back;
            if (c.ForeColor != fore) c.ForeColor = fore;
            if (c is Button b) b.FlatAppearance.MouseOverBackColor = Map(b.FlatAppearance.MouseOverBackColor);
            foreach (Control child in c.Controls) Apply(child);
        }
        light = bright; Apply(this); TitleBar(); Invalidate(true);
    }
    public PanelForm()
    {
        BackColor = Shade(0); ForeColor = ink;
        Font = new Font("Segoe UI", 15, GraphicsUnit.Pixel); StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None;
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
    }
    protected Button Button(string title, Action click, int width = 145)
    {
        var b = new Button { Text = title, FlatStyle = FlatStyle.Flat, BackColor = panel, ForeColor = ink, Width = width, Height = 35, Cursor = Cursors.Hand };
        b.FlatAppearance.BorderSize = 0; b.FlatAppearance.MouseOverBackColor = Shade(7);
        b.Click += (_, _) => click(); return b;
    }
    protected Label Caption(string s, int width = 520, int height = 32, bool heading = false) => new()
    {
        Text = s,
        Width = width,
        Height = height,
        TextAlign = ContentAlignment.MiddleLeft,
        ForeColor = heading ? ink : muted,
        Font = heading ? new Font("Segoe UI Semibold", 22, FontStyle.Regular, GraphicsUnit.Pixel) : Font
    };
}
sealed partial class SettingsWindow : PanelForm
{
    readonly Store store;
    readonly Action<string[]> post;
    readonly Label status;
    readonly FlowLayoutPanel nav = new() { Dock = DockStyle.Left, Width = 185, FlowDirection = FlowDirection.TopDown, Padding = new(12, 20, 8, 8) };
    readonly FlowLayoutPanel body = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, Padding = new(22, 16, 12, 15) };
    readonly Dictionary<string, Button> tabs = [];
    View view;
    string page = "General";
    readonly Keyboard? keyboard;
    (string?, string?, bool, bool) labKeys;
    (string?, string?, bool, bool) LabKeys => (keyboard?.PickerKey, keyboard?.OverlayKey, keyboard?.TabOverride != null, keyboard?.AltSuspended == true);
    string LabKey(string? key, string standard) => keyboard == null ? standard : view.Paused ? "Paused" : string.IsNullOrEmpty(key) ? "Tray menu" : key;
    readonly Updates? updates;
    Label? releaseStatus;
    Button? releaseAction;
    void UpdateStatus()
    {
        if (updates == null || releaseStatus == null || releaseAction == null) return;
        releaseStatus.Text = updates.Status;
        releaseAction.Text = updates.Action;
        releaseAction.Enabled = updates.Enabled;
    }
    public SettingsWindow(Store store, View view, Action<string[]> post, Keyboard? keyboard = null, Updates? updates = null, bool offline = false)
    {
        this.store = store; this.view = view; this.post = post; this.keyboard = keyboard;
        this.updates = updates; this.offline = offline;
        Text = "Spaceman Settings"; ClientSize = new(812, 635); MinimumSize = new(822, 570);
        nav.BackColor = rail;
        nav.Controls.Add(Caption("  Spaceman", 159, 57, true));
        foreach (var s in new[] { "General", "Layout", "Workspaces", "Rules", "Shortcuts", "Labs", "Activity", "Config" })
        {
            var b = Button("   " + s, () => SelectPage(s), 154); b.TextAlign = ContentAlignment.MiddleLeft;
            nav.Controls.Add(b); tabs[s] = b;
        }
        status = Caption("", 770, 42); status.Dock = DockStyle.Bottom; status.Padding = new(16, 0, 0, 0);
        Controls.Add(body); Controls.Add(nav); Controls.Add(status);
        if (offline)
        {
            status.Text = "Settings only   ·   Spaceman is not running";
            var refresh = new System.Windows.Forms.Timer { Interval = 1000 };
            refresh.Tick += (_, _) => { Recolor(Store.WindowsLight()); RefreshActivity(); };
            Disposed += (_, _) => refresh.Dispose(); refresh.Start();
        }
    }
    public void Status(View v, string error)
    {
        bool changed = view.Paused != v.Paused || view.Config.Hud != v.Config.Hud;
        bool refresh = page == "Workspaces" && !editing && (!view.Screens.SequenceEqual(v.Screens)
            || !view.Desks.Select(d => (d.Key, d.Display)).SequenceEqual(v.Desks.Select(d => (d.Key, d.Display)))
            || !view.Active.SequenceEqual(v.Active)
            || !view.Windows.Select(w => (w.App, w.Desk)).SequenceEqual(v.Windows.Select(w => (w.App, w.Desk))));
        if (page == "Shortcuts" && !editing && (view.Paused != v.Paused || view.Current.Name != v.Current.Name ||
            !ReferenceEquals(view.Config, v.Config) && (view.Config.Modifier != v.Config.Modifier ||
            view.Config.Defaults != v.Config.Defaults || !view.Config.Keys.OrderBy(k => k.Key).SequenceEqual(v.Config.Keys.OrderBy(k => k.Key)))))
            refresh = true;
        if (page is "Labs" or "Shortcuts" && !editing && (labKeys != LabKeys ||
            !ReferenceEquals(view.Config, v.Config) && !view.Config.Labs.OrderBy(k => k.Key).SequenceEqual(v.Config.Labs.OrderBy(k => k.Key))))
            refresh = true;
        if (page == "Activity" && (view.Config.Lab("activity") != v.Config.Lab("activity")
            || activity == null && (view.Paused != v.Paused || !view.Windows.SequenceEqual(v.Windows)))) refresh = true;
        view = v;
        if ((changed && page == "General") || refresh)
        {
            int scroll = -body.AutoScrollPosition.Y;
            SelectPage(page); body.AutoScrollPosition = new(0, scroll);
        }
        status.Text = error.Length > 0 ? error : v.BuiltinPaused ? "Paused   ·   Built-in display" : v.Paused ? "Paused   ·   Windows restored" : "Tiling   ·   Workspace " + v.Current.Name + "   ·   " + v.Windows.Length + " windows";
        status.ForeColor = error.Length > 0 ? danger : accent;
        RefreshActivity();
        UpdateStatus();
    }
    sealed record Destination(string Pane, string? Focus);
    internal string Page => page;
    readonly Dictionary<string, Control> destinations = new(StringComparer.OrdinalIgnoreCase);
    internal Control? Highlighted { get; private set; }
    internal bool HasDraft => editing || Recording || body.Controls.OfType<TextBox>().Any(t => t.Modified)
        || body.Controls.OfType<FlowLayoutPanel>().Any(p => p.Controls.OfType<TextBox>().Any(t => t.Modified));
    void Mark(string slug, Control row) => destinations[slug] = row;

    public void Open(string link)
    {
        Destination target = link.Equals("config", StringComparison.OrdinalIgnoreCase) ? new("Config", null) :
            Core.Call<Destination>(new { op = "destination", source = link });
        var pane = tabs.Keys.FirstOrDefault(k => k.Equals(target.Pane, StringComparison.OrdinalIgnoreCase)) ?? "General";
        if (pane == "Activity" && link.Contains("://") && !view.Config.Lab("activity")) pane = "General";
        if (pane == "General" && target.Focus == "config") pane = "Config";
        if (pane == "Activity") showWindows = false;
        SelectPage(pane);
        Show(); WindowState = FormWindowState.Normal;
        if (target.Focus is not string focus) return;
        var key = focus switch
        {
            "max-width" => "single-window-max-width",
            "single-window-height" => "single-window-max-height",
            "monitors" or "displays" => "per-display-workspaces",
            "keybindings" => "hotkeys",
            _ => focus
        };
        if (!destinations.TryGetValue(key, out var row)) return;
        Highlighted = row;
        row.BackColor = selected;
        body.ScrollControlIntoView(row);
    }
    void Row(string label, Control input, string? slug = null)
    {
        var line = new FlowLayoutPanel { Width = 548, Height = 43, BackColor = panel, Padding = new(8, 1, 0, 0) };
        var text = Caption(label, 322, 33); text.ForeColor = ink;
        line.Controls.Add(text); line.Controls.Add(input); body.Controls.Add(line);
        if (slug != null) Mark(slug, line);
    }
    void TextLine(string s, int h = 40) => body.Controls.Add(Caption(s, 544, h));
    void Toggle(string label, string key, bool value)
    {
        var c = new CheckBox { Checked = value, Width = 170, Height = 32, Text = value ? "On" : "Off", ForeColor = accent };
        c.CheckedChanged += (_, _) => { c.Text = c.Checked ? "On" : "Off"; Run("config", "set", key, c.Checked ? "true" : "false"); };
        Row(label, c, key.Split('.')[^1].Replace('_', '-'));
    }
    void Choice(string label, string key, string value, params string[] choices)
    {
        var c = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 }; c.Items.AddRange(choices); c.SelectedItem = value;
        c.SelectionChangeCommitted += (_, _) => Run("config", "set", key, c.Text);
        Row(label, c, key.Replace('_', '-'));
    }
    void Number(string label, string key, int value, int max)
    {
        var n = new NumericUpDown { Maximum = max, Minimum = key == "trackpad_swipe_threshold" ? 3 : 0, Value = value, Width = 180 };
        n.ValueChanged += (_, _) => Run("config", "set", key, n.Value.ToString()); Row(label, n, key == "gaps.inner" ? "gaps" : key);
    }
    void Run(params string[] args)
    {
        try
        {
            store.BeginEdit();
            var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "spaceman.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var process = Process.Start(psi)!;
            var error = process.StandardError.ReadToEndAsync(); var output = process.StandardOutput.ReadToEndAsync();
            if (!process.WaitForExit(4000)) throw new IOException("Config writer busy");
            if (process.ExitCode != 0) throw new IOException(error.Result);
            view = view with { Config = Core.Parse(File.ReadAllText(store.Config)) };
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "Could not save settings"); }
    }
    void SelectPage(string name)
    {
        destinations.Clear(); Highlighted = null;
        CloseActivity();
        releaseStatus = null; releaseAction = null;
        if (name != "Activity") showWindows = false;
        capture = null;
        editing = false;
        page = name;
        labKeys = LabKeys;
        foreach (var (key, b) in tabs) { b.BackColor = key == page ? selected : nav.BackColor; b.ForeColor = key == page ? accent : ink; }
        body.SuspendLayout();
        while (body.Controls.Count > 0) body.Controls[0].Dispose();
        body.Controls.Add(Caption(name, 540, 55, true));
        var source = store.ReadConfig();
        var c = source != null && Valid(source) ? Core.Parse(source) : view.Config;
        switch (name)
        {
            case "General":
                if (updates is { Available: true })
                {
                    releaseStatus = Caption("", 338, 34);
                    releaseAction = Button("", () => updates.Check(true), 182);
                    Bar(releaseStatus, releaseAction); UpdateStatus();
                    Choice("Update channel", "update_channel", c.Channel, "stable", "dev");
                }
                else TextLine("Windows edition     /     0.3.11     ·     Manual updates");
                Mark("updates", body.Controls[1]);
                Row("Automatic tiling", offline ? Button("Start Spaceman", StartAgent, 178) :
                    Button(view.Paused ? "Resume tiling" : "Pause and restore", () => post([view.Paused ? "resume" : "pause"]), 178), "tiling");
                Toggle("Pause on built-in display only", "pause_on_builtin_display", c.PauseBuiltin);
                Toggle("Workspace HUD", "hud", c.Hud);
                Choice("Tray icon", "menu_bar_icon", c.Menu, "full", "compact", "off");
                Choice("HUD contents", "hud_style", c.Style, "icons", "layouts");
                Choice("HUD position", "hud_position", c.Position, "bottom", "top");
                var appearance = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 180 };
                appearance.Items.AddRange(["System", "Light", "Dark"]);
                int AppearanceIndex() => store.Appearance switch { "light" => 1, "dark" => 2, _ => 0 };
                appearance.SelectedIndex = AppearanceIndex();
                appearance.SelectionChangeCommitted += (_, _) =>
                {
                    try { store.SetAppearance(appearance.Text.ToLowerInvariant()); post(["hud"]); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = e.Message; appearance.SelectedIndex = AppearanceIndex(); }
                };
                Row("HUD appearance", appearance, "hud-appearance");
                if (!offline) Row("Preview workspace strip", Button("Show HUD", () => post(["hud"]), 178));
                Choice("Move pointer with focus", "mouse_follows_focus", c.Mouse, "off", "window", "display");
                var login = new CheckBox { Checked = Program.Login, Text = "At sign-in", Height = 31, Width = 175 };
                login.CheckedChanged += (_, _) => Program.SetLogin(login.Checked); Row("Start Spaceman silently", login, "login");
                LinkOption();
                if (offline) { Row("Setup tour", Button("Start Spaceman", StartAgent, 178), "setup-tour"); break; }
                Row("Setup tour", Button("Run tour", () => post(["tour"]), 178), "setup-tour");
                TextLine("Preview a one-time arrangement grouped by app. Undo restores the previous workspaces.", 50);
                body.Controls.Add(Button("Preview arrangement…", () => post(["preview"]), 244));
                body.Controls.Add(Button("Undo arrangement", () => post(["undo"]), 244));
                body.Controls.Add(Button("Quit and restore windows", () => post(["quit"]), 244)); break;
            case "Layout":
                Choice("New windows", "layout", c.Layout, "dwindle", "columns");
                Toggle("Float new windows", "float_new_windows", c.FloatNew);
                TextLine("Gaps in physical pixels");
                foreach (var edge in new[] { "inner", "left", "right", "top", "bottom" }) Number(char.ToUpper(edge[0]) + edge[1..], "gaps." + edge, c.Spacing.GetProperty(edge).GetInt32(), edge == "inner" ? 48 : 128);
                TextLine("For a lone tile, set a limit of at least 320 pixels or 0 for no limit.");
                foreach (var dim in new[] { "width", "height" })
                {
                    string key = "single_window_max_" + dim;
                    var val = new TextBox { Text = c.Spacing.GetProperty(key).ToString(), Width = 180 };
                    val.Validated += (_, _) => { if (val.Modified) { Run("config", "set", key, val.Text); val.Modified = false; } };
                    Row("Maximum " + dim, val, key.Replace('_', '-'));
                }
                break;
            case "Workspaces":
            case "Rules":
                if (source == null || !Valid(source))
                    TextLine("Open Config to check the file, or try this page again when the file is available.", 65);
                else if (name == "Workspaces") WorkspaceList(source, c);
                else RuleList(source);
                break;
            case "Shortcuts":
                if (source == null || !Valid(source)) TextLine("Open Config to check the file, or try again when the file is available.", 65);
                else ShortcutList(source, c);
                break;
            case "Labs":
                string picker = c.Lab("command_tab") ? LabKey(keyboard?.PickerKey, "Ctrl+Alt+Space") : "Ctrl+Alt+Space";
                string actions = c.Lab("window_overlay") ? LabKey(keyboard?.OverlayKey, "Ctrl+Alt+O") : "Ctrl+Alt+O";
                TextLine(keyboard?.AltSuspended == true && c.Lab("alt_tab")
                    ? "Windows has Alt + Tab for this session. Turn the option off and on to use Spaceman again."
                    : "Alt + Tab can open Spaceman while tiling. Ctrl + Alt + Tab keeps the Windows switcher available.", 49);
                foreach (var key in c.Labs.Where(x => x.Key != "alt_tab"))
                {
                    string title = key.Key switch
                    {
                        "command_tab" => "Desk switcher    ·    " + picker,
                        "window_overlay" => "Window overlay    ·    " + actions,
                        "scratchpad" => "Scratchpad    ·    Alt+\\   /   Alt+Shift+\\",
                        _ => char.ToUpperInvariant(key.Key[0]) + key.Key[1..].Replace('_', ' ')
                    };
                    Toggle(title, "labs." + key.Key, key.Value);
                }
                Toggle("Replace Windows Alt + Tab", "labs.alt_tab", c.Lab("alt_tab"));
                break;
            case "Activity":
                ActivityPage(c.Lab("activity")); break;
            case "Config":
                TextLine(store.Config, 48); Mark("config", body.Controls[1]);
                if (source == null) { TextLine("Config is missing or busy. Open Config again when it is available.", 60); break; }
                string loaded = source;
                var editor = new TextBox { Multiline = true, ScrollBars = ScrollBars.Both, AcceptsTab = true, WordWrap = false, Width = 537, Height = 335, Font = new("Consolas", 15, GraphicsUnit.Pixel), BackColor = panel, ForeColor = ink, Text = loaded.ReplaceLineEndings() };
                body.Controls.Add(editor); var result = Caption("", 540, 62);
                body.Controls.Add(Button("Validate and save", () =>
                {
                    try
                    {
                        Core.Parse(editor.Text);
                        store.BeginEdit();
                        if (File.ReadAllText(store.Config) != loaded) throw new IOException("Config changed on disk. Open Config again to reload.");
                        Core.Call<bool>(new { op = "save", source = editor.Text, before = loaded }); loaded = editor.Text; editor.Modified = false; result.Text = "Saved. Spaceman reloads changes automatically.";
                    }
                    catch (Exception e) { result.Text = e.Message; }
                }, 185)); body.Controls.Add(result); break;
        }
        body.ResumeLayout(); body.AutoScrollPosition = Point.Empty;
    }

    static bool Valid(string s) { try { Core.Parse(s); return true; } catch { return false; } }
}
