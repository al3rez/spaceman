namespace Spaceman;

static partial class Verification
{
    static void VerifyPreviews(string root, View demo, Action<bool, string> check)
    {
        var open = demo.Windows[0] with { App = "chrome.exe", Minimized = false, Recent = 1 };
        var minimized = open with { Slot = open.Slot + 1, App = "CHROME.EXE", Minimized = true, Recent = 2 };
        check(PreviewLayout.Apps([minimized, open], null).Single() == open,
            "a grouped browser icon targets an open window before its more recent minimized sibling");
        check(PreviewLayout.Apps([minimized], null).Single() == minimized,
            "the icon still restores a minimized app when no open window remains");
        var v = demo with
        {
            Config = demo.Config with { Style = "layouts", Menu = "full" },
            Focus = 90,
            Full = ["2"],
            Windows = demo.Windows.Select((w, i) => w with
            {
                PreviewIndex = i,
                PreviewFrame = i switch
                {
                    0 => new(0, 0, 750, 1100),
                    1 => new(750, 0, 750, 550),
                    2 => new(750, 550, 750, 550),
                    3 => new(0, 0, 750, 1100),
                    4 => new(750, 0, 750, 1100),
                    5 => null,
                    _ => new(0, 0, 1500, 1100)
                },
                Frame = new(-5000, 4000, 1500, 1500),
                Floating = i == 5,
                Recent = 20 - i
            }).ToArray()
        };
        PointF Center(RectangleF r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);
        using var panel = new WorkspaceHud();
        panel.Build(v, 0, false, 2, true);
        var first = panel.Row[0];
        var parts = panel.Parts(first).ToArray();
        check(panel.Presented && first.Live.Height == 38 && panel.Row[1].Live.Height < 26 && parts.Length == 3 &&
            parts[0].Tile.Right < parts[1].Tile.Left && parts[1].Tile.Bottom < parts[2].Tile.Top &&
            parts.All(p => p.Icon.Width > 0 && panel.Hit(Center(p.Icon)).app?.Slot == p.App?.Slot),
            "Layouts HUD uses saved splits instead of parked coordinates and hit-tests each icon");
        var stack = panel.Parts(panel.Row[1]).ToArray();
        check(stack.Length == 2 && stack[0].App?.Slot == 93 && stack[1].Icon.Width < stack[0].Icon.Width &&
            stack[1].Opacity < 1 && panel.Hit(Center(stack[1].Icon)).app?.Slot == 94,
            "fullscreen HUD shows the preferred app with smaller selectable background apps");
        check(panel.Parts(panel.Row[2]).Single() is { Tile.IsEmpty: true, App.Slot: 95 },
            "floating-only workspaces show app icons without a fabricated split");
        using (var dark = panel.ImageAt()) dark.Save(Path.Combine(root, "layouts-dark.png"));
        panel.Build(v, 0, true, 2, true);
        using (var light = panel.ImageAt()) light.Save(Path.Combine(root, "layouts-light.png"));
        var duplicate = v with { Windows = v.Windows.Select(w => w.Slot == 92 ? w with { App = v.Windows[0].App } : w).ToArray() };
        panel.Build(duplicate, 0, true, 1, true);
        check(panel.Row[0].Apps.Length == 2 && panel.Parts(panel.Row[0]).All(p => panel.Hit(Center(p.Icon)).app?.Slot == p.App?.Slot),
            "two tiles of the same app have distinct click targets");
        var shuffled = v with { Config = v.Config with { Style = "icons" }, Windows = v.Windows.Select(w => w with { PreviewIndex = 100 - (int)w.Slot }).ToArray() };
        panel.Build(shuffled, 0, true, 1, true);
        check(panel.Row[0].Apps.Select(w => w.Slot).SequenceEqual([92u, 91u, 90u]) &&
            WorkspaceHud.Behind(panel.Row[1], v.Windows[4], true) && !WorkspaceHud.Behind(panel.Row[1], v.Windows[3], true),
            "icon groups follow layout order and dim only background apps of an active stack");
        var overflow = Enumerable.Range(1, 14).Select(i => v.Windows[0] with { Slot = (uint)i, App = i + ".exe" }).ToArray();
        var shown = PreviewLayout.Apps(overflow, overflow[^1]);
        check(shown.Length == 12 && shown[^1].Slot == 14, "front app remains visible past the 12-icon cap");
        using (var desk = new DeskOverlay(() => false, (_, _) => { }))
        {
            desk.OpenMenu(v);
            var tiles = desk.State!.Canvas!.Nodes.Where(n => n.Kind == "tile" && n.Desk == "1").OrderBy(n => n.Slot).ToArray();
            check(tiles.Length == 3 && tiles[0].Rect[0] < tiles[1].Rect[0] && tiles[1].Rect[1] < tiles[2].Rect[1],
                "desk switcher and HUD share the normalized parked layout");
            desk.Cancel();
        }
        var portrait = v.Screens[0] with { Name = "portrait", Bounds = new(-900, 0, 900, 1500), Area = new(-900, 0, 900, 1440) };
        var extra = new Desk("7@portrait", "7", 1, []);
        var multi = v with
        {
            Screens = [v.Screens[0], portrait],
            Active = ["1", extra.Key],
            Desks = [.. v.Desks, extra],
            Current = extra,
            Config = v.Config with { PerDisplay = true }
        };
        var plans = TrayStatus.Plan(multi, false);
        check(plans.Length == 2 && plans[0] is { Name: "7", Portrait: true } && plans[1] is { Name: "1", Tiles.Length: 3 },
            "full tray plans one layout and workspace label per display in physical order");
        var compact = multi with { Config = multi.Config with { Menu = "compact" } };
        check(TrayStatus.Plan(compact, false).Single() is { Name: "7", Display: 2 }, "compact tray follows the focused display");
        var off = v with { Config = v.Config with { Menu = "off" } };
        check(TrayStatus.Plan(off, false).Length == 0 && TrayStatus.Plan(off, true).Length == 1 &&
            TrayStatus.Plan(off with { Paused = true }, false).Single().Paused, "tray off hides routine icons but retains recovery access");
        panel.Build(multi, 1, false, 1, true);
        check(panel.Row.Single().Live.Height > panel.Row.Single().Live.Width && panel.Parts(panel.Row.Single()).Single().App == null,
            "empty portrait HUD uses a tall thumbnail with a center dot");
        using (var menu = new ContextMenuStrip())
        {
            TrayDesks.Add(menu, multi, _ => { });
            var rows = menu.Items.OfType<TrayDesks.Entry>();
            check(string.IsNullOrEmpty(rows.First(r => r.Desk.Key == "1").ShortcutKeyDisplayString) &&
                rows.Single(r => r.Desk.Key == extra.Key).ShortcutKeyDisplayString == "Ctrl+Alt+7",
                "per-display tray shortcut hints appear only on the focused display");
        }
        ViewWindow? picked = null; bool right = false;
        using var narrow = new WorkspaceHud((_, w, r) => { picked = w; right = r; });
        var slim = shuffled with { Screens = [shuffled.Screens[0] with { Area = new Box(0, 0, 196, 520) }], Active = ["5"] };
        narrow.Build(slim, 0, false, 1, true);
        var end = narrow.Row.Last();
        narrow.Choose(new(end.IconX + 4 - narrow.ScrollOffset, 22), false);
        check(narrow.ScrollOffset > 0 && picked?.Slot == 96 && !right, "overflow scroll keeps the last app and its click target aligned");
        narrow.Choose(new(end.Bounds.X + 6 - narrow.ScrollOffset, 22), true);
        check(right && picked?.Slot == 96, "a right-click on a single-app workspace number opens that app's rules");
        narrow.Build(slim with { Active = ["1"] }, 0, false, 1, true);
        narrow.Choose(new(narrow.Row[0].Bounds.X + 6, 22), true);
        check(narrow.ScrollOffset == 0 && picked == null, "returning to the first group clears scrolling and never guesses a multi-app rule target");
        var split = plans[1];
        TrayStatus.Glyph[] cases = [split, split with { Name = "2", Full = true }, plans[0], split with { Name = "10" }, split with { Name = "A" }, split with { Paused = true }];
        using var sheet = new Bitmap(420, 192);
        using var graph = Graphics.FromImage(sheet);
        var valid = true;
        for (int row = 0; row < 2; row++)
        {
            var ink = row == 0 ? Color.FromArgb(27, 27, 29) : Color.FromArgb(248, 248, 250);
            using var bg = new SolidBrush(row == 0 ? Color.WhiteSmoke : Color.FromArgb(32, 32, 34));
            graph.FillRectangle(bg, 0, row * 96, 420, 96);
            for (int j = 0; j < cases.Length; j++) foreach (int size in new[] { 16, 20, 24, 32, 48, 64 })
            {
                using var bmp = TrayStatus.Paint(cases[j], size, ink);
                using var native = TrayStatus.NativeIcon(bmp);
                using var pixels = native.ToBitmap();
                valid &= pixels.Width == size && pixels.GetPixel(0, 0).A == 0 && Enumerable.Range(0, size).Any(x => pixels.GetPixel(x, size / 2).A > 125);
                if (size is 16 or 48) graph.DrawImageUnscaled(pixels, j * 70 + (70 - size) / 2, row * 96 + (size == 16 ? 11 : 36));
            }
        }
        sheet.Save(Path.Combine(root, "tray-icons.png"));
        check(valid, "native tray icon conversion preserves transparency, strokes and 16 through 64 pixel DPI sizes");
    }
}
