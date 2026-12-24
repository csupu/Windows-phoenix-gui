using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

// Runs at sign-in with a tray icon. Re-patches Phoenix after Discord updates, and keeps PhoenixReady current.
internal sealed class Watcher : ApplicationContext {
    internal const string StopEvent = @"Local\PhoenixReady.Watch.Stop";
    internal const string InstanceMutex = @"Local\PhoenixReady.Watch";
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(6);

    private readonly NotifyIcon tray;
    private readonly System.Windows.Forms.Timer timer;
    private readonly EventWaitHandle stop;
    private DateTime nextUpdateCheck = DateTime.UtcNow.AddMinutes(2);
    private DateTime nextLook = DateTime.UtcNow.AddSeconds(10);
    private string lastSeen;
    private volatile bool busy;

    internal static int Run() {
        bool first;
        using (Mutex m = new Mutex(true, InstanceMutex, out first)) {
            if (!first) return 0;
            using (EventWaitHandle stop = new EventWaitHandle(false, EventResetMode.AutoReset, StopEvent)) {
                Updater.CleanUp();
                Application.Run(new Watcher(stop));
            }
            m.ReleaseMutex();
        }
        return 0;
    }

    private Watcher(EventWaitHandle stop) {
        this.stop = stop;
        ContextMenuStrip menu = new ContextMenuStrip();
        menu.Items.Add("Open " + App.Name, null, delegate { OpenWindow(""); });
        menu.Items.Add("Quit until next sign-in", null, delegate { ExitThread(); });
        tray = new NotifyIcon { Icon = MainWindow.AppIcon(), Text = App.Name + " is keeping Phoenix patched", ContextMenuStrip = menu, Visible = true };
        tray.DoubleClick += delegate { OpenWindow(""); };
        timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += delegate { Tick(); };
        timer.Start();
    }

    private void Tick() {
        if (stop.WaitOne(0)) { if (!busy) ExitThread(); else stop.Set(); return; }
        if (busy || DateTime.UtcNow < nextLook) return;
        nextLook = DateTime.UtcNow.AddSeconds(60);
        busy = true;
        ThreadPool.QueueUserWorkItem(delegate {
            try { Look(); }
            catch (Exception e) { Log.Write("Background check failed: " + e.Message); }
            finally { busy = false; }
        });
    }

    private void Look() {
        State state = State.Load();
        if (!state.Installed || !(state.KeepPatched || state.AutoUpdate)) { stop.Set(); return; }

        string folder = state.KeepPatched ? Discord.LatestFolder("phoenix") : null;
        if (folder != null) {
            string signature = Discord.Signature(folder);
            bool changed = signature != state.PatchedSignature && signature != state.FailedSignature;
            // Wait for two identical looks, so a half-written Discord update is never patched.
            if (changed && signature == lastSeen) RepatchInChild(folder, signature);
            lastSeen = signature;
        }

        try {
            if (CrashReporter.CollectDiscordCrashes().Count > 0)
                Balloon("Discord Phoenix crashed", "Open " + App.Name + " to see the report.", ToolTipIcon.Warning);
        } catch (Exception e) {
            Log.Write("Windows crash log could not be read: " + e.Message);
        }

        if (state.AutoUpdate && DateTime.UtcNow >= nextUpdateCheck) {
            nextUpdateCheck = DateTime.UtcNow + UpdateEvery;
            UpdateInfo update = Updater.Check();
            if (update != null && !MainWindow.IsOpen()) {
                string file = Updater.Fetch(update);
                tray.Visible = false;
                Updater.ApplyAndRestart(file, "watch --after " + Process.GetCurrentProcess().Id);
                Environment.Exit(0);
            }
        }
    }

    // Patching needs over 500 MB of memory for a moment. A child process gives all of it back.
    private void RepatchInChild(string folder, string signature) {
        Log.Write("Discord updated to " + Path.GetFileName(folder) + ". Patching it.");
        ProcessStartInfo start = new ProcessStartInfo(App.CurrentExe, "repatch --dir \"" + folder + "\"") { UseShellExecute = false };
        int code;
        using (Process p = Process.Start(start)) { p.WaitForExit(); code = p.ExitCode; }
        if (code == Program.Busy) return;
        if (code == 0) {
            Balloon("Phoenix is patched again", Discord.IsRunning() ? "Restart Discord to use it." : "Discord updated, and the patch was put back.", ToolTipIcon.Info);
        } else {
            State.Update(s => s.FailedSignature = signature);
            Balloon("Phoenix could not be patched", "This Discord update is not supported yet. Open " + App.Name + " for details.", ToolTipIcon.Warning);
        }
    }

    private void Balloon(string title, string text, ToolTipIcon icon) {
        tray.ShowBalloonTip(8000, title, text, icon);
    }

    private static void OpenWindow(string arguments) {
        Process.Start(new ProcessStartInfo(App.CurrentExe, arguments) { UseShellExecute = false });
    }

    protected override void ExitThreadCore() {
        timer.Stop();
        tray.Visible = false;
        tray.Dispose();
        base.ExitThreadCore();
    }
}
