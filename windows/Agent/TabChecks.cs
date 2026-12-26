using System.Runtime.InteropServices;

namespace Spaceman;

static partial class Verification
{
    sealed class TabFixture : Form
    {
        [DllImport("user32.dll")] static extern nint CreateMenu();
        [DllImport("user32.dll")] static extern nint CreatePopupMenu();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool AppendMenuW(nint menu, uint flags, nuint id, string text);
        [DllImport("user32.dll")] static extern bool SetMenu(nint h, nint menu);
        [DllImport("user32.dll")] static extern uint EnableMenuItem(nint menu, uint id, uint flags);
        nint submenu;
        public readonly List<Form> Opened = [];
        public int Count = 1, Invocations;
        public TabFixture()
        {
            Text = "Tab fixture"; ShowInTaskbar = false; StartPosition = FormStartPosition.Manual;
            Bounds = new Rectangle(110, 120, 500, 350);
            var menu = CreateMenu(); submenu = CreatePopupMenu();
            if (!AppendMenuW(submenu, 0, 84, "Move &Tab to New Window\tCtrl+F8") ||
               !AppendMenuW(menu, 16, (nuint)submenu, "Window") || !SetMenu(Handle, menu))
                throw new InvalidOperationException("Could not attach menu to test window");
        }
        public void Disable() => EnableMenuItem(submenu, 84, 3);
        protected override void WndProc(ref Message msg)
        {
            if (msg.Msg == 0x111 && msg.WParam == 84 && msg.LParam == 0)
            {
                Invocations++;
                for (int i = 0; i < Count; i++)
                {
                    var child = new Form
                    {
                        Text = "Detached fixture",
                        ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual,
                        Bounds = new Rectangle(135, 155, 440, 360)
                    };
                    child.Show(); Opened.Add(child);
                }
                return;
            }
            base.WndProc(ref msg);
        }
    }
    static void VerifyTabMenus(string root, Form controller, Display spec, Action<bool, string> check)
    {
        var source = controller.Invoke(() => { var f = new TabFixture(); f.Show(); return f; });
        nint main = controller.Invoke(() => source.Handle), front = main;
        List<nint> Read() => controller.Invoke(() => source.Opened.Select(f => f.Handle).Prepend(main).ToList());
        var p = new Store(Path.Combine(root, "tab-menu"));
        Store.Atomic(p.Config, Store.Template + "\n[[rules]]\nbundle_id='fixture.exe'\ntitle_contains='Detached'\naction='route'\nworkspace=9\n");
        var m = new Manager(p) { Testing = true, Displays = () => [spec], Enumerate = Read, Foreground = () => front };
        try
        {
            m.Start(); m.Tick(true);
            var original = m.Windows.Single();
            front = 0;
            try { m.Command(["move-tab", "2"]); throw new Exception("Unfocused menu pressed"); }
            catch (ArgumentException) { check(source.Invocations == 0 && original.Desk == "1", "tab action revalidates foreground before invoking a native menu"); }
            front = main;
            m.Command(["move-tab", "2"]); m.Tick(true);
            var first = m.Windows.Single(w => w.Desk == "2");
            check(source.Invocations == 1 && original.Desk == "1" && m.Current.Key == "1" && Native.Away(first.H, m.Screens),
                "real Win32 menu detach sends only the new window ahead of its workspace rule");
            m.Command(["move-tab", "3", "--follow"]); m.Tick(true);
            var next = m.Windows.Single(w => w.Desk == "3");
            check(source.Invocations == 2 && m.Current.Key == "3" && !Native.Away(next.H, m.Screens) &&
              Native.Away(main, m.Screens) && first.Desk == "2", "consecutive detach commands keep different destinations and honor follow");
            m.Command(["switch", "1"]); m.Tick(true);
            controller.Invoke(() => { source.Count = 0; });
            try { m.Command(["move-tab", "4"]); throw new Exception("Expired tab unexpectedly moved"); }
            catch (ArgumentException e)
            {
                check(e.Message.Contains("800 ms") && original.Desk == "1" && source.Invocations == 3,
                "detach timeout leaves the source in place and clears the pending destination");
            }
            controller.Invoke(() => { source.Count = 2; });
            try { m.Command(["move-tab", "5"]); throw new Exception("Ambiguous tabs moved"); }
            catch (ArgumentException e)
            {
                check(e.Message.Contains("Multiple") && m.Windows.All(x => x.Desk != "5") && original.Desk == "1",
                "two new windows from the same process cannot be mistaken for one detached tab");
            }
            controller.Invoke(() => source.Disable());
            m.Command(["move-tab", "4", "--follow"]);
            check(source.Invocations == 4 && original.Desk == "4" && m.Current.Key == "4", "disabled detach menu falls back to a whole-window move and follow");
            m.Command(["pause"]);
            check(m.Saved.Count == 0 && Read().All(h => !Native.Away(h, m.Screens)), "all tab fixture windows return after pause");
        }
        finally
        {
            controller.Invoke(() => { foreach (var f in source.Opened) f.Dispose(); source.Dispose(); });
        }
    }
}
