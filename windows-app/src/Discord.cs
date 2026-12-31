using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal enum PatchStatus { NotFound, Unpatched, Patched, Unsupported }

internal sealed class DiscordInfo {
    public PatchStatus Status;
    public string Folder;
    public string Message;
    public bool HasBackup;
    public string Build { get { return Folder == null ? "" : Path.GetFileName(Folder); } }
}

// Everything that touches the Discord installation.
internal static class Discord {
    private const string Exe = "Discord.exe";

    // ---- locating -------------------------------------------------------------------------------------------

    internal static string LatestFolder(string prefix) {
        if (!Directory.Exists(App.DiscordRoot)) return null;
        string best = null;
        Version bestVersion = null;
        foreach (string dir in Directory.GetDirectories(App.DiscordRoot, prefix + "-*")) {
            Version v;
            if (!Version.TryParse(Path.GetFileName(dir).Substring(prefix.Length + 1), out v)) continue;
            if (!File.Exists(Path.Combine(dir, Exe))) continue;
            if (bestVersion == null || v > bestVersion) { bestVersion = v; best = dir; }
        }
        return best;
    }

    // Changes whenever Discord replaces the program, including in place.
    internal static string Signature(string folder) {
        FileInfo f = new FileInfo(Path.Combine(folder, Exe));
        return f.FullName.ToLowerInvariant() + "|" + f.Length + "|" + f.LastWriteTimeUtc.Ticks;
    }

    internal static DiscordInfo Inspect(string folder) {
        DiscordInfo info = new DiscordInfo { Folder = folder ?? LatestFolder("phoenix") };
        if (info.Folder == null || !File.Exists(Path.Combine(info.Folder, Exe))) {
            info.Folder = null;
            info.Status = PatchStatus.NotFound;
            info.Message = "No Phoenix build was found in " + App.DiscordRoot;
            return info;
        }
        string exe = Path.Combine(info.Folder, Exe);
        info.HasBackup = File.Exists(exe + ".orig");
        // Reading the 500+ MB program is only needed when it has changed since the last look.
        string signature = Signature(info.Folder);
        State known = State.Load();
        if (signature == known.PatchedSignature || signature == known.UnpatchedSignature) {
            info.Status = signature == known.PatchedSignature ? PatchStatus.Patched : PatchStatus.Unpatched;
            return info;
        }
        Log.Write("Checking " + info.Build);
        try {
            info.Status = PatchEngine.Scan(File.ReadAllBytes(exe)).TrueForAll(e => e.Patched)
                ? PatchStatus.Patched : PatchStatus.Unpatched;
            bool patched = info.Status == PatchStatus.Patched;
            State.Update(s => { if (patched) s.PatchedSignature = signature; else s.UnpatchedSignature = signature; });
        } catch (PatchException e) {
            info.Status = PatchStatus.Unsupported;
            info.Message = e.Message;
        }
        return info;
    }

    // ---- patching -------------------------------------------------------------------------------------------

    // Writes the patched program beside the original, checks it, then swaps the two by renaming. Windows allows a
    // running program to be renamed, so this also works while Discord is open; it takes effect on the next start.
    internal static int Patch(string folder) {
        string exe = Path.Combine(folder, Exe), orig = exe + ".orig", next = exe + ".new";
        CleanUp(folder);
        string before = Signature(folder);
        byte[] image = File.ReadAllBytes(exe);
        List<Evaluator> evaluators = PatchEngine.Scan(image);
        bool clean = evaluators.TrueForAll(e => !e.Patched);
        int count = PatchEngine.Apply(image, evaluators);
        ExperimentsEntry page = Experiments(image);
        bool show = State.Load().Experiments;
        if (page == null && show) Log.Write("The Experiments page is not available in this Phoenix build. The rest still works.");
        if (page != null && page.Patched) clean = false;
        if (page != null && page.Patched != show) {
            byte[] bytes = show ? page.Visible : OriginalBytes(orig, image, evaluators, page);
            if (bytes != null) {
                Array.Copy(bytes, 0, image, page.FileOffset, bytes.Length);
                page.Patched = show;
                count++;
            }
        }
        if (count == 0) {
            Log.Write("Already patched.");
        } else {
            long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))).AvailableFreeSpace;
            if (free < image.LongLength + (64L << 20))
                throw new PatchException("Not enough disk space. PhoenixReady needs " + (image.LongLength >> 20) + " MB free.");
            try {
                File.WriteAllBytes(next, image);
                VerifyWritten(next, image);
                if (Signature(folder) != before)
                    throw new PatchException("Discord updated itself while it was being patched. Try again in a minute.");
                // Only a fully unpatched program is a valid backup. A leftover from an older build is replaced.
                string aside = clean ? orig : exe + ".old-" + DateTime.UtcNow.Ticks;
                if (clean && File.Exists(orig)) DeleteOrMoveAside(orig, exe);
                Swap(exe, next, aside);
            } finally {
                TryDelete(next);
            }
            Log.Write("Made " + count + " change(s) and verified the result.");
            Log.Write(clean ? "Original kept as " + Path.GetFileName(orig) + "."
                      : File.Exists(orig) ? "The original from the first install is still kept."
                            : "Discord was already patched by another tool, so there is no clean backup.");
        }
        List<string> rvas = new List<string>();
        foreach (Evaluator e in evaluators) rvas.Add("0x" + e.Rva.ToString("X"));
        string signature = Signature(folder);
        State.Update(s => {
            s.PatchedSignature = signature;
            s.FailedSignature = null;
            s.ExperimentsShown = page != null && page.Patched;
            s.PatchedRvas = string.Join(",", rvas.ToArray());
            s.PatchedAtUtc = DateTime.UtcNow.ToString("o");
        });
        CleanUp(folder);
        return count;
    }

    internal static void Unpatch(string folder) {
        string exe = Path.Combine(folder, Exe), orig = exe + ".orig";
        CleanUp(folder);
        byte[] image = File.ReadAllBytes(exe);
        List<Evaluator> evaluators;
        try { evaluators = PatchEngine.Scan(image); }
        catch (PatchException) { Log.Write("This Discord build was not patched."); return; }
        if (evaluators.TrueForAll(e => !e.Patched)) {
            Log.Write("Discord is already the original.");
        } else {
            if (!File.Exists(orig))
                throw new PatchException("There is no backup of the original Discord.exe. Reinstall Discord to get it back.");
            if (!IsBackupOf(orig, image, evaluators))
                throw new PatchException("The backup does not match the installed Discord build, so it was not restored. " +
                                         "Reinstall Discord to get the original back.");
            Swap(exe, orig, exe + ".old-" + DateTime.UtcNow.Ticks);
            Log.Write("Original Discord.exe restored.");
        }
        State.Update(s => s.PatchedSignature = null);
        CleanUp(folder);
    }

    private static ExperimentsEntry Experiments(byte[] image) {
        try { return PatchEngine.FindExperiments(image); }
        catch (PatchException e) { Log.Write("  " + e.Message); return null; }
    }

    // What the backup holds where the Experiments page was switched on, or null without a matching backup.
    private static byte[] OriginalBytes(string orig, byte[] image, List<Evaluator> evaluators, ExperimentsEntry page) {
        if (!File.Exists(orig) || !IsBackupOf(orig, image, evaluators)) {
            Log.Write("The Experiments page stays on, because there is no matching original to copy from.");
            return null;
        }
        using (FileStream s = File.OpenRead(orig)) {
            byte[] bytes = new byte[page.Visible.Length];
            s.Position = page.FileOffset;
            return s.Read(bytes, 0, bytes.Length) == bytes.Length ? bytes : null;
        }
    }

    // True when the two files differ only inside the patched bytes, and the backup itself is unpatched.
    private static bool IsBackupOf(string orig, byte[] image, List<Evaluator> evaluators) {
        byte[] backup = File.ReadAllBytes(orig);
        if (backup.Length != image.Length) return false;
        foreach (Evaluator e in evaluators) {
            bool same = true;
            for (int i = 0; i < PatchEngine.ReturnTrue.Length; i++) {
                same &= backup[e.FileOffset + i] == PatchEngine.ReturnTrue[i];
                backup[e.FileOffset + i] = image[e.FileOffset + i];
            }
            if (same) return false;
        }
        ExperimentsEntry page = Experiments(image);
        if (page != null) Array.Copy(image, page.FileOffset, backup, page.FileOffset, page.Visible.Length);
        for (int i = 0; i < image.Length; i++) if (backup[i] != image[i]) return false;
        return true;
    }

    private static void VerifyWritten(string path, byte[] expected) {
        using (FileStream s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20)) {
            if (s.Length != expected.LongLength) throw new IOException("The patched file was not written completely.");
            byte[] buffer = new byte[1 << 20];
            int at = 0, n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0) {
                for (int i = 0; i < n; i++)
                    if (buffer[i] != expected[at + i]) throw new IOException("The patched file did not verify.");
                at += n;
            }
        }
    }

    private static void Swap(string current, string replacement, string aside) {
        File.Move(current, aside);
        try {
            File.Move(replacement, current);
        } catch (Exception) {
            File.Move(aside, current);
            throw;
        }
    }

    private static void DeleteOrMoveAside(string path, string exe) {
        if (!TryDelete(path)) File.Move(path, exe + ".old-" + DateTime.UtcNow.Ticks);
    }

    private static bool TryDelete(string path) {
        try { File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    // Removes files set aside while Discord was still running them.
    private static void CleanUp(string folder) {
        foreach (string f in Directory.GetFiles(folder, Exe + ".old-*")) TryDelete(f);
        TryDelete(Path.Combine(folder, Exe + ".new"));
    }

    // ---- processes ------------------------------------------------------------------------------------------

    private static List<Process> Running() {
        // The trailing separator keeps DiscordPTB, DiscordCanary and similar folders out.
        string prefix = App.DiscordRoot.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        List<Process> found = new List<Process>();
        int self = Process.GetCurrentProcess().Id;
        foreach (Process p in Process.GetProcesses()) {
            try {
                if (p.Id != self && p.MainModule.FileName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) {
                    found.Add(p);
                    continue;
                }
            } catch (Exception) { } // System processes, and ones that have already exited, cannot be read.
            p.Dispose();
        }
        return found;
    }

    internal static bool IsRunning() {
        List<Process> running = Running();
        foreach (Process p in running) p.Dispose();
        return running.Count > 0;
    }

    internal static void Close() {
        List<Process> running = Running();
        if (running.Count == 0) return;
        foreach (Process p in running) {
            try { p.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { }
        }
        foreach (Process p in running) {
            try { p.WaitForExit(5000); } catch (Exception) { }
            p.Dispose();
        }
        if (IsRunning()) throw new PatchException("Discord could not be closed. Quit it from the system tray and try again.");
        Log.Write("Closed Discord.");
    }

    internal static void Launch(string folder) {
        Process.Start(new ProcessStartInfo(Path.Combine(folder, Exe)) { WorkingDirectory = folder, UseShellExecute = true });
        Log.Write("Started Discord.");
    }

    // ---- launcher settings ----------------------------------------------------------------------------------

    private static readonly Regex DistributionLine =
        new Regex(@"(?m)^[ \t]*distribution[ \t]*=[ \t]*""([^""\r\n]*)""[^\r\n]*");

    // `distribution` is a top-level TOML key, so it must stay above the first [table].
    internal static string EditDistribution(string toml, string value, out string previous) {
        Match table = Regex.Match(toml, @"(?m)^[ \t]*\[");
        int split = table.Success ? table.Index : toml.Length;
        string top = toml.Substring(0, split), rest = toml.Substring(split);
        Match m = DistributionLine.Match(top);
        previous = m.Success ? m.Groups[1].Value : null;
        string line = "distribution = \"" + value + "\"";
        if (m.Success) return top.Substring(0, m.Index) + line + top.Substring(m.Index + m.Length) + rest;
        return line + "\n" + toml;
    }

    internal static void SetDistribution(string value) {
        string path = Path.Combine(App.DiscordRoot, "launcher_settings.toml");
        string old = File.Exists(path) ? File.ReadAllText(path) : "", previous;
        string updated = EditDistribution(old, value, out previous);
        if (updated == old) return;
        File.WriteAllText(path, updated, new UTF8Encoding(false));
        if (value == "phoenix") State.Update(s => s.PreviousDistribution = previous);
        Log.Write("Discord launcher set to " + value + ".");
    }

    // ---- Vencord --------------------------------------------------------------------------------------------

    // Vencord only runs in regular (Electron) Discord. It moves the original app.asar to _app.asar, and its own
    // installer uses the same test. Discord updates drop it until it is repaired, so callers remember the answer.
    internal static bool HasVencord() {
        string app = LatestFolder("app");
        return app != null && File.Exists(Path.Combine(app, "resources", "_app.asar"));
    }

    // With Vencord, both clients stay usable: the usual shortcuts and launcher keep opening regular Discord, and
    // Phoenix gets its own. Vencord resets the launcher to regular Discord on every start, so sharing it would fail.
    internal static void Connect(string folder, bool vencord) {
        if (vencord) {
            RestoreShortcuts();
            SelectRegular();
            AddPhoenixShortcuts(folder);
        } else {
            RemovePhoenixShortcuts();
            SetDistribution("phoenix");
            PointShortcutsAt(folder);
        }
    }

    internal static void SelectRegular() {
        string path = Path.Combine(App.DiscordRoot, "launcher_settings.toml"), current;
        if (!File.Exists(path)) return;
        EditDistribution(File.ReadAllText(path), "app", out current);
        if (current == "phoenix") SetDistribution("app");
    }

    internal static void LaunchRegular() {
        string launcher = Path.Combine(App.DiscordRoot, Exe);
        if (!File.Exists(launcher)) throw new PatchException("Regular Discord was not found.");
        Close(); // Running both clients at once is untested, so only one runs at a time.
        SelectRegular();
        Process.Start(new ProcessStartInfo(launcher) { WorkingDirectory = App.DiscordRoot, UseShellExecute = true });
        Log.Write("Started regular Discord.");
    }

    private static IEnumerable<string> PhoenixShortcuts() {
        yield return Path.Combine(App.DesktopDir, "Discord Phoenix.lnk");
        yield return Path.Combine(App.ProgramsDir, "Discord Phoenix.lnk");
    }

    internal static void AddPhoenixShortcuts(string folder) {
        foreach (string path in PhoenixShortcuts()) {
            try {
                string icon = Path.Combine(folder, "app.ico");
                Shortcut.Write(new ShortcutBackup {
                    Path = path, Target = Path.Combine(folder, Exe), Arguments = "", WorkingDirectory = folder,
                    Icon = File.Exists(icon) ? icon + ",0" : null
                });
                Log.Write("Added shortcut " + path);
            } catch (Exception e) {
                Log.Write("Shortcut skipped (" + Path.GetFileName(path) + "): " + e.Message);
            }
        }
    }

    internal static void RemovePhoenixShortcuts() {
        foreach (string path in PhoenixShortcuts()) if (File.Exists(path)) TryDelete(path);
    }

    // ---- shortcuts ------------------------------------------------------------------------------------------

    private static IEnumerable<string> DiscordShortcuts() {
        yield return Path.Combine(App.DesktopDir, "Discord.lnk");
        yield return Path.Combine(App.ProgramsDir, "Discord Inc", "Discord.lnk");
    }

    // Discord's own launcher can put the original program back, so shortcuts open the patched build directly.
    internal static void PointShortcutsAt(string folder) {
        foreach (string path in DiscordShortcuts()) {
            if (!File.Exists(path)) continue;
            try {
                ShortcutBackup current = Shortcut.Read(path);
                string target = Path.Combine(folder, Exe);
                if (string.Equals(current.Target, target, StringComparison.OrdinalIgnoreCase)) continue;
                State.Update(s => {
                    if (!s.Shortcuts.Exists(b => b.Path == path)) s.Shortcuts.Add(current);
                });
                string icon = Path.Combine(folder, "app.ico");
                Shortcut.Write(new ShortcutBackup {
                    Path = path, Target = target, Arguments = "", WorkingDirectory = folder,
                    Icon = File.Exists(icon) ? icon + ",0" : current.Icon
                });
                Log.Write("Updated shortcut " + path);
            } catch (Exception e) {
                Log.Write("Shortcut skipped (" + Path.GetFileName(path) + "): " + e.Message);
            }
        }
    }

    internal static void RestoreShortcuts() {
        foreach (ShortcutBackup b in State.Load().Shortcuts) {
            try {
                if (File.Exists(b.Path)) { Shortcut.Write(b); Log.Write("Restored shortcut " + b.Path); }
            } catch (Exception e) {
                Log.Write("Shortcut skipped (" + Path.GetFileName(b.Path) + "): " + e.Message);
            }
        }
        State.Update(s => s.Shortcuts.Clear());
    }
}

internal static class Shortcut {
    private static object Open(string path) {
        Type shell = Type.GetTypeFromProgID("WScript.Shell", true);
        return shell.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, Activator.CreateInstance(shell),
                                  new object[] { path });
    }

    private static string Get(object link, string name) {
        return (string)link.GetType().InvokeMember(name, BindingFlags.GetProperty, null, link, null);
    }

    private static void Set(object link, string name, string value) {
        link.GetType().InvokeMember(name, BindingFlags.SetProperty, null, link, new object[] { value ?? "" });
    }

    internal static ShortcutBackup Read(string path) {
        object link = Open(path);
        return new ShortcutBackup {
            Path = path, Target = Get(link, "TargetPath"), Arguments = Get(link, "Arguments"),
            WorkingDirectory = Get(link, "WorkingDirectory"), Icon = Get(link, "IconLocation")
        };
    }

    internal static void Write(ShortcutBackup s) {
        object link = Open(s.Path);
        Set(link, "TargetPath", s.Target);
        Set(link, "Arguments", s.Arguments);
        Set(link, "WorkingDirectory", s.WorkingDirectory);
        if (!string.IsNullOrEmpty(s.Icon) && !s.Icon.StartsWith(",")) Set(link, "IconLocation", s.Icon);
        link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
    }
}
