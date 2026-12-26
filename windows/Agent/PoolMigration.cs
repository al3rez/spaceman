namespace Spaceman;

partial class Manager
{
    // A numbered workspace can change its key when displays disappear or
    // independent numbering is toggled. The saved tree belongs to its slots,
    // including when those slots are parked on another Windows desktop.
    void RemapPools(Dictionary<string, string> previous)
    {
        var enabled = Desks.ToDictionary(d => d.Key);
        string Remap(string key)
        {
            if (string.IsNullOrEmpty(key) || enabled.ContainsKey(key)) return key;
            var name = key.Split('@')[0];
            if (!int.TryParse(name, out _)) return key;
            if (enabled.ContainsKey(name)) return name;
            var spec = Config.Desks.FirstOrDefault(d => d.Name == name);
            if (spec == null) return key;
            // On a cold start there is no prior display list. A saved manual
            // assignment still takes precedence over the configured selector.
            var device = previous.GetValueOrDefault(key);
            if (device == null && name == key)
                device = S.Monitors.GetValueOrDefault(name, spec.Monitor);
            var index = device == "secondary" ? 1 : Array.FindIndex(Screens, s =>
                s.Name == device || device != null && s.Name.EndsWith("\\" + device, StringComparison.OrdinalIgnoreCase));
            return Desks.FirstOrDefault(d => d.Display == index && d.Name == name)?.Key ?? Desks.First(d => d.Name == name).Key;
        }

        DesktopLayout Migrate(DesktopLayout layout, Window[] members)
        {
            var sources = members.Select(w => w.Desk).Concat(layout.Decks.Keys).Distinct()
                .Where(key => Remap(key) != key)
                .OrderByDescending(key => key.EndsWith("@" + Screens[0].Name, StringComparison.OrdinalIgnoreCase))
                .ThenBy(key => key, StringComparer.Ordinal).ToArray();
            foreach (var key in sources)
                TransferPool(layout.Decks, members, key, enabled[Remap(key)], false);
            foreach (var map in new[] { layout.Active, layout.PreviousByDisplay })
                foreach (var (device, key) in map.ToArray())
                    if (!string.IsNullOrEmpty(key)) map[device] = Remap(key);
            return layout with { Current = Remap(layout.Current), Previous = Remap(layout.Previous) };
        }
        var active = Migrate(new(S.Desktop, S.Current, S.Previous, S.Active, S.PreviousByDisplay, S.Decks),
            Windows.Where(w => w.Desktop == Guid.Empty || w.Desktop == S.Desktop).ToArray());
        S.Current = active.Current;
        S.Previous = active.Previous;
        for (int i = 0; i < S.OtherDesktops.Count; i++)
        {
            var other = S.OtherDesktops[i];
            S.OtherDesktops[i] = Migrate(other, Windows.Where(w => w.Desktop == other.Id).ToArray());
        }
        foreach (var (app, launch) in Launches.ToArray())
            Launches[app] = launch with { Key = Remap(launch.Key) };
        foreach (var (app, memory) in S.Recall.ToArray())
            S.Recall[app] = memory with { Desk = Remap(memory.Desk) };
        Placement MapPlacement(Placement entry) => entry with { Desk = Remap(entry.Desk) };
        foreach (var (app, saved) in history.Apps.ToArray())
        {
            if (!saved.Entries.Any(p => p.Desk != Remap(p.Desk))) continue;
            history.Apps[app] = saved with { Entries = saved.Entries.Select(MapPlacement).ToArray() };
            memoryDirty = true;
        }
        foreach (var claim in recalls.Values)
            for (int i = 0; i < claim.Available.Count; i++) claim.Available[i] = MapPlacement(claim.Available[i]);
    }

    void TransferPool(Dictionary<string, Deck> decks, Window[] members, string source, Desk destination, bool deliberate)
    {
        string target = destination.Key;
        var moving = members.Where(w => w.Desk == source).ToArray();
        var incoming = moving.Where(w => !w.Floating && !w.Scratch).ToArray();
        var existing = members.Where(w => w.Desk == target && !w.Floating && !w.Scratch).ToArray();
        var from = decks.GetValueOrDefault(source) ?? new Deck();
        if (incoming.Length > 0 && existing.Length == 0)
        {
            decks[target] = from;
            from.Stage = null;
            from.LaunchCards.Clear();
        }
        else if (incoming.Length > 0)
        {
            // Reconcile in source split order before relabeling. Otherwise
            // native enumeration and per-app recall can reorder the new tiles.
            var into = decks.GetValueOrDefault(target) ?? new Deck();
            uint[] order = (from.BeforeSuspend ?? from.Tree) is { } tree
                ? Core.Call<uint[]>(new { op = "validate-tree", tree }) : [];
            var rank = order.Index().ToDictionary(x => x.Item, x => x.Index);
            var sorted = incoming.OrderBy(w => rank.GetValueOrDefault(w.Slot, int.MaxValue));
            var basis = new Deck { Tree = into.BeforeSuspend ?? into.Tree, Mode = into.Mode };
            var joined = ComputeLayout(destination, basis, [.. existing, .. sorted], [], "", null, null, null);
            into.Tree = joined.Tree;
            into.Mode = Config.Layout;
            into.Stage = into.BeforeSuspend = null;
            into.LaunchCards.Clear();
            into.Reserved = [];
            into.LastMembers = null;
            into.SleepingStack = null;
            if (deliberate && from.Full) into.Full = true;
            decks[target] = into;
            foreach (var w in incoming) w.TileMemory = null;
            if (!deliberate && existing.FirstOrDefault(w => w.Slot == into.Anchor) is { } preferred &&
                incoming.Max(w => w.Recent) >= existing.Max(w => w.Recent)) preferred.Recent = ++S.Stamp;
        }
        decks.Remove(source);
        foreach (var w in moving)
        {
            w.Desk = target;
            w.Pending = 0;
            if (w.Floating && !w.Pinned && !w.Scratch)
                w.Target = (w.FloatFrame ?? w.Frame).Fit(Screens[destination.Display].Area);
        }
    }
}
