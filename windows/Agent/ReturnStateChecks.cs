namespace Spaceman;

static partial class Verification
{
    static void VerifyReturnState(string root, Form controller, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var store = new Store(Path.Combine(root, "return-state"));
        var m = new Manager(store)
        {
            Testing = true,
            Displays = () => [spec],
            Foreground = () => 0,
            FocusWindow = _ => true,
            Enumerate = () => handles.Where(Native.IsWindowVisible).ToList()
        };
        m.Start(); m.Tick(true);
        var w = m.Windows[0]; var other = m.Windows[1];
        var slots = m.Windows.ToDictionary(member => member.Handle, member => member.Slot);
        m.Command(["switch", "2"]);
        using (var reader = File.OpenRead(store.Recovery))
        {
            m.Command(["switch", "1"]);
            check(!Native.Away(w.H, m.Screens) && m.Warning.Contains("Recovery") &&
                store.ReadRecovery().All(record => record.Parked), "busy ledger preserves the durable backup while windows return");
            check(Native.Show(w.H, 7, () => Native.IsIconic(w.H)), "minimize a returned window while its recovery file is busy");
            controller.Invoke(() => Control.FromHandle(other.H)!.Hide());
            m.Tick(true); m.Tick(true);
            check(w.Minimized && Native.IsIconic(w.H) && other.TrayHidden && other.Suspended && !Native.IsWindowVisible(other.H),
                "a recovery write retry never reveals a newly minimized or tray-hidden app");
        }
        m.Tick(true);
        check(store.ReadRecovery().All(record => !record.Parked) && !m.Warning.Contains("Recovery") &&
            Native.IsIconic(w.H) && !Native.IsWindowVisible(other.H), "deferred return state reaches disk without moving windows again");
        controller.Invoke(() => Control.FromHandle(other.H)!.Show());
        check(Native.Show(w.H, 9, () => !Native.IsIconic(w.H)), "explicit restore after recovery retry");
        m.Tick(true);
        m.Command(["switch", "2"]);
        controller.Invoke(() => Control.FromHandle(w.H)!.Hide());
        m.Tick(true);
        check(m.Saved[w.Handle].Parked && !w.Suspended, "a still-hidden parked window retains its return slot");
        controller.Invoke(() => Control.FromHandle(w.H)!.Show());
        m.Tick(true);
        check(w.Desk == "2" && !m.Saved[w.Handle].Parked && !Native.Away(w.H, m.Screens) && m.Visible(w) &&
            m.Windows.Where(member => member != w).All(member => member.Desk == "1" && Native.Away(member.H, m.Screens)),
            "tray reopen from an off-screen frame brings back just that window without changing workspaces");
        m.Command(["switch", "1"]); m.Command(["switch", "2"]);
        check(m.Windows.Count == slots.Count && m.Windows.All(member => slots[member.Handle] == member.Slot) &&
            !Native.Away(w.H, m.Screens), "parked tray reopen preserves sibling slots through the next round trip");
        m.Command(["pause"]);
    }
}
