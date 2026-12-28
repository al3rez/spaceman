using System.Runtime.InteropServices;

namespace Spaceman;

// Only subscribe to the digitizer touchpad collection. Reports stay in memory.
sealed partial class Touchpad
{
    [StructLayout(LayoutKind.Sequential)]
    struct Device { public ushort Page, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct Cap
    {
        [FieldOffset(0)] public ushort Page;
        [FieldOffset(2)] public byte Report;
        [FieldOffset(12)] public byte Range;
        [FieldOffset(18)] public ushort Bits;
        [FieldOffset(58)] public ushort LastUsage;
        public readonly bool Includes(ushort id) => Usage == id || Range != 0 && id >= Usage && id <= LastUsage;
        [FieldOffset(6)] public ushort Collection;
        [FieldOffset(40)] public int Minimum;
        [FieldOffset(44)] public int Maximum;
        [FieldOffset(56)] public ushort Usage;
    }
    [DllImport("user32.dll")] static extern bool RegisterRawInputDevices(ref Device device, uint count, uint size);
    [DllImport("user32.dll")] static extern uint GetRawInputData(nint h, uint cmd, byte[]? bytes, ref uint len, uint header);
    [DllImport("user32.dll")] static extern uint GetRawInputDeviceInfoW(nint h, uint cmd, byte[]? bytes, ref uint len);
    [DllImport("hid.dll")] static extern int HidP_GetValueCaps(int type, [Out] Cap[] caps, ref ushort len, byte[] descriptor);
    [DllImport("hid.dll")] static extern int HidP_GetUsageValue(int type, ushort page, ushort link, ushort usage, out uint value, byte[] descriptor, byte[] report, uint size);
    [DllImport("hid.dll")] static extern int HidP_GetUsages(int type, ushort page, ushort link, [Out] ushort[] usages, ref uint len, byte[] descriptor, byte[] report, uint size);
    [DllImport("hid.dll")] static extern int HidP_GetButtonCaps(int type, [Out] Cap[] caps, ref ushort len, byte[] descriptor);
    [StructLayout(LayoutKind.Explicit, Size = 44)]
    struct Parameters { [FieldOffset(0)] public uint Version; [FieldOffset(16)] public uint Settings; }
    [DllImport("user32.dll")] static extern bool SystemParametersInfoW(uint action, uint size, ref Parameters p, uint flags);
    static bool Reversed()
    {
        var p = new Parameters { Version = 1 };
        return SystemParametersInfoW(0xae, (uint)Marshal.SizeOf<Parameters>(), ref p, 0) && (p.Settings & (1u << 9)) != 0;
    }
    const int Success = 0x110000;
    Preferences? config;
    nint device;
    Format[]? devices;
    readonly TouchFrames frames = new();
    bool reversed;
    long lastInput;
    bool registered;
    public bool Set(nint target, Preferences? c)
    {
        config = c;
        bool enable = c?.Swipe == true;
        Reset();
        if (!enable && !registered) return true;
        // RIDEV_INPUTSINK | RIDEV_DEVNOTIFY, or RIDEV_REMOVE on unbind.
        var raw = new Device { Page = 13, Usage = 5, Target = enable ? target : 0, Flags = enable ? 0x2100u : 1u };
        if (!RegisterRawInputDevices(ref raw, 1, (uint)Marshal.SizeOf<Device>())) return false;
        registered = enable;
        return true;
    }
    public void Reset()
    {
        devices = null; device = 0; lastInput = 0; frames.Reset();
    }
    public void Changed(Action<Gesture> run)
    {
        bool active = frames.HasContacts;
        Reset();
        run(active ? frames.Cancel() : new(false, 0));
    }
    public void Input(nint data, Action<Gesture> run)
    {
        if (config == null || !config.Swipe) return;
        if (Native.Down(1)) { run(frames.Cancel()); return; }
        const uint header = 24; uint len = 0;
        if (GetRawInputData(data, 0x10000003, null, ref len, header) != 0 || len < 33 || len > 65536)
        { run(frames.Cancel()); return; }
        var bytes = new byte[len];
        if (GetRawInputData(data, 0x10000003, bytes, ref len, header) != bytes.Length)
        { run(frames.Cancel()); return; }
        long now = Environment.TickCount64;
        if (lastInput == 0 || now - lastInput > 500) reversed = Reversed();
        lastInput = now;
        if (!Header(bytes, out var source, out _, out _)) { run(frames.Cancel()); return; }
        devices ??= Discover();
        if (source != 0 && devices?.Any(f => f.Device == source) != true)
        {
            // A device can send its first packet before the device list has
            // caught up with arrival. Its own input handle is authoritative.
            var direct = Identify(source);
            if (direct.Length == 0) { run(frames.Cancel()); return; }
            devices = [.. devices ?? [], .. direct];
        }
        if (devices == null) { run(frames.Cancel()); return; }
        Process(bytes, devices, config, reversed, now / 1000.0, run);
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Entry { public nint Device; public uint Type; }
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    struct HidCaps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort Page;
        [FieldOffset(4)] public ushort Size;
        [FieldOffset(46)] public ushort Buttons;
        [FieldOffset(48)] public ushort Values;
    }
    [DllImport("user32.dll")] static extern uint GetRawInputDeviceList([Out] Entry[]? devices, ref uint count, uint size);
    [DllImport("hid.dll")] static extern int HidP_GetCaps(byte[] descriptor, out HidCaps caps);

    // Only request preparsed data from touchpads. Keep descriptors private to
    // this input registration and discard them on hotplug, pause or wake.
    internal static string Availability(Format[]? formats) => formats?.Select(f => f.Device).Distinct().Count() switch
    {
        null => "Windows could not check connected touchpads.",
        0 => "No compatible Precision Touchpad detected.",
        1 => "One Precision Touchpad detected.",
        int n => $"{n} Precision Touchpads detected."
    };
    internal static Format[]? Discover()
    {
        uint count = 0, stride = (uint)Marshal.SizeOf<Entry>();
        if (GetRawInputDeviceList(null, ref count, stride) != 0 || count > 4096) return null;
        if (count == 0) return [];
        var devices = new Entry[count];
        uint read = GetRawInputDeviceList(devices, ref count, stride);
        if (read > devices.Length) return null;
        List<Format> formats = [];
        foreach (var entry in devices.Take((int)read))
        {
            if (entry.Type != 2 || entry.Device == 0) continue;
            uint length = 32;
            var info = new byte[length];
            BitConverter.TryWriteBytes(info, length);
            if (GetRawInputDeviceInfoW(entry.Device, 0x2000000b, info, ref length) != 32 ||
                BitConverter.ToUInt16(info, 20) != 13 || BitConverter.ToUInt16(info, 22) != 5) continue;
            formats.AddRange(Identify(entry.Device));
        }
        return formats.ToArray();
    }

    static Format[] Identify(nint h)
    {
        uint len = 0;
        if (GetRawInputDeviceInfoW(h, 0x20000005, null, ref len) != 0 || len == 0 || len > 65536) return [];
        var descriptor = new byte[len];
        if (GetRawInputDeviceInfoW(h, 0x20000005, descriptor, ref len) != descriptor.Length ||
            HidP_GetCaps(descriptor, out var caps) != Success || caps.Page != 13 || caps.Usage != 5 ||
            caps.Size == 0 || caps.Values is 0 or > 1024 || caps.Buttons is 0 or > 1024) return [];
        var values = new Cap[caps.Values];
        var buttons = new Cap[caps.Buttons];
        if (HidP_GetValueCaps(0, values, ref caps.Values, descriptor) != Success ||
            HidP_GetButtonCaps(0, buttons, ref caps.Buttons, descriptor) != Success) return [];
        return Formats(h, caps.Size, values, buttons, new Reader(descriptor));
    }

    sealed class Reader(byte[] descriptor) : IValues
    {
        readonly ushort[] active = new ushort[32];
        public bool Value(byte[] report, ushort page, ushort collection, ushort usage, out uint value) =>
            HidP_GetUsageValue(0, page, collection, usage, out value, descriptor, report, (uint)report.Length) == Success;
        public bool Buttons(byte[] report, ushort collection, out bool touching, out bool confident)
        {
            touching = confident = false;
            uint used = (uint)active.Length;
            if (HidP_GetUsages(0, 13, collection, active, ref used, descriptor, report, (uint)report.Length) != Success ||
                used > active.Length) return false;
            var buttons = active.AsSpan(0, (int)used);
            touching = buttons.Contains((ushort)0x42);
            confident = buttons.Contains((ushort)0x47);
            return true;
        }
    }
}
