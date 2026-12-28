using System.Diagnostics;

namespace Spaceman;

static class ReleaseInstall
{
    const string Prefix = ".spaceman-update-", Helper = "Spaceman-Update.exe";
    static string Root => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    static string Ready(string id) => @"Local\Spaceman.Update." + id;
    static Process Launch(string path, params string[] args)
    {
        var options = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetDirectoryName(path)!
        };
        foreach (var arg in args) options.ArgumentList.Add(arg);
        return Process.Start(options) ?? throw new IOException("Failed to start update process.");
    }
    internal static string RestoreAndStart(Manager manager, string channel, Action launch)
    {
        if (manager.Config.Channel != channel || manager.S.SetupPending || manager.Dragging)
            throw new ArgumentException("The workspace or channel changed. Check again.");
        bool wasPaused = manager.S.Paused;
        try
        {
            manager.Pause(false, "restart");
            if (manager.WaitingRecovery || manager.Saved.Count != 0)
                throw new IOException("A window could not be restored.");
            launch();
        }
        catch (Exception e)
        {
            manager.S.Paused = wasPaused;
            manager.RegisterBindings();
            throw new ArgumentException("Update cancelled. " + e.Message);
        }
        manager.Store.Journal(new { kind = "stop" });
        manager.UI?.Invoke("exit");
        return "OK";
    }
    static void Clean(string stage, bool helper)
    {
        try
        {
            ReleasePackage.Regular(stage);
            foreach (var name in ReleasePackage.Files.Append(ReleasePackage.Signature))
                File.Delete(Path.Combine(stage, name));
            if (helper)
            {
                File.Delete(Path.Combine(stage, Helper));
                Directory.Delete(stage, false);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidDataException) { }
    }
    public static async Task<string> Prepare(Candidate item, ReleaseBuild build, Func<Func<Manager, string>, Task<string>> submit)
    {
        var id = Guid.NewGuid().ToString("N");
        var stage = Path.Combine(Root, Prefix + id);
        var helper = Path.Combine(stage, Helper);
        bool started = false;
        ReleasePackage.Regular(Root);
        if (Directory.Exists(stage)) throw new IOException("Update folder in use.");
        Directory.CreateDirectory(stage);
        try
        {
            await Task.Run(() =>
            {
                foreach (var file in ReleasePackage.Files) ReleasePackage.Regular(Path.Combine(Root, file));
                ReleasePackage.Inspect(item, build.Key, stage);
                File.Copy(Environment.ProcessPath!, helper);
                if (ReleasePackage.Digest(helper) != ReleasePackage.Digest(Environment.ProcessPath!))
                    throw new InvalidDataException("Invalid helper copy.");
            });
            return await submit(manager => RestoreAndStart(manager, item.Channel, () =>
            {
                using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, Ready(id));
                using var proceed = new EventWaitHandle(false, EventResetMode.ManualReset, Ready(id) + ".go");
                using var child = Launch(helper, "--apply-release", Environment.ProcessId.ToString(), item.Channel,
                    item.Version, item.Target.Sha256);
                if (!ready.WaitOne(15000) || child.HasExited) throw new IOException("Update handoff failed.");
                proceed.Set();
                started = true;
            }));
        }
        finally { if (!started) Clean(stage, true); }
    }

    // This process runs a copy of the current signed-release build. It accepts
    // no install path, download URL, command line to run, or external trust key.
    public static int Finish(string[] args)
    {
        if (ReleaseBuild.Current is not { } build ||
            args is not ["--apply-release", var pidText, var channel, var version, var sha] ||
            sha.Length != 64 || !sha.All(char.IsAsciiHexDigit) || !int.TryParse(pidText, out int pid)) return 2;
        string stage = Root, leaf = Path.GetFileName(stage);
        if (!leaf.StartsWith(Prefix, StringComparison.Ordinal) || !Guid.TryParseExact(leaf[Prefix.Length..], "N", out var id)) return 2;
        string root = Path.GetDirectoryName(stage)!, agent = Path.Combine(root, ReleasePackage.Agent);
        try
        {
            using var parent = Process.GetProcessById(pid);
            // GetProcessById alone does not hold a handle. Retain it before
            // signalling readiness so ExitCode remains queryable after shutdown.
            _ = parent.SafeHandle;
            if (!string.Equals(parent.MainModule?.FileName, agent, StringComparison.OrdinalIgnoreCase) ||
                ReleasePackage.Digest(Environment.ProcessPath!) != ReleasePackage.Digest(agent)) return 2;
            ReleasePackage.Regular(root);
            ReleasePackage.CheckStaged(stage, build.Key, channel, version);
            var before = ReleasePackage.Files.ToDictionary(name => name, name => ReleasePackage.Digest(Path.Combine(root, name)));
            using var ready = EventWaitHandle.OpenExisting(Ready(id.ToString("N")));
            using var proceed = EventWaitHandle.OpenExisting(Ready(id.ToString("N")) + ".go");
            ready.Set();
            if (!proceed.WaitOne(15000)) return 10;
            if (!parent.WaitForExit(20000)) return 11;
            if (parent.ExitCode != 0) return 12;
            bool Unchanged() => before.All(p => p.Value == ReleasePackage.Digest(Path.Combine(root, p.Key)));
            if (!Unchanged()) return 13;
            try
            {
                ReleasePackage.Replace(root, stage, build.Key, channel, version, () =>
                {
                    using var probe = Launch(agent, "--check-release", channel, version, build.Feed, build.Key);
                    if (!probe.WaitForExit(15000) || probe.ExitCode != 0) throw new IOException("Release check failed.");
                    ReleaseClient.SaveReceipt(agent, sha);
                    Launch(agent, "--background", "--updated", id.ToString("N")).Dispose();
                });
            }
            catch
            {
                if (Unchanged()) Launch(agent, "--background", "--updated", id.ToString("N")).Dispose();
                return 4;
            }
            foreach (string name in ReleasePackage.Files.Append(ReleasePackage.Signature)) File.Delete(Path.Combine(stage, name + ".old"));
            Clean(stage, false);
            return 0;
        }
        catch (Exception error)
        {
            try
            {
                using var file = new StreamWriter(new FileStream(Path.Combine(stage, "update-error.txt"), FileMode.CreateNew));
                file.WriteLine(error.GetType().Name + " " + error.HResult);
            }
            catch { }
            return 5;
        }
    }
    public static int Probe(string[] args)
    {
        try
        {
            if (args is ["--verify-release", var channel, var version, var digest, var length, var path] &&
                ReleaseBuild.Current is { } trusted && long.TryParse(length, out long size))
            {
                ReleasePackage.Inspect(new(version, channel, new("", size, digest), path), trusted.Key);
                return 0;
            }
            return ReleaseBuild.Current is { } b && args.SequenceEqual(new[] { "--check-release", b.Channel, b.Version, b.Feed, b.Key })
                && Core.Parse(Store.Template).Desks.Length > 0 ? 0 : 1;
        }
        catch { return 1; }
    }
    public static void CleanupHelper(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) return;
        string stage = Path.Combine(Root, Prefix + id);
        _ = Task.Run(async () =>
        {
            for (int i = 0; i < 30 && Directory.Exists(stage); i++)
            {
                await Task.Delay(500);
                try
                {
                    ReleasePackage.Regular(stage);
                    File.Delete(Path.Combine(stage, Helper));
                    Directory.Delete(stage, false);
                }
                catch (Exception e) when (e is UnauthorizedAccessException or IOException or InvalidDataException) { }
            }
        });
    }
}
