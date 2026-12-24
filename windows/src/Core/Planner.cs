using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Tidy.Core
{
    /// <summary>One move Tidy plans to make.</summary>
    public sealed class PlannedMove
    {
        public FileItem File { get; }
        public string To { get; }
        /// <summary>The folder it goes to, such as "Images" or "Duplicates".</summary>
        public string Category { get; }
        /// <summary>For a duplicate: the file it's an exact copy of.</summary>
        public string CopyOf { get; }

        public PlannedMove(FileItem file, string to, string category, string copyOf)
        {
            File = file; To = to; Category = category; CopyOf = copyOf;
        }

        public string From => File.Path;
        public bool IsDuplicate => CopyOf != null;
    }

    public sealed class SortPlan
    {
        public string Folder;
        public List<PlannedMove> Moves;
        public int Unreadable;
        /// <summary>True when files inside subfolders were included too.</summary>
        public bool IncludeSubfolders;
        /// <summary>With subfolders included: how many folders will move into Old folders once the files are sorted.</summary>
        public int OldFolders;
        public int NestedCount => Moves.Count(m => m.File.RelativePath.IndexOf('\\') >= 0);
    }

    /// <summary>A set of files with identical contents found by Check Duplicates.</summary>
    public sealed class DupeSet
    {
        public int Id;
        public List<FileItem> Copies;
        /// <summary>Which copy stays where it is.</summary>
        public int Keep;
    }

    public sealed class ComparePlan
    {
        public List<string> Folders;
        public List<DupeSet> Sets;
        public List<int> FilesPerFolder;
        public int Scanned;
        public int Unreadable;
    }

    /// <summary>A finished move: where the file was and where it is now.</summary>
    public sealed class DoneMove
    {
        public PlannedMove Plan;
        public string Now;
    }

    public sealed class MoveOutcome
    {
        public List<DoneMove> Moved = new List<DoneMove>();
        public List<string> Failed = new List<string>();
        public List<string> Logs = new List<string>();
        /// <summary>Files that couldn't be moved this time (open in another app, only in the cloud...). Try again can retry them.</summary>
        public List<PlannedMove> Retry = new List<PlannedMove>();
        /// <summary>Files not started because the run was cut short. Continue moves them.</summary>
        public List<PlannedMove> Remaining = new List<PlannedMove>();
        /// <summary>True when a drive went away part-way: the run stopped, nothing half-done was kept.</summary>
        public bool Interrupted;
        /// <summary>The drive that was missing, like "E:".</summary>
        public string Missing;
        /// <summary>Original subfolders moved into "Old folders" (Include Subfolder Contents).</summary>
        public int OldFolders;
        /// <summary>Folders that stayed where they were, and why.</summary>
        public List<string> OldFolderNotes = new List<string>();
        public bool HasPending => Retry.Count > 0 || Remaining.Count > 0;

        /// <summary>Add the result of a second go (Try again / Continue) to this one.</summary>
        public void Absorb(MoveOutcome next)
        {
            Moved.AddRange(next.Moved);
            Logs.AddRange(next.Logs);
            Failed = next.Failed;
            Retry = next.Retry;
            Remaining = next.Remaining;
            Interrupted = next.Interrupted;
            Missing = next.Missing;
        }
    }

    public sealed class Shortfall
    {
        public long Needed, Free;
        public string Where;
    }

    public static class Planner
    {
        public const string DuplicatesFolder = "Duplicates";

        /// <summary>
        /// Plan where each loose file in folder goes: into a subfolder named after its type. A file
        /// that's an exact copy of another (a loose file, or one already sorted into its type folder)
        /// is marked as a duplicate, but sorted by type like everything else.
        /// </summary>
        public static SortPlan PlanSort(string folder, Action<string> status = null, Func<bool> cancelled = null,
                                        bool includeSubfolders = false, bool destinationInside = true)
        {
            status?.Invoke(includeSubfolders ? "Looking at files, including subfolders…" : "Looking at files…");
            var loose = includeSubfolders ? NestedFiles(folder, status, cancelled, destinationInside) : Scanner.LooseFiles(folder);
            var pool = new List<FileItem>(loose);
            var poolPaths = new HashSet<string>(loose.Select(f => f.Path), FileOps.PathComparer);
            var alreadySorted = new HashSet<string>(FileOps.PathComparer);

            foreach (var cat in loose.Select(f => Categories.ForFile(f.Name).Name).Distinct())
            {
                foreach (var f in Scanner.LooseFiles(Path.Combine(folder, cat)))
                {
                    if (poolPaths.Contains(f.Path)) continue;
                    pool.Add(f); poolPaths.Add(f.Path); alreadySorted.Add(f.Path);
                }
            }

            var found = Duplicates.Groups(pool, (done, total) => status?.Invoke($"Comparing contents… {done} of {total}"), cancelled);

            var copyOf = new Dictionary<string, string>(FileOps.PathComparer);
            foreach (var group in found.groups)
            {
                var keep = group.FirstOrDefault(f => alreadySorted.Contains(f.Path)) ?? Duplicates.DefaultKeeper(group);
                foreach (var f in group)
                {
                    if (FileOps.PathComparer.Equals(f.Path, keep.Path) || alreadySorted.Contains(f.Path)) continue;
                    copyOf[f.Path] = keep.Path;
                }
            }

            var taken = new HashSet<string>();
            var moves = new List<PlannedMove>();
            foreach (var f in loose)
            {
                copyOf.TryGetValue(f.Path, out var keep);
                string cat = Categories.ForFile(f.Name).Name;
                string to = FileOps.FreeName(Path.Combine(folder, cat, f.Name), taken);
                moves.Add(new PlannedMove(f, to, cat, keep));
            }
            int oldFolders = includeSubfolders ? OldFolderCandidates(folder, destinationInside, null, null).Count : 0;
            return new SortPlan { Folder = folder, Moves = moves, Unreadable = found.unreadable, IncludeSubfolders = includeSubfolders, OldFolders = oldFolders };
        }

        public const string OldFoldersName = "Old folders";

        public static bool IsOldFoldersName(string name) => string.Equals(name, OldFoldersName, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The folders directly inside source that go into "Old folders" after a sort with subfolders included.
        /// Left alone: Old folders itself, hidden/system folders and links, and (when files are sorted inside the
        /// folder, typeFoldersStay) Tidy's own type folders. Also left alone: a folder holding a file that hasn't
        /// been moved yet (pendingFiles), or holding or being one of keepOut (another queued folder, the output folder).
        /// </summary>
        public static List<DirectoryInfo> OldFolderCandidates(string source, bool typeFoldersStay, IEnumerable<string> pendingFiles, IEnumerable<string> keepOut)
        {
            var pending = pendingFiles?.ToList() ?? new List<string>();
            var keep = keepOut?.Select(FileOps.Trim).ToList() ?? new List<string>();
            var result = new List<DirectoryInfo>();
            List<DirectoryInfo> dirs;
            try { dirs = new DirectoryInfo(source).EnumerateDirectories().ToList(); } catch { return result; }
            foreach (var d in dirs)
            {
                if (Safety.IsSkippedName(d.Name) || IsOldFoldersName(d.Name)) continue;
                if (typeFoldersStay && IsTypeFolderName(d.Name)) continue;
                FileAttributes a;
                try { a = d.Attributes; } catch { continue; }
                if ((a & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) != 0) continue;
                string full = FileOps.Trim(d.FullName);
                if (pending.Any(p => FileOps.IsInside(p, full))) continue;
                if (keep.Any(k => FileOps.PathComparer.Equals(k, full) || FileOps.IsInside(k, full))) continue;
                result.Add(d);
            }
            result.Sort((x, y) => Native.StrCmpLogicalW(x.Name, y.Name));
            return result;
        }

        public sealed class OldFoldersResult
        {
            public int Moved;
            public List<string> Notes = new List<string>();
            /// <summary>The undo log the folder moves were written to (null if nothing was moved).</summary>
            public string Log;
        }

        /// <summary>
        /// After the files are sorted: move every original subfolder of source, empty or not, with its own
        /// contents and nesting, into "Old folders" inside source. A name already in there becomes "name (2)".
        /// Each move is written to the undo log (logPath, or a new log) so Undo puts the folders back first.
        /// A folder that can't be moved (something inside is open) stays where it was and is listed in Notes.
        /// </summary>
        public static OldFoldersResult MoveOldFolders(string source, bool typeFoldersStay, IEnumerable<string> pendingFiles, IEnumerable<string> keepOut, string logPath)
        {
            var result = new OldFoldersResult { Log = logPath };
            var candidates = OldFolderCandidates(source, typeFoldersStay, pendingFiles, keepOut);
            if (candidates.Count == 0) return result;
            string oldRoot = Path.Combine(source, OldFoldersName);
            if (FileOps.Exists(oldRoot) && !FileOps.IsFolder(oldRoot))
            {
                result.Notes.Add("There's a file called Old folders here, so the old folders were left where they were.");
                return result;
            }
            bool newLog = logPath == null, madeRoot = false;
            RunLog log;
            try { log = logPath != null ? RunLog.Append(logPath) : new RunLog(source); }
            catch
            {
                result.Notes.Add("Couldn't start the undo log, so the old folders were left where they were.");
                return result;
            }
            try
            {
                result.Log = log.Path;
                if (!FileOps.IsFolder(oldRoot))
                {
                    Directory.CreateDirectory(oldRoot);
                    log.Made(oldRoot);
                    madeRoot = true;
                }
                foreach (var d in candidates)
                {
                    string from = FileOps.Trim(d.FullName);
                    try
                    {
                        string final = FileOps.MoveFolderNoReplace(from, Path.Combine(oldRoot, d.Name), 2);
                        log.MovedFolder(from, final);
                        result.Moved++;
                    }
                    catch (Exception e)
                    {
                        string missing = FileOps.MissingRoot(source);
                        result.Notes.Add($"{d.Name} stayed where it was: " + (missing != null ? $"{missing} isn't connected." : e.Message));
                        if (missing != null) break;
                    }
                }
            }
            catch (Exception e) { result.Notes.Add("Couldn't make the Old folders folder: " + e.Message); }
            finally { log.Close(); }
            if (result.Moved == 0)
            {
                if (madeRoot) FileOps.RemoveIfEmpty(oldRoot);
                if (newLog)
                {
                    try { FileOps.MoveNoReplace(log.Path, Path.Combine(source, Path.GetFileName(log.Path).Replace(RunLog.Prefix, RunLog.UndonePrefix))); } catch { }
                    result.Log = null;
                }
            }
            return result;
        }

        /// <summary>True for the names of the folders Tidy sorts into (Images, Documents, Duplicates...).</summary>
        public static bool IsTypeFolderName(string name) =>
            Categories.Everything.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// Every plain file in folder and all its subfolders, each once. Loose files come first, so they
        /// get the plain name when two files share one. When files are sorted inside folder itself
        /// (destinationInside), its type folders are not looked into: they're where files are going.
        /// </summary>
        public static List<FileItem> NestedFiles(string folder, Action<string> status, Func<bool> cancelled, bool destinationInside)
        {
            var files = Scanner.AllFiles(folder, 0, null, n => status?.Invoke($"Looking at files, including subfolders… {n} files"), cancelled,
                n => IsOldFoldersName(n) || (destinationInside && IsTypeFolderName(n)));
            files.Sort((a, b) =>
            {
                int da = a.RelativePath.IndexOf('\\') >= 0 ? 1 : 0, db = b.RelativePath.IndexOf('\\') >= 0 ? 1 : 0;
                return da != db ? da.CompareTo(db) : Native.StrCmpLogicalW(a.RelativePath, b.RelativePath);
            });
            return files;
        }

        /// <summary>Look through one or more folders (and their subfolders) for files that are exactly the same.</summary>
        public static ComparePlan PlanCompare(List<string> folders, Action<string> status = null, Func<bool> cancelled = null, bool includeSubfolders = true)
        {
            var all = new List<FileItem>();
            var perFolder = new List<int>();
            for (int i = 0; i < folders.Count; i++)
            {
                string folder = folders[i];
                string name = FileOps.NameOf(folder);
                status?.Invoke($"Looking inside {name}…");
                var files = includeSubfolders
                    ? Scanner.AllFiles(folder, i, Path.Combine(folder, DuplicatesFolder), n => status?.Invoke($"Looking inside {name}… {n} files"), cancelled)
                    : Scanner.LooseFiles(folder, i);
                perFolder.Add(files.Count);
                all.AddRange(files);
            }
            var found = Duplicates.Groups(all, (done, total) => status?.Invoke($"Comparing contents… {done} of {total}"), cancelled);
            var ordered = found.groups.Select(g => g.OrderBy(f => f.Root).ThenBy(f => f.Modified).ThenBy(f => f.Path, StringComparer.Ordinal).ToList())
                                      .OrderByDescending(Wasted).ToList();
            var sets = ordered.Select((copies, i) => new DupeSet { Id = i, Copies = copies, Keep = 0 }).ToList();
            return new ComparePlan { Folders = folders, Sets = sets, FilesPerFolder = perFolder, Scanned = all.Count, Unreadable = found.unreadable };
        }

        /// <summary>
        /// A Check Duplicates result built from the duplicates Sort Folder found: each original with its
        /// copies side by side, the original first and chosen to keep. Files are looked up fresh on
        /// disk, so anything moved or deleted since is left out.
        /// </summary>
        public static ComparePlan CompareFromSort(string folder, List<(string copy, string original)> pairs)
        {
            FileItem ItemFor(string path) => Scanner.Item(path, 0, FileOps.Relative(path, folder));
            var order = new List<string>();
            var groups = new Dictionary<string, List<FileItem>>(FileOps.PathComparer);
            foreach (var pair in pairs)
            {
                var copy = ItemFor(pair.copy);
                if (copy == null) continue;
                string key = pair.original;
                if (!groups.ContainsKey(key))
                {
                    var original = ItemFor(pair.original);
                    if (original == null) continue;
                    groups[key] = new List<FileItem> { original };
                    order.Add(key);
                }
                if (!groups[key].Any(f => FileOps.PathComparer.Equals(f.Path, copy.Path))) groups[key].Add(copy);
            }
            var sets = new List<DupeSet>();
            foreach (var key in order)
            {
                if (groups[key].Count > 1) sets.Add(new DupeSet { Id = sets.Count, Copies = groups[key], Keep = 0 });
            }
            int count = sets.SelectMany(s => s.Copies.Select(c => c.Path)).Distinct(FileOps.PathComparer).Count();
            return new ComparePlan { Folders = new List<string> { folder }, Sets = sets, FilesPerFolder = new List<int> { count }, Scanned = count, Unreadable = 0 };
        }

        /// <summary>True when both are on the same drive, so a file can be moved between them by renaming.</summary>
        public static bool SameDisk(string a, string b)
        {
            string va = VolumeOf(a), vb = VolumeOf(b);
            return va != null && vb != null && string.Equals(va, vb, StringComparison.OrdinalIgnoreCase);
        }

        static string VolumeOf(string path)
        {
            var mount = new StringBuilder(1024);
            if (!Native.GetVolumePathNameW(path, mount, mount.Capacity)) return null;
            var name = new StringBuilder(1024);
            if (Native.GetVolumeNameForVolumeMountPointW(mount.ToString(), name, name.Capacity)) return name.ToString();
            return mount.ToString(); // network shares have no volume name: compare the share instead
        }

        /// <summary>Space the extra copies in a set take up.</summary>
        static long Wasted(List<FileItem> group) => group.Count == 0 ? 0 : group[0].Size * (group.Count - 1);

        /// <summary>
        /// The moves for "Move extras to Duplicates": every copy except the one to keep goes into a
        /// Duplicates folder inside the folder it was found in, keeping its subfolder path. With a
        /// destination, they all go straight into that one folder instead (a name that's taken gets " (1)").
        /// </summary>
        public static Dictionary<int, List<PlannedMove>> CompareMoves(ComparePlan plan, string destination = null)
        {
            var byRoot = new Dictionary<int, List<PlannedMove>>();
            var taken = new HashSet<string>();
            foreach (var set in plan.Sets)
            {
                var keeper = set.Copies[set.Keep];
                for (int i = 0; i < set.Copies.Count; i++)
                {
                    if (i == set.Keep) continue;
                    var copy = set.Copies[i];
                    string root = plan.Folders[copy.Root];
                    string target = destination != null
                        ? Path.Combine(destination, copy.Name)
                        : Path.Combine(root, DuplicatesFolder, copy.RelativePath);
                    string to = FileOps.FreeName(target, taken);
                    if (!byRoot.TryGetValue(copy.Root, out var list)) byRoot[copy.Root] = list = new List<PlannedMove>();
                    list.Add(new PlannedMove(copy, to, DuplicatesFolder, keeper.Path));
                }
            }
            return byRoot;
        }

        /// <summary>
        /// For the Sort queue: the same moves as plan, but into destFolder (each source gets its own
        /// output subfolder) instead of inside the source folder.
        /// </summary>
        public static List<PlannedMove> Retarget(SortPlan plan, string destFolder)
        {
            var taken = new HashSet<string>();
            return plan.Moves.Select(m => new PlannedMove(m.File,
                FileOps.FreeName(Path.Combine(destFolder, m.Category, m.File.Name), taken), m.Category, m.CopyOf)).ToList();
        }

        /// <summary>A folder name for a source folder, safe to create: "E:" becomes "Drive E".</summary>
        public static string SafeFolderName(string source)
        {
            string name = FileOps.NameOf(source);
            if (name.Length == 2 && name[1] == ':') return "Drive " + char.ToUpperInvariant(name[0]);
            var bad = Path.GetInvalidFileNameChars();
            name = new string(name.Select(c => Array.IndexOf(bad, c) >= 0 ? '_' : c).ToArray()).Trim().TrimEnd('.');
            return name.Length == 0 ? "Folder" : name;
        }

        /// <summary>The folder name under parent, or "name (2)", "name (3)"... if that's taken on disk or already handed out.</summary>
        public static string FreeFolderName(string parent, string name, HashSet<string> taken)
        {
            string candidate = Path.Combine(parent, name);
            int n = 2;
            while (taken.Contains(candidate.ToLowerInvariant()) || FileOps.Exists(candidate))
            {
                candidate = Path.Combine(parent, $"{name} ({n})");
                n++;
            }
            taken.Add(candidate.ToLowerInvariant());
            return candidate;
        }

        /// <summary>
        /// Do the moves, writing each one to a log in root the moment it happens. foldersRoot is where new
        /// folders may be made and tracked for Undo (root itself when null). A file that can't be moved is
        /// left alone and listed in Retry. If a drive disappears the run stops and the rest are listed in Remaining.
        /// </summary>
        public static MoveOutcome Perform(List<PlannedMove> moves, string root, Action<int, int> progress = null, bool allowCopy = false, string foldersRoot = null)
        {
            var outcome = new MoveOutcome();
            if (moves.Count == 0) return outcome;
            string gone = FileOps.MissingRoot(root) ?? FileOps.MissingRoot(moves[0].To);
            if (gone != null)
            {
                outcome.Interrupted = true; outcome.Missing = gone; outcome.Remaining = moves.ToList();
                return outcome;
            }
            RunLog log;
            try { log = new RunLog(root); }
            catch
            {
                outcome.Failed = moves.Select(m => $"{m.File.Name}: couldn't start the undo log, so nothing was moved.").ToList();
                outcome.Retry = moves.ToList();
                return outcome;
            }
            try
            {
                outcome.Logs.Add(log.Path);
                for (int i = 0; i < moves.Count; i++)
                {
                    var move = moves[i];
                    try
                    {
                        FileOps.MakeFolders(move.To, foldersRoot ?? root, log.Made);
                        string final = FileOps.MoveOrCopy(move.From, move.To, allowCopy);
                        log.Moved(move.From, final);
                        outcome.Moved.Add(new DoneMove { Plan = move, Now = final });
                    }
                    catch (Exception e)
                    {
                        string missing = FileOps.MissingRoot(move.From) ?? FileOps.MissingRoot(move.To);
                        if (missing != null)
                        {
                            // a drive went away: stop here. The original of this file was never removed.
                            outcome.Interrupted = true; outcome.Missing = missing;
                            outcome.Remaining = moves.Skip(i).ToList();
                            break;
                        }
                        outcome.Failed.Add($"{move.File.Name}: {e.Message}");
                        outcome.Retry.Add(move);
                    }
                    progress?.Invoke(i + 1, moves.Count);
                }
            }
            finally { log.Close(); }
            if (outcome.Moved.Count == 0)
            {
                // nothing moved, so there's nothing to undo: set the empty log aside
                string undone = Path.Combine(root, Path.GetFileName(log.Path).Replace(RunLog.Prefix, RunLog.UndonePrefix));
                try { FileOps.MoveNoReplace(log.Path, undone); } catch { }
                outcome.Logs.Clear();
            }
            return outcome;
        }

        /// <summary>
        /// Before moving: if files have to be copied to another drive and it doesn't have room for them
        /// all, says how much is needed and how much is free. Null when everything fits.
        /// </summary>
        public static Shortfall SpaceShortfall(IEnumerable<PlannedMove> moves)
        {
            var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            var where = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in moves)
            {
                string anc = FileOps.ExistingAncestor(Path.GetDirectoryName(m.To));
                if (anc == null || SameDisk(m.From, anc)) continue;
                string key = VolumeOf(anc) ?? anc;
                need[key] = (need.TryGetValue(key, out var n) ? n : 0) + m.File.Size;
                where[key] = anc;
            }
            foreach (var kv in need)
            {
                long free = FileOps.FreeSpace(where[kv.Key]);
                if (free >= 0 && free < kv.Value)
                    return new Shortfall { Needed = kv.Value, Free = free, Where = (Path.GetPathRoot(where[kv.Key]) ?? where[kv.Key]).TrimEnd('\\') };
            }
            return null;
        }

        /// <summary>
        /// With "Include Subfolder Contents" on, a folder inside another chosen folder is already covered
        /// by it: returns the folders without those, and says which were left out.
        /// </summary>
        public static List<string> DropInner(IEnumerable<string> folders, out List<string> leftOut)
        {
            var all = folders.ToList();
            var left = all.Where(f => all.Any(o => FileOps.IsInside(f, o))).ToList();
            leftOut = left;
            return all.Where(f => !left.Contains(f)).ToList();
        }
    }
}
