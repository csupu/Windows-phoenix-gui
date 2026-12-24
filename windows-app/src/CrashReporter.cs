using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

// Writes reports to disk only. Nothing leaves the PC unless the user submits the pre-filled GitHub issue.
internal static class CrashReporter {
    private const int KeepReports = 20;
    internal static string Folder { get { return Path.Combine(App.DataDir, "crashes"); } }

    internal static string Write(string kind, string details) {
        string build = "not found";
        try {
            string folder = Discord.LatestFolder("phoenix");
            if (folder != null)
                build = Path.GetFileName(folder) + ", Discord.exe " + new FileInfo(Path.Combine(folder, "Discord.exe")).Length + " bytes";
        } catch (Exception e) { build = "unreadable: " + e.Message; }

        StringBuilder b = new StringBuilder();
        b.AppendLine(App.Name + " report");
        b.AppendLine("Type:      " + kind);
        b.AppendLine("Time:      " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss") + " UTC");
        b.AppendLine("Version:   " + App.Version);
        b.AppendLine("Windows:   " + Environment.OSVersion.Version + (Environment.Is64BitOperatingSystem ? " x64" : " x86"));
        b.AppendLine(".NET:      " + Environment.Version);
        b.AppendLine("Discord:   " + build);
        b.AppendLine("Patched:   " + (State.Load().PatchedRvas ?? "no"));
        b.AppendLine().AppendLine("--- Details ---").AppendLine(details);
        b.AppendLine().AppendLine("--- Recent activity ---").AppendLine(Log.Recent());

        Directory.CreateDirectory(Folder);
        string path = Path.Combine(Folder, "report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".txt");
        File.WriteAllText(path, Redact(b.ToString()), new UTF8Encoding(false));
        string[] all = Reports();
        for (int i = KeepReports; i < all.Length; i++) File.Delete(all[i]);
        return path;
    }

    // Newest first.
    internal static string[] Reports() {
        if (!Directory.Exists(Folder)) return new string[0];
        string[] files = Directory.GetFiles(Folder, "report-*.txt");
        Array.Sort(files, StringComparer.Ordinal);
        Array.Reverse(files);
        return files;
    }

    internal static string Redact(string text) {
        return Redact(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                      Environment.UserName, Environment.MachineName);
    }

    internal static string Redact(string text, string profile, string user, string machine) {
        if (!string.IsNullOrEmpty(profile)) text = ReplaceIgnoreCase(text, Regex.Escape(profile), "%USERPROFILE%");
        text = ReplaceIgnoreCase(text, @"(?<=[\\/]Users[\\/])[^\\/\r\n]+", "<user>");
        // Whole words only, so a short name does not garble unrelated text.
        foreach (string name in new[] { user, machine })
            if (!string.IsNullOrEmpty(name))
                text = ReplaceIgnoreCase(text, @"(?<!\w)" + Regex.Escape(name) + @"(?!\w)", name == user ? "<user>" : "<pc>");
        return text;
    }

    private static string ReplaceIgnoreCase(string text, string pattern, string value) {
        return Regex.Replace(text, pattern, value.Replace("$", "$$"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    internal static string IssueUrl(string report) {
        Match kind = Regex.Match(report, @"(?m)^Type:\s*(.+?)\r?$");
        string title = "[Report] " + (kind.Success ? kind.Groups[1].Value : "Problem");
        // Browsers and GitHub reject very long addresses. The full text is on the clipboard as well.
        const int max = 3500;
        string body = report.Length <= max ? report : report.Substring(0, max) + "\n[cut, paste the full report from the clipboard]";
        string url = App.RepoUrl + "/issues/new?title=" + Uri.EscapeDataString(title) +
                     "&body=" + Uri.EscapeDataString("What were you doing?\n\n\n```text\n" + body.Replace("\r", "") + "\n```\n");
        return url.Length <= 7500 ? url : App.RepoUrl + "/issues/new?title=" + Uri.EscapeDataString(title) +
                     "&body=" + Uri.EscapeDataString("Paste the report from the clipboard here.");
    }

    // Windows logs program crashes as event 1000 in the Application log. Discord's own crash handler can catch a
    // crash first, so this finds many but not all of them. Returns new reports for a patched Phoenix build.
    internal static List<string> CollectDiscordCrashes() {
        List<string> reports = new List<string>();
        State state = State.Load();
        DateTime since;
        if (!state.Installed || !DateTime.TryParse(state.PatchedAtUtc, CultureInfo.InvariantCulture,
                                                   DateTimeStyles.RoundtripKind, out since)) return reports;
        string xpath = "*[System[Provider[@Name='Application Error'] and (EventID=1000) and TimeCreated[@SystemTime>'" +
                       since.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture) + "']]]";
        DateTime newest = since;
        using (EventLogReader reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, xpath))) {
            EventRecord e;
            while ((e = reader.ReadEvent()) != null) using (e) {
                StringBuilder text = new StringBuilder();
                foreach (EventProperty p in e.Properties) text.AppendLine(Convert.ToString(p.Value, CultureInfo.InvariantCulture));
                DateTime at = e.TimeCreated.HasValue ? e.TimeCreated.Value.ToUniversalTime() : since;
                if (at > newest) newest = at;
                if (text.ToString().IndexOf(@"\Discord\phoenix-", StringComparison.OrdinalIgnoreCase) < 0) continue;
                reports.Add(Write("Discord Phoenix crashed",
                                  "Windows Error event 1000 at " + at.ToString("yyyy-MM-dd HH:mm:ss") + " UTC\r\n" +
                                  "Fields: program, version, timestamp, module, version, timestamp, exception, offset, ...\r\n" + text));
            }
        }
        if (newest > since) {
            string mark = newest.AddMilliseconds(1).ToString("o");
            State.Update(s => s.PatchedAtUtc = mark);
        }
        return reports;
    }
}
