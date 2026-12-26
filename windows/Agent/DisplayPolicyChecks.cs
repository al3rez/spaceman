namespace Spaceman;

static partial class Verification
{
    static void VerifyNotice(string root, View demo, Action<bool, string> check)
    {
        var v = demo with
        {
            Config = demo.Config with { Hud = false, Position = "bottom" },
            Paused = true,
            Notice = new(true, 3500)
        };
        using var hud = new DisplayNoticeHud();
        var previous = Native.GetForegroundWindow();
        check(hud.UpdateNotice(v, 1000, true, 2) && hud.Visible && hud.Presented && hud.IsLight &&
            !hud.Over(hud.SurfaceBounds.Center) && previous == Native.GetForegroundWindow(),
            "automatic pause notice ignores clicks and leaves focus alone even with the regular HUD disabled");
        int bottom = hud.PointToScreen(Point.Empty).Y;
        check(bottom == v.Screens[0].Area.Rect.Bottom - 256 && hud.SurfaceBounds.Y == bottom, "the reported bottom notification frame matches its scaled screen position");
        using (var image = hud.ImageAt()) image.Save(Path.Combine(root, "display-paused.png"));
        check(hud.UpdateNotice(v, 3499, true, 2) && !hud.UpdateNotice(v, 3500, true, 2),
            "a display notice expires after 2500 ms without a pointer hold");
        v = v with { Config = v.Config with { Position = "top" }, Paused = false, Notice = new(false, 6000) };
        check(hud.UpdateNotice(v, 3700, false, 2) && hud.Visible && hud.Presented && !hud.IsLight,
            "resume notice switches to the dark appearance");
        int top = hud.PointToScreen(Point.Empty).Y;
        check(top == v.Screens[0].Area.Y + 72 && top < bottom && hud.SurfaceBounds.Y == top, "the resume notice reports its new top position immediately");
        using (var image = hud.ImageAt()) image.Save(Path.Combine(root, "display-resumed.png"));
        check(!hud.UpdateNotice(v with { Paused = true }, 4000, false, 2), "a user pause supersedes a pending resume notice");
    }

    static void VerifyDisplayPolicy(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        check(Native.ClassifyConnections([6, 11, 13, 0x80000000, 5, 10])!.SequenceEqual([true, true, true, true, false, false]) &&
            Native.ClassifyConnections([]) == null && Native.ClassifyConnections([uint.MaxValue]) == null,
            "Windows internal panels are distinct from HDMI, DisplayPort and inconclusive path queries");
        var second = new Display("DOCK", new(1260, 30, 955, 642), new(1250, 0, 990, 720));
        Display[] attached = [main, second];
        bool[]? paths = [true, false];
        long now = Environment.TickCount64;
        var config = Store.Template.Replace("[settings]", "[settings]\npause_on_builtin_display = true")
            .Replace("per_display_workspaces = false", "per_display_workspaces = true");
        Manager Fixture(string name)
        {
            var profile = new Store(Path.Combine(root, name));
            Store.Atomic(profile.Config, config);
            var m = new Manager(profile)
            {
                Testing = true,
                Foreground = () => 0,
                FocusWindow = _ => true,
                Displays = () => attached,
                TestConnections = () => paths,
                Now = () => now,
                Enumerate = () => handles.ToList()
            };
            m.Start(); m.Tick(true);
            return m;
        }
        void Step(Manager m, int ms = 500) { now += ms; m.Tick(true); }

        var agent = Fixture("display-docked");
        var tile = agent.Windows[0];
        var other = agent.Active(1);
        agent.Command(["selected", tile.Slot.ToString(), "move", other.Key]);
        Step(agent);
        check(tile.Desk == other.Key && Native.Frame(tile.H).Near(second.Area), "a docked laptop tiles both display pools");
        var bounds = handles.Select(Native.Frame).ToArray();
        attached = [main]; paths = [true]; Step(agent);
        check(!agent.S.Paused && tile.Desk == other.Key && bounds.SequenceEqual(handles.Select(Native.Frame)),
            "one disconnected sample preserves the external display and all original positions");
        Step(agent, 499);
        check(!agent.S.Paused && tile.Desk == other.Key, "forced ticks cannot bypass the 500 ms disconnect check");
        attached = [main, second]; paths = [true, false]; Step(agent, 1);
        check(!agent.S.Paused && agent.Notice == null && tile.Desk == other.Key && bounds.SequenceEqual(handles.Select(Native.Frame)),
            "a short dock glitch causes no pause, toast or reordering");

        attached = [main]; paths = [true]; Step(agent); Step(agent);
        check(agent.S.Paused && agent.BuiltinPaused && agent.Notice == new DisplayNotice(true, now + 2500) && agent.Saved.Count == 0,
            "two consistent laptop-only readings restore windows and record an automatic pause");
        paths = null; Step(agent); paths = []; Step(agent);
        check(agent.BuiltinPaused && agent.S.Paused, "failed and empty display queries never resume a paused layout");
        paths = [true, false]; attached = [main, second]; Step(agent);
        check(!agent.S.Paused && !agent.BuiltinPaused && agent.Notice == new DisplayNotice(false, now + 2500) &&
            tile.Desk == other.Key && bounds.SequenceEqual(handles.Select(Native.Frame)),
            "reconnecting restores the independent external workspace and tile bounds");

        attached = [main]; paths = [true]; Step(agent); Step(agent);
        agent.Command(["resume"]); Step(agent); Step(agent);
        check(!agent.S.Paused && !agent.BuiltinPaused && agent.Notice == null, "manual resume on a laptop holds across stable display checks");
        paths = [false]; Step(agent); paths = [true]; Step(agent); Step(agent);
        check(agent.S.Paused && agent.BuiltinPaused, "an external-only connection clears the manual built-in override");
        agent.Command(["pause"]); paths = [false]; Step(agent);
        check(agent.S.Paused && !agent.BuiltinPaused, "reconnecting never overrides a deliberate pause");

        paths = [true];
        var startup = Fixture("display-start");
        check(startup.BuiltinPaused && startup.S.Paused && startup.Windows.Count == 0 && startup.Saved.Count == 0 && startup.Notice == null,
            "laptop-only startup begins paused without tiling, restoring or showing an unattended overlay");
        Store.Atomic(startup.Store.Config, Store.Template); Step(startup);
        check(startup.S.Paused && !startup.BuiltinPaused, "disabling the setting clears automatic status without silently starting tiling");

        paths = [true, false];
        var mirror = Fixture("display-mirror");
        Step(mirror); Step(mirror);
        check(!mirror.S.Paused && mirror.Screens.Length == 1, "a mirrored external output counts even with one Windows work area");
        paths = [true]; Step(mirror);
        using (var reader = File.OpenRead(mirror.Store.Recovery))
        {
            Step(mirror);
            paths = [false]; Step(mirror, 1250);
            check(mirror.S.Paused && mirror.BuiltinPaused && mirror.Saved.Count > 0,
                "a pending recovery write blocks automatic resume after display reconnect");
        }
        Step(mirror, 1100); Step(mirror);
        check(!mirror.S.Paused && !mirror.BuiltinPaused && mirror.Saved.Count > 0, "the external display resumes tiling only after recovery clears");
        mirror.Command(["pause"]);
    }
}
