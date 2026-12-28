namespace Spaceman;

// Separate timers keep a context menu or a touchpad gesture on one display
// from opening the HUD on every other display.
sealed class HudHold
{
    long until, scrubUntil;
    bool held, tracking;
    string? display, active;
    internal string? From { get; private set; }

    internal bool Update(long now, string name, string? current, bool enabled, bool show, bool preview, bool near, bool hover, bool menu, bool scrub)
    {
        if (name != display) Reset();
        display = name;
        From = current != active && !tracking && !scrub ? active : null;
        active = current;
        if (tracking && !scrub) scrubUntil = now + 260;
        tracking = scrub;
        if (near && enabled) until = now + 1150;
        if (held && !hover && !menu) until = Math.Max(until, now + 600);
        held = hover || menu;
        if (!enabled && !preview && !menu) until = 0;
        return scrub || now < scrubUntil || menu || preview || enabled && (show || held || now < until);
    }

    internal void Reset()
    {
        display = active = From = null;
        until = scrubUntil = 0;
        tracking = held = false;
    }
}
