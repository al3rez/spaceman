using System.Text.Json.Nodes;

namespace Spaceman;

static partial class Verification
{
    static void VerifyRecovery(string root, List<nint> handles, Display display, Form controller, Action<bool, string> check)
    {
        var original = handles.Select(Native.Frame).ToArray();
        bool Restored() => handles.Select((h, i) => !Native.IsIconic(h) && Native.Frame(h).Near(original[i])).All(x => x);
        long clock = 12000;
        nint front = 0;
        Manager Open(Store store) => new Manager(store)
        {
            Testing = true,
            Displays = () => [display],
            Foreground = () => front,
            Enumerate = () => handles.ToList(),
            Now = () => clock
        };
        (Store store, Manager source) Park(string label)
        {
            var store = new Store(Path.Combine(root, "recovery-" + label));
            var source = Open(store); source.Start(); source.Tick(true);
            source.Command(["switch", "2"]);
            if (!handles.All(h => Native.Outside(h, source.Screens))) throw new Exception("Fixture was not parked");
            return (store, source);
        }
        var (known, active) = Park("resume");
        front = handles[0];
        var after = Open(known); after.Start(); after.Tick(true);
        check(after.Current.Key == "2" && after.Saved.Count == 3 && handles.All(h => Native.Outside(h, after.Screens)) &&
            after.Windows.All(w => w.Frame == active.Windows.Single(x => x.Handle == w.Handle).Frame),
            "restart retains parked frames without treating the foreground left behind as a new activation");
        front = 0;
        after.Enumerate = () => throw new DesktopUnavailableException();
        var state = Core.Encode(after.S); var ledger = File.ReadAllText(known.Recovery);
        for (int n = 0; n < 5; n++) after.Tick(true);
        check(!after.S.Paused && after.Warning.Contains("incomplete") && state == Core.Encode(after.S) &&
            File.ReadAllText(known.Recovery) == ledger && handles.All(h => Native.Outside(h, after.Screens)),
            "incomplete enumeration retries without retiring windows, corrupting state or stopping tiling");
        after.Enumerate = () => handles.ToList(); after.Tick(true);
        check(!after.Warning.Contains("incomplete") && after.Windows.Count == 3, "a complete desktop observation clears the transient failure");
        after.Command(["switch", "1"]); after.Tick(true);
        check(after.Windows.All(w => Native.Frame(w.H).Near(w.Frame) && !Native.Away(w.H, after.Screens)),
            "each recovered tile lands in its own split on the first return");
        after.Command(["pause"]);
        check(Restored() && known.ReadRecovery().Count == 0, "pause restores the pre-crash desktop after recovery adoption");

        var (orphan, session) = Park("orphan");
        var id = session.Windows[2].Handle;
        session.Windows.RemoveAt(2);
        Store.Atomic(orphan.Session, Core.Encode(session.S));
        var mixed = Open(orphan); mixed.Start();
        check(mixed.Saved.Count == 2 && !mixed.Saved.ContainsKey(id) && Native.Frame((nint)id).Near(original[2])
            && handles.Take(2).All(h => Native.Outside(h, mixed.Screens)) && orphan.ReadRecovery().Count == 2,
            "startup restores an orphan immediately while retaining the two proven workspace owners");
        mixed.Command(["pause"]);
        check(Restored(), "orphan and retained windows recover their own original placements");

        var (wrong, unrelated) = Park("mismatch");
        unrelated.Windows[0].Birth++;
        Store.Atomic(wrong.Session, Core.Encode(unrelated.S));
        var verified = Open(wrong); verified.Start();
        check(verified.Saved.Count == 2 && Native.Frame(handles[0]).Near(original[0]) && !verified.Saved.ContainsKey((uint)handles[0]),
            "matching HWND and PID with a different process birth cannot claim a recovery record");
        verified.Command(["pause"]);

        foreach (string fault in new[] { "missing", "bad", "config", "paused", "recover", "hotkeys", "locked" })
        {
            var (store, source) = Park(fault);
            var prior = File.ReadAllText(store.Session);
            if (fault == "missing") File.Delete(store.Session);
            if (fault == "bad") Store.Atomic(store.Session, "{\"next\":0}");
            if (fault == "config") Store.Atomic(store.Config, "version=9000");
            if (fault == "paused") { source.S.Paused = true; Store.Atomic(store.Session, Core.Encode(source.S)); }
            var fallback = Open(store);
            if (fault == "hotkeys") fallback.Bind = _ => new(false, "Fixture shortcut conflict");
            using (var held = fault == "locked" ? new FileStream(store.Session, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
                fallback.Start(fault == "recover");
            check(Restored() && fallback.Saved.Count == 0 && store.ReadRecovery().Count == 0 &&
                (fault is "missing" or "bad" || fallback.S.Paused),
                "startup restores every native window when the session cannot be resumed (" + fault + ")");
            if (fault == "locked")
            {
                fallback.Tick(true); fallback.Command(["pause"]);
                check(File.ReadAllText(store.Session) == prior, "a temporarily unreadable workspace file survives recovery unchanged");
            }
        }
        var (busyFile, _) = Park("locked-recovery");
        var delayed = Open(busyFile);
        var raw = File.ReadAllText(busyFile.Recovery);
        using (var writer = new FileStream(busyFile.Recovery, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            delayed.Start(); clock += 1200; delayed.Tick(true);
            check(delayed.WaitingRecovery && delayed.S.Paused && delayed.Saved.Count == 0 && handles.All(h => Native.Outside(h, delayed.Screens)),
                "a locked recovery file blocks all writes and leaves startup able to retry");
            try { delayed.Command(["resume"]); throw new Exception("Resumed without ledger"); }
            catch (ArgumentException) { check(delayed.S.Paused && delayed.WaitingRecovery, "resume never bypasses an unread recovery ledger"); }
        }
        clock += 1200; delayed.Tick(true);
        check(!delayed.WaitingRecovery && !delayed.S.Paused && delayed.Saved.Count == 3 && raw == File.ReadAllText(busyFile.Recovery)
            && handles.All(h => Native.Outside(h, delayed.Screens)),
            "releasing a startup lock resumes the original session with its recovery ledger intact");
        var manual = original[0] with { X = original[0].X + 36 };
        using (var reader = File.OpenRead(busyFile.Recovery))
        {
            delayed.Command(["pause"]);
            check(Restored() && delayed.Saved.Count == 3, "a sharing violation during Pause keeps all recovery records after returning the windows");
            if (!Native.Place(handles[0], manual)) throw new Exception("Could not reposition paused fixture");
            clock += 1200; delayed.Tick(true);
            check(Native.Frame(handles[0]).Near(manual) && delayed.Saved.Count == 3,
                "retrying recovery persistence does not overwrite user movement while paused");
        }
        clock += 1200; delayed.Tick(true);
        check(delayed.Saved.Count == 0 && busyFile.ReadRecovery().Count == 0 && Native.Frame(handles[0]).Near(manual),
            "a confirmed restore clears the ledger after unlock without a second placement");
        Native.Place(handles[0], original[0]);

        var (legacy, _) = Park("legacy");
        var entries = JsonNode.Parse(File.ReadAllText(legacy.Recovery))!.AsArray();
        foreach (var entry in entries) { entry!.AsObject().Remove("parkFrame"); entry.AsObject().Remove("parkZoom"); }
        Store.Atomic(legacy.Recovery, entries.ToJsonString());
        var upgraded = Open(legacy); upgraded.Start(); upgraded.Tick(true);
        check(upgraded.Saved.Count == 3 && upgraded.Windows.All(w => w.Frame.Width > 0) && handles.All(h => Native.Outside(h, upgraded.Screens)),
            "earlier recovery records without parked geometry still resume safely");
        upgraded.Command(["pause"]); check(Restored(), "older recovery entries retain original bounds after an upgrade");

        var zoomStore = new Store(Path.Combine(root, "recover-zoom"));
        var zoom = Open(zoomStore); zoom.Start(); zoom.Tick(true);
        var floating = zoom.Windows.First();
        zoom.Command(["selected", floating.Slot.ToString(), "float"]);
        if (!Native.Show(floating.H, 3, () => Native.IsZoomed(floating.H))) throw new Exception("Fixture could not maximize");
        zoom.Tick(true); zoom.Command(["switch", "2"]);
        var resumed = Open(zoomStore); resumed.Start(); resumed.Tick(true);
        check(Native.IsIconic(floating.H) && resumed.Saved[floating.Handle].ParkZoom == true,
            "startup leaves a maximized inactive float minimized until the user selects its workspace");
        resumed.Command(["switch", "1"]); resumed.Tick(true);
        check(Native.IsZoomed(floating.H) && !Native.IsIconic(floating.H), "restored float retains a maximize made after tiling began");
        resumed.Command(["pause"]);
        check(Restored(), "pre-tiling normal bounds survive a later maximize and crash");

        var blocked = new Store(Path.Combine(root, "retry-paused"));
        var retry = Open(blocked); retry.Start(); retry.Tick(true);
        var limited = handles[0];
        void Limit(bool enabled) => controller.Invoke(() => ((Form)Control.FromHandle(limited)!).MinimumSize =
            enabled ? new Size(original[0].Width + 180, 180) : Size.Empty);
        try
        {
            Limit(true); retry.Command(["pause"]);
            check(retry.S.Paused && retry.Saved.Count == 1 && blocked.ReadRecovery().Count == 1,
                "pause retains only the still-constrained recovery record");
            Limit(false); clock += 1100; retry.Tick();
            check(Restored() && retry.S.Paused && retry.Saved.Count == 0 && blocked.ReadRecovery().Count == 0,
                "paused recovery retries automatically once an app releases its size constraint");
            retry.Command(["resume"]); Limit(true); retry.Command(["pause"]);
            retry.Command(["resume"]); retry.Tick(true);
            check(!retry.S.Paused && retry.Saved.ContainsKey((uint)limited) && !retry.Warning.Contains("restoration pending"),
                "resume can retake a proven window while its original size remains temporarily unavailable");
        }
        finally { Limit(false); retry.Command(["pause"]); }
        check(Restored() && retry.Saved.Count == 0, "retry scenarios leave no outstanding recovery entries");
    }
}
