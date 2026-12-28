using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Spaceman;

sealed class DesktopUnavailableException() : IOException("Desktop observation incomplete. Retrying.");

static partial class Native
{
    const string U = "user32.dll";
    internal delegate bool Visitor(nint hwnd, nint unused);
    [StructLayout(LayoutKind.Sequential)]
    struct R { public int L, T, Rt, B; public Box Box => new(L, T, Rt - L, B - T); }
    [DllImport(U)] static extern bool EnumWindows(Visitor visitor, nint data);
    [DllImport(U)] static extern bool EnumChildWindows(nint parent, Visitor visitor, nint data);
    // Window placement and recovery always validate the physical host. Only
    // app rules, labels and icons use a hosted surface's process identity.
    public static (string App, int Pid)? HostedApp(nint parent, int host)
    {
        var candidates = new Dictionary<int, bool>();
        EnumChildWindows(parent, (child, _) =>
        {
            int pid = Pid(child);
            if (pid <= 0 || pid == host) return true;
            var name = new StringBuilder(256);
            GetClassNameW(child, name, name.Capacity);
            bool core = name.ToString() == "Windows.UI.Core.CoreWindow";
            if (core || IsWindowVisible(child)) candidates[pid] = core || candidates.GetValueOrDefault(pid);
            return true;
        }, 0);
        return PickHosted(candidates.Select(p => (p.Key, p.Value, Identity(p.Key)?.App)));
    }
    internal static (string App, int Pid)? PickHosted(IEnumerable<(int pid, bool core, string? app)> children)
    {
        var valid = children.Where(c => c.app != null && c.app is not ("applicationframehost.exe" or "runtimebroker.exe" or "textinputhost.exe")).ToArray();
        var preferred = valid.Where(c => c.core).ToArray();
        var choices = preferred.Length > 0 ? preferred : valid;
        return choices.Length == 1 ? (choices[0].app!, choices[0].pid) : null;
    }
    [DllImport(U)] static extern bool GetWindowRect(nint h, out R r);
    [DllImport(U)] static extern uint GetWindowThreadProcessId(nint h, out int pid);
    [DllImport(U)] public static extern bool IsWindow(nint h);
    [DllImport(U)] public static extern bool IsWindowVisible(nint h);
    [DllImport(U)] public static extern bool IsIconic(nint h);
    [DllImport(U)] public static extern bool IsZoomed(nint h);
    [DllImport(U)] static extern bool IsHungAppWindow(nint h);
    [DllImport(U)] static extern nint SendMessageTimeoutW(nint handle, uint message, nint w, nint l, uint flags, uint timeout, out nuint result);
    public static bool Responsive(nint h) => !IsHungAppWindow(h) && SendMessageTimeoutW(h, 0, 0, 0, 0x23, 35, out _) != 0;
    [DllImport(U)] public static extern nint GetForegroundWindow();
    [DllImport(U)] static extern bool SetForegroundWindow(nint h);
    [DllImport(U)] static extern nint GetWindow(nint h, int cmd);
    [DllImport(U)] static extern int GetWindowLongW(nint h, int ix);
    [DllImport(U, CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport(U, CharSet = CharSet.Unicode)] static extern int GetClassNameW(nint h, StringBuilder s, int n);
    [DllImport(U)] static extern bool SetWindowPos(nint h, nint after, int x, int y, int w, int height, uint flags);
    [DllImport(U)] static extern bool ShowWindowAsync(nint h, int mode);
    [DllImport(U)] public static extern short GetAsyncKeyState(int k);
    [DllImport(U)] public static extern bool RegisterHotKey(nint h, int id, uint mods, uint key);
    [DllImport(U)] public static extern bool UnregisterHotKey(nint h, int id);
    [DllImport(U)] static extern short VkKeyScanExW(char k, nint layout);
    [DllImport(U)] static extern nint GetKeyboardLayout(uint id);
    public static nint InputLayout => GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), out _));
    [DllImport(U)] public static extern bool GetCursorPos(out Point p);
    [DllImport(U)] public static extern bool SetCursorPos(int x, int y);
    [DllImport(U)] public static extern nint WindowFromPoint(Point p);
    [DllImport(U)] public static extern nint GetAncestor(nint h, int flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int attr, out R r, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int attr, out int value, int size);
    public static bool Down(int key) => GetAsyncKeyState(key) < 0;
    public static Point Pointer { get { GetCursorPos(out var p); return p; } }
    public static int Pid(nint h) { GetWindowThreadProcessId(h, out var pid); return pid; }
    public static string Title(nint h) { var s = new StringBuilder(2048); GetWindowTextW(h, s, s.Capacity); return s.ToString(); }
    public static (string App, long Birth)? Identity(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return (p.ProcessName.ToLowerInvariant() + ".exe", p.StartTime.ToFileTimeUtc());
        }
        catch { return null; }
    }
    public static bool Same(nint h, int pid, long birth) => IsWindow(h) && Pid(h) == pid && Identity(pid)?.Birth == birth;
    public static bool Cloaked(nint h) => DwmGetWindowAttribute(h, 14, out int v, 4) == 0 && v != 0;
    internal static Box SurfaceBounds(nint h) => GetWindowRect(h, out R r) ? r.Box : default;
    public static Box Frame(nint h)
    {
        if (DwmGetWindowAttribute(h, 9, out R r, 16) != 0 || r.Rt <= r.L) GetWindowRect(h, out r);
        return r.Box;
    }
    internal static bool TileableStyle(nint h)
    {
        var ex = GetWindowLongW(h, -20);
        if ((ex & (0x80 | 0x08000000 | 0x8)) != 0) return false;
        var style = GetWindowLongW(h, -16);
        return (style & 0x40000000) == 0 && ((style & 0x00C40000) != 0 || (ex & 0x40000) != 0);
    }
    public static List<nint> Windows()
    {
        List<nint> result = [];
        if (!EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || Pid(h) == Environment.ProcessId || GetWindow(h, 4) != 0) return true;
            if (!TileableStyle(h)) return true;
            var s = new StringBuilder(256); GetClassNameW(h, s, 256);
            if (s.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow" or "#32770" or "XamlExplorerHostIslandWindow") return true;
            result.Add(h); return true;
        }, 0)) throw new DesktopUnavailableException();
        result.Reverse(); return result;
    }
    public static Box[] Fronts(nint h, Box area)
    {
        List<Box> fronts = [];
        if (h == 0 || !IsWindow(h)) return [];
        HashSet<nint> seen = [];
        for (nint next = GetWindow(h, 3); next != 0 && seen.Count < 256 && seen.Add(next); next = GetWindow(next, 3))
        {
            if (Pid(next) == Environment.ProcessId || !IsWindowVisible(next) || IsIconic(next) || Cloaked(next)) continue;
            var box = Frame(next);
            if (box.Rect.IntersectsWith(area.Rect)) fronts.Add(box);
        }
        return fronts.ToArray();
    }
    public static bool Resizable(nint h) => (GetWindowLongW(h, -16) & 0x40000) != 0;
    public static bool Exclusive(nint h, Box b, Display d) => !IsZoomed(h) && b.Near(d.Bounds) && (GetWindowLongW(h, -16) & 0xc00000) == 0;
    static bool WaitFor(Func<bool> ready)
    {
        for (int i = 0; i < 25; i++) { if (ready()) return true; Thread.Sleep(8); }
        return ready();
    }
    public static bool Show(nint h, int mode, Func<bool> ready)
    {
        if (IsHungAppWindow(h)) return false;
        ShowWindowAsync(h, mode); return WaitFor(ready);
    }
    public static bool Restore(nint h) => Reveal(h, false);
    public static bool Unminimize(nint h, bool floating)
    {
        // SW_RESTORE honors the pre-minimize display mode. Only tiles need
        // to come out of native maximization before joining the split.
        if (!floating) return Restore(h);
        return !IsIconic(h) || Show(h, 9, () => !IsIconic(h)) && AwaitFrame(h, null);
    }
    public static bool Reveal(nint h, bool maximize)
    {
        bool changed = false;
        if (!IsWindowVisible(h))
        {
            if (!Show(h, 4, () => IsWindowVisible(h))) return false;
            changed = true;
        }
        // SW_RESTORE may return an iconic window to its maximized state.
        // Unminimize first, then independently converge to the intended mode.
        if (IsIconic(h))
        {
            if (!Show(h, 9, () => !IsIconic(h))) return false;
            changed = true;
        }
        if (IsZoomed(h) != maximize)
        {
            if (!Show(h, maximize ? 3 : 9, () => !IsIconic(h) && IsZoomed(h) == maximize)) return false;
            changed = true;
        }
        return !changed || AwaitFrame(h, null);
    }
    static bool AwaitFrame(nint h, Box? initial)
    {
        Box previous = default, previousRaw = default;
        int stable = 0;
        return WaitFor(() =>
        {
            if (!GetWindowRect(h, out var raw) || IsIconic(h)) return false;
            var current = Frame(h);
            bool ready = current.Width > 0 && current.Height > 0 && current.X > -31000 && current.Y > -31000 &&
                (!initial.HasValue || current != initial.Value);
            stable = ready && current == previous && raw.Box == previousRaw ? stable + 1 : 0;
            previous = current; previousRaw = raw.Box;
            return stable >= 3;
        });
    }
    public static bool Park(nint h) => IsIconic(h) || Show(h, 7, () => IsIconic(h) || !IsWindowVisible(h));
    [DllImport(U)] static extern nint GetShellWindow();
    public static void FocusDesktop() => SetForegroundWindow(GetShellWindow());
    public static bool Outside(nint h, Display[] screens)
    {
        if (!GetWindowRect(h, out var raw) || raw.Rt <= raw.L || raw.B <= raw.T) return false;
        return !screens.Any(s => s.Bounds.Rect.IntersectsWith(raw.Box.Rect));
    }
    public static bool Away(nint h, Display[] screens) => IsIconic(h) || !IsWindowVisible(h) || Outside(h, screens);
    internal static int ParkingColumn(Display[] screens, int width)
    {
        int right = screens.Max(s => s.Bounds.Rect.Right) + 64;
        return right + width < 31000 ? right : screens.Min(s => s.Bounds.X) - 64 - width;
    }
    public static bool ParkAway(nint h, Display[] screens)
    {
        if (Away(h, screens)) return true;
        if (IsHungAppWindow(h)) return false;
        // Keep the HWND, Z order and size. Leave space for the non-client shadow.
        // Windows owns maximized placement. Fall back to minimizing such windows
        // and applications which constrain themselves to a visible work area.
        if (!IsZoomed(h) && GetWindowRect(h, out var r))
        {
            int x = ParkingColumn(screens, r.Rt - r.L);
            if (x > -31000 && SetWindowPos(h, 0, x, r.T, 0, 0, 0x4215) && WaitFor(() => Away(h, screens))) return true;
        }
        return Park(h);
    }
    public static bool Focus(nint h)
    {
        if (GetForegroundWindow() == h) return true;
        if (IsIconic(h)) return false;
        return SetForegroundWindow(h) || GetForegroundWindow() == h;
    }
    // Preview writes are reversible, asynchronous and never activate, unhide,
    // restore or change the stacking order of a sibling under the pointer.
    public static bool PreviewMove(nint h, Box b, Box? expected = null)
    {
        if (b.Width <= 0 || b.Height <= 0 || !IsWindowVisible(h) || IsIconic(h) || IsZoomed(h) ||
           Cloaked(h) || IsHungAppWindow(h) || !GetWindowRect(h, out var r)) return false;
        var f = Frame(h);
        if (expected is { } seen && f != seen) return false;
        int dx = r.L - f.X, dy = r.T - f.Y, dw = r.Box.Width - f.Width, dh = r.Box.Height - f.Height;
        if (Math.Abs(dx) > 128 || Math.Abs(dy) > 128 || Math.Abs(dw) > 256 || Math.Abs(dh) > 256) return false;
        return SetWindowPos(h, 0, b.X + dx, b.Y + dy, b.Width + dw, b.Height + dh, 0x4214);
    }
    public static bool Place(nint h, Box b, bool revealed = false)
    {
        if (b.Width <= 0 || b.Height <= 0 || IsHungAppWindow(h)) return false;
        if (revealed ? !IsWindowVisible(h) || IsIconic(h) || IsZoomed(h) || Cloaked(h) : !Restore(h)) return false;
        bool moved = false;
        for (int pass = 0; pass < 2; pass++)
        {
            if (!GetWindowRect(h, out R r) || IsIconic(h)) return false;
            var f = Frame(h);
            if (f.Near(b)) return true;
            var raw = r.Box;
            int dx = raw.X - f.X, dy = raw.Y - f.Y, dw = raw.Width - f.Width, dh = raw.Height - f.Height;
            if (Math.Abs(dx) > 128 || Math.Abs(dy) > 128 || Math.Abs(dw) > 256 || Math.Abs(dh) > 256)
            {
                if (!AwaitFrame(h, null)) return false;
                continue;
            }
            if (!SetWindowPos(h, 0, b.X + dx, b.Y + dy, b.Width + dw, b.Height + dh, 0x4014)) return false;
            if (!WaitFor(() => Frame(h) is var now && (now.Near(b) || !now.Near(f))))
            {
                // The size request can be accepted with no movement when the
                // client is already right at its minimum. Recovery separately
                // checks the exact final frame and never retires on this alone.
                return moved || (Math.Abs(f.X - b.X) <= 2 && Math.Abs(f.Y - b.Y) <= 2 &&
                    f.Width >= b.Width && f.Height >= b.Height && Responsive(h) && Frame(h).Near(f));
            }
            moved = true;
            if (Frame(h).Near(b)) return true;
            if (!AwaitFrame(h, null) || !GetWindowRect(h, out var final)) return false;
            var observed = Frame(h);
            if (observed.Near(b)) return true;
            // Retry only when the DWM insets changed. Stable clamping is an app minimum.
            if (final.Box.X - observed.X == dx && final.Box.Y - observed.Y == dy &&
               final.Box.Width - observed.Width == dw && final.Box.Height - observed.Height == dh) return true;
        }
        return moved;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Placement { public uint Length, Flags, Show; public Point Min, Max; public R Normal; }
    [DllImport(U)] static extern bool GetWindowPlacement(nint h, ref Placement position);
    [DllImport(U)] static extern bool SetWindowPlacement(nint h, ref Placement position);
    static Placement Position(nint h)
    {
        var value = new Placement { Length = (uint)Marshal.SizeOf<Placement>() };
        if (!GetWindowPlacement(h, ref value)) throw new InvalidOperationException("Window placement unavailable");
        return value;
    }
    public static Box Normal(nint h) => Position(h).Normal.Box;
    static bool SetNormal(nint h, Box normal, bool hidden = false)
    {
        var p = Position(h);
        if (hidden) p.Show = 0;
        p.Normal = new R { L = normal.X, T = normal.Y, Rt = normal.X + normal.Width, B = normal.Y + normal.Height };
        p.Flags |= 4; // WPF_ASYNCWINDOWPLACEMENT
        return SetWindowPlacement(h, ref p) && WaitFor(() => Normal(h).Near(normal));
    }
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    struct OutputPath { [FieldOffset(36)] public uint Technology; }
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    struct Mode { [FieldOffset(0)] public uint Type; }
    [DllImport(U)] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport(U)] static extern int QueryDisplayConfig(uint flags, ref uint count, [Out] OutputPath[] paths, ref uint modes, [Out] Mode[] info, nint topology);
    internal static bool[]? DisplayConnections()
    {
        // QDC_ONLY_ACTIVE_PATHS includes mirrored outputs, even when WinForms
        // exposes only one Screen. The path count can change between calls.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(2, out uint n, out uint m) != 0 || n is 0 or > 256 || m is 0 or > 1024) return null;
            var paths = new OutputPath[n];
            int result = QueryDisplayConfig(2, ref n, paths, ref m, new Mode[m], 0);
            if (result == 122) continue; // ERROR_INSUFFICIENT_BUFFER
            if (result != 0 || n == 0 || n > paths.Length) return null;
            return ClassifyConnections(paths.Take((int)n).Select(p => p.Technology));
        }
        return null;
    }
    internal static bool[]? ClassifyConnections(IEnumerable<uint> outputs)
    {
        var technologies = outputs.ToArray();
        if (technologies.Length == 0 || technologies.Contains(uint.MaxValue)) return null;
        // LVDS, embedded DisplayPort, embedded UDI, and INTERNAL.
        return technologies.Select(t => t is 6 or 11 or 13 or 0x80000000).ToArray();
    }

    public static bool Recover(Original r, Display[] ds)
    {
        nint h = (nint)r.Handle;
        if (!IsWindow(h) || Pid(h) != r.Pid) return true;
        var ident = Identity(r.Pid);
        if (ident == null) return false;
        if (ident.Value.Birth != r.Birth) return true;
        if (!r.Parked && !IsWindowVisible(h)) return r.Normal is Box hidden && SetNormal(h, hidden, true);
        bool keepMinimized = IsIconic(h) && !r.Parked;
        if (keepMinimized) return r.Normal is Box normal && SetNormal(h, normal) && IsIconic(h);
        if (r.Zoom && r.Normal is Box previous)
        {
            if (!IsZoomed(h) && !Show(h, 3, () => IsZoomed(h))) return false;
            return SetNormal(h, previous) && IsZoomed(h);
        }
        var target = ds.Any(d => d.Area.Rect.IntersectsWith(r.Frame.Rect)) ? r.Frame : r.Frame.Fit(ds[0].Area);
        if (!Place(h, target)) return false;
        if (r.Zoom && !Show(h, 3, () => IsZoomed(h))) return false;
        var f = Frame(h);
        return !IsIconic(h) && ds.Any(d => d.Area.Rect.IntersectsWith(f.Rect)) &&
            (r.Zoom ? IsZoomed(h) : f.Near(target));
    }
    public static (uint Mod, uint Code) Chord(string chord, nint layout = 0)
    {
        var parts = chord.ToLowerInvariant().Split('+');
        uint mods = 0x4000;
        foreach (var mod in parts.SkipLast(1)) mods |= mod switch { "alt" => 1u, "ctrl" => 2u, "shift" => 4u, "cmd" => 8u, _ => 0u };
        var key = chord.EndsWith("++", StringComparison.Ordinal) ? "+" : parts[^1];
        var scan = key.Length == 1 ? VkKeyScanExW(key[0], layout == 0 ? InputLayout : layout) : -1;
        // VkKeyScanEx includes the Shift, Ctrl and Alt state needed to type
        // punctuation on this layout. Digits remain the physical number row.
        if (scan != -1 && !char.IsAsciiLetterOrDigit(key[0]))
        {
            if ((scan & 0x100) != 0) mods |= 4;
            if ((scan & 0x200) != 0) mods |= 2;
            if ((scan & 0x400) != 0) mods |= 1;
        }
        uint k = key switch
        {
            "space" => 32,
            "tab" => 9,
            "return" or "enter" => 13,
            "esc" or "escape" => 27,
            "backspace" => 8,
            "delete" or "forwarddelete" => 46,
            "left" => 37,
            "right" => 39,
            "up" => 38,
            "down" => 40,
            "home" => 36,
            "end" => 35,
            "pageup" => 33,
            "pagedown" => 34,
            _ when key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]) => char.ToUpperInvariant(key[0]),
            _ when scan != -1 => (uint)(scan & 255),
            _ when key.StartsWith('f') && int.TryParse(key[1..], out int f) && f is >= 1 and <= 24 => (uint)(111 + f),
            _ => 0
        };
        return (mods, k);
    }
}
