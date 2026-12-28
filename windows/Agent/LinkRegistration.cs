using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace Spaceman;

// Registration is per user, opt-in and tied to this executable. Never replace
// a different application's association or delete additions to its key.
sealed class LinkRegistration(RegistryKey classes, string executable, bool system)
{
    internal enum State { Free, Ours, Taken }
    const string Scheme = "spaceman";
    const string Title = "URL:Spaceman Settings";
    const string Marker = "Spaceman.Windows";
    const string Action = @"shell\open\command";
    string Command => $"\"{executable}\" --open-url \"%1\"";

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int change, uint flags, nint first, nint second);

    internal static State Current(bool? enabled = null)
    {
        using var root = Registry.CurrentUser.OpenSubKey(@"Software\Classes", enabled.HasValue)
            ?? throw new IOException("Windows user associations are unavailable.");
        return new LinkRegistration(root, Environment.ProcessPath!, true).Apply(enabled);
    }

    bool Owns(RegistryKey key)
    {
        using var shell = key.OpenSubKey("shell");
        using var open = shell?.OpenSubKey("open");
        using var command = open?.OpenSubKey("command");
        return key.ValueCount == 3 && key.SubKeyCount == 1 && key.GetValue("") as string == Title &&
            key.GetValue("URL Protocol") as string == "" && key.GetValue(Marker) as string == executable &&
            shell is { SubKeyCount: 1, ValueCount: 0 } && open is { SubKeyCount: 1, ValueCount: 0 } &&
            command is { SubKeyCount: 0, ValueCount: 1 } && command.GetValue("") as string == Command;
    }

    State Read()
    {
        using var key = classes.OpenSubKey(Scheme);
        if (key != null) return Owns(key) ? State.Ours : State.Taken;
        if (system)
        {
            using var other = Registry.ClassesRoot.OpenSubKey(Scheme);
            if (other != null) return State.Taken;
        }
        return State.Free;
    }

    internal State Apply(bool? enabled)
    {
        if (!enabled.HasValue) return Read();
        using var gate = new Mutex(false, @"Local\Spaceman.Windows.Association." + Environment.UserName);
        try { if (!gate.WaitOne(750)) throw new IOException("Association update in progress."); }
        catch (AbandonedMutexException) { }
        try
        {
            var before = Read();
            if (before == State.Taken || (before == State.Ours) == enabled.Value) return before;
            if (enabled.Value)
            {
                using var root = classes.CreateSubKey(Scheme, true, system ? RegistryOptions.None : RegistryOptions.Volatile);
                if (root.ValueCount != 0 || root.SubKeyCount != 0) return State.Taken;
                root.SetValue(Marker, executable);
                root.SetValue("", Title);
                using var cmd = root.CreateSubKey(Action, true, system ? RegistryOptions.None : RegistryOptions.Volatile);
                cmd.SetValue("", Command);
                root.SetValue("URL Protocol", "");
            }
            else
            {
                using var root = classes.OpenSubKey(Scheme, true);
                if (root == null || !Owns(root)) return State.Taken;
                root.DeleteValue("URL Protocol");
                root.DeleteSubKey(Action);
                root.DeleteSubKey(@"shell\open");
                root.DeleteSubKey("shell");
                root.DeleteValue(""); root.DeleteValue(Marker);
                if (root.ValueCount == 0 && root.SubKeyCount == 0) classes.DeleteSubKey(Scheme);
            }
            if (system) SHChangeNotify(0x08000000, 0, 0, 0);
            return Read();
        }
        finally { gate.ReleaseMutex(); }
    }
}
