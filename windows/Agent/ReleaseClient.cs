using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace Spaceman;

sealed class ReleaseClient : IDisposable
{
    readonly HttpClient client;
    readonly ReleaseBuild build;
    readonly string cache;
    readonly string executable;
    string? lastUrl, lastManifest;
    EntityTagHeaderValue? tag;
    public ReleaseClient(ReleaseBuild build, string profile, HttpMessageHandler? handler = null)
    {
        this.build = build;
        executable = Environment.ProcessPath!;
        cache = Path.Combine(profile, "updates");
        client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromMinutes(2) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Spaceman-Windows/" + build.Version);
    }
    int Bucket()
    {
        string file = Path.Combine(cache, "bucket.txt");
        if (File.Exists(file) && int.TryParse(File.ReadAllText(file), out int saved) && saved is >= 0 and < 100) return saved;
        int n = RandomNumberGenerator.GetInt32(100);
        Store.Atomic(file, n.ToString()); return n;
    }
    internal record Receipt(string Agent, string Sha256);
    static string ReceiptFile(string agent) => Path.Combine(Path.GetDirectoryName(agent)!, ".spaceman-installed.json");
    public static void SaveReceipt(string agent, string sha)
    {
        var data = new Receipt(ReleasePackage.Digest(agent), sha);
        Store.Atomic(ReceiptFile(agent), Core.Encode(data));
    }
    internal static string? ReadReceipt(string agent)
    {
        try
        {
            var path = ReceiptFile(agent);
            if (!File.Exists(path) || new FileInfo(path).Length > 4096) return null;
            var r = Core.Read<Receipt>(File.ReadAllText(path));
            return r.Sha256?.Length == 64 && r.Agent == ReleasePackage.Digest(agent) ? r.Sha256 : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }
    internal async Task<ReleasePlan> Check(string channel, CancellationToken cancel)
    {
        if (channel is not ("stable" or "dev")) throw new InvalidDataException("Unknown update channel.");
        Directory.CreateDirectory(cache); ReleasePackage.Regular(cache);
        string url = build.Feed + "desktop/" + channel + ".json";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (url == lastUrl && tag != null) request.Headers.IfNoneMatch.Add(tag);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        string manifest;
        if (response.StatusCode == HttpStatusCode.NotModified && request.Headers.IfNoneMatch.Count > 0 && lastManifest != null)
            manifest = lastManifest;
        else
        {
            if (response.StatusCode != HttpStatusCode.OK) throw new HttpRequestException("Release check failed.");
            await response.Content.LoadIntoBufferAsync(1024 * 1024, timeout.Token);
            manifest = new UTF8Encoding(false, true).GetString(await response.Content.ReadAsByteArrayAsync(timeout.Token));
        }
        var plan = Core.Call<ReleasePlan>(new
        {
            op = "release",
            source = manifest,
            @base = build.Feed,
            channel,
            built = build.Channel,
            version = build.Version,
            sha = ReadReceipt(executable),
            bucket = Bucket()
        });
        if (plan.Action == "reject") throw new InvalidDataException("Invalid release manifest.");
        if (response.StatusCode == HttpStatusCode.OK)
        { lastUrl = url; lastManifest = manifest; tag = response.Headers.ETag; }
        return plan;
    }
    internal async Task<Candidate> Download(string channel, ReleasePlan plan, CancellationToken cancel)
    {
        if (plan is not { Action: "install", Target: { } target, Version: { } version } ||
            !target.Url.StartsWith(build.Feed + "files/", StringComparison.Ordinal) ||
            new Uri(target.Url).AbsoluteUri != target.Url || target.Size is <= 0 or > (256L << 20) ||
            target.Sha256.Length != 64 || !target.Sha256.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Invalid target.");
        var file = Path.Combine(cache, target.Sha256 + ".partial");
        var complete = Path.ChangeExtension(file, ".zip");
        var item = new Candidate(version, channel, target, file);
        if (File.Exists(complete))
        {
            ReleasePackage.Regular(complete);
            var saved = item with { Archive = complete };
            try { ReleasePackage.Inspect(saved, build.Key); return saved; }
            catch (Exception e) when (e is InvalidDataException or CryptographicException or EndOfStreamException)
            { File.Delete(complete); }
        }
        if (File.Exists(file)) ReleasePackage.Regular(file);
        using (var output = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
        {
            long offset = output.Length;
            if (offset > target.Size) { output.SetLength(0); offset = 0; }
            if (offset < target.Size)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromMinutes(10));
                using var request = new HttpRequestMessage(HttpMethod.Get, target.Url);
                if (offset > 0) request.Headers.Range = new RangeHeaderValue(offset, null);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                if (response.StatusCode == HttpStatusCode.OK) { output.SetLength(0); offset = 0; }
                else if (response.StatusCode != HttpStatusCode.PartialContent || offset == 0 ||
                    response.Content.Headers.ContentRange is not { Unit: "bytes" } range ||
                    range.From != offset || range.To != target.Size - 1 || range.Length != target.Size)
                    throw new HttpRequestException("Invalid download response.");
                if (response.Content.Headers.ContentLength is long count && count != target.Size - offset)
                    throw new InvalidDataException("Unexpected release size.");
                output.Position = offset;
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                byte[] buffer = new byte[65536];
                while (true)
                {
                    int n = await stream.ReadAsync(buffer, timeout.Token);
                    if (n == 0) break;
                    if (output.Position + n > target.Size) { output.SetLength(0); throw new InvalidDataException("Release exceeded its declared size."); }
                    await output.WriteAsync(buffer.AsMemory(0, n), timeout.Token);
                }
                if (output.Position != target.Size) throw new EndOfStreamException();
                output.Flush(true);
            }
        }
        cancel.ThrowIfCancellationRequested();
        try { ReleasePackage.Inspect(item, build.Key); }
        catch (Exception e) when (e is InvalidDataException or CryptographicException or EndOfStreamException)
        { File.Delete(file); throw; }
        File.Move(file, complete);
        return item with { Archive = complete };
    }
    public void Dispose() => client.Dispose();
}
