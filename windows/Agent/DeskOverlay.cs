using System.Drawing.Drawing2D;

namespace Spaceman;

record Mini(string Kind, string? Desk, float[] Rect, uint Slot = 0, int Count = 0);
record DeskCanvas(float Width, float Height, Mini[] Nodes, float[]? Ring, float Pocket);
record SessionState(bool Active, bool Open, bool Changed, uint Slot, string? Desk, bool Local, bool Tray, uint[][] Apps, string[] Command, DeskCanvas? Canvas);

// The Windows UI supplies snapshots to the shared switcher on its UI thread.
// It owns no placement policy. Every action is re-checked on the worker.
sealed partial class DeskOverlay : Capsule
{
    readonly Func<bool> bright;
    readonly Action<string[], ViewWindow?> send;
    readonly System.Windows.Forms.Timer pulse = new() { Interval = 12 };
    View? view;
    internal SessionState? State { get; private set; }
    internal bool Running => State?.Active == true;
    protected override bool Interactive => true;
    bool held, dragging, altOnly;
    string revision = "";
    Point start, previous;
    Mini? source;
    readonly List<Mini> hits = [];
    Dictionary<uint, ViewWindow> windows = [];
    public DeskOverlay(Func<bool> light, Action<string[], ViewWindow?> send)
    {
        bright = light; this.send = send;
        Text = AccessibleName = "Desk switcher";
        pulse.Tick += (_, _) =>
        {
            if (!Running || !held) { pulse.Stop(); return; }
            if (!Modifiers()) { if (dragging) held = false; else Input("commit"); }
            else if (State?.Open != true) Input("tick");
        };
        Deactivate += (_, _) => { if (Running) Cancel(); };
    }
    internal Func<int, bool> Down = Native.Down;
    bool Modifiers() => Down(18) && (altOnly || Down(17));
    static object Snapshot(View v) => new
    {
        current = v.Current.Key,
        active = v.Active,
        focus = v.Focus,
        areas = v.Screens.Select(s => s.Area),
        desks = v.Desks.Select(d => new { d.Key, d.Name, d.Display, full = v.Full?.Contains(d.Key) == true }),
        windows = v.Windows.OrderByDescending(w => w.Recent).Select(w => new { w.Slot, w.App, w.Desk, w.Frame, preview = w.PreviewFrame, floating = w.Floating || w.Scratch || w.Pinned })
    };
    public void Press(View v, bool alt = false, bool backward = false)
    {
        if (v.Paused || !v.Config.Lab(alt ? "alt_tab" : "command_tab")) return;
        if (Running)
        {
            if (!held) { Input("tab", backward); return; }
            if (altOnly == alt) { Input("press", backward, heldNow: Modifiers()); return; }
            Cancel();
        }
        Begin(v, false, Down(18) && (alt || Down(17)), alt, backward);
    }
    public void OpenMenu(View v) => Begin(v, true, true);
    internal void Begin(View v, bool menu, bool down, bool alt = false, bool backward = false)
    {
        if (v.Paused) return;
        if (Running) Cancel();
        held = !menu; source = null; dragging = false; previous = Cursor.Position;
        marker = destination = RectangleF.Empty;
        altOnly = alt;
        SyncModel(v, menu ? "menu" : "start", down, backward);
        if (held && Running) pulse.Start();
    }
    internal void CancelAltTab() { if (altOnly) Cancel(); }
    public void Cancel() { if (Running) Input("cancel"); }
    void SyncModel(View v, string kind, bool down = true, bool backward = false)
    {
        var model = Snapshot(v);
        var next = Core.Encode(model);
        if (kind == "refresh" && revision == next) return;
        revision = next; view = v; windows = v.Windows.ToDictionary(w => w.Slot);
        if (source is { Slot: > 0 } s && !windows.ContainsKey(s.Slot)) { source = null; dragging = false; Capture = false; }
        Input(kind, backward, model: model, heldNow: down);
    }
    public void Sync(View v)
    {
        if (!Running) return;
        if (v.Paused || held && !v.Config.Lab(altOnly ? "alt_tab" : "command_tab")) { Cancel(); return; }
        SyncModel(v, "refresh"); Recolor(bright());
    }
    internal void Input(string kind, bool backward = false, Mini? hit = null, string? to = null, bool? floating = null, object? model = null, bool heldNow = true)
    {
        if (view == null) return;
        SessionState next;
        try
        {
            next = Core.Call<SessionState>(new { op = "switcher", @event = kind, backward, held = heldNow, desk = hit?.Desk, slot = hit?.Slot ?? 0, to, floating, drag = dragging, model });
        }
        catch (ArgumentException) { State = null; pulse.Stop(); Dismiss(true); return; }
        State = next;
        if (!next.Active)
        {
            pulse.Stop(); held = false; dragging = false; source = null; Capture = false;
            Dismiss(true);
        }
        else if (next.Open && (next.Changed || kind is "refresh" or "paint"))
        {
            bool first = !Visible;
            LayoutStage();
            if (first && Visible) Activate();
        }
        if (next.Command is ["selected", var value, ..])
        {
            if (uint.TryParse(value, out var id) && windows.TryGetValue(id, out var choice)) send(next.Command, choice);
        }
        else if (next.Command.Length > 0) send(next.Command, null);
    }
    // The focused form and the global shortcut window use the same key mapping.
    internal bool HandleKey(Keys keys)
    {
        if (State?.Open != true) return false;
        var code = keys & Keys.KeyCode;
        bool back = keys.HasFlag(Keys.Shift);
        string? key = code switch
        {
            Keys.Escape => "cancel",
            Keys.Enter => "commit",
            Keys.D => "filter",
            Keys.F => "float",
            Keys.M => "bring",
            Keys.Q => "quit",
            Keys.H when back => "hide",
            Keys.Oemtilde => "grave",
            Keys.Space or Keys.Tab => "tab",
            Keys.Left or Keys.H => "left",
            Keys.Right or Keys.L => "right",
            Keys.Up or Keys.K => "up",
            Keys.Down or Keys.J => "down",
            Keys.D0 => "10",
            >= Keys.D1 and <= Keys.D9 => (code - Keys.D0).ToString(),
            _ => null
        };
        if (key == null) return false;
        Input(key, back); return true;
    }
    protected override bool ProcessCmdKey(ref Message msg, Keys keys)
    {
        if ((keys & Keys.KeyCode) == Keys.Q && ((long)msg.LParam & (1L << 30)) != 0) return true;
        if ((keys & Keys.KeyCode) == Keys.F4 && keys.HasFlag(Keys.Alt)) { Cancel(); return true; }
        return HandleKey(keys) || base.ProcessCmdKey(ref msg, keys);
    }
    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Cancel(); return; }
        base.OnFormClosing(e);
    }
    protected override void Dispose(bool disposing) { if (disposing) pulse.Dispose(); base.Dispose(disposing); }
    Mini? Hit(PointF p) => hits.LastOrDefault(h => BoundsOf(h.Rect).Contains(p));
    protected override bool Inside(PointF p) => Hit(p) != null || pill.Contains(p);
    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        source = Hit(Local(e.Location)); start = Cursor.Position;
        if (source != null) Capture = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = Cursor.Position;
        if (pos == previous) return;
        previous = pos;
        if (source != null)
        {
            if (source.Slot != 0 && !dragging && Math.Abs(pos.X - start.X) + Math.Abs(pos.Y - start.Y) > 6 * scale)
            {
                dragging = true; Input("paint");
            }
            if (dragging) Render();
            return;
        }
        var hit = Hit(Local(e.Location));
        Cursor = hit != null ? Cursors.Hand : Cursors.Default;
        if (hit?.Desk != null) Input("hover", hit: hit);
    }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (source == null) return;
        var origin = source; var drop = Hit(Local(e.Location));
        bool moved = dragging; source = null; dragging = false; Capture = false;
        if (moved)
        {
            if (drop?.Kind is "orb" or "pocket" or "more") Input("drop", hit: origin, to: origin.Desk, floating: true);
            else if (drop?.Desk != null && drop.Kind != "app") Input("drop", hit: origin, to: drop.Desk, floating: false);
            else Input("paint");
        }
        else if (drop?.Kind == origin.Kind && drop.Slot == origin.Slot && drop.Desk == origin.Desk && origin.Desk != null) Input("click", hit: origin);
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && source != null && !Native.Down(1) && dragging) { dragging = false; source = null; Input("paint"); }
    }
}
