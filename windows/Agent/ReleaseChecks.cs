using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Spaceman;

static partial class Verification
{
    sealed class TestFeed : HttpMessageHandler
    {
        internal Func<HttpRequestMessage, HttpResponseMessage> Reply = _ => throw new Exception("Unexpected release request.");
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => Task.FromResult(Reply(request));
    }

    static async Task VerifyReleases(Store store, Display display, Action<bool, string> check)
    {
        string root = Path.Combine(store.Root, "release-fixture");
        var profile = new Store(Path.Combine(root, "state"));
        using var rsa = RSA.Create(3072);
        string key = Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo());
        const string feed = "https://updates.invalid/release/spaceman/", version = "next";
        var build = new ReleaseBuild("current", "stable", feed, key);
        var files = ReleasePackage.Files.ToDictionary(n => n, n => Encoding.ASCII.GetBytes("fixture-" + n));
        byte[] statement = ReleasePackage.Statement("stable", version, n => Convert.ToHexStringLower(SHA256.HashData(files[n])));
        byte[] signature = rsa.SignData(statement, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
        byte[] Package(string? extra = null, bool bad = false)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Add(string name, byte[] contents)
                {
                    using var stream = zip.CreateEntry(ReleasePackage.Prefix + name).Open();
                    stream.Write(contents);
                }
                foreach (var (name, data) in files) Add(name, bad && name == "spaceman.dll" ? [1, 2, 3] : data);
                Add(ReleasePackage.Signature, signature);
                if (extra != null) Add(extra, [4]);
            }
            return bytes.ToArray();
        }
        var body = Package();
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));
        var manifest = Core.Encode(new
        {
            schema = 1,
            app = "spaceman",
            artifact = "desktop",
            channel = "stable",
            sequence = 1,
            published_at = "today",
            release = new
            {
                version,
                rollout_percent = 100,
                distributions = Array.Empty<string>(),
                targets = new Dictionary<string, object> { ["windows-x64"] = new { url = "../files/build.zip", sha256 = sha, size = body.Length } }
            }
        });
        var cold = new Store(Path.Combine(root, "check-only"));
        int requests = 0;
        var isolated = new TestFeed
        {
            Reply = req =>
            {
                Interlocked.Increment(ref requests);
                return req.RequestUri!.AbsoluteUri == feed + "desktop/stable.json" ?
                    new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) } :
                    new HttpResponseMessage(HttpStatusCode.BadRequest);
            }
        };
        using (var query = new Updates(cold, build, isolated))
        {
            var desk = new Desk("1", "1", 0, []);
            var view = new View(desk, [desk], ["1"], [display], [], false, "",
                Core.Parse(Store.Template) with { Channel = "stable" }, null, 0, null);
            query.Request(view);
            await query.InFlight;
            var result = Core.Read<System.Text.Json.JsonElement>(query.Request(view, statusOnly: true));
            check(requests == 1 && result.GetProperty("status").GetString() == "stable · next available" &&
                result.GetProperty("action").GetString() == "Download stable" && !result.GetProperty("working").GetBoolean(),
                "a publisher CLI check reads the manifest once and leaves a download available for explicit selection");
            query.Request(view);
            await query.InFlight;
            check(requests == 2 && query.Action == "Download stable" &&
                !Directory.EnumerateFiles(cold.Root, "*.zip", SearchOption.AllDirectories).Any(),
                "repeating the update inquiry cannot download, install or restart");
        }
        var fake = new TestFeed();
        using var client = new ReleaseClient(build, profile.Root, fake);
        fake.Reply = req =>
        {
            check(req.RequestUri!.AbsoluteUri == feed + "desktop/stable.json" && req.Headers.IfNoneMatch.Count == 0,
                "a release build requests only its configured manifest with no rollout identifier");
            var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(manifest) };
            reply.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return reply;
        };
        var plan = await client.Check("stable", default);
        check(plan is { Action: "install", Reason: "update", Version: version } && plan.Target?.Sha256 == sha,
            "the shared release protocol selects the Windows package from the current channel");
        fake.Reply = req => new HttpResponseMessage(req.Headers.IfNoneMatch.Single().Tag == "\"v1\"" ?
            HttpStatusCode.NotModified : HttpStatusCode.BadRequest);
        check(plan == await client.Check("stable", default), "ETag revalidation reuses the same manifest");
        fake.Reply = req =>
        {
            check(req.Headers.IfNoneMatch.Count == 0, "changing update channels does not reuse the other channels ETag");
            return new HttpResponseMessage(HttpStatusCode.Redirect);
        };
        try { await client.Check("dev", default); throw new Exception("Followed redirect"); }
        catch (HttpRequestException) { check(true, "a redirected manifest is rejected"); }
        string cache = Path.Combine(profile.Root, "updates", sha + ".partial");
        File.WriteAllBytes(cache, body[..15]);
        fake.Reply = req => new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(body[16..]) };
        try { await client.Download("stable", plan, default); throw new Exception("Invalid range accepted"); }
        catch (HttpRequestException) { check(new FileInfo(cache).Length == 15, "a bad range response leaves the partial download intact"); }
        fake.Reply = req =>
        {
            check(req.RequestUri!.AbsoluteUri == feed + "files/build.zip" && req.Headers.Range?.Ranges.Single().From == 15,
                "a resumed download starts at the first missing byte");
            var content = new ByteArrayContent(body[15..]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(15, body.Length - 1, body.Length);
            return new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = content };
        };
        var candidate = await client.Download("stable", plan, default);
        check(File.ReadAllBytes(candidate.Archive).SequenceEqual(body) && candidate.Archive.EndsWith(".zip") && !File.Exists(cache),
            "the completed archive matches its checksum and ephemeral publisher signature");
        fake.Reply = _ => throw new Exception("A verified release should be reused");
        check(candidate == await client.Download("stable", plan, default), "the next check revalidates the cached ZIP without downloading it again");
        void Reject(Candidate invalid, string message)
        {
            try { ReleasePackage.Inspect(invalid, key); throw new Exception("Bad package accepted"); }
            catch (InvalidDataException) { check(true, message); }
        }
        void RejectZip(byte[] bytes, string label)
        {
            var zip = Path.Combine(root, "rejected.zip"); File.WriteAllBytes(zip, bytes);
            Reject(candidate with { Archive = zip, Target = candidate.Target with { Size = bytes.Length, Sha256 = ReleasePackage.Digest(zip) } }, label);
        }
        RejectZip(Package(bad: true), "altered DLL fails signature verification even with a matching archive checksum");
        RejectZip(Package("../outside"), "a traversal entry fails the exact archive inventory");
        RejectZip(Package("spaceman.exe"), "a duplicate executable fails the archive inventory");
        Reject(candidate with { Channel = "dev" }, "a valid signature cannot be relabeled for another channel");
        Reject(candidate with { Version = "other" }, "a valid signature cannot be relabeled for a different build");
        Reject(candidate with { Target = candidate.Target with { Size = 123 } }, "mismatched release size is rejected");
        Reject(candidate with { Target = candidate.Target with { Sha256 = new string('0', 64) } }, "mismatched release checksum is rejected");

        string install = Directory.CreateDirectory(Path.Combine(root, "installed")).FullName;
        string Live(string name) => Path.Combine(install, name);
        foreach (var name in ReleasePackage.Files) File.WriteAllText(Live(name), "old " + name);
        string Stage()
        {
            var path = Directory.CreateDirectory(Path.Combine(install, Guid.NewGuid().ToString("N"))).FullName;
            ReleasePackage.Inspect(candidate, key, path);
            return path;
        }
        bool Original() => ReleasePackage.Files.All(n => File.ReadAllText(Live(n)) == "old " + n);
        var stage = Stage();
        File.AppendAllText(Path.Combine(stage, "windows.md"), "changed");
        try { ReleasePackage.Replace(install, stage, key, "stable", version, () => { }); throw new Exception("Tampering accepted"); }
        catch (InvalidDataException) { check(Original(), "post-download edits are rechecked before any replacement"); }
        using (var locked = File.Open(Live("spaceman.dll"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            try { ReleasePackage.Replace(install, Stage(), key, "stable", version, () => { }); throw new Exception("Lock ignored"); }
            catch (IOException) { check(Original(), "a locked DLL rolls back the previously replaced CLI and documents"); }
        }
        try { ReleasePackage.Replace(install, Stage(), key, "stable", version, () => throw new IOException()); }
        catch (IOException) { check(Original(), "a failed startup check restores all five prior files"); }
        Task unlock = Task.CompletedTask;
        var refused = new IOException("Private startup check declined");
        string contended = Stage();
        try
        {
            ReleasePackage.Replace(install, contended, key, "stable", version, () =>
            {
                var held = File.OpenRead(Live("spaceman.exe"));
                unlock = Task.Run(async () => { using (held) await Task.Delay(180); });
                throw refused;
            });
        }
        catch (IOException error) when (ReferenceEquals(error, refused))
        {
            await unlock;
            check(Original() && !Directory.EnumerateFiles(contended, "*.old").Any(),
                "a transient reader during rollback delays one executable without losing any of the five prior files");
        }
        var blocked = Stage();
        FileStream? reader = null;
        try
        {
            ReleasePackage.Replace(install, blocked, key, "stable", version, () =>
            {
                reader = File.OpenRead(Live("spaceman.exe"));
                throw refused;
            });
        }
        catch (IOException error) when (error.InnerException is AggregateException aggregate && aggregate.InnerExceptions.Contains(refused))
        {
            check(ReleasePackage.Files.Where(n => n != "spaceman.exe").All(n => File.ReadAllText(Live(n)) == "old " + n)
                && File.ReadAllText(Path.Combine(blocked, "spaceman.exe.old")) == "old spaceman.exe"
                && Directory.EnumerateFiles(blocked, "*.old").Count() == 1,
                "a persistently locked executable keeps its backup while all other installed files roll back");
        }
        finally { reader?.Dispose(); }
        ReleasePackage.RollBack(install, blocked, ["spaceman.exe"], refused);
        check(Original(), "the retained backup recovers the remaining executable once the reader releases it");
        bool launched = false;
        ReleasePackage.Replace(install, Stage(), key, "stable", version, () => launched = true);
        check(launched && files.All(f => File.ReadAllBytes(Live(f.Key)).SequenceEqual(f.Value)), "the verified set reaches disk before the restart callback");
        ReleaseClient.SaveReceipt(Live(ReleasePackage.Agent), sha);
        check(ReleaseClient.ReadReceipt(Live(ReleasePackage.Agent)) == sha, "a receipt identifies the installed archive by checksum");
        File.AppendAllText(Live(ReleasePackage.Agent), "other");
        check(ReleaseClient.ReadReceipt(Live(ReleasePackage.Agent)) == null, "replacing the agent invalidates its earlier receipt");

        var manager = new Manager(profile) { Testing = true, Enumerate = () => [], Displays = () => [display], Foreground = () => 0 };
        Store.Atomic(profile.Recovery, "[]");
        bool exit = false; manager.UI = e => exit |= e == "exit"; launched = false;
        using (var locked = new FileStream(profile.Recovery, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            manager.Start();
            try { ReleaseInstall.RestoreAndStart(manager, "stable", () => launched = true); throw new Exception("Updater ignored recovery"); }
            catch (ArgumentException) { check(!exit && !launched && manager.WaitingRecovery, "unreadable recovery data prevents both update handoff and exit"); }
        }
        manager.Command(["resume"]);
        try { ReleaseInstall.RestoreAndStart(manager, "stable", () => throw new IOException("helper unavailable")); }
        catch (ArgumentException) { check(!exit && !manager.S.Paused, "a failed helper launch keeps the existing agent running"); }
        ReleaseInstall.RestoreAndStart(manager, "stable", () => launched = manager.S.Paused && !manager.WaitingRecovery && manager.Saved.Count == 0);
        check(exit && launched, "a release handoff requests exit only after all recovery entries clear");
        if (ReleaseBuild.Current == null)
        {
            using var updates = new Updates(profile, _ => throw new Exception("Unexpected install"));
            updates.Check(true);
            check(!updates.Available && !updates.Enabled && ReleaseInstall.Finish([]) != 0,
                "an unstamped local build cannot poll or run the release installer");
        }
    }
}
