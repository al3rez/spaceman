using System.Runtime.InteropServices;

namespace Spaceman;

partial class Manager
{
    [DllImport("user32.dll")] static extern bool PostMessageW(nint window, uint message, nint w, nint l);

    // Only a local switcher gesture supplies this object. IPC cannot request app
    // closure. Resolve both slot and physical identity after the last observation.
    internal string SwitcherAction(string[] args, ViewWindow item)
    {
        if (S.Paused || args.Length < 3 || args[0] != "selected" || args[1] != item.Slot.ToString())
            throw new ArgumentException("Invalid switcher selection");
        var w = Windows.Find(x => x.Slot == item.Slot && !x.Suspended && x.App == item.App &&
            (x.HostedPid == 0 ? x.Pid : x.HostedPid) == item.Pid && x.Handle == item.Handle && Native.Same(x.H, x.Pid, x.Birth))
            ?? throw new ArgumentException("The selected window changed");
        switch (args[2])
        {
            case "place-tile":
            case "place-float":
                {
                    var d = Resolve(args[3]);
                    bool floating = args[2] == "place-float";
                    if (!floating && (!Native.Resizable(w.H) || w.RuleKind is "Float" or "Pin"))
                        throw new ArgumentException("Fixed or rule-floated window");
                    if (floating && w.RuleKind == "Pin") throw new ArgumentException("Pinned by a rule");
                    var card = w.FloatFrame ?? Card(w);
                    if (!floating && w.Floating && Visible(w)) w.FloatFrame = w.Frame;
                    w.HeldTile = true; w.Floating = floating;
                    if (floating) w.FloatFrame = card.Fit(Screens[d.Display].Area);
                    else w.Target = null;
                    Move(w, d, false);
                    requested = null; Apply(); Save(true); return "OK";
                }
            case "hide-app":
            case "close-app":
                {
                    // Ask each application window to close normally, allowing
                    // unsaved-document prompts. Never terminate processes.
                    bool close = args[2] == "close-app";
                    foreach (var member in Windows.Where(x => x.App == w.App && !x.Suspended && !x.Scratch).ToArray())
                    {
                        if (!Native.Same(member.H, member.Pid, member.Birth) || Native.Cloaked(member.H)) continue;
                        if (close)
                        {
                            if (!Testing && !PostMessageW(member.H, 0x10, 0, 0)) throw new ArgumentException("The app declined the close request");
                        }
                        else if (Visible(member) && Native.Responsive(member.H) && Native.Park(member.H)) member.Minimized = true;
                    }
                    return "OK";
                }
            default: return Command(args);
        }
    }
}
