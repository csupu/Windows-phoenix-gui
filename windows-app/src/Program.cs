using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

internal static class Program {
    internal const int Busy = 3;

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    private static int Main(string[] args) {
        string command = args.Length == 0 ? "gui" : args[0];
        bool window = command == "gui" || command == "watch" || command == "uninstall";
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => Crash(e.Exception, window);
        AppDomain.CurrentDomain.UnhandledException += (s, e) => Crash(e.ExceptionObject as Exception, window);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        string folder = null;
        bool launch = true;
        for (int i = 1; i < args.Length; i++) {
            if (args[i] == "--dir" && i + 1 < args.Length) folder = args[++i];
            else if (args[i] == "--no-launch") launch = false;
            else if (args[i] == "--after" && i + 1 < args.Length) WaitFor(args[++i]);
            else return Usage("Unknown option: " + args[i]);
        }
        switch (command) {
            case "gui": return MainWindow.Run();
            case "watch": return Watcher.Run();
            case "uninstall": return MainWindow.RunUninstall();
            case "install": return Console_(() => Installer.Install(folder, launch));
            case "restore": return Console_(() => Installer.Restore(folder, launch));
            case "repatch": return Console_(() => Installer.Repatch(folder));
            case "check": return Console_(() => {
                DiscordInfo info = Discord.Inspect(folder);
                Log.Write("Status: " + info.Status + (info.Message == null ? "" : " - " + info.Message));
            });
            default: return Usage(command == "help" ? null : "Unknown command: " + command);
        }
    }

    private static void WaitFor(string processId) {
        int id;
        if (!int.TryParse(processId, out id)) return;
        try { using (Process p = Process.GetProcessById(id)) p.WaitForExit(15000); }
        catch (ArgumentException) { } // Already gone.
    }

    private static int Console_(Action work) {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT) AttachConsole(-1);
        Log.Written += Console.WriteLine;
        try {
            work();
            return 0;
        } catch (PatchException e) {
            Log.Write("ERROR: " + e.Message);
            if (e.Message.StartsWith("PhoenixReady is already working", StringComparison.Ordinal)) return Busy;
            CrashReporter.Write("Patch failed", e.Message);
            return 2;
        } catch (Exception e) {
            Log.Write("ERROR: " + e.Message);
            CrashReporter.Write("Command failed: " + e.GetType().Name, e.ToString());
            return 2;
        }
    }

    private static int Usage(string error) {
        if (Environment.OSVersion.Platform == PlatformID.Win32NT) AttachConsole(-1);
        if (error != null) Console.WriteLine(error);
        Console.WriteLine("PhoenixReady " + App.Version + "\n\n" +
            "  PhoenixReadyApp.exe                     open the window\n" +
            "  PhoenixReadyApp.exe install             patch the newest Phoenix build\n" +
            "  PhoenixReadyApp.exe restore             put the original Discord back\n" +
            "  PhoenixReadyApp.exe check               report the status, change nothing\n" +
            "  PhoenixReadyApp.exe uninstall           restore Discord and remove PhoenixReady\n\n" +
            "  --dir <folder>    use this Phoenix folder\n" +
            "  --no-launch       do not start Discord afterwards");
        return error == null ? 0 : 1;
    }

    private static int crashing;

    private static void Crash(Exception e, bool window) {
        if (Interlocked.Exchange(ref crashing, 1) != 0) return; // A crash while reporting must not loop.
        try {
            string path = CrashReporter.Write("PhoenixReady crashed: " + (e == null ? "unknown" : e.GetType().Name), Convert.ToString(e));
            // The background process stays quiet. The report is offered the next time the window opens.
            if (window && !Environment.CommandLine.Contains(" watch")) ReportForm.Open(null, path, "PhoenixReady ran into a problem");
        } finally {
            Environment.Exit(1);
        }
    }
}
