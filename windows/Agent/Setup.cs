namespace Spaceman;

record SetupRow(uint Slot, int Pid, string App, string Target, string Lock);
record SetupPlan(Guid Token, bool Paused, bool First, Desk[] Desks, SetupRow[] Rows, Dictionary<string, string> Keys);
record SetupTarget(int Display, string Name);

partial class Manager
{
    string? backup;
    (SetupPlan Plan, string Source, Display[] Screens, string Identity)? proposal;
    static string Constraint(Window w)
    {
        if (w.Pinned) return "Pinned";
        if (w.Route != null || w.RuleKind is not (null or "default")) return "Rule";
        if (!Native.Resizable(w.H)) return "Fixed";
        return "";
    }
    Window[] Inventory() => Windows.Where(w => !w.Suspended && !w.Minimized && !w.Scratch)
        .OrderBy(w => w.Slot).ToArray();
    string IdentityOf(Window[] open) => Core.Encode(open.Select(w => new
    {
        w.Slot,
        w.Handle,
        w.Birth,
        w.Pid,
        w.HostedPid,
        w.App,
        w.Desk,
        w.Floating,
        w.Pinned,
        w.RuleKind,
        w.Route,
        locked = Constraint(w)
    }));
    internal Dictionary<string, string[]> Suggest()
    {
        var lanes = Screens.Take(2).Select((d, i) => new { width = d.Area.Width, workspaces = Desks.Where(x => x.Display == i).Select(x => x.Name) });
        var apps = Inventory().Where(w => Constraint(w) == "").Select(w => new
        {
            app = w.App,
            width = w.Frame.Width,
            height = w.Frame.Height,
            resizable = w.App is not ("calculator.exe" or "calculatorapp.exe" or "stickynotes.exe")
        });
        var planned = Core.Call<Dictionary<string, SetupTarget[]>>(new { op = "plan", lanes, windows = apps });
        return planned.ToDictionary(p => p.Key, p => p.Value.Select(t => t.Name == "float" ? "float" :
            Desks.Single(d => d.Display == t.Display && d.Name == t.Name).Key).ToArray());
    }
    void ReadForSetup()
    {
        if (sessionUnreadable || WaitingRecovery) throw new ArgumentException(Warning);
        if (Dragging) throw new ArgumentException("Finish dragging the window first.");
        if (S.Paused && Saved.Count > 0) throw new ArgumentException("Restore parked windows before starting setup.");
        var config = Store.ReadConfig() ?? throw new ArgumentException("The config is busy. Try again.");
        if (config != Source || !hasConfig) throw new ArgumentException("Wait for a valid configuration, then refresh.");
        var screens = Displays();
        if (!Screens.SequenceEqual(screens)) Map(screens);
        Observe();
    }
    internal SetupPlan PreviewSetup()
    {
        ReadForSetup();
        var open = Inventory();
        var suggested = Suggest();
        Dictionary<string, int> next = [];
        var rows = open.Select(w =>
        {
            string reason = Constraint(w), dest = w.Floating ? "float" : w.Desk;
            if (reason == "" && suggested.TryGetValue(w.App, out var choices) && choices.Length > 0)
            {
                int i = next.GetValueOrDefault(w.App); next[w.App] = i + 1;
                dest = choices[Math.Min(i, choices.Length - 1)];
            }
            return new SetupRow(w.Slot, w.HostedPid == 0 ? w.Pid : w.HostedPid, w.App, dest, reason);
        }).ToArray();
        var plan = new SetupPlan(Guid.NewGuid(), S.Paused, S.SetupPending, Desks.ToArray(), rows, new(Config.Keys));
        proposal = (plan, Source, Screens, IdentityOf(open));
        return plan;
    }
    internal string AcceptSetup(Guid token, Dictionary<uint, string> selection, bool skip = false)
    {
        ReadForSetup();
        var open = Inventory();
        if (proposal is not { } state || token != state.Plan.Token || state.Source != Source ||
            state.Plan.Paused != S.Paused || !state.Screens.SequenceEqual(Screens) ||
            !state.Plan.Desks.Select(d => (d.Key, d.Display)).SequenceEqual(Desks.Select(d => (d.Key, d.Display))) ||
            state.Identity != IdentityOf(open) || open.Any(w => !Native.Same(w.H, w.Pid, w.Birth)))
            throw new ArgumentException("Open windows or settings changed. Refresh the preview.");
        var editable = state.Plan.Rows.Where(row => row.Lock == "").ToArray();
        if (!skip && (editable.Length != selection.Count || editable.Any(row =>
            !selection.TryGetValue(row.Slot, out var key) || key != "float" && !Desks.Any(d => d.Key == key))))
            throw new ArgumentException("The selection changed. Refresh the preview.");
        var before = Core.Encode(S);
        if (S.Paused)
        {
            ManualDisplayResume(); S.Paused = false; Map(Screens); RegisterBindings();
            if (S.Paused) throw new ArgumentException(ShortcutError == "" ? "Shortcuts unavailable. Open Settings." : ShortcutError);
        }
        proposal = null;
        if (!skip)
        {
            backup = before;
            foreach (var w in open)
            {
                if (!selection.TryGetValue(w.Slot, out var target)) continue;
                if (target == "float") { if (!w.Floating) Float(w); continue; }
                if (w.Floating) { w.FloatFrame = w.Frame; w.Floating = false; w.Target = null; }
                w.HeldTile = true; Move(w, DeskOf(target), false);
            }
            requested = Preferred(Current);
        }
        S.SetupPending = false;
        Apply(); Save(true); UI?.Invoke("hud");
        return Core.Encode(Status());
    }
    string Arrange()
    {
        var plan = PreviewSetup();
        return AcceptSetup(plan.Token, plan.Rows.Where(w => w.Lock == "").ToDictionary(w => w.Slot, w => w.Target));
    }
    void Undo()
    {
        if (backup == null) throw new ArgumentException("No arrangement to undo");
        var old = Core.Read<State>(backup);
        foreach (var w in Windows)
        {
            var prev = old.Windows.Find(x => x.Slot == w.Slot && x.App == w.App && x.Birth == w.Birth && x.Pid == w.Pid);
            if (prev == null || w.Scratch || w.RuleKind is not (null or "default") || w.Route != null) continue;
            w.HeldTile = prev.HeldTile; w.Desk = prev.Desk; w.Floating = prev.Floating; w.Pinned = prev.Pinned;
            w.FloatFrame = prev.FloatFrame; w.Target = w.Floating ? prev.FloatFrame : null;
            w.TileMemory = null; w.Pending = 0;
        }
        S.Decks = old.Decks; S.Current = old.Current; S.Active = old.Active; S.Previous = old.Previous;
        S.PreviousByDisplay = old.PreviousByDisplay; S.Monitors = old.Monitors; S.SetupPending = old.SetupPending;
        backup = null; proposal = null; Map(Screens);
        if (old.Paused) Pause(true, "undo");
        else requested = Preferred(Current);
    }
}
