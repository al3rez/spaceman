using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Spaceman;

// Per-pixel alpha keeps the shadow and antialiased perimeter independent of the
// desktop behind them. A non-activating surface also keeps keyboard focus intact.
abstract class Capsule : Form
{
    const string U = "user32.dll", G = "gdi32.dll";
    [DllImport(G)] static extern nint CreateCompatibleDC(nint source);
    [DllImport(G)] static extern nint SelectObject(nint dc, nint obj);
    [DllImport(G)] static extern bool DeleteObject(nint obj);
    [DllImport(G)] static extern bool DeleteDC(nint dc);
    [DllImport(U, SetLastError = true)]
    static extern bool UpdateLayeredWindow(nint window, nint destination, ref Point position,
        ref Size size, nint source, ref Point origin, uint key, ref uint blend, uint flags);
    [DllImport(U)] static extern nint MonitorFromPoint(Point point, uint flags);
    [DllImport("shcore.dll")] static extern int GetDpiForMonitor(nint monitor, int kind, out uint x, out uint y);
    [DllImport(U)] static extern bool SystemParametersInfoW(uint action, uint param, out int enabled, uint flags);

    public static float ScaleAt(Point point) => GetDpiForMonitor(MonitorFromPoint(point, 2), 0, out var x, out _) == 0 ? Math.Clamp(x / 96f, 1, 4) : 1;
    protected static bool Animate => !SystemParametersInfoW(0x1042, 0, out int enabled, 0) || enabled != 0;
    protected virtual bool Interactive => false;
    protected virtual bool FadeWithoutMotion => false;
    internal bool? MotionOverride;
    protected bool MotionAllowed => MotionOverride ?? Animate;
    internal Func<long> Milliseconds = () => Environment.TickCount64;
    protected override bool ShowWithoutActivation => !Interactive;
    protected override CreateParams CreateParams { get { var cp = base.CreateParams; cp.ExStyle |= Interactive ? 0x80080 : 0x08080080; return cp; } }
    protected const int Pad = 24;
    protected float scale = 1;
    protected Size content;
    protected Point anchor;
    protected bool light;
    internal bool IsLight => light;
    public void Recolor(bool value)
    {
        if (light == value) return;
        light = value; if (Visible) Render();
    }
    protected Color Ink => light ? Color.FromArgb(28, 28, 31) : Color.FromArgb(244, 244, 246);
    protected Color Background => light ? Color.FromArgb(249, 249, 250) : Color.FromArgb(22, 22, 24);
    protected Color Rim => light ? Color.FromArgb(220, 220, 222) : Color.FromArgb(48, 48, 54);
    protected readonly System.Windows.Forms.Timer clock = new() { Interval = 15 };
    float alpha;
    bool showing, motion;
    long lastTick;
    public bool Presented { get; private set; }
    // UpdateLayeredWindow moves the HWND directly. WinForms can still hold
    // an earlier Bounds until the next window-position message is processed.
    internal Box SurfaceBounds => IsHandleCreated ? Native.SurfaceBounds(Handle) : default;
    protected virtual float Radius => content.Height / 2f;
    protected virtual int Offset => 0;
    protected Capsule()
    {
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        clock.Tick += (_, _) => Frame();
    }
    protected void PresentAt(Point location, Size size, float dpi, bool bright, bool immediate = false)
    {
        content = size; anchor = location; scale = dpi; light = bright;
        motion = MotionAllowed;
        if (!showing || !clock.Enabled) lastTick = Milliseconds();
        showing = true;
        if (immediate || !motion && !FadeWithoutMotion) alpha = 1;
        Frame();
    }
    public void Dismiss(bool immediate = false)
    {
        showing = false;
        if (immediate || !motion && !FadeWithoutMotion) { alpha = 0; clock.Stop(); Hide(); }
        else if (Visible && !clock.Enabled) { lastTick = Milliseconds(); clock.Start(); }
    }
    protected virtual bool Advance(float seconds, bool animate) => false;
    void Frame()
    {
        long now = Milliseconds();
        float elapsed = Math.Clamp((now - lastTick) / 1000f, 0, .08f);
        lastTick = now;
        alpha = Math.Clamp(alpha + (showing ? 1 : -1) * elapsed * 9.6f, 0, 1);
        if (!showing && alpha <= 0) { clock.Stop(); Hide(); return; }
        bool moving = Advance(elapsed, motion);
        Render();
        if (!Visible && Presented) Show();
        clock.Enabled = moving || (showing ? alpha < 1 : alpha > 0);
    }
    protected PointF Local(Point p) => new(p.X / scale - Pad, p.Y / scale - Pad);
    public bool Over(Point p) => Visible && Inside(Local(PointToClient(p)));
    protected virtual bool Inside(PointF p) => p.X >= 0 && p.Y >= 0 && p.X < content.Width && p.Y < content.Height;
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x84)
        {
            Point screen = new(unchecked((short)(long)m.LParam), unchecked((short)((long)m.LParam >> 16)));
            if (!Inside(Local(PointToClient(screen)))) { m.Result = new nint(-1); return; }
        }
        if (m.Msg == 0x21 && !Interactive) { m.Result = new nint(3); return; }
        base.WndProc(ref m);
    }
    internal static GraphicsPath Round(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(2 * radius, Math.Min(r.Width, r.Height));
        if (d <= 0) { p.AddRectangle(r); return p; }
        p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure(); return p;
    }
    protected static void Fill(Graphics g, RectangleF rect, float radius, Color color)
    {
        using var path = Round(rect, radius); using var brush = new SolidBrush(color); g.FillPath(brush, path);
    }
    protected static void Label(Graphics g, RectangleF r, string s, float size, Color color, bool center = true)
    {
        using var font = new Font("Segoe UI", size, GraphicsUnit.Pixel);
        using var family = font.FontFamily;
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat
        {
            Alignment = center ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var glyphs = new GraphicsPath();
        if (s.Length == 0) return;
        glyphs.AddString(s, family, (int)(s.Length <= 2 && char.IsAsciiLetterOrDigit(s[0]) ? FontStyle.Bold : FontStyle.Regular), size, r, fmt);
        g.FillPath(brush, glyphs);
    }
    protected static void IconAt(Graphics g, RectangleF r, ViewWindow w, float opacity = 1)
    {
        if (Effects.IconFor(w) is Bitmap bmp)
        {
            using var attr = new ImageAttributes(); attr.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
            g.DrawImage(bmp, Rectangle.Round(r), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, attr);
        }
        else
        {
            Fill(g, r, 4, Color.FromArgb((int)(opacity * 245), 89, 111, 144));
            Label(g, r, w.App[..1].ToUpperInvariant(), r.Height * .65f, Color.FromArgb((int)(opacity * 255), Color.White));
        }
    }
    protected abstract void PaintContent(Graphics g);
    public Bitmap ImageAt(float amount = 1)
    {
        var canvas = new Bitmap((int)Math.Ceiling((content.Width + 2 * Pad) * scale), (int)Math.Ceiling((content.Height + 2 * Pad) * scale), PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(canvas);
        g.SmoothingMode = SmoothingMode.AntiAlias; g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        g.ScaleTransform(scale, scale); g.TranslateTransform(Pad, Pad);
        float z = .96f + .04f * amount;
        g.TranslateTransform(content.Width * (1 - z) / 2, content.Height * (1 - z) / 2 + Offset * (1 - amount)); g.ScaleTransform(z, z);
        if (Interactive) { PaintContent(g); return canvas; }
        RectangleF surface = new(0, 0, content.Width, content.Height);
        for (int i = 16; i > 0; i--)
        {
            var rim = surface; rim.Inflate(i, i); rim.Offset(0, Math.Min(5, i));
            Fill(g, rim, Radius + i, Color.FromArgb((int)(12 * Math.Pow(1 - i / 17f, 2)), 0, 0, 0));
        }
        Fill(g, surface, Radius, Background);
        using var shape = Round(surface, Radius);
        using var stroke = new Pen(Rim, 1 / scale); g.DrawPath(stroke, shape);
        g.SetClip(shape);
        PaintContent(g);
        return canvas;
    }
    protected void Render()
    {
        if (content.IsEmpty) return;
        using var image = ImageAt(motion ? 1 - MathF.Pow(1 - alpha, 3) : 1);
        var size = image.Size; var pt = anchor; pt.Offset(-(int)(Pad * scale), -(int)(Pad * scale));
        var dc = CreateCompatibleDC(0); if (dc == 0) return;
        var bitmap = image.GetHbitmap(Color.FromArgb(0)); var old = SelectObject(dc, bitmap);
        try
        {
            Point o = default; uint blend = 0x01000000u | ((uint)Math.Max(1, Math.Round(alpha * 255)) << 16);
            Presented = UpdateLayeredWindow(Handle, 0, ref pt, ref size, dc, ref o, 0, ref blend, 2);
        }
        finally { SelectObject(dc, old); DeleteObject(bitmap); DeleteDC(dc); }
    }
    protected override void Dispose(bool disposing) { if (disposing) clock.Dispose(); base.Dispose(disposing); }
}
