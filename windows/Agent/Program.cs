global using System.IO;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace Spaceman;

static class Program
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal static string Instance => @"Local\Spaceman.Windows." + Environment.UserName;
    public static bool Login => Registry.CurrentUser.OpenSubKey(RunKey)?.GetValue("Spaceman.Windows") != null;
    public static void SetLogin(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue("Spaceman.Windows", "\"" + Environment.ProcessPath + "\" --background");
        else k.DeleteValue("Spaceman.Windows", false);
    }
    [STAThread]
    static int Main(string[] args)
    {
        // A shell link is data. Reject additional arguments before dispatching
        // any program switches, including recovery and startup management.
        if (LinkActivation.IsLink(args)) return LinkActivation.Run(args);
        if (args is ["--self-test", var report]) return Verification.Run(report);
        if (args is ["--apply-release", ..]) return ReleaseInstall.Finish(args);
        if (args is ["--check-release", ..] or ["--verify-release", ..]) return ReleaseInstall.Probe(args);
        if (args is ["--background", "--updated", var id] && ReleaseBuild.Current != null) ReleaseInstall.CleanupHelper(id);
        try
        {
            if (args is ["--remove-startup"]) { SetLogin(false); return 0; }
            if (args is ["--remove-links"]) return LinkRegistration.Current(false) == LinkRegistration.State.Ours ? 1 : 0;
            if (args is ["--register-links"]) return LinkRegistration.Current(true) == LinkRegistration.State.Ours ? 0 : 1;
            ApplicationConfiguration.Initialize();
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            if (args is ["--inspect", var operation])
            {
                string text = operation == "displays" ? Core.Encode(Screen.AllScreens.OrderByDescending(s => s.Primary).Select(s => new Display(s.DeviceName, new(s.WorkingArea), new(s.Bounds)))) : Manager.Inspect(new Store(inspect: true));
                using var stream = Console.OpenStandardOutput(); stream.Write(Encoding.UTF8.GetBytes(text)); return 0;
            }
            using var mutex = new Mutex(true, Instance, out var owner);
            if (!owner)
            {
                if (args.Contains("--recover")) return 2;
                if (!args.Contains("--background")) Host.Request(["open", "general"]);
                return 0;
            }
            var store = new Store();
            if (args.Contains("--recover"))
            {
                var mgr = new Manager(store); mgr.Start(true); return !mgr.WaitingRecovery && mgr.Saved.Count == 0 ? 0 : 2;
            }
            using var host = new Host(store, args);
            Application.Run(host); return 0;
        }
        catch (Exception e)
        {
            try
            {
                if (args.Contains("--inspect")) return 1;
                var store = new Store();
                Store.Atomic(Path.Combine(store.Root, "startup-error.txt"), e.GetType().Name + " during startup. Check config.toml and recovery data.");
            }
            catch { }
            return 1;
        }
    }
}

record ViewWindow(uint Slot, int Pid, string App, string Desk, Box Frame, bool Floating, bool Pinned, bool Scratch, bool Visible, long Recent, uint Handle = 0, Box? PreviewFrame = null, int PreviewIndex = int.MaxValue, bool Minimized = false, bool DefaultFloat = false);
record View(Desk Current, Desk[] Desks, string[] Active, Display[] Screens, ViewWindow[] Windows, bool Paused, string Error, Preferences Config, Box? Preview, uint Focus, string? Scrub, Placeholder[]? Pending = null, ScrubPosition? Glide = null, string[]? Full = null, bool SetupPending = false, string[]? Moved = null, bool BuiltinPaused = false, DisplayNotice? Notice = null);
record Job(string[] Args, TaskCompletionSource<string> Reply, ViewWindow? Selected = null, DragSignal? Move = null, Func<Manager, string>? Setup = null, bool ExplicitFocus = false);
sealed class Host : ApplicationContext
{
    readonly Control control = new();
    readonly TrayStatus tray;
    readonly ContextMenuStrip menu = new();
    readonly BlockingCollection<Job> jobs = new(64);
    readonly CancellationTokenSource finish = new();
    readonly Thread thread;
    readonly Keyboard keyboard;
    readonly Updates updates;
    readonly MoveEvents moves;
    readonly DisplayPower power;
    readonly Job powerSignal = new([], new(TaskCreationOptions.RunContinuationsAsynchronously));
    volatile DisplayPhase? presented;
    readonly FingerPicker finger = new();
    readonly Manager manager;
    readonly string[] args;
    readonly Effects effects;
    readonly ContextMenuStrip hudMenu = new();
    readonly System.Windows.Forms.Timer refresh = new() { Interval = 115 };
    static string Pipe => "Spaceman.Windows." + Environment.UserName;
    volatile View? current;
    long published;
    volatile bool stopping;
    string uiError = "";
    readonly List<SettingsWindow> settings = [];
    SetupWindow? tour;
    Picker? picker;
    readonly DeskOverlay switcher;
    readonly WindowOverlay overlay;
    readonly HoverFocus hover = new();
    long hudUntil, previewUntil;
    int menuDisplay;
    public Host(Store store, string[] args)
    {
        this.args = args;
        overlay = new WindowOverlay(Post, () => store.LightHud);
        switcher = new DeskOverlay(() => store.LightHud, async (cmd, chosen) =>
        {
            var response = await Enqueue(cmd, chosen);
            if (response.StartsWith("error: ")) uiError = response[7..];
        });
        effects = new Effects((desk, window, right) =>
        {
            if (!right)
            {
                hudUntil = previewUntil = 0;
                if (window == null) Post("switch-target", desk.Key);
                else Post("selected", window.Slot.ToString(), "focus-selected");
                return;
            }
            if (window == null || current == null || current.Paused) return;
            while (hudMenu.Items.Count > 0) hudMenu.Items[0].Dispose();
            try
            {
                // The menu and the write share a snapshot. Never clear a newer
                // rule that another editor installed while the menu was open.
                string source = File.ReadAllText(store.Config);
                HudRules.Populate(hudMenu, source, desk, window, async action =>
                {
                    try
                    {
                        await Task.Run(() => Core.Call<bool>(new { op = "hud-rule", source, app = window.App, action, workspace = desk.Name }));
                        uiError = "";
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { uiError = e.Message; }
                });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            { hudMenu.Items.Add("Cannot edit rule · " + e.Message.Replace("&", "&&")).Enabled = false; }
            TrayDesks.ApplyTheme(hudMenu, store.LightHud);
            menuDisplay = desk.Display;
            hudMenu.Show(Native.Pointer);
        }, () => store.LightHud);
        _ = control.Handle;
        keyboard = new Keyboard(cmd =>
        {
            finger.Interrupt();
            if (cmd is "picker" or "tab-next" or "tab-prev")
            {
                if (current is { Paused: false } v) switcher.Press(v, cmd != "picker", cmd == "tab-prev");
                return;
            }
            if (switcher.Running) switcher.Cancel();
            if (cmd == "overlay") OpenPicker(true);
            else Dispatch(true, cmd.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        }, OnGesture);
        keyboard.Scope = keys => switcher.State?.Open == true && switcher.HandleKey(keys);
        keyboard.Record = (mods, key) => settings.FirstOrDefault(s => s.ContainsFocus)?.CaptureShortcut(mods, key) == true;
        tray = new TrayStatus(menu, () => Settings("general"));
        menu.Opening += (_, e) => { BuildMenu(); e.Cancel = false; };
        manager = new(store)
        {
            UI = eventName =>
            {
                if (eventName == "exit") { stopping = true; return; }
                SendUI(() => Event(eventName));
            },
            Bind = config =>
            {
                // The first native write must wait for the UI thread to finish
                // registering the whole shortcut set. Never tile on a partial set.
                var result = new TaskCompletionSource<BindingResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                SendUI(() =>
                {
                    if (result.Task.IsCompleted) return;
                    finger.Clear();
                    switcher.Cancel();
                    var registration = keyboard.Register(config);
                    uiError = registration.Error;
                    if (!result.TrySetResult(registration)) keyboard.Clear();
                });
                if (!result.Task.Wait(3000)) result.TrySetResult(new(false, "Shortcut registration timed out"));
                return result.Task.Result;
            }
        };
        updates = new Updates(store, SetupCall);
        power = new DisplayPower(DisplayChanged);
        manager.DisplayNotifications = power.Subscribed;
        manager.LockNotifications = power.WatchingSession;
        moves = new MoveEvents(signal =>
        {
            if (stopping || power.Phase.Asleep || current is not { Paused: false } live || !live.Windows.Any(w => w.Handle == (uint)signal.Handle && w.Visible)) return;
            jobs.TryAdd(new Job([], new(TaskCreationOptions.RunContinuationsAsynchronously), Move: signal));
        });
        refresh.Tick += (_, _) => Refresh();
        if (!power.Phase.Asleep) refresh.Start();
        thread = new Thread(Work) { IsBackground = true, Name = "Spaceman windows", Priority = ThreadPriority.Normal };
        thread.Start();
        _ = Task.Run(Server);
        SystemEvents.SessionEnding += Ending;
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
    }
    void DisplayChanged(bool asleep)
    {
        if (stopping) return;
        // Phase is authoritative. If the queue is full the worker is already
        // runnable and checks it before processing the next command.
        jobs.TryAdd(powerSignal);
        keyboard.SetIdle(asleep);
        finger.Clear(); hover.Reset();
        hudUntil = previewUntil = 0;
        if (asleep)
        {
            refresh.Stop();
            switcher.Cancel(); overlay.Dismiss(); hudMenu.Close(); effects.Hide();
        }
        else refresh.Start();
    }
    void PreferencesChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (!stopping) SendUI(() =>
        {
            var light = Store.WindowsLight();
            manager.Store.RefreshAppearance(light);
            tray.Recolor();
            foreach (var page in settings) page.Recolor(light);
            picker?.Recolor(light); tour?.Recolor(light);
        });
    }
    void Ending(object? sender, SessionEndingEventArgs e)
    {
        if (!stopping) Enqueue(["quit"]).Wait(15000);
    }
    void SendUI(Action action) { try { if (!control.IsDisposed) control.BeginInvoke(action); } catch (InvalidOperationException) when (stopping) { } }
    void Event(string name)
    {
        if (name == "unbind") { switcher.Cancel(); finger.Clear(); keyboard.Clear(); overlay.Dismiss(); picker?.Close(); hudMenu.Close(); effects.Hide(); return; }
        if (name is "hud" or "preview-hud")
        {
            manager.Store.RefreshAppearance();
            if (name == "preview-hud") previewUntil = Environment.TickCount64 + 6000;
            else hudUntil = Environment.TickCount64 + 1150;
            return;
        }
        if (name == "login") { Program.SetLogin(!Program.Login); return; }
        if (name.StartsWith("settings ")) Settings(name[9..]);
    }
    void Publish()
    {
        var m = manager;
        Volatile.Write(ref published, Environment.TickCount64);
        current = new(m.Current, m.Desks.ToArray(), m.Desks.Where(m.Visible).Select(d => d.Key).ToArray(), m.Screens,
            m.ViewWindows(),
            m.S.Paused, m.Warning, m.Config, m.Preview, m.Focused?.Slot ?? 0, m.Scrub, m.Placeholders(), Full: m.Desks.Where(d => m.S.Get(d.Key).Full).Select(d => d.Key).ToArray(), SetupPending: m.S.SetupPending, Moved: m.S.Monitors.Keys.ToArray(), BuiltinPaused: m.BuiltinPaused, Notice: m.Notice);
        presented = manager.Phase;
    }
    void Work()
    {
        try
        {
            bool manual = args.Length == 0;
            manager.Start(args.Contains("--paused"), manual);
            manager.FirstDisplayPass(power.Phase);
            Publish();
            if (manual && manager.Store.Fresh && manager.S.SetupPending) SendUI(() => OpenSetup(true));
            if (!args.Contains("--background") && args.Contains("--settings"))
                SendUI(() => Settings("general"));
            while (!stopping)
            {
                Job? job = null;
                try
                {
                    string? answer = null;
                    if (manager.SetDisplayPhase(power.Phase)) { Publish(); continue; }
                    if (jobs.TryTake(out job, manager.PollDelay))
                    {
                        if (ReferenceEquals(job, powerSignal)) continue;
                        if (job.Setup is { } setup) answer = setup(manager);
                        else if (job.Move is { } signal)
                        {
                            if (!power.Phase.Asleep && ReferenceEquals(power.Phase, manager.Phase)) manager.NativeDrag(signal);
                            answer = "OK";
                        }
                        else
                        {
                            // An explicit layout action still needs current bindings
                            // after a long sleep. Plain status reads do not wake it.
                            if (!manager.S.Paused && !manager.Dragging && job.Args[0] is not ("pause" or "quit" or "restart" or "status" or "open" or "open-settings") &&
                                (!power.Phase.Asleep || job.Args[0] is not ("debug" or "settings" or "snapshot" or "displays" or "hud" or "wrong")))
                                manager.Observe();
                            answer = job.Selected is { } choice ? manager.SwitcherAction(job.Args, choice) : manager.Command(job.Args, job.ExplicitFocus);
                        }
                    }
                    else if (!ReferenceEquals(power.Phase, manager.Phase) || !manager.Poll()) continue;
                    Publish();
                    job?.Reply.TrySetResult(answer!);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    manager.Error = e is DesktopUnavailableException ? e.Message : "File temporarily unavailable. Retrying.";
                    job?.Reply.TrySetResult("error: " + manager.Error); Publish();
                }
                catch (Exception e) when (e is ArgumentException or FormatException or OverflowException or AggregateException)
                {
                    string msg = e is ArgumentException ? e.Message : "Invalid argument or unavailable action";
                    if (job == null) throw;
                    // A failed switch may have retired a binding while retaining the previous desk.
                    Publish();
                    job.Reply.TrySetResult("error: " + msg);
                }
                catch
                {
                    job?.Reply.TrySetResult("error: Worker stopped. Check recovery data."); throw;
                }
            }
        }
        catch (Exception e)
        {
            try { manager.Pause(false, "failure"); } catch { }
            try { Store.Atomic(Path.Combine(manager.Store.Root, "worker-error.txt"), e.GetType().Name + " while managing windows. Run --recover after resolving the problem."); } catch { }
        }
        finally
        {
            stopping = true;
            Thread.Sleep(130);
            if (!control.IsDisposed) SendUI(ExitThread);
        }
    }
    Task<string> Enqueue(string[] args, ViewWindow? selected = null, bool explicitFocus = false)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!stopping && args is ["restore-alt-tab" or "restore-command-tab" or "open-accessibility" or "check-for-updates" or "update-status"])
        {
            // Emergency release must not queue behind a stalled window or require tiling.
            SendUI(() =>
            {
                try
                {
                    reply.TrySetResult(stopping ? "error: Agent shutting down" :
                        UiCommand(args[0], keyboard, switcher, updates, current, () => OpenSetup(true, true)));
                }
                catch (Exception) { reply.TrySetResult("error: Could not complete the UI command"); }
            });
            return reply.Task;
        }
        if (args is ["tray-status"] && !stopping) { SendUI(() => reply.TrySetResult(tray.Status())); return reply.Task; }
        if (args is ["hud-status"] && !stopping) { SendUI(() => reply.TrySetResult(effects.HudStatus())); return reply.Task; }
        if (args.Length == 0 || args.Any(a => string.IsNullOrWhiteSpace(a)) || stopping || !jobs.TryAdd(new(args, reply, selected, ExplicitFocus: explicitFocus)))
            reply.TrySetResult("error: Empty command, agent shutting down or queue full");
        return reply.Task;
    }
    Task<string> SetupCall(Func<Manager, string> run)
    {
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (stopping || !jobs.TryAdd(new Job([], reply, Setup: run))) reply.TrySetResult("error: Agent busy. Try again.");
        return reply.Task;
    }
    internal static string UiCommand(string command, Keyboard keys, DeskOverlay overlay, Updates releases,
        View? view, Func<bool> access)
    {
        switch (command)
        {
            case "restore-alt-tab":
            case "restore-command-tab":
                keys.ReleaseAltTab(view?.Config.Lab("alt_tab") == true);
                overlay.CancelAltTab();
                return Core.Encode(new { intercepting = false, agent = "running", suspended = keys.AltSuspended });
            case "check-for-updates": return releases.Request(view);
            case "update-status": return releases.Request(view, statusOnly: true);
            case "open-accessibility":
                return access() ? Core.Encode(new { page = "window-access" }) :
                "error: Finish or close the current arrangement before reopening Window access";
            default: return "error: Unknown UI command";
        }
    }
    bool OpenSetup(bool welcome, bool access = false)
    {
        if (tour is { IsDisposed: false })
        {
            tour.WindowState = FormWindowState.Normal; tour.Activate();
            return !access || tour.ShowAccess();
        }
        tour = new SetupWindow(SetupCall, Post);
        tour.FormClosed += (_, _) => tour = null;
        tour.Begin(welcome, access);
        return true;
    }
    public void Post(params string[] args) => Dispatch(false, args);
    async void Dispatch(bool explicitFocus, string[] args)
    {
        if (args is ["tour"] or ["preview"] || (args is ["resume"] && current?.SetupPending == true))
        { OpenSetup(args[0] == "tour"); return; }
        var result = await Enqueue(args, explicitFocus: explicitFocus);
        if (result.StartsWith("error: ")) uiError = result[7..];
        else if (!uiError.StartsWith("Shortcut")) uiError = "";
    }
    public static void Request(string[] args, string? endpoint = null, int timeoutMs = 4000)
    {
        using var pipe = new NamedPipeClientStream(".", endpoint ?? Pipe, PipeDirection.InOut,
            PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous);
        pipe.Connect(1200);
        using var deadline = new CancellationTokenSource(timeoutMs);
        var bytes = Encoding.UTF8.GetBytes(Core.Encode(args) + "\n");
        pipe.WriteAsync(bytes.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult();
        byte[] reply = new byte[2];
        pipe.ReadExactlyAsync(reply.AsMemory(), deadline.Token).AsTask().GetAwaiter().GetResult();
        if (reply[0] != 'O' || reply[1] != 'K') throw new IOException("Settings request rejected");
    }
    async Task Server()
    {
        while (!finish.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(Pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(finish.Token);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(finish.Token);
                timeout.CancelAfter(2500);
                byte[] input = new byte[4097]; int total = 0;
                while (total < input.Length)
                {
                    int n = await pipe.ReadAsync(input.AsMemory(total), timeout.Token);
                    if (n == 0) break; total += n; if (input[total - 1] == 10) break;
                }
                if (total == 0 || input[total - 1] != 10) continue;
                var a = Core.Read<string[]>(Encoding.UTF8.GetString(input, 0, total));
                var result = await Enqueue(a, explicitFocus: true).WaitAsync(TimeSpan.FromSeconds(55));
                await pipe.WriteAsync(Encoding.UTF8.GetBytes(result), finish.Token);
                await pipe.FlushAsync(finish.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { await Task.Delay(100); }
        }
    }
    void OnGesture(Gesture g)
    {
        if (current is not { } view || view.Paused) return;
        var target = finger.Feed(view, g, Native.Pointer, Environment.TickCount64);
        if (target != null) Post("switch-target", target);
        if (finger.Selected != null && refresh.Interval > 32) refresh.Interval = 32;
    }
    void Refresh()
    {
        if (power.Phase.Asleep || !ReferenceEquals(presented, power.Phase) || current is not { } view) return;
        bool tracking = finger.Current(view, Environment.TickCount64);
        if (tracking) view = view with { Scrub = finger.Selected, Glide = finger.Position };
        var error = view.Error != "" ? view.Error : uiError;
        updates.Tick(view);
        tray.Update(view, error);
        effects.Update(view, Environment.TickCount64 < hudUntil, Environment.TickCount64 < previewUntil, hudMenu.Visible ? menuDisplay : -1);
        foreach (var page in settings) page.Status(view, error);
        switcher.Sync(view);
        bool recording = settings.Any(s => s.ContainsFocus && s.Recording);
        keyboard.TabOverride?.Heartbeat(Environment.TickCount64, Volatile.Read(ref published),
            !stopping && !view.Paused && view.Config.Lab("alt_tab") && view.Windows.Length > 0 &&
            !recording && !view.SetupPending && tour is not { Visible: true } && picker is not { Visible: true } &&
            !menu.Visible && !hudMenu.Visible && view.Preview == null);
        overlay.UpdateHold(view, recording || switcher.Running || picker is { Visible: true } || menu.Visible || hudMenu.Visible || view.Preview != null);
        var focus = hover.Probe(view, Volatile.Read(ref manager.PointerRevision), recording || switcher.Running || overlay.Tracking || picker is { Visible: true } ||
            menu.Visible || hudMenu.Visible || view.Preview != null || view.Scrub != null);
        if (focus != null) Post(focus);
        int interval = view.Preview != null ? 20 : tracking || overlay.Tracking || (!view.Paused && view.Config.Lab("focus_follows_mouse")) ? 32 : 115;
        if (refresh.Interval != interval) refresh.Interval = interval;
    }
    void BuildMenu()
    {
        while (menu.Items.Count != 0) menu.Items[0].Dispose();
        TrayDesks.ApplyTheme(menu);
        if (current is not { } v) { menu.Items.Add("Starting Spaceman…"); return; }
        if (v.Error != "" || uiError != "") menu.Items.Add(v.Error != "" ? v.Error : uiError).Enabled = false;
        if (!v.Paused)
        {
            TrayDesks.Add(menu, v, key => Post("switch-target", key));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Show workspace HUD", null, (_, _) => Post("hud"));
            menu.Items.Add(new ToolStripMenuItem("Automatic workspace HUD", null, async (_, _) =>
            {
                try
                {
                    await Task.Run(() => Core.Call<bool>(new { op = "hud-enabled", source = File.ReadAllText(manager.Store.Config), enabled = !v.Config.Hud }));
                    uiError = "";
                    if (!v.Config.Hud) Post("hud");
                    else hudUntil = previewUntil = 0;
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { uiError = ex.Message; }
            })
            { Checked = v.Config.Hud });
            menu.Items.Add(new ToolStripMenuItem("Desk switcher", null, (_, _) => OpenPicker(false))
            { ShortcutKeyDisplayString = keyboard.TabOverride != null ? "Alt+Tab" : keyboard.PickerKey });
            menu.Items.Add(new ToolStripMenuItem("Window actions", null, (_, _) => OpenPicker(true))
            { ShortcutKeyDisplayString = keyboard.OverlayKey });
        }
        menu.Items.Add(v.Paused ? "Resume tiling" : "Pause and restore", null, (_, _) => Post(v.Paused ? "resume" : "pause"));
        menu.Items.Add("Setup tour…", null, (_, _) => OpenSetup(true));
        menu.Items.Add("Settings…", null, (_, _) => Settings("general"));
        if (updates.Available)
            menu.Items.Add(new ToolStripMenuItem(updates.Action, null, (_, _) => updates.Check(true))
            { Enabled = updates.Enabled, ToolTipText = updates.Status });
        menu.Items.Add(new ToolStripMenuItem("Launch at login", null, (_, _) => Program.SetLogin(!Program.Login)) { Checked = Program.Login });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit Spaceman", null, (_, _) => Post("quit"));
    }
    void Settings(string target)
    {
        if (current == null) return;
        var page = SettingsWindow.ForLink(settings, () => new SettingsWindow(manager.Store, current, Post, keyboard, updates));
        page.Open(target); page.Activate();
    }
    void OpenPicker(bool actions)
    {
        if (current == null) return;
        if (!actions) { switcher.OpenMenu(current); return; }
        if (picker != null && !picker.IsDisposed) { picker.Next(); return; }
        picker = new Picker(current, actions, Post); picker.Show(); picker.Activate();
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            power.Dispose(); moves.Dispose();
            SystemEvents.SessionEnding -= Ending;
            SystemEvents.UserPreferenceChanged -= PreferencesChanged;
            if (!stopping) { _ = Enqueue(["quit"]); thread.Join(16000); }
            updates.Dispose();
            finish.Cancel(); refresh.Dispose(); tray.Dispose(); menu.Dispose(); hudMenu.Dispose(); keyboard.Dispose(); overlay.Dispose(); switcher.Dispose(); picker?.Dispose(); tour?.Dispose(); effects.Dispose(); control.Dispose();
        }
        base.Dispose(disposing);
    }
}

record BindingResult(bool Active, string Error = "");
sealed class Keyboard : NativeWindow, IDisposable
{
    readonly Action<string> run;
    readonly Touchpad touchpad = new();
    readonly Dictionary<int, string> commands = [];
    readonly Action<Gesture> gesture;
    public Func<Keys, bool>? Scope;
    public Func<uint, uint, bool>? Record;
    readonly HashSet<(uint Mod, uint Code)> active = [];
    internal Preferences? Running { get; private set; }
    public Keyboard(Action<string> run, Action<Gesture>? gesture = null) { this.gesture = gesture ?? (_ => { }); this.run = run; CreateHandle(new CreateParams { Parent = new nint(-3) }); }
    internal AltTab? TabOverride { get; private set; }
    internal bool AltSuspended { get; private set; }
    internal void ReleaseAltTab(bool optedIn)
    {
        AltSuspended = optedIn || Running?.Lab("alt_tab") == true;
        TabOverride?.Dispose();
        TabOverride = null;
    }
    internal string PickerKey { get; private set; } = "";
    internal string OverlayKey { get; private set; } = "";
    public void Clear()
    {
        TabOverride?.Dispose(); TabOverride = null;
        PickerKey = OverlayKey = "";
        touchpad.Set(Handle, null);
        foreach (int id in commands.Keys) Native.UnregisterHotKey(Handle, id);
        commands.Clear(); active.Clear(); Running = null;
    }
    int nextId;
    static Dictionary<(uint Mod, uint Code), (string chord, string command)> Plan(Preferences c, List<string> failed)
    {
        var layout = Native.InputLayout;
        var pending = new Dictionary<(uint Mod, uint Code), (string chord, string command)>();
        foreach (var (key, value) in c.Keys)
        {
            var chord = Native.Chord(key, layout);
            if (chord.Code == 0) failed.Add(key);
            else if (!pending.TryAdd(chord, (key, value))) failed.Add(key + " overlaps " + pending[chord].chord);
        }
        return pending;
    }
    // Test only unowned combinations. The active table stays intact even if
    // Windows denies one of the keys. This ID is never used for commands.
    internal void CheckAvailable(Preferences c, Preferences before)
    {
        if (c.Lab("command_tab") && c.Keys.ContainsKey("ctrl+alt+space") && !before.Keys.ContainsKey("ctrl+alt+space"))
            throw new ArgumentException("Ctrl+Alt+Space opens the Desk switcher.");
        if (c.Lab("window_overlay") && c.Keys.ContainsKey("ctrl+alt+o") && !before.Keys.ContainsKey("ctrl+alt+o"))
            throw new ArgumentException("Ctrl+Alt+O opens Window actions.");
        List<string> failed = [];
        var pending = Plan(c, failed);
        if (failed.Count != 0) throw new ArgumentException("Cannot map " + string.Join(", ", failed));
        // With multiple conflicts after a pause, users must be able to
        // repair the file one shortcut at a time.
        var previous = Running == null ? Plan(before, []) : null;
        foreach (var (chord, item) in pending)
        {
            if (active.Contains(chord) || previous?.ContainsKey(chord) == true) continue;
            const int probe = 0xbfff;
            if (!Native.RegisterHotKey(Handle, probe, chord.Mod, chord.Code))
                throw new ArgumentException("Windows could not register " + item.chord + ". Choose another shortcut.");
            Native.UnregisterHotKey(Handle, probe);
        }
    }
    // Optional Labs must never take over an explicit binding or pause tiling.
    string TryLab(string command, params string[] choices)
    {
        foreach (var candidate in choices)
        {
            var chord = Native.Chord(candidate);
            if (chord.Code == 0 || active.Contains(chord)) continue;
            nextId = nextId % 0xbffe + 1;
            if (!Native.RegisterHotKey(Handle, nextId, chord.Mod, chord.Code)) continue;
            commands.Add(nextId, command); active.Add(chord);
            return candidate;
        }
        return "";
    }
    public BindingResult Register(Preferences c)
    {
        List<string> failed = [];
        var pending = Plan(c, failed);
        if (failed.Count > 0) return new(commands.Count > 0, "Cannot map shortcut on this keyboard: " + string.Join(", ", failed));
        Clear();
        foreach (var (chord, item) in pending)
        {
            nextId = (nextId % 0xbffe) + 1;
            if (!Native.RegisterHotKey(Handle, nextId, chord.Mod, chord.Code)) failed.Add(item.chord);
            else commands.Add(nextId, item.command);
        }
        if (failed.Count > 0)
        {
            Clear(); return new(false, "Shortcut unavailable: " + string.Join(", ", failed));
        }
        active.UnionWith(pending.Keys); Running = c;
        if (!touchpad.Set(Handle, c)) failed.Add("Precision Touchpad");
        if (c.Lab("command_tab"))
        {
            PickerKey = TryLab("picker", "Ctrl+Alt+Space", "Ctrl+Alt+F10");
            if (PickerKey.Length == 0) failed.Add("Desk switcher");
        }
        if (c.Lab("window_overlay"))
        {
            OverlayKey = TryLab("overlay", "Ctrl+Alt+O", "Ctrl+Alt+F11");
            if (OverlayKey.Length == 0) failed.Add("Window actions");
        }
        if (!c.Lab("alt_tab")) AltSuspended = false;
        if (c.Lab("alt_tab") && !AltSuspended)
        {
            TabOverride = new AltTab(Handle);
            if (!TabOverride.Start())
            {
                TabOverride.Dispose(); TabOverride = null;
                failed.Add("Alt+Tab");
            }
        }
        return new(true, failed.Count == 0 ? "" : "Shortcut unavailable for " + string.Join(", ", failed) + ". Use the tray menu.");
    }
    bool idle;
    internal void SetIdle(bool asleep)
    {
        idle = asleep;
        if (asleep) TabOverride?.Heartbeat(0, 0, false);
        touchpad.Reset();
    }
    protected override void WndProc(ref Message m)
    {
        if (idle && (m.Msg == AltTab.MessageId || m.Msg is 0xff or 0x312)) { base.WndProc(ref m); return; }
        if (m.Msg == AltTab.MessageId)
        {
            if (TabOverride?.Matches(m.WParam) == true) run(m.LParam == 1 ? "tab-prev" : "tab-next");
            return;
        }
        if (m.Msg == 0xfe) touchpad.Changed(gesture);
        if (m.Msg == 0xff) touchpad.Input(m.LParam, gesture);
        if (m.Msg == 0x312 && commands.TryGetValue((int)m.WParam, out var cmd))
        {
            var data = (long)m.LParam;
            if (Record?.Invoke((uint)(data & 15), (uint)((data >> 16) & 0xffff)) == true) return;
            var key = (Keys)((data >> 16) & 0xffff) | ((data & 4) != 0 ? Keys.Shift : Keys.None);
            if (Scope?.Invoke(key) != true) run(cmd);
        }
        else base.WndProc(ref m);
    }
    public void Dispose() { Clear(); DestroyHandle(); }
}
