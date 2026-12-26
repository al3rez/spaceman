using System.Runtime.InteropServices;

namespace Spaceman;

static partial class Verification
{
    // Two finger collections in each report. Only the platform HidP getters
    // are substituted. No WM_INPUT messages are sent or user input captured.
    sealed class TestValues : Touchpad.IValues
    {
        internal ushort? Missing;
        public bool Value(byte[] report, ushort page, ushort link, ushort usage, out uint value)
        {
            int i = 4 + 6 * (link - 1);
            value = (page, link, usage) switch
            {
                (13, 0, 0x54) => report[1],
                (13, 0, 0x56) => BitConverter.ToUInt16(report, 2),
                (13, 1 or 2, 0x51) => report[i],
                (1, 1 or 2, 48) => BitConverter.ToUInt16(report, i + 2),
                (1, 1 or 2, 49) => BitConverter.ToUInt16(report, i + 4),
                _ => uint.MaxValue
            };
            return usage != Missing && value != uint.MaxValue;
        }
        public bool Buttons(byte[] report, ushort link, out bool touching, out bool confident)
        {
            byte bits = report[5 + 6 * (link - 1)];
            touching = (bits & 1) != 0;
            confident = (bits & 2) != 0;
            return Missing != 0x42;
        }
    }

    static void VerifyTouchReports(string root, Display screen, List<nint> handles, Action<bool, string> check)
    {
        var reader = new TestValues();
        Touchpad.Cap Digitizer(ushort usage, ushort link = 0) => new() { Page = 13, Report = 5, Usage = usage, Collection = link };
        Touchpad.Cap Axis(ushort link) => new() { Page = 1, Report = 5, Collection = link, Usage = 48, LastUsage = 49, Range = 1, Maximum = 1000, Bits = 16 };
        var format = Touchpad.Formats(16, 16,
            [Digitizer(0x54), Digitizer(0x56), Axis(1), Digitizer(0x51, 1), Axis(2), Digitizer(0x51, 2)],
            [Digitizer(0x42, 1), Digitizer(0x47, 1), Digitizer(0x42, 2), Digitizer(0x47, 2)], reader).Single();
        check(Marshal.SizeOf<Touchpad.Cap>() == 72 && format.Fingers.Length == 2 && format.ScanTime &&
            format.Fingers.All(f => f.Confidence), "HID value ranges and button capabilities map to separate finger collections");
        var other = format with { Device = 17 };
        check(Touchpad.Match([format, other], 0, 16, 5) == null &&
            Touchpad.Match([format, other], 17, 16, 5) == other &&
            Touchpad.Match([format, other with { Id = 4 }], 0, 16, 5) == format &&
            Touchpad.Match([format], 0, 12, 5) == null && Touchpad.Match([format], 18, 16, 5) == null,
            "a missing device handle needs exactly one matching report ID and size");
        check(Touchpad.Availability([format, format with { Id = 7 }]) == "One Precision Touchpad detected." &&
            Touchpad.Availability([format, other]).StartsWith("2 ") && Touchpad.Availability(null) != Touchpad.Availability([]),
            "device status counts distinct pads and distinguishes no device from a failed check");
        var signed = Axis(1) with { Bits = 12, Minimum = -500, Maximum = 500 };
        check(Touchpad.Normalize(3596, signed) == 0 && Touchpad.Normalize(0, signed) == .5 &&
            Touchpad.Normalize(500, signed) == 1, "signed HID axes are normalized using the actual field width");

        byte[] Report(int stamp, int count, int first, int x, byte bits = 3)
        {
            var r = new byte[16]; r[0] = 5; r[1] = (byte)count;
            BitConverter.TryWriteBytes(r.AsSpan(2), (ushort)stamp);
            for (int n = 0; n < 2; n++)
            {
                int offset = 4 + n * 6;
                r[offset] = (byte)(first + n); r[offset + 1] = bits;
                BitConverter.TryWriteBytes(r.AsSpan(offset + 2), (ushort)x);
                BitConverter.TryWriteBytes(r.AsSpan(offset + 4), (ushort)(100 * (first + n)));
            }
            return r;
        }
        byte[] Raw(long handle, params byte[][] reports)
        {
            var data = new byte[32 + 16 * reports.Length];
            BitConverter.TryWriteBytes(data, 2);
            BitConverter.TryWriteBytes(data.AsSpan(4), data.Length);
            BitConverter.TryWriteBytes(data.AsSpan(8), handle);
            BitConverter.TryWriteBytes(data.AsSpan(24), 16);
            BitConverter.TryWriteBytes(data.AsSpan(28), reports.Length);
            for (int n = 0; n < reports.Length; n++) reports[n].CopyTo(data, 32 + 16 * n);
            return data;
        }
        var pad = new Touchpad();
        var picker = new FingerPicker();
        var manager = new Manager(new Store(Path.Combine(root, "swipe-route")))
        {
            Testing = true,
            Foreground = () => 0,
            FocusWindow = _ => true,
            Displays = () => [screen],
            Enumerate = () => handles.ToList()
        };
        manager.Start(); manager.Tick(true);
        var second = manager.Windows[1];
        manager.Command(["selected", second.Slot.ToString(), "move", "2"]);
        var settings = manager.Config with { Swipe = true, Fingers = 3, Percent = 15, Labs = new() { ["swipe_scrub"] = true } };
        View Snapshot() => new(manager.Current, manager.Desks.ToArray(), [manager.Current.Key], manager.Screens, manager.ViewWindows(),
            false, "", settings, null, 0, null);
        var view = Snapshot();
        List<string> switches = [];
        int time = 1000;
        void Feed(Gesture g)
        {
            if (picker.Feed(view, g, view.Screens[0].Area.Center, time) is { } target) switches.Add(target);
        }
        void Send(byte[] packet, Touchpad.Format[]? candidates = null)
        {
            time += 35;
            pad.Process(packet, candidates ?? [format], settings, false, time / 1000.0, Feed);
        }
        void Frame(int n, int x, long device = 0, byte bits = 3) =>
            Send(Raw(device, Report(n, settings.Fingers, 1, x, bits), Report(n, 0, 3, x, bits)));
        void Stroke()
        {
            pad.Reset(); picker.Clear(); switches.Clear();
            Frame(1, 800); Frame(2, 680); Frame(3, 560);
        }
        Stroke();
        check(picker.Selected == "2" && switches.Count == 0, "anonymous two-report packets preview a three-finger swipe without an early switch");
        Frame(4, 560, bits: 2); Frame(5, 560, bits: 2);
        check(switches.SequenceEqual(["2"]) && picker.Selected == null, "an explicit three-finger lift switches once, ignoring padding in the last report");
        settings = settings with { Fingers = 4 }; view = view with { Config = settings };
        Stroke(); Frame(4, 560, 16, 2);
        check(switches.SequenceEqual(["2"]), "four-finger scrub accepts alternating known and uniquely resolved device handles");
        Stroke(); Send(Raw(0, Report(4, 0, 3, 440)));
        check(switches.Count == 0 && picker.Selected == null, "an orphaned continuation cannot commit a preview");
        Stroke(); Send(Raw(0, Report(4, 4, 1, 560, 2), Report(5, 0, 3, 560, 2)));
        check(switches.Count == 0 && picker.Selected == null, "hybrid packets with different scan times cancel the pending selection");
        Stroke(); Send(Raw(0, Report(4, 4, 1, 560, 2)), [format, other]);
        check(switches.Count == 0 && picker.Selected == null, "two matching anonymous sources cannot finish each other's swipe");
        Stroke(); Send(Raw(17, Report(4, 4, 1, 560, 2), Report(4, 0, 3, 560, 2)), [format, other]);
        check(switches.Count == 0 && picker.Selected == null, "changing physical devices cancels the original swipe");
        Stroke(); pad.Changed(Feed);
        Frame(4, 560); Frame(5, 420); Frame(6, 260); Frame(7, 260, bits: 2);
        check(switches.Count == 0 && picker.Selected == null, "a device-change notification clears the preview and gesture recognizer");
        foreach (ushort usage in new ushort[] { 0x54, 0x56, 0x42, 0x51, 48, 49 })
        {
            Stroke(); reader.Missing = usage; Frame(4, 390); reader.Missing = null; Frame(5, 390, bits: 2);
            check(switches.Count == 0 && picker.Selected == null, $"missing HID usage {usage:X2} cancels a stroke without committing");
        }
        Stroke(); Frame(4, 560, bits: 1); Frame(5, 560, bits: 2);
        check(switches.Count == 0 && picker.Selected == null, "palm rejection remains effective when a pad revokes contact confidence midway through a swipe");
        Stroke(); var broken = Raw(16, Report(4, 4, 1, 500));
        BitConverter.TryWriteBytes(broken.AsSpan(28), int.MaxValue);
        Send(broken);
        check(!Touchpad.Header(broken, out _, out _, out _) && !Touchpad.Header(new byte[20], out _, out _, out _) &&
            switches.Count == 0 && picker.Selected == null, "a truncated or oversized report batch cannot masquerade as a lift");
        pad.Reset();

        // Feed both the default immediate swipe and the opt-in scrub into
        // the same worker command as the live touchpad, on private windows.
        var slots = manager.Windows.Select(w => (w.Slot, w.Desk, w.Handle)).ToArray();
        var frames = handles.ToDictionary(h => h, Native.Frame);
        var layout = Snapshot().Windows.Select(w => (w.Slot, w.PreviewIndex, w.PreviewFrame)).ToArray();
        settings = settings with { Fingers = 3, Labs = new() }; view = Snapshot();
        Stroke(); Frame(4, 320); Frame(5, 120); Frame(6, 120, bits: 2);
        check(switches.SequenceEqual(["2"]) && picker.Selected == null, "default swipes cross multiple thresholds but request a single step");
        manager.Command(["switch-target", switches.Single()]); manager.Tick(true);
        check(manager.Current.Name == "2" && Native.Frame(second.H).Near(screen.Area) &&
            handles.Where(h => h != second.H).All(h => Native.Away(h, manager.Screens)),
            "the default touchpad command brings the selected workspace forward with no extra windows");

        settings = settings with { Labs = new() { ["swipe_scrub"] = true } }; view = Snapshot();
        switches.Clear(); Frame(7, 160); Frame(8, 310); Frame(9, 450);
        check(picker.Selected == "1" && switches.Count == 0 && manager.Current.Name == "2" && Native.Frame(second.H).Near(screen.Area),
            "scrubbing back leaves the real tiling in place until release");
        Frame(10, 450, bits: 2);
        manager.Command(["switch-target", switches.Single()]); manager.Tick(true);
        check(manager.Current.Name == "1" && slots.SequenceEqual(manager.Windows.Select(w => (w.Slot, w.Desk, w.Handle))) &&
            layout.SequenceEqual(Snapshot().Windows.Select(w => (w.Slot, w.PreviewIndex, w.PreviewFrame))),
            "a scrub round trip preserves both logical layouts, workspace assignments and slot order");
        check(handles.Where(h => h != second.H).All(h => Native.Frame(h).Near(frames[h])),
            "all visible frames return to their original bounds after a scrub round trip");
        // The first move parked a split tile. After visiting workspace 2 it
        // has a new full-width frame, which must stay intact during parking.
        var parked = Native.Frame(second.H);
        check(Native.Outside(second.H, manager.Screens) && frames[second.H].Width < parked.Width &&
            Math.Abs(parked.Width - screen.Area.Width) <= 2 && Math.Abs(parked.Height - screen.Area.Height) <= 2,
            "a parked window keeps its latest full tile size instead of the old split size");
        view = Snapshot(); Stroke(); Frame(4, 560, bits: 2);
        manager.Command(["switch-target", switches.Single()]); manager.Tick(true);
        check(manager.Current.Name == "2" && Native.Frame(second.H).Near(screen.Area),
            "the same window returns to the full tile after a second scrub");
        view = Snapshot(); switches.Clear();
        Frame(1, 180); Frame(2, 330); Frame(3, 480); Frame(4, 480, bits: 2);
        manager.Command(["switch-target", switches.Single()]); manager.Tick(true);
        check(handles.All(h => Native.Frame(h).Near(h == second.H ? parked : frames[h])),
            "the second complete scrub round trip preserves all visible and parked native frames");
        manager.Command(["pause"]);
        check(manager.Saved.Count == 0, "private touchpad integration check releases all parked windows");
        pad.Reset();
    }
}
