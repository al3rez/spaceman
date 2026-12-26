namespace Spaceman;

static partial class Verification
{
    static void VerifyModals(string root, Form controller, List<nint> handles, Display screen, Action<bool, string> check)
    {
        var profile = new Store(Path.Combine(root, "dialog-owner"));
        nint owner = handles[0], sibling = handles[1], front = owner;
        var saved = Native.Frame(owner);
        long now = 10000;
        var m = new Manager(profile)
        {
            Testing = true,
            Enumerate = () => [owner, sibling],
            Displays = () => [screen],
            Foreground = () => front,
            Now = () => now
        };
        m.Start(); m.Tick(true);
        var managed = m.Windows.Single(w => w.H == owner);
        var slot = managed.Slot;
        var frame = Native.Frame(owner);
        var split = Core.Encode(m.S.Get("1").Tree!);
        var outside = new Rectangle(1700, 160, 326, 174);
        Form? dialog = null;
        nint child = 0;
        void Open(bool modal = true, bool tool = false)
        {
            controller.Invoke(() =>
            {
                var host = (Form)Control.FromHandle(owner)!;
                dialog = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    FormBorderStyle = tool ? FormBorderStyle.FixedToolWindow : FormBorderStyle.FixedDialog,
                    Text = "Fixture prompt",
                    Bounds = outside
                };
                dialog.Show(host); child = dialog.Handle;
                if (modal) host.Enabled = false;
                dialog.Bounds = outside;
            });
            if (!Native.Outside(child, m.Screens)) throw new Exception("Expected offscreen dialog fixture");
        }
        void Close()
        {
            controller.Invoke(() =>
            {
                ((Form)Control.FromHandle(owner)!).Enabled = true;
                dialog?.Dispose(); dialog = null;
            });
            child = 0;
        }
        bool Centered()
        {
            var r = Native.Frame(child);
            return Math.Abs(r.Center.X - screen.Area.Center.X) < 4 && Math.Abs(r.Center.Y - screen.Area.Center.Y) < 4;
        }
        try
        {
            m.Command(["switch", "2"]); front = 0; m.Tick(true);
            Open(); var size = Native.Frame(child);
            m.Tick(true);
            check(Native.Outside(child, m.Screens) && m.Current.Name == "2", "background dialog waits while its owner is parked");
            m.Command(["switch", "1"]); controller.Invoke(() => { });
            check(Centered() && Native.Frame(child).Width == size.Width && Native.Frame(child).Height == size.Height,
                "restoring an owner centers its offscreen blocking dialog without resizing it");
            check(m.Windows.Count == 2 && !m.Saved.ContainsKey((uint)child) && managed.Slot == slot && Native.Frame(owner).Near(frame)
                && Core.Encode(m.S.Get("1").Tree!) == split, "dialog never occupies a tile, workspace slot or recovery entry");
            Close();
            m.Command(["selected", slot.ToString(), "move", "2"]); front = sibling; m.Tick(true);
            Open(); m.Tick(true);
            check(Native.Outside(child, m.Screens) && m.Current.Name == "1", "a visible sibling in the same process cannot pull in a departing dialog");
            front = child; m.Tick(true); controller.Invoke(() => { });
            check(Centered() && !Native.Away(owner, m.Screens) && m.Current.Name == "2" && m.Focused?.H == owner,
                "foreground offscreen prompt follows only its own parked window");
            m.Command(["switch", "1"]); m.Tick(true);
            check(m.Current.Name == "1" && Native.Away(owner, m.Screens) && Native.Away(child, m.Screens),
                "leaving a modal workspace hides its prompt and ignores stationary foreground focus");
            front = sibling; m.Tick(true); m.Command(["switch", "2"]); controller.Invoke(() => { });
            check(!Native.Away(child, m.Screens) && !Native.Away(owner, m.Screens), "switching back restores a visible owner and its prompt together");
            Close();
            check(managed.PromptUntil == now + 5000, "a successful modal return starts a fresh five-second rescue interval");
            now += 4200; front = 0;
            // SWP_ASYNCWINDOWPOS is posted to the dialog thread. A separate
            // WinForms Invoke is not an acknowledgement of that move. Observe
            // the actual frame without a second manager tick or clock advance.
            bool Arrived() => SpinWait.SpinUntil(Centered, 500);
            Open(); m.Tick(true);
            check(Arrived(), "a late offscreen prompt is rescued within the five-second return window");
            Close(); now += 799;
            Open(); m.Tick(true);
            check(Arrived() && managed.PromptUntil == now + 1,
                "a second delayed prompt is still rescued at 4999 ms without extending eligibility");
            Close(); now++;
            Open(); m.Tick(true); controller.Invoke(() => { });
            check(Native.Outside(child, m.Screens), "background rescue expires at exactly five seconds");
            front = child; m.Tick(true);
            check(Arrived(), "an explicitly focused prompt remains reachable after passive rescue expires");
            controller.Invoke(() => dialog!.Bounds = new Rectangle(960, 80, 326, 174));
            var partial = Native.Frame(child); m.Tick(true); controller.Invoke(() => { });
            check(Native.Frame(child) == partial, "partially visible dialog retains its user-chosen position");
            Close();
            Open(false); front = child; m.Tick(true); controller.Invoke(() => { });
            check(Native.Outside(child, m.Screens), "a modeless owned window is not a blocking prompt");
            Close();
            Open(true, true); front = child; m.Tick(true); controller.Invoke(() => { });
            check(Native.Outside(child, m.Screens), "owned tool windows stay outside modal rescue");
            Close();
            front = 0; m.Command(["switch", "1"]);
            Store.Atomic(profile.Config, Store.Template + "\n[[rules]]\ntitle = 'Fixture prompt'\naction = 'ignore'\n");
            Open(); front = child; m.Tick(true); controller.Invoke(() => { });
            check(Native.Outside(child, m.Screens) && m.Current.Name == "1", "ignored prompt does not change workspaces or trigger a move");
            front = 0; m.Command(["switch", "2"]); controller.Invoke(() => { });
            check(Native.Outside(child, m.Screens), "ignored prompt stays put when its parent returns");
            Close();
            Store.Atomic(profile.Config, Store.Template.Replace("scratchpad = false", "scratchpad = true"));
            front = owner; m.Tick(true); m.Command(["scratchpad", "mark"]);
            Open(); front = child; m.Tick(true);
            check(Native.Outside(child, m.Screens) && !m.Visible(managed), "an offscreen prompt does not summon hidden Scratchpad content");
            m.Command(["scratchpad", "toggle"]); controller.Invoke(() => { });
            check(Centered() && m.Visible(managed) && managed.Scratch, "summoning Scratchpad brings its offscreen dialog back");
            Close(); front = owner; m.Command(["scratchpad", "mark"]);
            m.Command(["switch", "1"]); front = 0; m.Tick(true);
            using var shown = new ManualResetEventSlim();
            using var ended = new ManualResetEventSlim();
            controller.BeginInvoke(() =>
            {
                using var prompt = new Form
                {
                    StartPosition = FormStartPosition.Manual,
                    ShowInTaskbar = false,
                    Text = "Blocking fixture",
                    FormBorderStyle = FormBorderStyle.FixedDialog,
                    Bounds = outside
                };
                prompt.Shown += (_, _) => { prompt.Bounds = outside; child = prompt.Handle; shown.Set(); };
                prompt.ShowDialog((Form)Control.FromHandle(owner)!);
                ended.Set();
            });
            if (!shown.Wait(3000)) throw new Exception("Modal dialog did not open");
            try
            {
                check(Native.ModalOwner(child) == owner && Native.Outside(child, m.Screens), "native ShowDialog establishes an offscreen modal owner chain");
                m.Command(["switch", "2"]); controller.Invoke(() => { });
                check(Centered() && Native.IsWindowVisible(child) && Native.ModalOwner(child) == owner,
                    "a real modal message loop stays open and usable when the workspace returns");
            }
            finally
            {
                controller.Invoke(() => ((Form?)Control.FromHandle(child))?.Close());
                if (!ended.Wait(3000)) throw new Exception("Modal loop did not end");
            }
            child = 0;
            var other = new Display("MODAL2", new(1300, 50, 900, 600), new(1280, 0, 980, 730));
            m.Displays = () => [screen, other]; m.Tick(true);
            m.Command(["move-workspace", "secondary"]); front = 0;
            m.Command(["switch", "7"]); outside.X = 2700; Open();
            m.Command(["switch", "2"]); controller.Invoke(() => { });
            check(Math.Abs(Native.Frame(child).Center.X - other.Area.Center.X) < 4 && Math.Abs(Native.Frame(child).Center.Y - other.Area.Center.Y) < 4,
                "returning a workspace rescues its dialog on the owning display");
            Close();
            m.Displays = () => [screen]; m.Tick(true);
            front = owner; m.Command(["switch", "2"]); m.Command(["pin"]);
            m.Command(["switch", "1"]); Open(); front = child; m.Tick(true); controller.Invoke(() => { });
            check(Centered() && m.Current.Name == "1" && managed.Pinned && m.Visible(managed),
                "a pinned app rescues a focused dialog without switching to its home workspace");
            Close(); front = owner; m.Command(["pin"]); m.Command(["float"]);
            front = 0; m.Command(["switch", "2"]); Open();
            using (var locked = new FileStream(profile.Recovery, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                m.Command(["pause"]); controller.Invoke(() => { });
                check(Centered() && Native.Frame(owner).Near(saved) && m.Saved.ContainsKey((uint)owner),
                    "pause restores the owner and prompt even when the recovery file cannot retire the record");
            }
            var moved = saved with { X = saved.X + 80 };
            if (!Native.Place(owner, moved)) throw new Exception("Cannot reposition restored owner");
            controller.Invoke(() => dialog!.Bounds = outside);
            now += 1200; m.Tick(true); controller.Invoke(() => { });
            check(Centered() && Native.Frame(owner).Near(moved) && m.Saved.Count == 0 && profile.ReadRecovery().Count == 0,
                "recovery retry catches a late prompt without moving an already restored owner again");
            Close();
            if (!Native.Place(owner, saved)) throw new Exception("Cannot restore prompt fixture");
        }
        finally
        {
            Close();
            if (!m.S.Paused) m.Command(["pause"]);
        }
    }
}
