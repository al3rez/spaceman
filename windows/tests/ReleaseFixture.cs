// Compiled exclusively by test-update.ps1, outside the normal agent project.
// Runs the real handoff and helper. The replacement only writes a test marker.
namespace Spaceman;

static class ReleaseFixture
{
    static int Main(string[] args)
    {
        string path = AppContext.BaseDirectory;
        try
        {
            if (args is ["--apply-release", ..])
            {
                int code = ReleaseInstall.Finish(args);
                if (code != 0) File.WriteAllText(Path.Combine(path, "helper-result.txt"), code.ToString());
                return code;
            }
            if (args is ["--check-release", ..]) return ReleaseInstall.Probe(args);
            if (args is ["--background", "--updated", var id])
            {
                ReleaseInstall.CleanupHelper(id);
                SpinWait.SpinUntil(() => !Directory.Exists(Path.Combine(path, ".spaceman-update-" + id)), 8000);
                File.WriteAllText(Path.Combine(path, "launched.txt"), ReleaseBuild.Current!.Version);
                return 0;
            }
            if (args is not ["--exercise", var zip, var version]) return 6;
            var build = ReleaseBuild.Current!;
            var target = new ReleaseTarget("", new FileInfo(zip).Length, ReleasePackage.Digest(zip));
            var profile = new Store(Path.Combine(path, "profile"));
            var manager = new Manager(profile)
            {
                Testing = true, Enumerate = () => [], Foreground = () => 0,
                Displays = () => [new("TEST", new(0,0,1280,720), new(0,0,1280,720))]
            };
            bool exit = false;
            manager.UI = cmd => exit |= cmd == "exit";
            manager.Start(); manager.Tick(true);
            var response = ReleaseInstall.Prepare(new(version, "stable", target, zip), build,
                work => Task.FromResult(work(manager))).GetAwaiter().GetResult();
            return exit && response == "OK" ? 0 : 7;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(path, "fixture-error.txt"), e.ToString());
            return 8;
        }
    }
}
