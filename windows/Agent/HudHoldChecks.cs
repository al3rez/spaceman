namespace Spaceman;

static partial class Verification
{
    static void VerifyHudMotion(string root, View sample, Action<bool, string> check)
    {
        var hold = new HudHold();
        bool Show(long now, string current = "1", bool near = false, bool over = false, bool menu = false, bool scrub = false, bool enabled = true) =>
            hold.Update(now, "main", current, enabled, false, false, near, over, menu, scrub);
        check(!Show(5) && Show(20, near: true) && Show(60, over: true) && Show(90) && Show(1169) && !Show(1170),
            "briefly crossing the HUD never shortens the original 1150 ms hold");
        check(Show(1200, menu: true) && Show(3400, menu: true) && Show(3600) && Show(4199) && !Show(4200),
            "closing an app context menu leaves 600 ms to return to the HUD");
        check(Show(4400, enabled: false, scrub: true) && Show(4700, enabled: false) &&
            Show(4959, enabled: false) && !Show(4960, enabled: false), "scrub settles for 260 ms with automatic HUD off");
        check(!Show(5100, "2") && hold.From == "1" && !Show(5200, "2") && hold.From == null &&
            !hold.Update(5300, "other", "4", true, false, false, false, false, false, false) && hold.From == null,
            "transition starts on the workspace previously visible on that same monitor");
        using var panel = new WorkspaceHud();
        var view = sample with { Config = sample.Config with { Style = "icons" } };
        panel.Build(view, 0, true, 2, true);
        var other = panel.Row.First(c => c.Desk.Key == "2");
        var at = new PointF(other.IconX + 8, 22);
        check(panel.HighlightAt(at) && panel.Highlight == other.Apps[0].Slot, "hover targets the app drawn under the pointer");
        using (var image = panel.ImageAt()) image.Save(Path.Combine(root, "workspace-hover.png"));
        var lower = panel.SurfaceBounds;
        panel.Build(view with { Config = view.Config with { Position = "top" } }, 0, false, 2, true);
        var upper = panel.SurfaceBounds;
        check(upper.Y < lower.Y && upper.Y == panel.PointToScreen(Point.Empty).Y &&
            upper.Width == lower.Width && upper.Height == lower.Height && panel.Over(upper.Center) && !panel.Over(lower.Center),
            "changing strip position immediately moves the reported frame and hover region together");
        panel.Build(view, 0, true, 2, true);
        var next = view with { Active = ["2"] };
        panel.Build(next, 0, true, 2, true);
        panel.StartAt("1", 1000);
        var before = panel.Marker;
        check(before == panel.Row[0].Bounds && panel.Step(.016f, true) && panel.Marker.X > before.X && panel.Marker.X < other.Bounds.X,
            "fresh app strip animates from the previous workspace into the selected workspace");
        panel.Step(.016f, false);
        check(panel.Marker == other.Bounds, "reduced motion goes straight to the selected tile");
        panel.Build(next with { Config = next.Config with { Style = "layouts" } }, 0, false, 2, true);
        panel.StartAt("1", 1000);
        check(panel.Row[0].Live.Height == 38 && panel.Row[1].Live.Height < 26 && panel.Step(.016f, true) &&
            panel.Row[0].Live.Height < 38 && panel.Row[1].Live.Height > 26, "layout thumbnails transfer emphasis smoothly between workspaces");
        panel.Build(view, 0, true, 2, true);
        panel.Build(next with { Windows = next.Windows.Where(w => w.Desk != "1").ToArray() }, 0, true, 2, true);
        check(panel.Row.All(c => c.Desk.Key != "1"), "moving the last app out of a populated workspace leaves no ghost icon group");
        panel.Build(view with { Active = ["4"] }, 0, true, 2, true);
        panel.Build(view, 0, true, 2, true);
        check(panel.Row.Any(c => c.Desk.Key == "4"), "visited empty workspaces keep their position for rapid switching");
        panel.Build(view with { Scrub = "2" }, 0, true, 2, true);
        check(panel.Row.All(c => c.Desk.Key != "4"), "scrubbing starts with a clean list of workspace targets");
    }
}
