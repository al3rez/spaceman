using System.Drawing.Drawing2D;

namespace Spaceman;

sealed partial class WorkspaceHud : Capsule
{
    readonly record struct Target(string Device, string Desk, uint? Slot);
    (Target Id, bool Menu)? pressed;
    internal record Cell(Desk Desk, RectangleF Bounds, ViewWindow[] Windows, ViewWindow[] Apps, float IconOrigin, ViewWindow? Front)
    {
        public RectangleF Live = Bounds;
        internal Spring Left = new(Bounds.Left), Right = new(Bounds.Right);
        internal Spring Brightness = new(1), Presence = new(1);
        internal readonly IconPose[] Icons = new IconPose[Apps.Length];
        internal readonly Dictionary<uint, TilePose> Tiles = [];
        internal float IconX => Live.Left + (IconOrigin - Bounds.Left);
        internal float AppX(int i) => IconX + Icons[i].Offset.Value;
    }
    internal List<Cell> Row { get; } = [];
    readonly HashSet<string> visited = [];
    readonly Action<Desk, ViewWindow?, bool>? choose;
    RectangleF marker, goal;
    Cell? hovered;
    ViewWindow? icon;
    bool layouts, top;
    internal HudHold Hold { get; } = new();
    Point? hoverPoint;
    bool scrubbing;
    internal RectangleF Marker => marker;
    internal uint? Highlight => icon?.Slot;
    string active = "", device = "";
    float scroll, destination, overflow;
    internal float ScrollOffset => scroll;
    Box screen;
    // Keep straight edges even when only one short, empty workspace is present.
    protected override float Radius => 10;
    protected override bool FadeWithoutMotion => true;
    const float CellRadius = 6;
    protected override int Offset => top ? -6 : 6;
    public WorkspaceHud(Action<Desk, ViewWindow?, bool>? click = null) { choose = click; }
    internal void Build(View view, int index, bool bright, float? customScale = null, bool instant = false, string? from = null)
    {
        var display = view.Screens[index];
        var desk = view.Desks.FirstOrDefault(d => d.Display == index && d.Key == view.Scrub) ??
            view.Desks.FirstOrDefault(d => d.Display == index && view.Active.Contains(d.Key));
        if (desk == null) { Dismiss(true); return; }
        screen = display.Area;
        float dpi = customScale ?? ScaleAt(screen.Center);
        if (!Visible || device != display.Name || layouts != (view.Config.Style == "layouts"))
        {
            visited.Clear(); marker = RectangleF.Empty; hovered = null; icon = null; hoverPoint = null;
        }
        bool start = marker.IsEmpty && !instant && from != null && from != desk.Key;
        bool scrub = desk.Key == view.Scrub;
        if (scrub && !scrubbing) visited.Clear();
        scrubbing = scrub;
        if (device != display.Name || top != (view.Config.Position == "top") || layouts != (view.Config.Style == "layouts")) pressed = null;
        BeginStillFade(desk.Key, instant || marker.IsEmpty || scrub || dpi != scale || light != bright ||
            top != (view.Config.Position == "top"));
        device = display.Name; active = desk.Key;
        visited.RemoveWhere(key => !view.Desks.Any(d => d.Key == key && d.Display == index));
        top = view.Config.Position == "top"; layouts = view.Config.Style == "layouts";
        var old = Row.ToDictionary(c => c.Desk.Key);
        Row.Clear();
        float x = layouts ? 13 : 16;
        bool portrait = screen.Height > screen.Width;
        thumbWidth = portrait ? 32f * 11 / 15 : 50;
        displayForLayout = display;
        foreach (var d in view.Desks.Where(d => d.Display == index))
        {
            var windows = PreviewLayout.Members(view, d);
            if (windows.Length != 0) visited.Remove(d.Key);
            else if (d.Key == active || scrub && view.Active.Contains(d.Key) || start && d.Key == from) visited.Add(d.Key);
            else if (!visited.Contains(d.Key)) continue;
            var front = PreviewLayout.Front(view, d, windows);
            var apps = PreviewLayout.Apps(windows, front);
            if (layouts)
            {
                float factor = d.Key == active ? 1 : .62f;
                var bounds = new RectangleF(x - 3, 22 - 16 * factor - 3, thumbWidth * factor + 6, 32 * factor + 6);
                Row.Add(new Cell(d, bounds, windows, apps, 0, front)); x += thumbWidth * factor + 8;
                continue;
            }
            float number = d.Name.Length > 1 ? 16 : 10;
            float width = apps.Length == 0 ? Math.Max(12, number) : number + 6 + (20 * apps.Length - 4);
            var cell = new Cell(d, new RectangleF(x - 9, 7, width + 18, 30), windows, apps, x + number + 6, front);
            Row.Add(cell); x += width + 18;
        }
        if (layouts) x = MathF.Ceiling(x + 7);
        var size = new Size(Math.Max(42, Math.Min((int)x - 2, (int)(screen.Width / dpi) - 64)), 44);
        var current = Row.First(c => c.Desk.Key == active);
        overflow = Math.Max(0, x - 2 - size.Width);
        goal = current.Bounds;
        Retarget(old, size.Width, bright, instant || marker.IsEmpty || scrub || scale != dpi);
        if (start) StartAt(from!, size.Width);
        bool settle = marker.IsEmpty || instant;
        if (view.Glide is { } glide && MotionAllowed && Row.FirstOrDefault(c => c.Desk.Key == glide.From) is { } a &&
            Row.FirstOrDefault(c => c.Desk.Key == glide.To) is { } b)
        {
            float Mix(float start, float end) => start + (end - start) * glide.Fraction;
            float Rest(Cell c) => 10 + Row.IndexOf(c) * (thumbWidth * .62f + 8);
            settle = true;
            goal = layouts ? new RectangleF(Mix(Rest(a), Rest(b)), 3, thumbWidth + 6, 38) :
                new RectangleF(Mix(a.Bounds.X, b.Bounds.X), 7, Mix(a.Bounds.Width, b.Bounds.Width), 30);
        }
        destination = Math.Clamp(goal.X + (goal.Width - size.Width) / 2, 0, overflow);
        if (settle) { marker = goal; scroll = destination; }
        else scroll = Math.Min(scroll, overflow);
        var pt = new Point(screen.Center.X - (int)Math.Round(size.Width * dpi / 2), top ? screen.Y + (int)(60 * dpi) : screen.Rect.Bottom - (int)(104 * dpi));
        PresentAt(pt, size, dpi, bright, instant);
    }
    // A fresh switch has no previous geometry in the window. Reconstruct the
    // source pose from the new row so widths and the scroll origin agree.
    internal void StartAt(string from, int width)
    {
        if (Row.FirstOrDefault(c => c.Desk.Key == from) is not Cell source) return;
        if (layouts)
        {
            float x = 10;
            foreach (var c in Row)
            {
                float factor = c == source ? 1 : .62f;
                c.Live = new RectangleF(x, 19 - 16 * factor, thumbWidth * factor + 6, 32 * factor + 6);
                x += thumbWidth * factor + 8;
            }
        }
        marker = source.Live;
        scroll = Math.Clamp(marker.X + (marker.Width - width) / 2, 0, overflow);
    }
    protected override bool Advance(float seconds, bool animate)
    {
        bool moving = Step(seconds, animate);
        stripAccess?.Sync();
        return moving;
    }
    internal bool Step(float seconds, bool animate)
    {
        bool moving = AdvanceRow(seconds, animate) | AdvanceStill(seconds);
        if (!animate || Math.Abs(scroll - destination) < .1f) scroll = destination;
        else { scroll = Ease(scroll, destination, 26); moving = true; }
        if (layouts) foreach (var c in Row)
        {
            var a = c.Live; var b = c.Bounds;
            if (!animate || Math.Abs(a.X - b.X) + Math.Abs(a.Width - b.Width) < .1f) { c.Live = b; continue; }
            c.Live = new RectangleF(Ease(a.X, b.X, 26), Ease(a.Y, b.Y, 26), Ease(a.Width, b.Width, 26), Ease(a.Height, b.Height, 26));
            moving = true;
        }
        if (hoverPoint is Point p) HighlightAt(new((p.X - anchor.X) / scale, (p.Y - anchor.Y) / scale));
        if (!animate || Math.Abs(marker.X - goal.X) + Math.Abs(marker.Width - goal.Width) < .2f) { marker = goal; return moving; }
        float Ease(float a, float b, float speed) => b + (a - b) * MathF.Exp(-speed * seconds);
        bool right = goal.Left > marker.Left;
        marker = RectangleF.FromLTRB(Ease(marker.Left, goal.Left, right ? 24 : 31), goal.Top, Ease(marker.Right, goal.Right, right ? 31 : 24), goal.Bottom);
        return true;
    }
    // Use a little space around each icon for targeting, without letting
    // clicks in the blank strip above or below it select an application.
    IEnumerable<(ViewWindow App, RectangleF Box)> AppTargets(Cell cell)
    {
        if (layouts)
        {
            foreach (var part in Parts(cell))
                if (part.App != null) yield return (part.App, part.Hit);
        }
        else
        {
            for (int i = 0; i < cell.Apps.Length; i++)
                if (cell.Icons[i].Presence.Value > .15f)
                    yield return (cell.Apps[i], new RectangleF(cell.AppX(i) - 2, 12, 20, 20));
        }
    }
    internal (Cell? cell, ViewWindow? app) Hit(PointF p)
    {
        if (!Inside(p) || StillOpacity > .5f) return (null, null);
        p.X += scroll;
        var c = Row.FirstOrDefault(c => c.Presence.Value > .15f && p.X >= c.Live.Left && p.X < c.Live.Right);
        if (c != null)
            foreach (var target in AppTargets(c))
                if (target.Box.Contains(p)) return (c, target.App);
        return (c, null);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        hoverPoint = PointToScreen(e.Location);
        if (HighlightAt(Local(e.Location))) Render();
    }
    internal bool HighlightAt(PointF point)
    {
        var hit = Hit(point);
        if (hit.cell?.Desk.Key == hovered?.Desk.Key && hit.app?.Slot == icon?.Slot) return false;
        (hovered, icon) = hit;
        Cursor = hovered == null ? Cursors.Default : Cursors.Hand;
        return true;
    }
    protected override void OnMouseLeave(EventArgs e)
    {
        hoverPoint = null; Cursor = Cursors.Default;
        hovered = null; icon = null; if (Visible) Render();
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button is MouseButtons.Left or MouseButtons.Right)
            PressAt(Local(e.Location), e.Button == MouseButtons.Right || (ModifierKeys & Keys.Control) != 0);
    }
    protected override void OnMouseClick(MouseEventArgs e)
    {
        if (e.Button is not (MouseButtons.Left or MouseButtons.Right)) return;
        ReleaseAt(Local(e.Location), e.Button == MouseButtons.Right || (ModifierKeys & Keys.Control) != 0);
    }
    (Target Id, bool Menu)? TargetAt(PointF point, bool right)
    {
        var (cell, app) = Hit(point);
        if (cell == null) return null;
        if (right && app == null && cell.Apps.Length == 1) app = cell.Apps[0];
        return (new(device, cell.Desk.Key, app?.Slot), right);
    }
    // A layout update between button down and up can move a different
    // app under the cursor. Never send a click to that new occupant.
    internal void PressAt(PointF point, bool right) => pressed = TargetAt(point, right);
    internal void ReleaseAt(PointF point, bool right)
    {
        var start = pressed;
        pressed = null;
        if (start.HasValue && start == TargetAt(point, right)) ActivateTarget(start.Value.Id, right);
    }
    internal void Choose(PointF point, bool right)
    {
        PressAt(point, right);
        ReleaseAt(point, right);
    }
    void ActivateTarget(Target id, bool right)
    {
        if (id.Device != device || !Visible || !Presented) return;
        var cell = Row.Find(c => c.Desk.Key == id.Desk);
        if (cell == null) return;
        var app = cell.Windows.FirstOrDefault(w => w.Slot == id.Slot);
        if (id.Slot == null || app != null) choose?.Invoke(cell.Desk, app, right);
    }
    protected override void PaintContent(Graphics g)
    {
        PaintRow(g);
        PaintStill(g);
    }
    void PaintRow(Graphics g)
    {
        var viewport = g.Save();
        g.TranslateTransform(-scroll, 0);
        Fill(g, marker, CellRadius, light ? Color.White : Color.FromArgb(46, 46, 48));
        using var path = Round(marker, CellRadius);
        using var border = new Pen(light ? Color.FromArgb(218, 218, 221) : Color.FromArgb(78, 78, 82), 1 / scale);
        g.DrawPath(border, path);
        foreach (var exit in leaving)
            IconAt(g, IconBox(exit.X, exit.Fade.Value), exit.App, exit.Alpha * exit.Fade.Value);
        foreach (var c in Row)
        {
            if (c.Live.Right < scroll || c.Live.Left > scroll + content.Width || c.Presence.Value <= 0) continue;
            bool current = c.Desk.Key == active;
            bool hot = c.Desk.Key == hovered?.Desk.Key;
            if (layouts) { PaintLayout(g, c, hot); continue; }
            if (hot && !current) Fill(g, c.Live, CellRadius, Color.FromArgb(19, Ink));
            float opacity = (hot ? 1 : c.Brightness.Value) * c.Presence.Value;
            var brush = Color.FromArgb((int)(255 * opacity), Ink);
            var numberWidth = c.Apps.Length == 0 ? c.Bounds.Width - 18 : c.IconOrigin - c.Bounds.Left - 15;
            Label(g, new RectangleF(c.Live.X + 6, 0, numberWidth + 6, 44), c.Desk.Name, 13, brush);
            for (int i = 0; i < c.Apps.Length; i++)
            {
                var app = c.Apps[i]; float x = c.AppX(i);
                var pose = c.Icons[i];
                if (icon?.Slot == app.Slot) Fill(g, new RectangleF(x - 3, 11, 22, 22), 6, Color.FromArgb(32, Ink));
                float level = icon?.Slot == app.Slot ? 1 : pose.Brightness.Value;
                IconAt(g, IconBox(x, pose.Presence.Value * c.Presence.Value), app, level * opacity * pose.Presence.Value);
            }
        }
        g.Restore(viewport);
        if (overflow <= 0) return;
        // Soften only clipped ends and leave the outside rim intact.
        float fade = Math.Min(24, content.Width / 3f);
        void Fade(float x, bool left)
        {
            var r = new RectangleF(x, 1 / scale, fade, content.Height - 2 / scale);
            var clear = Color.FromArgb(0, Background);
            using var brush = new LinearGradientBrush(r, left ? Background : clear, left ? clear : Background, LinearGradientMode.Horizontal);
            g.FillRectangle(brush, r);
        }
        if (scroll > .5f) Fade(0, true);
        if (scroll < overflow - .5f) Fade(content.Width - fade, false);
    }
}
