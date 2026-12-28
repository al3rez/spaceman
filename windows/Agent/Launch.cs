using Microsoft.Win32;
using System.Diagnostics;
namespace Spaceman;

partial class Manager
{
    const long LaunchTimeout = 15000, LaunchDebounce = 1500;
    readonly Dictionary<string, Reservation> Launches = new(StringComparer.OrdinalIgnoreCase);
    internal Func<string, bool>? TestLauncher;
    internal static string? RegisteredPath(string app)
    {
        // Only accept an executable name. The path is supplied by Windows.
        if (!app.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || app != Path.GetFileName(app) ||
            app.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\" + app;
        string path = (Registry.GetValue(@"HKEY_CURRENT_USER\" + key, "", null) as string ??
            Registry.GetValue(@"HKEY_LOCAL_MACHINE\" + key, "", null) as string ??
            Path.Combine(Environment.SystemDirectory, app)).Trim('"');
        return Path.IsPathFullyQualified(path) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
    }
    internal Window? SwitchFocus(Desk d, Window? exact, bool repeat)
    {
        if (exact != null) return exact;
        if (repeat) return Cycle(d, Focused, 1, true);
        var preferred = Preferred(d);
        if (preferred != null && d.Launch.Contains(preferred.App, StringComparer.OrdinalIgnoreCase)) return preferred;
        foreach (var app in d.Launch)
        {
            var target = Windows.Where(w => w.Desk == d.Key && !w.Scratch && Visible(w) &&
                w.App.Equals(app, StringComparison.OrdinalIgnoreCase)).MaxBy(w => w.Recent);
            if (target != null) return target;
        }
        return preferred;
    }
    void LaunchFor(Desk d)
    {
        if (Testing && TestLauncher == null) return;
        ExpireLaunches();
        foreach (var app in d.Launch)
        {
            if (Windows.Any(w => w.App.Equals(app, StringComparison.OrdinalIgnoreCase))) continue;
            if (Launches.TryGetValue(app, out var old) && old.Key == d.Key &&
                Now() - (old.Until - LaunchTimeout) < LaunchDebounce) continue;
            try
            {
                if (Testing)
                {
                    if (!TestLauncher!(app)) continue;
                }
                else
                {
                    string? path = RegisteredPath(app);
                    if (path == null) { Error = "App is not registered with Windows: " + app; continue; }
                    using var p = Process.Start(new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true });
                    if (p == null) { Error = "Could not launch " + app; continue; }
                }
                Reserve(app, d);
                if (Error.EndsWith(app, StringComparison.OrdinalIgnoreCase) && Error.StartsWith("Could not launch ")) Error = "";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception or System.Security.SecurityException)
            { Error = "Could not launch " + app; }
        }
    }
    void ExpireLaunches()
    {
        long now = Now();
        foreach (var key in Launches.Where(p => p.Value.Until <= now || !Desks.Any(d => d.Key == p.Value.Key)).Select(p => p.Key).ToArray())
            Launches.Remove(key);
    }
    public void Reserve(string app, Desk d)
    {
        var rule = Core.Call<Rule>(new { op = "rule", source = Source, app, title = "" });
        bool tile = rule.Kind == "Tile" || rule.Kind == null && !Config.FloatNew && !BuiltinFloat(app);
        bool keep = Launches.TryGetValue(app, out var old) && old.Key == d.Key && old.Until > Now() && old.Slot != 0;
        uint slot = tile ? (keep ? old!.Slot : S.Next++) : 0;
        Launches[app] = new(d.Key, Now() + LaunchTimeout, slot);
    }
}
