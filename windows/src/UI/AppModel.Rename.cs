using System;
using System.Collections.Generic;
using System.Linq;
using Tidy.Core;

namespace Tidy.UI
{
    public enum NoticeKind { Info, Done, Skipped, Changed, Stopped, Undone, Problem }

    /// <summary>The message at the top of the Rename page.</summary>
    public sealed class RenameNotice
    {
        public NoticeKind Kind;
        public string Title, Body;
        public List<string> Lines = new List<string>();
        public bool CanTryAgain, CanContinue, CanUndo;
    }

    /// <summary>The Rename tab: the folders, the rules, the preview, and what Rename and Undo do.</summary>
    public sealed partial class AppModel
    {
        public List<string> RenameFolders = new List<string>();
        /// <summary>"Include Subfolder Contents" on Rename: off unless the person turns it on.</summary>
        public bool IncludeSubRename { get; private set; }
        public RenameRules Rules = new RenameRules();
        /// <summary>Counts up when the rules are cleared (after a rename), so the page empties its boxes.</summary>
        public int RulesVersion;
        public List<RenameRow> RenameRows = new List<RenameRow>();
        public RenamePlanInfo PlanInfo = new RenamePlanInfo();
        public StatusLine RenameStatus = new StatusLine("");
        public RenameNotice Notice;
        public bool HasRenameUndo { get; private set; }
        public bool RenameScanning { get; private set; }
        /// <summary>Files that were skipped (open in another app, for instance) and can be tried again.</summary>
        List<RenameRow> retryRows = new List<RenameRow>();
        /// <summary>Files not renamed because the run stopped.</summary>
        List<RenameRow> pendingRows = new List<RenameRow>();
        readonly Dictionary<string, HashSet<string>> diskNames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A batch of more files than this asks before it renames.</summary>
        public const int RenameConfirmOver = 100;

        public IEnumerable<RenameRow> LiveRows => RenameRows.Where(r => r.WillRename);
        public int LiveCount => RenameRows.Count(r => r.WillRename);
        public bool CanRename => !Busy && !RenameScanning && LiveCount > 0;
        public bool CanRenameUndo => !Busy && HasRenameUndo;

        // MARK: Folders

        public void ChooseRename()
        {
            if (Busy) return;
            var picked = Shell.PickFolders(Owner, "Choose folders to rename files in", "Add", true, null);
            if (picked.Count > 0) AddRenameFolders(picked);
        }

        public void AddRenameFolders(IEnumerable<string> paths)
        {
            if (Busy) return;
            var messages = new List<string>();
            int added = 0;
            foreach (var raw in paths)
            {
                string url;
                try { url = Safety.Normalized(raw); } catch { messages.Add($"Can't find a folder at {raw}."); continue; }
                if (!FileOps.IsFolder(url)) { messages.Add($"Can't find a folder at {url}. Check the name."); continue; }
                var reason = Safety.RefusalReason(url);
                if (reason != null) { messages.Add(reason); continue; }
                if (RenameFolders.Any(f => FileOps.PathComparer.Equals(f, url))) { messages.Add($"{Fmt.Name(url)} is already in the list."); continue; }
                // a folder inside another one in the list would have its files renamed twice
                var outer = RenameFolders.FirstOrDefault(f => IncludeSubRename && FileOps.IsInside(url, f));
                if (outer != null) { messages.Add($"{Fmt.Name(url)} left out: it's inside {Fmt.Name(outer)}, which already includes its subfolders."); continue; }
                if (IncludeSubRename)
                    foreach (var f in RenameFolders.Where(f => FileOps.IsInside(f, url)).ToList())
                    { RenameFolders.Remove(f); messages.Add($"{Fmt.Name(f)} left out: it's inside {Fmt.Name(url)}, which already includes its subfolders."); }
                RenameFolders.Add(url);
                added++;
            }
            Notice = messages.Count > 0 ? new RenameNotice { Kind = NoticeKind.Problem, Title = added == 0 ? "Folder not added" : "Some folders were left out", Body = string.Join(" ", messages) } : null;
            if (added == 0) { Notify(); return; }
            Rescan();
        }

        public void RemoveRenameFolder(string folder)
        {
            if (Busy) return;
            RenameFolders.RemoveAll(f => FileOps.PathComparer.Equals(f, folder));
            Notice = null;
            if (RenameFolders.Count == 0) { RenameRows = new List<RenameRow>(); Rules = new RenameRules(); RulesVersion++; RefreshUndoFlag(); Notify(); return; }
            Rescan();
        }

        void SetIncludeSubRename(bool on)
        {
            IncludeSubRename = on;
            if (on)
            {
                var kept = Planner.DropInner(RenameFolders, out var left);
                if (left.Count > 0)
                {
                    RenameFolders = kept;
                    Notice = new RenameNotice { Kind = NoticeKind.Problem, Title = "Some folders were left out", Body = $"{string.Join(", ", left.Select(Fmt.Name))} left out: it's inside another folder in the list, which already includes its subfolders." };
                }
            }
            if (RenameFolders.Count > 0) Rescan(); else Notify();
        }

        void RefreshUndoFlag() => HasRenameUndo = RenameFolders.Any(f => RunLog.Latest(f, RunLog.RenamePrefix) != null);

        // MARK: Looking at the files

        /// <summary>Read every folder again, then work out the new names. Nothing is changed on disk.</summary>
        public void Rescan()
        {
            if (Busy) return;
            var folders = RenameFolders.ToList();
            bool subs = IncludeSubRename;
            var oldOn = RenameRows.Where(r => !r.On).Select(r => r.OldPath).ToHashSet(FileOps.PathComparer);
            RenameScanning = true;
            RenameStatus = new StatusLine("Looking at the files…");
            Notify();
            Run(_ =>
            {
                var rows = new List<RenameRow>();
                var names = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in folders)
                {
                    foreach (var r in RenamePlanner.Scan(f, subs))
                    {
                        rows.Add(r);
                        if (!names.ContainsKey(r.Dir)) names[r.Dir] = RenamePlanner.NamesOnDisk(r.Dir);
                    }
                }
                return (rows, names);
            }, res =>
            {
                RenameScanning = false;
                foreach (var r in res.rows) if (oldOn.Contains(r.OldPath)) r.On = false;
                RenameRows = res.rows;
                diskNames.Clear();
                foreach (var kv in res.names) diskNames[kv.Key] = kv.Value;
                RenameStatus = new StatusLine("");
                RefreshUndoFlag();
                Replan();
            });
        }

        /// <summary>The rules or the ticks changed: work out the names again (no disk access).</summary>
        public void Replan()
        {
            PlanInfo = RenamePlanner.Plan(RenameRows, Rules, d => diskNames.TryGetValue(d, out var s) ? s : new HashSet<string>());
            Notify();
        }

        /// <summary>The rules or ticks changed: only the preview needs to be drawn again.</summary>
        public event Action PreviewChanged;
        public void RulesChanged()
        {
            PlanInfo = RenamePlanner.Plan(RenameRows, Rules, d => diskNames.TryGetValue(d, out var s) ? s : new HashSet<string>());
            if (Notice != null && Notice.Kind != NoticeKind.Problem) { Notice = null; Notify(false); }
            PreviewChanged?.Invoke();
            Notify(false);
        }

        public void DismissNotice() { Notice = null; Notify(); }

        // MARK: Rename

        public void RenameNow()
        {
            if (!CanRename) return;
            var live = LiveRows.ToList();
            bool inSubfolders = IncludeSubRename && live.Any(r => !FileOps.PathComparer.Equals(FileOps.Trim(r.Dir), FileOps.Trim(r.Root)));
            if (inSubfolders || live.Count > RenameConfirmOver)
            {
                string title = $"Rename {Fmt.Plural(live.Count, "file")}" + (inSubfolders ? " including subfolders?" : "?");
                string text = (live.Count > RenameConfirmOver ? $"That is a lot of files. Check the list first: one wrong rule would change {live.Count:N0} names. " : "")
                    + (inSubfolders ? "Files inside subfolders will be renamed too. " : "")
                    + "Shortcuts, links and projects that point to the old names may stop working. Undo puts every name back.";
                if (!Confirm(title, text)) return;
            }
            StartRun(live, true);
        }

        void StartRun(List<RenameRow> live, bool check)
        {
            RenameStatus = new StatusLine($"Renaming {Fmt.Plural(live.Count, "file")}…");
            Notice = null;
            var rules = Rules;
            Run(relay =>
            {
                var logs = new Dictionary<string, RunLog>(StringComparer.OrdinalIgnoreCase);
                RunLog LogFor(string root)
                {
                    if (!logs.TryGetValue(root, out var l)) logs[root] = l = new RunLog(root, DateTime.Now, RunLog.RenamePrefix);
                    return l;
                }
                try
                {
                    return RenameRunner.Run(live, LogFor, check, () => relay.IsCancelled,
                        (d, t) => relay.Send($"Renamed {d} of {t}", t == 0 ? -1 : (double)d / t));
                }
                finally { foreach (var l in logs.Values) l.Close(); }
            }, o => Finished(o, live.Count));
        }

        void Finished(RenameOutcome o, int attempted)
        {
            retryRows = new List<RenameRow>(); pendingRows = new List<RenameRow>();
            RenameStatus = new StatusLine("");
            if (o.Changed.Count > 0)
            {
                // nothing was renamed: say what changed, look at the folders again and keep the rules
                var n = new RenameNotice { Kind = NoticeKind.Changed, Title = $"Nothing was renamed: {Fmt.Plural(o.Changed.Count, "file")} changed since the preview",
                    Body = "Tidy checks every file right before it renames. The list was refreshed. Check it, then press Rename again." };
                n.Lines.AddRange(o.Changed.Take(6).Select(c => $"{c.row.OldName}: {c.why}"));
                if (o.Changed.Count > 6) n.Lines.Add($"and {o.Changed.Count - 6} more");
                Notice = n;
                Rescan();
                return;
            }
            var n2 = new RenameNotice();
            retryRows = o.Skipped.Select(s => s.row).ToList();
            pendingRows = o.Remaining.ToList();
            n2.Lines.AddRange(o.Skipped.Take(8).Select(s => $"{s.row.OldName}: {s.why}"));
            if (o.Skipped.Count > 8) n2.Lines.Add($"and {o.Skipped.Count - 8} more");
            if (o.MissingDrive != null || o.Cancelled)
            {
                n2.Kind = NoticeKind.Stopped;
                n2.Title = o.MissingDrive != null ? $"Renaming stopped: {o.MissingDrive} was disconnected" : "Renaming stopped";
                n2.Body = $"Renamed {o.Done.Count} of {attempted}. The rest keep their old names. " + (o.MissingDrive != null ? "Connect the drive, then Continue, or Undo to put the renamed ones back." : "Continue or Undo.");
                n2.CanContinue = pendingRows.Count > 0; n2.CanUndo = o.Done.Count > 0; n2.CanTryAgain = false;
            }
            else if (o.Skipped.Count > 0)
            {
                n2.Kind = NoticeKind.Skipped;
                n2.Title = $"Renamed {Fmt.Plural(o.Done.Count, "file")}, skipped {o.Skipped.Count}";
                n2.Body = "Skipped files keep their old names. Files open in another app can be tried again. Files Windows didn't allow need a change in Windows first.";
                n2.CanTryAgain = true; n2.CanUndo = o.Done.Count > 0;
            }
            else
            {
                n2.Kind = NoticeKind.Done;
                n2.Title = $"Done. Renamed {Fmt.Plural(o.Done.Count, "file")}";
                n2.Body = "Nothing was overwritten. Shortcuts or links that point to the old names may stop working. Undo puts the names back and stays available after you close Tidy.";
                n2.CanUndo = true;
                n2.Lines.AddRange(o.Done.Take(8).Select(r => $"{r.OldName} → {r.NewName}"));
                if (o.Done.Count > 8) n2.Lines.Add($"and {o.Done.Count - 8} more");
            }
            Notice = n2;
            // the rules were used, so they are cleared: the new names must not be renamed a second time
            Rules = new RenameRules(); RulesVersion++;
            Rescan();
        }

        public void RenameTryAgain()
        {
            if (Busy || retryRows.Count == 0) return;
            var rows = retryRows.Where(r => FileOps.Exists(r.OldPath) || r.TempPath != null).ToList();
            if (rows.Count == 0) { Rescan(); return; }
            StartRun(rows, true);
        }

        public void RenameContinue()
        {
            if (Busy || pendingRows.Count == 0) return;
            var missing = pendingRows.Select(r => FileOps.MissingRoot(r.Dir)).FirstOrDefault(m => m != null);
            if (missing != null) { Notice = new RenameNotice { Kind = NoticeKind.Problem, Title = $"{missing} is still not connected", Body = "Connect it and press Continue again. Nothing was changed.", CanContinue = true, CanUndo = true }; Notify(); return; }
            StartRun(pendingRows.ToList(), false);
        }

        // MARK: Undo

        public void UndoRename()
        {
            if (Busy) return;
            var logs = RenameFolders.Select(f => RunLog.Latest(f, RunLog.RenamePrefix)).Where(l => l != null).ToList();
            if (logs.Count == 0) { Notice = new RenameNotice { Kind = NoticeKind.Problem, Title = "There's nothing to undo here", Body = "Add the folder you renamed files in, then press Undo last." }; Notify(); return; }
            var missing = logs.SelectMany(RunLog.MissingRoots).FirstOrDefault();
            if (missing != null)
            {
                Notice = new RenameNotice { Kind = NoticeKind.Problem, Title = "Cannot undo yet", Body = $"Connect {missing} to undo. Nothing was changed." };
                Notify();
                return;
            }
            RenameStatus = new StatusLine("Putting names back…");
            Notice = null;
            Run(_ =>
            {
                var total = new RunLog.UndoResult();
                foreach (var log in logs)
                {
                    var r = RunLog.Undo(log);
                    total.Back += r.Back; total.Renamed += r.Renamed; total.Missing += r.Missing; total.Failed += r.Failed;
                }
                return total;
            }, r =>
            {
                RenameStatus = new StatusLine("");
                var parts = new List<string>();
                if (r.Renamed > 0) parts.Add($"{Fmt.Plural(r.Renamed, "file")} could not take the old name because another file has it now, so they got \"(1)\" added.");
                if (r.Missing > 0) parts.Add($"{Fmt.Plural(r.Missing, "file")} are not there any more.");
                if (r.Failed > 0) parts.Add($"{Fmt.Plural(r.Failed, "file")} could not be changed (open in another app?).");
                Notice = new RenameNotice
                {
                    Kind = NoticeKind.Undone,
                    Title = $"Undone. {Fmt.Plural(r.Back, "file has", "files have")} the old name back.",
                    Body = parts.Count == 0 ? "Everything is back as it was." : string.Join(" ", parts),
                };
                retryRows = new List<RenameRow>(); pendingRows = new List<RenameRow>();
                Rescan();
            });
        }
    }
}
