namespace Spaceman;

record SettingsRule(int Index, string? App, string? Exact, string? Filter, string Kind, string? Home, bool All);

sealed partial class SettingsWindow
{
    bool editing;
    ComboBox Options(string id, IEnumerable<string> values, string? initial = null, bool editable = false)
    {
        var c = new ComboBox
        {
            Name = id,
            AccessibleName = id,
            DropDownStyle = editable ? ComboBoxStyle.DropDown : ComboBoxStyle.DropDownList,
            Width = 190,
            BackColor = panel,
            ForeColor = ink,
            FlatStyle = FlatStyle.Flat,
            DropDownWidth = 260
        };
        c.Items.AddRange(values.ToArray());
        if (initial != null) c.Text = initial;
        return c;
    }
    string[] Applications() => view.Windows.Select(w => w.App).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
    FlowLayoutPanel Line(int height = 43) => new() { Width = 548, Height = height, WrapContents = false, BackColor = panel, Padding = new(5, 1, 0, 0) };
    void Bar(params Control[] controls)
    {
        var line = Line(); line.Controls.AddRange(controls); body.Controls.Add(line);
    }
    Button Primary(string label, Action click, int width = 135)
    {
        var b = Button(label, click, width); b.ForeColor = accent; b.BackColor = selected; return b;
    }
    void Header(string title)
    {
        editing = true; body.SuspendLayout();
        while (body.Controls.Count > 0) body.Controls[0].Dispose();
        body.Controls.Add(Caption(title, 540, 55, true));
    }
    void Footer(Func<object> change, Action? after = null, Func<object>? remove = null)
    {
        var message = Caption("", 537, 60); message.ForeColor = danger;
        void Submit(Func<object> request)
        {
            try
            {
                var update = request();
                store.BeginEdit();
                Core.Call<bool>(update); after?.Invoke(); SelectPage(page);
            }
            catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or UnauthorizedAccessException)
            { message.Text = e.Message; body.ScrollControlIntoView(message); }
        }
        var row = Line();
        row.Controls.Add(Primary("Save", () => Submit(change)));
        row.Controls.Add(Button("Cancel", () => SelectPage(page), 115));
        if (remove != null)
        {
            var delete = Button("Remove rule", () => { }, 175);
            delete.ForeColor = danger;
            delete.Click += (_, _) =>
            {
                if (delete.Text == "Remove rule") delete.Text = "Confirm removal";
                else Submit(remove);
            };
            row.Controls.Add(delete);
        }
        body.Controls.Add(row); body.Controls.Add(message);
        body.ResumeLayout(); body.AutoScrollPosition = Point.Empty;
    }
    void Card(string label, string detail, Action edit, string? destination = null, bool active = false)
    {
        var line = Line(63);
        var info = new Panel { Width = destination == null ? 421 : 329, Height = 54 };
        var title = Caption(label, info.Width, 26); title.ForeColor = active ? accent : ink;
        var sub = Caption(detail, info.Width, 24); sub.Top = 26;
        foreach (var l in new[] { title, sub })
        {
            l.UseMnemonic = false; l.AutoEllipsis = true; l.Cursor = Cursors.Hand;
            l.Click += (_, _) => edit(); info.Controls.Add(l);
        }
        line.Controls.Add(info);
        if (destination != null)
        {
            var go = Button(active ? "Current" : "Switch", () => post(["switch", destination]), 90);
            go.Margin = new(3, 12, 3, 3); go.ForeColor = active ? accent : ink; go.Enabled = !active && !offline;
            line.Controls.Add(go);
        }
        var open = Primary("Edit", edit, 88); open.Margin = new(3, 12, 3, 3);
        open.AccessibleName = "Edit " + label; line.Controls.Add(open);
        body.Controls.Add(line);
    }

    void WorkspaceList(string source, Preferences config)
    {
        Toggle("Separate 1–10 per display", "per_display_workspaces", config.PerDisplay);
        var unused = Enumerable.Range('A', 26).Select(x => ((char)x).ToString()).Except(config.Desks.Select(d => d.Name)).ToArray();
        if (unused.Length > 0)
            Row("Named workspaces", Primary("Add workspace", () => EditDesk(source, null, unused), 183));
        var rows = config.Desks.SelectMany(spec => view.Desks.Where(d => d.Name == spec.Name).DefaultIfEmpty()
            .Select(d => (spec, desk: d))).GroupBy(x => x.desk?.Display ?? -1).OrderBy(x => x.Key < 0 ? int.MaxValue : x.Key);
        foreach (var group in rows)
        {
            TextLine(group.Key < 0 ? "Waiting for reload" : "Display " + (group.Key + 1) + "    ·    " +
                view.Screens[group.Key].Area.Width + " × " + view.Screens[group.Key].Area.Height, 29);
            foreach (var (spec, d) in group)
            {
                string[] apps = view.Windows.Where(w => w.Desk == d?.Key && !w.Scratch).Select(w => Path.GetFileNameWithoutExtension(w.App)!).Distinct().ToArray();
                var title = spec.Name + "     " + (apps.Length > 0 ? string.Join(", ", apps) : "Empty");
                bool moved = view.Moved?.Contains(spec.Name) == true;
                var detail = config.PerDisplay && int.TryParse(spec.Name, out _) ? "All displays" : DisplayLabel(spec.Monitor);
                if (moved) detail = "Moved manually";
                detail += spec.Launch.Length == 0 ? "    ·    No launch apps" : "    ·    Open " + string.Join(", ", spec.Launch.Select(Path.GetFileNameWithoutExtension));
                Card(title, detail, () => EditDesk(source, spec, unused), d?.Key, view.Current.Key == d?.Key);
            }
        }
    }
    string DisplayLabel(string name)
    {
        if (name == "main") return "Primary";
        if (name == "secondary") return view.Screens.Length > 1 ? "Secondary" : "Secondary (offline)";
        int i = Array.FindIndex(view.Screens, s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
            || s.Name.EndsWith("\\" + name, StringComparison.OrdinalIgnoreCase));
        return i < 0 ? name + " (offline)" : $"Display {i + 1}  ·  {name}";
    }
    void EditDesk(string source, DeskSpec? spec, string[] unused)
    {
        Header(spec == null ? "New workspace" : "Workspace " + spec.Name);
        var name = spec?.Name ?? unused[0];
        var letters = spec == null ? Options("Workspace", unused, name) : null;
        if (letters != null) Row("Letter", letters);
        string saved = spec?.Monitor ?? "main";
        var choices = new[] { "main", "secondary" }.Concat(view.Screens.Select(s => s.Name)).Append(saved).Distinct().ToArray();
        var displays = Options("Display", choices.Select(DisplayLabel));
        displays.SelectedIndex = Array.IndexOf(choices, saved);
        bool separate = Core.Parse(source).PerDisplay && int.TryParse(name, out _);
        if (separate) TextLine("Every display has this workspace. Launch apps are shared.");
        else Row("Preferred display", displays);
        var reset = new CheckBox { Text = "Use the preferred display now", Width = 490, Height = 31, ForeColor = accent };
        if (!separate && view.Moved?.Contains(name) == true) body.Controls.Add(reset);
        TextLine("Open these apps when switching here if they are closed. Choose a running app or enter a registered executable name.", 58);
        var list = new ListBox
        {
            Width = 544,
            Height = 102,
            Name = "Launch order",
            AccessibleName = "Launch order",
            IntegralHeight = false,
            BackColor = panel,
            ForeColor = ink,
            BorderStyle = BorderStyle.None
        };
        list.Items.AddRange(spec?.Launch ?? []); body.Controls.Add(list);
        var input = Options("Executable", Applications(), editable: true); input.Width = 346;
        input.Text = "";
        void Add()
        {
            string app = input.Text.Trim();
            if (app.Length == 0) return;
            int index = list.FindStringExact(app);
            list.SelectedIndex = index >= 0 ? index : list.Items.Add(app);
            input.Text = "";
        }
        void MoveApp(int step)
        {
            int i = list.SelectedIndex;
            if (i < 0 || i + step < 0 || i + step >= list.Items.Count) return;
            var app = list.Items[i]; list.Items.RemoveAt(i);
            if (step != 0) { list.Items.Insert(i + step, app); list.SelectedIndex = i + step; }
            else if (list.Items.Count > 0) list.SelectedIndex = Math.Min(i, list.Items.Count - 1);
        }
        Bar(input, Button("Add app", Add));
        Bar(Button("Move up", () => MoveApp(-1)), Button("Move down", () => MoveApp(1)), Button("Remove", () => MoveApp(0)));
        Footer(() =>
        {
            Add();
            return new { op = "edit-desk", source, workspace = spec?.Name ?? letters!.Text, monitor = choices[displays.SelectedIndex], launch = list.Items.Cast<string>().ToArray() };
        }, () => { if (reset.Checked) post(["use-saved-display", name]); });
    }

    void RuleList(string source)
    {
        var rules = Core.Call<SettingsRule[]>(new { op = "settings-rules", source });
        Row("Application rules", Primary("Add rule", () => EditRule(source, null), 183), "rules");
        TextLine("The first matching rule wins. New title conditions go before the general rule for the same app.", 54);
        if (rules.Length == 0) TextLine("No rules yet. Choose Add rule to set how an app’s windows open.", 58);
        foreach (var r in rules)
        {
            var action = r.Kind == "route" ? "Workspace " + r.Home : char.ToUpper(r.Kind[0]) + r.Kind[1..];
            var filter = new List<string>();
            if (r.Exact != null) filter.Add("Title is “" + r.Exact + "”");
            if (r.Filter != null) filter.Add("Title contains “" + r.Filter + "”");
            string detail = filter.Count > 0 ? string.Join("  ·  ", filter) : r.Kind == "route" && !r.All ? "First window" : "All windows";
            Card((r.App ?? "Any application") + "     →     " + action, detail, () => EditRule(source, r));
        }
    }

    void EditRule(string source, SettingsRule? rule)
    {
        Header(rule == null ? "New rule" : "Edit rule");
        var app = Options("Application", Applications(), rule?.App, true);
        if (rule == null) Row("Application", app);
        else TextLine(rule.App ?? "Any application");
        var filter = new TextBox { Name = "Title filter", AccessibleName = "Title contains", Width = 190, Text = rule?.Filter ?? "", BackColor = panel, ForeColor = ink };
        if (rule?.Exact == null) Row("Title contains (optional)", filter);
        else TextLine("Exact title    ·    " + rule.Exact + "    ·    Edit text in Config", 60);
        var actions = new[] { "float", "pin", "tile", "ignore", "route" };
        var kind = Options("Action", ["Float", "Pin", "Tile", "Ignore", "Send to workspace"]);
        kind.SelectedIndex = Array.IndexOf(actions, rule?.Kind ?? "float"); Row("Action", kind);
        var home = Options("Destination", Enumerable.Range(1, 10).Select(n => n.ToString()).Concat(Enumerable.Range('A', 26).Select(n => ((char)n).ToString())), rule?.Home ?? "1");
        Row("Workspace", home);
        var all = new CheckBox { Text = "All windows", Checked = rule?.All ?? true, Width = 185, Height = 32, ForeColor = accent };
        Row("Send to this workspace", all);
        void UpdateFields()
        {
            bool route = kind.SelectedIndex == 4;
            home.Parent!.Visible = route; all.Parent!.Visible = route && filter.Text.Length == 0 && rule?.Exact == null;
        }
        kind.SelectedIndexChanged += (_, _) => UpdateFields(); filter.TextChanged += (_, _) => UpdateFields(); UpdateFields();
        TextLine("Use an executable name such as chrome.exe. “Title contains” ignores case. A matching app and title condition updates the existing rule.", 64);
        Footer(() => new
        {
            op = "edit-rule",
            source,
            index = rule?.Index,
            app = app.Text.Trim(),
            filter = filter.Text,
            action = actions[kind.SelectedIndex],
            workspace = home.Text,
            all = all.Checked
        },
            remove: rule == null ? null : () => new { op = "edit-rule", source, index = rule.Index, action = "clear" });
    }
}
