using System.Drawing.Drawing2D;

namespace Spaceman;

sealed partial class DeskOverlay
{
    RectangleF pill, marker, destination;
    float icon;
    static RectangleF BoundsOf(float[] v) => new(v[0], v[1], v[2], v[3]);
    static float[] Coords(RectangleF r) => [r.X, r.Y, r.Width, r.Height];
    static RectangleF Centered(RectangleF r, float side) => new(r.X + (r.Width - side) / 2, r.Y + (r.Height - side) / 2, side, side);
    static Color Tint(Color color, int a) => Color.FromArgb(a, color.R, color.G, color.B);
    internal void LayoutStage(float? atScale = null, bool instant = false)
    {
        if (view == null || State is not { Canvas: { } canvas } s) return;
        var area = view.Screens[view.Current.Display].Area;
        float dpi = atScale ?? ScaleAt(area.Center);
        int count = Math.Max(1, s.Apps.Length);
        float gaps = (count - 1) * 6;
        icon = Math.Clamp(MathF.Floor((1280 - gaps) / count), 24, 128);
        var width = count * icon + gaps + 48;
        float desks = canvas.Width - canvas.Pocket;
        var size = new Size((int)Math.Ceiling(Math.Max(width, desks) + 2 * canvas.Pocket), (int)Math.Ceiling(48 + icon + 18 + canvas.Height));
        dpi = Math.Min(dpi, Math.Min(area.Width / (float)(size.Width + Pad * 2), area.Height / (float)(size.Height + Pad * 2)));
        pill = new((size.Width - width) / 2, 0, width, icon + 48);
        var left = (size.Width - desks) / 2; var top = pill.Bottom + 18;
        hits.Clear(); destination = RectangleF.Empty;
        for (int i = 0; i < s.Apps.Length; i++)
        {
            var group = s.Apps[i];
            if (!windows.TryGetValue(group[0], out var w)) continue;
            RectangleF cell = new(pill.X + 24 + i * (icon + 6), 24, icon, icon);
            hits.Add(new Mini("app", w.Desk, Coords(cell), w.Slot));
            if (group.Contains(s.Slot))
            {
                var pad = -MathF.Ceiling(icon / 32);
                destination = RectangleF.Inflate(cell, pad, pad);
            }
        }
        foreach (var node in canvas.Nodes)
        {
            var r = BoundsOf(node.Rect);
            r.Offset(left, top);
            hits.Add(node with { Rect = Coords(r) });
        }
        if (marker.IsEmpty || instant || destination.IsEmpty) marker = destination;
        stageLeft = left; stageTop = top;
        var pt = new Point(area.Center.X - (int)(size.Width * dpi / 2), area.Center.Y - (int)(size.Height * dpi / 2));
        PresentAt(pt, size, dpi, bright(), instant);
    }
    float stageLeft, stageTop;
    protected override bool Advance(float seconds, bool animate)
    {
        if (!animate || destination.IsEmpty || Math.Abs(marker.Left - destination.Left) < .2f) { marker = destination; return false; }
        marker = destination with { X = destination.Left + (marker.Left - destination.Left) * MathF.Exp(-seconds * 29) };
        return true;
    }
    void Plate(Graphics g, RectangleF r, float radius)
    {
        for (int i = 14; i >= 2; i -= 2)
        {
            var shade = RectangleF.Inflate(r, i, i); shade.Offset(0, 3);
            Fill(g, shade, radius + i, Color.FromArgb(3 + (14 - i) * 2, 0, 0, 0));
        }
        Fill(g, r, radius, Tint(Background, 247));
        Border(g, r, radius, light ? Color.FromArgb(212, 212, 217) : Color.FromArgb(74, 74, 80), 1 / scale);
    }
    static void Border(Graphics g, RectangleF r, float radius, Color color, float stroke)
    {
        using var path = Round(r, radius);
        using var pen = new Pen(color, stroke);
        g.DrawPath(pen, path);
    }
    protected override void PaintContent(Graphics g)
    {
        if (view == null || State is not { Canvas: { } canvas } s) return;
        var accent = light ? Color.FromArgb(0, 103, 211) : Color.FromArgb(106, 182, 255);
        var surface = light ? Color.FromArgb(229, 230, 235) : Color.FromArgb(50, 50, 55);
        Plate(g, pill, 58 * icon / 128);
        if (!marker.IsEmpty) Fill(g, marker, 33.28f * icon / 128, Tint(Ink, light ? 24 : 35));
        var hover = dragging ? Hit(Local(PointToClient(Cursor.Position))) : null;
        foreach (var h in hits)
        {
            var r = BoundsOf(h.Rect);
            var w = windows.GetValueOrDefault(h.Slot);
            bool selected = h.Slot != 0 && h.Slot == s.Slot;
            if (h.Kind == "app" && w != null)
            {
                var group = s.Apps.First(a => a[0] == h.Slot);
                var art = Centered(r, icon * .73f); art.Offset(0, -2);
                IconAt(g, art, w);
                if (!group.Contains(s.Slot)) continue;
                int dots = Math.Min(group.Length, 6);
                if (dots > 1) for (int i = 0; i < dots; i++)
                {
                    float x = r.Left + icon / 2 - (dots - 1) * 3.5f + i * 7;
                    Fill(g, new(x - 1.75f, r.Bottom - 13, 3.5f, 3.5f), 2, Tint(Ink, group[i] == s.Slot ? 235 : 85));
                }
                var name = Path.GetFileNameWithoutExtension(w.App);
                var bounds = new RectangleF(Math.Clamp(r.Left + icon / 2 - 112, pill.Left + 14, Math.Max(pill.Left + 14, pill.Right - 238)), pill.Bottom - 24, Math.Min(224, pill.Width - 28), 17);
                Label(g, bounds, name, 13, Ink);
            }
            else if (h.Kind == "desk")
            {
                Plate(g, r, 22);
                if (!hits.Any(x => x.Kind == "tile" && x.Desk == h.Desk))
                    Label(g, r, view.Desks.First(d => d.Key == h.Desk).Name, 26, Tint(Ink, 90));
            }
            else if (h.Kind is "orb" or "pocket" or "more")
            {
                Plate(g, r, 22);
                if (w != null) IconAt(g, Centered(r, 30), w);
                else Label(g, r, h.Kind == "more" ? "+" + h.Count : "+", 15, Ink);
                if (dragging && hover == h) Border(g, r, 22, accent, 2);
            }
            else if (w != null)
            {
                Fill(g, r, r.Height <= 20 ? 6 : 15, selected ? Tint(accent, light ? 54 : 78) : surface);
                var side = Math.Min(37, Math.Min(r.Width, r.Height) - 6);
                if (side >= 10) IconAt(g, Centered(r, side), w, selected ? 1 : .89f);
            }
        }
        foreach (var h in hits.Where(x => x.Kind == "desk"))
        {
            var r = BoundsOf(h.Rect);
            if (dragging && hover != null && hover.Desk == h.Desk && hover.Kind is "desk" or "tile" or "hero") Border(g, r, 22, accent, 2);
            if (!hits.Any(x => x.Kind == "tile" && x.Desk == h.Desk)) continue;
            var badge = new RectangleF(r.X + 12, r.Y + 12, 20, 20);
            bool shown = view.Active.Contains(h.Desk!);
            Fill(g, badge, 10, shown ? accent : Background);
            Label(g, badge, view.Desks.First(d => d.Key == h.Desk).Name, 11, shown ? (light ? Color.White : Color.Black) : Ink);
        }
        if (canvas.Ring is { } ring)
        {
            var r = BoundsOf(ring); r.Offset(stageLeft, stageTop);
            Border(g, r, ring[4], accent, s.Tray ? 2.4f : 1.6f);
        }
        if (s.Apps.Length == 0) Label(g, pill, "No windows", 15, Ink);
        if (s.Local) Label(g, new RectangleF(pill.X, 3, pill.Width, 17), "Current workspace", 11, Tint(Ink, 165));
        if (dragging && source is { } src && windows.TryGetValue(src.Slot, out var ghost))
        {
            var pt = Local(PointToClient(Cursor.Position));
            RectangleF card = new(pt.X - 23, pt.Y - 23, 46, 46);
            Plate(g, card, 15); IconAt(g, Centered(card, 30), ghost);
        }
    }
}
