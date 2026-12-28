namespace Spaceman;

record HudRule(string? Kind, string? Home);
record HudChoice(string Text, string Action, bool Checked = false);

static class HudRules
{
    internal static HudChoice[] Choices(string app, string desk, HudRule rule, bool defaultFloat)
    {
        string name = Path.GetFileNameWithoutExtension(app).Replace("&", "&&");
        bool floating = rule.Kind switch { "pin" or "float" => true, "tile" or "ignore" => false, _ => defaultFloat };
        string floatAction = defaultFloat ? "clear" : "float";
        string tileAction = defaultFloat ? "tile" : "clear";
        var options = new List<HudChoice>{
            floating?new($"Tile {name}",tileAction):new($"Float {name}",floatAction),
            rule.Kind=="pin"?new($"Unpin {name}",floatAction):new($"Pin {name} on all workspaces","pin")
        };
        bool here = rule.Home == desk;
        options.Add(new($"Always open {name} on workspace {desk}", here ? "clear" : "route", here));
        if (!here && rule.Home != null) options.Add(new($"Always open {name} on workspace {rule.Home}", "clear", true));
        return options.ToArray();
    }
    internal static void Populate(ContextMenuStrip menu, string source, Desk desk, ViewWindow window, Action<string> save)
    {
        var rule = Core.Call<HudRule>(new { op = "hud-rule", source, app = window.App, action = "inspect" });
        var options = Choices(window.App, desk.Name, rule, window.DefaultFloat);
        for (int i = 0; i < options.Length; i++)
        {
            if (i == 2) menu.Items.Add(new ToolStripSeparator());
            var choice = options[i];
            menu.Items.Add(new ToolStripMenuItem(choice.Text, null, (_, _) => save(choice.Action)) { Checked = choice.Checked });
        }
    }
}
