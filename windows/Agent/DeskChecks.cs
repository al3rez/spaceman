namespace Spaceman;

static partial class Verification
{
    static void VerifyDeskOverlay(string root, View sample, View demo, Action<bool, string> check)
    {
        string[] command = []; ViewWindow? choice = null;
        bool light = false;
        using var stage = new DeskOverlay(() => light, (cmd, w) => { command = cmd; choice = w; });
        var v = sample with { Focus = 5 };
        stage.Begin(v, false, false);
        check(!stage.Visible && !stage.Running && choice?.Slot == 7 && command.SequenceEqual(["selected", "7", "focus-selected"]), "quick switch goes to the previous window without presenting a surface");
        stage.Begin(v, false, true);
        check(stage.Running && !stage.Visible, "held app switch starts armed");
        Thread.Sleep(140); stage.Input("tick");
        check(stage.State is { Open: true, Slot: 7 } && stage.Presented && stage.Visible, "upstream hold timeout opens the native app pill");
        stage.HandleKey(Keys.Tab);
        check(stage.State?.Slot == 8 && stage.State.Apps.Length == 2, "shared switcher steps across distinct apps in recent order");
        stage.HandleKey(Keys.Shift | Keys.Tab);
        stage.HandleKey(Keys.Oemtilde);
        check(stage.State?.Slot == 7, "backtick cycles windows of the selected app");
        stage.HandleKey(Keys.D);
        check(stage.State is { Local: true, Apps.Length: 1 }, "local filter limits the app row to this workspace");
        stage.HandleKey(Keys.D3);
        check(stage.State is { Desk: "3", Slot: 0, Tray: true, Local: false }, "empty workspace keyboard selection clears the current-only filter");
        stage.HandleKey(Keys.Enter);
        check(command.SequenceEqual(["switch-target", "3"]) && !stage.Running, "committing an empty workspace never selects an unrelated window");
        stage.OpenMenu(v);
        stage.HandleKey(Keys.D2); stage.HandleKey(Keys.M);
        check(command.SequenceEqual(["selected", "8", "bring"]) && choice?.Slot == 8, "bring addresses the selected logical slot");
        stage.OpenMenu(v);
        stage.HandleKey(Keys.F);
        check(stage.Running && command.SequenceEqual(["selected", "7", "place-float", "1"]), "floating a tile leaves the switcher open");
        var changed = v with { Windows = v.Windows.Reverse().Select(x => x.Slot == 7 ? x with { Floating = true } : x).ToArray() };
        stage.Sync(changed);
        check(stage.State?.Slot == 7 && stage.State.Canvas!.Nodes.Any(n => n.Kind == "orb" && n.Slot == 7), "float refresh follows the same selection into its orb");
        stage.Input("drop", hit: stage.State!.Canvas!.Nodes.Single(n => n.Kind == "orb"), to: "2", floating: false);
        check(command.SequenceEqual(["selected", "7", "place-tile", "2"]), "orb drop onto a desk requests tiling at the destination");
        stage.Sync(v with { Windows = v.Windows.Where(x => x.Slot != 7).ToArray() });
        check(stage.State?.Slot != 7, "closing a window during a session retires its selection");
        stage.HandleKey(Keys.Escape);
        check(!stage.Visible && !stage.Running, "escape closes the layered switcher");
        var deskWindows = demo.Windows.Select((w, i) => w with
        {
            App = new[] { "Notepad.exe", "Explorer.exe", "Calculator.exe", "Windows.exe", "Task Manager.exe", "Remote Desktop.exe", "Character Map.exe" }[i],
            Desk = new[] { "1", "1", "1", "2", "2", "3", "3" }[i],
            Floating = i == 6,
            Recent = 10 - i,
            Frame = i switch
            {
                0 => new(30, 30, 575, 690),
                1 => new(605, 30, 575, 345),
                2 => new(605, 375, 575, 345),
                _ => new(30, 30, 1150, 690)
            }
        }).ToArray();
        var fixture = demo with { Windows = deskWindows, Desks = demo.Desks.Take(4).ToArray(), Focus = 90, Full = ["2"] };
        stage.OpenMenu(fixture);
        stage.LayoutStage(1, true);
        check(stage.State!.Canvas!.Nodes.Count(n => n.Kind == "hero") == 1 && stage.State.Canvas.Nodes.Count(n => n.Kind == "orb") == 1 && stage.State.Canvas.Nodes.Count(n => n.Kind == "desk") == 4, "upstream geometry renders tiled, fullscreen, floating and empty workspaces");
        using (var bmp = stage.ImageAt()) bmp.Save(Path.Combine(root, "switcher-dark.png"));
        light = true; stage.Sync(fixture); stage.LayoutStage(1, true);
        using (var bmp = stage.ImageAt()) bmp.Save(Path.Combine(root, "switcher-light.png"));
        check(stage.IsLight && stage.Presented, "the open switcher follows theme changes");
        stage.Input("click", hit: stage.State.Canvas.Nodes.Single(n => n.Slot == 96));
        check(choice?.Slot == 96 && !stage.Running, "orb click commits the exact window");
        stage.Begin(v, false, true); stage.Input("press");
        check(stage.State is { Open: true, Slot: 8 }, "second key press opens immediately and advances");
        stage.Input("tick", heldNow: false);
        check(!stage.Running && choice?.Slot == 8, "modifier release commits once");
    }
    static void VerifySwitcherActions(string root, List<nint> handles, Display screen, Action<bool, string> check)
    {
        var m = new Manager(new Store(Path.Combine(root, "desk-action"))) { Testing = true, Displays = () => [screen], Enumerate = () => handles.ToList(), Foreground = () => 0 };
        m.Start(); m.Tick(true);
        var w = m.Windows[0];
        var item = new ViewWindow(w.Slot, w.Pid, w.App, w.Desk, w.Frame, false, false, false, true, w.Recent, w.Handle);
        string[] cmd = ["selected", w.Slot.ToString(), "place-float", "2"];
        try { m.SwitcherAction(cmd, item with { Handle = w.Handle + 1 }); throw new Exception("Wrong window accepted"); }
        catch (ArgumentException) { check(!w.Floating && w.Desk == "1", "stale switcher handles cannot move a replacement window"); }
        m.SwitcherAction(cmd, item);
        check(w.Floating && w.Desk == "2" && Native.Away(w.H, m.Screens), "placing a float on an inactive workspace preserves the current desk");
        m.SwitcherAction(["selected", w.Slot.ToString(), "place-tile", "1"], item);
        check(!w.Floating && w.Desk == "1" && !Native.Away(w.H, m.Screens), "placing a float back in a desk restores a tile");
        try { m.Command(["selected", w.Slot.ToString(), "close-app"]); throw new Exception("IPC app close unexpectedly allowed"); }
        catch (ArgumentException) { check(handles.All(Native.IsWindow), "CLI cannot trigger switcher-only app closure"); }
        m.Command(["pause"]);
    }
}
