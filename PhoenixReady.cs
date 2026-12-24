using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

// One-click installer/restore utility built on the PE/x64 evaluator patcher in PhoenixEvalPatch.cs.
internal static class PhoenixReady {
    private static string DiscordRoot() {
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");
    }

    private static ulong VersionKey(string name) {
        Match m = Regex.Match(name, @"(\d+)\.(\d+)\.(\d+)$");
        if (!m.Success) return 0;
        ulong a, b, c;
        if (!ulong.TryParse(m.Groups[1].Value, out a) || !ulong.TryParse(m.Groups[2].Value, out b) ||
            !ulong.TryParse(m.Groups[3].Value, out c)) return 0;
        return (a << 40) | (b << 20) | c;
    }

    private static string LatestFolder(string root, string prefix) {
        string best = null;
        ulong bestKey = 0;
        if (!Directory.Exists(root)) return null;
        foreach (string dir in Directory.GetDirectories(root, prefix + "-*")) {
            ulong key = VersionKey(Path.GetFileName(dir));
            if (key > bestKey) { bestKey = key; best = dir; }
        }
        if (best == null) {
            foreach (string dir in Directory.GetDirectories(root, prefix + "-*"))
                if (best == null || Directory.GetLastWriteTimeUtc(dir) > Directory.GetLastWriteTimeUtc(best)) best = dir;
        }
        return best;
    }

    private static int StopDiscordProcesses(string root) {
        int killed = 0;
        List<Process> targets = new List<Process>();
        foreach (Process p in Process.GetProcesses()) {
            if (p.Id == Process.GetCurrentProcess().Id) continue;
            try {
                string path = p.MainModule.FileName;
                if (!string.IsNullOrEmpty(path) && path.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                    targets.Add(p);
            } catch (Exception) { }
        }
        foreach (Process p in targets) {
            try { p.Kill(); killed++; } catch (Exception) { }
        }
        if (killed > 0) {
            for (int i = 0; i < 20; i++) {
                bool alive = false;
                foreach (Process p in targets) {
                    try { if (!p.HasExited) { alive = true; break; } } catch (Exception) { }
                }
                if (!alive) break;
                Thread.Sleep(500);
            }
            Console.WriteLine("Closed " + killed + " Discord process(es).");
        }
        foreach (Process p in targets) p.Dispose();
        return killed;
    }

    private static void SetDistribution(string root, string distribution) {
        string path = Path.Combine(root, "launcher_settings.toml");
        string text = File.Exists(path) ? File.ReadAllText(path) : "";
        string line = "distribution = \"" + distribution + "\"";
        if (Regex.IsMatch(text, @"(?m)^\s*distribution\s*=\s*""[^""]*""\s*$"))
            text = Regex.Replace(text, @"(?m)^\s*distribution\s*=\s*""[^""]*""\s*$", line);
        else
            text = (text.Length > 0 && !text.EndsWith("\n") ? text + "\n" : text) + line + "\n";
        File.WriteAllText(path, text, new UTF8Encoding(false));
        Console.WriteLine("launcher_settings.toml -> " + line);
    }

    private static void SetShortcut(string root, string phoenixDir, bool toPhoenix) {
        string lnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Discord.lnk");
        if (!File.Exists(lnk)) return;
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;
        object shell = Activator.CreateInstance(shellType);
        try {
            object shortcut = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                                                     new object[] { lnk });
            Type t = shortcut.GetType();
            string target, workdir, args;
            if (toPhoenix) {
                target = Path.Combine(phoenixDir, "Discord.exe");
                workdir = phoenixDir;
                args = "";
            } else {
                target = Path.Combine(root, "Discord.exe");
                string app = LatestFolder(root, "app");
                workdir = app ?? Path.Combine(root, "app-1.0.9275");
                args = "--processStart Discord.exe";
            }
            t.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, new object[] { target });
            t.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, shortcut, new object[] { workdir });
            t.InvokeMember("Arguments", BindingFlags.SetProperty, null, shortcut, new object[] { args });
            string icon = Path.Combine(root, "app.ico");
            if (File.Exists(icon)) t.InvokeMember("IconLocation", BindingFlags.SetProperty, null, shortcut,
                                                 new object[] { icon + ",0" });
            t.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, new object[0]);
            Console.WriteLine("Desktop shortcut -> " + target);
        } catch (Exception e) {
            Console.WriteLine("Shortcut update skipped: " + e.Message);
        } finally {
            if (shell is IDisposable) ((IDisposable)shell).Dispose();
        }
    }

    private static void Install(string folder, bool stopProcs, bool changeDist, bool changeShortcut, bool launch) {
        string exe = Path.Combine(folder, "Discord.exe");
        if (!File.Exists(exe)) throw new InvalidDataException("Discord.exe not found in " + folder);
        string orig = exe + ".orig";

        Console.WriteLine("Image: " + exe);
        byte[] original = File.ReadAllBytes(exe);
        int count;
        byte[] patched = PhoenixEvalPatch.PatchBytes(original, true, out count);
        if (count == 0) Console.WriteLine("Evaluators already patched.");

        if (stopProcs) StopDiscordProcesses(DiscordRoot());
        if (!File.Exists(orig)) {
            File.WriteAllBytes(orig, original);
            Console.WriteLine("Backup written: " + orig);
        } else {
            Console.WriteLine("Existing backup kept: " + orig);
        }
        if (count > 0) {
            string tmp = exe + ".ready.tmp";
            File.WriteAllBytes(tmp, patched);
            File.Copy(tmp, exe, true);
            File.Delete(tmp);
            Console.WriteLine("Patched " + count + " evaluator(s).");
        }
        int verify;
        PhoenixEvalPatch.PatchBytes(File.ReadAllBytes(exe), false, out verify);
        Console.WriteLine("Verify: " + (verify == 0 ? "OK (all evaluators patched)" : "FAILED (" + verify + " unpatched)"));
        if (verify != 0) throw new InvalidDataException("Patch verification failed.");

        string root = DiscordRoot();
        if (changeDist) SetDistribution(root, "phoenix");
        if (changeShortcut) SetShortcut(root, folder, true);
        if (launch) {
            Process.Start(exe);
            Console.WriteLine("Launched " + exe);
        }
    }

    private static void Restore(string folder, bool stopProcs, bool changeDist, bool changeShortcut) {
        string exe = Path.Combine(folder, "Discord.exe");
        string orig = exe + ".orig";
        if (!File.Exists(orig)) throw new InvalidDataException("Backup not found: " + orig);
        if (stopProcs) StopDiscordProcesses(DiscordRoot());
        File.Copy(orig, exe, true);
        int unpatched;
        PhoenixEvalPatch.PatchBytes(File.ReadAllBytes(exe), false, out unpatched);
        Console.WriteLine("Restored original binary (" + unpatched + " evaluator(s) unpatched).");
        string root = DiscordRoot();
        if (changeDist) SetDistribution(root, "app");
        if (changeShortcut) SetShortcut(root, folder, false);
    }

    private static void Check(string folder) {
        string exe = Path.Combine(folder, "Discord.exe");
        if (!File.Exists(exe)) throw new InvalidDataException("Discord.exe not found in " + folder);
        int count;
        PhoenixEvalPatch.PatchBytes(File.ReadAllBytes(exe), false, out count);
        Console.WriteLine("Status: " + (count == 0 ? "patched" : count + " evaluator(s) unpatched"));
    }

    private static int Main(string[] args) {
        string command = "install";
        string explicitDir = null;
        bool stopProcs = true, changeDist = true, changeShortcut = true, launch = true;
        for (int i = 0; i < args.Length; i++) {
            string a = args[i];
            if (a == "--dir" && i + 1 < args.Length) explicitDir = args[++i];
            else if (a == "--no-processes") stopProcs = false;
            else if (a == "--no-distribution") changeDist = false;
            else if (a == "--no-shortcut") changeShortcut = false;
            else if (a == "--no-launch") launch = false;
            else if (a == "install" || a == "restore" || a == "check" || a == "help") command = a;
            else {
                Console.Error.WriteLine("Unknown argument: " + a);
                return 1;
            }
        }
        if (command == "help") {
            Console.WriteLine("PhoenixReady - one-click Phoenix evaluator patch installer");
            Console.WriteLine();
            Console.WriteLine("  PhoenixReady.exe [install|restore|check] [options]");
            Console.WriteLine();
            Console.WriteLine("  install   Patch the latest phoenix-* client, close Discord, back up,");
            Console.WriteLine("            set distribution/shortcut, and launch it.");
            Console.WriteLine("  restore   Restore Discord.exe.orig and switch back to the app client.");
            Console.WriteLine("  check     Read-only evaluator status report.");
            Console.WriteLine("  --dir <folder>      Target a specific version folder.");
            Console.WriteLine("  --no-processes      Do not close Discord processes.");
            Console.WriteLine("  --no-distribution   Do not edit launcher_settings.toml.");
            Console.WriteLine("  --no-shortcut       Do not edit the desktop shortcut.");
            Console.WriteLine("  --no-launch         Do not start the client after install.");
            return 0;
        }
        int result;
        try {
            string folder = explicitDir ?? LatestFolder(DiscordRoot(), "phoenix");
            if (folder == null) throw new InvalidDataException("No phoenix-* folder found under " + DiscordRoot());
            Console.WriteLine("Target folder: " + folder);
            if (command == "check") Check(folder);
            else if (command == "restore") Restore(folder, stopProcs, changeDist, changeShortcut);
            else Install(folder, stopProcs, changeDist, changeShortcut, launch);
            result = 0;
        } catch (Exception e) {
            Console.Error.WriteLine("ERROR: " + e.Message);
            result = 2;
        }
        if (args.Length == 0) {
            Console.WriteLine();
            Console.WriteLine("Press Enter to close this window...");
            Console.ReadLine();
        }
        return result;
    }
}
