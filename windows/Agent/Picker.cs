namespace Spaceman;

sealed class Picker : PanelForm
{
    readonly View view;
    readonly ViewWindow[] all;
    readonly ListBox list = new()
    {
        BorderStyle = BorderStyle.None,
        IntegralHeight = false,
        DrawMode = DrawMode.OwnerDrawFixed,
        ItemHeight = 36,
        AccessibleName = "Windows by recent use"
    };
    readonly FlowLayoutPanel desks = new() { AutoScroll = true, AccessibleName = "Workspaces" };
    readonly Action<string[]> post;
    readonly Button filter;
    bool local;
    Desk? selectedDesk;
    ViewWindow? Item => list.SelectedItem as ViewWindow;
    IEnumerable<ViewWindow> Items => list.Items.Cast<ViewWindow>();

    public Picker(View v, bool actions, Action<string[]> post)
    {
        this.post = post; view = v; list.BackColor = rail; list.ForeColor = ink;
        Text = actions ? "Window actions" : "Desk switcher";
        ClientSize = new(804, 528); MaximizeBox = false; FormBorderStyle = FormBorderStyle.FixedDialog; TopMost = true;
        all = v.Windows.OrderByDescending(w => actions && w.Slot == v.Focus).ThenByDescending(w => w.Recent).ToArray();
        var title = Caption(Text, 300, 42, true); title.Location = new(20, 10);
        filter = Button("Current only   D", ToggleFilter, 153); filter.Location = new(629, 14);
        Controls.AddRange([title, filter, list, desks]);
        list.SetBounds(20, 64, 300, 357); desks.SetBounds(334, 61, 454, 363);
        list.DrawItem += (_, e) =>
        {
            if (e.Index < 0 || list.Items[e.Index] is not ViewWindow w) return;
            var active = (e.State & DrawItemState.Selected) != 0 && selectedDesk == null;
            using var brush = new SolidBrush(active ? selected : list.BackColor);
            e.Graphics.FillRectangle(brush, e.Bounds);
            string kind = w.Scratch ? "Scratch" : w.Pinned ? "Pin" : w.Floating ? "Float" : "";
            void Label(string text, int x, int width, Color color) => TextRenderer.DrawText(e.Graphics, text, Font, new Rectangle(x, e.Bounds.Top, width, e.Bounds.Height), color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            Label(v.Desks.FirstOrDefault(d => d.Key == w.Desk)?.Name ?? "–", 8, 35, accent);
            Label(w.App, 47, 163, ink); Label(kind, 216, 63, muted);
        };
        list.SelectedIndexChanged += (_, _) => { selectedDesk = null; Redraw(); };
        list.MouseDown += (_, e) => { if (list.IndexFromPoint(e.Location) >= 0) { selectedDesk = null; Redraw(); } };
        list.DoubleClick += (_, _) => Choose();
        DragSource(list, () => Item);
        foreach (var d in v.Desks)
        {
            var card = new Button
            {
                Width = 136,
                Height = 111,
                FlatStyle = FlatStyle.Flat,
                BackColor = panel,
                Cursor = Cursors.Hand,
                TabStop = false,
                AllowDrop = true,
                AccessibleName = "Workspace " + d.Name + ", display " + (d.Display + 1),
                Tag = d
            };
            card.FlatAppearance.BorderSize = 0;
            card.Paint += (_, e) => PaintDesk(e.Graphics, d, card.ClientRectangle);
            ViewWindow? Hit() => Tiles(d).Reverse().FirstOrDefault(w => Miniature(w, d).Contains(card.PointToClient(Cursor.Position)));
            card.Click += (_, _) => { if (Hit() is { } w) Send(w, "focus-selected"); else Switch(d); };
            DragSource(card, Hit);
            DropTarget(card, w => Send(w, "move", d.Key));
            desks.Controls.Add(card);
        }
        var bar = new FlowLayoutPanel { Location = new(17, 435), Size = new(775, 44) };
        var floating = Button("Float / tile   F", () => Action("float"), 127);
        DropTarget(floating, w => Send(w, "float"));
        bar.Controls.AddRange([Button("Focus   Enter",Choose,126),floating,Button("Pin / unpin",()=>Action("pin"),115),
            Button("Bring here   M",()=>Action("bring"),134),Button("Fullscreen layout",()=>Action("fullscreen"),158),Button("Esc",Close,65)]);
        Controls.Add(bar);
        var help = Caption("Tab cycles apps.  ` cycles windows.  ← → select a desk.  Drag a window to move it.", 764, 32);
        help.Location = new(20, 482); Controls.Add(help);
        Populate();
        if (!actions && list.Items.Count > 1) list.SelectedIndex = 1;
        Shown += (_, _) => list.Focus();
    }
    void DragSource(Control control, Func<ViewWindow?> hit)
    {
        Point from = default; ViewWindow? dragging = null;
        control.MouseDown += (_, e) => { from = e.Location; dragging = e.Button == MouseButtons.Left ? hit() : null; };
        control.MouseMove += (_, e) =>
        {
            if (dragging == null || e.Button != MouseButtons.Left || Math.Abs(from.X - e.X) + Math.Abs(from.Y - e.Y) < 8) return;
            var w = dragging; dragging = null;
            control.DoDragDrop(w, DragDropEffects.Move);
        };
        control.MouseUp += (_, _) => dragging = null;
    }
    void DropTarget(Control control, Action<ViewWindow> drop)
    {
        control.AllowDrop = true;
        control.DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(typeof(ViewWindow)) == true ? DragDropEffects.Move : DragDropEffects.None;
        control.DragDrop += (_, e) => { if (e.Data?.GetData(typeof(ViewWindow)) is ViewWindow w && all.Contains(w)) drop(w); };
    }
    IEnumerable<ViewWindow> Tiles(Desk d) => all.Where(w => w.Desk == d.Key).OrderBy(w => w.Floating || w.Scratch).ThenBy(w => w.Recent);
    Rectangle Miniature(ViewWindow w, Desk d)
    {
        var area = view.Screens[d.Display].Area;
        int X(int x) => Math.Clamp((int)((x - area.X) * 118.0 / Math.Max(1, area.Width)), 0, 118);
        int Y(int y) => Math.Clamp((int)((y - area.Y) * 68.0 / Math.Max(1, area.Height)), 0, 68);
        var b = w.Frame; int x = X(b.X), y = Y(b.Y);
        return new(9 + x, 33 + y, Math.Max(2, X(b.X + b.Width) - x - 2), Math.Max(2, Y(b.Y + b.Height) - y - 2));
    }
    void PaintDesk(Graphics g, Desk d, Rectangle rect)
    {
        bool chosen = selectedDesk == d || selectedDesk == null && Item?.Desk == d.Key;
        using var border = new Pen(chosen ? accent : Color.FromArgb(63, 70, 80), chosen ? 2 : 1);
        g.DrawRectangle(border, 1, 1, rect.Width - 3, rect.Height - 3);
        string label = d.Name + (view.Screens.Length > 1 ? "   /   D" + (d.Display + 1) : "");
        TextRenderer.DrawText(g, label, Font, new Point(7, 6), chosen ? accent : ink);
        if (view.Active.Contains(d.Key)) { using var dot = new SolidBrush(Color.FromArgb(127, 220, 178)); g.FillEllipse(dot, 111, 12, 8, 8); }
        using var empty = new SolidBrush(BackColor); g.FillRectangle(empty, 8, 32, 119, 69);
        foreach (var w in Tiles(d))
        {
            var tile = Miniature(w, d);
            using var brush = new SolidBrush(w == Item && selectedDesk == null ? accent : w.Floating || w.Scratch ? Color.FromArgb(203, 166, 235) : Color.FromArgb(95, 115, 135));
            g.FillRectangle(brush, tile);
            if (tile.Width > 18 && tile.Height > 19 && w.App.Length > 0)
                TextRenderer.DrawText(g, w.App[..1].ToUpperInvariant(), Font, tile, BackColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }
    void Redraw() { list.Invalidate(); desks.Invalidate(true); }
    void Populate()
    {
        selectedDesk = null; list.Items.Clear();
        foreach (var w in all.Where(w => !local || w.Desk == view.Current.Key)) list.Items.Add(w);
        if (list.Items.Count > 0) list.SelectedIndex = 0;
        Redraw();
    }
    void ToggleFilter() { local = !local; filter.Text = local ? "All windows   D" : "Current only   D"; Populate(); }
    void Send(ViewWindow w, string action, params string[] args)
    {
        if (IsDisposed) return;
        Close(); post(["selected", w.Slot.ToString(), action, .. args]);
    }
    void Action(string action) { if (selectedDesk == null && Item is { } w) Send(w, action); }
    void Switch(Desk d) { Close(); post(["switch-target", d.Key]); }
    void Choose() { if (selectedDesk is { } d) Switch(d); else Action("focus-selected"); }
    void SelectDesk(Desk desk) { selectedDesk = desk; desks.ScrollControlIntoView(desks.Controls.Cast<Control>().First(c => Equals(c.Tag, desk))); Redraw(); }
    public void Next(int delta = 1, bool sameApp = false)
    {
        if (Item is not { } current) return;
        var candidates = sameApp ? Items.Where(w => w.App == current.App).ToList() : Items.DistinctBy(w => w.App).ToList();
        int i = candidates.FindIndex(w => sameApp ? w == current : w.App == current.App);
        selectedDesk = null; list.SelectedItem = candidates[(i + delta + candidates.Count) % candidates.Count]; Redraw();
    }
    internal bool HandleKey(Keys keys)
    {
        var key = keys & Keys.KeyCode;
        int step = keys.HasFlag(Keys.Shift) ? -1 : 1;
        switch (key)
        {
            case Keys.Escape: Close(); break;
            case Keys.Enter: Choose(); break;
            case Keys.D: ToggleFilter(); break;
            case Keys.F: Action("float"); break;
            case Keys.M: Action("bring"); break;
            case Keys.Tab: Next(step); break;
            case Keys.Oemtilde: Next(step, true); break;
            case Keys.H:
            case Keys.Left:
            case Keys.L:
            case Keys.Right:
                int i = Array.FindIndex(view.Desks, d => d.Key == (selectedDesk?.Key ?? Item?.Desk ?? view.Current.Key));
                SelectDesk(view.Desks[(i + (key is Keys.Left or Keys.H ? -1 : 1) + view.Desks.Length) % view.Desks.Length]); break;
            case Keys.Down:
            case Keys.J:
            case Keys.Up:
            case Keys.K:
                if (selectedDesk is { } d)
                {
                    var w = Items.FirstOrDefault(w => w.Desk == d.Key);
                    if (w != null) list.SelectedItem = w;
                    selectedDesk = null; Redraw();
                }
                else if (list.Items.Count > 0) list.SelectedIndex = Math.Clamp(list.SelectedIndex + (key is Keys.Up or Keys.K ? -1 : 1), 0, list.Items.Count - 1);
                break;
            case >= Keys.D0 and <= Keys.D9:
                var name = key == Keys.D0 ? "10" : (key - Keys.D0).ToString();
                if (view.Desks.Where(x => x.Name == name).OrderByDescending(x => x.Display == view.Current.Display).FirstOrDefault() is { } desk) SelectDesk(desk);
                break;
            default: return false;
        }
        return true;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData) => HandleKey(keyData) || base.ProcessCmdKey(ref msg, keyData);
}
