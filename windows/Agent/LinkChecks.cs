using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace Spaceman;

static partial class Verification
{
    static void VerifyLinks(string root, View sample, Action<bool, string> check)
    {
        const string route = "spaceman://features/workspace-hud";
        string Cold(params string[] a) => LinkActivation.Canonical(a);
        check(Cold("--open-url", "SpAcEmAn://FEATURES/workspace-hud?ignored#fragment") == route &&
            Cold(route) == route, "shell and direct URLs normalize to the same Settings request and omit query and fragment");
        string[][] invalid = [
            ["--open-url"], ["--open-url", "general"], ["--open-url", "https://example.invalid"],
            ["--open-url", route, "--recover"], [route, "--remove-startup"], ["--open-url", "spaceman://labs/%61ctivity"],
            ["--open-url", "spaceman://settings/../labs"], ["--open-url", "spaceman://settings/general\n"],
            ["--open-url", "spaceman://labs/" + new string('x', 2050)]
        ];
        foreach (var args in invalid)
        {
            if (!LinkActivation.IsLink(args)) throw new Exception("Link reached the startup argument path");
            try { Cold(args); throw new Exception("Malformed link accepted"); }
            catch (ArgumentException) { }
        }
        check(true, "the URL entry point rejects malformed links and extra startup, recovery or removal arguments");

        var fresh = new Store(Path.Combine(root, "cold-links"), settingsOnly: true);
        using (var page = LinkActivation.Offline(fresh))
        {
            page.Open(Cold(route));
            check(page.Visible && page.Page == "General" && page.Highlighted != null &&
                Descendants(page.Highlighted).Any(c => c.Text == "Workspace HUD"),
                "a cold settings-only window highlights the HUD without starting the worker");
            page.Open("spaceman://settings/activity");
            check(page.Page == "General", "an Activity link falls back to General while the Lab is disabled");
            page.Open("spaceman://features/single-window-height");
            page.Open("spaceman://labs/alt-tab");
            check(page.Highlighted != null && Descendants(page.Highlighted).Any(c => c.Text == "Replace Windows Alt + Tab") &&
                !Directory.Exists(fresh.Root), "opening links on a fresh profile creates no config, session, journal or recovery file");
        }
        Store.Atomic(fresh.Config, Store.Template + "\n# Concurrent creation");
        try { fresh.BeginEdit(); throw new Exception("Overwrite accepted"); }
        catch (IOException) { check(File.ReadAllText(fresh.Config).EndsWith("# Concurrent creation"), "a late profile creation wins over a stale settings-only draft"); }

        var profile = new Store(Path.Combine(root, "warm-links"));
        string source = Store.Template.Replace("activity = false", "activity = true");
        Store.Atomic(profile.Config, source);
        var config = Core.Parse(source);
        var view = sample with { Config = config };
        int posts = 0;
        SettingsWindow Create() => new(profile, view, _ => posts++);
        var pages = new List<SettingsWindow>();
        using var window = SettingsWindow.ForLink(pages, Create);
        var manager = new Manager(profile)
        {
            Testing = true,
            UI = name =>
        {
            if (!name.StartsWith("settings ")) throw new Exception("Link issued an action");
            window.Open(name[9..]);
        }
        };
        void Visit(string target, string pane)
        {
            manager.Command(["open", target]);
            if (window.Page != pane || window.Highlighted == null || !window.Highlighted.Visible)
                throw new Exception("Missing Settings target for " + target);
        }
        foreach (var (pane, slugs) in new (string, string[])[]
        {
            ("General", ["hud", "workspace-hud", "menu-bar-icon", "mouse-follows-focus", "tiling", "automatic-tiling",
                "pause-on-builtin-display", "updates", "update-channel", "login", "launch-at-login", "setup", "setup-tour", "onboarding"]),
            ("Layout", ["layout", "gaps", "max-width", "single-window-height"]),
            ("Workspaces", ["monitors", "displays"]),
            ("Rules", ["app-rules"]),
            ("Shortcuts", ["hotkeys", "keybindings"]),
            ("Activity", ["journal", "doctor"]),
            ("Config", ["config"])
        }) foreach (var slug in slugs) Visit("features/" + slug, pane);
        check(true, "every supported feature row resolves through the agent and selects a visible Settings control");
        foreach (var key in config.Labs.Keys) Visit("labs/" + key.Replace('_', '-'), "Labs");
        Visit("spaceman://labs/scrolling-strip", "Labs");
        check(Descendants(window.Highlighted!).Any(c => c.Text.StartsWith("Swipe scrub")), "all Windows Labs and the legacy swipe alias resolve without toggling them");
        VerifyLinkPipe(manager, check);
        Visit("spaceman://settings/general/hud", "General");
        window.Recolor(true); window.PerformLayout(); window.Update();
        using (var image = new Bitmap(window.Width, window.Height))
        {
            window.DrawToBitmap(image, new Rectangle(Point.Empty, window.Size));
            using var content = image.Clone(new Rectangle(window.PointToScreen(Point.Empty) - new Size(window.Location), window.ClientSize), image.PixelFormat);
            content.Save(Path.Combine(root, "link-hud.png"));
        }
        manager.Command(["open", "spaceman://features/config"]);
        var editor = Descendants(window).OfType<TextBox>().Single(t => t.Multiline);
        editor.AppendText("\r\n# Pending"); editor.Modified = true;
        using var second = SettingsWindow.ForLink(pages, Create);
        second.Open(Cold(route));
        check(second != window && editor.Text.EndsWith("# Pending") && SettingsWindow.ForLink(pages, Create) == second,
            "a linked setting reuses a clean page and preserves an existing unsaved configuration draft");
        check(posts == 0 && File.ReadAllText(profile.Config) == source && !File.Exists(profile.Session) &&
            !File.Exists(profile.Recovery), "opening all link targets dispatches no tiling action and changes no profile settings");
        VerifyRegistration(check);
    }

    static void VerifyLinkPipe(Manager manager, Action<bool, string> check)
    {
        string endpoint = "Spaceman.Links." + Guid.NewGuid().ToString("N");
        string name = @"Local\" + endpoint;
        string url = LinkActivation.Canonical(["--open-url", "spaceman://settings/layout/gaps?ignored"]);
        check(!LinkActivation.Forward(url, name, endpoint), "an absent agent selects the settings-only launch path");
        using var instance = new Mutex(true, name);
        void Receive(bool respond)
        {
            using var server = new NamedPipeServerStream(endpoint, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            using var deadline = new CancellationTokenSource(3500);
            var task = Task.Run(() => LinkActivation.Forward(url, name, endpoint, respond ? 2500 : 180));
            server.WaitForConnectionAsync(deadline.Token).GetAwaiter().GetResult();
            using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
            var command = Core.Read<string[]>(reader.ReadLineAsync(deadline.Token).AsTask().GetAwaiter().GetResult()!);
            if (command is not ["open", "spaceman://settings/layout/gaps"]) throw new Exception("Unexpected Settings request");
            if (respond)
            {
                server.Write(Encoding.UTF8.GetBytes(manager.Command(command)));
                check(task.GetAwaiter().GetResult(), "a running agent receives exactly one canonical open command over a current-user pipe");
                return;
            }
            try { task.GetAwaiter().GetResult(); throw new Exception("Unexpected link acknowledgement"); }
            catch (OperationCanceledException)
            {
                check(true, "an unresponsive agent times out without a duplicate request or an additional agent");
            }
        }
        Receive(true); Receive(false);
    }

    static void VerifyRegistration(Action<bool, string> check)
    {
        // Volatile test keys outside Software\Classes are never shell associations.
        string path = @"Software\SpacemanLinkFixture-" + Guid.NewGuid().ToString("N");
        const string exe = @"C:\Spaceman Test\Spaceman-Agent.exe";
        var parent = Registry.CurrentUser;
        try
        {
            using var root = parent.CreateSubKey(path, true, RegistryOptions.Volatile);
            var owner = new LinkRegistration(root, exe, false);
            var other = new LinkRegistration(root, @"C:\Other\Spaceman-Agent.exe", false);
            check(owner.Apply(null) == LinkRegistration.State.Free && owner.Apply(true) == LinkRegistration.State.Ours &&
                owner.Apply(true) == LinkRegistration.State.Ours, "per-user link registration is opt-in and repeatable in a private volatile registry fixture");
            using (var cmd = root.OpenSubKey(@"spaceman\shell\open\command"))
                check(cmd?.GetValue("") as string == "\"" + exe + "\" --open-url \"%1\"", "registration quotes both the executable path and the single URL argument");
            check(other.Apply(true) == LinkRegistration.State.Taken && other.Apply(false) == LinkRegistration.State.Taken &&
                owner.Apply(null) == LinkRegistration.State.Ours, "another installation cannot take over or remove the handler");
            using (var key = root.OpenSubKey("spaceman", true)) key!.SetValue("Other", "unrelated");
            check(owner.Apply(false) == LinkRegistration.State.Taken, "removal preserves a registration extended by another program");
            using (var key = root.OpenSubKey("spaceman", true)) key!.DeleteValue("Other");
            check(owner.Apply(false) == LinkRegistration.State.Free && owner.Apply(false) == LinkRegistration.State.Free &&
                root.SubKeyCount == 0, "unregistering removes only this installation's association");
        }
        finally { parent.DeleteSubKeyTree(path, false); }
    }
}
