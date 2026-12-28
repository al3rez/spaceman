using System.Diagnostics;

namespace Spaceman;

record ActivityItem(string Title, string Detail, string Age, string Tone);
record ActivityReport(int Total, int Skipped, int Starts, int Restores, int Failed,
    int Recalls, int Corrections, int Issues, int Open, string? Frequent, string? Snapshot, ActivityItem[] Rows);

sealed partial class SettingsWindow
{
    sealed record EventLine(Panel Box, Label Title, Label Detail, Label Age);
    sealed record ActivityControls(Label Vitals, Button Save, Label Snapshot, Label Layout,
        Label Placement, Label Recovery, Label Heading, Label Note, List<EventLine> Entries);
    ActivityControls? activity;
    bool readingActivity, showWindows;
    long nextRead;
    internal Func<(ActivityReport Report, string Stats)>? ReadFixture;
    internal static ActivityReport ReadActivity(Store store, long? now = null) =>
        Core.Call<ActivityReport>(new { op = "activity", dir = store.Root, now });

    void CloseActivity()
    {
        if (activity == null) return;
        activity = null;
        if (!readingActivity) ReleaseActivity();
    }
    void ReleaseActivity()
    {
        string dir = store.Root;
        _ = Task.Run(() => Core.Call<bool>(new { op = "activity", dir, close = true }));
    }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        CloseActivity();
        base.OnFormClosed(e);
    }
    void RevealJournal()
    {
        try
        {
            string file = Path.Combine(Path.GetFullPath(store.Root), "journal.jsonl");
            var explorer = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = false, Arguments = File.Exists(file) ? $"/select,\"{file}\"" : $"\"{Path.GetDirectoryName(file)}\"" };
            using var launched = Process.Start(explorer);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        { MessageBox.Show(this, "Open the Spaceman data folder to see journal.jsonl.", "Explorer unavailable"); }
    }
    void ActivityPage(bool enabled)
    {
        if (!enabled)
        {
            TextLine("See layout issues, restored windows and placement changes from the last 24 hours. The journal omits window titles.", 60);
            body.Controls.Add(Primary("Enable Activity", () => { Run("config", "set", "labs.activity", "true"); SelectPage("Activity"); }, 165));
        }
        if (!enabled || showWindows)
        {
            if (enabled) body.Controls.Add(Button("Back to activity", () => { showWindows = false; SelectPage("Activity"); }));
            var save = Button("Save snapshot", () => post(["wrong"])); save.Enabled = !view.Paused;
            Bar(Caption("Current arrangement", 365), save);
            foreach (var w in view.Windows.OrderByDescending(x => x.Recent))
            {
                var desk = view.Desks.FirstOrDefault(d => d.Key == w.Desk)?.Name ?? w.Desk;
                var line = Caption($"{w.App}    /    {desk}    /    " + (w.Visible ? w.Frame.Width + " × " + w.Frame.Height : "Inactive") + (w.Floating ? "    ·    Floating" : ""), 544, 30);
                line.UseMnemonic = false; body.Controls.Add(line);
            }
            return;
        }
        nextRead = 0;
        var vitals = Caption("", 538, 28);
        body.Controls.Add(vitals);
        var snapshot = Primary("Save snapshot", () => { post(["wrong"]); nextRead = 0; }, 152);
        snapshot.Enabled = !view.Paused;
        Bar(snapshot, Button("Show in Explorer", RevealJournal, 163),
            Button("Current windows", () => { showWindows = true; SelectPage("Activity"); }, 171));
        var saved = Caption("", 535, 27); body.Controls.Add(saved);
        Label Metric(string name)
        {
            var line = Line(42);
            var key = Caption(name, 145); key.ForeColor = ink;
            var value = Caption("…", 370); value.TextAlign = ContentAlignment.MiddleRight;
            line.Controls.AddRange([key, value]); body.Controls.Add(line); return value;
        }
        var layout = Metric("Layout issues");
        Mark("doctor", layout.Parent!);
        var placement = Metric("Placement");
        var recovery = Metric("Recovery");
        var heading = Caption("Recent activity", 538, 45, true);
        Mark("journal", heading);
        var note = Caption("Reading journal…", 536, 34);
        body.Controls.Add(heading); body.Controls.Add(note);
        activity = new(vitals, snapshot, saved, layout, placement, recovery, heading, note, []);
    }
    async void RefreshActivity()
    {
        if (activity is not { } ui || !Visible || WindowState == FormWindowState.Minimized) return;
        ui.Save.Enabled = !view.Paused;
        if (readingActivity || Environment.TickCount64 < nextRead) return;
        nextRead = Environment.TickCount64 + 1000;
        readingActivity = true;
        ActivityReport? report = null;
        string stats = "";
        try
        {
            if (ReadFixture != null) (report, stats) = ReadFixture();
            else
            {
                report = await Task.Run(() => ReadActivity(store));
                using var process = Process.GetCurrentProcess();
                stats = $"{process.WorkingSet64 >> 20} MB    ·    {process.HandleCount} handles";
            }
        }
        catch (Exception e) when (e is ArgumentException or IOException or System.ComponentModel.Win32Exception or InvalidOperationException or System.Text.Json.JsonException)
        { report = null; }
        finally { readingActivity = false; }
        if (IsDisposed || activity == null) { ReleaseActivity(); return; }
        if (activity != ui || !Visible) return;
        ui.Vitals.Text = (view.Paused ? "Paused" : "Running") + "    ·    " + stats;
        PaintActivity(ui, report);
    }
    void PaintActivity(ActivityControls ui, ActivityReport? r)
    {
        int y = -body.AutoScrollPosition.Y;
        body.SuspendLayout();
        try
        {
            ui.Snapshot.Text = r == null ? "" : r.Snapshot == null ? "No manual snapshots in the last 24 hours" : "Last manual snapshot    ·    " + r.Snapshot;
            ui.Layout.Text = r == null ? "—" : r.Issues == 0 ? "None recorded" : $"{r.Open} open   ·   {r.Issues} total   ·   {r.Frequent}";
            ui.Layout.ForeColor = r?.Open > 0 ? danger : accent;
            ui.Placement.Text = r == null ? "—" : $"{r.Recalls} recalled   ·   {r.Corrections} corrected";
            static string Count(int n, string noun) => $"{n} {noun}" + (n == 1 ? "" : "s");
            ui.Recovery.Text = r == null ? "—" : $"{Count(r.Starts, "start")}   ·   {Count(r.Restores, "restore")}   ·   {r.Failed} failed";
            ui.Recovery.ForeColor = r?.Failed > 0 ? danger : muted;
            ui.Heading.Text = "Recent activity   ·   Last 24 hours";
            ui.Note.Text = r == null ? "Journal unavailable. Retrying…" :
                r.Skipped > 0 ? $"Skipped {Count(r.Skipped, "unreadable journal line")}." :
                r.Rows.Length == 0 ? "No recent events to show." : "";
            ui.Note.ForeColor = r == null || r.Skipped > 0 ? danger : muted;
            ui.Note.Visible = ui.Note.Text.Length > 0;
            var rows = r?.Rows ?? [];
            while (ui.Entries.Count < rows.Length)
            {
                var box = new Panel { Width = 548, Height = 62, BackColor = panel };
                Label Cell(int x, int top, int width)
                {
                    var c = Caption("", width, 26);
                    c.Location = new(x, top); c.UseMnemonic = false; c.AutoEllipsis = true;
                    box.Controls.Add(c); return c;
                }
                var line = new EventLine(box, Cell(12, 5, 394), Cell(12, 31, 524), Cell(410, 5, 126));
                line.Age.TextAlign = ContentAlignment.MiddleRight;
                ui.Entries.Add(line); body.Controls.Add(box);
            }
            for (int i = 0; i < ui.Entries.Count; i++)
            {
                var line = ui.Entries[i];
                line.Box.Visible = i < rows.Length;
                if (i >= rows.Length) continue;
                var row = rows[i];
                line.Title.Text = row.Title; line.Detail.Text = row.Detail; line.Age.Text = row.Age;
                line.Title.ForeColor = row.Tone switch { "Warning" => danger, "Success" => accent, _ => ink };
            }
        }
        finally { body.ResumeLayout(); if (-body.AutoScrollPosition.Y != y) body.AutoScrollPosition = new(0, y); }
    }
}
