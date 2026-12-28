using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Spaceman;

// Title material is never a member of State, View or the recovery log. The only
// durable copy is the per-user DPAPI payload of multi-window records.
sealed record Placement(string Desk, bool Floating, bool Pinned, Box Frame, JsonElement? Tile, string? Title);
sealed record Placements(long Updated, Placement[] Entries);
sealed record MemoryFile(int Version, string Protected);
sealed record History(Dictionary<string, Placements> Apps, HashSet<string> Returning);
sealed record Claims(long Until, List<Placement> Available);

partial class Manager
{
    History history = new([], []);
    readonly Dictionary<string, (string Geometry, long Since)> settling = [];
    readonly Dictionary<string, long> recentlyClosed = [];
    readonly Dictionary<(string app, int pid, long birth), Claims> recalls = [];
    readonly HashSet<(string app, int pid, long birth)> known = [];
    readonly HashSet<string> seenApps = [];
    long started;
    public Func<long> Now = () => Environment.TickCount64;
    string MemoryPath => Path.Combine(Store.Root, "window-memory.json");
    bool memoryDirty;

    void LoadHistory()
    {
        started = Now();
        if (!File.Exists(MemoryPath)) return;
        try
        {
            var info = new FileInfo(MemoryPath);
            if (info.Length > 32 * 1024 * 1024) return;
            var file = Core.Read<MemoryFile>(File.ReadAllText(MemoryPath));
            if (file.Version != 1) return;
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(file.Protected), null, DataProtectionScope.CurrentUser);
            History data;
            try { data = JsonSerializer.Deserialize<History>(bytes, Core.Json)!; }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            if (data?.Apps == null || data.Returning == null || data.Apps.Count > 128 || data.Returning.Count > 128) return;
            foreach (var (app, placements) in data.Apps)
            {
                if (string.IsNullOrWhiteSpace(app) || placements?.Entries == null || placements.Entries.Length is < 1 or > 32) return;
                foreach (var entry in placements.Entries)
                    if (entry == null || string.IsNullOrWhiteSpace(entry.Desk) || entry.Frame.Width <= 0 || entry.Frame.Height <= 0 ||
                        entry.Title?.Length > 512 || entry.Pinned && !entry.Floating) return;
            }
            history = data;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or IOException or ArgumentException or UnauthorizedAccessException)
        {
            // Memory is advisory and must never interfere with native-window recovery.
        }
    }

    // Rebuild the same split hints the Rust engine produces for visible
    // tiles. An inactive workspace might not be laid out again for hours.
    void RestoreSplitMemory()
    {
        foreach (var group in Windows.Where(w => !w.Floating && !w.Scratch).GroupBy(w => (w.Desktop, w.Desk)))
        {
            var decks = group.Key.Desktop == Guid.Empty || group.Key.Desktop == S.Desktop ? S.Decks :
                S.OtherDesktops.FirstOrDefault(d => d.Id == group.Key.Desktop)?.Decks;
            var deck = decks?.GetValueOrDefault(group.Key.Desk);
            if (deck == null || deck.Mode != Config.Layout || (deck.BeforeSuspend ?? deck.Tree) is not { } tree) continue;
            var apps = group.ToDictionary(w => w.Slot, w => w.App);
            var memory = Core.Call<Dictionary<uint, JsonElement?>>(new { op = "tile-memory", tree, apps });
            foreach (var w in group) w.TileMemory = memory.GetValueOrDefault(w.Slot);
        }
    }

    void FlushHistory()
    {
        if (!memoryDirty) return;
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(history, Core.Json);
            byte[] encrypted;
            try { encrypted = ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
            Store.Atomic(MemoryPath, Core.Encode(new MemoryFile(1, Convert.ToBase64String(encrypted))));
            memoryDirty = false;
        }
        catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException)
        { Error = "Could not persist window memory."; }
    }

    static string? IdentityTitle(Window w)
    {
        string text = Native.Title(w.H).Trim();
        if (text.Length == 0) return null;
        if (text.Length > 512) text = text[..(char.IsHighSurrogate(text[511]) ? 511 : 512)];
        return text;
    }

    // After an orderly restart, inactive HWNDs have just been released to
    // their original bounds. Those are recovery coordinates, not split
    // positions for matching a later app relaunch. Project without changing
    // the stored tree, the last observed frame or the recovery ledger.
    internal Dictionary<uint, Box> ParkedLayout()
    {
        Dictionary<uint, Box> frames = [];
        foreach (var group in Windows.Where(w => OnDesktop(w) && !w.Floating && !w.Scratch &&
            !w.Suspended && !w.Minimized && !Visible(w)).GroupBy(w => w.Desk))
        {
            if (!S.Decks.TryGetValue(group.Key, out var deck) || deck.Tree == null) continue;
            var desk = DeskOf(group.Key);
            if (desk.Key != group.Key || Visible(desk)) continue;
            var pending = Launches.Where(p => p.Value.Key == desk.Key && p.Value.Slot != 0)
                .ToDictionary(p => p.Value.Slot, p => p.Key);
            var result = ComputeLayout(desk, deck, group.ToArray(), pending, "", null, null, null);
            foreach (var tile in result.Tiles) frames[tile.Slot] = deck.Full ? result.Single : tile.Frame;
        }
        return frames;
    }

    void RecordHistory()
    {
        long now = Now();
        Dictionary<uint, Box>? parked = null;
        foreach (var group in Windows.Where(w => !w.Scratch).GroupBy(w => w.App))
        {
            var app = group.Key;
            var windows = group.OrderBy(w => w.Slot).Take(32).ToArray();
            if (windows.Any(w => w.Suspended || w.Omitted != null || w.Minimized || w.Frame.Width <= 0 || w.Frame.Height <= 0)) { settling.Remove(app); continue; }
            var current = windows.Select(w => new Placement(w.Desk, w.Floating, w.Pinned, w.Floating ? w.FloatFrame ?? w.Frame : w.Frame, w.Floating ? null : w.TileMemory, null)).ToArray();
            string geometry = Core.Encode(current);
            if (!settling.TryGetValue(app, out var prior) || prior.Geometry != geometry)
            {
                settling[app] = (geometry, now);
                continue;
            }
            if (now - prior.Since < 10000) continue;
            settling[app] = (geometry, now);
            for (int i = 0; i < windows.Length; i++)
            {
                var w = windows[i];
                if (!w.Floating && !Visible(w) && (parked ??= ParkedLayout()).TryGetValue(w.Slot, out var frame))
                    current[i] = current[i] with { Frame = frame };
                if (windows.Length > 1) current[i] = current[i] with { Title = IdentityTitle(w) };
            }
            if (history.Apps.TryGetValue(app, out var old) && Core.Encode(old.Entries) == Core.Encode(current)) continue;
            history.Apps[app] = new(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), current);
            if (history.Apps.Count > 128) history.Apps.Remove(history.Apps.MinBy(x => x.Value.Updated).Key);
            memoryDirty = true;
            Store.Journal(new { kind = "remembered", bundle_id = app, windows = current.Length });
        }
        FlushHistory();
    }

    static (string app, int pid, long birth) Instance(Window w) => w.HostedPid > 0 && w.HostedBirth > 0 ?
        (w.App, w.HostedPid, w.HostedBirth) : (w.App, w.Pid, w.Birth);
    long nextDeparture;
    void Departures(long now)
    {
        // Destroying the last HWND does not imply that a tray app has quit.
        // Only a confirmed process exit opens the 30-second relaunch period.
        nextDeparture = now + 1000;
        var present = Windows.Select(Instance).ToHashSet();
        foreach (var key in known.Where(k => !present.Contains(k)).ToArray())
        {
            bool gone;
            try
            {
                using var process = System.Diagnostics.Process.GetProcessById(key.pid);
                gone = process.HasExited || process.StartTime.ToFileTimeUtc() != key.birth;
            }
            catch (ArgumentException) { gone = true; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { continue; }
            if (!gone) continue;
            known.Remove(key); recalls.Remove(key); recentlyClosed[key.app] = now;
        }
        foreach (var app in recentlyClosed.Where(p => now - p.Value >= 30000).Select(p => p.Key).ToArray()) recentlyClosed.Remove(app);
    }

    void ClaimsFor(List<Window> added)
    {
        var now = Now();
        if (now >= nextDeparture || added.Count != 0) Departures(now);
        foreach (var (key, batch) in recalls.ToArray())
        {
            if (batch.Until > now && batch.Available.Count != 0) continue;
            if (batch.Available.Count > 0) Store.Journal(new { kind = "recall_expired", bundle_id = key.app, unclaimed = batch.Available.Count });
            recalls.Remove(key);
        }
        foreach (var group in added.GroupBy(Instance))
        {
            var key = group.Key;
            string app = key.app;
            if (group.Any(w => w.Origin == "launch") || Launches.TryGetValue(app, out var launch) && launch.Until > now)
            {
                known.Add(key); seenApps.Add(app); recalls.Remove(key);
                continue;
            }
            if (known.Add(key))
            {
                bool startup = seenApps.Add(app) && now - started < 60000;
                bool restart = recentlyClosed.TryGetValue(app, out long closed) && now - closed < 30000 ||
                    Windows.Any(w => w.App == app && Instance(w) != key);
                if (!history.Apps.TryGetValue(app, out var saved)) continue;
                bool multiple = group.Count() > 1 && saved.Entries.Select(x => x.Desk).Distinct().Count() > 1;
                if (!startup && !restart && !multiple && !history.Returning.Contains(app)) continue;
                recentlyClosed.Remove(app);
                var valid = saved.Entries.Where(x => Desks.Any(d => d.Key == x.Desk)).ToList();
                if (valid.Count != 0) recalls[key] = new(now + 60000, valid);
            }
            if (!recalls.TryGetValue(key, out var recall) || recall.Available.Count == 0) continue;
            var before = recall.Available.ToArray();
            int Pool(string key) => key.Contains('@') ? DeskOf(key).Display : 0;
            var remembered = before.Select(p => new { workspace = DeskOf(p.Desk).Name, p.Frame, p.Title, p.Floating });
            var pools = before.Select(p => Pool(p.Desk));
            var candidates = group.Select(w => new
            {
                w.Slot,
                w.Frame,
                title = IdentityTitle(w),
                route = w.Origin == "rule" ? DeskOf(w.Desk).Name : null,
                pool = Pool(w.Desk),
                @fixed = w.RuleKind == "default" && !Native.Resizable(w.H)
            }).ToArray();
            var assignments = Core.Call<uint[][]>(new { op = "claim", remembered, pools, candidates });
            foreach (var pair in assignments)
            {
                var w = group.First(x => x.Slot == pair[0]);
                var p = before[pair[1]];
                recall.Available.Remove(p);
                if (w.Origin != "rule") w.Desk = p.Desk;
                if (w.RuleKind == "default" && Native.Resizable(w.H))
                {
                    w.Floating = p.Floating; w.Pinned = p.Pinned;
                }
                if (w.Floating) w.Target = w.FloatFrame = p.Frame.Fit(Screens[DeskOf(w.Desk).Display].Area);
                else w.TileMemory = p.Tile;
                if (w.Origin != "rule") w.Origin = "recall";
                Store.Journal(new { kind = "recall", bundle_id = app, window = w.Handle, workspace = DeskOf(w.Desk).Name, floating = w.Floating });
            }
            // As in app/memory.rs, an explicit route consumes one displaced
            // placement. It cannot later send an unrelated new window away.
            foreach (var cand in candidates.Where(c => c.route != null && !assignments.Any(a => a[0] == c.Slot)))
            {
                var owner = group.First(w => w.Slot == cand.Slot);
                int displaced = recall.Available.FindIndex(p => p.Desk != owner.Desk && (!cand.@fixed || p.Floating));
                if (displaced >= 0) recall.Available.RemoveAt(displaced);
            }
        }
    }

    void Correction(Window w, Desk destination)
    {
        long after = Now() - w.PlacedAt;
        if (w.PlacedAt == 0 || after < 0 || after > 120000 || w.Desk == destination.Key) return;
        if (w.Origin == "active" && history.Returning.Count < 128 && history.Returning.Add(w.App))
        { memoryDirty = true; FlushHistory(); }
        Store.Journal(new
        {
            kind = "wrong_placement",
            bundle_id = w.App,
            window = w.Handle,
            source = w.Origin,
            placed = DeskOf(w.Desk).Name,
            moved_to = destination.Name,
            after_ms = after
        });
        w.PlacedAt = 0;
    }
}
