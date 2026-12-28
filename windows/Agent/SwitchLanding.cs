namespace Spaceman;

partial class Manager
{
    // Remember only the selection state. Logical slots, session trees and
    // recovery entries still belong to their windows if a tab is replaced.
    sealed record Transition(Desk Destination, Window[] Incoming, string Current, string Previous,
        Dictionary<string, string> Active, Dictionary<string, string> Last, uint Scratch, nint Preserve);

    Transition? BeforeSwitch(Desk destination)
    {
        if (Visible(destination)) return null;
        var incoming = Windows.Where(w => w.Desk == destination.Key && !w.Suspended && !w.Minimized &&
            !w.Scratch && !w.Pinned && OnDesktop(w)).ToArray();
        if (incoming.Length == 0) return null; // An explicitly empty desk is still selectable.
        return new(destination, incoming, S.Current, S.Previous, new(S.Active), new(S.PreviousByDisplay), shown, preserveEmpty);
    }

    internal Action<Window>? TestAfterReveal;
    internal Func<nint, bool> FocusWindow = Native.Focus;

    static bool MissingBinding(Window w) => !Native.IsWindow(w.H) || Native.Pid(w.H) != w.Pid || Native.Cloaked(w.H);
    bool ReadyForFocus(Window w) => Visible(w) && w.RetryRestore == 0 && !Native.Away(w.H, Screens) &&
        !Native.Cloaked(w.H) && Native.Same(w.H, w.Pid, w.Birth);

    // A reveal followed by a disappearing handle, a cloak or a tray hide is
    // different from a timeout. Never force an app visible a second time.
    void LostDuringReturn(Window w)
    {
        w.Suspended = true;
        w.RetryRestore = w.Pending = w.PromptUntil = 0;
        if (Native.Same(w.H, w.Pid, w.Birth) && !Native.Cloaked(w.H))
        {
            if (!Native.IsWindowVisible(w.H)) w.TrayHidden = true;
            else if (Native.IsIconic(w.H))
            {
                // A new minimize after a successful reveal belongs to the user.
                // Restore normal coordinates while keeping the window iconic.
                w.Minimized = true;
                if (Saved.TryGetValue(w.Handle, out var original))
                {
                    Returned(w);
                    try { Native.Recover(original with { Parked = false }, Screens); }
                    catch (InvalidOperationException) { /* The binding may already be gone. */ }
                }
            }
        }
        // Give the next observation an opportunity to rebind the slot. In
        // particular a recursive minimum-size refit must not collapse the split.
        absent.TryAdd(w.Slot, 0);
    }

    void ChooseSurvivor(Transition change)
    {
        if (requested != null && !ReadyForFocus(requested))
            requested = change.Incoming.Where(ReadyForFocus).MaxBy(w => w.Recent);
    }

    // #1031. This is the commit point, before any outgoing HWND moves.
    // A still-live busy window continues its independent retry. Only losing
    // every expected binding cancels the switch.
    bool ConfirmSwitch(Transition change)
    {
        foreach (var w in change.Incoming)
        {
            if (w.Suspended) continue;
            if (MissingBinding(w) || w.RetryRestore == 0 && (!Native.IsWindowVisible(w.H) || Native.IsIconic(w.H)))
                LostDuringReturn(w);
        }
        if (change.Incoming.Any(w => !w.Suspended) || Launches.Values.Any(p => p.Key == change.Destination.Key))
        {
            ChooseSurvivor(change);
            return true;
        }
        S.Active = change.Active;
        S.PreviousByDisplay = change.Last;
        S.Current = change.Current;
        S.Previous = change.Previous;
        shown = change.Scratch;
        preserveEmpty = change.Preserve;
        requested = null;
        return false;
    }
}
