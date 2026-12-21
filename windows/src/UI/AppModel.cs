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

    public enum SortKind { Empty, Working, Preview, Done, Message, Queue }

    public enum QueueStatus { Waiting, Working, Done, Failed }

    /// <summary>One folder waiting in the Sort queue, with its own output subfolder.</summary>
    public sealed class QueueItem
    {
        public string Source;
        public string Dest;
        public QueueStatus Status = QueueStatus.Waiting;
        public string Text = "Waiting";
        public MoveOutcome Outcome;
        public string Log;
    }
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
        /// <summary>"Include Subfolder Contents": sort files inside subfolders too. Off unless the person turns it on.</summary>
        public bool IncludeSubfolders { get; private set; }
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

        // Sort queue: several folders, one output folder, each source in its own subfolder of it
        public List<QueueItem> Queue = new List<QueueItem>();
        public string OutputFolder;
        public bool QueueFinished => Queue.Count > 0 && Queue.All(q => q.Status == QueueStatus.Done || q.Status == QueueStatus.Failed);
        public bool CanStartQueue => !Busy && SortState.Kind == SortKind.Queue && OutputFolder != null && Queue.Any(q => q.Status != QueueStatus.Done);
        DateTime lastQueueDraw = DateTime.MinValue;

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
                dupes ? "Choose folders to check for duplicates" : "Choose a folder to sort (or several to queue)",
                dupes ? "Add" : "Choose", true, dupes ? null : Folder);
            if (picked.Count == 0) return;
            if (dupes) AddCompareFolders(picked);
            else if (picked.Count == 1 && SortState.Kind != SortKind.Queue) UseFolder(picked[0]);
            else AddToQueue(picked);
        }

        /// <summary>"Add folders…": adds to the Sort queue (the folder being previewed joins it).</summary>
        public void AddFolders()
        {
            if (Busy) return;
            var picked = Shell.PickFolders(Owner, "Choose folders to add to the queue", "Add", true, Folder);
            if (picked.Count == 0) return;
            AddToQueue(picked);
        }

        /// <summary>Folders dropped on the window or on Tidy.exe.</summary>
        public void HandleDrop(IEnumerable<string> paths)
        {
            var folders = paths.Where(FileOps.IsFolder).ToList();
            if (folders.Count == 0) { SetStatus("Drop a folder, not a file.", true); return; }
            if (Tab != Tab.Sort) AddCompareFolders(folders);
            else if (folders.Count == 1 && SortState.Kind != SortKind.Queue) UseFolder(folders[0]);
            else AddToQueue(folders);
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
            if (SortState.Kind == SortKind.Queue) { AddToQueue(new[] { raw }); return; }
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
            bool nested = IncludeSubfolders;
            SortState = new SortState { Kind = SortKind.Working };
            ShowAllDuplicates = false;
            SortStatus = new StatusLine("Looking at files…");
            Notify();
            // Duplicates are only counted and flagged here; they're sorted by type like everything
            // else. Check Duplicates is where copies get moved aside.
            Run(r => Planner.PlanSort(folder, r.Send, () => r.IsCancelled, nested), plan =>
            {
                SortState = new SortState { Kind = SortKind.Preview, Plan = plan };
                var text = plan.Moves.Count == 0 ? "Nothing to do here." : "Check the list, then press Move files. Nothing moves until you do.";
                if (plan.Unreadable > 0) text += $" {Fmt.Plural(plan.Unreadable, "file")} couldn't be read for the duplicate check, so they'll just be sorted by type.";
                SortStatus = new StatusLine(text);
            });
        }

        /// <summary>Turn "Include Subfolder Contents" on or off. A preview on screen is made again so it matches.</summary>
        public void SetIncludeSubfolders(bool on)
        {
            if (Busy || IncludeSubfolders == on) return;
            IncludeSubfolders = on;
            if (SortState.Kind == SortKind.Preview && Folder != null) { Preview(); return; }
            if (SortState.Kind == SortKind.Queue) SortStatus = new StatusLine(QueueReadyText());
            Notify();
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
            if (SortState.Kind == SortKind.Queue) { UndoQueue(); return; }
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

        /// <summary>"Sort Another": back to the start screen, ready for the next folder, no restart needed.</summary>
        public void SortAnother()
        {
            if (Busy) return;
            Queue = new List<QueueItem>();
            SortState = SortState.Empty;
            Folder = null;
            PathText = "";
            ShowAllDuplicates = false;
            SortStatus = new StatusLine("Choose a folder above, or drop one on this window. Then press Preview.");
            Notify();
        }

        // MARK: Sort queue

        string QueueReadyText() =>
            OutputFolder == null
                ? "Choose an output folder. Each folder in the list gets its own subfolder there. Then press Start sorting."
                : $"{Fmt.Plural(Queue.Count(q => q.Status != QueueStatus.Done), "folder")} ready" + (IncludeSubfolders ? ", including subfolder contents" : "") + ". Press Start sorting. You can add more folders first.";

        public void AddToQueue(IEnumerable<string> paths)
        {
            if (Busy) return;
            var list = paths.ToList();
            bool fresh = SortState.Kind != SortKind.Queue || QueueFinished;
            var existing = fresh ? new List<QueueItem>() : Queue.ToList();
            if (fresh && SortState.Kind == SortKind.Preview && Folder != null) list.Insert(0, Folder);
            var messages = new List<string>();
            foreach (var raw in list)
            {
                string url;
                try { url = Safety.Normalized(raw); } catch { messages.Add($"Can't find a folder at {raw}."); continue; }
                if (!FileOps.IsFolder(url)) { messages.Add($"Can't find a folder at {url}."); continue; }
                var reason = Safety.RefusalReason(url);
                if (reason != null) { messages.Add(reason); continue; }
                if (existing.Any(q => FileOps.PathComparer.Equals(q.Source, url))) { messages.Add($"{Fmt.Name(url)} is already in the list."); continue; }
                var other = existing.FirstOrDefault(q => FileOps.IsInside(url, q.Source) || FileOps.IsInside(q.Source, url));
                if (other != null) { messages.Add($"{Fmt.Name(url)} and {Fmt.Name(other.Source)} are inside one another. Add just the outer one."); continue; }
                if (OutputFolder != null && (FileOps.PathComparer.Equals(url, OutputFolder) || FileOps.IsInside(url, OutputFolder) || FileOps.IsInside(OutputFolder, url)))
                { messages.Add($"{Fmt.Name(url)} and the output folder are inside one another."); continue; }
                existing.Add(new QueueItem { Source = url });
            }
            if (existing.Count == 0) { SetStatus(messages.Count > 0 ? messages[0] : "Nothing to add.", true); return; }
            Queue = existing;
            SortState = new SortState { Kind = SortKind.Queue };
            SortStatus = messages.Count > 0 ? new StatusLine(messages[0], true) : new StatusLine(QueueReadyText());
            Notify();
        }

        public void RemoveFromQueue(QueueItem item)
        {
            if (Busy) return;
            Queue.Remove(item);
            if (Queue.Count == 0)
            {
                SortState = SortState.Empty;
                SortStatus = new StatusLine("Choose a folder above, or drop one on this window. Then press Preview.");
            }
            else SortStatus = new StatusLine(QueueReadyText());
            Notify();
        }

        public void ChooseOutput()
        {
            if (Busy) return;
            var picked = Shell.PickFolders(Owner, "Choose the output folder. Each folder gets its own subfolder in it", "Choose", false, OutputFolder);
            if (picked.Count == 0) return;
            string url;
            try { url = Safety.Normalized(picked[0]); } catch { SetStatus("Can't use that folder.", true); return; }
            var reason = Safety.RefusalReason(url);
            if (reason != null) { SetStatus(reason, true); return; }
            var clash = Queue.FirstOrDefault(q => FileOps.PathComparer.Equals(q.Source, url) || FileOps.IsInside(url, q.Source) || FileOps.IsInside(q.Source, url));
            if (clash != null) { SetStatus($"The output folder can't be inside {Fmt.Name(clash.Source)}, or contain it. Choose a different folder.", true); return; }
            OutputFolder = url;
            SortStatus = new StatusLine(QueueReadyText());
            Notify();
        }

        /// <summary>The heads-up before files cross to another drive. True if the person pressed Continue.</summary>
        bool ConfirmCopy(string from, string to)
        {
            string text = $"{Fmt.Name(to)} is on a different drive from {Fmt.Name(from)}.\n\n" +
                "Windows can't move files between drives, so Tidy will copy each file there, check that the copy is identical, and only then remove the original. " +
                "If a copy doesn't match, the original is kept and the copy is removed. Undo copies files back the same way. Big files can take a while.\n\n" +
                "Press OK to continue.";
            var r = Owner != null
                ? MessageBox.Show(Owner, text, "Different drive", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel)
                : MessageBox.Show(text, "Different drive", MessageBoxButton.OKCancel, MessageBoxImage.Information, MessageBoxResult.Cancel);
            return r == MessageBoxResult.OK;
        }

        void RefreshQueue(bool force = false)
        {
            var now = DateTime.UtcNow;
            if (!force && (now - lastQueueDraw).TotalMilliseconds < 300) return;
            lastQueueDraw = now;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() => { if (SortState.Kind == SortKind.Queue) Notify(true); }));
        }

        public void StartQueue()
        {
            if (!CanStartQueue) return;
            string output = OutputFolder;
            if (!FileOps.IsFolder(output)) { SetStatus($"Can't find the output folder {Fmt.Name(output)}. If it's on a drive, plug it in, or choose another.", true); return; }
            var todo = Queue.Where(q => q.Status != QueueStatus.Done).ToList();
            bool nested = IncludeSubfolders;
            var unreadable = todo.FirstOrDefault(q => !CanRead(q.Source));
            if (unreadable != null) { SetStatus($"Tidy can't open {Fmt.Name(unreadable.Source)}. If it's on a drive, plug it in. " + AccessHelp, true); return; }
            var crossing = todo.FirstOrDefault(q => !Planner.SameDisk(q.Source, output));
            if (crossing != null && !ConfirmCopy(crossing.Source, output)) return;
            var taken = new HashSet<string>();
            foreach (var q in todo)
            {
                q.Dest = Planner.FreeFolderName(output, Planner.SafeFolderName(q.Source), taken);
                q.Status = QueueStatus.Waiting;
                q.Text = "Waiting";
                q.Outcome = null;
                q.Log = null;
            }
            SortStatus = new StatusLine("Sorting…");
            Run(r =>
            {
                foreach (var q in todo)
                {
                    q.Status = QueueStatus.Working;
                    q.Text = "Looking at files…";
                    RefreshQueue(true);
                    try
                    {
                        r.Send($"{Fmt.Name(q.Source)}: looking at files…");
                        var plan = Planner.PlanSort(q.Source, null, null, nested, false);
                        var moves = Planner.Retarget(plan, q.Dest);
                        int total = moves.Count;
                        var o = Planner.Perform(moves, q.Source, (done, _) =>
                        {
                            q.Text = $"Moving {done} of {total}";
                            r.Send($"{Fmt.Name(q.Source)}: moving {done} of {total}");
                            RefreshQueue();
                        }, true);
                        q.Outcome = o;
                        q.Log = o.Logs.FirstOrDefault();
                        q.Text = total == 0 ? "Already tidy" : $"Done, {o.Moved.Count} moved" + (o.Failed.Count > 0 ? $", {o.Failed.Count} stayed put" : "");
                        q.Status = QueueStatus.Done;
                    }
                    catch (Exception e)
                    {
                        App.Log("queue item failed: " + e);
                        q.Status = QueueStatus.Failed;
                        q.Text = "Couldn't sort: " + e.Message;
                    }
                    RefreshQueue(true);
                }
                return todo.Count;
            }, n =>
            {
                foreach (var q in todo.Where(x => x.Outcome != null))
                    foreach (var m in q.Outcome.Moved) Thumbs.Alias(m.Plan.From, m.Now);
                int moved = todo.Sum(q => q.Outcome?.Moved.Count ?? 0);
                int failed = todo.Count(q => q.Status == QueueStatus.Failed);
                var text = $"Done. {moved} moved from {Fmt.Plural(todo.Count, "folder")}.";
                if (failed > 0) text += $" {Fmt.Plural(failed, "folder")} couldn't be sorted.";
                SortStatus = new StatusLine(text + (crossing != null ? " Files on another drive were copied, checked, then removed from the original spot." : " Nothing was deleted."), failed > 0);
            });
        }

        public void UndoQueue()
        {
            if (Busy) return;
            var items = Queue.Where(q => q.Log != null && FileOps.Exists(q.Log)).ToList();
            if (items.Count == 0) { SetStatus("There's nothing to undo here."); return; }
            SortStatus = new StatusLine("Putting files back…");
            Run(_ =>
            {
                var total = new RunLog.UndoResult();
                foreach (var q in items)
                {
                    var folders = q.Outcome.Moved.Select(m => System.IO.Path.GetDirectoryName(m.Now)).Distinct().ToList();
                    var r = RunLog.Undo(q.Log);
                    total.Back += r.Back; total.Renamed += r.Renamed; total.Missing += r.Missing; total.Failed += r.Failed;
                    foreach (var f in folders) FileOps.RemoveIfEmpty(f);   // only removes folders that are empty
                    if (q.Dest != null) FileOps.RemoveIfEmpty(q.Dest);
                }
                return total;
            }, r =>
            {
                foreach (var q in items) { q.Log = null; q.Outcome = null; q.Status = QueueStatus.Waiting; q.Text = "Put back"; }
                SortStatus = new StatusLine($"Put back {Fmt.Plural(r.Back, "file")}. " + UndoDetail(r));
            });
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
            bool crossDrive = false;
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
                    if (!ConfirmCopy(other, destination)) return;
                    crossDrive = true;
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
                    var o = Planner.Perform(kv.Value, plan.Folders[kv.Key], null, crossDrive);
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
                CompareStatus = new StatusLine(text + (crossDrive ? " Files on another drive were copied, checked, then removed from the original spot." : " Nothing was deleted."));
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
