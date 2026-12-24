using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace Tidy.Core
{
    /// <summary>One Windows release that can be installed.</summary>
    public sealed class ReleaseInfo
    {
        public Version Version;
        public string Tag;
        public string DownloadUrl;
        public long Size;
        public string Sha256; // lower-case hex, or null when GitHub didn't list one
        public string PageUrl;
    }

    /// <summary>What changed in one version, in plain words (one line each).</summary>
    public sealed class ChangeEntry
    {
        public Version Version;
        public List<string> Lines = new List<string>();
    }

    /// <summary>
    /// Finds a newer Tidy.exe on GitHub, downloads it, checks it, and swaps it in for the running
    /// one. Nothing here runs by itself: the Settings window calls it only when a button is clicked.
    /// </summary>
    public static class Updater
    {
        public static string ApiUrl = "https://api.github.com/repos/offclmmt29/Tidy/releases?per_page=30";
        /// <summary>The only place a download may come from. Tests point it at a local server.</summary>
        public static string TrustedPrefix = "https://github.com/offclmmt29/Tidy/releases/download/";
        public const string AssetName = "Tidy.exe";

        static Updater()
        {
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; } catch { } // TLS 1.2, which GitHub needs
        }

        /// <summary>Only the tests set this, to pretend an older version is running.</summary>
        public static Version CurrentOverride;

        public static Version Current
        {
            get
            {
                if (CurrentOverride != null) return CurrentOverride;
                var v = typeof(Updater).Assembly.GetName().Version;
                return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
            }
        }

        public static string CurrentExe => Process.GetCurrentProcess().MainModule.FileName;

        /// <summary>"v1.5.0" or "1.5.0" to a version; false for anything else.</summary>
        public static bool TryParseVersion(string text, out Version v)
        {
            v = null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            text = text.Trim().TrimStart('v', 'V');
            var parts = text.Split('.');
            if (parts.Length < 2 || parts.Length > 3) return false;
            var nums = new int[3];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i], out nums[i]) || nums[i] < 0) return false;
            v = new Version(nums[0], nums[1], nums[2]);
            return true;
        }

        // ---------- Looking for a newer release ----------

        /// <summary>Reads GitHub's list of releases and returns the newest one that has a Tidy.exe (Mac-only releases are skipped).</summary>
        public static ReleaseInfo FindLatest(string json)
        {
            object root;
            try { root = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json); }
            catch { throw new UpdateException("GitHub's answer wasn't readable."); }
            var list = root as object[];
            if (list == null) throw new UpdateException("GitHub's answer wasn't a list of releases.");
            ReleaseInfo best = null;
            foreach (var item in list)
            {
                var rel = item as Dictionary<string, object>;
                if (rel == null) continue;
                if (Flag(rel, "draft") || Flag(rel, "prerelease")) continue;
                if (!TryParseVersion(Str(rel, "tag_name"), out var ver)) continue;
                var assets = rel.ContainsKey("assets") ? rel["assets"] as object[] : null;
                if (assets == null) continue;
                foreach (var a in assets)
                {
                    var asset = a as Dictionary<string, object>;
                    if (asset == null || Str(asset, "name") != AssetName) continue;
                    string url = Str(asset, "browser_download_url");
                    if (url == null) continue;
                    long size = 0;
                    if (asset.ContainsKey("size") && asset["size"] != null) long.TryParse(Convert.ToString(asset["size"]), out size);
                    string digest = Str(asset, "digest");
                    string sha = digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7).ToLowerInvariant() : null;
                    if (best == null || ver > best.Version)
                        best = new ReleaseInfo { Version = ver, Tag = Str(rel, "tag_name"), DownloadUrl = url, Size = size, Sha256 = sha, PageUrl = Str(rel, "html_url") };
                }
            }
            return best;
        }

        static string Str(Dictionary<string, object> d, string key) => d.ContainsKey(key) ? d[key] as string : null;
        static bool Flag(Dictionary<string, object> d, string key) => d.ContainsKey(key) && d[key] is bool b && b;

        /// <summary>Asks GitHub. Returns the newest release with a Tidy.exe, or null if there is none.</summary>
        public static ReleaseInfo CheckOnline()
        {
            var req = NewRequest(ApiUrl);
            req.Accept = "application/vnd.github+json";
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream()))
                    return FindLatest(rd.ReadToEnd());
            }
            catch (UpdateException) { throw; }
            catch (WebException e) { throw new UpdateException(Describe(e)); }
        }

        static HttpWebRequest NewRequest(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "Tidy-Updater";
            req.Timeout = 20000;
            req.ReadWriteTimeout = 30000;
            req.AllowAutoRedirect = true;
            return req;
        }

        static string Describe(WebException e)
        {
            if (e.Response is HttpWebResponse r)
            {
                if ((int)r.StatusCode == 403 || (int)r.StatusCode == 429) return "GitHub is limiting requests right now. Try again in a little while.";
                return "GitHub answered with an error (" + (int)r.StatusCode + "). Try again in a little while.";
            }
            return "Couldn't reach GitHub. Check your internet connection and try again.";
        }

        // ---------- What changed ----------

        /// <summary>Where the list of changes for a release is read from. {0} is the release's tag. Tests point it at a local server.</summary>
        public static string NotesUrlFormat = "https://raw.githubusercontent.com/offclmmt29/Tidy/{0}/windows/CHANGELOG.txt";

        /// <summary>Reads the changes file: "## 1.7.0" starts a version, each "- " line under it is one change.</summary>
        public static List<ChangeEntry> ParseChangelog(string text)
        {
            var all = new List<ChangeEntry>();
            if (string.IsNullOrEmpty(text)) return all;
            ChangeEntry current = null;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("##"))
                {
                    current = TryParseVersion(line.Substring(2), out var v) ? new ChangeEntry { Version = v } : null;
                    if (current != null) all.Add(current);
                }
                else if (current != null && line.StartsWith("- ") && line.Length > 2) current.Lines.Add(line.Substring(2).Trim());
            }
            return all;
        }

        /// <summary>The changes in every version after "after", up to and including "upTo", newest first (so skipped versions are all listed).</summary>
        public static List<ChangeEntry> ChangesBetween(List<ChangeEntry> all, Version after, Version upTo) =>
            all.Where(e => e.Version > after && e.Version <= upTo).OrderByDescending(e => e.Version).ToList();

        /// <summary>The changes file that came inside this Tidy.exe (works without internet).</summary>
        public static string EmbeddedNotes()
        {
            try
            {
                using (var s = typeof(Updater).Assembly.GetManifestResourceStream("Tidy.CHANGELOG.txt"))
                {
                    if (s == null) return "";
                    using (var rd = new StreamReader(s, System.Text.Encoding.UTF8)) return rd.ReadToEnd();
                }
            }
            catch { return ""; }
        }

        /// <summary>Downloads the list of changes as it was at this release. Only read as text, never run.</summary>
        public static string FetchNotes(ReleaseInfo release)
        {
            var req = NewRequest(string.Format(NotesUrlFormat, release.Tag));
            try
            {
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var rd = new StreamReader(resp.GetResponseStream(), System.Text.Encoding.UTF8))
                {
                    var buf = new char[200000];
                    int n = rd.ReadBlock(buf, 0, buf.Length);
                    return new string(buf, 0, n);
                }
            }
            catch (WebException e) { throw new UpdateException(Describe(e)); }
        }

        // ---------- Downloading and checking ----------

        /// <summary>
        /// Downloads the release's Tidy.exe into folder and checks it: it must come from the Tidy releases,
        /// have the size GitHub lists, match GitHub's checksum when one is listed, look like a Windows program,
        /// and report the release's version. A file that fails any check is deleted. Returns the file's path.
        /// </summary>
        public static string Download(ReleaseInfo release, string folder, Action<double> progress, Func<bool> cancelled = null)
        {
            if (release.DownloadUrl == null || !release.DownloadUrl.StartsWith(TrustedPrefix, StringComparison.Ordinal))
                throw new UpdateException("That download isn't from the Tidy releases, so Tidy won't use it.");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "Tidy-" + release.Tag + ".exe");
            try
            {
                var req = NewRequest(release.DownloadUrl);
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var input = resp.GetResponseStream())
                using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    long total = release.Size > 0 ? release.Size : resp.ContentLength;
                    var buf = new byte[64 * 1024];
                    long got = 0;
                    int n;
                    while ((n = input.Read(buf, 0, buf.Length)) > 0)
                    {
                        if (cancelled != null && cancelled()) throw new UpdateException("Cancelled.");
                        output.Write(buf, 0, n);
                        got += n;
                        if (total > 0 && progress != null) progress(Math.Min(1, (double)got / total));
                    }
                }
                Verify(path, release);
                return path;
            }
            catch (WebException e) { TryDelete(path); throw new UpdateException(Describe(e)); }
            catch (IOException e) { TryDelete(path); throw new UpdateException("Couldn't save the download: " + e.Message); }
            catch { TryDelete(path); throw; }
        }

        /// <summary>Throws if the file isn't exactly the release GitHub described.</summary>
        public static void Verify(string path, ReleaseInfo release)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) throw new UpdateException("The download is empty.");
            if (release.Size > 0 && info.Length != release.Size)
                throw new UpdateException("The download is the wrong size (" + info.Length + " instead of " + release.Size + " bytes), so it was thrown away.");
            if (release.Sha256 != null)
            {
                string actual;
                using (var sha = SHA256.Create())
                using (var s = File.OpenRead(path))
                    actual = BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
                if (actual != release.Sha256) throw new UpdateException("The download doesn't match GitHub's checksum, so it was thrown away.");
            }
            var head = new byte[2];
            using (var s = File.OpenRead(path)) { if (s.Read(head, 0, 2) != 2 || head[0] != (byte)'M' || head[1] != (byte)'Z') throw new UpdateException("The download isn't a Windows program, so it was thrown away."); }
            var fv = FileVersionInfo.GetVersionInfo(path);
            // Windows stores four numbers ("1.6.0.0"); releases are named with the first three.
            if (new Version(fv.FileMajorPart, fv.FileMinorPart, fv.FileBuildPart) != release.Version)
                throw new UpdateException("The download says it is version " + (fv.FileVersion ?? "unknown") + ", not " + release.Version + ", so it was thrown away.");
        }

        // ---------- Replacing the running app ----------

        /// <summary>
        /// Puts newExe where currentExe is. The running Tidy.exe can be renamed but not overwritten, so: copy the new
        /// file next to it, rename the old one to Tidy.exe.old, rename the new one into place. If anything fails the
        /// old file is put back and the app is exactly as it was.
        /// </summary>
        public static void Swap(string newExe, string currentExe)
        {
            string folder = Path.GetDirectoryName(currentExe);
            string staged = currentExe + ".new";
            string old = currentExe + ".old";
            if (!File.Exists(newExe)) throw new UpdateException("The downloaded file is missing.");
            try
            {
                TryDelete(staged);
                File.Copy(newExe, staged, true);
            }
            catch (Exception e)
            {
                TryDelete(staged);
                throw new UpdateException("Tidy can't write to its own folder (" + folder + "), so it can't install the update here. " + e.Message);
            }
            try
            {
                TryDelete(old);
                File.Move(currentExe, old);
            }
            catch (Exception e)
            {
                TryDelete(staged);
                throw new UpdateException("Tidy couldn't make room for the new version. Nothing was changed. " + e.Message);
            }
            try
            {
                File.Move(staged, currentExe);
            }
            catch (Exception e)
            {
                try { File.Move(old, currentExe); } catch { }
                TryDelete(staged);
                throw new UpdateException("Tidy couldn't put the new version in place, so the old one was kept. " + e.Message);
            }
        }

        /// <summary>Removes the previous version left behind by the last update. Harmless if it's still in use.</summary>
        public static void CleanupOld(string currentExe)
        {
            TryDelete(currentExe + ".old");
            TryDelete(currentExe + ".new");
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    /// <summary>A problem with the update whose text can be shown to the person as it is.</summary>
    public sealed class UpdateException : Exception
    {
        public UpdateException(string message) : base(message) { }
    }
}
