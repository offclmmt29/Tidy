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
        readonly Action<string, double> post;
        DateTime last = DateTime.MinValue;
        volatile bool cancelled;
        readonly object gate = new object();

        public ProgressRelay(Action<string, double> post) { this.post = post; }

        public void Send(string text, double fraction = -1)
        {
            bool due;
            lock (gate)
            {
                var now = DateTime.UtcNow;
                due = (now - last).TotalSeconds > 0.1;
                if (due) last = now;
            }
            if (due) Application.Current?.Dispatcher.BeginInvoke(new Action(() => post(text, fraction)));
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

    public enum Tab { Sort, Dupes, Rename }
    public enum ViewMode { Grid, List }

    public enum SortKind { Empty, Working, Preview, Done, Message }

    /// <summary>One folder being sorted: where its files are, where its type folders go, and what happened.</summary>
    public sealed class SortJob
    {
        public string Source;
        /// <summary>The folder the type folders (Images, Documents...) are made in: the source itself, or its own subfolder of the output folder.</summary>
        public string Root;
        public SortPlan Plan;
        public List<PlannedMove> Moves;
        public MoveOutcome Outcome;
        public bool Started;
    }

    public sealed class SortState
    {
        public SortKind Kind;
        public List<SortJob> Jobs = new List<SortJob>();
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
        public List<string> FailedList = new List<string>();
        public int Failed => FailedList.Count;
        /// <summary>Moves still to do, by folder: files that were skipped, or not started because the run stopped.</summary>
        public Dictionary<int, List<PlannedMove>> Pending = new Dictionary<int, List<PlannedMove>>();
        public bool Interrupted;
        public string Missing;
        public string Destination;
        public string Title, Body;
        public bool HasPending => Pending.Values.Any(v => v.Count > 0);
        public static CompareState Empty => new CompareState { Kind = CompareKind.Empty };
    }

    /// <summary>Everything the window shows, and what each button does. Same behaviour as the Mac app.</summary>
    public sealed partial class AppModel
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
                // look at the folders again so the list matches what's on disk now.
                if (tab == Tab.Sort && old != Tab.Sort && sortNeedsRefresh)
                {
                    sortNeedsRefresh = false;
                    if (SortState.Kind == SortKind.Preview) Preview();
                }
            }
        }
        bool sortNeedsRefresh;
        public bool Busy { get; private set; }
        /// <summary>0 to 1 while files are moving, otherwise -1.</summary>
        public double Progress { get; private set; } = -1;

        // Sort Folder
        /// <summary>The folders chosen to sort, shown as pills. Each is sorted on its own.</summary>
        public List<string> SortFolders = new List<string>();
        /// <summary>Optional: each folder gets its own subfolder in here. Null: each folder is sorted inside itself.</summary>
        public string SortOutput;
        public SortState SortState = SortState.Empty;
        public bool ShowAllDuplicates;
        /// <summary>"Include Subfolder Contents" on Sort Folder: off unless the person turns it on.</summary>
        public bool IncludeSubSort { get; private set; }
        /// <summary>"Include Subfolder Contents" on Check Duplicates: its own setting, on to begin with.</summary>
        public bool IncludeSubDupes { get; private set; } = true;
        public bool IncludeSubfolders => Tab == Tab.Sort ? IncludeSubSort : Tab == Tab.Rename ? IncludeSubRename : IncludeSubDupes;
        public StatusLine SortStatus = new StatusLine("");
        ViewMode viewMode = Settings.Get("viewMode") == "list" ? ViewMode.List : ViewMode.Grid;
        public ViewMode ViewMode
        {
            get => viewMode;
            set { if (viewMode == value) return; viewMode = value; Settings.Set("viewMode", value == ViewMode.List ? "list" : "grid"); Notify(); }
        }

        // Check Duplicates
        public List<string> CompareFolders = new List<string>();
        public CompareState CompareState = CompareState.Empty;
        public StatusLine CompareStatus = new StatusLine("");
        /// <summary>Where "Move extras" puts duplicates. null: a Duplicates folder inside each folder.</summary>
        public string CompareDestination = Settings.Get("compareDestination");

        ProgressRelay relay;
        public Window Owner;
        string sortNote;

        AppModel()
        {
            CompareFolders = Settings.GetList("compareFolders");
        }

        public StatusLine Status => Tab == Tab.Sort ? SortStatus : Tab == Tab.Rename ? RenameStatus : CompareStatus;

        void SetStatus(string text, bool error = false)
        {
            if (Tab == Tab.Sort) SortStatus = new StatusLine(text, error); else if (Tab == Tab.Rename) RenameStatus = new StatusLine(text, error); else CompareStatus = new StatusLine(text, error);
            Notify(false);
        }

        // MARK: Picking folders

        /// <summary>The "+" button: pick one or more folders to add.</summary>
        public void Choose()
        {
            if (Busy) return;
            if (Tab == Tab.Rename) { ChooseRename(); return; }
            bool dupes = Tab == Tab.Dupes;
            var picked = Shell.PickFolders(Owner, dupes ? "Choose folders to check for duplicates" : "Choose folders to sort", dupes ? "Add" : "Choose", true, null);
            if (picked.Count == 0) return;
            if (dupes) AddCompareFolders(picked); else AddSortFolders(picked);
        }

        /// <summary>Folders dropped on the window or on Tidy.exe.</summary>
        public void HandleDrop(IEnumerable<string> paths)
        {
            var folders = paths.Where(FileOps.IsFolder).ToList();
            if (folders.Count == 0) { SetStatus("Drop a folder, not a file.", true); return; }
            if (Tab == Tab.Rename) AddRenameFolders(folders);
            else if (Tab != Tab.Sort) AddCompareFolders(folders); else AddSortFolders(folders);
        }

        static bool CanRead(string folder)
        {
            try { System.IO.Directory.EnumerateFileSystemEntries(folder).FirstOrDefault(); return true; } catch { return false; }
        }

        const string AccessHelp = "Check that it's still there and that your Windows account is allowed to open it.";

        /// <summary>Lets the tests answer the "Move files out of subfolders?" question.</summary>
        public Func<string, string, bool> ConfirmOverride;

        bool Confirm(string title, string text)
        {
            if (ConfirmOverride != null) return ConfirmOverride(title, text);
            var r = Owner != null
                ? MessageBox.Show(Owner, text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel)
                : MessageBox.Show(text, title, MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel);
            return r == MessageBoxResult.OK;
        }

        // MARK: Background work

        void Run<T>(Func<ProgressRelay, T> work, Action<T> finish)
        {
            Busy = true;
            Progress = -1;
            var r = new ProgressRelay((text, f) => { if (Busy) { Progress = f; SetStatus(text); } });
            relay = r;
            Notify(false);
            var ui = TaskScheduler.FromCurrentSynchronizationContext();
            Task.Factory.StartNew(() => work(r), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)
                .ContinueWith(t =>
                {
                    relay = null;
                    Busy = false;
                    Progress = -1;
                    if (t.IsFaulted)
                    {
                        RenameScanning = false;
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
            Busy && ((Tab == Tab.Sort && SortState.Kind == SortKind.Working && !moving) || (Tab == Tab.Dupes && CompareState.Kind == CompareKind.Working));
        bool moving;

        public void Stop() { relay?.Cancel(); SetStatus("Stopping…"); }

        /// <summary>Turn "Include Subfolder Contents" on or off for the tab being shown. A list on screen is made again so it matches.</summary>
        public void SetIncludeSubfolders(bool on)
        {
            if (Busy || IncludeSubfolders == on) return;
            if (Tab == Tab.Rename) { SetIncludeSubRename(on); return; }
            if (Tab == Tab.Sort)
            {
                IncludeSubSort = on;
                if (on)
                {
                    var kept = Planner.DropInner(SortFolders, out var left);
                    if (left.Count > 0)
                    {
                        SortFolders = kept;
                        sortNote = $"{string.Join(", ", left.Select(Fmt.Name))} left out: it's inside another folder in the list, which already includes its subfolders.";
                    }
                }
                if (SortState.Kind == SortKind.Preview && SortFolders.Count > 0) { Preview(); return; }
                if (sortNote != null) { SortStatus = new StatusLine(sortNote, true); sortNote = null; }
                Notify();
            }
            else
            {
                IncludeSubDupes = on;
                if (on)
                {
                    var kept = Planner.DropInner(CompareFolders, out var left);
                    if (left.Count > 0)
                    {
                        CompareFolders = kept; SaveCompareFolders();
                        CompareStatus = new StatusLine($"{string.Join(", ", left.Select(Fmt.Name))} left out: it's inside another folder in the list, which already includes its subfolders.", true);
                    }
                }
                if (CompareState.Kind == CompareKind.Results && CompareFolders.Count > 0) { Compare(); return; }
                if (CompareState.Kind == CompareKind.Results) CompareState = CompareState.Empty;
                Notify();
            }
        }

        // MARK: Sort Folder

        public void AddSortFolders(IEnumerable<string> paths)
        {
            if (Busy) return;
            // a finished batch is over: new folders start a new one
            if (SortState.Kind == SortKind.Done || SortState.Kind == SortKind.Message) SortFolders = new List<string>();
            var messages = new List<string>();
            int added = 0;
            foreach (var raw in paths)
            {
                string url;
                try { url = Safety.Normalized(raw); } catch { messages.Add($"Can't find a folder at {raw}."); continue; }
                if (!FileOps.IsFolder(url)) { messages.Add($"Can't find a folder at {url}. Check the name."); continue; }
                var reason = Safety.RefusalReason(url);
                if (reason != null) { messages.Add(reason); continue; }
                if (SortFolders.Any(f => FileOps.PathComparer.Equals(f, url))) { messages.Add($"{Fmt.Name(url)} is already in the list."); continue; }
                if (IncludeSubSort)
                {
                    var outer = SortFolders.FirstOrDefault(f => FileOps.IsInside(url, f));
                    if (outer != null) { messages.Add($"{Fmt.Name(url)} left out: it's inside {Fmt.Name(outer)}, which already includes its subfolders."); continue; }
                    var inner = SortFolders.Where(f => FileOps.IsInside(f, url)).ToList();
                    foreach (var f in inner) { SortFolders.Remove(f); messages.Add($"{Fmt.Name(f)} left out: it's inside {Fmt.Name(url)}, which already includes its subfolders."); }
                }
                if (SortOutput != null && (FileOps.PathComparer.Equals(url, SortOutput) || FileOps.IsInside(url, SortOutput) || FileOps.IsInside(SortOutput, url)))
                { messages.Add($"{Fmt.Name(url)} and the output folder are inside one another."); continue; }
                SortFolders.Add(url);
                added++;
            }
            sortNote = messages.Count > 0 ? messages[0] : null;
            if (added == 0 && SortFolders.Count == 0)
            {
                SortState = SortState.Empty;
                SetStatus(sortNote ?? "Nothing to add.", true);
                sortNote = null;
                Notify();
                return;
            }
            if (added == 0) { if (sortNote != null) SetStatus(sortNote, true); sortNote = null; return; }
            Preview();
        }

        public void RemoveSortFolder(string folder)
        {
            if (Busy) return;
            SortFolders.RemoveAll(f => FileOps.PathComparer.Equals(f, folder));
            SortStatus = new StatusLine("");
            if (SortFolders.Count == 0) { SortState = SortState.Empty; Notify(); return; }
            if (SortState.Kind == SortKind.Done || SortState.Kind == SortKind.Message) { Notify(); return; }
            Preview();
        }

        /// <summary>Look at every folder in the list and show what would move. Nothing moves yet.</summary>
        public void Preview()
        {
            if (Busy) return;
            if (SortFolders.Count == 0) { SortState = SortState.Empty; SetStatus("Add a folder first.", true); return; }
            var bad = SortFolders.FirstOrDefault(f => !CanRead(f));
            if (bad != null) { SetStatus($"Tidy can't open {Fmt.Name(bad)}. If it's on a drive, plug it in. " + AccessHelp, true); return; }
            string output = SortOutput;
            if (output != null && !FileOps.IsFolder(output)) { SetStatus($"Can't find the output folder {Fmt.Name(output)}. If it's on a drive, plug it in, or clear it.", true); return; }
            var folders = SortFolders.ToList();
            bool nested = IncludeSubSort;
            SortState = new SortState { Kind = SortKind.Working };
            ShowAllDuplicates = false;
            moving = false;
            SortStatus = new StatusLine("Looking at files…");
            Notify();
            Run(r =>
            {
                var jobs = new List<SortJob>();
                var taken = new HashSet<string>();
                foreach (var f in folders)
                {
                    if (r.IsCancelled) return null;
                    string name = Fmt.Name(f);
                    // Duplicates are only counted and flagged here; they're sorted by type like everything
                    // else. Check Duplicates is where copies get moved aside.
                    var plan = Planner.PlanSort(f, t => r.Send(folders.Count > 1 ? name + ": " + t : t), () => r.IsCancelled, nested, output == null);
                    string root = output == null ? f : Planner.FreeFolderName(output, Planner.SafeFolderName(f), taken);
                    var moves = output == null ? plan.Moves : Planner.Retarget(plan, root);
                    jobs.Add(new SortJob { Source = f, Root = root, Plan = plan, Moves = moves });
                }
                return jobs;
            }, jobs =>
            {
                if (jobs == null) { SortState = SortState.Empty; SortStatus = new StatusLine("Stopped."); return; }
                SortState = new SortState { Kind = SortKind.Preview, Jobs = jobs };
                SortStatus = sortNote != null ? new StatusLine(sortNote, true) : new StatusLine("");
                sortNote = null;
            });
        }

        public bool CanMove => !Busy && SortState.Kind == SortKind.Preview && SortState.Jobs.Any(j => j.Moves.Count > 0);

        public void MoveFiles()
        {
            if (!CanMove) return;
            var jobs = SortState.Jobs.Where(j => j.Moves.Count > 0).ToList();
            if (IncludeSubSort && jobs.Any(j => j.Plan.NestedCount > 0 || j.Plan.OldFolders > 0) &&
                !Confirm("Move files out of subfolders?",
                    "Include Subfolder Contents is on, so files inside subfolders will move out into the type folders (Images, Documents…). " +
                    "Projects or albums kept together in a subfolder will be split up. Afterwards the original subfolders, even empty ones, are moved into a folder called Old folders. Undo puts everything back.\n\nPress OK to move."))
                return;
            if (SortOutput != null && !FileOps.IsFolder(SortOutput)) { SetStatus($"Can't find the output folder {Fmt.Name(SortOutput)}. If it's on a drive, plug it in, or clear it.", true); return; }
            var gone = jobs.Select(j => FileOps.MissingRoot(j.Source)).FirstOrDefault(x => x != null);
            if (gone != null) { SetStatus($"{gone} isn't connected. Plug it in, then press Preview.", true); return; }
            if (!HasRoom(jobs.SelectMany(j => j.Moves))) return;
            RunSortMoves(SortState.Jobs, jobs, false);
        }

        /// <summary>Checks free space before copying to another drive. If short, nothing moves and the message says how much.</summary>
        bool HasRoom(IEnumerable<PlannedMove> moves)
        {
            var sf = Planner.SpaceShortfall(moves);
            if (sf == null) return true;
            SetStatus($"Not enough room on {sf.Where}. The files need {Fmt.Size(sf.Needed)} and {Fmt.Size(sf.Free)} is free. Nothing was moved.", true);
            return false;
        }

        /// <summary>Moves the files of each job in turn. again: only what was skipped or not started last time.</summary>
        void RunSortMoves(List<SortJob> all, List<SortJob> jobs, bool again)
        {
            Func<SortJob, List<PlannedMove>> pick = j => again ? j.Outcome.Retry.Concat(j.Outcome.Remaining).ToList() : j.Moves;
            int total = jobs.Sum(j => pick(j).Count);
            string output = SortOutput;
            var queued = SortFolders.ToList();
            moving = true;
            SortState = new SortState { Kind = SortKind.Working, Jobs = all };
            SortStatus = new StatusLine("Moving…");
            Notify();
            Run(r =>
            {
                int before = 0;
                bool stop = false;
                foreach (var j in jobs)
                {
                    var moves = pick(j);
                    if (moves.Count == 0) continue;
                    if (stop)
                    {
                        // an earlier folder was cut short by a missing drive: leave the rest for Continue
                        if (!again) j.Outcome = new MoveOutcome { Remaining = moves.ToList() };
                        continue;
                    }
                    int offset = before;
                    string name = Fmt.Name(j.Source);
                    var o = Planner.Perform(moves, j.Source, (done, _) => r.Send($"{(jobs.Count > 1 ? name + ": " : "")}moving {offset + done} of {total}", (offset + done) / (double)total),
                        true, output ?? null);
                    if (again && j.Outcome != null) j.Outcome.Absorb(o); else j.Outcome = o;
                    MoveOldFolders(j, queued, output);
                    before += moves.Count;
                    if (o.Interrupted) stop = true;
                }
                return jobs;
            }, _ =>
            {
                moving = false;
                foreach (var j in jobs) if (j.Outcome != null) foreach (var m in j.Outcome.Moved) Thumbs.Alias(m.Plan.From, m.Now);
                SortState = new SortState { Kind = SortKind.Done, Jobs = all };
                SortStatus = new StatusLine("");
            });
        }

        /// <summary>With Include Subfolder Contents on: once the files are sorted, the original subfolders go into "Old folders".</summary>
        static void MoveOldFolders(SortJob j, List<string> queued, string output)
        {
            var o = j.Outcome;
            if (!j.Plan.IncludeSubfolders || o == null || o.Interrupted) return;
            var keep = queued.Where(f => !FileOps.PathComparer.Equals(f, j.Source)).ToList();
            if (output != null) keep.Add(output);
            var r = Planner.MoveOldFolders(j.Source, FileOps.PathComparer.Equals(j.Root, j.Source),
                o.Retry.Concat(o.Remaining).Select(m => m.From), keep, o.Logs.LastOrDefault());
            if (r.Log != null && !o.Logs.Contains(r.Log)) o.Logs.Add(r.Log);
            o.OldFolders += r.Moved;
            o.OldFolderNotes = r.Notes;
        }

        public bool SortHasPending => SortState.Kind == SortKind.Done && SortState.Jobs.Any(j => j.Outcome != null && j.Outcome.HasPending);

        /// <summary>"Try again" for files that were skipped, and "Continue" after a run was cut short.</summary>
        public void ContinueSort()
        {
            if (Busy || !SortHasPending) return;
            var jobs = SortState.Jobs.Where(j => j.Outcome != null && j.Outcome.HasPending).ToList();
            var gone = jobs.Where(j => j.Outcome.Interrupted).Select(j => FileOps.MissingRoot(j.Source) ?? FileOps.MissingRoot(j.Root)).FirstOrDefault(x => x != null);
            if (gone != null) { SetStatus($"Connect {gone} first, then press Continue. Nothing was changed.", true); return; }
            if (!HasRoom(jobs.SelectMany(j => j.Outcome.Retry.Concat(j.Outcome.Remaining)))) return;
            RunSortMoves(SortState.Jobs, jobs, true);
        }

        public void UndoSort()
        {
            if (Busy) return;
            var logs = new List<string>();
            if (SortState.Kind == SortKind.Done)
                logs = SortState.Jobs.Where(j => j.Outcome != null).SelectMany(j => j.Outcome.Logs).Where(FileOps.Exists).ToList();
            if (logs.Count == 0)
                logs = SortFolders.Select(f => RunLog.Latest(f)).Where(l => l != null).ToList();
            if (logs.Count == 0) { SetStatus("There's nothing to undo here.", true); return; }
            var missing = logs.SelectMany(RunLog.MissingRoots).FirstOrDefault();
            if (missing != null) { SetStatus($"Connect {missing} to undo. Nothing was changed.", true); return; }
            SortStatus = new StatusLine("Putting files back…");
            Run(_ =>
            {
                var total = new RunLog.UndoResult();
                foreach (var log in logs)
                {
                    var r = RunLog.Undo(log);
                    total.Back += r.Back; total.Renamed += r.Renamed; total.Missing += r.Missing; total.Failed += r.Failed; total.Folders += r.Folders; total.FoldersLeft += r.FoldersLeft;
                }
                return total;
            }, r =>
            {
                SortState = new SortState { Kind = SortKind.Message, Title = $"Put back {Fmt.Plural(r.Back, "file")}", Body = UndoDetail(r) + " Press Preview to look again." };
                SortStatus = new StatusLine("");
            });
        }

        static string UndoDetail(RunLog.UndoResult r)
        {
            var parts = new List<string>();
            if (r.Renamed > 0) parts.Add($"{Fmt.Plural(r.Renamed, "file")} had their old spot taken, so they got \"(1)\" added to the name.");
            if (r.Missing > 0) parts.Add($"{Fmt.Plural(r.Missing, "file")} had been moved or deleted since, so they were skipped.");
            if (r.Failed > 0) parts.Add($"{Fmt.Plural(r.Failed, "file")} couldn't be moved back.");
            if (r.Folders > 0) parts.Insert(0, $"{Fmt.Plural(r.Folders, "old folder")} put back.");
            if (r.FoldersLeft > 0) parts.Add($"{Fmt.Plural(r.FoldersLeft, "old folder")} couldn't be put back (moved, deleted or in use).");
            return parts.Count == 0 ? "Everything is where it was before." : string.Join(" ", parts);
        }

        /// <summary>"Sort Another": back to the start screen, ready for the next folders, no restart needed.</summary>
        public void SortAnother()
        {
            if (Busy) return;
            SortFolders = new List<string>();
            SortOutput = null;
            SortState = SortState.Empty;
            ShowAllDuplicates = false;
            sortNote = null;
            SortStatus = new StatusLine("");
            Notify();
        }

        // MARK: Output folder

        public void ChooseOutput()
        {
            if (Busy) return;
            var picked = Shell.PickFolders(Owner, "Choose the output folder. Each folder gets its own subfolder in it", "Choose", false, SortOutput);
            if (picked.Count == 0) return;
            SetSortOutput(picked[0]);
        }

        public void SetSortOutput(string raw)
        {
            if (Busy) return;
            if (raw == null) { SortOutput = null; AfterOutputChange(); return; }
            string url;
            try { url = Safety.Normalized(raw); } catch { SetStatus("Can't use that folder.", true); return; }
            var reason = Safety.RefusalReason(url);
            if (reason != null) { SetStatus(reason, true); return; }
            var clash = SortFolders.FirstOrDefault(f => FileOps.PathComparer.Equals(f, url) || FileOps.IsInside(url, f) || FileOps.IsInside(f, url));
            if (clash != null) { SetStatus($"The output folder can't be inside {Fmt.Name(clash)}, or contain it. Choose a different folder.", true); return; }
            SortOutput = url;
            AfterOutputChange();
        }

        void AfterOutputChange()
        {
            SortStatus = new StatusLine("");
            if (SortState.Kind == SortKind.Preview && SortFolders.Count > 0) Preview(); else Notify();
        }

        /// <summary>
        /// The "Compare in Check Duplicates" button: opens Check Duplicates with only this folder in the
        /// list and each duplicate Sort Folder found shown beside its original.
        /// </summary>
        public void CompareSortDuplicates(SortJob job = null)
        {
            if (Busy) return;
            if (job == null) job = SortState.Jobs.FirstOrDefault(j => j.Moves.Any(m => m.CopyOf != null));
            if (job == null) return;
            string folder;
            var pairs = new List<(string copy, string original)>();
            if (SortState.Kind == SortKind.Preview)
            {
                folder = job.Source;
                foreach (var m in job.Moves) if (m.CopyOf != null) pairs.Add((m.From, m.CopyOf));
            }
            else if (SortState.Kind == SortKind.Done && job.Outcome != null)
            {
                folder = job.Root;
                var now = new Dictionary<string, string>(FileOps.PathComparer);
                foreach (var m in job.Outcome.Moved) now[m.Plan.From] = m.Now;
                foreach (var m in job.Outcome.Moved)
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
                CompareStatus = new StatusLine("");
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
                if (IncludeSubDupes)
                {
                    var outer = CompareFolders.FirstOrDefault(f => FileOps.IsInside(url, f));
                    if (outer != null) { messages.Add($"{Fmt.Name(url)} left out: it's inside {Fmt.Name(outer)}, which already includes its subfolders."); continue; }
                    foreach (var f in CompareFolders.Where(f => FileOps.IsInside(f, url)).ToList())
                    { CompareFolders.Remove(f); messages.Add($"{Fmt.Name(f)} left out: it's inside {Fmt.Name(url)}, which already includes its subfolders."); }
                }
                CompareFolders.Add(url);
            }
            SaveCompareFolders();
            CompareState = CompareState.Empty;
            CompareStatus = messages.Count > 0 ? new StatusLine(messages[0], true) : new StatusLine("");
            Notify();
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
                CompareStatus = new StatusLine("");
                Notify();
                return;
            }
            string url = Safety.Normalized(raw);
            var reason = Safety.RefusalReason(url);
            if (reason != null) { CompareStatus = new StatusLine(reason, true); Notify(); return; }
            CompareDestination = url;
            Settings.Set("compareDestination", url);
            CompareStatus = new StatusLine("");
            Notify();
        }

        public void RemoveCompareFolder(string folder)
        {
            if (Busy) return;
            CompareFolders.RemoveAll(f => FileOps.PathComparer.Equals(f, folder));
            SaveCompareFolders();
            CompareState = CompareState.Empty;
            CompareStatus = new StatusLine("");
            Notify();
        }

        void SaveCompareFolders() => Settings.SetList("compareFolders", CompareFolders);

        public void Compare()
        {
            if (Busy) return;
            if (CompareFolders.Count == 0) { CompareStatus = new StatusLine("Add a folder to check first.", true); Notify(); return; }
            bool nested = IncludeSubDupes;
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
            Run(r => Planner.PlanCompare(folders, t => r.Send(t), () => r.IsCancelled, nested), plan =>
            {
                CompareState = new CompareState { Kind = CompareKind.Results, Plan = plan };
                CompareStatus = plan.Unreadable > 0
                    ? new StatusLine($"{Fmt.Plural(plan.Unreadable, "file")} couldn't be read and were left out.", true)
                    : new StatusLine("");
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
            if (destination != null && !FileOps.IsFolder(destination))
            {
                CompareStatus = new StatusLine($"Can't find the destination folder {Fmt.Name(destination)}. If it's on a drive, plug it in, or choose another.", true);
                Notify();
                return;
            }
            var byRoot = Planner.CompareMoves(plan, destination);
            var sf = Planner.SpaceShortfall(byRoot.Values.SelectMany(v => v));
            if (sf != null)
            {
                CompareStatus = new StatusLine($"Not enough room on {sf.Where}. The files need {Fmt.Size(sf.Needed)} and {Fmt.Size(sf.Free)} is free. Nothing was moved.", true);
                Notify();
                return;
            }
            RunExtras(plan, destination, byRoot, new List<DoneMove>(), new List<string>());
        }

        /// <summary>Moves the extras folder by folder. A different drive needs no warning: files are copied, checked, then removed.</summary>
        void RunExtras(ComparePlan plan, string destination, Dictionary<int, List<PlannedMove>> byRoot, List<DoneMove> alreadyMoved, List<string> priorLogs)
        {
            int total = byRoot.Values.Sum(v => v.Count);
            CompareStatus = new StatusLine("Moving…");
            Run(r =>
            {
                var all = new MoveOutcome();
                var pending = new Dictionary<int, List<PlannedMove>>();
                int before = 0;
                foreach (var kv in byRoot.OrderBy(k => k.Key))
                {
                    if (all.Interrupted) { pending[kv.Key] = kv.Value.ToList(); continue; }
                    int offset = before;
                    var o = Planner.Perform(kv.Value, plan.Folders[kv.Key], (done, _) => r.Send($"Moving {offset + done} of {total}", (offset + done) / (double)total), true);
                    all.Moved.AddRange(o.Moved); all.Failed.AddRange(o.Failed); all.Logs.AddRange(o.Logs);
                    var left = o.Retry.Concat(o.Remaining).ToList();
                    if (left.Count > 0) pending[kv.Key] = left;
                    if (o.Interrupted) { all.Interrupted = true; all.Missing = o.Missing; }
                    before += kv.Value.Count;
                }
                return (all, pending);
            }, res =>
            {
                var outcome = res.all;
                foreach (var m in outcome.Moved) Thumbs.Alias(m.Plan.From, m.Now);
                var logs = priorLogs.Concat(outcome.Logs).ToList();
                Settings.SetList("compareUndoLogs", logs);
                if (outcome.Moved.Count > 0) sortNeedsRefresh = true;
                var state = new CompareState
                {
                    Kind = CompareKind.Done, Plan = plan, Folders = plan.Folders, Moved = alreadyMoved.Concat(outcome.Moved).ToList(),
                    Destination = destination, Pending = res.pending, Interrupted = outcome.Interrupted, Missing = outcome.Missing,
                    FailedList = outcome.Failed,
                };
                CompareState = state;
                CompareStatus = new StatusLine("");
            });
        }

        /// <summary>"Try again" for files that were skipped, and "Continue" after a run was cut short.</summary>
        public void ContinueExtras()
        {
            if (Busy || CompareState.Kind != CompareKind.Done || !CompareState.HasPending) return;
            var s = CompareState;
            if (s.Interrupted)
            {
                var gone = s.Pending.SelectMany(kv => kv.Value).Select(m => FileOps.MissingRoot(m.From) ?? FileOps.MissingRoot(m.To)).FirstOrDefault(x => x != null);
                if (gone != null) { CompareStatus = new StatusLine($"Connect {gone} first, then press Continue. Nothing was changed.", true); Notify(); return; }
            }
            var sf = Planner.SpaceShortfall(s.Pending.Values.SelectMany(v => v));
            if (sf != null)
            {
                CompareStatus = new StatusLine($"Not enough room on {sf.Where}. The files need {Fmt.Size(sf.Needed)} and {Fmt.Size(sf.Free)} is free.", true);
                Notify();
                return;
            }
            RunExtras(s.Plan, s.Destination, s.Pending, s.Moved, Settings.GetList("compareUndoLogs"));
        }

        public void UndoCompare()
        {
            if (Busy) return;
            var logs = Settings.GetList("compareUndoLogs").Where(FileOps.Exists).ToList();
            if (logs.Count == 0) { CompareStatus = new StatusLine("There's nothing to undo from Check Duplicates.", true); Notify(); return; }
            var missing = logs.SelectMany(RunLog.MissingRoots).FirstOrDefault();
            if (missing != null) { CompareStatus = new StatusLine($"Connect {missing} to undo. Nothing was changed.", true); Notify(); return; }
            CompareStatus = new StatusLine("Putting files back…");
            Run(_ =>
            {
                var total = new RunLog.UndoResult();
                foreach (var log in logs)
                {
                    var r = RunLog.Undo(log);
                    total.Back += r.Back; total.Renamed += r.Renamed; total.Missing += r.Missing; total.Failed += r.Failed; total.Folders += r.Folders; total.FoldersLeft += r.FoldersLeft;
                }
                return total;
            }, r =>
            {
                Settings.Set("compareUndoLogs", null);
                if (r.Back > 0) sortNeedsRefresh = true;
                CompareState = new CompareState { Kind = CompareKind.Message, Title = $"Put back {Fmt.Plural(r.Back, "file")}", Body = UndoDetail(r) };
                CompareStatus = new StatusLine("");
            });
        }

        public void ToggleShowAllDuplicates() { ShowAllDuplicates = !ShowAllDuplicates; Notify(); }
    }
}
