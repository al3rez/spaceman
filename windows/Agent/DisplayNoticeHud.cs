namespace Spaceman;

// A passive status surface, independent of the Workspace HUD preference.
sealed class DisplayNoticeHud : Capsule
{
    bool paused, top;
    DisplayNotice? shown;
    protected override float Radius => 10;
    protected override int Offset => top ? -6 : 6;
    protected override bool Inside(PointF p) => false;
    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; cp.ExStyle |= 0x20; return cp; } // WS_EX_TRANSPARENT
    }
    internal bool UpdateNotice(View view, long now, bool bright, float? customScale = null)
    {
        if (view.Notice is not { } notice || notice.Until <= now || notice.Paused != view.Paused || view.Screens.Length == 0)
        {
            if (shown != null) { shown = null; Dismiss(); }
            return false;
        }
        var area = view.Screens.ElementAtOrDefault(view.Current.Display)?.Area ?? view.Screens[0].Area;
        float dpi = customScale ?? ScaleAt(area.Center);
        paused = notice.Paused;
        top = view.Config.Position == "top";
        int width = Math.Min(paused ? 239 : 259, Math.Max(90, (int)(area.Width / dpi) - 32));
        var pt = new Point(area.Center.X - (int)Math.Round(width * dpi / 2),
            top ? area.Y + (int)(60 * dpi) : area.Rect.Bottom - (int)(104 * dpi));
        if (shown != notice || !Visible || anchor != pt || dpi != scale || light != bright)
        {
            shown = notice;
            PresentAt(pt, new Size(width, 44), dpi, bright, customScale != null);
        }
        return true;
    }

    protected override void PaintContent(Graphics g)
    {
        if (paused)
        {
            var color = Color.FromArgb(168, Ink);
            Fill(g, new(16, 17, 2.5f, 10), 1, color);
            Fill(g, new(21, 17, 2.5f, 10), 1, color);
        }
        else Fill(g, new(16, 18.5f, 7, 7), 3.5f, light ? Color.FromArgb(15, 139, 78) : Color.FromArgb(68, 209, 134));
        Label(g, new(33, 0, content.Width - 42, 44),
            paused ? "Tiling paused — built-in display" : "Tiling resumed — external display", 13, Ink, false);
    }
}
