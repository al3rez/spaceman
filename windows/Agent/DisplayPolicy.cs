using System.Text.Json;

namespace Spaceman;

record DisplayNotice(bool Paused, long Until);

partial class Manager
{
    sealed record Decision(JsonElement State, string Action, bool Paused, bool Confirming);
    Decision? policy;
    long nextDisplaySample;
    bool confirming;
    bool deferPoolMigration;

    internal Func<bool[]?>? TestConnections;
    public bool BuiltinPaused => policy?.Paused == true;
    public DisplayNotice? Notice { get; private set; }

    void RefreshDisplays()
    {
        var connected = Displays();
        if (!Screens.SequenceEqual(connected)) Map(connected);
    }

    bool[]? ReadConnections() => Testing ? TestConnections?.Invoke() : Native.DisplayConnections();

    Decision Decide(string input, bool[]? paths = null)
    {
        policy = Core.Call<Decision>(new
        {
            op = "builtin-display",
            @event = input,
            state = policy?.State,
            enabled = Config.PauseBuiltin,
            automatic = !S.Paused,
            restoring = WaitingRecovery || S.Paused && Saved.Count > 0,
            paths
        });
        return policy;
    }

    void ResetDisplayOverride()
    {
        confirming = false;
        Notice = null;
        nextDisplaySample = 0;
        deferPoolMigration = false;
    }
    void DisplaySettingChanged()
    {
        ResetDisplayOverride();
        Decide("Setting");
    }
    void ManualDisplayPause()
    {
        ResetDisplayOverride();
        if (policy != null) Decide("ManualPause");
    }
    void ManualDisplayResume()
    {
        ResetDisplayOverride();
        if (Config.PauseBuiltin) Decide("ManualResume", ReadConnections());
    }

    void StartDisplayPolicy()
    {
        if (!Config.PauseBuiltin || S.Paused || WaitingRecovery) return;
        nextDisplaySample = Now() + 500;
        if (Decide("Start", ReadConnections()).Action == "AutoPause")
        {
            // Start already paused. Never tile and restore just to identify
            // the laptop panel, or present a startup overlay in the background.
            Pause(false, "builtin");
        }
    }

    // During the short confirmation interval, do not remap the missing
    // display's slots onto the laptop and then try to reconstruct them.
    bool CheckDisplayPolicy()
    {
        if (!Config.PauseBuiltin || WaitingRecovery || S.Paused && !BuiltinPaused) return false;
        var now = Now();
        if (now < nextDisplaySample) return confirming;
        nextDisplaySample = now + 500;
        var paths = ReadConnections();
        var decision = Decide("Observe", paths);
        confirming = paths is { Length: > 0 } && decision.Confirming;
        if (confirming) return true;
        if (decision.Action == "AutoPause")
        {
            Save(true);
            deferPoolMigration = true;
            RefreshDisplays();
            Pause(false, "builtin");
            Notice = new(true, Now() + 2500);
        }
        else if (decision.Action == "AutoResume")
        {
            ResetDisplayOverride();
            Map(Displays());
            S.Paused = false;
            RegisterBindings();
            if (!S.Paused) Notice = new(false, Now() + 2500);
        }
        else if (!BuiltinPaused) RefreshDisplays();
        return false;
    }
}
