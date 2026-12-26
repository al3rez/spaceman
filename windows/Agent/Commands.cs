using System.Text.Json;

namespace Spaceman;

partial class Manager
{
    public string? Scrub;
    public Desk Resolve(string value, int? monitor = null)
    {
        int display = monitor ?? Current.Display;
        if (value is "next" or "prev")
        {
            var list = Desks.Where(d => d.Display == display).ToList();
            var ix = list.IndexOf(Active(display)) + (value == "next" ? 1 : -1);
            return ix >= 0 && ix < list.Count ? list[ix] : Active(display);
        }
        return Desks.Where(d => d.Name.Equals(value, StringComparison.OrdinalIgnoreCase) || d.Key == value)
            .OrderByDescending(d => d.Display == display).FirstOrDefault() ?? throw new ArgumentException("Workspace is not enabled");
    }
    public void Activate(Desk d)
    {
        if (S.Current != d.Key) { S.Previous = S.Current; shown = 0; }
        string display = Screens[d.Display].Name;
        if (S.Active.TryGetValue(display, out var old) && old != d.Key) S.PreviousByDisplay[display] = old;
        S.Current = d.Key; S.Active[display] = d.Key;
    }
    void Switch(Desk d, Window? exact = null, bool cycle = true)
    {
        CancelDrag();
        bool same = S.Current == d.Key;
        // Apply restores each binding independently. Never roll back responsive
        // windows because one application has stopped pumping its message loop.
        Activate(d);
        requested = SwitchFocus(d, exact, same && cycle);
        if (requested == null) intent = null;
        preserveEmpty = requested == null ? ManagedFront() : 0;
        if (exact?.Scratch == true) { shown = exact.Slot; exact.Target = Summon(exact, d); }
        LaunchFor(d);
        UI?.Invoke("hud");
    }
    public Placeholder[] Placeholders() => Desks.Where(d => Visible(d) && !S.Get(d.Key).Full).SelectMany(d => S.Get(d.Key).LaunchCards).ToArray();
    IEnumerable<Window> Ordered(Desk d)
    {
        var slots = LayoutFor(d).Tiles.Select(t => t.Slot);
        return slots.Select(slot => Windows.FirstOrDefault(w => w.Slot == slot)).OfType<Window>().Where(Visible).Concat(Windows.Where(w => Belongs(w, d) && (w.Floating || w.Scratch) && Visible(w)));
    }
    Window? Cycle(Desk d, Window? w, int step, bool wrap, bool onlyTiles = false)
    {
        var list = Ordered(d).Where(w => !onlyTiles || !w.Floating && !w.Scratch).ToList();
        if (list.Count == 0) return null;
        int n = list.IndexOf(w!) + step;
        return wrap ? list[(n + list.Count) % list.Count] : list.ElementAtOrDefault(n);
    }
    record NavigationHit(uint Slot, int Display);
    record Destination(Desk Desk, Window? Window);
    Destination? Target(Window? w, string direction, bool reorder = false)
    {
        if (direction is not ("left" or "right" or "up" or "down")) throw new ArgumentException("Invalid direction");
        var home = w == null ? Current : ShownDesk(w);
        if (w is { Floating: false, Scratch: false } && S.Get(home.Key).Full)
        {
            var adjacent = Cycle(home, w, direction is "left" or "up" ? -1 : 1, false, true);
            if (adjacent != null) return new(home, adjacent);
        }
        var outputs = Desks.Where(Visible).Select(d => new { d.Display, Screens[d.Display].Area });
        var tiles = Windows.Where(x => Visible(x) && !x.Floating && !x.Scratch).Select(x => new
        {
            x.Slot,
            DeskOf(x.Desk).Display,
            frame = x.Target ?? x.Frame,
            accepted = x.Frame,
            x.Recent
        });
        var hit = Core.Call<NavigationHit>(new
        {
            op = "target",
            tiles,
            outputs,
            focus = w?.Slot ?? 0,
            origin = w?.Frame,
            current = home.Display,
            reorder,
            source = direction,
            Config.Layout,
            Config.Spacing
        });
        if (hit.Display < 0) return null;
        var desk = Active(hit.Display);
        if (hit.Slot == 0)
        {
            // The synthetic tile represents an output without tiled windows.
            // A visible float there can still take focus.
            var card = Windows.Where(x => Visible(x) && Belongs(x, desk)).MaxBy(x => x.Recent);
            return new(desk, card);
        }
        return new(desk, Windows.Single(x => x.Slot == hit.Slot));
    }
    void Move(Window w, Desk d, bool follow)
    {
        if (w.Omitted?.SteadyAt != null) w.Floating = true;
        if (w.Desk != d.Key) w.TileMemory = null;
        w.Desk = d.Key; w.Scratch = false; w.Pinned = false; w.Pending = 0;
        if (w.Floating) w.Target = (w.FloatFrame ?? w.Frame).Fit(Screens[d.Display].Area);
        if (follow) Switch(d, w, false); else if (!Visible(w)) requested = Preferred(Current);
    }
    void MoveWorkspace(string target)
    {
        if (Screens.Length < 2) throw new ArgumentException("Only one display connected");
        var d = Current;
        var order = Enumerable.Range(0, Screens.Length).OrderBy(i => Screens[i].Bounds.X).ThenBy(i => Screens[i].Bounds.Y).ToArray();
        int index = Array.IndexOf(order, d.Display);
        int to = target switch
        {
            "next" => order[(index + 1) % order.Length],
            "prev" => order[(index + order.Length - 1) % order.Length],
            "main" => 0,
            "secondary" => 1,
            _ => Array.FindIndex(Screens, s => s.Name == target || s.Name.EndsWith("\\" + target, StringComparison.OrdinalIgnoreCase))
        };
        if (to < 0) throw new ArgumentException("Unknown display");
        if (to == d.Display) return;
        var focus = Focused is { } f && f.Desk == d.Key ? f : null;
        if (Config.PerDisplay && int.TryParse(d.Name, out _))
        {
            var destination = Resolve(d.Name, to);
            var members = Windows.Where(OnDesktop).ToArray();
            if (!members.Any(w => w.Desk == d.Key)) return;
            TransferPool(S.Decks, members, d.Key, destination, true);
            Switch(destination, focus, false);
        }
        else
        {
            S.Monitors[d.Name] = Screens[to].Name; Map(Screens);
            Switch(DeskOf(d.Key), focus, false);
        }
    }
    Box Card(Window w)
    {
        var b = Screens[DeskOf(w.Desk).Display].Area;
        int width = Math.Min(w.Frame.Width, Math.Min(1280, b.Width * 72 / 100));
        int height = Math.Min(w.Frame.Height, Math.Min(860, b.Height * 78 / 100));
        return new(b.Center.X - width / 2, b.Center.Y - height / 2, width, height);
    }
    void Float(Window w, bool pin = false)
    {
        if (w.Pinned && w.RuleKind == "Pin") throw new ArgumentException("Pinned by a rule");
        if (w.Floating && !pin && (!Native.Resizable(w.H) || w.RuleKind is "Float" or "Pin"))
            throw new ArgumentException("Fixed or rule-floated window");
        if (w.Pinned)
        {
            var shown = ShownDesk(w);
            if (w.Desk != shown.Key) w.TileMemory = null;
            w.Desk = shown.Key;
            w.Pinned = false;
            if (pin) return;
        }
        w.HeldTile = true;
        w.Scratch = false; w.Pinned = pin;
        if (w.Floating && !pin)
        {
            w.FloatFrame = w.Frame; w.Floating = false; w.Target = null;
        }
        else
        {
            w.Floating = true; w.Target = w.FloatFrame ?? Card(w); w.Pending = 0;
        }
        requested = w;
    }
    Box Summon(Window w, Desk desk) => Core.Call<Box>(new
    {
        op = "summon",
        area = Screens[desk.Display].Area,
        size = w.FloatFrame is Box remembered ? new[] { remembered.Width, remembered.Height } : null
    });
    uint lastScratch;
    void Scratch(string action, Window? w)
    {
        if (!Config.Lab("scratchpad")) throw new ArgumentException("Enable scratchpad in Labs");
        if (action == "mark" && w != null)
        {
            w.Omitted = null;
            w.HeldTile = true; w.Scratch = !w.Scratch; w.Pinned = false; shown = 0;
            if (w.Scratch) { if (w.Floating) w.FloatFrame = w.Frame; w.Target = null; requested = Preferred(Current); }
            else { w.Desk = S.Current; w.Floating = false; requested = w; }
        }
        else if (action == "toggle")
        {
            if (shown != 0) { shown = 0; requested = Preferred(Current); }
            else
            {
                var x = Windows.Where(x => x.Scratch && !x.Suspended).OrderBy(x => x.Slot <= lastScratch).ThenBy(x => x.Slot).FirstOrDefault() ?? throw new ArgumentException("Scratchpad is empty");
                x.Desk = S.Current; shown = lastScratch = x.Slot; requested = x; x.Target = Summon(x, Current);
            }
        }
        else throw new ArgumentException("Expected scratchpad toggle or mark with a focused window");
    }
    public object Status() => new
    {
        mode = S.Paused ? "paused" : "tiling",
        busy = WaitingRecovery || Dragging || S.Paused && Saved.Count > 0,
        active_workspaces = Desks.Where(Visible).Select(d => d.Name),
        last_error = Warning,
        parked = Saved.Values.Count(r => r.Parked),
        recovery_entries = Saved.Count,
        tracked = Windows.Count,
        paused_for_builtin = BuiltinPaused,
        display_asleep = Phase.Asleep,
        display_notifications = DisplayNotifications,
        lock_notifications = LockNotifications
    };
    public object Snapshot(uint id = 0)
    {
        var parked = ParkedLayout();
        return new
        {
            status = Status(),
            displays = Screens,
            focused = Focused?.Slot,
            current = Current.Name,
            foreground = (uint)ManagedFront(),
            mouseDown = !Testing && Native.Down(1),
            display = Current.Display,
            Config.Layout,
            Config.Spacing,
            workspaces = Desks.Select(d => new { d.Key, d.Name, d.Display, active = Visible(d), full = S.Get(d.Key).Full }),
            windows = Windows.Where(w => id == 0 || w.Handle == id).Select(w => new
            {
                w.App,
                w.Pid,
                w.Birth,
                w.HostedPid,
                w.HostedBirth,
                window = w.Handle,
                w.Slot,
                w.Desk,
                display = DeskOf(w.Desk).Display,
                w.Frame,
                w.Target,
                w.Floating,
                w.Pinned,
                w.Scratch,
                w.Minimized,
                w.Suspended,
                visible = Visible(w),
                w.Recent,
                resizable = !w.Suspended && Native.Resizable(w.H),
                parked = Saved.GetValueOrDefault(w.Handle)?.Parked == true,
                settling = HoldsSlot(w) || w.Omitted?.SteadyAt != null,
                layoutFrame = parked.TryGetValue(w.Slot, out var placement) ? placement : w.Target
            })
        };
    }
    public void Pause(bool persist, string reason)
    {
        CancelDrag(); resumeAfterRead = false;
        S.Paused = true; ShortcutError = ""; UI?.Invoke("unbind");
        requested = null; shown = 0; lastEngaged = null; intent = null;
        foreach (var w in Windows.Where(x => x.Scratch)) { w.Scratch = false; w.Target = null; }
        Launches.Clear(); Diagnostics(true);
        foreach (var deck in S.Decks.Values) { deck.LaunchCards.Clear(); deck.Stage = null; }
        Restore(reason, reason == "restart" ? 45000 : reason is "pause" or "builtin" or "shortcuts" ? 0 : 15000);
        if (persist) Save(true);
    }
    public string Command(string[] a, bool explicitFocus = false)
    {
        if (a.Length == 0) throw new ArgumentException("Missing command");
        string command = a[0], arg = a.ElementAtOrDefault(1) ?? "";
        if (command == "status") return Core.Encode(Status());
        if (command == "displays") return Core.Encode(Screens);
        if (command == "debug") return Core.Encode(DebugState());
        if (command == "snapshot") return S.Paused ? Inspect(Store, arg == "" ? 0 : uint.Parse(arg)) : Core.Encode(Snapshot(arg == "" ? 0 : uint.Parse(arg)));
        if (command == "settings") return Core.Encode(Config);
        if (command == "use-saved-display")
        {
            if (S.Monitors.Remove(arg))
            {
                Reload(); Map(Displays()); if (!S.Paused) Tick(true); Save();
            }
            return Core.Encode(Status());
        }
        if (command is "open" or "open-settings")
        {
            if (a.Length != (command == "open" ? 2 : 1)) throw new ArgumentException("Expected one Settings target for open");
            string pane = command == "open" ? Core.Call<string>(new { op = "link", source = arg }) : "general";
            UI?.Invoke("settings " + pane); return "OK";
        }
        if (command == "toggle-launch-at-login") { UI?.Invoke("login"); return "OK"; }
        if (command == "hud") { UI?.Invoke("preview-hud"); return Core.Encode(Status()); }
        if (command == "wrong")
        {
            if (S.Paused) throw new ArgumentException("Resume tiling before saving a snapshot.");
            WriteArrangement(Environment.TickCount64, true);
            return "OK";
        }
        if (command is "quit" or "restart" or "pause")
        {
            bool paused = S.Paused;
            ManualDisplayPause();
            Pause(command == "pause", command);
            if (command == "restart" && (WaitingRecovery || Saved.Count > 0)) { S.Paused = paused; RegisterBindings(); throw new ArgumentException("Restoration pending. Restart cancelled."); }
            if (command != "pause")
            {
                if (!WaitingRecovery && Saved.Count == 0) Store.Journal(new { kind = "stop" });
                UI?.Invoke("exit");
            }
            return Core.Encode(Status());
        }
        if (command == "resume")
        {
            if (sessionUnreadable) throw new ArgumentException("Restart Spaceman to reload the workspace file.");
            if (WaitingRecovery && !LoadRecovery()) throw new ArgumentException(Warning);
            if (Saved.Count > 0 && S.Paused) RecoverAtStart(true, resuming: true);
            if (Saved.Count != 0 && S.Paused && !CanResumeOwned()) throw new ArgumentException(Error);
            Reload(true); if (!hasConfig || Error.StartsWith("Invalid config")) throw new ArgumentException(Warning);
            ManualDisplayResume(); S.Paused = false; Map(Displays()); RegisterBindings();
            if (!S.Paused) S.SetupPending = false;
            Tick(true); return Core.Encode(Status());
        }
        if (S.Paused) throw new ArgumentException("Tiling is paused");
        if (command == "probe-retile")
        {
            if (a.Length != 6 || !uint.TryParse(a[1], out var handle) || !uint.TryParse(a[2], out var slot) ||
                !int.TryParse(a[3], out var pid) || !long.TryParse(a[4], out var birth) || handle == 0 || slot == 0)
                throw new ArgumentException("Expected window, slot, process, start time and display");
            var selected = Windows.Find(w => w.Handle == handle && w.Slot == slot && Visible(w) && !w.Floating && !w.Scratch);
            if (selected == null) throw new ArgumentException("The observed tile is no longer available");
            var owner = Instance(selected);
            if (owner.pid != pid || owner.birth != birth || Screens[DeskOf(selected.Desk).Display].Name != a[5] ||
                Saved.GetValueOrDefault(handle)?.Parked == true || !Native.Same(selected.H, selected.Pid, selected.Birth) ||
                MissingBinding(selected) || Native.IsIconic(selected.H) || !Native.IsWindowVisible(selected.H))
                throw new ArgumentException("The observed tile is no longer available");
            if (Dragging || !Testing && Native.Down(1)) throw new ArgumentException("A drag is in progress");
            Apply(handle); Save();
            return Core.Encode(Snapshot(handle));
        }
        if (command == "hover")
        {
            if (AcceptHover(a)) { Apply(); Save(); }
            return "OK";
        }
        CancelDrag();
        Interlocked.Increment(ref PointerRevision);
        var f = Focused;
        // Resolve the selected slot at execution time. A stale picker must never
        // fall through to whichever application just received foreground focus.
        bool pointerAction = command == "point-at";
        explicitFocus &= !pointerAction && command != "selected";
        var pointer = PointerTarget.None;
        if (pointerAction || command == "selected")
        {
            if (a.Length is < 3 or > 4 || !uint.TryParse(arg, out var slot))
                throw new ArgumentException("Expected slot and action");
            f = Windows.Find(w => w.Slot == slot && !w.Suspended)
                ?? throw new ArgumentException("Selected window is no longer available");
            command = a[2]; arg = a.ElementAtOrDefault(3) ?? "";
            if (command is not ("float" or "pin" or "fullscreen" or "move" or "bring" or "move-direction" or "focus-selected"))
                throw new ArgumentException("Unsupported selection action");
            if (pointerAction && !Visible(f)) throw new ArgumentException("Window has left this workspace");
            if (command == "bring") { command = "move"; a = ["move", S.Current, "--follow"]; arg = S.Current; }
            if (command == "focus-selected")
                return Command(["switch-target", f.Desk, "--slot", f.Slot.ToString()]);
            if (command == "move-direction" && arg is not ("left" or "right" or "up" or "down"))
                throw new ArgumentException("Invalid direction");
            if (command != "move" && !Visible(f))
                throw new ArgumentException("Show this workspace before changing the layout");
            if (command is "move-direction" or "fullscreen" && (f.Scratch || f.Floating))
                throw new ArgumentException("Select a tile first");
        }
        Window Need() => f ?? throw new ArgumentException("No focused managed window");
        uint only = 0;
        Transition? change = null;
        void SelectDesk(Desk destination, Window? exact = null, bool cycle = true)
        {
            if (explicitFocus && command != "swipe") pointer = PointerTarget.Workspace;
            change = BeforeSwitch(destination);
            Switch(destination, exact, cycle);
        }
        bool follow = a.Contains("--follow");
        if (arg == "--follow") arg = a.ElementAtOrDefault(2) ?? "";
        switch (command)
        {
            case "swipe":
            case "scrub":
                {
                    var desk = Active(MonitorOf(new Box(Native.Pointer.X, Native.Pointer.Y, 1, 1)));
                    var occupied = Desks.Where(d => d.Display == desk.Display && (d == desk || Windows.Any(w => !w.Suspended && w.Desk == d.Key && !w.Scratch && !w.Pinned))).ToList();
                    int steps = Math.Clamp(int.Parse(arg), -36, 36);
                    var target = occupied[Math.Clamp(occupied.IndexOf(desk) + steps, 0, occupied.Count - 1)];
                    Scrub = command == "scrub" ? target.Key : null;
                    if (Scrub != null) { UI?.Invoke("hud"); return "OK"; }
                    if (target != desk) SelectDesk(target); break;
                }
            case "switch": SelectDesk(Resolve(arg)); break;
            case "back-and-forth": if (Desks.Any(d => d.Key == S.Previous)) SelectDesk(DeskOf(S.Previous), null, false); break;
            case "switch-target":
                {
                    var dest = Resolve(arg);
                    Window? exact = null;
                    if (a.Length > 2)
                    {
                        if (a.Length != 4 || a[2] is not ("--slot" or "--window") || !uint.TryParse(a[3], out var id)) throw new ArgumentException("Expected --slot or --window and an ID");
                        exact = Windows.Find(w => (a[2] == "--slot" ? w.Slot : w.Handle) == id && DeskOf(w.Desk).Name == dest.Name) ?? throw new ArgumentException("Target not found on workspace");
                        if (exact.Suspended || Native.Cloaked(exact.H) || !Native.Same(exact.H, exact.Pid, exact.Birth))
                            throw new ArgumentException("Selected window is no longer available");
                        if (exact.Minimized)
                        {
                            if (!Native.Unminimize(exact.H, exact.Floating)) throw new ArgumentException("Could not restore the selected window");
                            exact.Minimized = false; exact.Frame = Native.Frame(exact.H); exact.Pending = 0;
                        }
                        dest = ShownDesk(exact);
                        if (exact.Scratch) shown = exact.Slot;
                    }
                    // Clicking the current group is a selection, not a new
                    // visit. A configured launch app must not steal that focus.
                    else if (dest.Key == Current.Key && f != null && Belongs(f, dest)) exact = f;
                    SelectDesk(dest, exact, false); break;
                }
            case "move":
                var moveTo = Resolve(arg);
                Correction(Need(), moveTo);
                Move(Need(), moveTo, follow);
                if (explicitFocus && Visible(moveTo)) { requested = Need(); pointer = PointerTarget.Window; }
                break;
            case "move-tab":
                Detach(Need(), Resolve(arg), follow);
                if (explicitFocus && follow) pointer = PointerTarget.Window;
                break;
            case "move-app":
                {
                    if (a.Length != 3) throw new ArgumentException("Expected executable and workspace");
                    var dest = Resolve(a[2]);
                    foreach (var w in Windows.Where(w => OnDesktop(w) && w.App.Equals(arg, StringComparison.OrdinalIgnoreCase)).ToArray()) Move(w, dest, false);
                    break;
                }
            case "move-workspace":
                int previousDisplay = Current.Display;
                MoveWorkspace(arg == "" ? "next" : arg);
                if (explicitFocus && previousDisplay != Current.Display) pointer = PointerTarget.Workspace;
                break;
            case "focus":
                if (explicitFocus) pointer = PointerTarget.Window;
                var destination = arg is "next" or "prev" or "recent" ? null : Target(f, arg);
                requested = arg switch
                {
                    "next" => Cycle(Current, f, 1, true),
                    "prev" => Cycle(Current, f, -1, true),
                    "recent" => Windows.Where(x => x != f && Belongs(x, Current) && Visible(x)).MaxBy(x => x.Recent),
                    _ => destination?.Window
                };
                if (destination != null)
                {
                    bool crossed = Current.Display != destination.Desk.Display;
                    Activate(destination.Desk);
                    if (requested == null) intent = null;
                    preserveEmpty = requested == null ? ManagedFront() : 0;
                    if (explicitFocus && requested == null) pointer = PointerTarget.Workspace;
                    if (crossed) UI?.Invoke("hud");
                }
                else if (requested != null) Activate(ShownDesk(requested));
                break;
            case "move-direction":
                {
                    var w = Need();
                    if (w.Scratch || w.Floating) throw new ArgumentException("Select a tile first");
                    if (S.Get(w.Desk).Full) throw new ArgumentException("Exit Fullscreen Layout before reordering");
                    var hit = Target(w, arg, true);
                    var home = DeskOf(w.Desk);
                    var local = hit?.Desk == home ? hit.Window : null;
                    // A perpendicular split on the current workspace takes
                    // precedence over moving the tile onto another display.
                    bool changed = LayoutFor(home, "move-direction " + arg, w, local).Changed;
                    if (!changed && hit != null && hit.Desk.Display != home.Display)
                    {
                        if (explicitFocus) pointer = PointerTarget.Window;
                        Move(w, hit.Desk, true);
                    }
                    requested = w; break;
                }
            case "layout": S.Get(S.Current).Full = false; LayoutFor(Current, "layout"); break;
            case "fullscreen":
                var deck = S.Get(pointerAction || a[0] == "selected" ? Need().Desk : S.Current);
                var key = pointerAction || a[0] == "selected" ? Need().Desk : S.Current;
                if (!deck.Full && !Windows.Any(x => x.Desk == key && Visible(x) && !x.Floating && !x.Scratch))
                    throw new ArgumentException("Select a workspace with a tile");
                deck.Full = !deck.Full; deck.SleepingStack = null; requested = f; break;
            case "balance":
            case "resize":
                if (S.Get(S.Current).Full) throw new ArgumentException("Exit Fullscreen Layout before resizing");
                LayoutFor(Current, string.Join(' ', a), Need()); break;
            case "float": Float(Need()); break;
            case "pin": Float(Need(), true); break;
            case "scratchpad": Scratch(arg, f); break;
            case "retile":
                if (arg == "--window" && a.Length == 3 && uint.TryParse(a[2], out only) && only != 0) break;
                if (arg != "" && arg != "--apply") throw new ArgumentException("Unexpected retile argument"); break;
            case "arrange": return Arrange();
            case "undo": Undo(); if (S.Paused) return Core.Encode(Status()); break;
            default: throw new ArgumentException("Unknown command. See spaceman ctl --help");
        }
        if (pointerAction && command != "fullscreen") requested = null;
        bool committed = Apply(only, change: change, pointer: pointer);
        Save(true);
        if (!committed)
        {
            UI?.Invoke("hud");
            throw new ArgumentException("The destination windows disappeared. Kept the previous workspace.");
        }
        if (command is "switch" or "switch-target" or "back-and-forth" or "move" or "move-app" or "move-tab" or "move-workspace" or "move-direction" or "layout" or "fullscreen" or "float" or "pin" or "swipe" or "arrange")
            UI?.Invoke("hud");
        return command == "retile" ? Core.Encode(Snapshot(only)) : Core.Encode(Status());
    }
}
