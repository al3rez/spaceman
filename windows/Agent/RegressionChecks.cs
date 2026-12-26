using System.Diagnostics;

namespace Spaceman;

static partial class Verification
{
    static void VerifyRegressions(string root, nint desktop, Form controller, List<nint> handles, Display spec, Action<bool, string> check)
    {
        var original = handles.Select(Native.Frame).ToArray();
        var store = new Store(Path.Combine(root, "regressions"));
        var managed = handles.ToList();
        var m = new Manager(store) { Testing = true, Displays = () => [spec], Foreground = () => 0, Enumerate = () => managed.Where(Native.IsWindowVisible).ToList() };
        m.Start(); m.Tick(true);
        using (var locked = new FileStream(store.Config, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            m.Tick(true);
            check(!m.S.Paused && m.Config.Layout == "dwindle" && m.Warning.Contains("busy"), "locked config retains valid settings and keeps tiling");
        }
        Store.Atomic(store.Config, Store.Template.Replace("dwindle", "columns")); m.Tick(true);
        check(m.Config.Layout == "columns" && !m.Warning.Contains("busy"), "configuration recovers after the editor releases the file");
        using (var locked = File.OpenRead(store.Recovery))
        {
            m.Command(["switch", "2"]); m.Tick(true);
            check(m.Current.Name == "2" && m.Saved.Values.All(r => !r.Parked) && handles.All(h => !Native.IsIconic(h)) && m.Warning.Contains("Recovery"),
                "locked recovery ledger prevents unrecorded parking without stopping the agent");
        }
        m.Tick(true);
        check(handles.All(h => Native.Away(h, m.Screens)) && store.ReadRecovery().All(r => r.Parked), "deferred parking retries safely once the reader leaves");
        m.Command(["switch", "1"]);
        using (var locked = File.OpenRead(store.Session))
        {
            m.Command(["layout"]);
            check(m.Warning.Contains("Workspace"), "workspace save contention is nonfatal");
        }
        m.Save(true);
        check(!m.Warning.Contains("Workspace") && File.ReadAllText(store.Session) == Core.Encode(m.S), "workspace save retries after sharing violation");
        m.Command(["pause"]); File.Delete(store.Config); m.Command(["resume"]);
        check(!m.S.Paused && m.Config.Layout == "columns" && m.Warning.Contains("missing"), "resume tolerates deleted config and retains last valid settings");
        Store.Atomic(store.Config, Store.Template); m.Tick(true);
        var w = m.Windows[0]; var handle = w.H;
        controller.Invoke(() => Control.FromHandle(handle)!.Hide());
        m.Tick(true);
        check(w.Suspended && w.TrayHidden, "tray hide suspends the slot and removes it from selectable windows");
        m.Command(["switch", "2"]);
        controller.Invoke(() => Control.FromHandle(handle)!.Show());
        m.Tick(true);
        check(!w.Suspended && w.Desk == "2" && !Native.IsIconic(w.H) && m.Visible(w), "tray reopen remains visible on the current workspace on the first attempt");
        m.Command(["switch", "1"]);
        controller.Invoke(() => Control.FromHandle(handle)!.Hide());
        m.Tick(true);
        check(!w.Suspended && m.Saved[w.Handle].Parked, "app hiding itself during managed parking keeps a restorable binding");
        m.Command(["switch", "2"]);
        check(Native.IsWindowVisible(handle) && !Native.IsIconic(handle), "returning to a workspace reveals a self-hidden parked app");
        check(Native.Show(handle, 3, () => Native.IsZoomed(handle)), "maximize tile before switching");
        m.Command(["switch", "1"]); m.Command(["switch", "2"]);
        check(!Native.IsIconic(handle) && !Native.IsZoomed(handle) && Native.Frame(handle).Near(spec.Area),
            "a maximized tile returns to the split on the first switch");
        w.Recent = ++m.S.Stamp; m.Command(["float"]);
        check(w.Floating && Native.Show(handle, 3, () => Native.IsZoomed(handle)), "maximize float before switching");
        m.Command(["switch", "1"]); m.Command(["switch", "2"]);
        check(Native.IsZoomed(handle) && !Native.IsIconic(handle), "a floating window stays maximized across workspace changes");
        Native.Restore(handle); m.Tick(true);
        Store.Atomic(store.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\naction='pin'\n"); m.Tick(true);
        w.Recent = ++m.S.Stamp;
        var pinned = Core.Encode(w);
        try { m.Command(["float"]); throw new Exception("Expected rule-pinned rejection"); }
        catch (ArgumentException) { check(w.Pinned && w.Floating && Core.Encode(w) == pinned, "rejected float on a pin rule leaves all window properties unchanged"); }
        check(Manager.Excluded("ShellHost.exe") && Manager.Excluded("ShellExperienceHost.exe"), "Quick Settings and shell hosts are excluded");
        var child = controller.Invoke(() =>
        {
            using var panel = new Panel(); controller.Controls.Add(panel); panel.Show(); _ = panel.Handle;
            return Native.HostedApp(controller.Handle, -1);
        });
        check(child?.Pid == Environment.ProcessId, "native child enumeration resolves a visible hosted process");
        var provider = Native.PickHosted([(11, false, "runtimebroker.exe"), (12, true, "calculatorapp.exe")]);
        var rule = Core.Call<Rule>(new { op = "rule", source = "version=1\n[[rules]]\nbundle_id='CalculatorApp.exe'\naction='float'\n", app = provider?.App, title = "" });
        check(provider?.Pid == 12 && rule.Kind == "Float", "hosted app uses the child executable for the documented Calculator rule");
        check(Native.PickHosted([(1, true, "a.exe"), (2, true, "b.exe")]) == null, "ambiguous app hosts cannot combine unrelated programs into one rule");
        m.Command(["pause"]);
        check(m.Saved.Count == 0 && handles.Select((h, i) => Native.Frame(h).Near(original[i])).All(x => x), "regression fixtures restore all starting frames");
        VerifyBusyApplication(root, desktop, handles[1], spec, check);
    }

    static void VerifyBusyApplication(string root, nint desktop, nint healthy, Display spec, Action<bool, string> check)
    {
        using var ready = new ManualResetEventSlim();
        using var busy = new ManualResetEventSlim();
        using var free = new ManualResetEventSlim();
        Form? form = null; nint slow = 0;
        var thread = new Thread(() =>
        {
            if (!SetThreadDesktop(desktop)) { ready.Set(); return; }
            using var fixture = new Form { Text = "Busy fixture", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(160, 140, 420, 300), ShowInTaskbar = false };
            form = fixture; fixture.Show(); slow = fixture.Handle; ready.Set(); Application.Run(fixture);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        if (!ready.Wait(5000) || slow == 0) throw new Exception("Busy test window unavailable");
        var host = new Manager(new Store(Path.Combine(root, "busy"))) { Testing = true, Displays = () => [spec], Enumerate = () => [slow, healthy], Foreground = () => 0 };
        try
        {
            host.Start(); host.Tick(true); host.Command(["switch", "2"]);
            form!.BeginInvoke(() => { busy.Set(); Thread.Sleep(1250); free.Set(); });
            if (!busy.Wait(2000)) throw new Exception("Missing stalled message loop");
            bool both = Native.Away(slow, host.Screens) && Native.Away(healthy, host.Screens);
            var timer = Stopwatch.StartNew();
            host.Command(["switch", "1"]);
            check(both && host.Current.Name == "1" && !Native.Away(healthy, host.Screens) && Native.Away(slow, host.Screens) && timer.ElapsedMilliseconds < 1000,
                $"blocked app cannot cancel a switch or prevent a responsive sibling from restoring ({timer.ElapsedMilliseconds} ms)");
            if (!free.Wait(3000)) throw new Exception("Stalled app did not unblock");
            for (int i = 0; i < 20 && host.Saved[(uint)slow].Parked; i++) { Thread.Sleep(60); host.Tick(true); }
            check(!Native.IsIconic(slow) && !host.Saved[(uint)slow].Parked && !host.S.Paused, "stalled app rejoins automatically when its message pump recovers");
        }
        finally
        {
            free.Set(); host.Command(["pause"]); form!.BeginInvoke(() => form.Close()); thread.Join(3000);
        }
    }
}
