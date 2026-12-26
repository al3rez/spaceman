using System.Runtime.InteropServices;

namespace Spaceman;

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size, Time; }
    [DllImport(U)] static extern bool GetLastInputInfo(ref LastInput info);
    internal static uint? InputStamp()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref info) ? info.Time : null;
    }
}

partial class Manager
{
    // Match FOCUS_SETTLE and SIBLING_HANDOFF in src/app/focus.rs. Windows
    // may accept SetForegroundWindow before the other thread processes it.
    const int FocusSettleMs = 250, SiblingHandoffMs = 1500;
    readonly record struct FocusId(nint Handle, int Pid, long Birth, uint Slot, int HostedPid, long HostedBirth)
    {
        public FocusId(Window w) : this(w.H, w.Pid, w.Birth, w.Slot, w.HostedPid, w.HostedBirth) { }
    }

    sealed class FocusIntent(Window window, long issued, uint? input)
    {
        public readonly FocusId Target = new(window);
        public readonly long Issued = issued;
        public readonly uint? Input = input;
        public long Until = issued + FocusSettleMs;
        public readonly HashSet<FocusId> Left = [];
        public readonly HashSet<FocusId> Reclaimed = [];
    }

    FocusIntent? intent;
    internal Func<uint?>? TestInputStamp;
    uint? FocusInput() => Testing ? TestInputStamp?.Invoke() : Native.InputStamp();

    void AcceptedFocus(Window target, nint prior)
    {
        long now = Now();
        var next = new FocusIntent(target, now, FocusInput());
        if (intent is { } last && now >= last.Issued && now < last.Until)
        {
            next.Left.UnionWith(last.Left);
            next.Left.Add(last.Target);
        }
        if (Windows.Find(w => w.H == prior) is { } left) next.Left.Add(new(left));
        next.Left.Remove(next.Target);
        intent = next;
    }

    // Commands and the strip can consult the pending selection. Only a worker
    // observation may ask Windows to correct a focus handoff.
    nint EffectiveFront(nint raw, bool observing = false)
    {
        if (intent is not { } pending) return raw;
        long now = Now();
        var target = Windows.Find(w => w.H == pending.Target.Handle);
        if (now < pending.Issued || now - pending.Issued >= SiblingHandoffMs || S.Paused ||
            target == null || new FocusId(target) != pending.Target || !OnDesktop(target) ||
            !Visible(target) || target.RetryRestore != 0 || !Native.IsWindowVisible(target.H) ||
            Native.IsIconic(target.H) || Native.Cloaked(target.H) || Native.Pid(target.H) != target.Pid)
        {
            intent = null;
            return raw;
        }
        if (raw == target.H)
        {
            pending.Until = now;
            pending.Left.Clear();
            return raw;
        }
        var other = Windows.Find(w => w.H == raw);
        bool settling = now < pending.Until;
        bool clicking = !Testing && Native.Down(1);
        if (other != null && pending.Reclaimed.Contains(new(other)) && FocusInput() != pending.Input)
        {
            // An explicit choice can follow immediately after correction,
            // before Windows has acknowledged the correction itself.
            intent = null;
            return raw;
        }
        // New geometry on a manually moved pin or a foreground dialog is
        // evidence of a new interaction, not a delayed report of the old one.
        if (other != null && (other.Floating && Visible(other) && !Native.Frame(raw).Near(other.Frame) ||
            Native.ModalOwner(Foreground()) == raw && raw != 0))
        {
            intent = null;
            return raw;
        }
        if (settling && !clicking && (raw == 0 || other != null && pending.Left.Contains(new(other))))
            return target.H;

        // Activation of a multi-window app can put its sibling in front on
        // another display or even select one parked on a hidden workspace.
        // Never counter a user input, an unknown input history, or a second
        // attempt by the same sibling. A real taskbar click must always work.
        if (!clicking && other != null && !other.Scratch && !other.Suspended && !other.Minimized &&
            !target.Scratch && !suppressHandoff && OnDesktop(other) && Instance(other) == Instance(target) &&
            ShownDesk(other).Key != ShownDesk(target).Key && !pending.Reclaimed.Contains(new(other)) &&
            pending.Input is uint at && FocusInput() == at && !Phase.Asleep && ReadyForFocus(target))
        {
            if (!observing) return target.H;
            if (requested == null && Native.BlockingDialog(target.H) == 0 && ManagedFront() == raw &&
                FocusInput() == at && FocusWindow(target.H))
            {
                pending.Reclaimed.Add(new(other));
                if (!settling)
                {
                    pending.Left.Clear();
                    pending.Until = now + FocusSettleMs;
                }
                pending.Left.Add(new(other));
                return target.H;
            }
        }
        // A brief focus gap after an acknowledgement does not identify a
        // different app. Keep the handoff deadline, never extend it.
        if (raw != 0 || clicking) intent = null;
        return raw;
    }
}
