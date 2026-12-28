using System.Windows.Automation;

namespace Spaceman;

static partial class Verification
{
    // Use the system UI Automation client on the test worker. The strip lives
    // on the private desktop's separate UI thread, as it does in the agent.
    static void VerifyHudAccess(Form controller, Manager m, Action<bool, string> check)
    {
        var first = new ViewWindow(91, 0, "editor.exe", "1", new(0, 0, 580, 650), false, false, false, true, 1,
            PreviewFrame: new(0, 0, 750, 1100), PreviewIndex: 0);
        var second = first with { Slot = 92, Recent = 2, PreviewFrame = new(750, 0, 750, 1100), PreviewIndex = 1 };
        var other = first with { Slot = 93, Desk = "2", App = "browser.exe", Visible = false };
        var view = new View(m.Current, m.Desks.ToArray(), ["1"], m.Screens, [first, second, other], false, "",
            m.Config with { Style = "icons" }, null, 92, null);
        using var called = new ManualResetEventSlim();
        string? action = null;
        WorkspaceHud panel = null!;
        void Build(View v) => controller.Invoke(() => panel.Build(v, 0, true, 1.5f, true));
        var prior = Native.GetForegroundWindow();
        var handle = (nint)controller.Invoke(() =>
        {
            panel = new WorkspaceHud((desk, app, _) =>
            {
                action = desk.Key + "/" + app?.Slot;
                called.Set();
            });
            panel.Build(view, 0, false, 1.5f, true);
            return panel.Handle;
        })!;
        try
        {
            var root = AutomationElement.FromHandle(handle);
            AutomationElement[] Buttons() => root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)).Cast<AutomationElement>().ToArray();
            var icons = Buttons();
            check(icons.Count(b => b.Current.Name.StartsWith("Switch to workspace ")) == 2,
                "Windows UI Automation finds a named button for each visible workspace");
            check(icons.Count(b => b.Current.Name.StartsWith("Focus editor")) == 1 &&
                icons.Count(b => b.Current.Name.StartsWith("Focus browser")) == 1, "icon mode exposes one action per app in layout order");
            var desk = icons.Single(b => b.Current.Name == "Switch to workspace 2");
            var group = icons.Single(b => b.Current.Name.StartsWith("Focus editor"));
            var bounds = desk.Current.BoundingRectangle;
            check(!bounds.IsEmpty && !desk.Current.IsOffscreen && !desk.Current.IsKeyboardFocusable &&
                Native.GetForegroundWindow() == prior, "inspecting a workspace button at 150 percent preserves the foreground window");
            void Pick(AutomationElement button, string expected, string label)
            {
                action = null; called.Reset();
                ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                check(called.Wait(2000) && action == expected && Native.GetForegroundWindow() == prior, label);
            }
            Pick(desk, "2/", "the native Invoke action selects a workspace without activating the strip");
            Pick(group, "1/92", "the accessible grouped icon targets the same most recent window as a pointer click");
            var box = group.Current.BoundingRectangle;
            nint point = (nint)controller.Invoke(() =>
            {
                var pt = panel.PointToClient(new((int)(box.Left + box.Width / 2), (int)(box.Top + box.Height / 2)));
                return (nint)((pt.Y << 16) | (pt.X & 0xffff));
            })!;
            called.Reset();
            SendMessageW(handle, 0x201, 1, point);
            SendMessageW(handle, 0x202, 0, point);
            check(called.IsSet && action == "1/92", "a native mouse press and release on the private strip reaches the same grouped app as Invoke");
            called.Reset();
            SendMessageW(handle, 0x201, 1, point);
            Build(view with { Windows = [first, other] });
            SendMessageW(handle, 0x202, 0, point);
            check(!called.IsSet, "a disappearing app window between press and release cannot redirect a click to its sibling");
            Build(view with { Config = view.Config with { Style = "layouts", Position = "top" } });
            var layouts = Buttons();
            var editors = layouts.Where(b => b.Current.Name.StartsWith("Focus editor")).ToArray();
            check(editors.Length == 2 && editors[0].Current.Name != editors[1].Current.Name &&
                editors[0].Current.BoundingRectangle.Right <= editors[1].Current.BoundingRectangle.Left + 1 &&
                editors[1].Current.BoundingRectangle.Top < bounds.Top,
                "layout mode distinguishes two tiles of one app by position without using window titles");
            Pick(editors[0], "1/91", "the first layout tile invokes its exact logical slot");
            Build(view with { Windows = [first, second] });
            check(Buttons().All(b => b.Current.Name != "Switch to workspace 2"), "moving the last app removes the stale accessible button");
            void Stale(AutomationElement button)
            {
                try { ((InvokePattern)button.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); }
                catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException) { }
                controller.Invoke(() => { });
            }
            called.Reset(); Stale(desk);
            check(!called.IsSet, "a removed workspace button cannot select a different workspace at its old index");
            foreach (float dpi in new[] { 1f, 1.25f, 1.5f, 2f })
            {
                controller.Invoke(() => panel.Build(view, 0, true, dpi, true));
                var icon = Buttons().Single(b => b.Current.Name.StartsWith("Focus editor"));
                var rectangle = icon.Current.BoundingRectangle;
                int x = (int)(rectangle.Left + rectangle.Width / 2), y = (int)(rectangle.Top + rectangle.Height / 2);
                bool match = (bool)controller.Invoke(() =>
                {
                    var access = panel.AccessibilityObject;
                    var atIcon = access.HitTest(x, y);
                    var above = access.HitTest(x, (int)rectangle.Top - 2);
                    return atIcon?.Name == "Focus editor on workspace 1" && above?.Name == "Switch to workspace 1";
                })!;
                check(match && Math.Abs(rectangle.Width - 20 * dpi) <= 1, $"pointer and accessible app bounds agree at {dpi * 100:0} percent and leave the upper margin to the workspace");
            }
            var current = Buttons().First();
            controller.Invoke(() => panel.Dismiss(true));
            Stale(current);
            check(!called.IsSet, "a hidden workspace strip cannot receive a stale accessibility action");
        }
        finally { controller.Invoke(() => panel.Dispose()); }
    }
}
