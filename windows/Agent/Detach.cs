using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace Spaceman;

static class TabMenu
{
    const string U = "user32.dll";
    [DllImport(U)] static extern nint GetMenu(nint h);
    [DllImport(U)] static extern nint GetSubMenu(nint menu, int pos);
    [DllImport(U)] static extern int GetMenuItemCount(nint menu);
    [DllImport(U)] static extern uint GetMenuItemID(nint menu, int pos);
    [DllImport(U)] static extern uint GetMenuState(nint menu, uint pos, uint flags);
    [DllImport(U, CharSet = CharSet.Unicode)] static extern int GetMenuStringW(nint menu, uint pos, StringBuilder text, int length, uint flags);
    [DllImport(U)] static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    const uint ByPosition = 0x400;
    static readonly string[] Names = ["Move tab to new window", "Move tabs to new window", "Move tab(s) to new window",
        "Move tab to a new window", "Detach tab", "Move this tab to a new window"];
    static bool Recognized(string name) => Names.Contains(name.Split('\t')[0].Replace("&", "").Trim(), StringComparer.OrdinalIgnoreCase);
    static uint? FindMenu(nint menu, int depth = 0)
    {
        if (depth > 8) return null;
        int count = GetMenuItemCount(menu);
        if (count < 0) throw new ArgumentException("The app menu changed");
        for (int i = 0; i < count; i++)
        {
            var state = GetMenuState(menu, (uint)i, ByPosition);
            if ((state & 3) != 0) continue;
            var child = GetSubMenu(menu, i);
            if (child != 0)
            {
                if (FindMenu(child, depth + 1) is { } nested) return nested;
                continue;
            }
            var label = new StringBuilder(128);
            if (GetMenuStringW(menu, (uint)i, label, label.Capacity, ByPosition) <= 0 || !Recognized(label.ToString())) continue;
            uint id = GetMenuItemID(menu, i);
            if (id > 0 && id <= ushort.MaxValue) return id;
        }
        return null;
    }

    // An accessibility timeout must never press a menu item later, after the
    // user has moved on. Search and invocation use separate, bounded stages.
    static InvokePattern? Accessible(nint h, int owner)
    {
        var root = AutomationElement.FromHandle(h);
        var isMenu = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem);
        var labels = new OrCondition(Names.Select(name => (Condition)new PropertyCondition(AutomationElement.NameProperty,
            name, PropertyConditionFlags.IgnoreCase)).ToArray());
        foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, new AndCondition(isMenu, labels)))
        {
            if (item.Current.ProcessId != owner || !item.Current.IsEnabled) continue;
            bool menu = false;
            var parent = TreeWalker.ControlViewWalker.GetParent(item);
            for (int depth = 0; depth < 24 && parent != null; depth++)
            {
                if (Automation.Compare(parent, root))
                {
                    if (menu && item.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke)) return (InvokePattern)invoke;
                    break;
                }
                var role = parent.Current.ControlType;
                if (role == ControlType.Document || parent.Current.ProcessId != owner) break;
                if (role == ControlType.MenuBar || role == ControlType.Menu) menu = true;
                parent = TreeWalker.ControlViewWalker.GetParent(parent);
            }
        }
        return null;
    }
    internal static bool Press(nint h, int pid, long birth, Func<nint> foreground, bool testing)
    {
        bool Valid() => Native.Same(h, pid, birth) && foreground() == h && Native.IsWindowVisible(h) && !Native.IsIconic(h) && !Native.Cloaked(h);
        if (!Valid() || testing && pid != Environment.ProcessId) throw new ArgumentException("Focus the source app first");
        var menu = GetMenu(h);
        if (menu != 0)
        {
            var command = FindMenu(menu);
            if (!Valid() || GetMenu(h) != menu) throw new ArgumentException("The source app changed");
            if (command == null) return false;
            if (!PostMessageW(h, 0x111, (nint)command.Value, 0)) throw new ArgumentException("Move Tab to New Window failed");
            return true;
        }
        if (testing) return false;
        var query = Task.Run(() => Accessible(h, pid));
        if (!query.Wait(1200)) throw new ArgumentException("The app menu did not respond in time");
        if (!Valid()) throw new ArgumentException("The source app changed");
        if (query.Result is not { } action) return false;
        long deadline = Environment.TickCount64 + 300;
        var press = Task.Run(() =>
        {
            if (!Valid() || Environment.TickCount64 > deadline) return false;
            action.Invoke();
            return true;
        });
        if (!press.Wait(500) || !press.Result) throw new ArgumentException("Move Tab to New Window could not be confirmed");
        return true;
    }
}

partial class Manager
{
    // Tests can allow only the process they created on their isolated desktop.
    internal int TestBrowserPid;
    void Detach(Window w, Desk destination, bool follow)
    {
        var h = w.H;
        var before = Enumerate().Concat(Windows.Select(x => x.H)).ToHashSet();
        bool chrome = (!Testing || TestBrowserPid == w.Pid) && Native.Identity(w.Pid)?.App == "chrome.exe";
        var prior = chrome ? ChromeTabs.Press(h, w.Pid, w.Birth, Foreground) : null;
        if (chrome ? prior == null : !TabMenu.Press(h, w.Pid, w.Birth, Foreground, Testing))
        {
            // Upstream single-tab and unsupported-app behavior is a normal move.
            Correction(w, destination);
            Move(w, destination, follow);
            return;
        }
        long until = Environment.TickCount64 + 800;
        nint candidate = 0;
        do
        {
            Thread.Sleep(32); Observe();
            if (!Windows.Contains(w) || w.H != h || !Native.Same(h, w.Pid, w.Birth))
                throw new ArgumentException("The source changed during tab detachment");
            var next = Windows.Where(x => !before.Contains(x.H) && !x.Suspended && !x.Minimized &&
                x.App == w.App && x.Pid == w.Pid && x.Birth == w.Birth && x.HostedPid == w.HostedPid).ToArray();
            if (next.Length > 1) throw new ArgumentException("Multiple new windows appeared. No tab was moved.");
            if (next.Length == 0) { candidate = 0; continue; }
            var tab = next[0];
            if (candidate != tab.H) { candidate = tab.H; continue; }
            if (Environment.TickCount64 > until || !Native.Same(tab.H, tab.Pid, tab.Birth)) break;
            if (prior != null)
            {
                if (!ChromeTabs.Confirm(prior, h, tab.H, w.Pid, until)) continue;
                if (Enumerate().Any(other => other != tab.H && !before.Contains(other) && Native.Pid(other) == w.Pid) ||
                    !Native.Same(h, w.Pid, w.Birth) || !Native.Same(tab.H, tab.Pid, tab.Birth) ||
                    !Native.IsWindowVisible(tab.H) || Native.IsIconic(tab.H) || Native.Cloaked(tab.H) ||
                    Environment.TickCount64 > until)
                    throw new ArgumentException("Chrome's tab windows changed before the move");
            }
            Move(tab, destination, follow);
            if (!follow) requested = w;
            return;
        } while (Environment.TickCount64 < until);
        throw new ArgumentException("No unique new tab window was confirmed within 800 ms");
    }
}
