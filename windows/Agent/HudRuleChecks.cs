namespace Spaceman;

static partial class Verification
{
    static void VerifyParkedRules(string root, nint h, Display display, Action<bool, string> check)
    {
        var store = new Store(Path.Combine(root, "parked-rules"));
        var m = new Manager(store) { Testing = true, Enumerate = () => [h], Displays = () => [display], Foreground = () => 0 };
        m.Start(); m.Tick(true);
        var frame = Native.Frame(h);
        var w = m.Windows.Single();
        m.Command(["switch", "2"]); m.Tick(true);
        string Rule(string kind) => Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='" + kind + "'\n";
        Store.Atomic(store.Config, Rule("pin")); m.Tick(true);
        check(m.Current.Key == "2" && w.Pinned && w.Floating && !Native.Away(h, m.Screens) && w.Frame.Width < frame.Width,
            "app-wide Pin on a parked window immediately reveals it without a workspace jump");
        Store.Atomic(store.Config, Rule("float")); m.Tick(true);
        check(w.Desk == "2" && !w.Pinned && w.Floating && m.Visible(w) && !Native.Away(h, m.Screens),
            "Unpin keeps the floating window on the active workspace");
        Store.Atomic(store.Config, Store.Template); m.Tick(true);
        check(!w.Pinned && !w.Floating && Native.Frame(h).Near(display.Area), "removing a float rule returns the window to its normal tile");
        m.Command(["switch", "1"]); m.Tick(true);
        Store.Atomic(store.Config, Rule("route") + "workspace=1\nwindows='all'\n"); m.Tick(true);
        check(w.Desk == "1" && m.Visible(w) && Native.Frame(h).Near(display.Area),
            "routing from an inactive workspace uses its logical display and keeps parked coordinates out of the layout");
        m.Command(["pause"]);
    }
    static void VerifyRuleMenu(View demo, Action<bool, string> check)
    {
        var app = demo.Windows[0];
        var config = Store.Template + "\n[[rules]]\nbundle_id='" + app.App + "'\naction='route'\nworkspace=3\nwindows='all'\n";
        using var popup = new ContextMenuStrip();
        string picked = "";
        HudRules.Populate(popup, config, demo.Current, app, s => picked = s);
        var rows = popup.Items.OfType<ToolStripMenuItem>().ToArray();
        rows.Last().PerformClick();
        check(rows.Length == 4 && rows[2].Text!.EndsWith("workspace 1") && rows[3].Checked && rows[3].Text!.EndsWith("workspace 3") && picked == "clear",
            "HUD menu exposes a checked existing route even when clicked from another workspace");
        var home = HudRules.Choices("sample.exe", "3", new("route", "3"), false);
        var builtin = HudRules.Choices("calc.exe", "3", new(null, null), true);
        check(home.Length == 3 && home[2] is { Checked: true, Action: "clear" } && builtin[0].Action == "tile" &&
            HudRules.Choices("calc.exe", "3", new("tile", null), true)[0].Action == "clear",
            "route toggles and built-in float exceptions use the least restrictive rule");
    }
}
