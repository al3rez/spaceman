using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Spaceman;

record ReleaseBuild(string Version, string Channel, string Feed, string Key)
{
    public static ReleaseBuild? Current { get; } = Read();
    public static bool ValidName(string s) => Regex.IsMatch(s, @"\A[A-Za-z0-9_+-][A-Za-z0-9_.+-]{0,127}\z");
    static ReleaseBuild? Read()
    {
        var metadata = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .Where(a => a.Key.StartsWith("Spaceman.Release.")).ToDictionary(a => a.Key, a => a.Value ?? "");
        string Get(string field) => metadata.GetValueOrDefault("Spaceman.Release." + field, "");
        string version = Get("Version"), channel = Get("Channel"), feed = Get("Feed"), key = Get("Key");
        if (!ValidName(version) || channel is not ("stable" or "dev") || !feed.EndsWith("/release/spaceman/", StringComparison.Ordinal) ||
            !Uri.TryCreate(feed, UriKind.Absolute, out var url) || url.Scheme != "https" || url.UserInfo + url.Query + url.Fragment != "" ||
            !url.IsDefaultPort || url.AbsoluteUri != feed || !Regex.IsMatch(feed, @"\Ahttps://[a-z0-9.-]+/release/spaceman/\z")) return null;
        try
        {
            using var rsa = Publisher(key);
            return new(version, channel, feed, key);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or InvalidDataException) { return null; }
    }
    public static RSA Publisher(string key)
    {
        var rsa = RSA.Create();
        try
        {
            var bytes = Convert.FromBase64String(key);
            rsa.ImportSubjectPublicKeyInfo(bytes, out int used);
            if (used != bytes.Length || rsa.KeySize < 3072) throw new InvalidDataException("Invalid release key.");
            return rsa;
        }
        catch { rsa.Dispose(); throw; }
    }
}

record ReleaseTarget(string Url, long Size, string Sha256);
record ReleasePlan(string Action, string Reason, string? Version, ReleaseTarget? Target);
record Candidate(string Version, string Channel, ReleaseTarget Target, string Archive);

static class ReleasePackage
{
    internal const string Agent = "Spaceman-Agent.exe", Signature = "release.sig", Prefix = "Spaceman-Windows-x64/";
    internal static readonly string[] Files = ["LICENSE", "windows.md", "spaceman.exe", "spaceman.dll", Agent];
    internal static string Digest(Stream stream) => Convert.ToHexStringLower(SHA256.HashData(stream));
    internal static string Digest(string file) { using var stream = File.OpenRead(file); return Digest(stream); }
    internal static void Regular(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Update paths cannot be links.");
    }
    internal static byte[] Statement(string channel, string version, Func<string, string> digest)
    {
        if (channel is not ("stable" or "dev") || !ReleaseBuild.ValidName(version)) throw new InvalidDataException("Invalid release identity.");
        var canonical = $"spaceman/desktop/windows-x64\n{channel}\n{version}\n" +
            string.Concat(Files.Select(name => name + " " + digest(name) + "\n"));
        return Encoding.UTF8.GetBytes(canonical);
    }
    static void Verify(string key, byte[] data, byte[] signature)
    {
        using var rsa = ReleaseBuild.Publisher(key);
        if (!rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss))
            throw new InvalidDataException("The release signature does not match this publisher.");
    }
    // A single open archive handle covers the digest, exact inventory and signature.
    // Never use an entry name as a filesystem path.
    internal static void Inspect(Candidate item, string key, string? destination = null)
    {
        using var raw = File.OpenRead(item.Archive);
        if (raw.Length != item.Target.Size || raw.Length > 256L << 20 || Digest(raw) != item.Target.Sha256)
            throw new InvalidDataException("Wrong package length or checksum.");
        raw.Position = 0;
        using var zip = new ZipArchive(raw, ZipArchiveMode.Read);
        if (zip.Entries.Count != Files.Length + 1) throw new InvalidDataException("Unexpected package contents.");
        byte[] Read(string name, int limit)
        {
            var entry = zip.GetEntry(Prefix + name) ?? throw new InvalidDataException("Missing release file.");
            if (entry.Length is <= 0 || entry.Length > limit || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("Invalid release file.");
            var bytes = new byte[(int)entry.Length];
            using var data = entry.Open();
            data.ReadExactly(bytes);
            if (data.ReadByte() != -1) throw new InvalidDataException("Oversized release file.");
            return bytes;
        }
        byte[] signature = Read(Signature, 4096);
        var hashes = new Dictionary<string, string>();
        foreach (string name in Files)
        {
            byte[] bytes = Read(name, name == Agent ? 192 << 20 : name is "LICENSE" or "windows.md" ? 2 << 20 : 48 << 20);
            hashes.Add(name, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        Verify(key, Statement(item.Channel, item.Version, name => hashes[name]), signature);
        if (destination == null) return;
        Regular(destination);
        foreach (string name in Files.Append(Signature))
        {
            using var write = new FileStream(Path.Combine(destination, name), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var input = zip.GetEntry(Prefix + name)!.Open();
            input.CopyTo(write);
            write.Flush(true);
        }
    }

    internal static void CheckStaged(string stage, string key, string channel, string version)
    {
        Regular(stage);
        var sig = Path.Combine(stage, Signature);
        Regular(sig);
        if (new FileInfo(sig).Length > 4096) throw new InvalidDataException("Invalid release signature.");
        Verify(key, Statement(channel, version, name =>
        {
            string file = Path.Combine(stage, name);
            Regular(file);
            return Digest(file);
        }), File.ReadAllBytes(sig));
    }

    // Agent last. Keep backups until every file has been replaced and checked.
    internal static void Replace(string root, string stage, string key, string channel, string version, Action start)
    {
        Regular(root);
        CheckStaged(stage, key, channel, version);
        foreach (var name in Files) Regular(Path.Combine(root, name));
        var changed = new Stack<string>();
        try
        {
            foreach (var name in Files)
            {
                var previous = Path.Combine(stage, name + ".old");
                if (File.Exists(previous)) throw new IOException("An earlier backup exists.");
                File.Replace(Path.Combine(stage, name), Path.Combine(root, name), previous);
                changed.Push(name);
            }
            Verify(key, Statement(channel, version, name => Digest(Path.Combine(root, name))),
                File.ReadAllBytes(Path.Combine(stage, Signature)));
            // Initial extraction of a release ZIP also leaves its detached signature.
            if (File.Exists(Path.Combine(root, Signature)))
            {
                Regular(Path.Combine(root, Signature));
                File.Replace(Path.Combine(stage, Signature), Path.Combine(root, Signature), Path.Combine(stage, Signature + ".old"));
                changed.Push(Signature);
            }
            start();
        }
        catch (Exception failure)
        {
            RollBack(root, stage, changed, failure);
            throw;
        }
    }
    internal static void RollBack(string root, string stage, IEnumerable<string> changed, Exception failure)
    {
        // A scanner or a probe can still be reading a new executable.
        // Restore every other file first, then retry only the blocked
        // replacements. Never remove a backup that has not been restored.
        var pending = changed.ToList();
        var errors = new Dictionary<string, Exception>();
        for (int pass = 0; pending.Count > 0; pass++)
        {
            if (pass > 0) Thread.Sleep(Math.Min(160, 10 << Math.Min(pass - 1, 4)));
            foreach (var name in pending.ToArray())
            {
                string backup = Path.Combine(stage, name + ".old"), installed = Path.Combine(root, name);
                try
                {
                    Regular(backup);
                    Regular(installed);
                    File.Replace(backup, installed, null);
                    pending.Remove(name);
                    errors.Remove(name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    errors[name] = ex;
                }
            }
            if (pass >= 16 && pending.Count > 0)
                throw new IOException("Update rollback incomplete. Backups retained for " + string.Join(", ", pending),
                    new AggregateException(errors.Values.Prepend(failure)));
        }
    }
}
