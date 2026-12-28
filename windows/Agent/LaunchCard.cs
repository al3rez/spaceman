using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Spaceman;

// Title-free launch placeholder. The work area can be very large, so only
// the breathing dot invalidates between changes to the app, bounds or palette.
sealed class LaunchCard : Layer
{
    internal enum Tier { Micro, Compact, Regular, Hero }
    internal static Tier Classify(float w, float h) => w >= 720 && h >= 480 ? Tier.Hero :
        w >= 210 && h >= 175 ? Tier.Regular : w >= 112 && h >= 96 ? Tier.Compact : Tier.Micro;
    readonly System.Windows.Forms.Timer pulse = new() { Interval = 65 };
    Bitmap? artwork;
    internal string LabelText { get; private set; } = "";
    internal bool HasArtwork => artwork != null;
    internal bool TransparentToInput => (CreateParams.ExStyle & 0x08000020) == 0x08000020;
    bool light;
    string? identity;
    Rectangle dot;
    float scale;
    public LaunchCard()
    {
        Opacity = .86;
        pulse.Tick += (_, _) => { if (!dot.IsEmpty) Invalidate(dot); };
    }
    void ReadApp(string app)
    {
        artwork?.Dispose(); artwork = null;
        var name = Path.GetFileNameWithoutExtension(app);
        LabelText = name.Length == 0 ? "App" : char.ToUpperInvariant(name[0]) + name[1..];
        try
        {
            var path = Manager.RegisteredPath(app);
            if (path == null) return;
            using var icon = Effects.AppIcon(path);
            artwork = icon?.ToBitmap();
            var title = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim();
            if (!string.IsNullOrWhiteSpace(title) && title.Length <= 64 && title.IndexOfAny(['\\', '/', '\r', '\n']) < 0)
                LabelText = title.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && title.Length > 4 ? title[..^4] : title;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or ExternalException or System.Security.SecurityException) { }
    }
    internal void Present(Placeholder item, bool bright, float? dpi = null)
    {
        var bounds = item.Frame.Rect;
        if (bounds.Width < 2 || bounds.Height < 2) { pulse.Stop(); Hide(); return; }
        float zoom = dpi ?? Capsule.ScaleAt(item.Frame.Center);
        bool redraw = identity != item.App || light != bright || Bounds != bounds || scale != zoom;
        if (identity != item.App) { identity = item.App; ReadApp(item.App); }
        light = bright; scale = zoom;
        if (redraw)
        {
            using var shape = Capsule.Round(new RectangleF(0, 0, bounds.Width, bounds.Height), 12 * scale);
            var old = Region; Region = new Region(shape); old?.Dispose();
            BackColor = light ? Color.FromArgb(225, 230, 237) : Color.FromArgb(26, 29, 34);
            dot = Rectangle.Empty; Invalidate();
        }
        Place(bounds);
        pulse.Enabled = dpi == null && SystemInformation.IsMenuAnimationEnabled && Classify(Width / scale, Height / scale) >= Tier.Regular;
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        if (scale <= 0 || Width < 2 || Height < 2) return;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        var canvas = new RectangleF(0, 0, Width, Height);
        using (var gradient = new LinearGradientBrush(canvas, light ? Color.FromArgb(209, 216, 225) : Color.FromArgb(22, 25, 31),
            light ? Color.FromArgb(236, 240, 245) : Color.FromArgb(38, 42, 49), LinearGradientMode.Vertical))
            g.FillRectangle(gradient, canvas);
        for (int i = 6; i >= 1; i--)
        {
            using var shade = new Pen(Color.FromArgb(light ? 3 : 9, Color.Black), scale * i);
            using var shadow = Capsule.Round(new RectangleF(0, scale, Width, Height), 12 * scale);
            g.DrawPath(shade, shadow);
        }
        using (var path = Capsule.Round(RectangleF.Inflate(canvas, -.5f, -.5f), 12 * scale))
        using (var rim = new LinearGradientBrush(canvas, light ? Color.FromArgb(62, 64, 73, 87) : Color.FromArgb(29, Color.White),
            Color.FromArgb(light ? 204 : 48, Color.White), LinearGradientMode.Vertical))
        using (var border = new Pen(rim)) g.DrawPath(border, path);
        float w = Width / scale, h = Height / scale;
        var tier = Classify(w, h);
        bool hero = tier == Tier.Hero;
        float side = tier switch { Tier.Hero => 64, Tier.Regular => Math.Min(w, h) >= 330 ? 48 : 40, Tier.Compact => 28, _ => Math.Clamp(Math.Min(w, h) * .44f, 16, 24) };
        side = Math.Min(side, Math.Min(w, h) * .84f);
        float gap = tier switch { Tier.Hero => 14, Tier.Regular => 10, Tier.Compact => 7, _ => 0 };
        float title = tier switch { Tier.Hero => 18, Tier.Regular => 16, Tier.Compact => 15, _ => 0 };
        float status = hero ? 20 : tier == Tier.Regular ? 17 : 0;
        float y = (h - side - gap - title - status) * .5f;
        var icon = Rectangle.Round(new RectangleF((w - side) * scale / 2, y * scale, side * scale, side * scale));
        var ink = light ? Color.FromArgb(48, 57, 72) : Color.FromArgb(224, 228, 236);
        var faint = light ? Color.FromArgb(79, 90, 105) : Color.FromArgb(156, 165, 181);
        const TextFormatFlags align = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
        if (artwork != null)
        {
            using var fade = new ImageAttributes(); fade.SetColorMatrix(new ColorMatrix { Matrix33 = light ? .78f : .72f });
            g.DrawImage(artwork, icon, 0, 0, artwork.Width, artwork.Height, GraphicsUnit.Pixel, fade);
        }
        else if (side >= 5)
        {
            using var path = Capsule.Round(icon, side * scale * .225f);
            using var fill = new SolidBrush(Color.FromArgb(29, ink)); using var guide = new Pen(Color.FromArgb(67, ink));
            g.FillPath(fill, path); g.DrawPath(guide, path);
            g.DrawEllipse(guide, RectangleF.Inflate(icon, -icon.Width * .16f, -icon.Height * .16f));
            using var initial = new Font("Segoe UI Semibold", side * scale * .42f, GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, LabelText[..1], initial, icon, ink, align);
        }
        if (title == 0) return;
        y += side + gap;
        using var font = new Font("Segoe UI Semibold", scale * (hero ? 14.5f : tier == Tier.Regular ? 13 : 12), GraphicsUnit.Pixel);
        var name = Rectangle.Round(new RectangleF(14 * scale, y * scale, Width - 28 * scale, title * scale));
        TextRenderer.DrawText(g, LabelText, font, name, ink, align);
        if (status == 0) return;
        using var sub = new Font("Segoe UI", (hero ? 12 : 11) * scale, GraphicsUnit.Pixel);
        string text = "Launching…";
        int width = TextRenderer.MeasureText(g, text, sub, ClientSize, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        int x = (int)((Width - width - 11 * scale) / 2);
        var line = Rectangle.Round(new RectangleF(x + 11 * scale, (y + title + 3) * scale, width + 2, (status - 3) * scale));
        dot = Rectangle.Round(new RectangleF(x, line.Top + (line.Height - 5 * scale) / 2, 5 * scale, 5 * scale));
        int alpha = pulse.Enabled ? (int)(156 + 77 * Math.Sin(Environment.TickCount64 * Math.PI / 1200)) : 174;
        using var brush = new SolidBrush(Color.FromArgb(alpha, faint)); g.FillEllipse(brush, dot);
        TextRenderer.DrawText(g, text, sub, line, faint, align);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing) { pulse.Dispose(); artwork?.Dispose(); }
        base.Dispose(disposing);
    }
}
