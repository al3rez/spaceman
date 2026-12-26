namespace Spaceman;

partial class Manager
{
    // Preview uses the logical layout, even while every physical HWND on that
    // workspace is parked. Never publish a synthetic frame as a native one.
    readonly Dictionary<string, (string Request, Tile[] Tiles)> previewCache = [];
    internal ViewWindow[] ViewWindows()
    {
        var positions = new Dictionary<uint, (Box Frame, int Order)>();
        HashSet<string> retained = [];
        if (!S.Paused)
        {
            foreach (var desk in Desks)
            {
                var tiles = Windows.Where(w => w.Desk == desk.Key && !w.Suspended && !w.Floating && !w.Pinned && !w.Minimized && !w.Scratch).ToArray();
                if (tiles.Length == 0) continue;
                retained.Add(desk.Key);
                var request = LayoutRequest(desk, S.Get(desk.Key), tiles, [], "preview", null, null, null);
                string key = Core.Encode(request);
                if (!previewCache.TryGetValue(desk.Key, out var cached) || cached.Request != key)
                {
                    try { previewCache[desk.Key] = cached = (key, Core.Call<Tile[]>(request)); }
                    catch (ArgumentException) { previewCache.Remove(desk.Key); continue; }
                }
                for (int i = 0; i < cached.Tiles.Length; i++)
                {
                    var t = cached.Tiles[i];
                    positions[t.Slot] = (t.Frame, i);
                }
            }
        }
        foreach (var key in previewCache.Keys.Where(k => !retained.Contains(k)).ToArray()) previewCache.Remove(key);
        return Windows.Where(w => !w.Suspended).Select(w =>
        {
            bool placed = positions.TryGetValue(w.Slot, out var tile);
            return new ViewWindow(w.Slot, w.HostedPid == 0 ? w.Pid : w.HostedPid, w.App, w.Desk, w.Frame, w.Floating, w.Pinned, w.Scratch,
                Visible(w), w.Recent, w.Handle, placed ? tile.Frame : null, placed ? tile.Order : int.MaxValue, w.Minimized, w.DefaultFloat);
        }).ToArray();
    }
}

static class PreviewLayout
{
    internal static ViewWindow[] Members(View view, Desk desk) => view.Windows.Where(w => w.Desk == desk.Key && !w.Scratch)
        .OrderBy(w => w.Floating || w.Pinned).ThenBy(w => w.PreviewIndex).ThenBy(w => w.Slot).ToArray();
    internal static bool Tiled(ViewWindow w) => !w.Pinned && !w.Floating && !w.Scratch && !w.Minimized;
    internal static ViewWindow? Front(View v, Desk desk, ViewWindow[] members) => v.Full?.Contains(desk.Key) == true ?
        members.Where(Tiled).OrderByDescending(w => w.Slot == v.Focus).ThenByDescending(w => w.Recent).FirstOrDefault() : null;
    // A minimized sibling is often the most recently focused window.
    // Restoring it from a grouped icon would unnecessarily reflow the desk.
    internal static IEnumerable<ViewWindow> Representatives(ViewWindow[] windows) =>
        windows.GroupBy(w => w.App, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.MaxBy(w => (!w.Minimized, w.Recent))!);
    internal static ViewWindow[] Apps(ViewWindow[] windows, ViewWindow? front)
    {
        var apps = Representatives(windows).Take(12).ToArray();
        if (front != null && apps.Length > 0)
        {
            int index = Array.FindIndex(apps, w => string.Equals(w.App, front.App, StringComparison.OrdinalIgnoreCase));
            apps[index < 0 ? apps.Length - 1 : index] = front;
        }
        return apps;
    }
    internal static RectangleF Unit(ViewWindow w, Display screen)
    {
        var a = screen.Area;
        var f = w.PreviewFrame ?? w.Frame;
        if (w.PreviewFrame.HasValue) a = a.Height > a.Width ? new Box(0, 0, 1100, 1500) : new Box(0, 0, 1500, 1100);
        float x = Math.Clamp((float)(f.X - a.X) / Math.Max(1, a.Width), 0, 1), y = Math.Clamp((float)(f.Y - a.Y) / Math.Max(1, a.Height), 0, 1);
        return new(x, y, Math.Clamp((float)f.Width / Math.Max(1, a.Width), 0, 1 - x), Math.Clamp((float)f.Height / Math.Max(1, a.Height), 0, 1 - y));
    }
}
