namespace Spaceman;

static partial class Verification
{
    static void VerifyPoolMigration(string root, List<nint> handles, Display main, Action<bool, string> check)
    {
        var second = new Display("POOL2", new(1260, 30, 955, 642), new(1250, 0, 990, 720));
        Display[] attached = [main, second];
        var config = Store.Template.Replace("per_display_workspaces = false", "per_display_workspaces = true");
        Manager Open(string name, string source)
        {
            var store = new Store(Path.Combine(root, name));
            Store.Atomic(store.Config, source);
            var agent = new Manager(store)
            {
                Testing = true,
                Foreground = () => 0,
                FocusWindow = _ => true,
                Displays = () => attached,
                Enumerate = () => handles.ToList()
            };
            agent.Start(); agent.Tick(true);
            return agent;
        }
        void Send(Manager agent, Window[] group, Desk target)
        {
            foreach (var w in group) agent.Command(["selected", w.Slot.ToString(), "move", target.Key]);
            agent.Command(["switch-target", target.Key, "--slot", group[0].Slot.ToString()]);
        }
        var m = Open("pool-unplug", config);
        var pair = m.Windows.Skip(1).ToArray();
        var remote = m.Resolve("2", 1);
        var local = m.Resolve("2", 0);
        Send(m, pair, remote);
        m.Command(["move-direction", "right"]);
        var order = m.LayoutFor(remote).Tiles.Select(t => t.Slot).ToArray();
        check(order.Length == 2 && order[0] == pair[1].Slot, "the source workspace has a deliberate custom tile order");
        m.Command(["fullscreen"]);
        var anchor = m.S.Get(remote.Key).Anchor;
        attached = [main]; m.Tick(true);
        check(m.S.Get(local.Key).Full && m.S.Get(local.Key).Anchor == anchor && anchor == pair[0].Slot &&
            !m.S.Decks.ContainsKey(remote.Key) && pair.All(w => w.Desk == local.Key && Native.Away(w.H, attached)),
            "unplugging transfers fullscreen and focus to the empty matching workspace without revealing parked apps");
        m.Command(["switch", "2"]);
        check(m.Focused == pair[0] && pair.All(w => Native.Frame(w.H).Near(main.Area)),
            "the first visit restores the focused tile and all fullscreen members");
        m.Command(["fullscreen"]);
        check(m.LayoutFor(local).Tiles.Select(t => t.Slot).SequenceEqual(order),
            "leaving fullscreen restores the source split order after unplugging");
        m.Command(["pause"]);

        attached = [main, second];
        m = Open("pool-occupied", config);
        var original = m.Windows[0];
        m.Command(["switch-target", "1", "--slot", original.Slot.ToString()]);
        pair = m.Windows.Skip(1).ToArray();
        remote = m.Resolve("1", 1);
        Send(m, pair, remote);
        m.Command(["move-direction", "right"]);
        m.Command(["fullscreen"]);
        attached = [main]; m.Tick(true);
        check(!m.S.Get(original.Desk).Full && m.S.Get(original.Desk).Anchor == original.Slot && m.Focused == original,
            "merging into an occupied main workspace preserves its layout and preferred tile");
        var merged = m.LayoutFor(m.Current).Tiles.Select(t => t.Slot).Where(s => s != original.Slot);
        check(merged.SequenceEqual(new[] { pair[1].Slot, pair[0].Slot }), "a merge inserts incoming tiles in their logical order");
        m.Command(["pause"]);

        attached = [main, second];
        m = Open("pool-restart", config);
        pair = m.Windows.Skip(1).ToArray();
        Send(m, pair, m.Resolve("2", 1));
        m.Command(["fullscreen"]);
        m.Command(["move-workspace", "main"]);
        check(m.Current.Key == local.Key && m.S.Get(local.Key).Full && m.Focused == pair[0] &&
            pair.All(w => Native.Frame(w.H).Near(main.Area)), "a whole workspace move carries fullscreen and focus across display pools");
        m.Command(["switch", "3"]);
        m.Command(["switch", "2"]);
        m.Command(["restart"]);
        m = Open("pool-restart", Store.Template);
        check(m.S.Current == "2" && m.S.Previous == "3" && m.S.Get("2").Full && m.S.Get("2").Anchor == pair[0].Slot,
            "disabling independent workspaces while stopped preserves fullscreen, focus and switch history");
        m.Command(["back-and-forth"]);
        check(m.Current.Name == "3", "back-and-forth still works after the saved display pool changes");
        Store.Atomic(m.Store.Config, config); m.Tick(true);
        m.Command(["back-and-forth"]);
        check(m.Current.Key == local.Key && m.S.Get(local.Key).Full && m.Focused?.Slot == pair[0].Slot &&
            !m.S.Decks.ContainsKey("2"), "re-enabling display pools carries the parked deck and previous workspace back");
        m.Command(["pause"]);

        var firstId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var currentId = firstId;
        var profile = new Store(Path.Combine(root, "pool-native-desktops"));
        Store.Atomic(profile.Config, config);
        m = new Manager(profile)
        {
            Testing = true,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => attached,
            Enumerate = () => handles.ToList(),
            ProbeDesktop = h => (h == handles[0] ? otherId : firstId) == currentId ? currentId : Guid.Empty
        };
        m.Start(); m.Tick(true);
        pair = m.Windows.ToArray();
        Send(m, pair, m.Resolve("2", 1));
        m.Command(["resize", "shrink"]);
        var weighted = Core.Encode(m.S.Get(m.S.Current).Tree!);
        m.Command(["fullscreen"]);
        currentId = otherId; m.Tick(true);
        var frames = pair.Select(w => Native.Frame(w.H)).ToArray();
        attached = [main]; m.Tick(true);
        var dormant = m.S.OtherDesktops.Single();
        check(dormant.Id == firstId && dormant.Decks[local.Key].Full && dormant.Decks[local.Key].Anchor == pair[0].Slot &&
            !m.S.Get(local.Key).Full && frames.SequenceEqual(pair.Select(w => Native.Frame(w.H))),
            "a disconnected display rehomes the inactive native desktop separately without moving its windows");
        currentId = firstId; m.Tick(true);
        m.Command(["switch", "2"]);
        check(m.Focused == pair[0] && pair.All(w => Native.Frame(w.H).Near(main.Area)),
            "the returning Windows desktop recovers the transferred fullscreen group");
        m.Command(["fullscreen"]);
        check(Core.Encode(m.S.Get(local.Key).Tree!) == weighted, "a transferred workspace keeps its custom split weights across native desktops");
        m.Command(["pause"]);
    }
}
