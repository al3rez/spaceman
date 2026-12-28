using System.Runtime.InteropServices;

namespace Spaceman;

// These are the two read-only methods at the start of the Windows SDK's
// IVirtualDesktopManager interface. Spaceman never moves a native desktop.
sealed class DesktopProbe
{
    [ComImport, Guid("aa509086-5ca9-4c25-8f95-589d3c07b48a")]
    class Service { }
    [ComImport, Guid("a5cd92ff-29be-454c-8d04-d82879fb3f1b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDesktop
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(nint h, out int current);
        [PreserveSig] int GetWindowDesktopId(nint h, out Guid desktop);
    }
    IDesktop? service;
    // Empty denotes a confirmed foreign window. Null is unavailable evidence.
    internal Guid? Read(nint h)
    {
        try
        {
            service ??= (IDesktop)new Service();
            if (service.IsWindowOnCurrentVirtualDesktop(h, out int current) != 0) return null;
            if (current == 0) return Guid.Empty;
            return service.GetWindowDesktopId(h, out var id) == 0 && id != Guid.Empty ? id : null;
        }
        catch (Exception e) when (e is COMException or InvalidCastException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            service = null; return null;
        }
    }
}

record DesktopLayout(Guid Id, string Current, string Previous, Dictionary<string, string> Active,
    Dictionary<string, string> PreviousByDisplay, Dictionary<string, Deck> Decks);

partial class Manager
{
    readonly DesktopProbe probe = new();
    internal Func<nint, Guid?>? ProbeDesktop;
    readonly HashSet<nint> foreign = [];
    HashSet<nint> previousDesktopHandles = [];
    long probeAgain;
    bool OnDesktop(Window w) => S.Desktop == Guid.Empty || w.Desktop == S.Desktop || (w.Desktop == Guid.Empty && !w.Suspended);
    List<nint> ActiveHandles(List<nint> handles)
    {
        if (Testing && ProbeDesktop == null) return handles;
        // Cloaking can change while the HWND set and Z-order stay identical.
        // Avoid calling the shell again on every tick of an unchanged desktop.
        var visible = handles.Where(h => !Native.Cloaked(h)).ToHashSet();
        if (ProbeDesktop != null || !visible.SetEquals(previousDesktopHandles) || Now() >= probeAgain)
        {
            var read = ProbeDesktop ?? probe.Read;
            previousDesktopHandles = visible;
            probeAgain = Now() + 2500;
            foreign.Clear();
            HashSet<Guid> candidates = [];
            Dictionary<nint, Guid> identified = [];
            foreach (var h in visible)
            {
                if (read(h) is not Guid id) continue;
                if (id == Guid.Empty) foreign.Add(h);
                else { identified[h] = id; candidates.Add(id); }
            }
            // Windows visible on all desktops can have a special ID. Do
            // not switch contexts based on conflicting evidence.
            if (candidates.Count == 1) EnterDesktop(candidates.Single());
            if (S.Desktop != Guid.Empty)
            {
                foreach (var pair in identified)
                    if (pair.Value != S.Desktop) foreign.Add(pair.Key);
                // A transient failure to read the owner is not a move between desktops.
                foreach (var w in Windows)
                    if (w.Desktop != Guid.Empty && w.Desktop != S.Desktop && visible.Contains(w.H) && !identified.ContainsKey(w.H))
                        foreign.Add(w.H);
            }
            if (foreign.Count > 0 || candidates.Count != 1) probeAgain = Now() + 500;
        }
        if (foreign.Count != 0) handles = handles.Where(h => !foreign.Contains(h)).ToList();
        return handles;
    }
    void EnterDesktop(Guid id)
    {
        if (S.Desktop == id) return;
        if (S.Desktop == Guid.Empty) { S.Desktop = id; return; }
        var previous = new DesktopLayout(S.Desktop, S.Current, S.Previous, S.Active, S.PreviousByDisplay, S.Decks);
        var arriving = S.OtherDesktops.Find(x => x.Id == id);
        if (arriving != null) S.OtherDesktops.Remove(arriving);
        S.OtherDesktops.Insert(0, previous);
        if (S.OtherDesktops.Count > 16) S.OtherDesktops.RemoveAt(16);
        // A new Windows desktop starts with the same workspace numbers,
        // without inheriting another desktop's fullscreen or tile history.
        S.Desktop = id;
        S.Current = arriving?.Current ?? previous.Current;
        S.Previous = arriving?.Previous ?? "";
        S.Active = arriving?.Active ?? new(previous.Active);
        S.PreviousByDisplay = arriving?.PreviousByDisplay ?? [];
        S.Decks = arriving?.Decks ?? [];
        foreach (var deck in S.Decks.Values) { deck.Stage = null; deck.LaunchCards.Clear(); }
        Launches.Clear(); requested = null; lastEngaged = null; preserveEmpty = 0; shown = 0; intent = null;
        Scrub = null; proposal = null; backup = null;
        Interlocked.Increment(ref PointerRevision);
        Map(Screens);
    }
}
