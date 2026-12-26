using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>
    /// Only used when Tidy is started with --screenshots folder (by the build on GitHub): makes a
    /// pretend folder of sample files, walks through the app, and saves pictures of each screen so
    /// changes can be checked before they're released. Never runs otherwise.
    /// </summary>
    public static class Screenshots
    {
        public static async Task Run(MainWindow window, string outDir)
        {
            try
            {
                var model = AppModel.Shared;
                string demo = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TidyDemo-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                MakeDemoFiles(demo);
                window.Width = 1000; window.Height = 780;
                await Pause(1.5);

                model.Tab = Tab.Sort;
                await Pause(1);
                Snap(window, outDir, "1-empty");

                model.AddSortFolders(new[] { Path.Combine(demo, "Downloads") });
                await Idle(model);
                Snap(window, outDir, "2-sort-preview");

                model.ToggleShowAllDuplicates();
                await Idle(model);
                Snap(window, outDir, "2b-sort-preview-show-more");
                model.ToggleShowAllDuplicates();

                model.CompareSortDuplicates();
                await Idle(model);
                Snap(window, outDir, "2c-compare-from-sort");

                model.MoveExtras();
                await Idle(model);
                Snap(window, outDir, "2d-compare-from-sort-moved");

                model.Tab = Tab.Sort;
                await Idle(model);
                Snap(window, outDir, "2e-sort-refreshed");

                model.Tab = Tab.Dupes;
                model.UndoCompare();
                await Idle(model);
                model.Tab = Tab.Sort;
                await Idle(model);

                model.ViewMode = ViewMode.List;
                await Idle(model);
                Snap(window, outDir, "3-sort-list");
                model.ViewMode = ViewMode.Grid;

                model.MoveFiles();
                await Idle(model);
                Snap(window, outDir, "4-sort-done");

                model.CompareSortDuplicates();
                await Idle(model);
                Snap(window, outDir, "4b-compare-from-done");

                model.Tab = Tab.Dupes;
                model.CompareFolders.Clear();
                model.AddCompareFolders(new[] { "Photos", "Backup 2024", "Old phone" }.Select(n => Path.Combine(demo, n)));
                model.Compare();
                await Idle(model);
                Snap(window, outDir, "5-compare-results");

                string found = Path.Combine(demo, "Duplicates Found");
                Directory.CreateDirectory(found);
                model.SetDestination(found);
                await Idle(model);
                Snap(window, outDir, "5b-compare-destination");

                model.MoveExtras();
                await Idle(model);
                Snap(window, outDir, "6-compare-done");

                model.UndoCompare();
                await Idle(model);
                Snap(window, outDir, "7-compare-undone");
                model.SetDestination(null);

                foreach (var f in model.CompareFolders.ToList().Where(f => Fmt.Name(f) != "Old phone")) model.RemoveCompareFolder(f);
                model.Compare();
                await Idle(model);
                Snap(window, outDir, "8-compare-one-folder");

                model.Tab = Tab.Sort;
                model.AddSortFolders(new[] { @"C:\Windows" });
                await Idle(model);
                Snap(window, outDir, "9-refuses-windows-folder");

                await NewChecks(model, window, outDir, demo);
                await SettingsChecks(model, window, outDir, demo);
                await RenameChecks(model, window, outDir, demo);
                App.Log($"CHECKS: {checksPassed} passed, {checksFailed} failed");
                App.Log("screenshots finished");
            }
            catch (Exception e)
            {
                App.Log("screenshots failed: " + e);
            }
            window.Close();
        }

        static int checksPassed, checksFailed;

        static void Expect(bool ok, string what)
        {
            if (ok) checksPassed++; else checksFailed++;
            App.Log((ok ? "CHECK ok: " : "CHECK FAIL: ") + what);
        }

        static string[] Files(string folder) => Directory.Exists(folder)
            ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(f => !Path.GetFileName(f).StartsWith(".tidy-app-")).Select(f => FileOps.Relative(f, folder)).OrderBy(x => x).ToArray()
            : new string[0];

        /// <summary>Walks the new Sort and Check Duplicates behaviour through the real window model and checks the results.</summary>
        static async Task NewChecks(AppModel model, MainWindow window, string outDir, string demo)
        {
            model.Tab = Tab.Sort;
            await Idle(model);
            model.SortAnother();
            await Idle(model);
            Expect(model.SortFolders.Count == 0 && model.SortState.Kind == SortKind.Empty && model.SortOutput == null, "Sort Another returns to the start screen");
            Snap(window, outDir, "10-sort-another");

            string m1 = Path.Combine(demo, "Multi1"), m2 = Path.Combine(demo, "Multi2"), output = Path.Combine(demo, "Sorted output");
            Directory.CreateDirectory(output);
            Write(Noise(300, 21), m1, "pic.jpg"); Write(Noise(400, 22), m1, "doc.pdf"); Write(Noise(500, 23), m1, @"Trip\deep.jpg");
            Write(Noise(300, 31), m2, "pic.jpg"); Write(Noise(600, 32), m2, "song.mp3"); Write(Noise(700, 33), m2, @"x\y\sheet.xlsx");
            var before1 = Files(m1); var before2 = Files(m2);

            model.AddSortFolders(new[] { m1, m2 });
            await Idle(model);
            Expect(model.SortFolders.Count == 2 && model.SortState.Kind == SortKind.Preview && model.SortState.Jobs.Count == 2, "two folders listed as two pills with a preview each");
            Expect(model.SortState.Jobs[0].Moves.Count == 2 && model.SortState.Jobs[1].Moves.Count == 2, "subfolders off: only loose files are planned");
            Expect(model.SortState.Jobs.All(j => FileOps.PathComparer.Equals(j.Root, j.Source)), "default: each folder is sorted inside itself");
            Snap(window, outDir, "11-two-folders");

            model.SetIncludeSubfolders(true);
            await Idle(model);
            Expect(model.IncludeSubSort && model.SortState.Kind == SortKind.Preview && model.SortState.Jobs.All(j => j.Moves.Count == 3), "subfolders on: the preview refreshes and includes nested files");
            Expect(model.SortState.Jobs.SelectMany(j => j.Moves).All(mv => mv.To.StartsWith(mv.File.Path.StartsWith(m1) ? m1 : m2, StringComparison.OrdinalIgnoreCase)), "folders stay separate");
            Expect(!model.IncludeSubDupes == false, "the Check Duplicates subfolder setting is separate and still on");
            Snap(window, outDir, "12-subfolders-on");
            model.SetIncludeSubfolders(false);
            await Idle(model);
            Expect(!model.IncludeSubSort && model.SortState.Jobs.All(j => j.Moves.Count == 2), "subfolders off again: back to loose files");

            model.SetSortOutput(output);
            await Idle(model);
            Expect(model.SortState.Jobs.All(j => j.Root.StartsWith(output, StringComparison.OrdinalIgnoreCase) && !FileOps.PathComparer.Equals(j.Root, j.Source)), "output folder: each folder gets its own subfolder");
            Snap(window, outDir, "13-output-folder");

            model.MoveFiles();
            await Idle(model);
            Expect(model.SortState.Kind == SortKind.Done && model.SortState.Jobs.Sum(j => j.Outcome?.Moved.Count ?? 0) == 4, "move finished: 4 files moved");
            var j1 = model.SortState.Jobs[0]; var j2 = model.SortState.Jobs[1];
            Expect(File.Exists(Path.Combine(j1.Root, "Images", "pic.jpg")) && File.Exists(Path.Combine(j2.Root, "Images", "pic.jpg")) && !FileOps.PathComparer.Equals(j1.Root, j2.Root), "each source's files are in its own subfolder");
            Expect(File.Exists(Path.Combine(m1, "Trip", "deep.jpg")) && File.Exists(Path.Combine(m2, "x", "y", "sheet.xlsx")), "subfolder files were left alone");
            Snap(window, outDir, "14-multi-done");

            model.UndoSort();
            await Idle(model);
            Expect(Files(m1).SequenceEqual(before1) && Files(m2).SequenceEqual(before2), "Undo put every file back");
            Expect(Directory.GetDirectories(output).Length == 0, "Undo removed the folders it made in the output folder");

            model.SortAnother();
            model.AddSortFolders(new[] { m1, m2 });
            await Idle(model);
            model.RemoveSortFolder(m1);
            await Idle(model);
            Expect(model.SortFolders.Count == 1 && model.SortState.Jobs.Count == 1 && model.SortState.Jobs[0].Source == m2, "removing a pill takes the folder out");
            model.MoveFiles();
            await Idle(model);
            Expect(File.Exists(Path.Combine(m2, "Images", "pic.jpg")) && File.Exists(Path.Combine(m1, "pic.jpg")), "in place: category folders are inside their own source only");
            Snap(window, outDir, "15-in-place-done");
            model.SortAnother();
            await Idle(model);
            Expect(model.SortState.Kind == SortKind.Empty && model.SortFolders.Count == 0, "Sort Another works after a finished sort");
            model.AddSortFolders(new[] { m1 });
            await Idle(model);
            Expect(model.SortState.Kind == SortKind.Preview && model.SortState.Jobs.Count == 1, "a new folder can be added after Sort Another");
            model.SortAnother();

            // Old folders: with subfolders included, the original folders go into "Old folders", and Undo brings them back
            string o1 = Path.Combine(demo, "OldFolders1");
            Write(Noise(300, 41), o1, "a.jpg"); Write(Noise(400, 42), o1, @"Trip\b.jpg"); Directory.CreateDirectory(Path.Combine(o1, "Empty", "Deeper"));
            var beforeOld = Files(o1);
            string asked = null;
            model.ConfirmOverride = (t, x) => { asked = x; return true; };
            model.SortAnother();
            model.SetIncludeSubfolders(true);
            model.AddSortFolders(new[] { o1 });
            await Idle(model);
            Expect(model.SortState.Kind == SortKind.Preview && model.SortState.Jobs[0].Plan.OldFolders == 2, "preview counts the two subfolders that will go into Old folders");
            Snap(window, outDir, "16-old-folders-preview");
            model.MoveFiles();
            await Idle(model);
            Expect(asked != null && asked.Contains("Old folders"), "the question before moving mentions Old folders");
            Expect(model.SortState.Kind == SortKind.Done && model.SortState.Jobs[0].Outcome.OldFolders == 2, "Done: two old folders moved");
            Expect(File.Exists(Path.Combine(o1, "Images", "b.jpg")) && File.Exists(Path.Combine(o1, "Images", "a.jpg")), "the files were sorted");
            Expect(Directory.Exists(Path.Combine(o1, "Old folders", "Trip")) && Directory.Exists(Path.Combine(o1, "Old folders", "Empty", "Deeper")), "the old folders, even the empty one, are inside Old folders with their nesting");
            Expect(!Directory.Exists(Path.Combine(o1, "Trip")) && !Directory.Exists(Path.Combine(o1, "Empty")), "they are no longer mixed in with the sorted folders");
            Snap(window, outDir, "17-old-folders-done");
            model.UndoSort();
            await Idle(model);
            Expect(Files(o1).SequenceEqual(beforeOld) && Directory.Exists(Path.Combine(o1, "Trip")) && Directory.Exists(Path.Combine(o1, "Empty", "Deeper")) && !Directory.Exists(Path.Combine(o1, "Old folders")), "Undo put the old folders and the files back, and removed Old folders");
            model.SetIncludeSubfolders(false);
            model.SortAnother();
            model.ConfirmOverride = null;

            // Check Duplicates: its own subfolder setting, on to begin with
            model.Tab = Tab.Dupes;
            model.CompareFolders.Clear();
            string d1 = Path.Combine(demo, "Dup1");
            Write(Noise(900, 41), d1, "a.bin"); Write(Noise(900, 41), d1, "b.bin"); Write(Noise(900, 41), d1, @"sub\c.bin");
            model.AddCompareFolders(new[] { d1 });
            Expect(model.IncludeSubDupes, "Check Duplicates starts with subfolders on");
            model.Compare();
            await Idle(model);
            Expect(model.CompareState.Kind == CompareKind.Results && model.CompareState.Plan.Sets.Single().Copies.Count == 3, "subfolders on: three copies found");
            Snap(window, outDir, "16-compare-subfolders-on");
            model.SetIncludeSubfolders(false);
            await Idle(model);
            Expect(!model.IncludeSubDupes && model.IncludeSubSort == false && model.CompareState.Kind == CompareKind.Results && model.CompareState.Plan.Sets.Single().Copies.Count == 2, "subfolders off: results refresh to the two loose copies");
            Snap(window, outDir, "17-compare-subfolders-off");
            model.SetIncludeSubfolders(true);
            await Idle(model);
            // many folders: the ones that don't fit on the pill line go behind "+N more"
            var many = Enumerable.Range(1, 9).Select(i => Path.Combine(demo, "Holiday photos from the long trip " + i)).ToList();
            foreach (var f in many) Directory.CreateDirectory(f);
            model.AddCompareFolders(many);
            await Idle(model);
            Expect(model.CompareFolders.Count == 10, "many folders can be added");
            Snap(window, outDir, "18-many-pills");
            foreach (var f in many) model.RemoveCompareFolder(f);
            await Idle(model);
            Expect(model.CompareFolders.Count == 1, "pills can be removed again");
            model.Tab = Tab.Sort;
        }

        /// <summary>
        /// Used by the build with "--updatetest": a throwaway copy of Tidy.exe updates itself for real from a pretend
        /// GitHub inside this process, then closes and reopens. The build checks the file and the reopened window.
        /// </summary>
        public static async Task UpdateForReal(MainWindow window)
        {
            string log = Updater.CurrentExe + ".test.txt";
            try
            {
                // Same program with a few extra bytes at the end, so the build can tell new from old.
                var newer = File.ReadAllBytes(Updater.CurrentExe).Concat(new byte[] { 1, 2, 3, 4 }).ToArray();
                Version actual = Updater.Current;
                var gh = new SelfTest.FakeGitHub();
                Updater.ApiUrl = gh.Base + "releases";
                Updater.TrustedPrefix = gh.Base;
                Updater.CurrentOverride = new Version(0, 0, 1);
                gh.Handler = path => Tuple.Create(200, path.EndsWith("/releases")
                    ? SelfTest.Utf8("[" + SelfTest.ReleaseJson("v" + actual, gh.Base + "dl/Tidy.exe", newer.Length) + "]")
                    : newer);
                var sw = window.OpenSettings();
                await Pause(0.5);
                sw.ClickAction();
                await WaitFor(() => sw.Current != SettingsWindow.Stage.Checking);
                File.AppendAllText(log, "after check: " + sw.Current + " " + sw.Message + Environment.NewLine);
                sw.ClickAction();
                await WaitFor(() => sw.Current == SettingsWindow.Stage.Failed);
                File.AppendAllText(log, "still open: " + sw.Current + " " + sw.Message + Environment.NewLine);
            }
            catch (Exception e) { File.AppendAllText(log, "failed: " + e + Environment.NewLine); }
            Application.Current.Shutdown(1);
        }

        static async Task WaitFor(Func<bool> done, double seconds = 30)
        {
            double waited = 0;
            while (!done() && waited < seconds) { await Pause(0.2); waited += 0.2; }
        }

        /// <summary>The gear, the Settings window and the whole update flow, against a pretend GitHub on this PC.</summary>
        /// <summary>The Rename tab: open it, add a folder, switch rules on, rename, check the files, undo.</summary>
        static async Task RenameChecks(AppModel model, MainWindow window, string outDir, string demo)
        {
            string r1 = Path.Combine(demo, "RenameMe");
            Write(Noise(200, 41), r1, "IMG_0001.jpg"); Write(Noise(210, 42), r1, "IMG_0002.jpg"); Write(Noise(220, 43), r1, "notes.txt");
            Write(Noise(230, 44), r1, @"Trip\IMG_0003.jpg");
            model.Tab = Tab.Rename;
            await Idle(model);
            Snap(window, outDir, "20-rename-empty");
            model.AddRenameFolders(new[] { r1 });
            await Idle(model);
            Expect(model.RenameFolders.Count == 1 && model.RenameRows.Count == 3, "Rename: the folder is listed and only loose files are looked at");
            Snap(window, outDir, "21-rename-folder");

            model.Rules.ReplaceOn = true; model.Rules.Find = "IMG_"; model.Rules.With = "Cebu ";
            model.Rules.NumberOn = true; model.Rules.NumberBefore = false;
            model.RulesVersion++; model.Replan();
            await Idle(model);
            Expect(model.LiveCount == 3 && model.CanRename, "Rename: three files will change (the number rule counts every file)");
            Snap(window, outDir, "22-rename-preview");

            model.RenameNow();
            await Idle(model);
            Expect(File.Exists(Path.Combine(r1, "Cebu 0001 01.jpg")) && File.Exists(Path.Combine(r1, "Cebu 0002 02.jpg")) && File.Exists(Path.Combine(r1, "notes 03.txt")), "Rename: the files have their new names");
            Expect(File.Exists(Path.Combine(r1, "Trip", "IMG_0003.jpg")), "Rename: a subfolder file is left alone with subfolders off");
            Expect(!model.Rules.Any && model.LiveCount == 0, "Rename: the rules are cleared, so the new names are not renamed again");
            Expect(model.Notice != null && model.Notice.Kind == NoticeKind.Done && model.HasRenameUndo, "Rename: a done message with Undo");
            Snap(window, outDir, "23-rename-done");

            model.UndoRename();
            await Idle(model);
            Expect(File.Exists(Path.Combine(r1, "IMG_0001.jpg")) && File.Exists(Path.Combine(r1, "IMG_0002.jpg")) && File.Exists(Path.Combine(r1, "notes.txt")) && !model.HasRenameUndo, "Rename: Undo put the old names back");
            Snap(window, outDir, "24-rename-undone");

            // a large batch asks first: No changes nothing, Yes renames
            string big = Path.Combine(demo, "RenameBig");
            for (int i = 0; i < AppModel.RenameConfirmOver + 1; i++) Write(Noise(20, (ulong)(500 + i)), big, $"f{i:D3}.txt");
            model.RemoveRenameFolder(r1);
            await Idle(model);
            model.AddRenameFolders(new[] { big });
            await Idle(model);
            model.Rules.AddOn = true; model.Rules.Before = "Z ";
            model.RulesVersion++; model.Replan();
            await Idle(model);
            string asked = null;
            model.ConfirmOverride = (title, text) => { asked = title; return false; };
            model.RenameNow();
            await Idle(model);
            Expect(asked != null && File.Exists(Path.Combine(big, "f000.txt")) && !File.Exists(Path.Combine(big, "Z f000.txt")), "Rename: a large batch asks first, and No changes nothing (" + asked + ")");
            model.ConfirmOverride = (title, text) => true;
            model.RenameNow();
            await Idle(model);
            Expect(File.Exists(Path.Combine(big, "Z f000.txt")) && File.Exists(Path.Combine(big, "Z f" + AppModel.RenameConfirmOver.ToString("D3") + ".txt")), "Rename: Yes renames the whole large batch");
            model.ConfirmOverride = null;
            model.UndoRename();
            await Idle(model);
            model.RemoveRenameFolder(big);
            await Idle(model);
            model.AddRenameFolders(new[] { r1 });
            await Idle(model);
            model.SetIncludeSubfolders(true);
            await Idle(model);
            Expect(model.RenameRows.Count == 4, "Rename: subfolders on lists the nested file too");
            model.Tab = Tab.Sort;
            await Idle(model);
            Expect(model.Tab == Tab.Sort, "Rename: back to Sort Folder");
        }

        static async Task SettingsChecks(AppModel model, MainWindow window, string outDir, string demo)
        {
            foreach (var tab in new[] { Tab.Sort, Tab.Dupes })
            {
                model.Tab = tab;
                await Pause(0.5);
                var gear = window.SettingsButton;
                bool ok = false;
                if (gear != null && gear.IsVisible)
                {
                    var pos = gear.TransformToAncestor(window).Transform(new Point(0, 0));
                    var root = (FrameworkElement)window.Content;
                    ok = pos.Y < 60 && pos.X + gear.ActualWidth > root.ActualWidth - 40 && pos.X + gear.ActualWidth <= root.ActualWidth;
                }
                Expect(ok, "the gear sits at the top right of the tabs row on " + (tab == Tab.Sort ? "Sort Folder" : "Check Duplicates"));
            }
            model.Tab = Tab.Sort;
            await Pause(0.4);
            Snap(window, outDir, "20-gear-on-sort");

            string real = Updater.CurrentExe;
            string oldApi = Updater.ApiUrl, oldPrefix = Updater.TrustedPrefix, oldNotes = Updater.NotesUrlFormat;
            string installDir = Path.Combine(demo, "InstalledTidy");
            Directory.CreateDirectory(installDir);
            string target = Path.Combine(installDir, "Tidy.exe");
            File.Copy(real, target, true);
            long targetLen = new FileInfo(target).Length;
            Version actual = Updater.Current;
            SettingsWindow sw = null;
            try
            {
                using (var gh = new SelfTest.FakeGitHub())
                {
                    Updater.ApiUrl = gh.Base + "releases";
                    Updater.TrustedPrefix = gh.Base;
                    Updater.NotesUrlFormat = gh.Base + "notes/{0}";
                    string mode = "same";
                    gh.Handler = path =>
                    {
                        if (path.Contains("/notes/")) return Tuple.Create(200, SelfTest.Utf8(mode == "nonotes" ? "nothing useful here" : Updater.EmbeddedNotes()));
                        if (path.EndsWith("/releases"))
                        {
                            if (mode == "error") return Tuple.Create(500, SelfTest.Utf8("boom"));
                            // "same": GitHub's newest release is the version already installed; "newer": it is ahead of what is running.
                            return Tuple.Create(200, SelfTest.Utf8("[" + SelfTest.ReleaseJson("v" + actual, gh.Base + "dl/Tidy.exe", new FileInfo(real).Length) + "]"));
                        }
                        return Tuple.Create(200, File.ReadAllBytes(real));
                    };

                    sw = window.OpenSettings();
                    sw.UpdateFolder = () => Path.Combine(demo, "UpdateDownloads");
                    sw.DryRunInstall = true;
                    sw.SetInstallTarget(target);
                    await Pause(0.8);
                    Expect(sw.IsVisible && sw.Current == SettingsWindow.Stage.Idle && sw.ActionLabel == "Check for updates", "the gear opens Settings with a Check for updates button, and nothing was checked yet");
                    Snap(sw, outDir, "21-settings");

                    var again = window.OpenSettings();
                    Expect(ReferenceEquals(again, sw), "clicking the gear again doesn't open a second Settings window");

                    sw.ClickAction();
                    await WaitFor(() => sw.Current != SettingsWindow.Stage.Checking);
                    Expect(sw.Current == SettingsWindow.Stage.UpToDate, "same version on GitHub says Tidy is up to date (stage " + sw.Current + ")");
                    await Pause(0.4);
                    Snap(sw, outDir, "22-settings-up-to-date");
                    Expect(sw.DetailsLabel == "What's new", "up to date: a What's new button is next to Check for updates");
                    sw.ClickDetails();
                    Expect(sw.DetailsOpen == SettingsWindow.Details.Installed && sw.DetailEntries.Count == 1 && sw.DetailEntries[0].Version == Updater.Current && sw.DetailsText.Contains("Rename tab"), "What's new lists the changes of the version you have: " + sw.DetailsText.Replace("\n", " | "));
                    await Pause(0.4);
                    Snap(sw, outDir, "22b-settings-whats-new");
                    sw.ClickDetails();
                    Expect(sw.DetailsOpen == SettingsWindow.Details.None, "What's new closes again");

                    mode = "error";
                    sw.ClickAction();
                    await WaitFor(() => sw.Current != SettingsWindow.Stage.Checking);
                    Expect(sw.Current == SettingsWindow.Stage.Failed && sw.Message.Contains("500") && sw.ActionLabel == "Try again", "a GitHub error shows a plain message and Try again: " + sw.Message);
                    await Pause(0.4);
                    Snap(sw, outDir, "23-settings-error");

                    // Pretend an older Tidy is running, so the release on the fake GitHub counts as newer.
                    mode = "same";
                    Updater.CurrentOverride = new Version(0, 0, 1);
                    sw.Refresh();
                    sw.ClickAction();
                    await WaitFor(() => sw.Current != SettingsWindow.Stage.Checking);
                    Expect(sw.Current == SettingsWindow.Stage.Available && sw.ActionLabel == "Install update" && sw.ActionEnabled, "a newer release shows an enabled Install update button (stage " + sw.Current + ")");
                    await Pause(0.4);
                    Snap(sw, outDir, "24-settings-update-available");
                    Expect(new FileInfo(target).Length == targetLen && !File.Exists(target + ".old"), "nothing was installed just by finding the update");
                    Expect(sw.DetailsLabel == "See details", "an available update has a See details button next to Install update");
                    sw.ClickDetails();
                    await WaitFor(() => sw.DetailEntries != null);
                    Expect(sw.DetailsOpen == SettingsWindow.Details.Update && sw.DetailEntries.Count == 6 && sw.DetailEntries[0].Version == actual && sw.DetailEntries[5].Version == new Version(1, 3, 0), "See details lists every version from the one you have up to the new one (" + sw.DetailEntries.Count + " versions)");
                    Expect(sw.DetailsText.Contains("Tidy 1.5.0") && sw.DetailsText.Contains("Old folders"), "skipped versions are included, in plain words");
                    await Pause(0.4);
                    Snap(sw, outDir, "24b-settings-details");
                    Expect(new FileInfo(target).Length == targetLen, "reading the details installed nothing");
                    sw.ClickDetails();
                    Expect(sw.DetailsOpen == SettingsWindow.Details.None && sw.ActionLabel == "Install update" && sw.ActionEnabled, "Hide details closes the list and Install update is still there");
                    mode = "nonotes";
                    sw.ClickDetails();
                    await WaitFor(() => sw.DetailEntries != null);
                    Expect(sw.DetailEntries.Count == 0 && sw.DetailsText.Contains("No list of changes"), "a missing list gives a plain message, not an error: " + sw.DetailsText);
                    sw.ClickDetails();
                    mode = "same";

                    bool busy = true;
                    sw.IsBusy = () => busy;
                    sw.Refresh();
                    Expect(!sw.ActionEnabled, "Install update is off while Tidy is moving files");
                    await Pause(0.3);
                    Snap(sw, outDir, "25-settings-busy");
                    busy = false;
                    sw.Refresh();
                    Expect(sw.ActionEnabled, "Install update is back on when Tidy is idle");

                    sw.ClickAction();
                    Expect(sw.Current == SettingsWindow.Stage.Downloading, "clicking Install update starts the download");
                    Snap(sw, outDir, "26-settings-downloading");
                    await WaitFor(() => sw.InstallFinished || sw.Current == SettingsWindow.Stage.Failed, 60);
                    Expect(sw.InstallFinished, "download, check and install finished (" + sw.Current + " " + sw.Message + ")");
                    Expect(File.Exists(target) && File.Exists(target + ".old") && !File.Exists(target + ".new"), "the new Tidy.exe is in place and the old one is kept as Tidy.exe.old");
                    Expect(!Directory.Exists(Path.Combine(demo, "UpdateDownloads")) || Directory.GetFiles(Path.Combine(demo, "UpdateDownloads")).Length == 0, "the downloaded copy is cleaned up");
                }
            }
            catch (Exception e)
            {
                Expect(false, "settings checks crashed: " + e);
            }
            finally
            {
                Updater.CurrentOverride = null;
                Updater.ApiUrl = oldApi;
                Updater.TrustedPrefix = oldPrefix;
                Updater.NotesUrlFormat = oldNotes;
                try { if (sw != null) { sw.DryRunInstall = true; sw.Close(); } } catch { }
            }
        }

        static Task Pause(double seconds) => Task.Delay(TimeSpan.FromSeconds(seconds));

        static async Task Idle(AppModel model)
        {
            await Pause(0.4);
            double waited = 0;
            while (model.Busy && waited < 120) { await Pause(0.2); waited += 0.2; }
            await Pause(0.6);
            waited = 0;
            while (Thumbs.Busy > 0 && waited < 20) { await Pause(0.2); waited += 0.2; }
            await Pause(0.8);
        }

        static void Snap(Window window, string outDir, string name)
        {
            try
            {
                var root = (FrameworkElement)window.Content;
                root.UpdateLayout();
                double scale = 2;
                int w = (int)Math.Ceiling(root.ActualWidth * scale), h = (int)Math.Ceiling(root.ActualHeight * scale);
                var rtb = new RenderTargetBitmap(w, h, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Theme.Brush(Theme.Bg), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                    dc.DrawRectangle(new VisualBrush(root), null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
                }
                rtb.Render(dv);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var fs = File.Create(Path.Combine(outDir, name + ".png"))) enc.Save(fs);
                App.Log("snap " + name);
            }
            catch (Exception e) { App.Log("snap " + name + " failed: " + e); }
        }

        // ---------- Sample files ----------

        static void MakeDemoFiles(string demo)
        {
            string d = Path.Combine(demo, "Downloads");
            byte[] sunset = Picture(640, 420, (dc, r) =>
            {
                dc.DrawRectangle(B(69, 135, 217), null, r);
                dc.DrawEllipse(B(250, 199, 51), null, new Point(320, 200), 70, 70);
                dc.DrawRectangle(B(26, 77, 140), null, new Rect(0, 300, 640, 120));
            }, png: true);
            byte[] scan = Picture(420, 560, (dc, r) =>
            {
                dc.DrawRectangle(B(41, 158, 92), null, r);
                dc.DrawRectangle(B(242, 242, 242), null, new Rect(60, 80, 300, 400));
                for (int i = 0; i < 8; i++) dc.DrawRectangle(B(153, 153, 153), null, new Rect(90, 130 + i * 40, 240, 10));
            });
            byte[] portrait = Picture(500, 500, (dc, r) =>
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(255, 45, 85), Color.FromRgb(175, 82, 222), 45), null, r);
                var w = new SolidColorBrush(Color.FromArgb(217, 255, 255, 255));
                dc.DrawEllipse(w, null, new Point(250, 195), 75, 75);
                dc.DrawEllipse(w, null, new Point(250, 370), 140, 110);
            });
            byte[] beach = Picture(600, 400, (dc, r) =>
            {
                dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(48, 176, 199), Color.FromRgb(0, 122, 255), 90), null, r);
                dc.DrawRectangle(B(237, 214, 158), null, new Rect(0, 270, 600, 130));
            });
            Write(sunset, d, "Sunset beach.png");
            Write(scan, d, "scan 2.jpg");
            Write(portrait, d, "IMG_1.jpg", 400);
            Write(portrait, d, "IMG_1 copy.jpg");
            Write(Noise(9000, 1), d, "Poster final.psd");
            Write(Noise(3000, 2), d, "Logo.ai");
            Write(Noise(5200, 3), d, "Song demo.mp3");
            Write(Noise(2100, 4), d, "Budget 2026.xlsx");
            Write(System.Text.Encoding.UTF8.GetBytes("Shopping list\n- milk\n- eggs\n"), d, "notes.txt");
            Write(Pdf(), d, "Invoice.pdf", 30);
            Write(Noise(800, 5), d, "weird.xyz");
            Write(Noise(7000, 6), d, "clip.mp4");
            Write(Noise(4000, 7), d, "Setup.exe");
            // more exact copies, so the duplicates list has enough names to need "Show more"
            Write(sunset, d, "Sunset beach copy.png");
            Write(scan, d, "scan 2 (1).jpg");
            Write(Pdf(), d, "Invoice (1).pdf");
            Write(System.Text.Encoding.UTF8.GetBytes("Shopping list\n- milk\n- eggs\n"), d, "notes copy.txt");
            Write(Noise(3000, 2), d, "Logo copy.ai");
            Write(Noise(5200, 3), d, "Song demo (1).mp3");

            string photos = Path.Combine(demo, "Photos"), backup = Path.Combine(demo, "Backup 2024"), phone = Path.Combine(demo, "Old phone");
            Write(beach, photos, "beach.jpg", 300);
            Write(scan, photos, "scan 2.jpg", 200);
            Write(sunset, photos, "sunset.png");
            Write(beach, phone, "beach copy.jpg");
            Write(scan, phone, @"DCIM\scan 2.jpg");
            Write(Noise(5200, 9), backup, "song.mp3", 100);
            Write(Noise(5200, 9), phone, "song (1).mp3");
            Write(Noise(5200, 9), phone, "song (2).mp3");
            Write(Noise(4000, 10), backup, "notes.txt");
            Write(Noise(7000, 11), backup, "clip.mov");
            Write(Noise(7000, 11), phone, "clip copy.mov");
        }

        static SolidColorBrush B(byte r, byte g, byte b) => new SolidColorBrush(Color.FromRgb(r, g, b));

        static byte[] Picture(int w, int h, Action<DrawingContext, Rect> draw, bool png = false)
        {
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) draw(dc, new Rect(0, 0, w, h));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(dv);
            BitmapEncoder enc = png ? new PngBitmapEncoder() : (BitmapEncoder)new JpegBitmapEncoder { QualityLevel = 80 };
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var ms = new MemoryStream()) { enc.Save(ms); return ms.ToArray(); }
        }

        static void Write(byte[] data, string folder, string name, double daysAgo = 0)
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, data);
            if (daysAgo > 0) File.SetLastWriteTime(path, DateTime.Now.AddDays(-daysAgo));
        }

        static byte[] Noise(int count, ulong seed)
        {
            ulong x = seed * 6364136223846793005UL + 1442695040888963407UL;
            var d = new byte[count];
            for (int i = 0; i < count; i++)
            {
                x = x * 6364136223846793005UL + 1442695040888963407UL;
                d[i] = (byte)(x >> 33);
            }
            return d;
        }

        /// <summary>A tiny one-page PDF.</summary>
        static byte[] Pdf()
        {
            string content = "1 1 1 rg 0 0 420 595 re f 0.24 0.55 1 rg 30 500 360 60 re f 0.75 0.75 0.75 rg 30 440 360 12 re f 30 406 220 12 re f 30 372 360 12 re f";
            var objs = new[]
            {
                "<< /Type /Catalog /Pages 2 0 R >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 420 595] /Contents 4 0 R >>",
                $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            };
            var sb = new System.Text.StringBuilder("%PDF-1.4\n");
            var offsets = new int[objs.Length];
            for (int i = 0; i < objs.Length; i++)
            {
                offsets[i] = sb.Length;
                sb.Append($"{i + 1} 0 obj\n{objs[i]}\nendobj\n");
            }
            int xref = sb.Length;
            sb.Append($"xref\n0 {objs.Length + 1}\n0000000000 65535 f \n");
            foreach (var o in offsets) sb.Append(o.ToString("D10")).Append(" 00000 n \n");
            sb.Append($"trailer\n<< /Size {objs.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
            return System.Text.Encoding.ASCII.GetBytes(sb.ToString());
        }
    }
}
