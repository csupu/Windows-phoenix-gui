using System;
using System.IO;

// Checks patching against a real Phoenix build. Usage: RealBuild.exe <phoenix-* folder> [reference.exe]
// It works on a temporary copy and never writes to the given folder.
// reference.exe: the original patched only with DiscordPhoenixPatcher's scripts/patchExperimentSettings.ts.
internal static class RealBuild {
    private static int failed;

    private static void Check(string name, bool ok) {
        Console.WriteLine((ok ? "OK    " : "FAIL  ") + name);
        if (!ok) failed++;
    }

    private static string Hash(string path) { return Updater.Sha256(File.ReadAllBytes(path)); }

    private static int Main(string[] args) {
        string source = Path.Combine(args[0], "Discord.exe");
        if (File.Exists(source + ".orig")) source += ".orig";
        string before = Hash(source);
        Console.WriteLine("Source " + source + "\nSHA-256 " + before);

        string root = Path.Combine(Path.GetTempPath(), "phoenixready-real-" + Guid.NewGuid().ToString("N"));
        App.DataDir = Path.Combine(root, "data");
        App.DiscordRoot = Path.Combine(root, "Discord");
        string dir = Path.Combine(App.DiscordRoot, Path.GetFileName(args[0].TrimEnd('\\', '/'))), exe = Path.Combine(dir, "Discord.exe");
        Directory.CreateDirectory(dir);
        Log.Written += Console.WriteLine;
        try {
            File.Copy(source, exe);
            byte[] original = File.ReadAllBytes(exe);
            ExperimentsEntry page = PatchEngine.FindExperiments(original);
            Check("Experiments entry found, hidden", !page.Patched);
            if (args.Length > 1) {
                byte[] expected = File.ReadAllBytes(args[1]), mine = (byte[])original.Clone();
                page.Visible.CopyTo(mine, page.FileOffset);
                Check("identical to the reference patch", Updater.Sha256(mine) == Updater.Sha256(expected));
            }
            original = null;
            Discord.Patch(dir);
            string gate = Hash(exe);
            Console.WriteLine("Patched, Experiments off: " + gate);
            State.Update(s => s.Experiments = true);
            Discord.Patch(dir);
            Console.WriteLine("Patched, Experiments on:  " + Hash(exe));
            Check("Experiments shown", State.Load().ExperimentsShown);
            State.Update(s => s.Experiments = false);
            Discord.Patch(dir);
            Check("turning it off gives the earlier file", Hash(exe) == gate);
            State.Update(s => s.Experiments = true);
            Discord.Patch(dir);
            Discord.Unpatch(dir);
            Check("restore is byte-identical", Hash(exe) == before);
            Check("source untouched", Hash(source) == before);
        } finally {
            GC.Collect();
            Directory.Delete(root, true);
        }
        Console.WriteLine(failed == 0 ? "All good" : failed + " failed");
        return failed;
    }
}
