using System.Runtime.InteropServices;
namespace Spaceman;

static partial class Verification
{
    [DllImport("user32.dll")]
    static extern nint SendMessageW(nint h, uint message, nint w, nint l);
    static void VerifyRecorder(Store store, View v, Action<bool, string> check)
    {
        const string fixture = "version=1\n[shortcuts]\ndefaults=false\n[shortcuts.bindings]\n'ctrl+alt+shift+f8'='switch 1'\n";
        Store.Atomic(store.Config, fixture);
        string Read() => File.ReadAllText(store.Config);
        var config = Core.Parse(fixture);
        string? ran = null;
        using var keyboard = new Keyboard(cmd => ran = cmd);
        using var other = new Keyboard(_ => { });
        var reserved = config with { Keys = new() { { "ctrl+alt+shift+f9", "balance" } } };
        check(keyboard.Register(config).Active && other.Register(reserved).Active,
            "two private native windows own separate shortcuts for recorder tests");
        using var page = new SettingsWindow(store, v with { Config = config }, _ => { }, keyboard);
        keyboard.Record = page.CaptureShortcut;
        page.Open("shortcuts");
        void Edit() => Descendants(page).OfType<Button>().Single(b => b.Name == "switch 2").PerformClick();
        Edit();
        // Send only to the fixture's own message-only window. No desktop input.
        void Existing() => SendMessageW(keyboard.Handle, 0x312, 1, ((int)Keys.F8 << 16) | 7);
        keyboard.SetIdle(true); Existing();
        check(ran == null && page.Recording && Read() == fixture && !Descendants(page).OfType<Label>()
            .Any(c => c.Name == "Capture status" && c.Text.Contains("switch 1")),
            "a display sleep suppresses registered hotkeys without removing a recording");
        keyboard.SetIdle(false); Existing();
        check(ran == null && page.Recording && Read() == fixture &&
            Descendants(page).OfType<Label>().Single(c => c.Name == "Capture status").Text.Contains("switch 1"),
            "registered WM_HOTKEY is consumed by the recorder instead of switching desks");
        page.CaptureShortcut(7, (uint)Keys.F9);
        check(page.Recording && Read() == fixture && keyboard.Running == config &&
            Descendants(page).OfType<Label>().Single(c => c.Name == "Capture status").Text.Contains("could not register"),
            "a busy Windows shortcut leaves the running plan and file unchanged");
        var cancel = Descendants(page).OfType<Button>().Single(b => b.Text == "Cancel");
        var escape = Message.Create(cancel.Handle, 0x100, (nint)Keys.Escape, 1);
        check(cancel.PreProcessMessage(ref escape) && !page.Recording, "Escape in the focused recorder is handled by the Windows Forms command-key path");
        Existing();
        check(ran == "switch 1" && !page.Recording, "cancel returns registered keys to normal dispatch");
        other.Clear(); Edit(); page.CaptureShortcut(7, (uint)Keys.F9);
        var changed = Core.Parse(Read());
        check(!page.Recording && changed.Keys["ctrl+alt+shift+f9"] == "switch 2" && keyboard.Register(changed).Active,
            "an available key passes preflight, saves and registers after reload");
        check(!other.Register(reserved).Active, "temporary availability probes do not release the live registration");
        keyboard.Clear();
        check(other.Register(reserved).Active, "disposing the active plan releases the tested key");
        keyboard.CheckAvailable(reserved, changed);
        check(keyboard.Running == null && other.Running == reserved, "a paused agent can repair a different binding while one pre-existing conflict remains");
        other.Clear();
        var symbol = Native.Chord("ctrl++");
        check(symbol.Code != 0 && Native.Chord("ctrl+forwarddelete").Code != Native.Chord("ctrl+backspace").Code,
            "the Windows resolver accepts the plus key and distinguishes the forward Delete key");
        var lab = config with { Labs = new() { { "command_tab", true } }, Keys = new() { { "ctrl+alt+space", "balance" } } };
        bool refused = false;
        try { keyboard.CheckAvailable(lab, config); } catch (ArgumentException e) { refused = e.Message.Contains("Desk switcher"); }
        check(refused, "recorder cannot shadow the enabled Desk switcher shortcut");
        var aliases = config with { Keys = new() { { "ctrl+return", "switch 1" }, { "ctrl+enter", "switch 2" } } };
        refused = false;
        try { keyboard.CheckAvailable(aliases, config); } catch (ArgumentException e) { refused = e.Message.Contains("overlaps"); }
        check(refused, "two names mapping to the same native combination are rejected before registration");
        check(Native.RecordedKey(46) == "forwarddelete" && Native.RecordedKey(8) == "backspace" && Native.RecordedKey(48) == "0"
            && Native.RecordedKey(37) == "left" && Native.RecordedKey(123) == "f12" && Native.RecordedKey(97) == null,
            "recording distinguishes Delete, Backspace, navigation, physical digits and function keys");
    }
}
