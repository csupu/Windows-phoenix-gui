using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32;

// The complete install, restore and uninstall flows shared by the window, the command line and the background process.
internal static class Installer {
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + App.Name;

    private static string StartMenuLink {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), App.Name + ".lnk"); }
    }

    // One patch, restore or update at a time, across every PhoenixReady process.
    internal static T Exclusive<T>(Func<T> work) {
        using (Mutex m = new Mutex(false, @"Local\PhoenixReady.Work")) {
            bool held;
            try { held = m.WaitOne(0); } catch (AbandonedMutexException) { held = true; }
            if (!held) throw new PatchException("PhoenixReady is already working in the background. Try again in a minute.");
            try { return work(); } finally { m.ReleaseMutex(); }
        }
    }

    internal static void Install(string folder, bool launch) {
        Exclusive<bool>(() => {
            string target = folder ?? Discord.LatestFolder("phoenix");
            if (target == null)
                throw new PatchException("Phoenix is not on this PC yet. In Discord, look for the Phoenix option in Settings, " +
                                         "or use Get Phoenix, then try again.");
            Log.Write("Target: " + target);
            Discord.Close();
            Discord.Patch(target);
            bool vencord = Discord.HasVencord();
            State.Update(s => s.Vencord = vencord);
            if (vencord) Log.Write("Vencord found. It stays in regular Discord, and Phoenix gets its own shortcuts.");
            Discord.Connect(target, vencord);
            Register();
            if (launch) Discord.Launch(target);
            return true;
        });
    }

    // Background re-patch after a Discord update. Never closes Discord.
    internal static int Repatch(string folder) {
        return Exclusive<int>(() => {
            int count = Discord.Patch(folder);
            if (State.Load().Vencord || Discord.HasVencord()) {
                State.Update(s => s.Vencord = true);
                Discord.Connect(folder, true);
            } else {
                Discord.PointShortcutsAt(folder);
            }
            return count;
        });
    }

    internal static void Restore(string folder, bool launch) {
        Exclusive<bool>(() => {
            string target = folder ?? Discord.LatestFolder("phoenix");
            State.Update(s => s.Installed = false); // Stops the background process from patching again.
            SetAutoStart(false);
            if (target != null) {
                Discord.Close();
                Discord.Unpatch(target);
            }
            string previous = State.Load().PreviousDistribution;
            Discord.SetDistribution(string.IsNullOrEmpty(previous) ? "app" : previous);
            Discord.RestoreShortcuts();
            Discord.RemovePhoenixShortcuts();
            State.Update(s => s.Vencord = false);
            if (launch) {
                string launcher = Path.Combine(App.DiscordRoot, "Discord.exe");
                if (File.Exists(launcher)) Process.Start(launcher);
            }
            return true;
        });
    }

    // Asks Discord's own launcher to fetch Phoenix, then waits for the download to finish.
    internal static void GetPhoenix() {
        string launcher = Path.Combine(App.DiscordRoot, "Discord.exe");
        if (!File.Exists(launcher)) throw new PatchException("Discord is not installed. Install it from discord.com/download first.");
        Discord.Close();
        Discord.SetDistribution("phoenix");
        Process.Start(launcher);
        Log.Write("Waiting for Discord to download Phoenix...");
        string last = null;
        for (int i = 0; i < 60; i++) {
            Thread.Sleep(5000);
            string folder = Discord.LatestFolder("phoenix");
            string signature = folder == null ? null : Discord.Signature(folder);
            if (signature != null && signature == last) { Log.Write("Downloaded " + Path.GetFileName(folder)); return; }
            last = signature;
        }
        throw new PatchException("Discord did not download Phoenix within 5 minutes. Your account or region may not have it yet.");
    }

    // ---- this program ---------------------------------------------------------------------------------------

    private static void Register() {
        Directory.CreateDirectory(App.DataDir);
        if (!App.RunningInstalledCopy) {
            StopBackground();
            Updater.ReplaceFile(App.InstalledExe, App.CurrentExe, true);
        }
        Shortcut.Write(new ShortcutBackup {
            Path = StartMenuLink, Target = App.InstalledExe, Arguments = "", WorkingDirectory = App.DataDir,
            Icon = App.InstalledExe + ",0"
        });
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(UninstallKey)) {
            k.SetValue("DisplayName", App.Name);
            k.SetValue("DisplayVersion", App.Version);
            k.SetValue("DisplayIcon", App.InstalledExe);
            k.SetValue("Publisher", App.Repo);
            k.SetValue("URLInfoAbout", App.RepoUrl);
            k.SetValue("InstallLocation", App.DataDir);
            k.SetValue("UninstallString", "\"" + App.InstalledExe + "\" uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        }
        State s = State.Update(x => x.Installed = true);
        ApplyBackgroundSetting(s);
    }

    // True when the installed copy is in place and at least as new as this one.
    internal static bool IsSetUp() {
        if (!State.Load().Installed || !File.Exists(App.InstalledExe)) return false;
        Version installed;
        return App.RunningInstalledCopy ||
               Version.TryParse(FileVersionInfo.GetVersionInfo(App.InstalledExe).FileVersion, out installed) &&
               installed >= new Version(App.Version + ".0");
    }

    internal static void ApplyBackgroundSetting(State s) {
        bool wanted = s.Installed && (s.KeepPatched || s.AutoUpdate);
        SetAutoStart(wanted);
        if (wanted) Process.Start(new ProcessStartInfo(App.InstalledExe, "watch") { UseShellExecute = false });
    }

    private static void SetAutoStart(bool on) {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) {
            if (on) k.SetValue(App.Name, "\"" + App.InstalledExe + "\" watch");
            else k.DeleteValue(App.Name, false);
        }
    }

    internal static void StopBackground() {
        EventWaitHandle stop;
        if (!EventWaitHandle.TryOpenExisting(Watcher.StopEvent, out stop)) return;
        using (stop) stop.Set();
        for (int i = 0; i < 50; i++) {
            Mutex m;
            if (!Mutex.TryOpenExisting(Watcher.InstanceMutex, out m)) return;
            m.Dispose();
            Thread.Sleep(100);
        }
    }

    internal static void Uninstall() {
        Restore(null, false);
        StopBackground();
        if (File.Exists(StartMenuLink)) File.Delete(StartMenuLink);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        // A program cannot delete itself while it runs, so a short-lived shell does it after we exit.
        Process.Start(new ProcessStartInfo("cmd.exe",
            "/d /c ping -n 4 127.0.0.1 >nul & rd /s /q \"" + App.DataDir + "\"") {
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath()
        });
    }
}
