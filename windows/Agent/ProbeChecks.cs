using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Spaceman;

static partial class Verification
{
    // Run the packaged CLI against a unique current-user endpoint. Its
    // responses describe only fixture HWNDs on the private desktop.
    static JsonElement ProbeCli(Store store, string[] args, int count, Func<string[], int, string> reply)
    {
        string name = "test" + Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "spaceman.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["USERNAME"] = name;
        start.Environment["SPACEMAN_APPLICATION_SUPPORT"] = store.Root;
        start.Environment["SPACEMAN_CONFIG"] = store.Config;
        foreach (string arg in args) start.ArgumentList.Add(arg);
        NamedPipeServerStream Endpoint() => new("Spaceman.Windows." + name, PipeDirection.InOut, 2,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        // A zero request fixture exercises the real CLI with an absent agent.
        var listening = count == 0 ? null : Endpoint();
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try
        {
            for (int i = 0; i < count; i++)
            {
                using var pipe = listening!;
                using var timeout = new CancellationTokenSource(3500);
                try { pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult(); }
                catch (OperationCanceledException)
                {
                    throw new Exception($"Probe request {i + 1} timed out. " + (error.IsCompletedSuccessfully ? error.Result : "Still running"));
                }
                using var reader = new StreamReader(pipe, Encoding.UTF8, leaveOpen: true);
                string line = reader.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult()!;
                var response = reply(Core.Read<string[]>(line), i);
                pipe.Write(Encoding.UTF8.GetBytes(response)); pipe.Flush();
                pipe.WaitForPipeDrain();
                if (i + 1 < count) listening = Endpoint();
            }
            if (!process.WaitForExit(4000) || process.ExitCode != 0)
                throw new Exception("CLI probe failed: " + (error.IsCompletedSuccessfully ? error.Result : "timeout"));
            return Core.Read<JsonElement>(output.GetAwaiter().GetResult());
        }
        finally { listening?.Dispose(); if (!process.HasExited) process.Kill(); }
    }

    static void VerifyProbes(string root, List<nint> handles, Display display, Action<bool, string> check)
    {
        var store = new Store(Path.Combine(root, "probe"));
        long now = 12000;
        var order = handles.ToList();
        nint focused = handles[0];
        Manager Open() => new(store)
        {
            Testing = true,
            Displays = () => [display],
            Enumerate = () => order.ToList(),
            Foreground = () => focused,
            Now = () => now,
            FocusWindow = _ => true
        };
        var live = Open();
        live.Start(); live.Tick(true);
        live.Command(["resize", "shrink"]); live.Tick(true);
        var bounds = live.Windows.ToDictionary(w => w.Handle, w => Native.Frame(w.H));
        var tree = Core.Encode(live.S.Get("1").Tree!);
        live.Command(["switch", "2"]);
        live.Command(["restart"]);
        order.Reverse(); focused = 0;
        var m = Open(); m.Start(); m.Tick(true);
        var raw = m.Windows.ToDictionary(w => w.Handle, w => w.Frame);
        var ledger = File.ReadAllText(store.Recovery);
        var snapshot = Core.Read<JsonElement>(m.Command(["snapshot"]));
        var parked = snapshot.GetProperty("windows").EnumerateArray().ToArray();
        check(raw.Any(p => !p.Value.Near(bounds[p.Key])) && parked.Length == 3 && parked.All(w =>
            w.GetProperty("parked").GetBoolean() && w.GetProperty("layoutFrame").Deserialize<Box>(Core.Json).Near(bounds[w.GetProperty("window").GetUInt32()])),
            "inactive snapshot projects the original asymmetric split after a graceful restart with reversed enumeration");
        now += 10001; m.Tick(true);
        var memory = Core.Read<MemoryFile>(File.ReadAllText(Path.Combine(store.Root, "window-memory.json")));
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(memory.Protected), null, DataProtectionScope.CurrentUser);
        try
        {
            var placements = JsonSerializer.Deserialize<History>(bytes, Core.Json)!.Apps["fixture.exe"].Entries;
            check(placements.Length == 3 && m.Windows.OrderBy(w => w.Slot).Select((w, i) =>
                placements[i].Frame.Near(bounds[w.Handle])).All(x => x),
                "relaunch memory records each inactive split instead of the recovery coordinates");
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
        check(m.Windows.All(w => w.Frame == raw[w.Handle] && Native.Outside(w.H, m.Screens)) &&
            File.ReadAllText(store.Recovery) == ledger && tree == Core.Encode(m.S.Get("1").Tree!),
            "projecting parked tiles leaves the observed bounds, split tree, recovery file and native parking untouched");
        m.Command(["switch", "1"]); m.Tick(true);
        check(m.Windows.All(w => Native.Frame(w.H).Near(bounds[w.Handle])), "every parked projection agrees with its next native landing");
        var selected = m.Windows.Single(w => w.Handle == (uint)handles[0]);
        focused = selected.H;
        string id = selected.Handle.ToString();
        string Serve(string[] a, int i)
        {
            if (a is not ["snapshot"] && a is not ["probe-retile", _, _, _, _, _]) throw new Exception("Unexpected probe request");
            m.Observe(); return m.Command(a);
        }
        var before = File.ReadAllText(store.Recovery);
        var report = ProbeCli(store, ["watch", "2"], 2, Serve);
        var steps = report.GetProperty("steps");
        check(steps.GetArrayLength() == 2 && steps[0].GetProperty("observation").GetProperty("cycle").GetInt32() == 1 &&
            steps[1].GetProperty("observation").GetProperty("cycle").GetInt32() == 2 &&
            steps[1].GetProperty("reconciliation").GetProperty("model").GetProperty("workspace").GetProperty("slots").GetArrayLength() == 3 &&
            !report.GetRawText().Contains("Test 0") && !steps[0].TryGetProperty("apply_results", out _) &&
            before == File.ReadAllText(store.Recovery), "packaged watch runs two title-free Rust cycles over native fixture windows without applying frames");
        var displaced = bounds[selected.Handle] with { X = bounds[selected.Handle].X + 24 };
        if (!Native.Place(selected.H, displaced)) throw new Exception("Cannot displace probe fixture");
        var one = ProbeCli(store, ["watch-window", id, "1", "--apply"], 2, (a, i) =>
        {
            if (i == 1 && (a[0] != "probe-retile" || a[1] != id || a[2] != selected.Slot.ToString()))
                throw new Exception("Probe escaped its requested slot");
            return Serve(a, i);
        }).GetProperty("steps")[0];
        check(one.GetProperty("observation").GetProperty("applications")[0].GetProperty("windows").GetArrayLength() == 1 &&
            one.GetProperty("apply_results")[0].GetProperty("window").GetProperty("window_id").GetUInt32() == selected.Handle &&
            m.Windows.All(w => Native.Frame(w.H).Near(bounds[w.Handle])),
            "watch-window applies through the verified native slot without retiling its siblings");
        bool stale = false;
        try { m.Command(["probe-retile", id, selected.Slot.ToString(), selected.Pid.ToString(), (selected.Birth + 1).ToString(), display.Name]); }
        catch (ArgumentException) { stale = true; }
        check(stale && m.Windows.All(w => Native.Frame(w.H).Near(bounds[w.Handle])), "a stale probe cannot move a reused physical window");
        m.Command(["pause"]);
    }
}
