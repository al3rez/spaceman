namespace Spaceman;

// Only stamped publisher builds create the HTTP client. Keep the public
// source build offline, including when config.toml selects a channel.
sealed class Updates : IDisposable
{
    readonly ReleaseBuild? build;
    internal Task InFlight { get; private set; } = Task.CompletedTask;
    readonly ReleaseClient? client;
    readonly Func<Func<Manager, string>, Task<string>> submit;
    readonly CancellationTokenSource stop = new();
    long due = Environment.TickCount64 + 10000;
    string channel = "";
    bool working, manualInstall;
    Candidate? staged;
    ReleasePlan? offer;
    public string Status { get; private set; } = "Source build · manual updates";
    public string Action => working ? "Working…" : staged != null ? manualInstall ? "Show signed ZIP" : "Install and restart" :
        offer != null ? "Download " + channel : "Check for updates";
    public bool Available => build != null;
    public bool Enabled => Available && !working && !stop.IsCancellationRequested;
    public Updates(Store profile, Func<Func<Manager, string>, Task<string>> submit)
    {
        build = ReleaseBuild.Current;
        this.submit = submit;
        if (build == null) return;
        client = new(build, profile.Root);
        Status = "Windows " + build.Version;
    }
    internal Updates(Store profile, ReleaseBuild fixture, System.Net.Http.HttpMessageHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        build = fixture;
        submit = _ => throw new InvalidOperationException("Cannot install from a test feed");
        client = new(fixture, profile.Root, handler);
        Status = "Windows " + fixture.Version;
    }
    public void Tick(View v)
    {
        if (!Available) return;
        SelectChannel(v);
        if (Enabled && !v.SetupPending && Environment.TickCount64 >= due) Check(false);
    }
    void SelectChannel(View v)
    {
        if (channel != v.Config.Channel)
        {
            if (channel.Length > 0) due = 0;
            channel = v.Config.Channel; staged = null; offer = null; manualInstall = false;
            Status = $"Windows {build!.Version} · {channel}";
        }
    }

    // A CLI inquiry must never behave like a second click on Download or
    // Install. Return immediately so the pipe remains free for recovery.
    internal string Request(View? view, bool statusOnly = false)
    {
        if (!statusOnly && Available && view != null)
        {
            SelectChannel(view);
            if (Enabled && staged == null) Check(false, queryOnly: true);
        }
        return Core.Encode(new
        {
            available = Available,
            channel = view?.Config.Channel,
            working,
            status = Available && view == null ? "Agent starting" : Status,
            action = Available ? Action : null
        });
    }
    public void Check(bool manual, bool queryOnly = false)
    {
        if (Enabled && channel != "") InFlight = Run(manual, queryOnly);
    }
    async Task Run(bool manual, bool queryOnly)
    {
        if (client == null || build == null) return;
        string selected = channel;
        working = true;
        var token = stop.Token;
        try
        {
            if (!queryOnly && manual && staged != null)
            {
                var item = staged;
                if (manualInstall)
                {
                    await Task.Run(() => ReleasePackage.Inspect(item, build.Key), token);
                    if (selected != channel || token.IsCancellationRequested) return;
                    using var explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                    { UseShellExecute = false, Arguments = $"/select,\"{item.Archive}\"" });
                    return;
                }
                if (MessageBox.Show($"Install {item.Version} from {item.Channel}? Spaceman will restore your windows, update and restart.",
                    "Spaceman", MessageBoxButtons.OKCancel, MessageBoxIcon.Information, MessageBoxDefaultButton.Button2) != DialogResult.OK ||
                    token.IsCancellationRequested || selected != channel || staged != item) return;
                Status = "Restoring windows…";
                var answer = await ReleaseInstall.Prepare(item, build, submit);
                if (answer != "OK") Status = "Install cancelled. Check recovery and retry.";
                return;
            }
            var previous = offer;
            Status = "Checking for updates…";
            var plan = await Task.Run(() => client.Check(selected, token), token);
            if (token.IsCancellationRequested || channel != selected) return;
            offer = null;
            if (plan.Action != "install")
            {
                staged = null;
                Status = plan.Reason switch
                {
                    "no_target" => "No Windows x64 release on this channel.",
                    "rollout_deferred" => "Waiting for this release to reach your installation.",
                    _ => "Up to date · " + build.Version
                };
                return;
            }
            if (staged?.Target != plan.Target || staged?.Version != plan.Version) { staged = null; manualInstall = false; }
            if (queryOnly || staged == null && plan.Reason == "switch" && (!manual || previous != plan))
            {
                offer = plan;
                Status = plan.Reason == "switch" ? $"Switch to {selected} · {plan.Version}" : $"{selected} · {plan.Version} available";
                return;
            }
            Status = "Verifying " + plan.Version + "…";
            var result = await Task.Run(() => client.Download(selected, plan, token), token);
            if (token.IsCancellationRequested || channel != selected) return;
            staged = result;
            Status = $"{selected} · {result.Version} ready";
        }
        catch (UnauthorizedAccessException) when (manual && staged != null && !token.IsCancellationRequested)
        {
            manualInstall = true;
            Status = "Read-only folder · install the ZIP manually";
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            if (e is InvalidDataException or System.Security.Cryptography.CryptographicException or FileNotFoundException)
                staged = null;
            Status = e is InvalidDataException or System.Security.Cryptography.CryptographicException ?
                "Update verification failed. Check again." : "Update unavailable. Check access and retry.";
        }
        catch (Exception) when (token.IsCancellationRequested) { }
        finally
        {
            working = false;
            if (!queryOnly) due = selected == channel ? Environment.TickCount64 + (selected == "dev" ? 900000 : 3600000) : 0;
        }
    }
    public void Dispose() { stop.Cancel(); client?.Dispose(); stop.Dispose(); }
}
