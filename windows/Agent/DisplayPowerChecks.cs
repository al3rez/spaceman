using System.Runtime.InteropServices;

namespace Spaceman;

static partial class Verification
{
    static void VerifyDisplayPower(string root, Form controller, List<nint> handles, Display screen, Action<bool, string> check)
    {
        controller.Invoke(() =>
        {
            List<bool> events = [];
            using var power = new DisplayPower(events.Add);
            check(power.Subscribed && power.WatchingSession && !Native.IsWindowVisible(power.Handle),
                "a hidden window registers for session display and lock notifications");
            var data = Marshal.AllocHGlobal(24);
            try
            {
                void Screen(int value, int size = 4, bool known = true)
                {
                    var id = known ? new Guid("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5") : Guid.Empty;
                    Marshal.StructureToPtr(id, data, false);
                    Marshal.WriteInt32(data, 16, size);
                    Marshal.WriteInt32(data, 20, value);
                    SendMessageW(power.Handle, 0x218, 0x8013, data);
                }
                void Lock(bool locked) => SendMessageW(power.Handle, 0x2b1, locked ? 7 : 8, 0);
                Screen(1); Lock(false); events.Clear();
                var initial = power.Phase;
                Screen(0, 2); Screen(0, 4, false); Screen(3); Screen(2);
                check(events.Count == 0 && !power.Phase.Asleep, "dim, unknown and malformed power reports leave an active session running");
                Screen(0); Screen(0); Lock(true); Screen(1);
                check(events.SequenceEqual([true]) && power.Phase.Asleep, "a monitor waking while locked cannot resume window scans");
                Lock(false); Lock(false);
                check(events.SequenceEqual([true, false]) && !ReferenceEquals(initial, power.Phase),
                    "unlock after wake schedules a single fresh observation even across rapid off/on messages");
                events.Clear(); Lock(true); Screen(0); Lock(false);
                check(power.Phase.Asleep && events.SequenceEqual([true]), "an unlocked session waits for its dark display");
                Screen(2); Screen(1);
                check(!power.Phase.Asleep && events.SequenceEqual([true, false]), "a dimmed wake resumes once without another scan when brightness increases");
            }
            finally { Marshal.FreeHGlobal(data); }
            power.Dispose();
            check(!power.Subscribed && !power.WatchingSession && power.Handle == 0, "display and session subscriptions close with their message window");
        });

        int scans = 0, maps = 0;
        long time = Environment.TickCount64;
        var area = screen;
        var store = new Store(Path.Combine(root, "display-sleep"));
        var m = new Manager(store)
        {
            Testing = true,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Now = () => time,
            Displays = () => { maps++; return [area]; },
            Enumerate = () => { scans++; return handles.ToList(); }
        };
        m.Start(); m.Tick(true);
        var w = m.Windows[0];
        m.BeginDrag(w.H, new Point(w.Frame.X + 20, w.Frame.Y + 10));
        check(m.Dragging && m.PollDelay == 20, "active drag keeps the fast worker interval");
        m.Scrub = "2";
        var slots = m.Windows.Select(x => x.Slot).ToArray();
        var asleep = new DisplayPhase(true);
        m.SetDisplayPhase(asleep);
        check(!m.Dragging && m.Scrub == null && m.PollDelay == Timeout.Infinite,
            "sleep cancels transient input and lets the worker wait for a command or display event");
        check(Core.Read<System.Text.Json.JsonElement>(m.Command(["status"])).GetProperty("display_asleep").GetBoolean(),
            "status reports a sleeping session without requiring the worker to resume tiling");
        area = screen with { Area = screen.Area with { Width = screen.Area.Width + 100 } };
        int before = scans, displays = maps;
        var bounds = handles.Select(Native.Frame).ToArray();
        Store.Atomic(store.Config, Store.Template.Replace("dwindle", "columns"));
        time += 60000;
        for (int i = 0; i < 10; i++) m.Poll();
        check(before == scans && displays == maps && bounds.SequenceEqual(handles.Select(Native.Frame)) &&
            m.Config.Layout == "dwindle" && !m.SetDisplayPhase(asleep),
            "sleep leaves windows and monitor assignments untouched through repeated polling opportunities");
        var awake = new DisplayPhase(false);
        m.SetDisplayPhase(awake);
        check(!m.SetDisplayPhase(awake) && scans == before + 1 && m.Screens.Single() == area &&
            m.Config.Layout == "columns" && m.Windows.Select(x => x.Slot).SequenceEqual(slots),
            "wake samples changed work area and settings immediately in one window pass without replacing slots");
        check(handles.All(h => !Native.Away(h, m.Screens)) && m.Windows.All(x => x.Target is { } t && Native.Frame(x.H).Near(t)),
            "the first wake pass places real windows in their changed layout");
        m.Command(["switch", "2"]);
        var identities = m.Windows.Select(x => (x.Slot, x.Handle, x.Desk)).ToArray();
        m.SetDisplayPhase(new(true));
        check(m.PollDelay == Timeout.Infinite && store.ReadRecovery().All(x => x.Parked), "healthy parked entries do not keep the worker awake");
        m.SetDisplayPhase(new(false));
        check(m.Current.Name == "2" && handles.All(h => Native.Away(h, m.Screens)) &&
            identities.SequenceEqual(m.Windows.Select(x => (x.Slot, x.Handle, x.Desk))), "wake leaves an inactive workspace parked with the same windows and slots");
        using (var reader = File.OpenRead(store.Recovery))
        {
            m.Command(["switch", "1"]);
            m.SetDisplayPhase(new(true));
            check(m.PollDelay == 1000 && m.Poll() && m.Warning.Contains("Recovery"), "a deferred recovery write stays scheduled during sleep");
        }
        before = scans;
        check(m.Poll() && m.PollDelay == Timeout.Infinite && scans == before && store.ReadRecovery().All(x => !x.Parked),
            "sleep finishes a deferred ledger write without enumerating the desktop");
        using (var reader = File.OpenRead(store.Recovery))
        {
            m.Command(["pause"]);
            check(m.S.Paused && m.Saved.Count > 0 && m.PollDelay == 1000, "pause while asleep still restores windows and schedules a blocked ledger removal");
        }
        time += 1200;
        check(m.Poll() && !m.Saved.Any() && store.ReadRecovery().Count == 0 && m.PollDelay == Timeout.Infinite && scans == before,
            "restoration finishes while the display stays off with no ordinary window scans");
        m.SetDisplayPhase(new(false));
        check(m.S.Paused && scans == before && m.PollDelay == 1000, "wake preserves a deliberate pause and the idle configuration check interval");
        m.Command(["resume"]); m.Tick(true);
        using (var reader = File.OpenRead(store.Session))
        {
            m.Command(["switch", "2"]);
            check(m.Warning.Contains("Workspace"), "a reader can defer the final workspace save before screen lock");
            m.Pause(false, "shortcuts");
            m.SetDisplayPhase(new(true));
            check(m.S.Paused && m.PollDelay == 1000, "a temporary shortcut pause keeps the earlier save pending");
        }
        m.Poll();
        var next = new Manager(store)
        {
            Testing = true,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [area],
            Enumerate = () => handles.ToList()
        };
        next.Start(); next.Tick(true);
        check(!next.S.Paused && next.Current.Name == "2" && m.PollDelay == Timeout.Infinite,
            "a restart restores the requested workspace without persisting a temporary pause during display sleep");
        next.Command(["restart"]);
        check(next.Saved.Count == 0 && handles.All(h => !Native.Away(h, next.Screens)),
            "restart releases every inactive binding before the replacement starts");
        scans = 0;
        var replacement = new Manager(store)
        {
            Testing = true,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [area],
            Enumerate = () => { scans++; return handles.AsEnumerable().Reverse().ToList(); }
        };
        replacement.Start();
        replacement.FirstDisplayPass(new(true));
        check(replacement.Phase.Asleep && scans == 1 && replacement.Current.Name == "2" &&
            replacement.Saved.Count == handles.Count && replacement.Saved.Values.All(x => x.Parked) &&
            handles.All(h => Native.Away(h, replacement.Screens)) &&
            replacement.Windows.Select(x => x.Slot).SequenceEqual(slots),
            "startup with display already off restores the inactive workspace and slots before waiting");
        check(replacement.PollDelay == Timeout.Infinite && !replacement.Poll() && scans == 1,
            "startup restoration does not restart periodic scans while asleep");
        replacement.SetDisplayPhase(new(false));
        check(scans == 2 && replacement.Current.Name == "2" && handles.All(h => Native.Away(h, replacement.Screens)),
            "wake after an asleep startup preserves parked windows on the first refresh");
        replacement.Command(["pause"]);
    }
}
