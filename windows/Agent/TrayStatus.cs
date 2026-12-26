using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Spaceman;

// Explorer gives each notification icon a square. Use one per managed display
// in full mode and reuse the first one for compact mode, pause and recovery.
sealed class TrayStatus(ContextMenuStrip menu, Action settings) : IDisposable
{
    [DllImport("user32.dll")] static extern bool DestroyIcon(nint icon);
    internal record Glyph(int Display, string Name, bool Portrait, bool Full, bool Paused, RectangleF[] Tiles);
    internal static Glyph[] Plan(View v, bool warning)
    {
        if (v.Paused) return [new(0, "", false, false, true, [])];
        if (v.Config.Menu == "off" && !warning) return [];
        var active = v.Desks.Where(d => v.Active.Contains(d.Key)).OrderBy(d => v.Screens[d.Display].Bounds.X)
            .ThenBy(d => v.Screens[d.Display].Bounds.Y).ToArray();
        if (v.Config.Menu != "full" || active.Length == 0)
            active = [active.FirstOrDefault(d => d.Display == v.Current.Display) ?? active.FirstOrDefault() ?? v.Current];
        return active.Select(d =>
        {
            var screen = v.Screens[d.Display];
            var frames = PreviewLayout.Members(v, d).Where(PreviewLayout.Tiled).Select(w => PreviewLayout.Unit(w, screen)).ToArray();
            return new Glyph(d.Display + 1, d.Name, screen.Bounds.Height > screen.Bounds.Width, v.Full?.Contains(d.Key) == true, false, frames);
        }).ToArray();
    }
    internal static Bitmap Paint(Glyph glyph, int size, Color ink)
    {
        var image = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(image);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float scale = size / 16f;
        using var brush = new SolidBrush(ink);
        using var outline = new Pen(ink, Math.Max(1, 1.2f * scale));
        if (glyph.Paused)
        {
            using var box = Capsule.Round(new(1 * scale, 2.5f * scale, 14 * scale, 11 * scale), 2.5f * scale);
            g.DrawPath(outline, box);
            foreach (float x in new[] { 5f, 9f })
            {
                using var bar = Capsule.Round(new(x * scale, 5 * scale, 2 * scale, 6 * scale), .6f * scale);
                g.FillPath(brush, bar);
            }
            return image;
        }
        bool wide = glyph.Name.Length > 1;
        float width = (wide ? 7 : 8.5f) * scale;
        float height = (glyph.Portrait ? 11f : 7.5f) * scale;
        if (glyph.Portrait) width *= .86f;
        var r = new RectangleF(.7f * scale, (size - height) / 2, width, height);
        using var path = Capsule.Round(r, 1.45f * scale);
        if (glyph.Full) g.FillPath(brush, path);
        else
        {
            g.DrawPath(outline, path);
            var state = g.Save(); g.SetClip(path);
            using var seam = new Pen(ink, Math.Max(1, .88f * scale));
            foreach (var tile in glyph.Tiles)
            {
                if (tile.Left > .01f && tile.Left < .99f)
                {
                    float x = r.Left + r.Width * tile.Left;
                    g.DrawLine(seam, x, r.Top + r.Height * tile.Top, x, r.Top + r.Height * tile.Bottom);
                }
                if (tile.Top > .01f && tile.Top < .99f)
                {
                    float y = r.Top + r.Height * tile.Top;
                    g.DrawLine(seam, r.Left + r.Width * tile.Left, y, r.Left + r.Width * tile.Right, y);
                }
            }
            g.Restore(state);
        }
        using var letters = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        letters.AddString(glyph.Name, family, (int)FontStyle.Bold, 16, PointF.Empty, StringFormat.GenericTypographic);
        var source = letters.GetBounds();
        if (source.Width > 0 && source.Height > 0)
        {
            float room = size - r.Right - 1.7f * scale;
            float h = (wide ? 8 : 9) * scale;
            float w = Math.Min(room, h * source.Width / source.Height);
            var dest = new RectangleF(size - room + (room - w) / 2, (size - h) / 2, w, h);
            using var move = new Matrix(source, [new PointF(dest.Left, dest.Top), new PointF(dest.Right, dest.Top), new PointF(dest.Left, dest.Bottom)]);
            letters.Transform(move); g.FillPath(brush, letters);
        }
        return image;
    }
    internal static Icon NativeIcon(Bitmap image)
    {
        nint h = image.GetHicon();
        try { using var borrowed = Icon.FromHandle(h); return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(h); }
    }
    sealed class Item : IDisposable
    {
        public readonly NotifyIcon Tray = new();
        public Icon? Image;
        public Glyph? Last;
        public Color Ink;
        public int Size;
        public void Dispose() { Tray.Visible = false; Tray.Dispose(); Image?.Dispose(); }
        public void Update(Glyph glyph, int size, Color ink, string tooltip)
        {
            if (Last == null || Size != size || Ink != ink || Last with { Tiles = glyph.Tiles } != glyph || !Last.Tiles.SequenceEqual(glyph.Tiles))
            {
                using var pixels = Paint(glyph, size, ink);
                var next = NativeIcon(pixels);
                Tray.Icon = next; Image?.Dispose(); Image = next;
                Last = glyph; Size = size; Ink = ink;
            }
            if (Tray.Text != tooltip) Tray.Text = tooltip;
            if (!Tray.Visible) Tray.Visible = true;
        }
    }
    readonly List<Item> icons = [];
    bool light = Store.WindowsLight(true);
    public void Recolor() => light = Store.WindowsLight(true);
    public string Status() => Core.Encode(icons.Where(i => i.Last != null).Select(i => new
    {
        display = i.Last!.Display,
        workspace = i.Last.Name,
        portrait = i.Last.Portrait,
        tiles = i.Last.Tiles.Length,
        fullscreen = i.Last.Full,
        paused = i.Last.Paused,
        enabled = i.Tray.Visible,
        size = i.Size,
        ink = i.Ink.Name
    }));
    public void Update(View view, string error)
    {
        var plan = Plan(view, error != "");
        while (icons.Count > plan.Length) { icons[^1].Dispose(); icons.RemoveAt(icons.Count - 1); }
        int size = (int)Math.Round(16 * Capsule.ScaleAt(Screen.PrimaryScreen?.Bounds.Location ?? Point.Empty));
        Color ink = SystemInformation.HighContrast ? SystemColors.WindowText : light ? Color.FromArgb(27, 27, 29) : Color.FromArgb(248, 248, 250);
        for (int i = 0; i < plan.Length; i++)
        {
            var glyph = plan[i];
            if (icons.Count == i)
            {
                var item = new Item();
                item.Tray.ContextMenuStrip = menu;
                item.Tray.DoubleClick += (_, _) => settings();
                icons.Add(item);
            }
            string detail = glyph.Full ? "Fullscreen" : glyph.Tiles.Length switch { 0 => "No tiles", 1 => "1 tile", _ => glyph.Tiles.Length + " tiles" };
            string label = view.BuiltinPaused ? "Paused · built-in display" : glyph.Paused ? "Paused" : (view.Screens.Length > 1 ? $"Display {glyph.Display} · " : "") + $"Workspace {glyph.Name} · {detail}";
            string tooltip = "Spaceman · " + label + (error == "" ? "" : " · " + error);
            try { icons[i].Update(glyph, size, ink, tooltip[..Math.Min(120, tooltip.Length)]); }
            catch (Exception e) when (e is ArgumentException or ExternalException or System.ComponentModel.Win32Exception)
            {
                // A transient Explorer or GDI failure must never terminate tiling.
                var tray = icons[i].Tray;
                tray.Icon ??= SystemIcons.Application;
                tray.Visible = true;
            }
        }
    }
    public void Dispose() { foreach (var item in icons) item.Dispose(); icons.Clear(); }
}
