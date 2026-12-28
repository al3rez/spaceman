namespace Spaceman;

// Layout style follows agent/src/hud/grow.rs. Drawing and pointer dispatch
// share the same animated rectangles, including duplicate windows of one app.
sealed partial class WorkspaceHud
{
    float thumbWidth;
    Display displayForLayout = null!;
    internal record Part(RectangleF Tile, RectangleF Hit, RectangleF Icon, ViewWindow? App, float Opacity = 1);
    static bool SameApp(ViewWindow a, ViewWindow b) => string.Equals(a.App, b.App, StringComparison.OrdinalIgnoreCase);
    internal static bool Behind(Cell c, ViewWindow app, bool current) => current && c.Front is { } front &&
        !SameApp(app, front) && c.Windows.Count(PreviewLayout.Tiled) > 1 && !c.Windows.Any(w => (w.Floating || w.Pinned) && SameApp(w, app));
    internal IEnumerable<Part> Parts(Cell c)
    {
        var outer = RectangleF.Inflate(c.Live, -3, -3);
        float k = outer.Height / 32;
        var inner = RectangleF.Inflate(outer, -3.5f * k, -3.5f * k);
        float gap = .8f * k;
        RectangleF Center(RectangleF r, float side) => new(r.Left + (r.Width - side) / 2, r.Top + (r.Height - side) / 2, side, side);
        float SizeOf(RectangleF r) => Math.Min(18 * k, Math.Min(r.Width, r.Height) - 3 * k);
        if (c.Front != null || !c.Windows.Any(PreviewLayout.Tiled))
        {
            if (c.Apps.Length == 0) { yield return new(Center(outer, 4 * k), default, default, null); yield break; }
            bool stacked = c.Front != null;
            var tile = stacked ? RectangleF.Inflate(inner, -gap, -gap) : inner;
            float side = Math.Max(6 * k, SizeOf(tile)), small = side * .7f, space = 3 * k;
            var others = c.Apps.Where(w => c.Front == null || !SameApp(w, c.Front)).ToArray();
            float width = stacked ? side : 0;
            int count = 0;
            foreach (var app in others)
            {
                float needed = small + (width > 0 ? space : 0);
                if (width + needed > tile.Width) break;
                width += needed; count++;
            }
            float x = tile.X + (tile.Width - width) / 2;
            RectangleF Take(float size)
            {
                var r = new RectangleF(x, tile.Y + (tile.Height - size) / 2, size, size); x += size + space; return r;
            }
            if (stacked)
            {
                var icon = Take(side);
                yield return new(tile, RectangleF.Inflate(icon, space / 2, space / 2), icon, c.Front);
            }
            foreach (var app in others.Take(count))
            {
                var icon = Take(small);
                yield return new(default, RectangleF.Inflate(icon, space / 2, space / 2), icon, app, stacked ? .55f : 1);
            }
            yield break;
        }
        foreach (var app in c.Windows.Where(PreviewLayout.Tiled))
        {
            var unit = c.Tiles[app.Slot].Unit;
            var hit = new RectangleF(inner.X + inner.Width * unit.X, inner.Y + inner.Height * unit.Y, inner.Width * unit.Width, inner.Height * unit.Height);
            var tile = RectangleF.Inflate(hit, -gap, -gap);
            if (tile.Width <= 0 || tile.Height <= 0) continue;
            float side = SizeOf(tile);
            yield return new(tile, hit, side >= 6 * k ? Center(tile, side) : default, app);
        }
    }
    void PaintLayout(Graphics g, Cell c, bool hot)
    {
        var outer = RectangleF.Inflate(c.Live, -3, -3);
        float k = outer.Height / 32;
        float opacity = c.Presence.Value * (hot ? 1 : Math.Clamp(.5f + (k - .62f) * (.5f / .38f), .5f, 1));
        Color Shade(int alpha) => Color.FromArgb((int)(alpha * opacity), Ink);
        Fill(g, outer, 5 * k, Shade(hot ? 24 : 12));
        using var path = Round(outer, 5 * k);
        using var border = new Pen(Shade(62), 1 / scale);
        g.DrawPath(border, path);
        foreach (var part in Parts(c))
        {
            bool highlight = part.App != null && part.App.Slot == icon?.Slot;
            if (!part.Tile.IsEmpty) Fill(g, part.Tile, 3 * k, Shade(highlight ? 68 : part.App == null ? 81 : 32));
            if (!part.Icon.IsEmpty && part.App != null) IconAt(g, part.Icon, part.App, highlight ? 1 : opacity * part.Opacity);
        }
    }
}
