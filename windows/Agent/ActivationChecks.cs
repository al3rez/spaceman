namespace Spaceman;

static partial class Verification
{
    static void VerifyActivation(string root, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var original = handles.Select(Native.Frame).ToArray();
        nint front = 0;
        var present = handles.ToList();
        var m = new Manager(new Store(Path.Combine(root, "external-focus"))) { Testing = true, Displays = () => [spec], Enumerate = () => present.ToList(), Foreground = () => front };
        m.Start(); m.Tick(true);
        var a = m.Windows[0]; var b = m.Windows[1]; var c = m.Windows[2];
        front = a.H; m.Tick(true);
        m.Command(["selected", c.Slot.ToString(), "move", "2"]);
        m.Command(["resize", "shrink"]);
        var tile = a.Frame; var partner = b.Frame;
        var tree = Core.Encode(m.S.Get("1").Tree!);
        if (!Native.Park(a.H)) throw new Exception("Cannot minimize fixture");
        front = b.H; m.Tick(true);
        check(a.Minimized && b.Frame.Near(spec.Area), "manual minimization frees the remaining tile");
        m.Command(["switch", "2"]); front = c.H; m.Tick(true);
        check(Native.IsIconic(a.H) && m.Saved[a.Handle].Parked == false, "manual minimization survives leaving the workspace");
        if (!Native.Restore(a.H)) throw new Exception("Cannot restore fixture");
        front = a.H; m.Tick(true);
        check(m.Current.Key == "1" && !Native.Away(a.H, m.Screens) && Native.Frame(a.H).Near(tile) &&
            Native.Frame(b.H).Near(partner) && Native.Away(c.H, m.Screens) && tree == Core.Encode(m.S.Get("1").Tree!),
            "one external activation of a manually minimized tile reveals its saved workspace and split");
        long time = 4000; m.Now = () => time;
        if (!Native.Park(a.H)) throw new Exception("Fixture failed to minimize");
        front = b.H; m.Tick(true);
        m.Command(["switch", "2"]); front = c.H; m.Tick(true);
        if (!Native.Restore(a.H)) throw new Exception("Fixture failed to restore");
        m.Tick(true);
        check(m.Current.Key == "2" && !Native.Away(a.H, m.Screens), "restoring before foreground notification allows taskbar activation to settle");
        time += 150; front = a.H; m.Tick(true);
        check(m.Current.Key == "1" && Native.Frame(a.H).Near(tile), "a delayed foreground notification returns directly to the original split");
        if (!Native.Park(a.H)) throw new Exception("Fixture failed to minimize");
        front = b.H; m.Tick(true);
        m.Command(["switch", "2"]); front = c.H; m.Tick(true);
        if (!Native.Restore(a.H)) throw new Exception("Fixture failed to restore");
        m.Tick(true); time += 600; m.Tick(true);
        check(m.Current.Key == "2" && Native.Outside(a.H, m.Screens), "a background restore with no activation leaves the selected workspace alone");
        m.Command(["switch", "1"]); front = a.H; m.Tick(true);
        m.Command(["float"]);
        check(Native.Show(a.H, 3, () => Native.IsZoomed(a.H)), "maximize the floating activation fixture");
        m.Tick(true);
        if (!Native.Park(a.H)) throw new Exception("Cannot minimize float");
        front = b.H; m.Tick(true);
        m.Command(["switch", "2"]); front = c.H; m.Tick(true);
        m.Command(["selected", a.Slot.ToString(), "focus-selected"]);
        check(m.Current.Key == "1" && !Native.IsIconic(a.H) && Native.IsZoomed(a.H) && m.Visible(a),
            "selecting a manually minimized maximized float restores its native zoom state");
        front = a.H; m.Tick(true);
        Native.Restore(a.H); m.Tick(true);
        present.Remove(c.H); m.Tick(true);
        try { m.Command(["switch-target", "2", "--slot", c.Slot.ToString()]); throw new Exception("Suspended slot selected"); }
        catch (ArgumentException) { check(m.Current.Key == "1" && c.Suspended, "stale exact selection cannot focus a window on a different Windows desktop"); }
        present.Add(c.H); m.Tick(true); m.Command(["pause"]);
        check(m.Saved.Count == 0 && handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(x => x), "activation checks leave original placement intact");
    }
}
