namespace Spaceman;

static partial class Verification
{
    static void VerifyHudTransitions(string root, View demo, Action<bool, string> check)
    {
        var a = demo.Windows[0] with { PreviewIndex = 0, PreviewFrame = new Box(0, 0, 750, 1100) };
        var b = demo.Windows[1] with { PreviewIndex = 1, PreviewFrame = new Box(750, 0, 750, 1100) };
        var c = demo.Windows[3] with { PreviewIndex = 0 };
        var before = demo with { Active = ["1"], Windows = [a, b, c], Config = demo.Config with { Style = "icons" } };
        var after = before with { Windows = [a, c, b with { Desk = "2" }] };
        uint? selected = null;
        using var panel = new WorkspaceHud((_, w, _) => selected = w?.Slot) { MotionOverride = true, Milliseconds = () => 0 };
        void Build(View v, bool instant = false) => panel.Build(v, 0, true, 2, instant);
        Build(before, true);
        float start = panel.Row[1].Live.X;
        var source = new PointF(panel.Row[0].IconX + 28, 22);
        panel.PressAt(source, false);
        Build(after);
        var end = panel.Row[1].Bounds.X;
        check(end == start - 20 && panel.Row[1].Live.X > end + 16, "sending an app starts the adjacent group at its displayed location");
        panel.ReleaseAt(source, false);
        check(selected == null, "the old icon press cannot activate a workspace or another app during transfer");
        check(panel.Departing == 1 && panel.Row[1].Icons[1].Presence.Value < .2f, "the old icon leaves without a clickable duplicate and the new one starts transparent");
        float last = start, alpha = 0;
        for (int i = 0; i < 36; i++)
        {
            panel.Step(.016f, true);
            var group = panel.Row[1];
            if (group.Live.X > last || last - group.Live.X > 4.05f ||
                panel.Hit(new(group.IconX + 8, 22)).app?.Slot != c.Slot)
                throw new InvalidOperationException("Moving group lost its position or hit target");
            float opacity = group.Icons[1].Presence.Value;
            if (opacity < alpha || opacity - alpha > .23f) throw new InvalidOperationException("Icon fade reversed or jumped");
            alpha = opacity;
            last = group.Live.X;
        }
        check(last == end && panel.Marker == panel.Row[0].Bounds, "the neighboring group glides into the vacated space with live icon hit testing");
        check(panel.Departing == 0 && alpha == 1, "the icon transfer fades to full opacity and retires the departing artwork");
        panel.Choose(new(panel.Row[1].IconX + 28, 22), false);
        check(selected == b.Slot, "the transferred icon activates its original slot at the new position");

        Build(before);
        panel.Step(.032f, true);
        float middle = panel.Row[1].Live.Left;
        float incoming = panel.Row[0].Icons[1].Presence.Value;
        Build(before);
        check(panel.Row[1].Live.Left == middle && panel.Row[0].Icons[1].Presence.Value == incoming &&
            panel.Departing == 1, "refreshing the same view preserves the in-flight positions and does not restart the fade");
        Build(after);
        check(panel.Row[1].Live.Left == middle && panel.Departing == 1,
            "returning an app mid-flight retires the first departure before reversing direction");
        Build(before, true);
        var firstInGroup = after with { Windows = [a, b with { Desk = "2", PreviewIndex = 0 }, c with { PreviewIndex = 1 }] };
        Build(firstInGroup);
        panel.Step(.04f, true);
        var destination = panel.Row[1];
        check(destination.Icons[0].Presence.Value == 0 &&
            panel.Hit(new(destination.AppX(1) + 5, 22)).app?.Slot == c.Slot,
            "inserting the first icon lets its neighbor move clear before the new icon becomes clickable");
        for (int i = 0; i < 28; i++) panel.Step(.016f, true);
        check(destination.Icons[0].Presence.Value == 1 && panel.Hit(new(destination.IconX + 8, 22)).app?.Slot == b.Slot,
            "a leading icon appears in the space its neighbor vacated");
        Build(before, true);
        var originalWidth = panel.SurfaceBounds.Width;
        var shortRow = before with { Windows = [a, c] };
        Build(shortRow); panel.Step(.04f, true);
        check(panel.Row[1].Live.Left > panel.Row[1].Bounds.Left && panel.Row[1].Live.Left < start,
            "a shrinking strip gives up its width progressively while the groups move");
        panel.Step(.1f, false); Build(shortRow, true);
        check(panel.SurfaceBounds.Width == originalWidth - 40 && panel.Departing == 0, "settled strip bounds fit the shortened row at double scale");

        panel.MotionOverride = false;
        Build(before, true);
        Build(before with { Active = ["2"] });
        var rest = panel.Row[1].Bounds;
        check(panel.Marker == rest && panel.StillOpacity == 1 && panel.Hit(source).cell == null,
            "reduced motion keeps the previous artwork stationary and rejects an early click through it");
        panel.Step(.06f, false);
        using (var blend = panel.ImageAt())
            check(panel.Marker == rest && Math.Abs(panel.StillOpacity - .5f) < .01f && blend.Width == originalWidth,
                "the reduced-motion switch cross-fades at the final size without marker travel");
        panel.Step(.07f, false);
        check(panel.StillOpacity == 0 && panel.Marker == rest && panel.Hit(source).app == b, "the static cross-fade finishes with the new targets enabled");
        panel.MotionOverride = true;
        var layout = before with { Config = before.Config with { Style = "layouts" } };
        var vertical = layout with
        {
            Windows = [a with { PreviewFrame = new Box(0, 0, 1500, 550) },
            b with { PreviewFrame = new Box(0, 550, 1500, 550) }, c]
        };
        Build(layout, true);
        RectangleF Part() => panel.Parts(panel.Row[0]).Single(p => p.App?.Slot == b.Slot).Hit;
        var oldBox = Part();
        Build(vertical);
        var startBox = Part();
        check(Math.Abs(oldBox.Left - startBox.Left) < 3.5f, "a new split starts with the existing miniature tile in place");
        float x = oldBox.X, y = oldBox.Y;
        for (int i = 0; i < 36; i++)
        {
            panel.Step(.016f, true);
            var box = Part();
            if (x < box.X || box.Y < y || x - box.X > 3.5f || box.Y - y > 3.5f ||
                panel.Hit(new(box.Right - 1, box.Bottom - 1)).app?.Slot != b.Slot)
                throw new InvalidOperationException("Layout hit geometry did not follow the tile");
            x = box.X; y = box.Y;
        }
        check(x < oldBox.X - 5 && y > oldBox.Y + 5, "tile positions in the layouts strip follow the split without jumping");
        Build(layout); panel.Step(.032f, true);
        var partial = Part();
        Build(vertical); var reverse = Part();
        check(Math.Abs(reverse.X - partial.X) < 3.5f && partial.X > x && partial.X < oldBox.X,
            "a quick reversal starts from the miniature position currently displayed");
        panel.Step(.016f, false);
        check(Part().X == x && Part().Y == y, "reduced motion puts the miniature directly at its destination");
        if (Environment.GetEnvironmentVariable("SPACEMAN_TEST_HUD_FRAMES") == "1")
            RenderHudFrames(root, demo);
    }

    // Reproducible frames of the application renderer. All slots belong to
    // the fixture. No real desktop pixels or live window information are read.
    static void RenderHudFrames(string root, View demo)
    {
        using var panel = new WorkspaceHud { MotionOverride = true, Milliseconds = () => 0 };
        var dir = Directory.CreateDirectory(Path.Combine(root, "motion")).FullName;
        var view = demo with { Active = ["1"], Config = demo.Config with { Style = "icons", Position = "bottom" } };
        var moved = view with { Windows = view.Windows.Select(w => w.Slot == 92 ? w with { Desk = "2" } : w).ToArray() };
        panel.Build(view, 0, true, 2, true);
        void Hover(int group, int index) => panel.HighlightAt(new(panel.Row[group].AppX(index) + 8, 22));
        int n = 0;
        void Frames(int count)
        {
            for (int i = 0; i < count; i++)
            {
                using var bitmap = new Bitmap(720, 192, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using var g = Graphics.FromImage(bitmap);
                g.Clear(Color.FromArgb(239, 239, 242));
                using var surface = panel.ImageAt();
                g.DrawImageUnscaled(surface, (bitmap.Width - surface.Width) / 2, (bitmap.Height - surface.Height) / 2);
                bitmap.Save(Path.Combine(dir, $"{n++:000}.png"), System.Drawing.Imaging.ImageFormat.Png);
                panel.Step(.02f, true);
            }
        }
        Frames(24);
        Hover(0, 2); Frames(26);
        panel.HighlightAt(new(-1, -1)); panel.Build(moved, 0, true, 2); Frames(30);
        Hover(1, 0); Frames(22);
        panel.HighlightAt(new(-1, -1)); panel.Build(moved with { Active = ["2"] }, 0, true, 2); Frames(38);
        panel.Build(view with { Active = ["2"] }, 0, true, 2); Frames(32);
        panel.Build(view, 0, true, 2); Frames(30);
    }
}
