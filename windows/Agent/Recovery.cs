namespace Spaceman;

partial class Manager
{
    bool sessionUnreadable;
    long nextRecovery;
    bool resumeAfterRead;
    public bool WaitingRecovery { get; private set; }
    readonly Dictionary<uint, Original> confirmed = [];

    bool LoadRecovery()
    {
        try
        {
            var records = Store.ReadRecovery();
            foreach (var r in records) Saved.Add(r.Handle, r);
            WaitingRecovery = false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            WaitingRecovery = true;
            nextRecovery = Now() + 1000;
            return false;
        }
    }
    void RetryStartup()
    {
        if (!WaitingRecovery || Now() < nextRecovery || !LoadRecovery()) return;
        if (resumeAfterRead && !sessionUnreadable && hasConfig && !configBusy && !Error.StartsWith("Invalid config"))
        {
            S.Paused = false;
            RecoverAtStart(true);
            StartDisplayPolicy(); RegisterBindings();
        }
        else Restore("retry", 0);
        resumeAfterRead = false;
    }

    Window? RecoveryOwner(Original entry)
    {
        var w = Windows.FirstOrDefault(w => w.Handle == entry.Handle && w.Pid == entry.Pid &&
            w.Birth == entry.Birth && !w.Scratch);
        if (w == null || !Native.Same(w.H, w.Pid, w.Birth)) return null;
        return w;
    }
    bool CanResumeOwned() => Saved.Values.All(entry => RecoveryOwner(entry) != null);
    void RecoverAtStart(bool validSession, bool resuming = false)
    {
        if (Saved.Count == 0) return;
        if (resuming) confirmed.Clear();
        if (!validSession || (S.Paused && !resuming))
        {
            Restore("startup");
            if (Saved.Count != 0) S.Paused = true;
            return;
        }
        // The session establishes logical ownership. The recovery ledger
        // establishes a native window lifetime and the pre-tiling position.
        // Neither file alone is enough to leave an old window parked.
        bool orphanPending = false;
        int restored = 0;
        nint front = Foreground();
        foreach (var entry in Saved.Values.ToArray())
        {
            var w = RecoveryOwner(entry);
            if (w == null)
            {
                if (Release(entry)) restored++;
                else orphanPending = true;
                continue;
            }
            if (!entry.Parked) continue;
            w.Frame = entry.ParkFrame is { Width: > 0, Height: > 0 } f ? f : w.FloatFrame ?? entry.Frame;
            w.ParkedMaximized = w.Floating && (entry.ParkZoom ?? entry.Zoom);
            w.IgnoreParkedFocus = w.H == front;
            w.RetryRestore = 0;
        }
        if (orphanPending)
        {
            S.Paused = true; Restore("startup-orphans", 0);
            return;
        }
        if (Error.StartsWith("Window restoration pending")) Error = "";
        Store.Journal(new { kind = "resume_recovery", retained = Saved.Count, restored });
    }
}
