using System.Diagnostics;

namespace Spaceman;

static class LinkActivation
{
    internal static bool IsLink(string[] args) => args.Length > 0 &&
        (args[0] == "--open-url" || args[0].StartsWith("spaceman:", StringComparison.OrdinalIgnoreCase) ||
         args[0].Contains("://", StringComparison.Ordinal));

    internal static string Canonical(string[] args)
    {
        string url = args switch
        {
            ["--open-url", var value] => value,
            [var value] => value,
            _ => throw new ArgumentException("Expected a single Settings link")
        };
        // Unlike ctl open, incoming shell arguments must be full URLs.
        return Core.Call<string>(new { op = "url", source = url });
    }

    internal static bool Forward(string url, string? instanceName = null, string? endpoint = null, int timeoutMs = 4000)
    {
        if (!Mutex.TryOpenExisting(instanceName ?? Program.Instance, out var instance)) return false;
        using (instance) Host.Request(["open", url], endpoint, timeoutMs);
        return true;
    }

    internal static int Run(string[] args)
    {
        try
        {
            var url = Canonical(args);
            if (Forward(url)) return 0;
            ApplicationConfiguration.Initialize();
            var store = new Store(settingsOnly: true);
            using var window = Offline(store);
            window.Open(url);
            Application.Run(window);
            return 0;
        }
        catch (Exception) { return 2; } // Never log a raw shell argument.
    }

    // A cold link is a Settings window only. Building the display map needs
    // no recovery, hotkeys, journal entries, tiling, agent mutex or config write.
    internal static SettingsWindow Offline(Store store)
    {
        var model = new Manager(store);
        if (store.ReadConfig() is string source)
        {
            try { model.Config = Core.Parse(source); }
            catch (ArgumentException) { }
        }
        model.Map(model.Displays());
        var view = new View(model.Current, model.Desks.ToArray(), model.Desks.Where(model.Visible).Select(d => d.Key).ToArray(),
            model.Screens, [], true, "", model.Config, null, 0, null);
        return new SettingsWindow(store, view, _ => { }, offline: true);
    }
}

sealed partial class SettingsWindow
{
    readonly bool offline;
    internal static SettingsWindow ForLink(List<SettingsWindow> windows, Func<SettingsWindow> create)
    {
        // A link must never replace an in-progress Config, rule, or shortcut draft.
        if (windows.LastOrDefault(s => !s.IsDisposed && !s.HasDraft) is { } free) return free;
        var next = create();
        windows.Add(next);
        next.FormClosed += (_, _) => windows.Remove(next);
        return next;
    }
    void StartAgent()
    {
        try
        {
            using var app = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false });
            if (app != null) Close();
        }
        catch (Exception) { MessageBox.Show(this, "Could not start the agent.", "Spaceman"); }
    }

    void LinkOption()
    {
        var box = new CheckBox { Width = 180, Height = 31, AutoCheck = false };
        void RefreshOption(bool? enable = null)
        {
            try
            {
                var state = LinkRegistration.Current(enable);
                box.Enabled = state != LinkRegistration.State.Taken;
                box.Checked = state == LinkRegistration.State.Ours;
                box.Text = !box.Enabled ? "Already associated" : box.Checked ? "On" : "Off";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                box.Text = "Unavailable"; box.Enabled = false;
            }
        }
        RefreshOption();
        box.Click += (_, _) => RefreshOption(!box.Checked);
        Row("Open spaceman:// links", box, "links");
    }
}
