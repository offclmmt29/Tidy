using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Tidy.Core
{
    public enum CaseMode { Lower, Upper, Title, Sentence }

    /// <summary>
    /// The rename rules. Each rule is on or off. Every rule that is on runs, in this order:
    /// Replace, Case, Remove, Add, Number. The extension (.jpg) is never touched.
    /// </summary>
    public sealed class RenameRules
    {
        public bool ReplaceOn; public string Find = "", With = ""; public bool MatchCase;
        public bool CaseOn; public CaseMode Case = CaseMode.Lower;
        public bool RemoveOn; public int First, Last; public string Chars = "";
        public bool AddOn; public string Before = "", After = "";
        public bool NumberOn; public int Start = 1, Digits = 2; public bool NumberBefore; public bool ByDate; public bool Restart;

        public bool Any => ReplaceOn || CaseOn || RemoveOn || AddOn || NumberOn;
        public int NumberOfRulesOn => (ReplaceOn ? 1 : 0) + (CaseOn ? 1 : 0) + (RemoveOn ? 1 : 0) + (AddOn ? 1 : 0) + (NumberOn ? 1 : 0);
    }

    public enum RowState { Same, Ready, Skipped }

    /// <summary>One file in the Rename preview.</summary>
    public sealed class RenameRow
    {
        public FileItem File;
        /// <summary>The folder the person chose (where the undo log is kept).</summary>
        public string Root;
        /// <summary>The folder the file sits in (the chosen folder or one of its subfolders).</summary>
        public string Dir;
        /// <summary>Unticked files are left alone.</summary>
        public bool On = true;

        public string OldName => File.Name;
        public RowState State;
        public string NewName;
        public string Why;
        public string Note;
        public bool Fixed, TwoStep;
        public int Numbered;
        /// <summary>Set while a two-step rename is half done: where the file is waiting.</summary>
        public string TempPath;

        internal string Pre;
        public string OldPath => System.IO.Path.Combine(Dir, OldName);
        public string NewPath => System.IO.Path.Combine(Dir, NewName);
        public bool WillRename => On && State == RowState.Ready;
        /// <summary>"Photos" or "Photos\Cebu": the chosen folder and the subfolder the file is in.</summary>
        public string Where => FileOps.PathComparer.Equals(FileOps.Trim(Dir), FileOps.Trim(Root)) ? FileOps.NameOf(Root) : FileOps.NameOf(Root) + "\\" + FileOps.Relative(Dir, Root);
    }

    public sealed class RenamePlanInfo
    {
        /// <summary>How many names contain the text to find (only when Replace is on).</summary>
        public int FindMatches;
    }

    /// <summary>Works out the new name of every file. Nothing on disk changes here.</summary>
    public static class RenamePlanner
    {
        public const int MaxName = 255;
        public const int MaxPath = 260;
        static readonly Regex Reserved = new Regex("^(con|prn|aux|nul|com[1-9]|lpt[1-9])$", RegexOptions.IgnoreCase);
        const string NotAllowed = "<>:\"/\\|?*";

        public static bool IsBadChar(char c) => c < ' ' || NotAllowed.IndexOf(c) >= 0;

        public static string SplitStem(string name, out string ext)
        {
            int i = name.LastIndexOf('.');
            if (i > 0) { ext = name.Substring(i); return name.Substring(0, i); }
            ext = "";
            return name;
        }

        static string ChangeCase(string s, CaseMode m)
        {
            switch (m)
            {
                case CaseMode.Lower: return s.ToLowerInvariant();
                case CaseMode.Upper: return s.ToUpperInvariant();
                case CaseMode.Title:
                    return Regex.Replace(s.ToLowerInvariant(), @"(^|[\s_-])(\p{L})", x => x.Groups[1].Value + x.Groups[2].Value.ToUpperInvariant());
                default:
                    return s.Length == 0 ? s : s.Substring(0, 1).ToUpperInvariant() + s.Substring(1).ToLowerInvariant();
            }
        }

        /// <summary>"IMG_2" comes before "IMG_10": numbers inside names are compared as numbers.</summary>
        public static int NaturalCompare(string a, string b)
        {
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
                {
                    int si = i, sj = j;
                    while (i < a.Length && char.IsDigit(a[i])) i++;
                    while (j < b.Length && char.IsDigit(b[j])) j++;
                    string x = a.Substring(si, i - si).TrimStart('0'), y = b.Substring(sj, j - sj).TrimStart('0');
                    if (x.Length != y.Length) return x.Length < y.Length ? -1 : 1;
                    int c = string.CompareOrdinal(x, y);
                    if (c != 0) return c;
                }
                else
                {
                    int c = char.ToUpperInvariant(a[i]).CompareTo(char.ToUpperInvariant(b[j]));
                    if (c != 0) return c;
                    i++; j++;
                }
            }
            return (a.Length - i).CompareTo(b.Length - j);
        }

        /// <summary>
        /// Fills in NewName, State, Why and Note on every row. namesOnDisk gives every name in a folder
        /// (lower case), so a new name is never one that is already there, even a hidden file's.
        /// </summary>
        public static RenamePlanInfo Plan(IList<RenameRow> rows, RenameRules rules, Func<string, HashSet<string>> namesOnDisk = null)
        {
            var info = new RenamePlanInfo();
            foreach (var r in rows)
            {
                r.State = RowState.Same; r.NewName = r.OldName; r.Why = null; r.Note = null;
                r.Fixed = false; r.TwoStep = false; r.Numbered = 0; r.Pre = null;
            }
            if (!rules.Any) return info;

            // 1. Replace, Case, Remove, Add
            Regex find = null;
            if (rules.ReplaceOn && !string.IsNullOrEmpty(rules.Find))
                find = new Regex(Regex.Escape(rules.Find), rules.MatchCase ? RegexOptions.None : RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var r in rows)
            {
                string stem = SplitStem(r.OldName, out _);
                string ns = stem;
                if (find != null)
                {
                    if (find.IsMatch(stem)) info.FindMatches++;
                    ns = find.Replace(ns, m => rules.With ?? "");
                }
                if (rules.CaseOn) ns = ChangeCase(ns, rules.Case);
                if (rules.RemoveOn)
                {
                    int a = Math.Max(0, Math.Min(200, rules.First)), b = Math.Max(0, Math.Min(200, rules.Last));
                    ns = a >= ns.Length ? "" : ns.Substring(a);
                    ns = b >= ns.Length ? "" : ns.Substring(0, ns.Length - b);
                    foreach (char c in rules.Chars ?? "") ns = ns.Replace(c.ToString(), "");
                }
                if (rules.AddOn) ns = (rules.Before ?? "") + ns + (rules.After ?? "");
                r.Pre = ns;
            }

            // 2. Number: only ticked files get a number, counted by name or by date, again from the start in each folder if asked
            if (rules.NumberOn)
            {
                int start = Math.Max(0, Math.Min(999999, rules.Start)), digits = Math.Max(1, Math.Min(6, rules.Digits));
                foreach (var g in rows.Where(r => r.On).GroupBy(r => rules.Restart ? r.Dir.ToLowerInvariant() : ""))
                {
                    var ordered = rules.ByDate
                        ? g.OrderBy(r => r.File.Modified).ThenBy(r => r.OldName, Comparer<string>.Create(NaturalCompare)).ToList()
                        : g.OrderBy(r => r.OldName, Comparer<string>.Create(NaturalCompare)).ToList();
                    for (int i = 0; i < ordered.Count; i++)
                    {
                        string k = (start + i).ToString().PadLeft(digits, '0');
                        var r = ordered[i];
                        r.Pre = r.Pre.Length == 0 ? k : rules.NumberBefore ? k + " " + r.Pre : r.Pre + " " + k;
                    }
                }
            }

            // 3. Windows' rules for names
            foreach (var r in rows)
            {
                string stem = SplitStem(r.OldName, out string ext);
                string ns = r.Pre;
                bool changed = ns != stem;
                var bad = ns.Where(IsBadChar).Distinct().ToList();
                if (bad.Count > 0)
                {
                    var sb = new StringBuilder();
                    foreach (char c in ns) sb.Append(IsBadChar(c) ? '-' : c);
                    ns = sb.ToString();
                    r.Fixed = true;
                    r.Note = "Replaced " + string.Join(" ", bad.Select(c => c < ' ' ? "?" : c.ToString())) + " with -";
                }
                // spaces and dots at the ends are tidied only on names a rule changed
                if (changed || r.Fixed) ns = ns.TrimStart().TrimEnd(' ', '\t', '.');
                r.NewName = ns + ext;
                if (ns.Length == 0) { Skip(r, "Empty name"); continue; }
                if (!changed && !r.Fixed) { r.NewName = r.OldName; continue; }
                if (Reserved.IsMatch(ns.Split('.')[0].Trim())) { Skip(r, "Reserved Windows name"); continue; }
                if (r.NewName.Length > MaxName) { Skip(r, "Name too long"); continue; }
                if ((r.Dir.TrimEnd('\\').Length + 1 + r.NewName.Length) > MaxPath) { Skip(r, "Full path over " + MaxPath + " characters"); continue; }
                if (r.NewName == r.OldName) { r.Fixed = false; r.Note = null; continue; }
                r.State = RowState.Ready;
            }

            // 4. A new name that is taken gets (1), (2). Nothing is ever replaced.
            foreach (var g in rows.GroupBy(r => r.Dir.ToLowerInvariant()))
            {
                var list = g.ToList();
                HashSet<string> taken;
                if (namesOnDisk != null) taken = new HashSet<string>(namesOnDisk(list[0].Dir));
                else taken = new HashSet<string>();
                foreach (var r in list) taken.Add(r.OldName.ToLowerInvariant());
                foreach (var r in list.Where(r => r.WillRename)) taken.Remove(r.OldName.ToLowerInvariant());   // a name being given up is free
                foreach (var r in list.Where(r => r.WillRename))
                {
                    string stem = SplitStem(r.NewName, out string ext), cand = r.NewName;
                    int k = 0;
                    while (taken.Contains(cand.ToLowerInvariant())) { k++; cand = stem + " (" + k + ")" + ext; }
                    if (k > 0)
                    {
                        r.Numbered = k; r.NewName = cand;
                        r.Note = Join(r.Note, "Name taken, so (" + k + ") added");
                    }
                    taken.Add(cand.ToLowerInvariant());
                }
                // case-only changes, and a name that another renamed file is giving up, need two steps
                foreach (var r in list.Where(r => r.WillRename))
                {
                    if (string.Equals(r.NewName, r.OldName, StringComparison.OrdinalIgnoreCase))
                    { r.TwoStep = true; r.Note = Join(r.Note, "Only the capitals change"); }
                    else if (list.Any(o => o != r && o.WillRename && string.Equals(o.OldName, r.NewName, StringComparison.OrdinalIgnoreCase)))
                    { r.TwoStep = true; r.Note = Join(r.Note, "Takes the name of another renamed file. Tidy renames in two steps, so nothing is overwritten"); }
                }
            }
            return info;
        }

        static void Skip(RenameRow r, string why) { r.State = RowState.Skipped; r.Why = why; r.NewName = r.OldName; r.Fixed = false; r.Note = null; }
        static string Join(string a, string b) => string.IsNullOrEmpty(a) ? b : a + ". " + b;

        /// <summary>Every name in a folder, lower case: files, folders and hidden things too.</summary>
        public static HashSet<string> NamesOnDisk(string dir)
        {
            var set = new HashSet<string>();
            try { foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos()) set.Add(e.Name.ToLowerInvariant()); }
            catch { }
            return set;
        }

        /// <summary>The files to look at: loose files, or every file in the subfolders too. Hidden, system and .git things are never listed.</summary>
        public static List<RenameRow> Scan(string root, bool subfolders)
        {
            var items = subfolders ? Scanner.AllFiles(root) : Scanner.LooseFiles(root);
            return items.Select(i => new RenameRow { File = i, Root = root, Dir = Path.GetDirectoryName(i.Path) })
                .OrderBy(r => r.Dir, StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => r.OldName, Comparer<string>.Create(NaturalCompare)).ToList();
        }
    }

    public sealed class RenameOutcome
    {
        public List<RenameRow> Done = new List<RenameRow>();
        public List<(RenameRow row, string why)> Skipped = new List<(RenameRow, string)>();
        /// <summary>Files that changed since the preview. When this is not empty nothing was renamed.</summary>
        public List<(RenameRow row, string why)> Changed = new List<(RenameRow, string)>();
        /// <summary>Not renamed because the run stopped (drive gone, or Stop pressed).</summary>
        public List<RenameRow> Remaining = new List<RenameRow>();
        public string MissingDrive;
        public bool Cancelled;
    }

    /// <summary>Renames the files in the plan. Never replaces anything, and writes every step to the undo log as it happens.</summary>
    public static class RenameRunner
    {
        /// <summary>Does one rename. 0 = done, otherwise the Windows error number. Tests can swap this.</summary>
        public static Func<string, string, int> Mover = (from, to) =>
        {
            if (Native.MoveFileExW(from, to, 0)) return 0;   // flags 0: never replaces, never copies
            return System.Runtime.InteropServices.Marshal.GetLastWin32Error();
        };

        public static string Reason(int err)
        {
            if (err == Native.ERROR_ACCESS_DENIED || err == 32 || err == 33) return "in use by another app, or Windows didn't allow it";
            if (err == Native.ERROR_FILE_NOT_FOUND || err == Native.ERROR_PATH_NOT_FOUND) return "not there any more";
            if (err == Native.ERROR_FILE_EXISTS || err == Native.ERROR_ALREADY_EXISTS) return "the new name was taken just now";
            return Native.Win32Message(err);
        }

        static bool LooksDisconnected(int err, string dir) =>
            (err == Native.ERROR_PATH_NOT_FOUND || err == 21 || err == 55 || err == 64 || err == 1167 || err == 1231) && !FileOps.IsFolder(dir);

        /// <summary>Checks every file is still as it was in the preview. Returns what changed (empty when all is well).</summary>
        public static List<(RenameRow, string)> Check(IList<RenameRow> live)
        {
            var bad = new List<(RenameRow, string)>();
            var leaving = new HashSet<string>(live.Select(r => r.OldPath.ToLowerInvariant()));
            foreach (var r in live)
            {
                if (r.TempPath != null) continue;   // half done in an earlier run: finished from where it waits
                try
                {
                    var fi = new FileInfo(r.OldPath);
                    if (!fi.Exists) { bad.Add((r, "it is not in the folder any more")); continue; }
                    if (fi.Length != r.File.Size || Math.Abs((fi.LastWriteTime - r.File.Modified).TotalSeconds) > 2)
                    { bad.Add((r, "it was changed in another app")); continue; }
                    string target = r.NewPath.ToLowerInvariant();
                    if (!r.TwoStep && FileOps.Exists(r.NewPath) && !leaving.Contains(target))
                        bad.Add((r, "a file with the new name appeared"));
                }
                catch { bad.Add((r, "it can't be read")); }
            }
            return bad;
        }

        /// <summary>logFor gives the undo log of a chosen folder (made on first use).</summary>
        public static RenameOutcome Run(IList<RenameRow> live, Func<string, RunLog> logFor, bool check, Func<bool> cancelled, Action<int, int> progress)
        {
            var o = new RenameOutcome();
            if (check)
            {
                var bad = Check(live);
                if (bad.Count > 0) { o.Changed = bad; return o; }
            }
            int total = live.Count, done = 0;
            bool stopped = false;
            var waiting = new List<RenameRow>();

            void Fail(RenameRow r, int err)
            {
                if (LooksDisconnected(err, r.Dir)) { o.MissingDrive = (FileOps.MissingRoot(r.Dir) ?? Path.GetPathRoot(r.Dir) ?? "").TrimEnd('\\'); stopped = true; }
                else o.Skipped.Add((r, Reason(err)));
            }

            // direct renames first (they may free a name another file is waiting for), then the two-step ones
            foreach (var r in live.Where(r => !r.TwoStep && r.TempPath == null))
            {
                if (stopped) { o.Remaining.Add(r); continue; }
                if (cancelled != null && cancelled()) { o.Cancelled = true; stopped = true; o.Remaining.Add(r); continue; }
                int err = Mover(r.OldPath, r.NewPath);
                if (err == 0) { logFor(r.Root).Moved(r.OldPath, r.NewPath); o.Done.Add(r); progress?.Invoke(++done, total); }
                else { Fail(r, err); if (stopped) o.Remaining.Add(r); }
            }
            var two = live.Where(r => r.TwoStep || r.TempPath != null).ToList();
            // step 1: out of the way
            foreach (var r in two)
            {
                if (r.TempPath != null) { waiting.Add(r); continue; }
                if (stopped) { o.Remaining.Add(r); continue; }
                if (cancelled != null && cancelled()) { o.Cancelled = true; stopped = true; o.Remaining.Add(r); continue; }
                string temp = Path.Combine(r.Dir, ".tidy-tmp-" + Guid.NewGuid().ToString("N").Substring(0, 12));
                int err = Mover(r.OldPath, temp);
                if (err == 0) { logFor(r.Root).Moved(r.OldPath, temp); r.TempPath = temp; waiting.Add(r); }
                else { Fail(r, err); if (stopped) o.Remaining.Add(r); }
            }
            // step 2: into place
            foreach (var r in waiting)
            {
                int err = Mover(r.TempPath, r.NewPath);
                if (err == 0)
                {
                    logFor(r.Root).Moved(r.TempPath, r.NewPath);
                    r.TempPath = null; o.Done.Add(r); progress?.Invoke(++done, total);
                    continue;
                }
                if (LooksDisconnected(err, r.Dir)) { o.MissingDrive = (FileOps.MissingRoot(r.Dir) ?? "").TrimEnd('\\'); o.Remaining.Add(r); stopped = true; continue; }
                // could not take the new name: put it back and say so
                if (Mover(r.TempPath, r.OldPath) == 0) { logFor(r.Root).Moved(r.TempPath, r.OldPath); r.TempPath = null; }
                o.Skipped.Add((r, Reason(err)));
            }
            return o;
        }
    }
}
