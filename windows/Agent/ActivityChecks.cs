namespace Spaceman;

static partial class Verification
{
    static void VerifyJournal(Store store, Display display, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "journal-test"));
        var manager = new Manager(profile) { Testing = true, Displays = () => [display], Enumerate = () => [], Foreground = () => 0 };
        manager.Start(); manager.Tick(true);
        string file = Path.Combine(profile.Root, "journal.jsonl");
        ActivityReport Read() => SettingsWindow.ReadActivity(profile);
        check(Read() is { Starts: 1, Skipped: 0 }, "Windows start and arrangement records load through the shared Activity reader");
        bool Reject(string message)
        {
            try { manager.Command(["wrong"]); return false; }
            catch (ArgumentException e) { return e.Message.Contains(message); }
        }
        using (var busy = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            manager.Tick(true);
            check(Reject("journal"), "a locked journal rejects manual snapshots without stopping the agent");
            bool failed = false;
            try { Read(); } catch (ArgumentException) { failed = true; }
            check(failed, "a locked live journal reports a read error instead of old totals");
        }
        check(Read() is { Starts: 1, Snapshot: null }, "the unchanged journal is retried after the write lock releases");
        check(manager.Command(["wrong"]) == "OK" && Read().Snapshot != null &&
            File.ReadLines(file).TakeLast(2).Select(line => Core.Read<System.Text.Json.JsonElement>(line).GetProperty("kind").GetString()).SequenceEqual(["marked_wrong", "snapshot"]),
            "manual snapshot appends the marker and full arrangement together");
        manager.Command(["pause"]);
        var before = File.ReadAllText(file);
        check(Reject("Resume") && File.ReadAllText(file) == before, "paused snapshots leave no misleading marker");
        manager.Command(["restart"]);
        check(Read().Rows.First().Title == "Agent stopped cleanly", "a completed restart records clean shutdown after restore");
    }

    static void VerifyActivityWorker(Store store, View view, Form controller, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "activity-worker"));
        var source = Store.Template.Replace("activity = false", "activity = true");
        Store.Atomic(profile.Config, source);
        var v = view with { Config = Core.Parse(source) };
        profile.Journal(new { kind = "resume_recovery", retained = 3, restored = 1 });
        SettingsWindow? ui = null;
        bool WaitFor(string text) => SpinWait.SpinUntil(() => (bool)controller.Invoke(() =>
        {
            ui!.Status(v, "");
            return Descendants(ui).Any(c => c.Visible && c.Text.Contains(text));
        })!, 6000);
        try
        {
            using (var busy = new FileStream(Path.Combine(profile.Root, "journal.jsonl"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                controller.Invoke(() => { ui = new SettingsWindow(profile, v, _ => { }); ui.Open("activity"); });
                check(WaitFor("Journal unavailable"), "asynchronous Activity page shows a retry message during sharing violations");
            }
            check(WaitFor("Recovered workspace state") && WaitFor("handles"), "background reader resumes in place with process vitals and Windows events");
            controller.Invoke(() =>
            {
                ui!.Open("activity");
                ui.Status(v, "");
                ui.Open("general");
            });
            Thread.Sleep(120);
            check((bool)controller.Invoke(() => ui!.Page == "General" && !Descendants(ui).Any(c => c.Text.Contains("Recovered workspace state")))!,
                "late journal callbacks cannot populate a different Settings page");
        }
        finally { controller.Invoke(() => ui?.Close()); }
    }

    static void VerifyActivity(Store store, View v, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(store.Root, "activity-test"));
        var source = Store.Template.Replace("activity = false", "activity = true");
        var config = Core.Parse(source);
        const long now = 1800000000000;
        var path = Path.Combine(profile.Root, "journal.jsonl");
        File.WriteAllText(path + ".1", """
            {"t":1799800000000,"kind":"stop"}
            {"t":1799997000000,"kind":"start","version":"0.3.11","pid":1,"restored_state":true,"slots":6,"parked":3,"remembered_apps":4}
            {"t":1799998000000,"kind":"resume_recovery","retained":4,"restored":1}
            {"t":1799999000000,"kind":"wrong_placement","bundle_id":"notepad.exe","window":17,"source":"launch","placed":"1","moved_to":"2","after_ms":1400}
            """ + "\n");
        File.WriteAllText(path, """
            {"t":1799999200000,"kind":"restore","reason":"retry","requested":2,"failed":1}
            {"t":1799999500000,"kind":"anomaly","state":"begin","anomaly":{"kind":"misplaced","window":4,"bundle_id":"chrome.exe","workspace":"1"}}
            {"t":1799999600000,"kind":"anomaly","state":"end","anomaly":{"kind":"misplaced","window":4,"bundle_id":"chrome.exe","workspace":"1"},"duration_ms":100000}
            {"t":1799999800000,"kind":"recall","bundle_id":"chrome.exe","window":4,"workspace":"1","floating":false}
            {"t":1799999970000,"kind":"marked_wrong"}
            """ + "\n");
        ActivityReport Read(long t = now) => SettingsWindow.ReadActivity(profile, t);
        var report = Read();
        check(report is { Total: 8, Skipped: 0, Recalls: 1, Corrections: 1, Issues: 1, Open: 0, Failed: 1, Rows.Length: 8 } &&
            report.Rows.Any(x => x.Detail.Contains("workspace switch")) && report.Rows.Any(x => x.Title.StartsWith("Recovered workspace")),
            "24-hour report includes launch corrections and Windows recovery from the rotated journal");
        var view = v with { Config = config, Paused = false };
        string[] sent = [];
        using var page = new SettingsWindow(profile, v with { Config = Core.Parse(Store.Template) }, a => sent = a);
        IEnumerable<Button> Buttons() => Descendants(page).OfType<Button>();
        bool Has(string label) => Descendants(page).Any(c => c.Visible && c.Text.Contains(label));
        int polls = 0;
        page.ReadFixture = () => { polls++; return (report, "64 MB    ·    420 handles"); };
        page.Open("activity");
        page.Status(v with { Config = Core.Parse(Store.Template) }, "");
        check(Has("Enable Activity") && polls == 0, "disabled Activity keeps current windows available without polling the journal");
        Store.Atomic(profile.Config, source);
        page.Status(view, ""); page.Status(view, "");
        check(polls == 1 && Has("Recalled chrome") && Has("Snapshot saved") && Has("420 handles"),
            "enabling Activity refreshes the open page and throttles repeated updates");
        void Render(bool light)
        {
            page.Recolor(light); page.PerformLayout(); page.Update();
            using var bmp = new Bitmap(page.Width, page.Height);
            page.DrawToBitmap(bmp, new Rectangle(Point.Empty, page.Size));
            using var client = bmp.Clone(new Rectangle(page.PointToScreen(Point.Empty) - new Size(page.Location), page.ClientSize), bmp.PixelFormat);
            client.Save(Path.Combine(store.Root, light ? "activity-light.png" : "activity-dark.png"));
        }
        Render(true); Render(false);
        var save = Buttons().Single(b => b.Text == "Save snapshot"); save.PerformClick();
        page.Status(view with { Paused = true }, "");
        check(sent.SequenceEqual(["wrong"]) && !save.Enabled, "snapshot uses the agent command and is disabled while paused");
        Buttons().Single(b => b.Text == "Current windows").PerformClick();
        check(Has("Current arrangement") && !Has("Snapshot saved"), "current windows remain accessible from Activity");
        page.Open("general"); int count = polls; page.Status(view, "");
        check(polls == count, "leaving Activity stops journal reads");
        File.AppendAllText(path, "broken\n{\"t\":1800000000000,\"kind\":\"stop\"}");
        check(Read() is { Skipped: 1, Total: 8 }, "a broken line is counted and a partial final record waits");
        File.AppendAllText(path, "\n");
        check(Read().Total == 9 && Read(now + 86400001).Total == 0, "an idle page expires events after 24 hours without an additional write");
    }
}
