using System.Drawing.Drawing2D;

namespace Spaceman;

class Layer : Form
{
    readonly bool border;

    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams; cp.ExStyle |= 0x080000A0; return cp;
        }
    }
    public Layer(bool ring = false)
    {

        border = ring;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
        DoubleBuffered = true; BackColor = ring ? Color.Magenta : Color.FromArgb(26, 28, 35);
        if (ring) TransparencyKey = Color.Magenta;
    }
    public void Place(Rectangle r)
    {
        if (r.Width <= 1 || r.Height <= 1) { Hide(); return; }
        if (Bounds != r) Bounds = r; if (!Visible) Show();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
        if (border)
        {
            using var pen = new Pen(Color.FromArgb(128, 202, 254), 3);
            g.DrawRectangle(pen, 2, 2, Width - 5, Height - 5); return;
        }

    }
}
sealed class Effects : IDisposable
{
    readonly Layer ring = new(true), preview = new(true);
    readonly List<WorkspaceHud> hud = [];
    readonly DisplayNoticeHud notice = new();
    readonly Action<Desk, ViewWindow?, bool>? click;
    readonly Func<bool> bright;
    public Effects(Action<Desk, ViewWindow?, bool>? click = null, Func<bool>? light = null) { this.click = click; bright = light ?? (() => false); }
    readonly List<Layer> dim = [];
    readonly List<LaunchCard> launches = [];
    static readonly Dictionary<uint, (int pid, Bitmap? image)> icons = [];
    public static Bitmap? IconFor(ViewWindow w)
    {
        if (icons.TryGetValue(w.Slot, out var saved) && saved.pid == w.Pid) return saved.image;
        saved.image?.Dispose();
        Bitmap? bmp = null;
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(w.Pid);
            using var icon = AppIcon(p.MainModule!.FileName);
            bmp = icon?.ToBitmap();
        }
        catch (Exception ex) when (ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException or NotSupportedException) { }
        icons[w.Slot] = (w.Pid, bmp);
        return bmp;
    }
    internal static Icon? AppIcon(string path)
    {
        try { return Icon.ExtractIcon(path, 0, 192) ?? Icon.ExtractAssociatedIcon(path); }
        catch (Exception e) when (e is ArgumentException or System.ComponentModel.Win32Exception or IOException or NotSupportedException or System.Runtime.InteropServices.ExternalException) { return Icon.ExtractAssociatedIcon(path); }
    }
    internal static void ExampleIcon(uint slot, int pid, Icon icon) => icons[slot] = (pid, icon.ToBitmap());
    public string HudStatus() => Core.Encode(hud.Select((h, i) => new
    {
        display = i + 1,
        visible = h.Visible && h.Presented,
        appearance = h.IsLight ? "light" : "dark",
        frame = h.SurfaceBounds,
        groups = h.Row.Select(c => new { workspace = c.Desk.Name, apps = c.Apps.Length })
    }));
    public void Update(View v, bool show, bool previewHud = false, int menuDisplay = -1)
    {
        bool announcing = notice.UpdateNotice(v, Environment.TickCount64, bright());
        if (v.Paused) { HideWorkspace(); return; }
        var pending = v.Pending ?? [];
        while (launches.Count > pending.Length) { launches[^1].Dispose(); launches.RemoveAt(launches.Count - 1); }
        for (int i = 0; i < pending.Length; i++)
        {
            var card = pending[i];
            if (launches.Count == i) launches.Add(new LaunchCard());
            launches[i].Present(card, bright());
        }
        foreach (var key in icons.Keys.Where(s => !v.Windows.Any(w => w.Slot == s)).ToArray())
        {
            icons[key].image?.Dispose(); icons.Remove(key);
        }
        while (hud.Count > v.Screens.Length) { hud[^1].Dispose(); hud.RemoveAt(hud.Count - 1); }
        for (int i = 0; i < v.Screens.Length; i++)
        {
            if (hud.Count == i) hud.Add(new WorkspaceHud(click));
            var panel = hud[i]; var area = v.Screens[i].Area;
            var p = Native.Pointer;
            bool near = Math.Abs(p.X - area.Center.X) < Math.Min(230, area.Width / 3) &&
                area.Rect.Contains(p) && (v.Config.Position == "top" ? p.Y - area.Y < 4 : area.Rect.Bottom - p.Y <= 4);
            string? current = v.Desks.FirstOrDefault(d => d.Display == i && v.Active.Contains(d.Key))?.Key;
            bool scrub = v.Scrub != null && v.Desks.Any(d => d.Key == v.Scrub && d.Display == i);
            if (!announcing && panel.Hold.Update(Environment.TickCount64, v.Screens[i].Name, current, v.Config.Hud, show,
                previewHud, near && !Native.Down(1), panel.Over(p), i == menuDisplay, scrub))
                panel.Build(v, i, bright(), from: panel.Hold.From);
            else panel.Dismiss();
        }
        var f = v.Windows.FirstOrDefault(w => w.Slot == v.Focus && w.Visible);
        if (v.Config.Lab("focus_border") && f != null && Native.Pid(Native.GetForegroundWindow()) == f.Pid) ring.Place(f.Frame.Rect); else ring.Hide();
        if (v.Preview is Box rect) preview.Place(rect.Rect); else preview.Hide();
        while (dim.Count < v.Screens.Length) dim.Add(new Layer { Opacity = 0.18, BackColor = Color.Black });
        for (int i = 0; i < dim.Count; i++)
        {
            if (i < v.Screens.Length && v.Config.Lab("dim_inactive_displays") && i != v.Current.Display) dim[i].Place(v.Screens[i].Area.Rect);
            else dim[i].Hide();
        }
    }
    public void Hide() { notice.Dismiss(true); HideWorkspace(); }
    void HideWorkspace() { ring.Hide(); preview.Hide(); foreach (var h in hud) { h.Hold.Reset(); h.Dismiss(true); } foreach (var l in dim) l.Hide(); foreach (var card in launches) card.Dispose(); launches.Clear(); }
    public void Dispose()
    {
        notice.Dispose(); ring.Dispose(); preview.Dispose(); foreach (var h in hud) h.Dispose(); foreach (var l in dim.Concat(launches)) l.Dispose();
        foreach (var i in icons.Values) i.image?.Dispose(); icons.Clear();
    }
}
