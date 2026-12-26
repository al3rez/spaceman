using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Spaceman;

// Only handles an explicit move-tab. UI Automation examines the browser's
// tab strip, never document contents, URLs, tab names or page menus.
static class ChromeTabs
{
    internal sealed record Strip(HashSet<string> Tabs, string Selected)
    {
        internal bool Same(Strip other) => Selected == other.Selected && Tabs.SetEquals(other.Tabs);
        internal bool Detached(Strip remaining, Strip created) =>
            Tabs.Count > 1 && created.Tabs.Count == 1 && remaining.Tabs.Count == Tabs.Count - 1 &&
            !remaining.Tabs.Contains(Selected) && remaining.Tabs.IsSubsetOf(Tabs);
    }

    // chrome/app/chrome_command_ids.h, IDC_MOVE_TAB_TO_NEW_WINDOW. The
    // numeric command changed between the 149 and 150 stable branches.
    // Match a known branch of the loaded module, never just chrome.exe's
    // on-disk version (an update can be waiting for the browser to restart).
    internal static int Command(Version v) => (v.Major, v.Minor, v.Build) switch
    {
        (141, 0, 7390) or (142, 0, 7444) or (143, 0, 7499) or (144, 0, 7559) or
        (145, 0, 7632) or (146, 0, 7680) or (147, 0, 7727) or (148, 0, 7778) or (149, 0, 7827) => 34054,
        (150, 0, 7871) or (151, 0, 7922) or (152, 0, 7977) or (153, 0, 8010) or
        (154, 0, 8037) or (155, 0, 8059) or (156, 0, 8078) or (157, 0, 8103) or
        (158, 0, 8127) or (159, 0, 8154) or (160, 0, 8195) => 34056,
        _ => 0
    };

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(nint h, StringBuilder name, int capacity);
    [DllImport("user32.dll", SetLastError = true)]
    static extern nint SendMessageTimeoutW(nint h, uint msg, nint wParam, nint lParam, uint flags, uint ms, out nuint result);

    static int LoadedCommand(int pid)
    {
        using var proc = Process.GetProcessById(pid);
        if (proc.MainModule?.FileVersionInfo is not
            {
                ProductName: "Google Chrome", CompanyName: "Google LLC",
                OriginalFilename: "chrome.exe"
            }) return 0;
        foreach (ProcessModule module in proc.Modules)
        {
            if (!module.ModuleName.Equals("chrome.dll", StringComparison.OrdinalIgnoreCase)) continue;
            var info = module.FileVersionInfo;
            if (info is not { ProductName: "Google Chrome", CompanyName: "Google LLC", OriginalFilename: "chrome.dll" } ||
                !Version.TryParse(info.FileVersion, out var version) ||
                Path.GetFileName(Path.GetDirectoryName(module.FileName)) != version.ToString()) return 0;
            return Command(version);
        }
        return 0;
    }

    // A stalled provider may complete a read later. Only the caller can
    // dispatch the command, after the result and current focus are checked.
    static T Query<T>(Func<T> read, int budget)
    {
        if (budget <= 0) throw new ArgumentException("Chrome tab verification timed out");
        var task = Task.Run(read);
        try
        {
            if (task.Wait(budget)) return task.Result;
        }
        catch (AggregateException)
        {
            throw new ArgumentException("Could not verify Chrome's selected tab");
        }
        throw new ArgumentException("Chrome tab verification timed out");
    }

    static Strip? Read(nint h, int pid)
    {
        var frame = AutomationElement.FromHandle(h);
        if (frame.Current.ProcessId != pid || frame.Current.ClassName != "Chrome_WidgetWin_1") return null;
        var tabs = new HashSet<string>();
        string? selected = null;
        bool uncertain = false;
        void Inspect(AutomationElement parent, int depth)
        {
            if (depth > 14) { uncertain = true; return; }
            foreach (AutomationElement child in parent.FindAll(TreeScope.Children, Condition.TrueCondition))
            {
                var role = child.Current.ControlType;
                if (role == ControlType.Document || child.Current.ProcessId != pid) continue;
                var cls = child.Current.ClassName;
                if (role == ControlType.TabItem && cls == "Tab")
                {
                    if (!child.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) { uncertain = true; return; }
                    var id = string.Join(",", child.GetRuntimeId());
                    if (id == "" || !tabs.Add(id)) { uncertain = true; return; }
                    if (((SelectionItemPattern)pattern).Current.IsSelected)
                    {
                        if (selected != null) { uncertain = true; return; }
                        selected = id;
                    }
                }
                else if (cls is "BrowserRootView" or "NonClientView" or "BrowserFrameViewWin" or "GlassBrowserFrameView" or
                    "BrowserView" or "TopContainerView" or "TabStripRegionView" or "HorizontalTabStripRegionViewOld" or
                    "HorizontalTabStripRegionView" or "TabStrip" or "TabContainer" or "TabGroupView")
                    Inspect(child, depth + 1);
                if (uncertain) return;
            }
        }
        Inspect(frame, 0);
        return uncertain || selected == null ? null : new(tabs, selected);
    }

    internal static Strip? Inspect(nint h, int pid) => Query(() => Read(h, pid), 1200);

    // Returns null for a confirmed single tab. A failed multi-tab attempt
    // must never fall through and send the entire source to another desk.
    internal static Strip? Press(nint h, int pid, long birth, Func<nint> foreground)
    {
        bool Valid() => foreground() == h && Native.Same(h, pid, birth) && Native.IsWindowVisible(h) &&
            !Native.IsIconic(h) && !Native.Cloaked(h);
        var cls = new StringBuilder(64);
        if (!Valid() || GetClassNameW(h, cls, cls.Capacity) == 0 || cls.ToString() != "Chrome_WidgetWin_1")
            throw new ArgumentException("Focus a Chrome tab window first");
        var prior = Inspect(h, pid) ?? throw new ArgumentException("Chrome did not expose a single selected tab");
        if (!Valid()) throw new ArgumentException("The source app changed");
        if (prior.Tabs.Count == 1) return null;
        var cmd = Query(() => LoadedCommand(pid), 450);
        if (cmd == 0) throw new ArgumentException("This Chrome version has no verified detach command");
        if (Inspect(h, pid) is not { } current || !prior.Same(current) || !Valid())
            throw new ArgumentException("Chrome's selected tab changed");
        // WM_COMMAND dispatches Chrome's own active-tab menu action. No
        // global key events, mouse movement or background browser service.
        if (SendMessageTimeoutW(h, 0x111, cmd, 0, 0x23, 300, out _) == 0)
            throw new ArgumentException("Chrome's tab command did not respond");
        return prior;
    }

    internal static bool Confirm(Strip before, nint source, nint created, int pid, long until,
        Func<nint, int, Strip?>? read = null)
    {
        read ??= Read;
        return Query(() =>
        {
            // Chrome can destroy and rebuild UIA nodes while attaching a tab.
            // An incomplete sample goes back through the caller's bounded loop,
            // rechecking both HWNDs and the unique candidate before reading again.
            // Never retry the WM_COMMAND or treat an unreadable strip as empty.
            try
            {
                return read(source, pid) is { } remaining && read(created, pid) is { } detached &&
                    before.Detached(remaining, detached);
            }
            catch (Exception e) when (e is ElementNotAvailableException or ElementNotEnabledException or
                COMException or InvalidOperationException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }, (int)Math.Min(800, until - Environment.TickCount64));
    }
}
