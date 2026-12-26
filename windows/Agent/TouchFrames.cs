namespace Spaceman;

record Gesture(bool Preview, int? Steps, float Progress = 0);
record struct Contact(uint Id, bool Down, bool Confident, double X, double Y);

// Precision Touchpads may send the contacts in a single report or in a series.
// A lift can commit a scrub, so an incomplete or corrupt report must never be
// mistaken for a frame with fewer fingers.
sealed class TouchFrames
{
    readonly List<Contact> contacts = [];
    readonly HashSet<uint> ids = [];
    readonly HashSet<uint> previous = [];
    internal int Remaining => expected - contacts.Count;
    internal bool HasContacts => expected != 0 || previous.Count != 0 || cancelled;
    int expected;
    uint? scan;
    double started;
    bool cancelled;
    public void Reset()
    {
        contacts.Clear(); ids.Clear(); previous.Clear(); expected = 0; scan = null; cancelled = false;
        Core.Call<bool>(new { op = "gesture-reset" });
    }
    public Gesture Cancel()
    {
        Reset(); cancelled = true; return new(false, 0);
    }
    public Gesture? Add(int total, uint? stamp, IEnumerable<Contact> report, double at, Preferences config, bool reversed)
    {
        if (total < 0 || total > 16 || !double.IsFinite(at)) return Cancel();
        // Contact Count zero also marks every continuation packet in a
        // hybrid scan. Never synthesize a lift from an orphaned live contact.
        if (total == 0 && expected == 0 && report.Any(c => c.Down)) return Cancel();
        if (total > 0)
        {
            if (expected > 0) return Cancel();
            expected = total; started = at; scan = stamp;
        }
        if (expected > 0 && (stamp != scan || at - started > .08 || at < started)) return Cancel();
        foreach (var c in report)
        {
            if (contacts.Count >= expected) break;
            if (!ids.Add(c.Id) || c.Down && (!c.Confident || !double.IsFinite(c.X) || !double.IsFinite(c.Y) ||
                c.X < 0 || c.X > 1 || c.Y < 0 || c.Y > 1)) return Cancel();
            contacts.Add(c);
        }
        if (contacts.Count < expected) return null;
        var active = contacts.Where(c => c.Down).ToArray();
        // Changing the set under a full-count gesture can move the centroid
        // across the entire pad without any of the original fingers moving.
        if (previous.Count == config.Fingers && active.Length > 0 &&
            active.Any(c => !previous.Contains(c.Id))) return Cancel();
        previous.Clear();
        foreach (var c in active) previous.Add(c.Id);
        var points = active.Select(c => new[] { c.X, c.Y }).ToArray();
        bool lifted = points.Length < expected;
        contacts.Clear(); ids.Clear(); expected = 0;
        if (cancelled) { if (points.Length == 0) cancelled = false; return null; }
        var result = Core.Call<Gesture>(new { op = "gesture", at, points, lifted, reversed, fingers = config.Fingers, percent = config.Percent, scrub = config.Lab("swipe_scrub") });
        return result.Steps == null ? null : result;
    }
}

record ScrubPosition(string From, string To, float Fraction);

sealed class FingerPicker
{
    long last;
    bool cancelled;
    string[]? keys;
    string? device, origin;
    int start;
    public string? Selected { get; private set; }
    public ScrubPosition? Position { get; private set; }
    public void Clear() { keys = null; device = null; origin = null; Position = null; Selected = null; cancelled = false; }
    public void Interrupt()
    {
        if (keys == null) return;
        Clear(); cancelled = true;
    }
    public bool Current(View view, long now)
    {
        if (keys == null) return false;
        if (view.Paused || now - last >= 4000 || now < last || !view.Active.Contains(origin!) ||
            !view.Desks.Any(d => d.Key == origin && view.Screens[d.Display].Name == device) ||
            !keys.SequenceEqual(Occupied(view, device!, origin!))) { Interrupt(); return false; }
        return true;
    }
    static string[] Occupied(View view, string display, string here) => view.Desks
        .Where(d => view.Screens[d.Display].Name == display && (d.Key == here || view.Windows.Any(w => w.Desk == d.Key && !w.Scratch && !w.Pinned)))
        .Select(d => d.Key).ToArray();
    // Only commit once, on lift. Pin the origin and display throughout a scrub.
    public string? Feed(View view, Gesture gesture, Point pointer, long now)
    {
        if (view.Paused || gesture.Steps == null || !gesture.Preview && gesture.Steps == 0) { Clear(); return null; }
        if (cancelled || keys != null && !Current(view, now))
        {
            if (!gesture.Preview) Clear();
            return null;
        }
        if (keys == null)
        {
            if (view.Config.Lab("swipe_scrub") && !gesture.Preview) return null;
            int index = Array.FindIndex(view.Screens, d => d.Bounds.Rect.Contains(pointer));
            if (index < 0) return null;
            var active = view.Desks.FirstOrDefault(d => d.Display == index && view.Active.Contains(d.Key));
            if (active == null) return null;
            device = view.Screens[index].Name; origin = active.Key;
            keys = Occupied(view, device, origin);
            start = Array.IndexOf(keys, origin);
        }
        last = now;
        var row = keys;
        var chosen = row[Math.Clamp(start + gesture.Steps.Value, 0, row.Length - 1)];
        if (!gesture.Preview)
        {
            var commit = chosen == origin ? null : chosen;
            Clear(); return commit;
        }
        Selected = chosen;
        float x = Math.Clamp(start + gesture.Progress, 0, row.Length - 1);
        int left = (int)x;
        Position = new(row[left], row[Math.Min(left + 1, row.Length - 1)], x - left);
        return null;
    }
}
