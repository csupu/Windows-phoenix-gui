using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

[assembly: AssemblyTitle("PhoenixReady")]
[assembly: AssemblyProduct("PhoenixReady")]
[assembly: AssemblyDescription("PhoenixReady for Windows")]
[assembly: AssemblyVersion(App.Version + ".0")]
[assembly: AssemblyFileVersion(App.Version + ".0")]

internal static class App {
    internal const string Name = "PhoenixReady";
    internal const string Version = "1.3.0";

    // GitHub repository that publishes releases (updates) and receives crash reports.
    internal const string Repo = "OxygenTech019/PhoenixEvalPatch";

    internal static string RepoUrl { get { return "https://github.com/" + Repo; } }

    // Tests point these at throwaway folders.
    internal static string DataDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Name);
    internal static string DiscordRoot =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Discord");

    internal static string DesktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    internal static string ProgramsDir = Environment.GetFolderPath(Environment.SpecialFolder.Programs);

    internal static string InstalledExe { get { return Path.Combine(DataDir, Name + ".exe"); } }
    internal static string CurrentExe { get { return Assembly.GetExecutingAssembly().Location; } }

    internal static bool RunningInstalledCopy {
        get { return string.Equals(Path.GetFullPath(CurrentExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase); }
    }
}

// Keeps recent lines for crash reports, writes them to disk, and forwards them to the window or console.
internal static class Log {
    private const int Keep = 200;
    private static readonly object Gate = new object();
    private static readonly Queue<string> Lines = new Queue<string>();
    internal static event Action<string> Written;

    internal static void Write(string line) {
        lock (Gate) {
            Lines.Enqueue(line);
            while (Lines.Count > Keep) Lines.Dequeue();
            try {
                Directory.CreateDirectory(App.DataDir);
                string path = Path.Combine(App.DataDir, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) {
                    File.Copy(path, path + ".old", true);
                    File.Delete(path);
                }
                File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss ") + line + Environment.NewLine);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) { }
        }
        Action<string> handler = Written;
        if (handler != null) handler(line);
    }

    internal static string Recent() {
        lock (Gate) return string.Join(Environment.NewLine, Lines.ToArray());
    }
}

internal sealed class ShortcutBackup {
    public string Path { get; set; }
    public string Target { get; set; }
    public string Arguments { get; set; }
    public string WorkingDirectory { get; set; }
    public string Icon { get; set; }
}

// Settings and the information needed to undo the install.
internal sealed class State {
    public bool Installed { get; set; }
    public bool KeepPatched { get; set; }
    public bool AutoUpdate { get; set; }
    public string PatchedSignature { get; set; }
    public string FailedSignature { get; set; }
    public string UnpatchedSignature { get; set; }
    public string PatchedRvas { get; set; }
    public string PatchedAtUtc { get; set; }
    public bool Experiments { get; set; }
    public bool ExperimentsShown { get; set; }
    public bool Vencord { get; set; }
    public string PreviousDistribution { get; set; }
    public string LastSeenReport { get; set; }
    public List<ShortcutBackup> Shortcuts { get; set; }

    public State() {
        KeepPatched = true;
        AutoUpdate = true;
        Shortcuts = new List<ShortcutBackup>();
    }

    private static string FilePath { get { return Path.Combine(App.DataDir, "state.json"); } }

    internal static State Load() {
        try {
            if (File.Exists(FilePath)) {
                State s = new JavaScriptSerializer().Deserialize<State>(File.ReadAllText(FilePath));
                if (s != null) {
                    if (s.Shortcuts == null) s.Shortcuts = new List<ShortcutBackup>();
                    return s;
                }
            }
        } catch (Exception e) {
            Log.Write("Settings could not be read, using defaults: " + e.Message);
        }
        return new State();
    }

    // The window and the background process both write settings, so each change is a locked read-modify-write.
    internal static State Update(Action<State> change) {
        using (Mutex m = new Mutex(false, @"Local\PhoenixReady.State")) {
            bool held;
            try { held = m.WaitOne(10000); } catch (AbandonedMutexException) { held = true; }
            try {
                State s = Load();
                change(s);
                Directory.CreateDirectory(App.DataDir);
                string tmp = FilePath + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
                File.WriteAllText(tmp, new JavaScriptSerializer().Serialize(s), new UTF8Encoding(false));
                if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null); else File.Move(tmp, FilePath);
                return s;
            } finally {
                if (held) m.ReleaseMutex();
            }
        }
    }
}
