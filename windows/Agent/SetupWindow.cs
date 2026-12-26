using System.Drawing.Drawing2D;

namespace Spaceman;

// The UI gets a title-free plan. Only the worker can resolve or move a slot.
sealed class SetupWindow : PanelForm
{
    readonly Func<Func<Manager, string>, Task<string>> dispatch;
    readonly Action<string[]> post;
    readonly ContextMenuStrip choices = new();
    readonly Dictionary<uint, string> targets = [];
    readonly Dictionary<(int, bool), Font> fonts = [];
    SetupPlan? plan;
    bool busy, login, changedLogin, loginEdited;
    readonly Func<bool> loginStatus;
    readonly Action<bool> setLogin;
    uint carried;
    float scale = 1;
    Label? error;
    Button? next;
    readonly ToolTip hints = new();
    internal int Step { get; private set; }
    int Px(int value) => (int)Math.Round(value * scale);
    Font Face(int size, bool bold = false)
    {
        if (!fonts.TryGetValue((size, bold), out var f))
            fonts[(size, bold)] = f = new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size * scale, GraphicsUnit.Pixel);
        return f;
    }
    internal SetupWindow(Func<Func<Manager, string>, Task<string>> execute, Action<string[]> send, Func<bool>? readLogin = null, Action<bool>? writeLogin = null)
    {
        dispatch = execute; post = send; loginStatus = readLogin ?? (() => Program.Login); setLogin = writeLogin ?? Program.SetLogin; login = loginStatus(); Text = "Spaceman setup";
        MaximizeBox = false; FormBorderStyle = FormBorderStyle.FixedSingle; DoubleBuffered = true;
        FormClosing += (_, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
    }
    internal bool ShowAccess()
    {
        // Preserve an in-progress arrangement, including its one-shot undo.
        if (busy || Step > 1) return false;
        if (Step == 0) Page(1);
        return true;
    }
    internal void Begin(bool welcome, bool access = false)
    {
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        scale = Math.Max(.55f, Math.Min(DeviceDpi / 96f, Math.Min((area.Width - 48) / 868f, (area.Height - 90) / 604f)));
        ClientSize = new(Px(868), Px(604));
        StartPosition = FormStartPosition.Manual;
        Location = new(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        Page(access ? 1 : 0); Show(); Activate();
        if (!welcome && !access) LoadPlan();
    }
    T Place<T>(T c, int x, int y, int width, int height, Control? owner = null) where T : Control
    {
        c.SetBounds(Px(x), Px(y), Px(width), Px(height));
        (owner ?? this).Controls.Add(c);
        return c;
    }
    Label Copy(string text, int x, int y, int width, int height, int size = 15, bool strong = false, Control? owner = null)
    {
        return Place(new Label
        {
            Text = text,
            UseMnemonic = false,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Face(size, strong),
            ForeColor = strong ? ink : muted,
            AutoEllipsis = true
        }, x, y, width, height, owner);
    }
    Button ActionButton(string text, int x, int y, int width, Action click, bool primary = false)
    {
        var b = Button(text, click); b.Font = Face(15, true); b.UseMnemonic = false;
        if (primary) { b.BackColor = accent; b.ForeColor = BackColor; b.FlatAppearance.MouseOverBackColor = accent; next = b; AcceptButton = b; }
        return Place(b, x, y, width, 41);
    }
    Panel Card(Control host, int x, int y, int width, int height)
    {
        var box = Place(new Panel { BackColor = panel }, x, y, width, height, host);
        using var path = Capsule.Round(box.ClientRectangle, Px(10));
        box.Region = new Region(path); return box;
    }
    void Page(int step)
    {
        SuspendLayout();
        try
        {
            Step = step; AcceptButton = null; next = null; choices.Close(); hints.RemoveAll();
            while (Controls.Count > 0) Controls[0].Dispose();
            Copy("SPACEMAN", 40, 20, 210, 26, 13, true).ForeColor = accent;
            Copy($"Step {step + 1} of 4", 703, 20, 122, 26, 13).TextAlign = ContentAlignment.MiddleRight;
            Copy(new[] { "Make room for your work", "Before you start", "Your workspaces", "Try your shortcuts" }[step], 38, 50, 780, 52, 33, true);
            error = Copy("", 40, 494, 786, 41, 14); error.ForeColor = danger;
            switch (step)
            {
                case 0:
                    Copy("Keep related apps together and switch between groups from your keyboard.", 40, 106, 782, 32, 17);
                    Intro(0, "01", "Tile open windows", "Windows share the available space. Drag a border to adjust the split.");
                    Intro(1, "02", "Choose your workspaces", "Review a suggested layout, then move individual apps or leave them floating.");
                    Intro(2, "03", "Get back to your desktop", "Pause from the tray to restore windows to their original positions.");
                    ActionButton("Get started", 649, 539, 176, () => Page(1), true);
                    break;
                case 1:
                    Copy("Spaceman runs in your Windows session. You can change these options in Settings.", 40, 106, 782, 32, 16);
                    Intro(0, "01", "Window access", "Use the same privilege level as your apps. Elevated windows may stay in place.");
                    Intro(1, "02", "Keyboard shortcuts", "Spaceman checks shortcuts before tiling. Windows keeps Alt + Tab by default.");
                    var opt = Card(this, 40, 373, 785, 94);
                    var check = Place(new CheckBox { Text = "Start Spaceman at sign-in", Font = Face(16, true), ForeColor = ink, Checked = login }, 24, 9, 540, 36, opt);
                    check.CheckedChanged += (_, _) => { login = check.Checked; loginEdited = true; };
                    Copy("Start silently in the notification area. This takes effect when you confirm.", 24, 44, 744, 32, 14, false, opt);
                    ActionButton("Back", 40, 539, 112, () => Page(0));
                    ActionButton("Continue", 649, 539, 176, LoadPlan, true);
                    break;
                case 2:
                    Copy("Click an app to move it to the next workspace. Drag it or right-click to choose a destination.", 40, 100, 783, 38, 15);
                    if (plan != null) Board(plan);
                    ActionButton("Back", 40, 539, 100, () => Page(1));
                    ActionButton("Refresh", 150, 539, 110, LoadPlan);
                    if (plan != null)
                    {
                        ActionButton("Skip", 533, 539, 106, () => Confirm(true));
                        ActionButton(plan.Paused ? targets.Count == 0 ? "Start tiling" : "Arrange & start" : "Arrange", 649, 539, 176, () => Confirm(false), true);
                    }
                    break;
                case 3:
                    Copy("Tiling is on. Use the shortcuts below or click a workspace to try it.", 40, 106, 783, 32, 16);
                    var active = plan!.Desks.Where(d => d.Display == 0).Take(3).ToArray();
                    for (int i = 0; i < active.Length; i++)
                    {
                        var desk = active[i];
                        var key = plan.Keys.FirstOrDefault(k => k.Value == "switch " + desk.Name).Key;
                        var tile = Card(this, 40 + i * 265, 169, 253, 145);
                        Copy("Workspace " + desk.Name, 20, 16, 218, 34, 18, true, tile);
                        var go = Button(key == null ? "Switch" : Pretty(key), () => post(["switch-target", desk.Key]));
                        go.Font = Face(16, true); go.ForeColor = accent; go.BackColor = selected;
                        Place(go, 20, 68, 212, 48, tile);
                    }
                    Intro(2, "04", "See your open apps", "Hover at the center of the configured screen edge or use Show workspace HUD in the tray.");
                    ActionButton("Undo & restore", 40, 539, 172, Undo);
                    ActionButton("Show HUD", 533, 539, 106, () => post(["hud"]));
                    ActionButton("Done", 649, 539, 176, Close, true);
                    break;
            }
        }
        finally { ResumeLayout(true); }
    }
    static string Pretty(string key) => string.Join(" + ", key.Split('+').Select(p => p switch
    {
        "ctrl" => "Ctrl",
        "alt" => "Alt",
        "cmd" => "Win",
        "shift" => "Shift",
        _ => p.ToUpperInvariant()
    }));
    void Intro(int index, string num, string title, string message)
    {
        var card = Card(this, 40, 155 + index * 109, 785, 94);
        Copy(num, 22, 8, 55, 78, 22, true, card).ForeColor = accent;
        Copy(title, 80, 10, 688, 35, 18, true, card);
        Copy(message, 80, 43, 688, 40, 15, false, card);
    }
    internal bool Choose(uint slot, string target)
    {
        if (plan == null || !targets.ContainsKey(slot) || target != "float" && !plan.Desks.Any(d => d.Key == target)) return false;
        targets[slot] = target; Page(2); return true;
    }
    internal Dictionary<uint, string> Selection() => new(targets);
    void Destinations(SetupRow w, Control source)
    {
        while (choices.Items.Count != 0) choices.Items[0].Dispose();
        TrayDesks.ApplyTheme(choices);
        void Add(string label, string id)
        {
            var item = new ToolStripMenuItem(label) { Checked = targets[w.Slot] == id };
            item.Click += (_, _) => Choose(w.Slot, id); choices.Items.Add(item);
        }
        bool many = plan!.Desks.Any(d => d.Display != 0);
        foreach (var desk in plan.Desks.OrderBy(d => d.Display))
            Add((many ? $"Display {desk.Display + 1}    ·    " : "") + "Workspace " + desk.Name, desk.Key);
        choices.Items.Add(new ToolStripSeparator()); Add("Float", "float"); choices.Show(source, new Point(0, source.Height));
    }
    internal record Mini(float[] Frame, float Header, float[][] Tiles);
    internal record Geometry(float Width, float Strip, Mini[] Cards);
    internal static Geometry Measure(Desk[] desks, int[] counts) => Core.Call<Geometry>(new
    {
        op = "setup-board",
        rows = desks.Select((d, i) => new { d.Name, d.Display, count = counts[i] })
    });
    void DropZone(Control box, string key)
    {
        box.AllowDrop = true;
        box.DragEnter += (_, e) => { if (carried != 0 && targets.ContainsKey(carried)) e.Effect = DragDropEffects.Move; };
        box.DragDrop += (_, e) => { uint id = carried; if (id != 0) BeginInvoke(() => Choose(id, key)); };
    }
    void Board(SetupPlan data)
    {
        var scroll = Place(new Panel { AutoScroll = true }, 40, 144, 790, 348);
        var desks = data.Desks.OrderBy(d => d.Display).ToArray();
        bool many = desks.Any(d => d.Display != 0);
        SetupRow[] Members(string key) => data.Rows.Where(r => targets.GetValueOrDefault(r.Slot, r.Target) == key).ToArray();
        var groups = desks.Select(d => Members(d.Key)).ToArray();
        var board = Measure(desks, groups.Select(a => a.Length).ToArray());
        int S(float x) => (int)Math.Round(x * 768 / board.Width);
        int shift = 0;
        for (int i = 0; i < desks.Length; i++)
        {
            var desk = desks[i]; var mini = board.Cards[i];
            var frame = mini.Frame; int x = S(frame[0]), y = S(frame[1]) + shift;
            int width = S(frame[2]), height = S(frame[3]);
            if (many && (i == 0 || desks[i - 1].Display != desk.Display))
                Copy("Display " + (desk.Display + 1), x, S(mini.Header) - 22 + shift, width, 20, 13, false, scroll);
            var caption = Copy(desk.Name, x + 2, S(mini.Header) + shift, 30, 24, 15, true, scroll);
            var key = data.Keys.FirstOrDefault(k => k.Value == "switch " + desk.Name).Key;
            if (key != null) Copy(Pretty(key), x + 30, S(mini.Header) + shift, width - 31, 24, 12, false, scroll).TextAlign = ContentAlignment.MiddleRight;
            DropZone(caption, desk.Key);
            bool dense = groups[i].Length > 5;
            int rows = (groups[i].Length + 3) / 4;
            var tile = Card(scroll, x, y, width, dense ? Math.Max(height, rows * 33 + 9) : height);
            tile.BackColor = rail; DropZone(tile, desk.Key);
            if (groups[i].Length == 0)
            {
                var empty = Copy("Empty", 0, 0, width, height, 13, false, tile);
                empty.TextAlign = ContentAlignment.MiddleCenter;
                DropZone(empty, desk.Key);
            }
            for (int j = 0; j < groups[i].Length; j++)
            {
                var w = groups[i][j];
                var b = mini.Tiles[j]; int left = S(b[0]) - x, top = S(b[1]) - y + shift;
                int tw = S(b[0] + b[2]) - S(b[0]), th = S(b[1] + b[3]) - S(b[1]);
                if (dense) { left = 6 + j % 4 * 33; top = 6 + j / 4 * 33; tw = th = 30; }
                AppButton(tile, w, "Workspace " + desk.Name, desk.Key, desks[(i + 1) % desks.Length].Key, left, top, tw, th);
            }
            if ((i + 1) % 5 == 0 || i == desks.Length - 1)
            {
                int tallest = groups.Skip(i - i % 5).Take(i % 5 + 1).Max(g => g.Length);
                if (tallest > 5) shift += Math.Max(0, ((tallest + 3) / 4) * 33 + 9 - height);
            }
        }
        var floats = Members("float");
        var strip = Card(scroll, 0, S(board.Strip) + shift, 768, Math.Max(46, ((floats.Length + 14) / 15) * 40 + 6));
        strip.BackColor = rail; DropZone(strip, "float");
        var title = Copy("Floating", 13, 2, 99, 40, 14, true, strip); DropZone(title, "float");
        if (floats.Length == 0)
        {
            var empty = Copy("Drag an app here to float it", 112, 2, 510, 40, 14, false, strip);
            DropZone(empty, "float");
        }
        for (int i = 0; i < floats.Length; i++)
            AppButton(strip, floats[i], "Floating", "float", desks[0].Key, 110 + i % 15 * 42, 5 + i / 15 * 40, 36, 36);
        error!.ForeColor = muted;
        int fixedCount = data.Rows.Length - targets.Count;
        error.Text = targets.Count == 0 ? "No movable windows. Refresh after opening an app." : fixedCount > 0 ?
            $"{fixedCount} fixed, pinned or rule-managed windows stay in place. This arrangement creates no rules." :
            data.Paused ? "Skip starts tiling without regrouping your windows. Closing keeps tiling paused." : "This changes only the open windows. You can undo it from Settings.";
    }
    void AppButton(Panel tile, SetupRow w, string label, string key, string nextKey, int x, int y, int width, int height)
    {
        bool locked = w.Lock != "";
        string app = Path.GetFileNameWithoutExtension(w.App);
        var item = Button("", () => { }, width);
        item.AccessibleName = app + ", " + label + (locked ? ", " + w.Lock : "");
        item.Tag = w.Slot;
        hints.SetToolTip(item, locked ? app + " · " + w.Lock : app + " · Right-click to choose a destination");
        item.Cursor = locked ? Cursors.Default : Cursors.Hand; item.TabStop = !locked;
        Place(item, x, y, width, height, tile);
        using var shape = Capsule.Round(item.ClientRectangle, Px(6));
        item.Region = new Region(shape);
        item.Paint += (_, e) =>
        {
            var g = e.Graphics; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            var icon = Effects.IconFor(new ViewWindow(w.Slot, w.Pid, w.App, key, default, false, false, false, false, 0));
            int size = Math.Min(Px(37), Math.Max(Px(12), Math.Min(item.Width, item.Height) - Px(8)));
            var rect = new Rectangle((item.Width - size) / 2, (item.Height - size) / 2, size, size);
            if (icon != null) g.DrawImage(icon, rect);
            else TextRenderer.DrawText(g, app.Length == 0 ? "?" : app[..1].ToUpperInvariant(), Face(16, true), rect, accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (locked) { using var brush = new SolidBrush(muted); g.FillEllipse(brush, item.Width - Px(11), Px(5), Px(6), Px(6)); }
        };
        DropZone(item, key);
        if (locked) return;
        Point? start = null;
        item.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) start = e.Location; };
        item.MouseUp += (_, e) => { start = null; if (e.Button == MouseButtons.Right) Destinations(w, item); };
        item.KeyDown += (_, e) => { if (e.KeyCode == Keys.Apps || e.KeyData == (Keys.Shift | Keys.F10)) { e.Handled = true; Destinations(w, item); } };
        item.MouseMove += (_, e) =>
        {
            if (start is Point p && e.Button == MouseButtons.Left && Math.Abs(p.X - e.X) + Math.Abs(p.Y - e.Y) > Px(5))
            {
                start = null; item.Capture = false; carried = w.Slot;
                try { item.DoDragDrop("Spaceman window", DragDropEffects.Move); } finally { carried = 0; }
            }
        };
        item.Click += (_, _) => Choose(w.Slot, nextKey);
    }
    void Run(Func<Task> execute)
    {
        if (busy) return;
        async void Work()
        {
            busy = true; Enabled = false;
            try { await execute(); }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                if (!IsDisposed && error != null) { error.ForeColor = danger; error.Text = ex.Message; }
            }
            finally { busy = false; if (!IsDisposed) Enabled = true; }
        }
        Work();
    }
    async Task<string> Send(Func<Manager, string> command)
    {
        var text = await dispatch(command);
        if (text.StartsWith("error: ")) throw new ArgumentException(text[7..]);
        return text;
    }
    internal void LoadPlan() => Run(async () =>
    {
        plan = null; Page(2);
        var raw = await Send(m => Core.Encode(m.PreviewSetup()));
        if (!IsDisposed) Present(Core.Read<SetupPlan>(raw));
    });
    internal void Present(SetupPlan snapshot)
    {
        plan = snapshot; targets.Clear();
        foreach (var row in plan.Rows.Where(x => x.Lock == "")) targets[row.Slot] = row.Target;
        Page(2);
    }
    internal void Confirm(bool skip) => Run(async () =>
    {
        var choice = Selection(); var token = plan!.Token;
        await Send(m => m.AcceptSetup(token, choice, skip));
        if (IsDisposed) return;
        if (!skip) Page(3);
        if (loginEdited && login != loginStatus()) { setLogin(login); changedLogin = true; }
        if (skip) { busy = false; Close(); }
    });
    internal void Undo() => Run(async () =>
    {
        var raw = await Send(m => { m.Command(["undo"]); return Core.Encode(m.PreviewSetup()); });
        if (IsDisposed) return;
        Present(Core.Read<SetupPlan>(raw));
        if (changedLogin) { if (loginStatus() == login) setLogin(!login); login = loginStatus(); loginEdited = false; changedLogin = false; }
    });
    internal void Advance() => next?.PerformClick();
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) { hints.Dispose(); choices.Dispose(); foreach (var font in fonts.Values) font.Dispose(); fonts.Clear(); }
    }
}
