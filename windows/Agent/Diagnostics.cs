using System.Text.Json;
namespace Spaceman;

partial class Manager
{
    public object DebugState()
    {
        static object? Id(Window? w) => w == null ? null : new { window_id = w.Handle, app = new { pid = w.Pid, launched_at = w.Birth } };
        var focus = Focused;
        var front = Windows.FirstOrDefault(w => w.H == Foreground());
        var directions = new[] { "left", "down", "up", "right" }.ToDictionary(d => d, d => Target(focus, d));
        var active = Desks.Where(Visible).ToArray();
        var tiles = Windows.Where(w => Visible(w) && !w.Scratch && !w.Floating).ToArray();
        static string AxisOf(Deck deck)
        {
            var t = deck.Stage ?? deck.Tree;
            return t?.GetProperty("root").GetProperty("Split").GetProperty("axis").GetString() ?? "horizontal";
        }
        return new
        {
            frontmost = front == null ? null : new { pid = front.Pid, launched_at = front.Birth },
            focused = Id(focus),
            active_workspaces = active.Select(d => d.Key),
            displays = active.Select(d => new
            {
                id = Screens[d.Display].Name,
                name = Screens[d.Display].Name,
                frame = Screens[d.Display].Area,
                workspace = d.Key,
                axis = AxisOf(S.Get(d.Key)),
                fullscreen_layout = S.Get(d.Key).Full,
                layout = tiles.Where(w => w.Desk == d.Key).Select(w => w.Target ?? w.Frame)
            }),
            tiles = tiles.Select(w => new { window = Id(w), workspace = w.Desk, frame = w.Frame, slot = w.Slot }),
            floating = Windows.Where(w => w.Floating || w.Scratch).Select(w => new
            {
                window = Id(w),
                workspace = w.Desk,
                parked_original_frame = Saved.GetValueOrDefault(w.Handle) is { Parked: true } r ? (Box?)r.Frame : null
            }),
            parking_exempt = Windows.Where(w => w.Exempt).Select(Id),
            targets = directions.ToDictionary(p => p.Key, p => Id(p.Value?.Window)),
            targetWorkspaces = directions.ToDictionary(p => p.Key, p => p.Value?.Desk.Key)
        };
    }

    public void Diagnostics(bool clear = false)
    {
        List<object> current = [];
        if (!clear) foreach (var w in Windows)
        {
            void Add(string kind) => current.Add(new
            {
                kind,
                window = w.Handle,
                bundle_id = w.App,
                workspace = DeskOf(w.Desk).Name,
                frame = w.Frame,
                expected = w.Target
            });
            if (!Native.IsWindow(w.H)) { Add("missing"); continue; }
            if (w.Minimized || w.Suspended || Native.IsIconic(w.H)) continue;
            var onScreen = Screens.Any(d => d.Bounds.Rect.IntersectsWith(w.Frame.Rect));
            if (w.Exempt) { Add("parking_exempt"); continue; }
            if (!Visible(w))
            {
                if (onScreen && !Native.Away(w.H, Screens)) Add(Saved.GetValueOrDefault(w.Handle)?.Parked == true ? "parked_visible" : "leaked");
                continue;
            }
            if (!onScreen) { Add("stranded"); continue; }
            if (w.Floating || w.Scratch || w.Target is not Box b) continue;
            if (Math.Abs(b.X - w.Frame.X) > 16 || Math.Abs(b.Y - w.Frame.Y) > 16 ||
               Math.Abs(b.Width - w.Frame.Width) > 16 || Math.Abs(b.Height - w.Frame.Height) > 16) Add("misplaced");
            if (S.Get(w.Desk).Full || w.MinW == 0 && w.MinH == 0) continue;
            if (Windows.Any(x => x != w && x.Desk == w.Desk && Visible(x) && !x.Floating && !x.Scratch &&
                Rectangle.Intersect(w.Frame.Rect, x.Frame.Rect) is { Width: > 4, Height: > 4 })) Add("constrained_overlap");
        }
        foreach (var ev in Core.Call<JsonElement[]>(new { op = "anomalies", at = Now(), current })) Store.Journal(ev);
    }
}
