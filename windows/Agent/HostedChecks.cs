namespace Spaceman;

static partial class Verification
{
    static void VerifyHosted(string root, List<nint> handles, Form controller, Display display, Action<bool, string> check)
    {
        var store = new Store(Path.Combine(root, "shared-host"));
        long now = 30000;
        nint front = 0;
        var live = handles.Take(2).ToList();
        var before = live.Select(Native.Frame).ToArray();
        int pid = Environment.ProcessId;
        long birth = Native.Identity(pid)!.Value.Birth;
        var alpha = new Manager.HostedOwner("alpha.exe", pid, birth);
        var beta = alpha with { App = "beta.exe" };
        var other = alpha with { App = "unrelated.exe" };
        Manager.HostedOwner? first = alpha;
        var m = new Manager(store)
        {
            Testing = true,
            Displays = () => [display],
            Foreground = () => front,
            Enumerate = () => live.ToList(),
            Now = () => now,
            TestHost = h => h == live[0] ? first : beta
        };
        m.Start(); m.Tick(true); m.Command(["resize", "shrink"]); m.Tick(true);
        var a = m.Windows.Single(w => w.App == "alpha.exe"); var b = m.Windows.Single(w => w.App == "beta.exe");
        var split = Core.Encode(m.S.Get("1").Tree!); var left = a.Frame; var right = b.Frame;
        check(a.HostedBirth == birth && a.HostedPid == pid && b.HostedPid == pid && a.Slot != b.Slot,
            "separate hosted applications retain distinct identities on the same physical host");
        first = null;
        m.Tick(true); now += 1000; m.Tick(true);
        check(a.Suspended && m.ViewWindows().Single().App == beta.App && Native.Frame(a.H).Near(left) && Native.Frame(b.H).Near(right) &&
            split == Core.Encode(m.S.Get("1").Tree!), "a transient missing hosted child does not expand its sibling or expose an unresolved app target");
        first = alpha; now += 10; m.Tick(true);
        check(!a.Suspended && m.Windows.Contains(a) && Native.Frame(a.H).Near(left) && Native.Frame(b.H).Near(right),
            "a reconnecting hosted app immediately regains its original slot and split");
        first = null; m.Tick(true); now += 1600; m.Tick(true);
        check(a.Suspended && Native.Frame(b.H).Near(display.Area), "a persistently unavailable hosted surface eventually releases its reserved space");
        first = alpha; m.Tick(true);
        check(!a.Suspended && Native.Frame(a.H).Near(left) && Native.Frame(b.H).Near(right),
            "a late hosted return restores split weights after a full suspension");
        m.Command(["switch", "2"]); first = null; m.Tick(true);
        m.Command(["switch", "1"]); first = alpha; m.Tick(true);
        check(!a.Suspended && !Native.Away(a.H, m.Screens) && Native.Frame(a.H).Near(left),
            "a hosted surface detached while parked can still be revealed on return");
        m.Command(["pause"]);
        check(before.Select((box, i) => Native.Frame(live[i]).Near(box)).All(ok => ok), "hosted window recovery checks the native host lifetime");

        var rebind = new Store(Path.Combine(root, "owner-change"));
        Store.Atomic(rebind.Config, Store.Template + "\n[[rules]]\nbundle_id='alpha.exe'\naction='pin'\n");
        m = new Manager(rebind) { Testing = true, Displays = () => [display], Foreground = () => front, Enumerate = () => [live[0]], TestHost = _ => first };
        m.Start(); m.Tick(true);
        var w = m.Windows.Single();
        first = other; m.Tick(true);
        var replacement = m.Windows.Single();
        check(w.Pinned && !replacement.Pinned && !replacement.Floating && replacement.App == other.App &&
            w.Slot != replacement.Slot, "a different child in a reused physical frame cannot inherit the previous application's pin or slot");
        m.Command(["pause"]);
        Native.Place(live[0], before[0]);

        nint Create() => controller.Invoke(() =>
        {
            var f = new Form { Text = "Host fixture", StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(83, 75, 410, 318), ShowInTaskbar = false };
            f.Show(); return f.Handle;
        });
        var h = Create();
        try
        {
            first = alpha;
            m = new Manager(new Store(Path.Combine(root, "host-replacement")))
            {
                Testing = true,
                Displays = () => [display],
                Foreground = () => front,
                Enumerate = () => Native.IsWindow(h) ? [h] : [],
                TestHost = _ => first
            };
            m.Start(); m.Tick(true); uint slot = m.Windows.Single().Slot;
            controller.Invoke(() => Control.FromHandle(h)!.Dispose()); m.Tick(true);
            first = beta; h = Create(); front = h; Native.Place(h, display.Area);
            m.Tick(true);
            check(m.Windows.Single(w => w.H == h).Slot != slot && m.Windows.Single(w => w.H == h).App == beta.App,
                "a different hosted app at the exact same bounds cannot claim a disappearing window's binding");
            for (int n = 0; n < 5; n++) m.Tick(true);
            check(m.Windows.Count == 1 && m.Saved.Keys.All(handle => handle == (uint)h), "expired hosted bindings retire independently of the replacement");
            m.Command(["pause"]);
        }
        finally { controller.Invoke(() => Control.FromHandle(h)?.Dispose()); }
    }
}
