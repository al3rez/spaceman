namespace Spaceman;

sealed partial class WorkspaceHud
{
    // Reduced motion blends two stationary rows. Only pixels from this
    // window's own renderer are retained, never a desktop screenshot.
    Bitmap? still;
    internal float StillOpacity { get; private set; }

    void ClearStill()
    {
        still?.Dispose();
        still = null;
        StillOpacity = 0;
    }

    void BeginStillFade(string next, bool reset)
    {
        if (reset || MotionAllowed) { ClearStill(); return; }
        if (next == active) return;
        var current = ImageAt();
        ClearStill();
        still = current;
        StillOpacity = 1;
        pressed = null;
    }

    bool AdvanceStill(float seconds)
    {
        if (still == null) return false;
        StillOpacity = Math.Max(0, StillOpacity - seconds / .12f);
        if (StillOpacity > 0) return true;
        ClearStill();
        return false;
    }

    void PaintStill(Graphics g)
    {
        if (still == null) return;
        using var attrs = new System.Drawing.Imaging.ImageAttributes();
        attrs.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = StillOpacity });
        var state = g.Save();
        g.ResetTransform();
        int x = ((int)Math.Ceiling((content.Width + 2 * Pad) * scale) - still.Width) / 2;
        g.DrawImage(still, new Rectangle(x, 0, still.Width, still.Height), 0, 0, still.Width, still.Height, GraphicsUnit.Pixel, attrs);
        g.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearStill();
        base.Dispose(disposing);
    }

    // Analytic critically damped spring. A refresh reuses the current value
    // and velocity, including when a second switch arrives mid-transition.
    internal sealed class Spring(float position)
    {
        internal float Value = position;
        float velocity;
        internal bool Step(float target, float seconds, bool animate, float speed = 32, float epsilon = .012f)
        {
            float delta = Value - target;
            if (!animate || Math.Abs(delta) <= epsilon)
            {
                Value = target;
                velocity = 0;
                return false;
            }
            if (delta * velocity > 0) velocity = 0;
            float b = velocity + speed * delta;
            float decay = MathF.Exp(-speed * seconds);
            float next = (delta + b * seconds) * decay;
            velocity = (velocity - speed * b * seconds) * decay;
            Value = target + Math.Clamp(next, Math.Min(0, delta), Math.Max(0, delta));
            return true;
        }
    }

    internal sealed class TilePose(RectangleF start)
    {
        readonly Spring left = new(start.Left), top = new(start.Top), right = new(start.Right), bottom = new(start.Bottom);
        internal RectangleF Unit = start;
        internal RectangleF Goal = start;
        internal bool Step(float seconds, bool animate)
        {
            bool moving = left.Step(Goal.Left, seconds, animate, 26, .0002f) |
                top.Step(Goal.Top, seconds, animate, 26, .0002f) |
                right.Step(Goal.Right, seconds, animate, 26, .0002f) |
                bottom.Step(Goal.Bottom, seconds, animate, 26, .0002f);
            Unit = moving ? RectangleF.FromLTRB(left.Value, top.Value, right.Value, bottom.Value) : Goal;
            return moving;
        }
    }

    internal sealed class IconPose(float index, float presence, float brightness)
    {
        internal readonly Spring Offset = new(index * 20);
        internal readonly Spring Presence = new(presence);
        internal readonly Spring Brightness = new(brightness);
    }

    // Departing artwork is intentionally separate from the live row. It has
    // no pointer or accessibility target and cannot receive a button release.
    sealed record Departure(string Desk, ViewWindow App, float X, float Alpha, Spring Fade);
    readonly List<Departure> leaving = [];
    internal int Departing => leaving.Count;
    Spring stripWidth = new(0);
    int wantedWidth;
    static float Brightness(bool current, bool light) => current ? 1 : light ? .62f : .42f;

    void Retarget(Dictionary<string, Cell> old, int width, bool bright, bool reset)
    {
        wantedWidth = width;
        if (reset)
        {
            leaving.Clear();
            stripWidth = new(width);
            old.Clear();
        }
        foreach (var c in Row)
        {
            old.TryGetValue(c.Desk.Key, out var prior);
            if (prior != null)
            {
                c.Live = prior.Live;
                c.Left = prior.Left;
                c.Right = prior.Right;
            }
            bool current = c.Desk.Key == active;
            c.Brightness = prior?.Brightness ?? new(Brightness(current, bright));
            c.Presence = prior?.Presence ?? new(reset ? 1 : 0);
            if (layouts)
            {
                foreach (var app in c.Windows.Where(PreviewLayout.Tiled))
                {
                    var target = PreviewLayout.Unit(app, displayForLayout);
                    var tile = prior?.Tiles.GetValueOrDefault(app.Slot) ?? new TilePose(target);
                    tile.Goal = target;
                    c.Tiles[app.Slot] = tile;
                }
                continue;
            }
            for (int i = 0; i < c.Apps.Length; i++)
            {
                var app = c.Apps[i];
                int at = prior == null ? -1 : Array.FindIndex(prior.Apps, a => SameApp(a, app));
                var returning = leaving.Find(l => l.Desk == c.Desk.Key && SameApp(l.App, app));
                if (returning != null) leaving.Remove(returning);
                c.Icons[i] = at >= 0 ? prior!.Icons[at] : new(i,
                    reset || prior == null ? 1 : returning?.Fade.Value ?? 0, Behind(c, app, current) ? .46f : 1);
            }
        }
        if (layouts) return;
        foreach (var prior in old.Values)
        {
            var current = Row.Find(c => c.Desk.Key == prior.Desk.Key);
            for (int i = 0; i < prior.Apps.Length; i++)
            {
                var app = prior.Apps[i];
                if (current != null && current.Apps.Any(a => SameApp(a, app))) continue;
                var pose = prior.Icons[i];
                leaving.Add(new(prior.Desk.Key, app, prior.AppX(i),
                    prior.Brightness.Value * pose.Brightness.Value, new(prior.Presence.Value * pose.Presence.Value)));
            }
        }
    }

    bool AdvanceRow(float seconds, bool animate)
    {
        bool moving = stripWidth.Step(wantedWidth, seconds, animate);
        content.Width = (int)Math.Round(stripWidth.Value);
        anchor.X = screen.Center.X - (int)Math.Round(content.Width * scale / 2);
        foreach (var c in Row)
        {
            bool current = c.Desk.Key == active;
            moving |= c.Brightness.Step(Brightness(current, light), seconds, animate, 42, .001f);
            moving |= c.Presence.Step(1, seconds, animate, 32, .001f);
            if (layouts)
            {
                foreach (var tile in c.Tiles.Values) moving |= tile.Step(seconds, animate);
                continue;
            }
            moving |= c.Left.Step(c.Bounds.Left, seconds, animate);
            moving |= c.Right.Step(c.Bounds.Right, seconds, animate);
            c.Live = RectangleF.FromLTRB(c.Left.Value, c.Bounds.Top, c.Right.Value, c.Bounds.Bottom);
            for (int i = 0; i < c.Apps.Length; i++)
                moving |= c.Icons[i].Offset.Step(i * 20, seconds, animate);
            for (int i = 0; i < c.Apps.Length; i++)
            {
                var pose = c.Icons[i];
                // When an icon is inserted at the front, its old neighbor
                // needs room to move before the new target can appear.
                bool occupied = animate && pose.Presence.Value == 0 && c.Icons.Any(other =>
                    other != pose && other.Presence.Value > 0 && Math.Abs(other.Offset.Value - pose.Offset.Value) < 16);
                if (!occupied) moving |= pose.Presence.Step(1, seconds, animate, 32, .001f);
                moving |= pose.Brightness.Step(Behind(c, c.Apps[i], current) ? .46f : 1, seconds, animate, 42, .001f);
            }
        }
        for (int i = leaving.Count - 1; i >= 0; i--)
        {
            if (leaving[i].Fade.Step(0, seconds, animate, 40, .002f)) moving = true;
            else leaving.RemoveAt(i);
        }
        return moving;
    }

    static RectangleF IconBox(float x, float presence)
    {
        float inset = 1.5f * (1 - presence);
        return new(x + inset, 14 + inset, 16 - 2 * inset, 16 - 2 * inset);
    }
}
