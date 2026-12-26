namespace Spaceman;

// The strip is a nonactivating layered window. Its artwork has no native
// child controls, so expose virtual buttons using the same live positions
// and logical targets as pointer dispatch. Never expose document titles.
sealed partial class WorkspaceHud
{
    StripAccess? stripAccess;
    protected override AccessibleObject CreateAccessibilityInstance() => stripAccess ??= new StripAccess(this);
    protected override void OnVisibleChanged(EventArgs e)
    {
        if (!Visible) { pressed = null; ClearStill(); }
        base.OnVisibleChanged(e);
        stripAccess?.Sync();
    }

    protected override void WndProc(ref Message m)
    {
        // Let the UI Automation bridge use the virtual MSAA children.
        // The default Form UIA provider only enumerates child HWNDs.
        if (m.Msg == 0x003d && unchecked((int)m.LParam) == System.Windows.Automation.Provider.AutomationInteropProvider.RootObjectId)
        { DefWndProc(ref m); return; }
        base.WndProc(ref m);
    }


    sealed record ButtonInfo(Target Id, Rectangle Bounds, string Name, bool Selected);

    IEnumerable<ButtonInfo> ButtonList()
    {
        if (!Visible || !Presented) yield break;
        Rectangle ScreenBox(RectangleF box)
        {
            box.Offset(-scroll, 0);
            box.Intersect(new RectangleF(Point.Empty, content));
            if (box.IsEmpty || box.Width <= 0 || box.Height <= 0) return Rectangle.Empty;
            return Rectangle.FromLTRB(anchor.X + (int)Math.Round(box.Left * scale), anchor.Y + (int)Math.Round(box.Top * scale),
                anchor.X + (int)Math.Round(box.Right * scale), anchor.Y + (int)Math.Round(box.Bottom * scale));
        }
        foreach (var cell in Row)
        {
            var name = cell.Desk.Name;
            var key = cell.Desk.Key;
            var group = cell.Live;
            if (!layouts && cell.Apps.Length != 0) group.Width = cell.IconX - 2 - group.Left;
            yield return new(new(device, key, null), ScreenBox(group), $"Switch to workspace {name}", active == key);
            var targets = AppTargets(cell).ToArray();
            foreach (var (app, box) in targets)
            {
                var label = Path.GetFileNameWithoutExtension(app.App);
                if (layouts)
                {
                    var peers = targets.Where(t => SameApp(t.App, app)).ToArray();
                    if (peers.Length > 1) label += $" window {Array.FindIndex(peers, t => t.App.Slot == app.Slot) + 1} of {peers.Length}";
                }
                yield return new(new(device, key, app.Slot), ScreenBox(box), $"Focus {label} on workspace {name}", false);
            }
        }
    }

    sealed class StripAccess(WorkspaceHud panel) : ControlAccessibleObject(panel)
    {
        ActionAccess[]? children;
        ActionAccess[] Buttons => children ??= panel.ButtonList().Select(item => new ActionAccess(this, panel, item)).ToArray();
        public override AccessibleRole Role => AccessibleRole.ToolBar;
        public override string? Name { get => "Workspace strip"; set { } }
        public override int GetChildCount() => Buttons.Length;
        public override AccessibleObject? GetChild(int index) => Buttons.ElementAtOrDefault(index);
        public override AccessibleObject? HitTest(int x, int y)
        {
            var origin = panel.anchor;
            var point = new PointF((x - origin.X) / panel.scale, (y - origin.Y) / panel.scale);
            if (panel.TargetAt(point, false) is not { } hit) return base.HitTest(x, y);
            return Buttons.FirstOrDefault(b => b.Info.Id == hit.Id);
        }

        // Preserve object identity across animation frames. Once a target
        // disappears its old provider must never point at another row item.
        internal void Sync()
        {
            if (children == null) return;
            var old = children.ToDictionary(b => b.Info.Id);
            List<ActionAccess> updated = [];
            bool changed = false;
            foreach (var item in panel.ButtonList())
            {
                if (!old.TryGetValue(item.Id, out var child)) child = new ActionAccess(this, panel, item);
                changed |= child.Info.Name != item.Name || child.Info.Selected != item.Selected;
                child.Info = item;
                updated.Add(child);
            }
            bool reordered = !children.SequenceEqual(updated);
            if (reordered) children = updated.ToArray();
            if ((reordered || changed) && panel.Visible && panel.IsHandleCreated)
                panel.AccessibilityNotifyClients(reordered ? AccessibleEvents.Reorder : AccessibleEvents.StateChange, -1);
        }
        internal bool Contains(ActionAccess action) => panel.Visible && panel.Presented && Buttons.Contains(action);
    }

    sealed class ActionAccess(StripAccess parent, WorkspaceHud panel, ButtonInfo entry) : AccessibleObject
    {
        internal ButtonInfo Info = entry;
        ButtonInfo? Current => parent.Contains(this) ? Info : null;
        public override AccessibleObject Parent => parent;
        public override AccessibleRole Role => AccessibleRole.PushButton;
        public override string? Name { get => Current?.Name; set { } }
        public override string DefaultAction => Info.Id.Slot == null ? "Switch" : "Focus";
        public override string? Description => Current?.Selected == true ? "Current workspace" : null;
        public override Rectangle Bounds => Current?.Bounds ?? Rectangle.Empty;
        public override AccessibleStates State => Current is not { } entry
            ? AccessibleStates.Unavailable | AccessibleStates.Invisible
            : (entry.Selected ? AccessibleStates.Pressed : 0) | (entry.Bounds.IsEmpty ? AccessibleStates.Offscreen : 0);
        public override void DoDefaultAction()
        {
            if (!panel.IsHandleCreated || panel.IsDisposed || Current == null) return;
            panel.BeginInvoke(() =>
            {
                if (Current is { Id: var id }) panel.ActivateTarget(id, false);
            });
        }
    }
}
