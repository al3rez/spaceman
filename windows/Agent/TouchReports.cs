namespace Spaceman;

// Decode complete WM_INPUT batches before forwarding any samples. The
// native reader and the fixture reader share the same capability mapping.
sealed partial class Touchpad
{
    internal interface IValues
    {
        bool Value(byte[] report, ushort page, ushort collection, ushort usage, out uint value);
        bool Buttons(byte[] report, ushort collection, out bool touching, out bool confident);
    }

    internal sealed record Finger(ushort Collection, Cap X, Cap Y, bool Confidence);
    internal sealed record Format(nint Device, int Size, byte Id, bool ScanTime, Finger[] Fingers, IValues Reader);
    internal static Format[] Formats(nint handle, int size, Cap[] values, Cap[] buttons, IValues reader)
    {
        List<Format> result = [];
        foreach (var id in values.Where(c => c.Page == 13 && c.Includes(0x54)).Select(c => c.Report).Distinct())
        {
            var caps = values.Where(c => c.Report == id).ToArray();
            bool stamp = caps.Any(c => c.Page == 13 && c.Includes(0x56));
            List<Finger> fingers = [];
            foreach (var group in caps.Where(c => c.Collection != 0).GroupBy(c => c.Collection))
            {
                if (!group.Any(c => c.Page == 13 && c.Includes(0x51))) continue;
                var x = group.FirstOrDefault(c => c.Page == 1 && c.Includes(48));
                var y = group.FirstOrDefault(c => c.Page == 1 && c.Includes(49));
                bool Button(ushort usage) => buttons.Any(b => b.Page == 13 && b.Report == id && b.Collection == group.Key && b.Includes(usage));
                if (x.Minimum >= x.Maximum || y.Minimum >= y.Maximum || !Button(0x42)) continue;
                fingers.Add(new(group.Key, x, y, Button(0x47)));
            }
            if (fingers.Count is > 0 and <= 16) result.Add(new(handle, size, id, stamp, fingers.ToArray(), reader));
        }
        return result.ToArray();
    }

    // A precision touchpad can send a null RAWINPUTHEADER.hDevice. Require
    // exactly one compatible digitizer. Never mix packets from two pads.
    internal static Format? Match(IEnumerable<Format> formats, nint handle, int size, byte id)
    {
        Format? match = null;
        foreach (var f in formats)
        {
            if (handle != 0 && f.Device != handle || f.Size != size || f.Id != 0 && id != f.Id) continue;
            if (match != null) return null;
            match = f;
        }
        return match;
    }

    internal static bool Header(byte[] bytes, out nint handle, out int size, out int count)
    {
        handle = 0; size = count = 0;
        if (bytes.Length is <= 32 or > 65536 || BitConverter.ToUInt32(bytes) != 2 ||
            BitConverter.ToUInt32(bytes, 4) != bytes.Length) return false;
        handle = (nint)BitConverter.ToInt64(bytes, 8);
        size = BitConverter.ToInt32(bytes, 24); count = BitConverter.ToInt32(bytes, 28);
        return size > 0 && count > 0 && 32 + (long)size * count == bytes.Length;
    }

    internal void Process(byte[] data, Format[] formats, Preferences settings, bool reverse, double at, Action<Gesture> run)
    {
        if (!Header(data, out var handle, out int size, out int count)) { run(frames.Cancel()); return; }
        for (int n = 0; n < count; n++)
        {
            var report = data.AsSpan(32 + n * size, size).ToArray();
            var format = Match(formats, handle, size, report[0]);
            if (format == null)
            {
                // A non-contact report on a composite device is unrelated.
                // An ambiguous contact report invalidates an in-flight scrub.
                if (handle == 0 && formats.Any(f => f.Size == size && (f.Id == 0 || f.Id == report[0])))
                    run(frames.Cancel());
                continue;
            }
            if (device != format.Device)
            {
                if (device != 0) run(frames.Cancel());
                device = format.Device;
            }
            var result = Decode(format, report, settings, reverse, at);
            if (result != null) run(result);
        }
    }

    Gesture? Decode(Format format, byte[] report, Preferences settings, bool reverse, double at)
    {
        var reader = format.Reader;
        if (!reader.Value(report, 13, 0, 0x54, out var total) || total > 16) return frames.Cancel();
        uint stamp = 0;
        if (format.ScanTime && !reader.Value(report, 13, 0, 0x56, out stamp)) return frames.Cancel();
        int needed = total == 0 ? frames.Remaining : (int)total;
        var batch = new List<Contact>(format.Fingers.Length);
        foreach (var finger in format.Fingers)
        {
            if (needed > 0 && batch.Count >= needed) break; // Trailing fields are padding.
            ushort link = finger.Collection;
            if (!reader.Buttons(report, link, out var down, out var confident)) return frames.Cancel();
            if (needed == 0)
            {
                if (down) return frames.Cancel();
                continue;
            }
            if (!reader.Value(report, 13, link, 0x51, out var id)) return frames.Cancel();
            double x = 0, y = 0;
            if (down)
            {
                if (!reader.Value(report, 1, link, 48, out var px) || !reader.Value(report, 1, link, 49, out var py))
                    return frames.Cancel();
                x = Normalize(px, finger.X);
                y = Normalize(py, finger.Y);
            }
            batch.Add(new(id, down, !finger.Confidence || confident, x, y));
        }
        return frames.Add((int)total, format.ScanTime ? stamp : null, batch, at, settings, reverse);
    }

    // HidP_GetUsageValue returns the raw bits, even for a signed logical axis.
    internal static double Normalize(uint raw, Cap axis)
    {
        long value = raw;
        if (axis.Minimum < 0 && axis.Bits is >= 1 and <= 32)
        {
            int shift = 32 - axis.Bits;
            value = (int)(raw << shift) >> shift;
        }
        return (value - axis.Minimum) / ((double)axis.Maximum - axis.Minimum);
    }
}
