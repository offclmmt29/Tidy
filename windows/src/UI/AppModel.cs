using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>Passes progress text from background work to the window, at most ten times a second.</summary>
    public sealed class ProgressRelay
    {
        readonly Action<string> post;
        DateTime last = DateTime.MinValue;
        volatile bool cancelled;
        readonly object gate = new object();

        public ProgressRelay(Action<string> post) { this.post = post; }

        public void Send(string text)
        {
            bool due;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                due = (now - last).TotalSeconds > 0.1;
                if (due) last = now;
            }
            if (due) Application.Current?.Dispatcher.BeginInvoke(new Action(() => post(text)));
        }

        public void Cancel() => cancelled = true;
        public bool IsCancelled => cancelled;
    }

    public sealed class StatusLine
    {
        public string Text;
        public bool IsError;
        public StatusLine(string text, bool isError = false) { Text = text; IsError = isError; }
    }

    public enum Tab { Sort, Dupes }
    public enum ViewMode { Grid, List }

    public enum SortKind { Empty, Working, Preview, Done, Message }
    public sealed class SortState
    {
        public SortKind Kind;
        public SortPlan Plan;
        public string Folder;
        public MoveOutcome Outcome;
        public string Title, Body;
        public static SortState Empty => new SortState { Kind = SortKind.Empty };
    }

    public enum CompareKind { Empty, Working, Results, Done, Message }
    public sealed class CompareState
    {
        public CompareKind Kind;
        public ComparePlan Plan;
        public List<string> Folders;
        public List<DoneMove> Moved;
        public int Failed;
        public string Destination;
        public string Title, Body;
        public static CompareState Empty => new CompareState { Kind = CompareKind.Empty };
    }

    /// <summary>Everything the window shows, and what each button does. Same behaviour as the Mac app.</summary>
    public sealed class AppModel
    {
        public static readonly AppModel Shared = new AppModel();

        /// <summary>Something changed: the window redraws its bars, and the page if contentChanged.</summary>
        public event Action<bool> Changed;
        void Notify(bool content = true) => Changed?.Invoke(content);

        Tab tab = Tab.Sort;
        public Tab Tab
        {
            get => tab;
            set
            {
                if (tab == value) return;
                var old = tab;
                tab = value;
                Notify();
                // Coming back to Sort Folder after moving or putting back duplicates there:
                // look at the folder again so the list matches what's on disk now.
                if (tab == Tab.Sort && old != Tab.Sort && sortNeedsRefresh)
                {
                    sortNeedsRefresh = false;
                    if (SortState.Kind == SortKind.Preview) Preview();
                }
            }
        }
        bool sortNeedsRefresh;
        public bool Busy { get; private set; }

        // Sort Folder
        public string Folder;
        public string PathText = "";
        public SortState SortState = SortState.Empty;
        public bool ShowAllDuplicates;
        public StatusLine SortStatus = new StatusLine("Choose a folder above, or drop one on this window. Then press Preview.");
        ViewMode viewMode = Settings.Get("viewMode") == "list" ? ViewMode.List : ViewMode.Grid;
        public ViewMode ViewMode
        {
            get => viewMode;
            set { if (viewMode == value) return; viewMode = value; Settings.Set("viewMode", value == ViewMode.List ? "list" : "grid"); Notify(); }
        }

        // Check Duplicates
        public List<string> CompareFolders = new List<string>();
        public CompareState CompareState = CompareState.Empty;
        public StatusLine CompareStatus = new StatusLine("Add one or more folders, then press Compare.");
        /// <summary>Where "Move extras" puts duplicates. null: a Duplicates folder inside each folder.</summary>
        public string CompareDestination = Settings.Get("compareDestination");

        ProgressRelay relay;
        public Window Owner;

        AppModel()
        {
            var saved = Settings.Get("folder");
            if (saved != null) { Folder = saved; PathText = saved; }
            CompareFolders = Settings.GetList("compareFolders");
            if (CompareFolders.Count > 0) CompareStatus = new StatusLine(ReadyText(CompareFolders.Count));
        }

        public StatusLine Status => Tab == Tab.Sort ? SortStatus : CompareStatus;

        void SetStatus(string text, bool error = false)
        {
            if (Tab == Tab.Sort) SortStatus = new StatusLine(text, error); else CompareStatus = new StatusLine(text, error);
            Notify(false);
        }

        // MARK: Picking folders

        public void Choose()
        {
            if (Busy) return;
            bool dupes = Tab == Tab.Dupes;
            var picked = Shell.PickFolders(Owner,
                dupes ? "Choose folders to check for duplicates" : "Choose a folder to sort",
                dupes ? "Add" : "Choose", dupes, dupes ? null : Folder);
            if (picked.Count == 0) return;
            if (!dupes) UseFolder(picked[0]); else AddCompareFolders(picked);
        }

        /// <summary>Folders dropped on the window or on Tidy.exe.</summary>
        public void HandleDrop(IEnumerable<string> paths)
        {
            var folders = paths.Where(FileOps.IsFolder).ToList();
            if (folders.Count == 0) { SetStatus("Drop a folder, not a file.", true); return; }
            if (Tab == Tab.Sort) UseFolder(folders[0]); else AddCompareFolders(folders);
        }

        public void UsePathText()
        {
            var p = (PathText ?? "").Trim().Trim('"', '\'');
            if (p.Length == 0) { SetStatus("Type or choose a folder first.", true); return; }
            UseFolder(p);
        }

        public void UseFolder(string raw)
        {
            if (Busy) return;
            string url;
            try { url = Safety.Normalized(raw); }
            catch { SetStatus($"Can't find a folder at {raw}. Check the name.", true); return; }
            PathText = url;
            if (!FileOps.IsFolder(url)) { SetStatus($"Can't find a folder at {url}. Check the name.", true); return; }
            var reason = Safety.RefusalReason(url);
            if (reason != null) { SortState = SortState.Empty; SetStatus(reason, true); Notify(); return; }
            Folder = url;
            Settings.Set("folder", url);
            Preview();
        }

        static bool CanRead(string folder)
        {
            try { System.IO.Directory.EnumerateFileSystemEntries(folder).FirstOrDefault(); return true; } catch { return false; }
        }

        const string AccessHelp = "Check that it's still there and that your Windows account is allowed to open it.";

        // MARK: Background work

        void Run<T>(Func<ProgressRelay, T> work, Action<T> finish)
        {
            Busy = true;
            var r = new ProgressRelay(text => { if (Busy) SetStatus(text); });
            relay = r;
            Notify(false);
            var ui = TaskScheduler.FromCurrentSynchronizationContext();
            Task.Factory.StartNew(() => work(r), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ContinueWith(t =>
                {
                    relay = null;
                    Busy = false;
                    if (t.IsFaulted)
                    {
                        App.Log("background work failed: " + t.Exception);
                        if (Tab == Tab.Sort && SortState.Kind == SortKind.Working) SortState = SortState.Empty;
                        if (Tab == Tab.Dupes && CompareState.Kind == CompareKind.Working) CompareState = CompareState.Empty;
                        SetStatus("Something went wrong: " + t.Exception?.InnerException?.Message, true);
                        Notify();
                        return;
                    }
                    finish(t.Result);
                    Notify();
                }, ui);
        }

        public bool IsScanning =>
            Busy && ((Tab == Tab.Sort && SortState.Kind == SortKind.Working) || (Tab == Tab.Dupes && CompareState.Kind == CompareKind.Working));

        public void Stop() { relay?.Cancel(); SetStatus("Stopping…"); }

        // MARK: Sort Folder

        public void Preview()
        {
            if (Busy) return;
            if (Folder == null) { SetStatus("Choose a folder first.", true); return; }
            var reason = Safety.RefusalReason(Folder);
            if (reason != null) { SetStatus(reason, true); return; }
            if (!CanRead(Folder)) { SetStatus($"Tidy can't open {Fmt.Name(Folder)}. " + AccessHelp, true); return; }
            string folder = Folder;
            SortState = new SortState { Kind = SortKind.Working };
            ShowAllDuplicates = false;
            SortStatus = new StatusLine("Looking at files…");
            Notify();
            // Duplicates are only counted and flagged here; they're sorted by type like everything
            // else. Check Duplicates is where copies get moved aside.
            Run(r => Planner.PlanSort(folder, r.Send, () => r.IsCancelled), plan =>
            {
                SortState = new SortState { Kind = SortKind.Preview, Plan = plan };
                var text = plan.Moves.Count == 0 ? "Nothing to do here." : "Check the list, then press Move files. Nothing moves until you do.";
                if (plan.Unreadable > 0) text += $" {Fmt.Plural(plan.Unreadable, "file")} couldn't be read for the duplicate check, so they'll just be sorted by type.";
                SortStatus = new StatusLine(text);
            });
        }

        public bool CanMove => !Busy && SortState.Kind == SortKind.Preview && SortState.Plan.Moves.Count > 0;

        public void MoveFiles()
        {
            if (!CanMove) return;
            var plan = SortState.Plan;
            int total = plan.Moves.Count;
            SortStatus = new StatusLine("Moving…");
            Run(r => Planner.Perform(plan.Moves, plan.Folder, (done, _) => r.Send($"Moving… {done} of {total}")), outcome =>
            {
                foreach (var m in outcome.Moved) Thumbs.Alias(m.Plan.From, m.Now);
                SortState = new SortState { Kind = SortKind.Done, Folder = plan.Folder, Outcome = outcome };
                var text = $"Done. {outcome.Moved.Count} moved.";
                if (outcome.Failed.Count > 0) text += $" {outcome.Failed.Count} couldn't be moved and stayed where they were.";
                SortStatus = new StatusLine(text + " Nothing was deleted.");
            });
        }

        public void UndoSort()
        {
            if (Busy) return;
            if (Folder == null) { SetStatus("Choose the folder you tidied first.", true); return; }
            var log = RunLog.Latest(Folder);
            if (log == null) { SetStatus($"There's nothing to undo in {Fmt.Name(Folder)}."); return; }
            SortStatus = new StatusLine("Putting files back…");
            Run(_ => RunLog.Undo(log), r =>
            {
                SortState = new SortState { Kind = SortKind.Message, Title = $"Put back {Fmt.Plural(r.Back, "file")}", Body = UndoDetail(r) };
                SortStatus = new StatusLine("Undo finished.");
            });
        }

        static string UndoDetail(RunLog.UndoResult r)
        {
            var parts = new List<string>();
            if (r.Renamed > 0) parts.Add($"{Fmt.Plural(r.Renamed, "file")} had their old spot taken, so they got \"(1)\" added to the name.");
            if (r.Missing > 0) parts.Add($"{Fmt.Plural(r.Missing, "file")} had been moved or deleted since, so they were skipped.");
            if (r.Failed > 0) parts.Add($"{Fmt.Plural(r.Failed, "file")} couldn't be moved back.");
            return parts.Count == 0 ? "Everything is where it was before." : string.Join(" ", parts);
        }

        /// <summary>
        /// The "Compare in Check Duplicates" button: opens Check Duplicates with only this folder in the
        /// list and each duplicate Sort Folder found shown beside its original.
        /// </summary>
        public void CompareSortDuplicates()
        {
            if (Busy) return;
            string folder;
            var pairs = new List<(string copy, string original)>();
            if (SortState.Kind == SortKind.Preview)
            {
                folder = SortState.Plan.Folder;
                foreach (var m in SortState.Plan.Moves) if (m.CopyOf != null) pairs.Add((m.From, m.CopyOf));
            }
            else if (SortState.Kind == SortKind.Done)
            {
                folder = SortState.Folder;
                var now = new Dictionary<string, string>(FileOps.PathComparer);
                foreach (var m in SortState.Outcome.Moved) now[m.Plan.From] = m.Now;
                foreach (var m in SortState.Outcome.Moved)
                    if (m.Plan.CopyOf != null) pairs.Add((m.Now, now.TryGetValue(m.Plan.CopyOf, out var o) ? o : m.Plan.CopyOf));
            }
            else return;
            CompareFolders = new List<string> { folder };
            SaveCompareFolders();
            tab = Tab.Dupes;
            CompareState = new CompareState { Kind = CompareKind.Working };
            CompareStatus = new StatusLine("Looking at the duplicates…");
            Notify();
            Run(_ => Planner.CompareFromSort(folder, pairs), plan =>
            {
                CompareState = new CompareState { Kind = CompareKind.Results, Plan = plan };
                CompareStatus = new StatusLine(plan.Sets.Count == 0
                    ? "Those duplicates aren't there any more."
                    : "Each duplicate is next to its original. Choose which copy to keep, then press Move extras to Duplicates.");
            });
        }

        // MARK: Check Duplicates

        public void AddCompareFolders(IEnumerable<string> paths)
        {
            if (Busy) return;
            var messages = new List<string>();
            foreach (var raw in paths)
            {
                string url;
                try { url = Safety.Normalized(raw); } catch { messages.Add($"Can't find a folder at {raw}."); continue; }
                var reason = Safety.RefusalReason(url);
                if (reason != null) { messages.Add(reason); continue; }
                if (CompareFolders.Any(f => FileOps.PathComparer.Equals(f, url))) { messages.Add($"{Fmt.Name(url)} is already in the list."); continue; }
                var other = CompareFolders.FirstOrDefault(f => FileOps.IsInside(url, f) || FileOps.IsInside(f, url));
                if (other != null)
                {
                    messages.Add($"{Fmt.Name(url)} and {Fmt.Name(other)} are inside one another. Tidy already looks inside subfolders, so add just the outer one.");
                    continue;
                }
                CompareFolders.Add(url);
            }
            SaveCompareFolders();
            CompareState = CompareState.Empty;
            CompareStatus = messages.Count > 0 ? new StatusLine(messages[0], true) : new StatusLine(ReadyText(CompareFolders.Count));
            Notify();
        }

        static string ReadyText(int n)
        {
            if (n == 0) return "Add one or more folders, then press Compare.";
            if (n == 1) return "Press Compare to find copies inside this folder and its subfolders, or add more folders.";
            return $"{n} folders ready. Press Compare.";
        }

        public void ChooseDestination()
        {
            if (Busy) return;
            var picked = Shell.PickFolders(Owner, "Choose where Move extras puts the duplicate copies", "Choose", false, CompareDestination);
            if (picked.Count == 0) return;
            SetDestination(picked[0]);
        }

        public void SetDestination(string raw)
        {
            if (raw == null)
            {
                CompareDestination = null;
                Settings.Set("compareDestination", null);
                CompareStatus = new StatusLine("Duplicates will go into a Duplicates folder inside each folder.");
                Notify();
                return;
            }
            string url = Safety.Normalized(raw);
            var reason = Safety.RefusalReason(url);
            if (reason != null) { CompareStatus = new StatusLine(reason, true); Notify(); return; }
            CompareDestination = url;
            Settings.Set("compareDestination", url);
            CompareStatus = new StatusLine($"Duplicates will go into {Fmt.Name(url)}.");
            Notify();
        }

        public void RemoveCompareFolder(string folder)
        {
            if (Busy) return;
            CompareFolders.RemoveAll(f => FileOps.PathComparer.Equals(f, folder));
            SaveCompareFolders();
            CompareState = CompareState.Empty;
            CompareStatus = new StatusLine("Folder removed from the list.");
            Notify();
        }

        void SaveCompareFolders() => Settings.SetList("compareFolders", CompareFolders);

        public void Compare()
        {
            if (Busy) return;
            if (CompareFolders.Count == 0) { CompareStatus = new StatusLine("Add a folder to check first.", true); Notify(); return; }
            var missing = CompareFolders.FirstOrDefault(f => !CanRead(f));
            if (missing != null)
            {
                CompareStatus = new StatusLine($"Tidy can't open {Fmt.Name(missing)}. If it's on a drive, plug it in. " + AccessHelp, true);
                Notify();
                return;
            }
            var folders = CompareFolders.ToList();
            CompareState = new CompareState { Kind = CompareKind.Working };
            CompareStatus = new StatusLine("Looking inside folders…");
            Notify();
            Run(r => Planner.PlanCompare(folders, r.Send, () => r.IsCancelled), plan =>
            {
                CompareState = new CompareState { Kind = CompareKind.Results, Plan = plan };
                var text = plan.Sets.Count == 0 ? "No duplicates found." : "Choose which copy to keep in each set, then press Move extras to Duplicates.";
                if (plan.Unreadable > 0) text += $" {Fmt.Plural(plan.Unreadable, "file")} couldn't be read and were left out.";
                CompareStatus = new StatusLine(text);
            });
        }

        /// <summary>Choose which copy to keep. Redraws only the set (the window updates it in place).</summary>
        public void Keep(int set, int copy)
        {
            if (Busy || CompareState.Kind != CompareKind.Results) return;
            var s = CompareState.Plan.Sets.FirstOrDefault(x => x.Id == set);
            if (s == null) return;
            s.Keep = copy;
        }

        public bool CanMoveExtras => !Busy && CompareState.Kind == CompareKind.Results && CompareState.Plan.Sets.Count > 0;

        public void MoveExtras()
        {
            if (!CanMoveExtras) return;
            var plan = CompareState.Plan;
            var destination = CompareDestination;
            if (destination != null)
            {
                if (!FileOps.IsFolder(destination))
                {
                    CompareStatus = new StatusLine($"Can't find the destination folder {Fmt.Name(destination)}. If it's on a drive, plug it in, or choose another.", true);
                    Notify();
                    return;
                }
                var other = plan.Folders.FirstOrDefault(f => !Planner.SameDisk(f, destination));
                if (other != null)
                {
                    CompareStatus = new StatusLine($"{Fmt.Name(destination)} is on a different drive from {Fmt.Name(other)}. Tidy never copies and then deletes, so it can only move files to a destination on the same drive. Choose a destination on that drive.", true);
                    Notify();
                    return;
                }
            }
            var byRoot = Planner.CompareMoves(plan, destination);
            CompareStatus = new StatusLine("Moving…");
            Run(r =>
            {
                var all = new MoveOutcome();
                foreach (var kv in byRoot.OrderBy(k => k.Key))
                {
                    r.Send($"Moving extras in {Fmt.Name(plan.Folders[kv.Key])}…");
                    var o = Planner.Perform(kv.Value, plan.Folders[kv.Key]);
                    all.Moved.AddRange(o.Moved); all.Failed.AddRange(o.Failed); all.Logs.AddRange(o.Logs);
                }
                return all;
            }, outcome =>
            {
                foreach (var m in outcome.Moved) Thumbs.Alias(m.Plan.From, m.Now);
                Settings.SetList("compareUndoLogs", outcome.Logs);
                if (outcome.Moved.Count > 0) sortNeedsRefresh = true;
                CompareState = new CompareState { Kind = CompareKind.Done, Folders = plan.Folders, Moved = outcome.Moved, Failed = outcome.Failed.Count, Destination = destination };
                var text = $"Done. {outcome.Moved.Count} moved.";
                if (outcome.Failed.Count > 0) text += $" {outcome.Failed.Count} couldn't be moved and stayed where they were.";
                CompareStatus = new StatusLine(text + " Nothing was deleted.");
            });
        }

        public void UndoCompare()
        {
            if (Busy) return;
            var logs = Settings.GetList("compareUndoLogs").Where(FileOps.Exists).ToList();
            if (logs.Count == 0) { CompareStatus = new StatusLine("There's nothing to undo from Check Duplicates."); Notify(); return; }
            CompareStatus = new StatusLine("Putting files back…");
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
                Settings.Set("compareUndoLogs", null);
                if (r.Back > 0) sortNeedsRefresh = true;
                CompareState = new CompareState { Kind = CompareKind.Message, Title = $"Put back {Fmt.Plural(r.Back, "file")}", Body = UndoDetail(r) };
                CompareStatus = new StatusLine("Undo finished.");
            });
        }

        public void ToggleShowAllDuplicates() { ShowAllDuplicates = !ShowAllDuplicates; Notify(); }
    }
}
