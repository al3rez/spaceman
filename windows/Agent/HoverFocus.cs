using System.Runtime.InteropServices;
namespace Spaceman;

// Sample pointer motion on the UI thread. Revalidate the tile, foreground and
// pointer on the worker before assigning focus. A rejected rest is never retried.
sealed class HoverFocus
{
    [StructLayout(LayoutKind.Sequential)]
    struct GuiInfo
    {
        public uint Size, Flags;
        public nint Active, Focus, Capture, MenuOwner, MoveSize, Caret;
        public Rectangle Cursor;
    }
    [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread, ref GuiInfo info);
    public static bool Busy()
    {
        if (Native.Down(1) || Native.Down(2) || Native.Down(4) || Native.Down(5) || Native.Down(6)) return true;
        GuiInfo info = new() { Size = (uint)Marshal.SizeOf<GuiInfo>() };
        return !GetGUIThreadInfo(0, ref info) || (info.Flags & 0x1e) != 0 || info.Capture != 0 || info.MenuOwner != 0;
    }
    Point? last;
    long since;
    uint armed;
    int generation;
    nint foreground;
    public void Reset() { last = null; armed = 0; }
    public uint Sample(long now, Point point, uint tile, nint front, int revision, bool blocked)
    {
        bool fresh = last == null || generation != revision || foreground != front;
        bool moved = last != point;
        last = point; generation = revision; foreground = front;
        if (fresh || blocked || tile == 0) { armed = 0; return 0; }
        if (moved) { armed = tile; since = now; return 0; }
        if (armed != tile) { armed = 0; return 0; }
        if (now - since < 150) return 0;
        armed = 0;
        return tile;
    }
    public static uint Tile(View view, nint hit, nint front)
    {
        if (hit == 0 || hit == front) return 0;
        return view.Windows.FirstOrDefault(w => w.Handle == (uint)hit && w.Visible && !w.Floating && !w.Scratch)?.Slot ?? 0;
    }
    public string[]? Probe(View view, int revision, bool blocked)
    {
        if (view.Paused || !view.Config.Lab("focus_follows_mouse")) { Reset(); return null; }
        Point p = Native.Pointer;
        nint front = Native.GetForegroundWindow();
        bool skip = blocked || Busy() || Native.Pid(front) == Environment.ProcessId;
        uint hit = skip ? 0 : Tile(view, Native.GetAncestor(Native.WindowFromPoint(p), 2), front);
        uint slot = Sample(Environment.TickCount64, p, hit, front, revision, skip);
        if (slot == 0) return null;
        return ["hover", slot.ToString(), p.X.ToString(), p.Y.ToString(), front.ToString(), revision.ToString()];
    }
}
