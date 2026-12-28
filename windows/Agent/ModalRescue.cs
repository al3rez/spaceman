using System.Runtime.InteropServices;

namespace Spaceman;

static partial class Native
{
    [DllImport(U)] static extern bool IsWindowEnabled(nint h);
    [DllImport(U)] static extern nint GetLastActivePopup(nint h);

    // Require a real same-process chain of disabled owners. A process can have
    // several windows on different desks, and a tool palette is not a prompt.
    internal static nint ModalOwner(nint dialog)
    {
        if (dialog == 0 || !IsWindowEnabled(dialog)) return 0;
        nint owner = GetWindow(dialog, 4); // GW_OWNER
        if (owner == 0 || IsWindowEnabled(owner)) return 0;
        int pid = Pid(dialog);
        nint child = dialog;
        for (int depth = 0; depth < 12; depth++)
        {
            if (!IsWindowVisible(child) || IsIconic(child) || IsZoomed(child) || Cloaked(child) ||
                (GetWindowLongW(child, -20) & (0x80 | 0x08000000)) != 0 ||
                (GetWindowLongW(child, -16) & 0x40C00000) != 0x00C00000 ||
                !IsWindow(owner) || Pid(owner) != pid || IsWindowEnabled(owner)) return 0;
            child = owner;
            owner = GetWindow(child, 4);
            // Windows Forms can attach a top-level frame to an invisible
            // taskbar proxy. The last visible owner is the application frame.
            if (owner == 0 || !IsWindowVisible(owner)) return child;
        }
        return 0;
    }

    internal static nint BlockingDialog(nint h, nint front = 0)
    {
        if (IsWindowEnabled(h)) return 0;
        if (front != 0 && ModalOwner(front) == h) return front;
        var last = GetLastActivePopup(h);
        if (last != h && ModalOwner(last) == h) return last;
        var popup = GetWindow(h, 6); // GW_ENABLEDPOPUP
        return popup != h && ModalOwner(popup) == h ? popup : 0;
    }

    internal static bool MovePrompt(nint h, nint dialog, Box frame, Box target, Box area, bool confirm)
    {
        if (IsHungAppWindow(dialog) || !GetWindowRect(dialog, out var raw)) return false;
        int dx = raw.L - frame.X, dy = raw.T - frame.Y;
        if (Math.Abs(dx) > 128 || Math.Abs(dy) > 128 || Frame(dialog) != frame || ModalOwner(dialog) != h) return false;
        // ASYNCWINDOWPOS | NOOWNERZORDER | NOACTIVATE | NOZORDER | NOSIZE
        return SetWindowPos(dialog, 0, target.X + dx, target.Y + dy, 0, 0, 0x4215) &&
            (!confirm || WaitFor(() => ModalOwner(dialog) != h || area.Rect.IntersectsWith(Frame(dialog).Rect)));
    }
}

partial class Manager
{
    sealed record PromptPlacement(Box? Target);
    Box? PromptTarget(nint dialog, Box frame, Box area, string app)
    {
        if (frame.Width < 50 || frame.Height < 50) return null;
        var target = Core.Call<PromptPlacement>(new { op = "modal-target", frame, area, screens = Screens.Select(s => s.Bounds) }).Target;
        if (target == null ||
            Core.Call<Rule>(new { op = "rule", source = Source, app, title = Native.Title(dialog) }).Kind == "Ignore") return null;
        return target;
    }

    nint ManagedFront()
    {
        nint h = Foreground();
        if (h == 0 || Windows.Any(w => w.H == h)) return h;
        nint owner = Native.ModalOwner(h);
        if (owner == 0 || Windows.Find(w => w.H == owner) is not { } w || !OnDesktop(w) ||
            w.Minimized || w.Suspended || !Native.Same(owner, w.Pid, w.Birth)) return h;
        if (Visible(w)) return owner;
        if (w.Scratch || w.Pinned || Saved.GetValueOrDefault(w.Handle)?.Parked != true) return h;
        return PromptTarget(h, Native.Frame(h), Screens[DeskOf(w.Desk).Display].Area, w.App) == null ? h : owner;
    }

    bool RescuePrompt(nint owner, nint dialog, string app, bool confirm = false)
    {
        if (dialog == 0 || Native.Away(owner, Screens) || Native.Cloaked(owner)) return true;
        var frame = Native.Frame(dialog);
        var area = Screens[MonitorOf(Native.Frame(owner))].Area;
        return PromptTarget(dialog, frame, area, app) is not Box target || Native.MovePrompt(owner, dialog, frame, target, area, confirm);
    }

    // Match the upstream five-second grace period for delayed, unfocused
    // prompts. Re-parking ends it immediately, even with a visible sibling.
    nint RescuePrompts(uint only)
    {
        nint front = Foreground(), focus = 0;
        long now = Now();
        var focusedOwner = Native.ModalOwner(front);
        foreach (var w in Windows)
        {
            if (!Visible(w) || !OnDesktop(w)) { w.PromptUntil = 0; continue; }
            if ((only != 0 && w.Handle != only) || w.RetryRestore != 0 ||
                (w != requested && w.H != focusedOwner && now >= w.PromptUntil)) continue;
            nint dialog = Native.BlockingDialog(w.H, front);
            if (dialog == 0 || !Native.Same(w.H, w.Pid, w.Birth)) continue;
            // Match RECENT_RESTORE_WINDOW. A failed passive placement can
            // retry on the next poll, but cannot renew the owner's deadline.
            RescuePrompt(w.H, dialog, w.App, w == requested);
            if (w == requested && !Native.Away(dialog, Screens)) focus = dialog;
        }
        return focus;
    }
}
