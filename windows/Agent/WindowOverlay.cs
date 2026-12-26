namespace Spaceman;

sealed class WindowOverlay : Capsule
{
    readonly Action<string[]> post;
    readonly Func<bool> bright;
    readonly Layer shade = new() { Opacity = .33, BackColor = Color.FromArgb(8, 10, 14) };
    long held, lastChord;
    bool cancelled;
    public bool Tracking => held != 0;
    ViewWindow? selected;
    internal record Chip(RectangleF Box, string Text, string Hint, string[] Action, bool On);
    internal readonly List<Chip> Items = [];
    Chip? hot;
    protected override float Radius => 18;
    public WindowOverlay(Action<string[]> post, Func<bool>? bright = null)
    {
        this.post = post; this.bright = bright ?? (() => false);
    }
    public void Dismiss() { cancelled = true; shade.Hide(); base.Dismiss(true); selected = null; hot = null; }
    public void UpdateHold(View view, bool blocked)
    {
        if (blocked || view.Paused || !view.Config.Lab("window_overlay"))
        { if (Visible) Dismiss(); held = 0; return; }
        long now = Environment.TickCount64;
        int mods = (Native.Down(18) ? 1 : 0) | (Native.Down(17) ? 2 : 0) | (Native.Down(16) ? 4 : 0) | (Native.Down(91) || Native.Down(92) ? 8 : 0);
        int want = (int)(Native.Chord(view.Config.Modifier + "+shift+o").Mod & 15);
        if (mods != want) { if (Visible) Dismiss(); held = 0; cancelled = false; return; }
        if (cancelled) return;
        if (held == 0) held = now;
        var p = Native.Pointer;
        bool hover = Over(p);
        if ((Native.Down(1) && !hover) || Native.Down(2) || Native.Down(4)) { Dismiss(); return; }
        for (int k = 8; k <= 254; k++)
        {
            if (k is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165) continue;
            if (Native.Down(k)) { lastChord = now; Dismiss(); return; }
        }
        if (now - held < (now - lastChord < 2000 ? 320 : 150)) return;
        if (Visible) Recolor(bright());
        if (hover && view.Windows.Any(w => w.Slot == selected?.Slot && w.Visible)) return;
        uint h = unchecked((uint)Native.GetAncestor(Native.WindowFromPoint(p), 2));
        if (shade.Visible && h == (uint)shade.Handle && selected != null) h = selected.Handle;
        var w = view.Windows.FirstOrDefault(x => x.Handle == h && x.Visible) ?? view.Windows.FirstOrDefault(x => x.Slot == view.Focus && x.Visible);
        if (w == null) { if (Visible) { Dismiss(); cancelled = false; } return; }
        if (selected?.Slot != w.Slot || selected.Frame != w.Frame || !Visible) Present(view, w);
    }
    internal void Present(View v, ViewWindow w, float? dpi = null)
    {
        selected = w; hot = null; Items.Clear();
        var area = v.Screens[v.Desks.First(d => d.Key == w.Desk).Display].Area;
        float factor = dpi ?? ScaleAt(area.Center);
        int limit = Math.Max(180, (int)(Math.Min(area.Width - 24, Math.Max(210, w.Frame.Width - 20)) / factor));
        int x = 10, y = 46, width = 0;
        void Add(string text, int span, string hint, bool on, params string[] action)
        {
            if (x + span > limit - 10 && x > 10) { x = 10; y += 34; }
            Items.Add(new Chip(new(x, y, span, 28), text, hint, action, on));
            width = Math.Max(width, x + span + 10); x += span + 3;
        }
        for (int i = 0; i < v.Screens.Length; i++)
        {
            var group = v.Desks.Where(d => d.Display == i).ToArray();
            bool Used(Desk d) => v.Active.Contains(d.Key) || d.Key == w.Desk || v.Windows.Any(o => o.Desk == d.Key && !o.Scratch);
            if (v.Screens.Length > 1) Add("D" + (i + 1), 30, "Display " + (i + 1), false);
            foreach (var d in group.Where(Used))
            {
                bool here = d.Key == w.Desk;
                Add(d.Name, 30, here ? "Current workspace" : "Move to " + d.Name, here, here ? [] : ["move", d.Key]);
            }
            if (group.FirstOrDefault(d => !Used(d)) is { } empty) Add("+", 28, "Move to " + empty.Name, false, "move", empty.Key);
            x += 6;
        }
        Add(w.Floating ? "Tile" : "Float", 52, w.Floating ? "Return to layout" : "Float window", w.Floating, "float");
        Add(w.Pinned ? "Unpin" : "Pin", w.Pinned ? 58 : 42, w.Pinned ? "Unpin window" : "Pin window", w.Pinned, "pin");
        if (!w.Floating && !w.Scratch)
        {
            Add("Full", 44, "Fullscreen layout", v.Full?.Contains(w.Desk) == true, "fullscreen"); x += 6;
            foreach (var (arrow, dir) in new[] { ("←", "left"), ("↑", "up"), ("↓", "down"), ("→", "right") })
            {
                if (!v.Windows.Any(a => a.Visible && a.Desk == w.Desk && a.Slot != w.Slot && !a.Floating && !a.Scratch && (dir switch
                {
                    "left" => a.Frame.Center.X < w.Frame.Center.X,
                    "right" => a.Frame.Center.X > w.Frame.Center.X,
                    "up" => a.Frame.Center.Y < w.Frame.Center.Y,
                    _ => a.Frame.Center.Y > w.Frame.Center.Y
                }))) continue;
                Add(arrow, 30, "Swap " + dir, false, "move-direction", dir);
            }
        }
        var size = new Size(Math.Max(200, width), y + 38);
        var fronts = Native.Fronts((nint)w.Handle, w.Frame);
        var origin = Core.Call<int[]>(new { op = "card-placement", area, window = w.Frame, width = size.Width * factor, height = size.Height * factor, fronts });
        if (w.Handle != 0)
        {
            var clip = Rectangle.Intersect(area.Rect, w.Frame.Rect);
            var region = new Region(new Rectangle(Point.Empty, clip.Size));
            foreach (var front in fronts) { var r = front.Rect; r.Offset(-clip.X, -clip.Y); region.Exclude(r); }
            shade.Region = region;
            shade.Place(clip);
            if (Owner != shade) Owner = shade;
        }
        PresentAt(new Point(origin[0], origin[1]), size, factor, bright(), dpi.HasValue);
    }
    protected override void PaintContent(Graphics g)
    {
        if (selected is not { } w) return;
        IconAt(g, new(12, 11, 26, 26), w);
        string label = Path.GetFileNameWithoutExtension(w.App);
        label = char.ToUpperInvariant(label[0]) + label[1..];
        int space = hot == null ? content.Width - 58 : (content.Width - 58) / 2;
        Label(g, new(46, 8, space, 32), label, 14, Ink, false);
        if (hot != null) Label(g, new(47 + space, 9, space, 30), hot.Hint, 11, Color.FromArgb(180, Ink));
        foreach (var item in Items)
        {
            var bg = item.On ? Ink : Color.FromArgb(item == hot ? 42 : 17, Ink);
            Fill(g, item.Box, 8, bg);
            Label(g, item.Box, item.Text, item.Text is "←" or "→" or "↑" or "↓" or "+" ? 16 : 12, item.On ? Background : Ink);
        }
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var item = Items.Find(i => i.Box.Contains(Local(e.Location)));
        if (item == hot) return; hot = item;
        Cursor = item?.Action.Length > 0 ? Cursors.Hand : Cursors.Default; Render();
    }
    protected override void OnMouseLeave(EventArgs e) { hot = null; if (Visible) Render(); }
    protected override void OnMouseClick(MouseEventArgs e) { if (e.Button == MouseButtons.Left) Pick(Local(e.Location)); }
    internal void Pick(PointF point)
    {
        var item = Items.Find(i => i.Box.Contains(point));
        if (selected is not { } w || item == null || item.Action.Length == 0) return;
        Dismiss(); post(["point-at", w.Slot.ToString(), .. item.Action]);
    }
    protected override void Dispose(bool disposing) { if (disposing) { Owner = null; shade.Dispose(); } base.Dispose(disposing); }
}
