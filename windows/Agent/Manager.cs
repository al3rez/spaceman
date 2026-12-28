using System.Text.Json;

namespace Spaceman;

// All state mutation and cross-process window calls run on a single worker.
partial class Manager
{
    public readonly Store Store;
    public State S = new();
    public Preferences Config = Core.Parse(Store.Template);
    public volatile string ShortcutError = "";
    bool configBusy, recoveryBusy, hasConfig;
    string? pendingSession;
    public string Warning => WaitingRecovery ? "Waiting for access to parked-windows.json." :
        recoveryBusy ? "Recovery file busy. Retrying window changes." :
        pendingSession != null ? "Workspace file busy. Retrying save." :
        configBusy ? "Config missing or busy. Waiting for a readable copy." :
        Error != "" ? Error : ShortcutError;
    public string Source = Store.Template, Error = "";
    public List<Desk> Desks = [];
    public Display[] Screens = [];
    public readonly Dictionary<uint, Original> Saved = [];
    public Func<Preferences, BindingResult>? Bind;
    nint keyboardLayout;
    public void RegisterBindings()
    {
        if (S.Paused || Bind == null) return;
        keyboardLayout = Native.InputLayout;
        var result = Bind(Config);
        if (!result.Active) Pause(false, "shortcuts");
        ShortcutError = result.Error;
    }
    public Action<string>? UI;
    public bool Testing;
    public Func<List<nint>> Enumerate = Native.Windows;
    public Func<Display[]> Displays = () => Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.Left)
        .Select(s => new Display(s.DeviceName, new(s.WorkingArea), new(s.Bounds))).ToArray();
    string lastState = "", lastConfig = "", lastJournal = "";
    long lastCheck, lastSave, lastSnapshot;
    bool first = true;
    uint shown;
    Window? requested;
    public List<Window> Windows => S.Windows;
    public Desk DeskOf(string key) => Desks.FirstOrDefault(d => d.Key == key) ?? Desks[0];
    public Desk Current => DeskOf(S.Current);
    public Desk Active(int i) => DeskOf(S.Active.GetValueOrDefault(Screens[i].Name, ""));
    public bool Visible(Desk d) => Active(d.Display).Key == d.Key;
    public bool Visible(Window w) => !w.Suspended && !w.Minimized && (w.Scratch ? w.Slot == shown : w.Pinned || w.Exempt || Visible(DeskOf(w.Desk)));
    nint preserveEmpty;
    // A pin retains its home, but focus and tiling follow the display
    // actually showing it. A parked frame is never evidence of a display.
    Desk ShownDesk(Window w)
    {
        var home = DeskOf(w.Desk);
        if (!w.Pinned && (!w.Exempt || w.Scratch)) return home;
        if (!w.Minimized && !w.Suspended && Saved.GetValueOrDefault(w.Handle)?.Parked != true &&
            w.Frame.Width > 0 && w.Frame.Height > 0 && Screens.Any(s => s.Bounds.Rect.IntersectsWith(w.Frame.Rect)))
            return Active(MonitorOf(w.Frame));
        return Active(home.Display);
    }
    bool Belongs(Window w, Desk d) => w.Pinned || w.Exempt && !w.Scratch ? ShownDesk(w).Key == d.Key : w.Desk == d.Key;
    public Window? Focused
    {
        get
        {
            var handle = EffectiveFront(ManagedFront());
            return Windows.FirstOrDefault(w => w.H == handle && Visible(w) && (preserveEmpty != handle || Belongs(w, Current))) ?? Preferred(Current);
        }
    }
    Window? Preferred(Desk d) => Windows.Where(w => w.Desk == d.Key && Visible(w) && Belongs(w, d)).MaxBy(w => w.Recent);
    public Manager(Store store) { Store = store; }
    static void ValidateState(State state)
    {
        if (state.Current == null || state.Previous == null || state.Active == null || state.PreviousByDisplay == null || state.Monitors == null ||
           state.Recall == null || state.Decks == null || state.Stamp < 0 ||
           state.Windows.Any(w => string.IsNullOrEmpty(w.App) || string.IsNullOrEmpty(w.Desk) || w.Recent < 0 || w.Recent > state.Stamp ||
              (w.Pinned && !w.Floating) || w.FloatFrame is { Width: <= 0 } or { Height: <= 0 }) ||
           state.Monitors.Any(p => string.IsNullOrEmpty(p.Value)) ||
           state.Recall.Any(p => string.IsNullOrEmpty(p.Value?.Desk))) throw new InvalidDataException();
        if (state.OtherDesktops == null || state.OtherDesktops.Count > 16 ||
            state.OtherDesktops.Any(x => x == null || x.Id == Guid.Empty || x.Id == state.Desktop || x.Current == null || x.Previous == null ||
                x.Active == null || x.PreviousByDisplay == null || x.Decks == null) ||
            state.OtherDesktops.Select(x => x.Id).Distinct().Count() != state.OtherDesktops.Count) throw new InvalidDataException();
        foreach (var d in state.Decks.Values.Concat(state.OtherDesktops.SelectMany(x => x.Decks.Values)))
        {
            if (d == null || d.Reserved == null || d.Reserved.Any(s => s == 0 || s >= state.Next) || d.Anchor >= state.Next) throw new InvalidDataException();
            if (d.AlternateTrees == null || d.AlternateTrees.Count > 12) throw new InvalidDataException();
            if (d.SleepingStack is { } asleep)
            {
                if (asleep.Any(s => s == 0 || s >= state.Next)) throw new InvalidDataException();
                d.Full = false; d.SleepingStack = null;
            }
            foreach (var tree in new[] { d.Tree, d.BeforeSuspend }.Concat(d.AlternateTrees.Select(t => (JsonElement?)t)))
            {
                if (tree == null) continue;
                var slots = Core.Call<uint[]>(new { op = "validate-tree", tree });
                if (slots.Any(s => s == 0 || s >= state.Next)) throw new InvalidDataException();
            }
        }
    }
    public void Start(bool pause = false, bool setup = false)
    {
        Screens = Displays();
        if (Screens.Length == 0) throw new InvalidOperationException("No displays");
        LoadRecovery();
        bool validSession = false;
        string? startupWarning = null;
        if (File.Exists(Store.Session))
        {
            try
            {
                var restored = Core.Read<State>(File.ReadAllText(Store.Session));
                if (restored.Next == 0 || restored.Windows.Any(w => w.Slot == 0 || w.Slot >= restored.Next || w.Handle == 0 || w.Pid <= 0 || w.Birth <= 0) ||
                    restored.Windows.Select(w => w.Slot).Distinct().Count() != restored.Windows.Count ||
                    restored.Windows.Select(w => w.Handle).Distinct().Count() != restored.Windows.Count) throw new InvalidDataException();
                ValidateState(restored);
                S = restored; validSession = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A busy session is not evidence of corruption. Don't overwrite
                // an unread workspace tree with an empty saved state.
                startupWarning = "Workspace state is busy. Restart after closing the other writer.";
                sessionUnreadable = true;
            }
            catch (Exception)
            {
                try { File.Copy(Store.Session, Store.Session + ".corrupt-" + DateTime.UtcNow.Ticks); }
                catch (Exception io) when (io is IOException or UnauthorizedAccessException) { sessionUnreadable = true; }
                startupWarning = "Workspace state was reset";
            }
        }
        if (setup && Store.Fresh) S.SetupPending = true;
        if (S.SetupPending || pause || sessionUnreadable) S.Paused = true;
        Reload(true);
        LoadHistory();
        Map(Screens);
        if (WaitingRecovery) { resumeAfterRead = validSession && !S.Paused; S.Paused = true; }
        else RecoverAtStart(validSession);
        if (startupWarning != null && Error == "") Error = startupWarning;
        foreach (var w in Windows) { w.HeldTile |= !w.Floating || w.Scratch; w.Scratch = false; }
        if (validSession) RestoreSplitMemory();
        foreach (var w in Windows)
        {
            known.Add(Instance(w));
            seenApps.Add(w.App);
        }
        StartDisplayPolicy();
        if (S.SetupPending) Save(true);
        Store.Journal(new { kind = "start", version = "0.3.11-windows", pid = Environment.ProcessId, restored_state = S.Windows.Count > 0, slots = S.Windows.Count, parked = Saved.Count, remembered_apps = history.Apps.Count });
        RegisterBindings();
    }

    public void Reload(bool initial = false)
    {
        var source = Store.ReadConfig();
        configBusy = source == null;
        if (source == null)
        {
            if (initial && !hasConfig) S.Paused = true;
            return;
        }
        if (lastConfig == source && !initial) return;
        lastConfig = source;
        staleRetries.Clear();
        try
        {
            var config = Core.Parse(source);
            foreach (var w in Windows) w.HasRule = false;
            // Launch lists and unrelated assignments must not undo a manual display move.
            if (hasConfig)
                foreach (var old in Config.Desks)
                    if (config.Desks.FirstOrDefault(d => d.Name == old.Name)?.Monitor != old.Monitor)
                        S.Monitors.Remove(old.Name);
            bool policyChanged = Config.PauseBuiltin != config.PauseBuiltin;
            hasConfig = true; Source = source; Config = config; Error = ""; Interlocked.Increment(ref PointerRevision);
            if (policyChanged) DisplaySettingChanged();
            if (!config.Lab("scratchpad"))
            {
                shown = 0;
                foreach (var w in Windows.Where(w => w.Scratch)) w.Scratch = false;
            }
            if (!initial)
            {
                Map(Displays());
                RegisterBindings();
            }
        }
        catch (ArgumentException)
        {
            Error = "Invalid config.toml. Run spaceman config check.";
            if (initial) S.Paused = true;
        }
    }
    public void Map(Display[] screens)
    {
        if (screens.Length == 0) return;
        if (Screens.Length > 0 && !Screens.SequenceEqual(screens))
        {
            staleRetries.Clear();
            intent = null;
            foreach (var w in Windows.Where(w => Saved.GetValueOrDefault(w.Handle)?.Parked == true))
            {
                w.Parking.ResetWrites();
                w.Parking.DisplaysChanged = true;
            }
        }
        var previousAssignment = Desks.ToDictionary(d => d.Key, d => Screens[d.Display].Name);
        Screens = screens;
        Desks = [];
        foreach (var spec in Config.Desks)
        {
            if (Config.PerDisplay && int.TryParse(spec.Name, out _))
            {
                for (int i = 0; i < screens.Length; i++)
                    Desks.Add(new(spec.Name + "@" + screens[i].Name, spec.Name, i, spec.Launch));
            }
            else
            {
                string m = S.Monitors.GetValueOrDefault(spec.Name, spec.Monitor);
                int ix = Array.FindIndex(screens, d => d.Name.Equals(m, StringComparison.OrdinalIgnoreCase) || d.Name.EndsWith("\\" + m, StringComparison.OrdinalIgnoreCase));
                Desks.Add(new(spec.Name, spec.Name, ix >= 0 ? ix : m == "secondary" && screens.Length > 1 ? 1 : 0, spec.Launch));
            }
        }
        for (int i = 0; i < screens.Length; i++)
        {
            if (Desks.Any(d => d.Display == i)) continue;
            var spare = Desks.Where(d => Desks.Count(x => x.Display == d.Display) > 1 && !S.Monitors.ContainsKey(d.Name) && int.TryParse(d.Name, out _))
                .OrderBy(d => Windows.Any(w => w.Desk == d.Key)).ThenByDescending(d => int.Parse(d.Name)).FirstOrDefault();
            if (spare != null) Desks[Desks.IndexOf(spare)] = spare with { Display = i };
        }
        if (intent != null && (previousAssignment.Count != Desks.Count ||
            Desks.Any(d => previousAssignment.GetValueOrDefault(d.Key) != screens[d.Display].Name))) intent = null;
        for (int i = 0; i < screens.Length; i++)
        {
            string device = screens[i].Name;
            var choices = Desks.Where(d => d.Display == i).ToArray();
            if (choices.Length == 0) { S.Active.Remove(device); continue; }
            var old = S.Active.GetValueOrDefault(device);
            if (choices.Any(d => d.Key == old)) continue;
            var prior = S.PreviousByDisplay.GetValueOrDefault(device);
            // Retain the last active lane on this display, including switches
            // between shared and independent numbered workspace sets.
            S.Active[device] = (choices.FirstOrDefault(d => d.Key == prior)
                ?? choices.FirstOrDefault(d => d.Name == old?.Split('@')[0]) ?? choices[0]).Key;
        }
        // A laptop-only automatic pause is temporary. Leave detached
        // memberships intact until the next actual resume.
        if (deferPoolMigration) return;
        RemapPools(previousAssignment);
        if (!Desks.Any(d => d.Key == S.Current && Visible(d))) S.Current = Desks.First(Visible).Key;
        foreach (var w in Windows.Where(w => !Desks.Any(d => d.Key == w.Desk)))
        {
            var name = w.Desk.Split('@')[0];
            var device = previousAssignment.GetValueOrDefault(w.Desk);
            w.Desk = Desks.Where(d => d.Name == name).OrderByDescending(d => Screens[d.Display].Name == device).FirstOrDefault()?.Key ?? S.Current;
        }
    }
    public static string Inspect(Store store, uint id = 0)
    {
        var m = new Manager(store);
        if (File.Exists(store.Config)) m.Reload(true);
        m.Map(m.Displays()); m.Observe();
        foreach (var d in m.Desks.Where(m.Visible)) m.LayoutFor(d);
        m.S.Paused = true;
        return Core.Encode(m.Snapshot(id));
    }
    public int MonitorOf(Box r) => Enumerable.Range(0, Screens.Length).MaxBy(i =>
    {
        var area = Rectangle.Intersect(Screens[i].Bounds.Rect, r.Rect); return (long)area.Width * area.Height;
    });
    void Remember(Window w)
    {
        var effective = ShownDesk(w);
        if (effective.Key != S.Current && Visible(effective)) { S.Previous = S.Current; S.Current = effective.Key; }
        if (w.Recent != S.Stamp || w.Recent == 0) w.Recent = ++S.Stamp;
        if (!w.Floating && !w.Scratch && effective.Key == w.Desk) S.Get(w.Desk).Anchor = w.Slot;
    }
    bool pendingReturnSave;
    // The placement has already succeeded. Retain the original recovery
    // geometry, but retry only the write if another reader has the file open.
    void Returned(Window w)
    {
        if (!Saved.TryGetValue(w.Handle, out var old) || !old.Parked ||
            old.Birth != w.Birth || old.Pid != w.Pid) return;
        confirmed.Remove(w.Handle);
        Saved[w.Handle] = old with { Parked = false, ParkFrame = null, ParkZoom = null };
        w.ParkedMaximized = false;
        w.ParkingFrame = null;
        pendingReturnSave = true;
        SaveRecovery();
    }
    bool SaveRecovery()
    {
        try { Store.Atomic(Store.Recovery, Core.Encode(Saved.Values)); pendingReturnSave = recoveryBusy = false; return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { recoveryBusy = true; return false; }
    }
    bool Record(Window w, bool parked)
    {
        confirmed.Remove(w.Handle);
        if (!Saved.TryGetValue(w.Handle, out var old))
        {
            Original r;
            try { r = new Original(w.Handle, w.Pid, w.Birth, Native.Frame(w.H), Native.IsZoomed(w.H), parked, Native.Normal(w.H)); }
            catch (InvalidOperationException) { return false; }
            if (r.Frame.Width <= 0 || r.Frame.Height <= 0 || Native.IsIconic(w.H) || !Native.Same(w.H, w.Pid, w.Birth)) return false;
            Saved.Add(w.Handle, r);
        }
        else if (old.Birth != w.Birth || old.Pid != w.Pid) return false;
        else if (old.Parked != parked) Saved[w.Handle] = old with { Parked = parked };
        else return true;
        Saved[w.Handle] = Saved[w.Handle] with
        {
            ParkFrame = parked && w.Frame.Width > 0 && w.Frame.Height > 0 ? w.Frame : null,
            ParkZoom = parked ? w.Floating && Native.IsZoomed(w.H) : null
        };
        if (SaveRecovery()) return true;
        if (old == null) Saved.Remove(w.Handle); else Saved[w.Handle] = old;
        return false;
    }
    bool Release(Original r, bool gone = false)
    {
        // Failure to persist removal is not a reason to move the same
        // window again while the user is arranging it after Pause.
        try
        {
            if (!gone)
            {
                if (confirmed.GetValueOrDefault(r.Handle) != r)
                {
                    var keepHidden = r.Parked && Windows.Any(w => w.Handle == r.Handle && w.TrayHidden) && !Native.IsWindowVisible((nint)r.Handle);
                    if (!Native.Recover(keepHidden ? r with { Parked = false } : r, Screens)) return false;
                    confirmed[r.Handle] = r;
                }
                nint h = (nint)r.Handle;
                nint dialog = Native.BlockingDialog(h);
                if (dialog != 0 && Native.Same(h, r.Pid, r.Birth))
                {
                    var app = Windows.Find(w => w.H == h)?.App ?? Native.Identity(r.Pid)?.App ?? "";
                    if (!RescuePrompt(h, dialog, app, true)) return false;
                }
            }
        }
        catch (InvalidOperationException) { return false; }
        Saved.Remove(r.Handle);
        if (SaveRecovery()) { confirmed.Remove(r.Handle); return true; }
        Saved[r.Handle] = r; confirmed[r.Handle] = r; return false;
    }
    public void Restore(string reason, int timeout = 15000)
    {
        long until = Environment.TickCount64 + timeout;
        if (WaitingRecovery && !LoadRecovery()) return;
        foreach (var w in Windows) w.HiddenWhileParked = false;
        int requested = Saved.Count;
        do
        {
            var delayed = RebindForRestore();
            foreach (var r in Saved.Values.ToArray())
            {
                if (!delayed.Contains(r.Handle)) Release(r);
                if (timeout > 0 && Environment.TickCount64 >= until) break;
            }
            if (Saved.Count == 0 || timeout <= 0) break;
            Thread.Sleep(200);
        } while (Environment.TickCount64 < until);
        if ((requested > 0 || reason != "startup") && (reason != "retry" || requested != Saved.Count)) Store.Journal(new { kind = "restore", reason, requested, failed = Saved.Count });
        if (Saved.Count > 0) { nextRecovery = Now() + 1000; Error = "Window restoration pending. Retrying."; }
        else if (Error.StartsWith("Window restoration pending")) Error = "";
    }
    public void Save(bool force = false)
    {
        var now = Environment.TickCount64;
        if (!force && now - lastSave < 600) return;
        lastSave = now;
        SaveSession();
        if (S.Paused) return;
        WriteArrangement(now, false);
        Diagnostics();
    }
    void SaveSession()
    {
        if (sessionUnreadable) return;
        var text = Core.Encode(S);
        if (text == lastState && pendingSession == null) return;
        pendingSession = text;
        FlushSession();
    }
    // Retry the state requested by Save. A later transient pause (failed
    // shortcut registration, display change or restart) must not persist.
    void FlushSession()
    {
        if (pendingSession == null) return;
        try { Store.Atomic(Store.Session, pendingSession); lastState = pendingSession; pendingSession = null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
    void WriteArrangement(long now, bool mark)
    {
        var arrangement = Core.Encode(new
        {
            displays = Screens.Select(d => d.Area),
            active = Desks.Where(Visible).Select(d => d.Name),
            windows = Windows.OrderBy(w => w.Handle).Select(w => new
            {
                window = w.Handle,
                pid = w.Pid,
                bundle_id = w.App,
                frame = w.Frame,
                owner = DeskOf(w.Desk).Name,
                role = w.Floating || w.Scratch ? "floating" : "tiled",
                parked = Saved.GetValueOrDefault(w.Handle)?.Parked ?? false
            })
        });
        if (mark || lastJournal == "" || now - lastSnapshot >= 60000)
        {
            var snapshot = new { kind = "snapshot", arrangement = Core.Read<JsonElement>(arrangement) };
            if (mark ? Store.Journal(new { kind = "marked_wrong" }, snapshot) : Store.Journal(snapshot))
            { lastJournal = arrangement; lastSnapshot = now; }
            else if (mark) throw new ArgumentException("Could not save snapshot. Check journal access and try again.");
        }
        else if (arrangement != lastJournal)
        {
            var diff = Core.Call<JsonElement>(new { op = "diff", before = Core.Read<JsonElement>(lastJournal), after = Core.Read<JsonElement>(arrangement) }).GetProperty("event");
            if (diff.ValueKind == JsonValueKind.Null || Store.Journal(diff)) lastJournal = arrangement;
        }
    }
    internal static bool Excluded(string app) => app.ToLowerInvariant() is "shellhost.exe" or "shellexperiencehost.exe" or "searchhost.exe"
        or "startmenuexperiencehost.exe" or "lockapp.exe" or "textinputhost.exe" or "sihost.exe" or "dwm.exe"
        or "systemsettingsbroker.exe" or "spaceman-agent.exe";
    (nint Handle, int Pid, long Birth, string Desk, long At)? lastEngaged;
    bool suppressHandoff;
    void CheckHandoff(nint fg)
    {
        suppressHandoff = false;
        if (lastEngaged is not { } prior || prior.Handle == fg || prior.Desk != S.Current || requested != null) return;
        if (fg == 0) { if (Now() - prior.At > 450) lastEngaged = null; return; }
        lastEngaged = null;
        // On minimize, hide or close, Windows can activate a sibling HWND from
        // the same process. A later intentional taskbar activation still works.
        var sibling = Windows.Find(x => x.H == fg && x.Pid == prior.Pid && x.Birth == prior.Birth && !x.Pinned &&
            !Visible(DeskOf(x.Desk)) && Saved.GetValueOrDefault(x.Handle)?.Parked == true);
        if (sibling == null) return;
        if (Native.Same(prior.Handle, prior.Pid, prior.Birth) && Native.IsWindowVisible(prior.Handle) && !Native.IsIconic(prior.Handle)) return;
        sibling.IgnoreParkedFocus = true;
        suppressHandoff = true;
    }
    static bool BuiltinFloat(string app) => app.ToLowerInvariant() is "calculatorapp.exe" or "calculator.exe" or "stickynotes.exe";
    bool DefaultFloat(nint h, string app) => Config.FloatNew || !Native.Resizable(h) || BuiltinFloat(app);
    void ApplyRule(Window w, Rule rule, int mon)
    {
        string app = w.App;
        w.DefaultFloat = DefaultFloat(w.H, app);
        w.RouteAll = rule.Home != null && rule.All;
        bool wasRule = w.RuleKind is "Float" or "Pin" or "Tile";
        if (!w.Scratch && ((first || w.RuleKind != rule.Kind) && rule.Kind != null || wasRule && rule.Kind == null))
        {
            bool floating = rule.Kind == null ? w.DefaultFloat : rule.Kind != "Tile";
            if (w.Pinned && rule.Kind != "Pin") w.Desk = Active(mon).Key;
            if (floating && !w.Floating && w.Frame.Width > 0) w.Target = w.FloatFrame ?? Card(w);
            if (!floating && w.Floating) w.Target = null;
            w.Floating = floating; w.Pinned = rule.Kind == "Pin"; w.Pending = 0;
        }
        if (!first && rule.Home != null && w.Route != rule.Home && rule.All) w.Desk = Resolve(rule.Home, mon).Key;
        // Older sessions predate the claim flag. Infer it only for
        // the first matching tile and keep its saved workspace.
        if (w.TookRoute == null)
            w.TookRoute = rule.Home != null && (rule.All || !Windows.Any(x => x.App == app && x.Slot < w.Slot && (!x.Floating || x.HeldTile)));
        if (rule.Home == null) w.TookRoute = false;
        else if (rule.All) w.TookRoute = true;
        w.RuleKind = rule.Kind ?? "default"; w.Route = w.TookRoute == true ? rule.Home : null; w.HasRule = true;
        if (!w.Floating) w.HeldTile = true;
    }
    void ReopenTray(Window w, int display)
    {
        w.TrayHidden = false;
        if (w.Pinned || w.Scratch || Visible(DeskOf(w.Desk))) return;
        if (w.Route != null) Activate(DeskOf(w.Desk));
        else Move(w, Active(display), false);
    }
    public void Observe(bool rescue = false)
    {
        var handles = ActiveHandles(Enumerate());
        if (Error.StartsWith("Desktop observation incomplete")) Error = "";
        List<Window> added = [];
        var raw = ManagedFront();
        CheckHandoff(raw);
        if (raw != preserveEmpty) preserveEmpty = 0;
        var held = RefreshBindings(handles, raw);
        var fg = EffectiveFront(raw, observing: true);
        if (rescue && !Phase.Asleep && !S.Paused && !WaitingRecovery && !configBusy) RescueReopened(handles, held);
        var bulk = BulkReturns(Now());
        foreach (nint h in handles)
        {
            if (held.Contains(h) || Native.Cloaked(h)) continue;
            var w = Windows.Find(w => w.H == h);
            if (w?.Suspended == true) continue;
            if (!RefreshHost(ref w, h, out var child)) continue;
            if (w != null && Saved.GetValueOrDefault(w.Handle)?.Parked == true)
            {
                // An app rule can change while the HWND is away. Resolve it from
                // its owning display, never from the physical parking position.
                if (!w.HasRule && Native.Same(h, w.Pid, w.Birth))
                {
                    var parkedRule = Core.Call<Rule>(new { op = "rule", source = Source, app = w.App, title = Native.Title(h) });
                    if (parkedRule.Kind == "Ignore")
                    {
                        if (Release(Saved[w.Handle])) Windows.Remove(w);
                        continue;
                    }
                    ApplyRule(w, parkedRule, DeskOf(w.Desk).Display);
                }
                // A tray hide during landing can leave an off-screen frame in
                // the ledger. Reattach it before skipping parked coordinates.
                bool reopened = w.HiddenWhileParked && !Native.IsIconic(h) && Native.IsWindowVisible(h);
                if (reopened) w.HiddenWhileParked = false;
                if ((w.TrayHidden || reopened && (w.Route == null || fg == h)) && Native.IsWindowVisible(h))
                    ReopenTray(w, Native.Outside(h, Screens) ? Current.Display : MonitorOf(Native.Frame(h)));
                if (raw != h) w.IgnoreParkedFocus = false;
                if (!Native.IsIconic(h) && Native.Outside(h, Screens))
                {
                    StayedParked(w);
                    w.ParkingFrame = Native.Frame(h);
                    // A stationary foreground handle during a switch isn't a taskbar click.
                    if (fg == h && !w.IgnoreParkedFocus && !Visible(w) && !w.Scratch && requested == null)
                    { Activate(DeskOf(w.Desk)); requested = w; }
                    continue; // Never learn a parked frame as a tile or a float's new home.
                }
            }
            if (Native.IsIconic(h))
            {
                if (w != null)
                {
                    w.Minimized = Saved.GetValueOrDefault(w.Handle)?.Parked != true;
                    if (!w.Minimized) StayedParked(w);
                    w.ExternalRestoreUntil = 0;
                }
                continue;
            }
            if (w == null && Native.Outside(h, Screens)) continue;
            var frame = Native.Frame(h);
            int mon = MonitorOf(frame);
            if (frame.Width < 60 || frame.Height < 40 || Native.Exclusive(h, frame, Screens[mon]))
            {
                if (w != null) w.Suspended = true;
                continue;
            }
            if (w == null || first || !w.HasRule || w.HostedPid != 0 || w.App == "applicationframehost.exe" || Source.Contains("title"))
            {
                int pid = Native.Pid(h);
                var ident = Native.Identity(pid);
                if (ident == null) continue;
                string app = Testing && pid != TestBrowserPid ? "fixture.exe" : ident.Value.App;
                if (SharedHost(app))
                {
                    child ??= IdentifyChild(h, pid);
                    if (child == null) continue;
                    app = child.App;
                }
                if (Excluded(app))
                {
                    if (w != null && (!Saved.TryGetValue(w.Handle, out var old) || Release(old))) Windows.Remove(w);
                    continue;
                }
                string title = Native.Title(h);
                if (w == null && title.Length == 0) continue;
                var rule = Core.Call<Rule>(new { op = "rule", source = Source, app, title });
                if (rule.Kind == "Ignore")
                {
                    if (w != null && (!Saved.TryGetValue(w.Handle, out var r) || Release(r))) Windows.Remove(w);
                    continue;
                }
                if (w == null)
                {
                    if (rule.All && rule.Home != null && HoldRoutedOverlap(h, pid, ident.Value.Birth, frame, rule.Home)) continue;
                    var home = Active(mon);
                    bool firstApp = !Windows.Any(x => x.App == app);
                    // Migrate the original Windows preview's single-app hint only at startup.
                    var memory = first && firstApp && !history.Apps.ContainsKey(app) ? S.Recall.GetValueOrDefault(app) : null;
                    if (memory != null && Desks.Any(d => d.Key == memory.Desk)) home = DeskOf(memory.Desk);
                    // A splash or utility that has always floated cannot take the
                    // first tile's route. A tile floated by the user still counts.
                    bool heldRoute = Windows.Any(x => x.App == app && (!x.Floating || x.HeldTile || x.Scratch));
                    bool routed = rule.Home != null && (rule.All || !heldRoute);
                    uint claimed = 0;
                    // A fixed-size splash must not consume the main window's
                    // launch. Title-specific routes are more precise than a launch.
                    bool launching = Launches.TryGetValue(app, out var launch) && launch.Until > Now() &&
                        !rule.TitleRoute && (Native.Resizable(h) || rule.Kind is "Tile" or "Float" or "Pin");
                    if (launching) { Launches.Remove(app); home = DeskOf(launch!.Key); claimed = launch.Slot; routed = true; }
                    else if (rule.TitleRoute && rule.Home != null) { home = Resolve(rule.Home, mon); Launches.Remove(app); }
                    else if (routed) home = Resolve(rule.Home!, mon);
                    bool floating = memory?.Floating ?? DefaultFloat(h, app);
                    w = new() { Slot = claimed == 0 ? S.Next++ : claimed, Pid = pid, Birth = ident.Value.Birth, Handle = (uint)h, App = app, Desk = home.Key, Floating = floating, Pinned = memory?.Pinned ?? false, FloatFrame = frame };
                    if (!floating) w.FloatFrame = null;
                    w.TookRoute = routed && rule.Home != null;
                    w.Origin = launching ? "launch" : routed ? "rule" : "active";
                    if (launching) w.Route = rule.Home;
                    w.PlacedAt = Now();
                    Windows.Add(w); added.Add(w);
                }
                w.App = app; w.HostedPid = child?.Pid ?? 0; w.HostedBirth = child?.Birth ?? 0; w.Desktop = S.Desktop;
                ApplyRule(w, rule, mon);
            }
            if (w.TrayHidden && Native.IsWindowVisible(h)) ReopenTray(w, mon);
            // A user-minimized tile has no parked recovery flag. Taskbar
            // activation can arrive one observation after SW_RESTORE. Allow
            // focus to settle before sending it back off screen.
            if (w.Minimized && !w.Pinned && !w.Exempt && !w.Scratch && !Visible(DeskOf(w.Desk)))
                w.ExternalRestoreUntil = Now() + 450;
            w.Minimized = false;
            if (w.ExternalRestoreUntil > 0)
            {
                if (fg == h && !suppressHandoff && requested == null && !w.Scratch && !w.Pinned && !Visible(DeskOf(w.Desk)))
                {
                    Activate(DeskOf(w.Desk)); requested = w; w.Pending = 0;
                }
                if (Visible(w) || Now() >= w.ExternalRestoreUntil) w.ExternalRestoreUntil = 0;
            }
            w.Frame = frame;
            if (w.Omitted != null) ObserveRelisted(w, frame, mon);
            if (Saved.GetValueOrDefault(w.Handle)?.Parked == true)
                ObserveReturn(w, frame, fg == h && !w.IgnoreParkedFocus && requested == null && !suppressHandoff, bulk.Contains(Instance(w)));
            if ((w.Floating || w.Scratch) && Visible(w) && w.Target == null && mon == ShownDesk(w).Display) w.FloatFrame = frame;
            if (fg == h && !w.Suspended)
            {
                if (Saved.GetValueOrDefault(w.Handle)?.Parked == true && !w.IgnoreParkedFocus && !Visible(w) && requested == null &&
                    w.ParkingFrame == null && !w.Parking.Defer && !w.Parking.DisplaysChanged)
                {
                    if (!w.Scratch) Activate(DeskOf(w.Desk));
                }
                if (Visible(w) && requested == null && (fg != preserveEmpty || Belongs(w, Current))) Remember(w);
            }
        }
        ClaimsFor(added);
        if (suppressHandoff) requested = Preferred(Current);
        if (fg != 0 && Windows.Find(w => w.H == fg && Visible(w)) is { } engaged)
            lastEngaged = (engaged.H, engaged.Pid, engaged.Birth, S.Current, Now());
        if (shown != 0 && !Windows.Any(w => w.Slot == shown && w.Scratch)) shown = 0;
        first = false;
    }
    public Layout LayoutFor(Desk d, string action = "", Window? focus = null, Window? other = null, Box? frame = null)
    {
        var deck = S.Get(d.Key);
        var members = Windows.Where(w => w.Desk == d.Key && OnDesktop(w) && (!w.Suspended || HoldsSlot(w)) && !w.Minimized && !w.Floating && !w.Scratch).ToArray();
        var all = Windows.Where(w => OnDesktop(w) && w.Desk == d.Key && !w.StoredFloat && !w.Scratch).Select(w => w.Slot).Order().ToArray();
        var ids = members.Select(w => w.Slot).Order().ToArray();
        // Windows virtual desktops cloak disjoint groups of HWNDs. Keep each
        // group's exact split tree when the visible subset changes, including
        // intermediate observations during a desktop transition.
        if (deck.Mode != Config.Layout) { deck.AlternateTrees.Clear(); deck.LastMembers = null; }
        bool changed = deck.LastMembers == null || !deck.LastMembers.SequenceEqual(ids);
        JsonElement? returning = null;
        if (changed && deck.Mode == Config.Layout)
        {
            uint[] Slots(JsonElement tree) => Core.Call<uint[]>(new { op = "validate-tree", tree }).Order().ToArray();
            if (deck.Tree is { } departing)
            {
                var prior = deck.LastMembers ?? Slots(departing);
                if (prior.Length != 0 && !prior.SequenceEqual(ids))
                {
                    deck.AlternateTrees.RemoveAll(t => Slots(t).SequenceEqual(prior));
                    deck.AlternateTrees.Insert(0, departing);
                    if (deck.AlternateTrees.Count > 12) deck.AlternateTrees.RemoveAt(12);
                }
            }
            if (members.Length < all.Length || deck.BeforeSuspend != null)
            {
                int match = deck.AlternateTrees.FindIndex(t => Slots(t).SequenceEqual(ids));
                if (match >= 0) { returning = deck.AlternateTrees[match]; deck.AlternateTrees.RemoveAt(match); }
            }
        }
        deck.LastMembers = ids;
        if (deck.BeforeSuspend != null && (!deck.Reserved.SequenceEqual(all) || deck.Mode != Config.Layout || action != ""))
        { deck.Reserved = []; deck.BeforeSuspend = null; }
        if (deck.BeforeSuspend != null && members.Length == all.Length)
        {
            deck.Tree = deck.BeforeSuspend;
            deck.BeforeSuspend = null; deck.Reserved = [];
        }
        else if (deck.BeforeSuspend == null && members.Length < all.Length && deck.Mode == Config.Layout && action == "")
        { deck.BeforeSuspend = deck.Tree; deck.Reserved = all; }
        if (returning != null) deck.Tree = returning;
        ExpireLaunches();
        var pending = Launches.Where(p => p.Value.Key == d.Key && p.Value.Slot != 0).ToDictionary(p => p.Value.Slot, p => p.Key);
        var result = ComputeLayout(d, deck, members, pending, action, focus, other, frame);
        deck.Tree = result.Tree; deck.Mode = Config.Layout; deck.Stage = result.Staged;
        deck.LaunchCards.Clear();
        foreach (var tile in result.Tiles)
        {
            if (pending.TryGetValue(tile.Slot, out var app))
            {
                deck.LaunchCards.Add(new Placeholder(app, tile.Frame)); continue;
            }
            var w = members.First(x => x.Slot == tile.Slot);
            w.TileMemory = tile.Memory;
            var target = deck.Full ? result.Single : tile.Frame;
            // An app minimum can change the next split. A delay for an older
            // request must never leave a newly computed landing place unused.
            if (w.Target != target) w.Pending = 0;
            w.Target = target;
        }
        return result;
    }
    Layout ComputeLayout(Desk d, Deck deck, Window[] members, Dictionary<uint, string> pending, string action, Window? focus, Window? other, Box? frame)
    {
        return Core.Call<Layout>(LayoutRequest(d, deck, members, pending, action, focus, other, frame));
    }
    object LayoutRequest(Desk d, Deck deck, Window[] members, Dictionary<uint, string> pending, string action, Window? focus, Window? other, Box? frame)
    {
        return new
        {
            op = "layout",
            output = Screens[d.Display].Area,
            layout = Config.Layout,
            spacing = Config.Spacing,
            slots = members.Select(w => w.Slot).Concat(pending.Keys.Order()),
            reserved = pending.Keys,
            apps = members.ToDictionary(w => w.Slot, w => w.App),
            recall = members.Where(w => w.TileMemory.HasValue && w.Desk == d.Key).ToDictionary(w => w.Slot, w => w.TileMemory),
            tree = deck.Mode == Config.Layout ? deck.Stage ?? deck.Tree : null,
            anchor = deck.Anchor,
            focus = focus?.Slot ?? 0,
            other = other?.Slot ?? 0,
            action,
            frame,
            minima = members.Where(w => w.MinW > 0 || w.MinH > 0).Select(w => new long[] { w.Slot, w.MinW, w.MinH })
        };
    }
    void MaintainStacks()
    {
        foreach (var (key, deck) in S.Decks.Where(p => p.Value.Full))
        {
            var tiles = Windows.Where(x => OnDesktop(x) && x.Desk == key && !x.Floating && !x.Scratch).ToArray();
            var live = tiles.Where(x => !x.Suspended && !x.Minimized).ToArray();
            if (tiles.Length == 0 || deck.SleepingStack is { } prior && live.Length > 0 && !live.Any(w => prior.Contains(w.Slot)))
                deck.Full = false;
            if (deck.Full && live.Length == 0) deck.SleepingStack ??= tiles.Select(x => x.Slot).ToArray();
            else deck.SleepingStack = null;
        }
    }
    static bool LearnMinimum(Window w, Box target, Box actual)
    {
        if (w.Floating || w.Scratch || Native.IsZoomed(w.H) || Native.IsIconic(w.H)) return false;
        bool learned = false;
        if (actual.Width > target.Width + 2 && actual.Width > w.MinW) { w.MinW = actual.Width; learned = true; }
        if (actual.Height > target.Height + 2 && actual.Height > w.MinH) { w.MinH = actual.Height; learned = true; }
        return learned;
    }
    bool Apply(uint only = 0, bool fitting = false, Transition? change = null, PointerTarget pointer = PointerTarget.None)
    {
        MaintainStacks();
        foreach (var d in Desks.Where(Visible)) LayoutFor(d);
        int failed = 0;
        bool refit = false;
        var front = ManagedFront();
        var eligible = Windows.Where(w => !w.Suspended && !w.Minimized && (only == 0 || w.Handle == only)).ToArray();
        var returning = eligible.Where(Visible).ToArray();
        var outgoing = eligible.Where(w => !Visible(w)).OrderBy(w => w.H == front).ThenBy(w => w.Recent).ToArray();
        foreach (var w in returning)
            if (!MissingBinding(w)) Land(w);
        if (change != null && !ConfirmSwitch(change)) return false;
        if (refit && !fitting && only == 0) return Apply(0, true, change, pointer);
        // Park covered stack members first and the previous foreground last.
        foreach (var w in outgoing)
            if (!MissingBinding(w) && !ParkWindow(w, front)) failed++;
        if (failed > 0) Error = $"{failed} window operations pending. Check app permissions.";
        else if (Error.Contains("operations pending")) Error = "";
        if (change != null) ChooseSurvivor(change);
        var prompt = RescuePrompts(only);
        if (requested is Window f && ReadyForFocus(f))
        {
            if (FocusWindow(prompt == 0 ? f.H : prompt))
            {
                Remember(f); lastEngaged = (f.H, f.Pid, f.Birth, S.Current, Now()); if (Error.StartsWith("Windows declined")) Error = "";
                if (pointer != PointerTarget.None) FollowPointer(Native.Frame(prompt == 0 ? f.H : prompt));
                AcceptedFocus(f, front);
            }
            else Error = "Windows declined the focus request.";
        }
        else if (pointer == PointerTarget.Workspace && requested == null && !Windows.Any(w => Visible(w) && Belongs(w, Current)))
            FollowPointer(null);
        if (!Testing && Windows.Any(w => w.IgnoreParkedFocus && !Visible(w) && w.H == Foreground() &&
           Saved.GetValueOrDefault(w.Handle)?.Parked == true && Native.Outside(w.H, Screens))) Native.FocusDesktop();
        requested = null;
        RecordHistory();
        return true;



        void Land(Window w)
        {
            // Our own reveal on return is never an external tray reopen.
            w.HiddenWhileParked = false;
            if (w.Exempt && !w.Pinned && !w.Scratch && !Visible(DeskOf(w.Desk))) return;
            w.Parking.ResetWrites(); w.IgnoreParkedFocus = false;
            if (Saved.GetValueOrDefault(w.Handle)?.Parked == true)
            {
                if (Now() < w.RetryRestore) { failed++; return; }
                if (!Native.Responsive(w.H) || !Native.Reveal(w.H, w.ParkedMaximized && w.Floating))
                {
                    w.RetryRestore = Now() + 600; failed++; return;
                }
                if (Testing) TestAfterReveal?.Invoke(w);
                if (MissingBinding(w) || !Native.IsWindowVisible(w.H) || Native.IsIconic(w.H))
                { LostDuringReturn(w); return; }
                var destination = Screens[DeskOf(w.Desk).Display].Area;
                bool maximized = w.ParkedMaximized && w.Floating;
                if (w.Floating || w.Scratch) w.Target = maximized ? null : (w.Target ?? w.FloatFrame ?? w.Frame).Fit(destination);
                // Land once in the final slot, behind the outgoing workspace.
                // Keep recovery armed through any timeout or asynchronous move.
                var landing = w.Target ?? w.Frame.Fit(destination);
                if (!maximized && !Native.Place(w.H, landing, revealed: true) || Native.Away(w.H, Screens))
                {
                    if (MissingBinding(w) || !Native.IsWindowVisible(w.H) || Native.IsIconic(w.H))
                    { LostDuringReturn(w); return; }
                    w.RetryRestore = Now() + 600; failed++; return;
                }
                w.RetryRestore = 0; w.Pending = 0; w.PromptUntil = Now() + 5000;
                w.Frame = Native.Frame(w.H);
                Returned(w);
                // Placement already ran while the window was returning. A second
                // identical request cannot move an app clamped at its minimum.
                if (LearnMinimum(w, landing, w.Frame)) { refit = true; return; }
            }
            if (!Native.IsWindowVisible(w.H) || Native.IsIconic(w.H) || MissingBinding(w)) return;
            var area = Screens[ShownDesk(w).Display].Area;
            if (w.Floating || w.Scratch)
            {
                if (Native.IsZoomed(w.H) && area.Rect.IntersectsWith(w.Frame.Rect)) { w.Target = null; return; }
                if (!area.Rect.IntersectsWith(w.Frame.Rect)) w.Target = (w.FloatFrame ?? w.Frame).Fit(area);
                if (w.Target != null) w.Target = w.Target.Value.Fit(area);
            }
            if (w.Target is not Box target) return;
            // A restore tolerance is useful during DWM transitions, but adjacent
            // tiles can retain a visible seam. Correct an otherwise settled
            // tile once. Do not keep fighting an app that rounds its own size.
            if (w.Frame == target || !w.Frame.Near(target)) w.Adjustment = null;
            else if (!w.Floating && !w.Scratch && !Native.IsZoomed(w.H) && (Testing || !Native.Down(1)) &&
                    w.Adjustment != (w.H, target) && Native.Same(w.H, w.Pid, w.Birth))
            {
                if (Record(w, false) && Native.PreviewMove(w.H, target, w.Frame)) w.Adjustment = (w.H, target);
            }
            if ((!w.Frame.Near(target) || Native.IsZoomed(w.H)) && Environment.TickCount64 >= w.Pending)
            {
                if (!Record(w, false)) { failed++; return; }
                if (!Native.Place(w.H, target, revealed: !Native.IsZoomed(w.H))) { failed++; w.Pending = Environment.TickCount64 + 1200; return; }
                var newFrame = Native.Frame(w.H);
                if (!newFrame.Near(target))
                {
                    refit |= LearnMinimum(w, target, newFrame);
                    w.Pending = Environment.TickCount64 + 700;
                }
                w.Frame = newFrame;
            }
            if (w.Floating || w.Scratch) { w.Target = null; w.FloatFrame = w.Frame; }
        }
    }
    public void Tick(bool force = false)
    {
        long now = Environment.TickCount64;
        if (now - lastCheck >= 1000 || force)
        {
            lastCheck = now;
            if (pendingReturnSave) SaveRecovery();
            if (S.Paused) FlushSession();
            Reload();
            if (!Config.PauseBuiltin || S.Paused && !BuiltinPaused) RefreshDisplays();
            if (!S.Paused && Bind != null && keyboardLayout != Native.InputLayout) RegisterBindings();
        }
        RetryStartup();
        if (CheckDisplayPolicy()) return;
        if (S.Paused)
        {
            if (Saved.Count > 0 && Now() >= nextRecovery) Restore("retry", 0);
            return;
        }
        try
        {
            if (!Testing && !force && SamplePointer()) return;
            Observe(rescue: true);
            Apply(); Save(force);
        }
        catch (DesktopUnavailableException) { Error = "Desktop observation incomplete. Retrying."; }
    }
}
