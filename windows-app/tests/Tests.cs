using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// Self-contained tests. They use a small synthetic x64 program and temporary folders, never a real Discord.
internal static class Tests {
    private static int failed, passed;

    private static void Check(string name, bool ok) {
        if (ok) passed++; else { failed++; Console.WriteLine("FAIL " + name); }
    }

    private static void Throws<T>(string name, string contains, Action a) where T : Exception {
        try { a(); Check(name + " (nothing thrown)", false); }
        catch (T e) { Check(name + " (" + e.Message + ")", e.Message.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0); }
    }

    // ---- fixture: .text at RVA 0x1000, .rdata at 0x2000, .data at 0x3000, .pdata at 0x4000 ---------------------

    private const ulong Base = 0x140000000;
    private const uint EvalA = 0x1100, EvalB = 0x1200;

    private static void Put(byte[] b, int at, ulong v, int size) {
        for (int i = 0; i < size; i++) b[at + i] = (byte)(v >> (8 * i));
    }

    private static int Off(uint rva) { return (int)(rva - 0x1000 + 0x400); }

    private static void Lea(byte[] f, uint at, uint target) {
        f[Off(at)] = 0x48; f[Off(at) + 1] = 0x8D; f[Off(at) + 2] = 0x05;
        Put(f, Off(at) + 3, unchecked((uint)(target - (at + 7))), 4);
    }

    private static void Name(byte[] f, uint slot, uint text, string s) {
        Encoding.ASCII.GetBytes(s).CopyTo(f, Off(text));
        Put(f, Off(slot), Base + text, 8);
        Put(f, Off(slot) + 8, (ulong)s.Length, 8);
    }

    internal static byte[] Fixture(string first, string second) {
        byte[] f = new byte[0x4400];
        f[0] = (byte)'M'; f[1] = (byte)'Z';
        Put(f, 0x3C, 0x80, 4);
        Put(f, 0x80, 0x4550, 4); Put(f, 0x84, 0x8664, 2); Put(f, 0x86, 4, 2); Put(f, 0x94, 0xF0, 2);
        Put(f, 0x98, 0x20B, 2); Put(f, 0x98 + 24, Base, 8);
        Put(f, 0x98 + 112 + 24, 0x4000, 4); Put(f, 0x98 + 112 + 28, 48, 4);
        string[] names = { ".text", ".rdata", ".data", ".pdata" };
        for (int i = 0; i < 4; i++) {
            int e = 0x188 + i * 40;
            Encoding.ASCII.GetBytes(names[i]).CopyTo(f, e);
            Put(f, e + 8, 0x1000, 4); Put(f, e + 12, (ulong)(0x1000 * (i + 1)), 4);
            Put(f, e + 16, 0x1000, 4); Put(f, e + 20, (ulong)(0x400 + 0x1000 * i), 4);
            Put(f, e + 36, i == 0 ? 0x60000020u : 0x40000040u, 4);
        }
        for (int i = 0; i < 0x1000; i++) f[0x400 + i] = 0x90;
        Name(f, 0x3100, 0x2100, first);
        Name(f, 0x3200, 0x2200, second);
        Name(f, 0x3300, 0x2300, "2026-12-phoenix-rollout-desktop"); // must stay untouched
        Put(f, Off(0x3400), Base + 0x3200, 8);                       // pointer table entry
        Lea(f, 0x1120, 0x3100);
        Lea(f, 0x1290, 0x3400); // lives in a chained tail of EvalB
        Lea(f, 0x1320, 0x3300);
        uint[,] functions = { { EvalA, 0x1180, 0x2800 }, { EvalB, 0x1280, 0x2800 }, { 0x1280, 0x12C0, 0x2810 }, { 0x1300, 0x1380, 0x2800 } };
        for (int i = 0; i < 4; i++) for (int j = 0; j < 3; j++) Put(f, Off(0x4000) + i * 12 + j * 4, functions[i, j], 4);
        f[Off(0x2800)] = 1;
        f[Off(0x2810)] = 1 | (4 << 3); // UNW_FLAG_CHAININFO
        Put(f, Off(0x2814), EvalB, 4); Put(f, Off(0x2818), 0x1280, 4); Put(f, Off(0x281C), 0x2800, 4);
        return f;
    }

    private static void Code(byte[] f, uint at, params byte[] bytes) { bytes.CopyTo(f, Off(at)); }

    // LEA rdx, [table]; MOVSXD target, [rdx+index*4]; ADD target, rdx; JMP target
    private static void Switch(byte[] f, uint at, uint table, int index, int target) {
        Code(f, at, 0x48, 0x8D, 0x15);
        Put(f, Off(at) + 3, unchecked((uint)(table - (at + 7))), 4);
        Code(f, at + 7, 0x48, 0x63, (byte)(4 | (target << 3)), (byte)(0x80 | (index << 3) | 2),
             0x48, 0x01, (byte)(0xC0 | (2 << 3) | target), 0xFF, (byte)(0xE0 | target));
    }

    private const uint TitleTable = 0x2A00, Experiments = TitleTable + 6 * 4 + 1 * 4;

    // Adds a settings switch with six panels. Panel 3 is Experiments, 4 and 5 are other hidden panels.
    private static byte[] WithSettings(bool hideOthers) {
        byte[] f = Normal();
        Put(f, 0x98 + 112 + 28, 72, 4);
        uint[,] functions = { { 0x1400, 0x14C0, 0x2800 }, { 0x1500, 0x1560, 0x2800 } };
        for (int i = 0; i < 2; i++) for (int j = 0; j < 3; j++) Put(f, Off(0x4030) + i * 12 + j * 4, functions[i, j], 4);
        string[] titles = { "DESKTOP_EXPERIMENTS", "Build Overrides", "Developer Options" };
        Switch(f, 0x1400, TitleTable, 0, 1);
        for (uint i = 0; i < 6; i++) Put(f, Off(TitleTable + i * 4), unchecked(0x1420 + i * 16 - TitleTable), 4);
        for (uint i = 0; i < 3; i++) {
            Encoding.ASCII.GetBytes(titles[i]).CopyTo(f, Off(0x2900 + i * 0x20));
            Lea(f, 0x1450 + i * 16, 0x2900 + i * 0x20);
        }
        // mov al, 1; lea ecx, [rdi-2]; cmp ecx, 3; ja default
        Code(f, 0x1510, 0xB0, 0x01, 0x8D, 0x4F, 0xFE, 0x83, 0xF9, 0x03, 0x77, 0x20);
        Switch(f, 0x151A, TitleTable + 24, 1, 6);
        Code(f, 0x1530, 0xC3);                 // visible
        Code(f, 0x1540, 0x30, 0xC0, 0xC3);     // hidden
        for (uint i = 0; i < 4; i++) Put(f, Off(TitleTable + 24 + i * 4), unchecked((i == 0 || !hideOthers ? 0x1530u : 0x1540u) - (TitleTable + 24)), 4);
        return f;
    }

    private static byte[] Normal() { return Fixture("2026-11-phoenix-app-access", "2026-12-phoenix-app-access-desktop"); }

    private static bool Same(byte[] a, byte[] b) {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false;
        return true;
    }

    // ---- tests ----------------------------------------------------------------------------------------------

    private static void Engine() {
        byte[] f = Normal();
        List<Evaluator> e = PatchEngine.Scan(f);
        Check("finds exactly both evaluators", e.Count == 2 && e[0].Rva == EvalA && e[1].Rva == EvalB);
        Check("follows chained unwind to the function start", e[1].FileOffset == Off(EvalB));
        byte[] p = (byte[])f.Clone();
        Check("patches two", PatchEngine.Apply(p, e) == 2);
        int diff = 0;
        for (int i = 0; i < f.Length; i++) if (f[i] != p[i]) diff++;
        Check("changes six bytes", diff == 6);
        Check("reports patched", PatchEngine.Scan(p).TrueForAll(x => x.Patched));
        Throws<PatchException>("unknown build", "No known Phoenix", () => PatchEngine.Scan(Fixture("2026-11-other-thing", "2026-12-other-thing")));
        Throws<PatchException>("not a program", "MZ", () => PatchEngine.Scan(new byte[100]));
        byte[] cut = new byte[0x3000];
        Array.Copy(f, cut, cut.Length);
        Throws<PatchException>("half-written file", "outside the file", () => PatchEngine.Scan(cut));
        f[0x84] = 0x64; f[0x85] = 0xAA;
        Throws<PatchException>("ARM64 build", "x64", () => PatchEngine.Scan(f));
    }

    private static void PatchAndRestore(string root) {
        string dir = Path.Combine(root, "phoenix-2.0.9"), exe = Path.Combine(dir, "Discord.exe"), orig = exe + ".orig";
        Directory.CreateDirectory(dir);
        byte[] clean = Normal();
        File.WriteAllBytes(exe, clean);
        File.WriteAllText(orig, "backup from an older build");
        File.WriteAllText(exe + ".old-1", "left over");

        Check("inspect says unpatched", Discord.Inspect(null).Status == PatchStatus.Unpatched);
        Check("patch", Discord.Patch(dir) == 2);
        Check("stale backup replaced by this build's original", Same(File.ReadAllBytes(orig), clean));
        Check("no leftovers", Directory.GetFiles(dir).Length == 2);
        Check("inspect says patched", Discord.Inspect(null).Status == PatchStatus.Patched);
        Check("second patch is a no-op", Discord.Patch(dir) == 0 && Same(File.ReadAllBytes(orig), clean));
        byte[] patched = File.ReadAllBytes(exe);

        Discord.Unpatch(dir);
        Check("restore is byte-identical", Same(File.ReadAllBytes(exe), clean));
        Discord.Unpatch(dir); // already original: must not fail
        Check("restore twice is harmless", Same(File.ReadAllBytes(exe), clean));

        byte[] otherBuild = (byte[])patched.Clone();
        otherBuild[Off(0x3F00)] = 7;
        File.WriteAllBytes(exe, otherBuild);
        File.WriteAllBytes(orig, clean);
        Throws<PatchException>("mismatched backup refused", "does not match", () => Discord.Unpatch(dir));
        Check("refused restore changes nothing", Same(File.ReadAllBytes(exe), otherBuild) && Same(File.ReadAllBytes(orig), clean));

        File.WriteAllBytes(exe, patched);
        File.Delete(orig);
        State.Update(s => s.PatchedSignature = null);
        Discord.Patch(dir);
        Check("a patched file is never saved as the original", !File.Exists(orig));
        Throws<PatchException>("restore without backup", "no backup", () => Discord.Unpatch(dir));

        byte[] unknown = Fixture("2026-11-other-thing", "2026-12-other-thing");
        File.WriteAllBytes(exe, unknown);
        Throws<PatchException>("unsupported build", "No known Phoenix", () => Discord.Patch(dir));
        Check("unsupported build left alone", Same(File.ReadAllBytes(exe), unknown) && Directory.GetFiles(dir).Length == 1);

        string newer = Path.Combine(root, "phoenix-2.0.10");
        Directory.CreateDirectory(newer);
        Check("folder without Discord.exe ignored", Discord.LatestFolder("phoenix") == dir);
        File.WriteAllBytes(Path.Combine(newer, "Discord.exe"), clean);
        Check("newest version wins numerically", Discord.LatestFolder("phoenix") == newer);
    }

    private static void ExperimentsPage(string root) {
        byte[] f = WithSettings(true);
        ExperimentsEntry e = PatchEngine.FindExperiments(f);
        Check("finds the Experiments entry", e.FileOffset == Off(Experiments) && !e.Patched);
        Throws<PatchException>("no settings switch", "settings panels", () => PatchEngine.FindExperiments(Normal()));
        Throws<PatchException>("nothing hidden to compare with", "Experiments page", () => PatchEngine.FindExperiments(WithSettings(false)));

        string dir = Path.Combine(root, "phoenix-3.0.0"), exe = Path.Combine(dir, "Discord.exe"), orig = exe + ".orig";
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(exe, f);
        Discord.Patch(dir);
        byte[] gateOnly = File.ReadAllBytes(exe);
        Check("off by default", !PatchEngine.FindExperiments(gateOnly).Patched && !State.Load().ExperimentsShown);

        State.Update(s => s.Experiments = true);
        Check("turned on later", Discord.Patch(dir) == 1 && PatchEngine.FindExperiments(File.ReadAllBytes(exe)).Patched);
        Check("original still kept", Same(File.ReadAllBytes(orig), f));
        byte[] both = File.ReadAllBytes(exe);
        int outside = 0;
        for (int i = 0; i < both.Length; i++) if (both[i] != gateOnly[i] && (i < e.FileOffset || i >= e.FileOffset + 4)) outside++;
        Check("only that entry changes", outside == 0);
        Check("on twice is a no-op", Discord.Patch(dir) == 0);

        State.Update(s => s.Experiments = false);
        Check("turned off again", Discord.Patch(dir) == 1 && Same(File.ReadAllBytes(exe), gateOnly));
        State.Update(s => s.Experiments = true);
        Discord.Patch(dir);
        Discord.Unpatch(dir);
        Check("restore with Experiments is byte-identical", Same(File.ReadAllBytes(exe), f));
        Discord.Patch(dir);
        Check("both in one install", Same(File.ReadAllBytes(exe), both) && Same(File.ReadAllBytes(orig), f));

        File.WriteAllBytes(exe, Normal());
        File.Delete(orig);
        Check("a build without the page still installs", Discord.Patch(dir) == 2 && !State.Load().ExperimentsShown);
        State.Update(s => s.Experiments = false);
        Directory.Delete(dir, true);
    }

    private static void Toml() {
        string prev;
        Check("empty file", Discord.EditDistribution("", "phoenix", out prev) == "distribution = \"phoenix\"\n" && prev == null);
        Check("replace keeps the rest", Discord.EditDistribution("a = 1\r\ndistribution = \"app\"\r\n\r\nb = 2\r\n", "phoenix", out prev) ==
              "a = 1\r\ndistribution = \"phoenix\"\r\n\r\nb = 2\r\n" && prev == "app");
        Check("stays above tables", Discord.EditDistribution("a = 1\n[t]\ndistribution = \"x\"\n", "phoenix", out prev) ==
              "distribution = \"phoenix\"\na = 1\n[t]\ndistribution = \"x\"\n" && prev == null);
    }

    private static void Vencord() {
        string root = App.DiscordRoot, phoenix = Discord.LatestFolder("phoenix"), prev;
        string toml = Path.Combine(root, "launcher_settings.toml"), resources = Path.Combine(root, "app-1.0.10", "resources");
        Directory.CreateDirectory(Path.Combine(root, "app-1.0.9", "resources"));
        Directory.CreateDirectory(resources);
        File.WriteAllText(Path.Combine(root, "app-1.0.9", "Discord.exe"), "");
        File.WriteAllText(Path.Combine(root, "app-1.0.10", "Discord.exe"), "");
        File.WriteAllText(Path.Combine(root, "app-1.0.9", "resources", "_app.asar"), "");
        File.WriteAllText(Path.Combine(resources, "app.asar"), "");
        Check("regular Discord without Vencord", !Discord.HasVencord());
        File.WriteAllText(Path.Combine(resources, "_app.asar"), "");
        Check("Vencord detected", Discord.HasVencord());

        File.WriteAllText(toml, "x = 1\n");
        Discord.SelectRegular();
        Check("launcher settings left alone when Phoenix is not selected", File.ReadAllText(toml) == "x = 1\n");
        File.WriteAllText(toml, "distribution = \"phoenix\"\nx = 1\n");
        Discord.SelectRegular();
        Check("launcher returned to regular Discord", File.ReadAllText(toml) == "distribution = \"app\"\nx = 1\n");

        if (Environment.OSVersion.Platform != PlatformID.Win32NT) { Console.WriteLine("Shortcut tests need Windows, skipped."); return; }
        string desktop = Path.Combine(App.DesktopDir, "Discord.lnk"), own = Path.Combine(App.DesktopDir, "Discord Phoenix.lnk");
        string launcher = Path.Combine(root, "Discord.exe"), target = Path.Combine(phoenix, "Discord.exe");
        File.WriteAllText(launcher, "");
        Shortcut.Write(new ShortcutBackup { Path = desktop, Target = launcher, Arguments = "--processStart Discord.exe", WorkingDirectory = root });
        Discord.Connect(phoenix, false);
        Discord.EditDistribution(File.ReadAllText(toml), "", out prev);
        Check("without Vencord the shortcut opens Phoenix", Same(Shortcut.Read(desktop).Target, target) && !File.Exists(own) && prev == "phoenix");
        Discord.Connect(phoenix, true);
        ShortcutBackup back = Shortcut.Read(desktop);
        Discord.EditDistribution(File.ReadAllText(toml), "", out prev);
        Check("with Vencord the old shortcut comes back", Same(back.Target, launcher) && back.Arguments == "--processStart Discord.exe" && prev == "app");
        Check("with Vencord Phoenix has its own shortcuts", Same(Shortcut.Read(own).Target, target) &&
              File.Exists(Path.Combine(App.ProgramsDir, "Discord Phoenix.lnk")));
        Discord.Connect(phoenix, true);
        Check("connecting twice changes nothing", Same(Shortcut.Read(desktop).Target, launcher));
        Discord.RemovePhoenixShortcuts();
        Check("own shortcuts removed", !File.Exists(own) && File.Exists(desktop));
    }

    // Windows may report a temporary path in its long form where we wrote the 8.3 form.
    private static bool Same(string a, string b) {
        return string.Equals(new FileInfo(a).FullName, new FileInfo(b).FullName, StringComparison.OrdinalIgnoreCase);
    }

    private static string Release(string tag, string url, string digest) {
        return "{\"tag_name\":\"" + tag + "\",\"assets\":[{\"name\":\"other.zip\"},{\"name\":\"PhoenixReadyApp.exe\",\"browser_download_url\":\"" +
               url + "\",\"digest\":" + digest + "}]}";
    }

    private static void Updates(string root) {
        string good = App.RepoUrl + "/releases/download/v2.1.0/PhoenixReadyApp.exe", hash = "\"sha256:" + new string('a', 64) + "\"";
        Version now = new Version("2.0.0");
        UpdateInfo u = Updater.Parse(Release("v2.1.0", good, hash), now);
        Check("newer release offered", u != null && u.Version == new Version("2.1.0") && u.Sha256 == new string('a', 64));
        Check("same version ignored", Updater.Parse(Release("v2.0.0", good, hash), now) == null);
        Check("downgrade ignored", Updater.Parse(Release("v1.9.9", good, hash), now) == null);
        Check("2.0.10 is newer than 2.0.9", Updater.Parse(Release("v2.0.10", good, hash), new Version("2.0.9")) != null);
        Throws<InvalidDataException>("missing digest refused", "digest", () => Updater.Parse(Release("v2.1.0", good, "null"), now));
        Throws<InvalidDataException>("other host refused", "unexpected address", () => Updater.Parse(Release("v2.1.0", "https://example.com/x.exe", hash), now));
        Throws<InvalidDataException>("odd tag refused", "tag", () => Updater.Parse(Release("nightly", good, hash), now));
        Throws<InvalidDataException>("console tool is not an update", "has no", () => Updater.Parse(Release("v2.1.0", good, hash).Replace("PhoenixReadyApp", "PhoenixReady"), now));
        Throws<InvalidDataException>("missing file", "has no", () => Updater.Parse("{\"tag_name\":\"v3.0.0\",\"assets\":[]}", now));

        string target = Path.Combine(root, "app.exe"), next = Path.Combine(root, "next.exe");
        File.WriteAllText(target, "one"); File.WriteAllText(next, "two");
        Updater.ReplaceFile(target, next, false);
        Check("swap", File.ReadAllText(target) == "two" && File.ReadAllText(target + ".old") == "one");
        try { Updater.ReplaceFile(target, next, false); Check("missing source must throw", false); } catch (FileNotFoundException) { }
        Check("failed swap rolls back", File.ReadAllText(target) == "two");
    }

    private static void Reports() {
        string r = CrashReporter.Redact(@"C:\Users\Sam\x c:\users\sam\y D:\Users\Other\z PC-1 Sam sample", @"C:\Users\Sam", "sam", "pc-1");
        Check("redaction: " + r, r == @"%USERPROFILE%\x %USERPROFILE%\y D:\Users\<user>\z <pc> <user> sample");
        string path = CrashReporter.Write("Test $1 kind", "boom " + new string('%', 9000));
        string text = File.ReadAllText(path), url = CrashReporter.IssueUrl(text);
        Check("report has the basics", text.Contains("Version:   " + App.Version) && text.Contains("boom"));
        Check("issue address is short enough", url.Length <= 7500 && url.StartsWith(App.RepoUrl + "/issues/new?title=%5BReport%5D%20Test%20%241%20kind"));
        for (int i = 0; i < 25; i++) { CrashReporter.Write("n", "" + i); System.Threading.Thread.Sleep(2); }
        Check("keeps 20 reports", CrashReporter.Reports().Length == 20 && File.ReadAllText(CrashReporter.Reports()[0]).Contains("24"));
        File.WriteAllText(Path.Combine(App.DataDir, "state.json"), "{ not json");
        Check("damaged settings fall back to defaults", State.Load().KeepPatched);
    }

    private static int Main() {
        string root = Path.Combine(Path.GetTempPath(), "phoenixready-tests-" + Guid.NewGuid().ToString("N"));
        App.DataDir = Path.Combine(root, "data");
        App.DiscordRoot = Path.Combine(root, "Discord");
        App.DesktopDir = Path.Combine(root, "Desktop");
        App.ProgramsDir = Path.Combine(root, "Programs");
        foreach (string dir in new[] { App.DiscordRoot, App.DesktopDir, App.ProgramsDir }) Directory.CreateDirectory(dir);
        try {
            Engine();
            PatchAndRestore(App.DiscordRoot);
            ExperimentsPage(App.DiscordRoot);
            Toml();
            Vencord();
            Updates(root);
            Reports();
        } finally {
            Directory.Delete(root, true);
        }
        Console.WriteLine(passed + " passed, " + failed + " failed");
        return failed == 0 ? 0 : 1;
    }
}
