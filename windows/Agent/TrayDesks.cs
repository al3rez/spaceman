using System.Drawing.Drawing2D;

namespace Spaceman;

sealed class TrayDesks(bool light) : ToolStripProfessionalRenderer
{
    readonly Color ink = light ? Color.FromArgb(32, 32, 34) : Color.FromArgb(244, 244, 245);
    readonly Color surface = light ? Color.FromArgb(250, 250, 251) : Color.FromArgb(37, 37, 39);
    readonly Color line = light ? Color.FromArgb(218, 218, 220) : Color.FromArgb(64, 64, 67);
    readonly Color highlight = light ? Color.FromArgb(230, 235, 241) : Color.FromArgb(59, 64, 72);
    internal static void ApplyTheme(ContextMenuStrip menu, bool? bright = null)
    {
        var style = new TrayDesks(bright ?? Store.WindowsLight());
        menu.Renderer = style; menu.BackColor = style.surface; menu.ForeColor = style.ink;
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) => e.Graphics.Clear(surface);
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(line);
        e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(line);
        e.Graphics.DrawLine(pen, 6, e.Item.Height / 2, e.Item.Width - 6, e.Item.Height / 2);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        using var brush = new SolidBrush(highlight);
        e.Graphics.FillRectangle(brush, 2, 1, e.Item.Width - 4, e.Item.Height - 2);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        using var pen = new Pen(ink, Math.Max(1.6f, r.Width * .105f));
        var state = e.Graphics.Save(); e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        e.Graphics.DrawLines(pen, new PointF[]{new(r.Left+r.Width*.14f,r.Top+r.Height*.52f),
            new(r.Left+r.Width*.4f,r.Top+r.Height*.78f),new(r.Left+r.Width*.87f,r.Top+r.Height*.24f)});
        e.Graphics.Restore(state);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { e.ArrowColor = ink; base.OnRenderArrow(e); }
    // Measure the icon run as em spaces so the native menu reserves a
    // separate shortcut column at any DPI. Each item owns its thumbnails.
    internal sealed class Entry : ToolStripMenuItem
    {
        public readonly Desk Desk;
        public readonly List<(string Name, Bitmap? Image)> Apps = [];
        public Entry(Desk desk, ViewWindow[] apps, View view, Action<string> select)
        {
            Desk = desk;
            Checked = view.Active.Contains(desk.Key);
            foreach (var w in apps.Take(6))
            {
                var image = Effects.IconFor(w);
                Apps.Add((Path.GetFileNameWithoutExtension(w.App), image == null ? null : new Bitmap(image)));
            }
            var label = desk.Name.Replace("&", "&&");
            Text = label + (Apps.Count == 0 ? "     Empty" : new string('\u2003', Apps.Count * 2 + 1));
            if (apps.Length > Apps.Count) Text += "+" + (apps.Length - Apps.Count);
            AccessibleName = desk.Name + "   " + (apps.Length == 0 ? "Empty" : string.Join(", ", apps.Select(a => Path.GetFileNameWithoutExtension(a.App))));
            var key = view.Config.PerDisplay && desk.Display != view.Current.Display && int.TryParse(desk.Name, out _) ? null :
                view.Config.Keys.FirstOrDefault(k => k.Value == "switch " + desk.Name).Key;
            if (key != null) ShortcutKeyDisplayString = string.Join("+", key.Split('+').Select(k => k switch
            {
                "ctrl" => "Ctrl",
                "alt" => "Alt",
                "shift" => "Shift",
                "cmd" => "Win",
                _ => k.ToUpperInvariant()
            }));
            Click += (_, _) => select(desk.Key);
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) { foreach (var entry in Apps) entry.Image?.Dispose(); Apps.Clear(); }
            base.Dispose(disposing);
        }
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? ink : light ? Color.DimGray : Color.Silver;
        base.OnRenderItemText(e);
        if (e.Item is not Entry row || row.Apps.Count == 0 || e.Text != row.Text) return;
        var g = e.Graphics;
        int side = Math.Min(row.Height - 4, (int)Math.Round(16 * g.DpiX / 96));
        if (side <= 0) return;
        int x = e.TextRectangle.Left + TextRenderer.MeasureText(g, row.Desk.Name, e.TextFont, Size.Empty, TextFormatFlags.NoPrefix).Width + 5;
        var state = g.Save();
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        foreach (var (name, image) in row.Apps)
        {
            var r = new Rectangle(x, (row.Height - side) / 2, side, side);
            if (image != null) g.DrawImage(image, r);
            else TextRenderer.DrawText(g, name.Length == 0 ? "?" : name[..1].ToUpperInvariant(), e.TextFont, r, e.TextColor,
                TextFormatFlags.NoPrefix | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            x += side + Math.Max(3, side / 4);
        }
        g.Restore(state);
    }
    public static void Add(ContextMenuStrip menu, View view, Action<string> select)
    {
        if (menu.Renderer is not TrayDesks) ApplyTheme(menu);
        for (int index = 0; index < view.Screens.Length; index++)
        {
            var desks = view.Desks.Where(d => d.Display == index).ToArray();
            if (desks.Length == 0) continue;
            if (view.Screens.Length > 1) menu.Items.Add("Display " + (index + 1)).Enabled = false;
            var apps = desks.ToDictionary(d => d.Key, d => PreviewLayout.Representatives(PreviewLayout.Members(view, d)).ToArray());
            var extra = desks.Any(d => view.Active.Contains(d.Key) && apps[d.Key].Length > 0) ?
                desks.FirstOrDefault(d => apps[d.Key].Length == 0) : null;
            var others = new List<Entry>();
            foreach (var d in desks)
            {
                var item = new Entry(d, apps[d.Key], view, select);
                if (view.Active.Contains(d.Key) || apps[d.Key].Length > 0 || d == extra) menu.Items.Add(item);
                else others.Add(item);
            }
            if (others.Count > 0)
            {
                var more = new ToolStripMenuItem("Other workspaces");
                more.DropDown.Renderer = menu.Renderer;
                foreach (var item in others) more.DropDownItems.Add(item);
                menu.Items.Add(more);
            }
        }
    }
}
