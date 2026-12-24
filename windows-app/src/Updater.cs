using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal sealed class UpdateInfo {
    public Version Version;
    public string Tag;
    public string Url;
    public string Sha256;
}

// Updates PhoenixReady itself from GitHub Releases.
internal static class Updater {
    // Not PhoenixReady.exe: that release file is the console tool.
    private const string Asset = "PhoenixReadyApp.exe";
    private const int MaxDownload = 50 << 20;

    static Updater() {
        // Programs built with the bundled csc.exe default to old TLS versions, which GitHub refuses. 3072 is TLS 1.2.
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072;
    }

    // Null when this is the newest version. Throws when the answer is unusable.
    internal static UpdateInfo Check() {
        string json;
        try {
            json = System.Text.Encoding.UTF8.GetString(
                Download("https://api.github.com/repos/" + App.Repo + "/releases/latest", 4 << 20));
        } catch (WebException e) {
            HttpWebResponse r = e.Response as HttpWebResponse;
            if (r != null && r.StatusCode == HttpStatusCode.NotFound) return null; // No release published yet.
            throw;
        }
        return Parse(json, new Version(App.Version));
    }

    internal static UpdateInfo Parse(string json, Version current) {
        Dictionary<string, object> release = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
        string tag = Text(release, "tag_name");
        Match m = Regex.Match(tag, @"^v(\d+\.\d+\.\d+)$");
        if (!m.Success) throw new InvalidDataException("Unexpected release tag: " + tag);
        Version version = new Version(m.Groups[1].Value);
        if (version <= current) return null;
        object assets;
        release.TryGetValue("assets", out assets);
        foreach (object item in (System.Collections.IEnumerable)assets ?? new object[0]) {
            Dictionary<string, object> asset = (Dictionary<string, object>)item;
            if (Text(asset, "name") != Asset) continue;
            string url = Text(asset, "browser_download_url");
            Match digest = Regex.Match(Text(asset, "digest"), "^sha256:([0-9a-f]{64})$");
            if (!digest.Success) throw new InvalidDataException("Release " + tag + " has no SHA-256 digest.");
            if (!url.StartsWith(App.RepoUrl + "/releases/download/", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Release " + tag + " points to an unexpected address.");
            return new UpdateInfo { Version = version, Tag = tag, Url = url, Sha256 = digest.Groups[1].Value };
        }
        throw new InvalidDataException("Release " + tag + " has no " + Asset + ".");
    }

    private static string Text(Dictionary<string, object> d, string key) {
        object v;
        return d.TryGetValue(key, out v) && v is string ? (string)v : "";
    }

    private static byte[] Download(string url, int limit) {
        HttpWebRequest request = (HttpWebRequest)WebRequest.Create(url);
        request.UserAgent = App.Name + "/" + App.Version;
        request.Timeout = request.ReadWriteTimeout = 30000;
        using (WebResponse response = request.GetResponse())
        using (Stream s = response.GetResponseStream())
        using (MemoryStream result = new MemoryStream()) {
            byte[] buffer = new byte[81920];
            int n;
            while ((n = s.Read(buffer, 0, buffer.Length)) > 0) {
                result.Write(buffer, 0, n);
                if (result.Length > limit) throw new InvalidDataException("Download is larger than expected.");
            }
            return result.ToArray();
        }
    }

    internal static string Sha256(byte[] data) {
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    // Downloads and checks an update. Returns the path of the ready-to-use file.
    internal static string Fetch(UpdateInfo update) {
        string path = Path.Combine(App.DataDir, "update-" + update.Version + ".exe");
        byte[] data = Download(update.Url, MaxDownload);
        if (Sha256(data) != update.Sha256) throw new InvalidDataException("The update did not match its SHA-256 digest and was discarded.");
        Directory.CreateDirectory(App.DataDir);
        File.WriteAllBytes(path, data);
        Log.Write("Downloaded " + App.Name + " " + update.Version + " (SHA-256 verified).");
        return path;
    }

    // Swaps this program for the downloaded one and starts it. The caller must exit straight after.
    internal static void ApplyAndRestart(string downloaded, string arguments) {
        string exe = App.CurrentExe;
        Installer.Exclusive<bool>(() => { ReplaceFile(exe, downloaded, false); return true; });
        try {
            Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false });
        } catch (Exception) {
            File.Delete(exe);
            File.Move(exe + ".old", exe);
            throw;
        }
        Log.Write("Updated " + App.Name + ".");
    }

    // A running program can be renamed but not overwritten, so the old file steps aside first.
    internal static void ReplaceFile(string target, string source, bool copy) {
        string old = target + ".old";
        if (File.Exists(old)) File.Delete(old);
        bool existed = File.Exists(target);
        if (existed) File.Move(target, old);
        try {
            if (copy) File.Copy(source, target); else File.Move(source, target);
        } catch (Exception) {
            if (existed) { if (File.Exists(target)) File.Delete(target); File.Move(old, target); }
            throw;
        }
    }

    internal static void CleanUp() {
        try {
            if (File.Exists(App.CurrentExe + ".old")) File.Delete(App.CurrentExe + ".old");
            if (!Directory.Exists(App.DataDir)) return;
            foreach (string f in Directory.GetFiles(App.DataDir, "update-*.exe")) File.Delete(f);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) { } // The old copy may still be closing. The next start removes it.
    }
}
