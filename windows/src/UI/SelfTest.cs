using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>
    /// The safety tests, run by the build on GitHub with "Tidy.exe --selftest results.txt" on a real
    /// Windows machine. Each test checks that no file is ever lost, replaced or copied-then-deleted.
    /// </summary>
    public static class SelfTest
    {
        static readonly StringBuilder Report = new StringBuilder();
        static int passed, failed;

        public static int Run(string outFile)
        {
            string work = Path.Combine(Path.GetTempPath(), "TidyTest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(work);
            Test("a move never replaces a file that's already there", () => MoveNeverReplaces(work));
            Test("names that are taken get (1), (2)...", () => FreeNames(work));
            Test("Sort Folder moves by type, flags duplicates, and Undo puts everything back", () => SortRoundTrip(work));
            Test("sorting again puts a new file next to an existing one without replacing it", () => SortClash(work));
            Test("Check Duplicates finds copies in subfolders and across folders, and Undo puts them back", () => CompareRoundTrip(work));
            Test("Check Duplicates works with a single folder", () => CompareOneFolder(work));
            Test("Choose destination moves extras into one folder, renaming clashes", () => CompareDestination(work));
            Test("Compare in Check Duplicates shows each duplicate beside its original", () => CompareFromSort(work));
            Test("a move to another drive is refused unless copying is allowed, then it's copied, checked and the original removed", () => OtherDrive(work));
            Test("the queue gives each folder its own output subfolder, (2) for clashing names, and Undo puts everything back", () => QueueRoundTrip(work));
            Test("Include Subfolder Contents off: only loose files are sorted, exactly as before", () => SubfoldersOff(work));
            Test("Include Subfolder Contents on: every nested file is sorted flat by type, once, and Undo puts them back", () => SubfoldersOn(work));
            Test("nested files with the same name are numbered, true copies are numbered and flagged", () => SubfoldersClashes(work));
            Test("nested sorting keeps each queued folder separate and looks into a source's own type folders", () => SubfoldersSeparate(work));
            Test("Old folders: original subfolders (even empty) move into Old folders, type folders stay, a clash becomes (2), and Undo puts everything back", () => OldFoldersRoundTrip(work));
            Test("Old folders with an output folder: they go in the original folder, nothing is copied, a queued folder is left alone", () => OldFoldersOutput(work));
            Test("Old folders leaves a folder alone when it still holds a file that wasn't moved", () => OldFoldersPending(work));
            Test("Old folders: a folder with an open file stays and is listed, the rest move, and Undo works", () => OldFoldersLocked(work));
            Test("Old folders: nothing to move makes no folder and no log", () => OldFoldersNothing(work));
            Test("update details: the changes file is read, skipped versions are all listed, and a missing list gives a plain message", () => UpdateDetails());
            Test("each folder is sorted inside itself and nothing is mixed between folders", () => InPlaceSeparate(work));
            Test("with an output folder, Undo also removes the folders Tidy made there", () => OutputUndo(work));
            Test("Check Duplicates with subfolders off only looks at files directly in each folder", () => CompareFlat(work));
            Test("a drive that isn't connected stops the run, keeps every original and lists what is left", () => Interrupted(work));
            Test("a file that is open is skipped and listed, and moves when you try again", () => LockedFile(work));
            Test("the space check only complains when another drive is too full", () => SpaceCheck(work));
            Test("folders inside another chosen folder are left out when subfolders are included", DropInnerTest);
            Test("the undo log knows which drives it needs", () => MissingRootsTest(work));
            Test("undo never replaces a file that took the old spot", () => UndoClash(work));
            Test("Rename: files get their new names, hidden files are left alone, and Undo puts every name back", () => RenameRoundTrip(work));
            Test("Rename: swapped names and case-only changes are renamed in two steps and never overwrite anything", () => RenameTwoStep(work));
            Test("Rename: a taken name gets (1), even when the file with that name is hidden", () => RenameClash(work));
            Test("Rename: a file that changed since the preview stops the whole run before anything is renamed", () => RenameChanged(work));
            Test("Rename: a file that is open is skipped and listed, and renamed when you try again", () => RenameLocked(work));
            Test("Rename: subfolders are included only when asked, and hidden folders such as .git are never entered", () => RenameSubfolders(work));
            Test("Rename: Windows limits (bad characters, reserved names, empty and too long names) are handled", RenameLimits);
            Test("unsafe folders are refused", Refusals);
            Test("the undo log reads back exactly what it wrote", JsonRoundTrip);
            Test("hidden and system files are left alone", () => HiddenSkipped(work));
            Test("update: version numbers are read and compared correctly", UpdateVersions);
            Test("update: the newest release with a Tidy.exe is chosen, Mac-only, draft and pre-releases are ignored", UpdateFindLatest);
            Test("update: asking GitHub gives the release, and a server error gives a plain message", UpdateCheckOnline);
            Test("update: a good download is accepted; wrong size, checksum, version, file type or address is refused and deleted", () => UpdateDownload(work));
            Test("update: a running Tidy.exe is replaced, the old one is kept as .old, and a failed swap changes nothing", () => UpdateSwap(work));
            Report.AppendLine().AppendLine($"{passed} passed, {failed} failed");
            File.WriteAllText(outFile, Report.ToString());
            try { Directory.Delete(work, true); } catch { } // test folder in %TEMP% only
            return failed == 0 ? 0 : 1;
        }

        static void Test(string name, Action body)
        {
            try { body(); passed++; Report.AppendLine("PASS  " + name); }
            catch (Exception e) { failed++; Report.AppendLine("FAIL  " + name + "\n      " + e.Message.Replace("\n", "\n      ")); }
        }

        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

        static string Dir(string work, string name)
        {
            string d = Path.Combine(work, name);
            Directory.CreateDirectory(d);
            return d;
        }

        static void Put(string folder, string rel, string text, int daysAgo = 0)
        {
            string p = Path.Combine(folder, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p));
            File.WriteAllText(p, text);
            if (daysAgo > 0) File.SetLastWriteTime(p, DateTime.Now.AddDays(-daysAgo));
        }

        /// <summary>Every file under folder (relative path → contents hash), including Tidy's own folders.</summary>
        static Dictionary<string, string> Snapshot(string folder) =>
            Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).StartsWith(".tidy-app-"))
                .ToDictionary(f => FileOps.Relative(f, folder), Hash, StringComparer.OrdinalIgnoreCase);

        static string Hash(string path)
        {
            using (var sha = SHA256.Create()) return Convert.ToBase64String(sha.ComputeHash(File.ReadAllBytes(path)));
        }

        static List<string> Contents(Dictionary<string, string> snap) => snap.Values.OrderBy(v => v).ToList();

        static void SameFiles(Dictionary<string, string> before, Dictionary<string, string> after, bool samePlaces)
        {
            Check(Contents(before).SequenceEqual(Contents(after)), $"file contents changed: {before.Count} files before, {after.Count} after");
            if (samePlaces)
            {
                foreach (var kv in before)
                    Check(after.TryGetValue(kv.Key, out var h) && h == kv.Value, $"{kv.Key} isn't back where it was");
            }
        }

        static void MoveNeverReplaces(string work)
        {
            var d = Dir(work, "replace");
            Put(d, "a.txt", "A");
            Put(d, @"sub\a.txt", "B");
            string final = FileOps.MoveNoReplace(Path.Combine(d, "a.txt"), Path.Combine(d, "sub", "a.txt"));
            Check(Path.GetFileName(final) == "a (1).txt", "expected a (1).txt, got " + final);
            Check(File.ReadAllText(Path.Combine(d, "sub", "a.txt")) == "B", "the existing file was changed");
            Check(File.ReadAllText(final) == "A", "the moved file was changed");
            Check(!File.Exists(Path.Combine(d, "a.txt")), "the source is still there");
        }

        static void FreeNames(string work)
        {
            var d = Dir(work, "names");
            Put(d, "photo.jpg", "1");
            Put(d, "photo (1).jpg", "2");
            var taken = new HashSet<string>();
            Check(Path.GetFileName(FileOps.FreeName(Path.Combine(d, "photo.jpg"), taken)) == "photo (2).jpg", "first free name");
            Check(Path.GetFileName(FileOps.FreeName(Path.Combine(d, "PHOTO.jpg"), taken)) == "PHOTO (3).jpg", "names are compared ignoring case");
            Check(Path.GetFileName(FileOps.FreeName(Path.Combine(d, ".hidden"))) == ".hidden", "dot files keep their name");
            Check(Path.GetFileName(FileOps.FreeName(Path.Combine(d, "noext"))) == "noext", "no extension");
        }

        static void SortRoundTrip(string work)
        {
            var d = Dir(work, "sort");
            Put(d, "a.jpg", "img", 10);
            Put(d, "a copy.jpg", "img");
            Put(d, "doc.pdf", "pdf");
            Put(d, "poster.psd", "psd");
            Put(d, "odd.xyz", "xyz");
            Put(d, "Setup.exe", "exe");
            Put(d, @"Existing\keep.txt", "leave me");
            var before = Snapshot(d);
            var plan = Planner.PlanSort(d);
            Check(plan.Moves.Count == 6, "expected 6 moves, got " + plan.Moves.Count);
            Check(plan.Moves.Single(m => m.File.Name == "poster.psd").Category == "Adobe Files", "psd → Adobe Files");
            Check(plan.Moves.Single(m => m.File.Name == "odd.xyz").Category == "Others", "xyz → Others");
            Check(plan.Moves.Single(m => m.File.Name == "Setup.exe").Category == "Installers", "exe → Installers");
            var dupe = plan.Moves.Where(m => m.IsDuplicate).ToList();
            Check(dupe.Count == 1 && dupe[0].File.Name == "a copy.jpg" && dupe[0].Category == "Images", "the newer copy is flagged and still goes to Images");
            var outcome = Planner.Perform(plan.Moves, d);
            Check(outcome.Failed.Count == 0, "failures: " + string.Join("; ", outcome.Failed));
            Check(File.Exists(Path.Combine(d, "Images", "a copy.jpg")), "duplicate sorted by type");
            Check(File.Exists(Path.Combine(d, "Existing", "keep.txt")), "subfolders left alone");
            SameFiles(before, Snapshot(d), false);
            var log = RunLog.Latest(d);
            Check(log != null && RunLog.MoveCount(log) == 6, "log records 6 moves");
            Check((File.GetAttributes(log) & FileAttributes.Hidden) != 0, "the log is hidden");
            var r = RunLog.Undo(log);
            Check(r.Back == 6 && r.Failed == 0 && r.Missing == 0, $"undo: back {r.Back}, failed {r.Failed}, missing {r.Missing}");
            SameFiles(before, Snapshot(d), true);
            Check(!Directory.Exists(Path.Combine(d, "Images")), "empty folders Tidy made are removed");
            Check(RunLog.Latest(d) == null, "undo can't run twice");
        }

        static void SortClash(string work)
        {
            var d = Dir(work, "clash");
            Put(d, @"Images\pic.png", "old");
            Put(d, "pic.png", "new");
            var before = Snapshot(d);
            var plan = Planner.PlanSort(d);
            Check(Path.GetFileName(plan.Moves[0].To) == "pic (1).png", "planned name " + plan.Moves[0].To);
            Planner.Perform(plan.Moves, d);
            Check(File.ReadAllText(Path.Combine(d, "Images", "pic.png")) == "old", "the old file was replaced");
            Check(File.ReadAllText(Path.Combine(d, "Images", "pic (1).png")) == "new", "the new file is missing");
            SameFiles(before, Snapshot(d), false);
            RunLog.Undo(RunLog.Latest(d));
            SameFiles(before, Snapshot(d), true);
            Check(Directory.Exists(Path.Combine(d, "Images")), "a folder Tidy didn't make is never removed");
        }

        static void CompareRoundTrip(string work)
        {
            var a = Dir(work, @"cmp\Photos");
            var b = Dir(work, @"cmp\Backup");
            Put(a, "beach.jpg", "beach", 30);
            Put(b, @"2024\beach copy.jpg", "beach");
            Put(b, "song.mp3", "song", 20);
            Put(b, @"x\song (1).mp3", "song");
            Put(b, @"y\song (2).mp3", "song");
            Put(a, "unique.txt", "only one");
            var beforeA = Snapshot(a); var beforeB = Snapshot(b);
            var plan = Planner.PlanCompare(new List<string> { a, b });
            Check(plan.Sets.Count == 2, "expected 2 sets, got " + plan.Sets.Count);
            var songs = plan.Sets.Single(s => s.Copies.Count == 3);
            Check(songs.Copies[songs.Keep].Name == "song.mp3", "the oldest copy is kept by default");
            var moves = Planner.CompareMoves(plan);
            var all = new MoveOutcome();
            foreach (var kv in moves) { var o = Planner.Perform(kv.Value, plan.Folders[kv.Key]); all.Moved.AddRange(o.Moved); all.Logs.AddRange(o.Logs); all.Failed.AddRange(o.Failed); }
            Check(all.Failed.Count == 0 && all.Moved.Count == 3, $"moved {all.Moved.Count}, failed {all.Failed.Count}");
            Check(File.Exists(Path.Combine(b, "Duplicates", "x", "song (1).mp3")), "extras keep their subfolder inside Duplicates");
            Check(File.Exists(Path.Combine(b, "song.mp3")) && File.Exists(Path.Combine(a, "beach.jpg")), "kept copies stay");
            var again = Planner.PlanCompare(new List<string> { a, b });
            Check(again.Sets.Count == 0, "the Duplicates folder is skipped next time");
            foreach (var log in all.Logs) RunLog.Undo(log);
            SameFiles(beforeA, Snapshot(a), true);
            SameFiles(beforeB, Snapshot(b), true);
        }

        static void CompareOneFolder(string work)
        {
            var a = Dir(work, "one");
            Put(a, "x.txt", "same");
            Put(a, @"deep\deeper\x.txt", "same");
            Put(a, "empty1.txt", "");
            Put(a, "empty2.txt", "");
            var plan = Planner.PlanCompare(new List<string> { a });
            Check(plan.Sets.Count == 1 && plan.Sets[0].Copies.Count == 2, "one set of two (empty files are never called duplicates)");
        }

        static void CompareDestination(string work)
        {
            var a = Dir(work, @"dest\A");
            var b = Dir(work, @"dest\B");
            var dest = Dir(work, @"dest\Found");
            Put(a, "f.txt", "same", 5);
            Put(b, "f.txt", "same");
            Put(a, "g.txt", "other", 5);
            Put(b, @"s\g.txt", "other");
            Put(dest, "f.txt", "already here");
            Check(Planner.SameDisk(a, dest), "same drive");
            var plan = Planner.PlanCompare(new List<string> { a, b });
            var moves = Planner.CompareMoves(plan, dest);
            foreach (var kv in moves) Planner.Perform(kv.Value, plan.Folders[kv.Key]);
            Check(File.ReadAllText(Path.Combine(dest, "f.txt")) == "already here", "existing file in destination replaced");
            Check(File.ReadAllText(Path.Combine(dest, "f (1).txt")) == "same", "clash renamed");
            Check(File.ReadAllText(Path.Combine(dest, "g.txt")) == "other", "moved straight into destination");
        }

        static void CompareFromSort(string work)
        {
            var d = Dir(work, "fromsort");
            Put(d, "a.png", "x", 9);
            Put(d, "a copy.png", "x");
            Put(d, "b.txt", "y", 9);
            Put(d, "b (1).txt", "y");
            Put(d, "c.txt", "y");
            var plan = Planner.PlanSort(d);
            var pairs = plan.Moves.Where(m => m.CopyOf != null).Select(m => (m.From, m.CopyOf)).ToList();
            var cmp = Planner.CompareFromSort(d, pairs);
            Check(cmp.Sets.Count == 2, "two originals");
            Check(cmp.Sets.All(s => s.Keep == 0 && Path.GetFileName(s.Copies[0].Path) is string n && (n == "a.png" || n == "b.txt")), "original first and kept");
            Check(cmp.Sets.Single(s => s.Copies.Count == 3) != null, "both copies of b beside it");
        }

        static void OtherDrive(string work)
        {
            string here = Path.GetPathRoot(work);
            var other = DriveInfo.GetDrives().FirstOrDefault(dr => dr.IsReady && dr.DriveType == DriveType.Fixed &&
                !string.Equals(dr.RootDirectory.FullName, here, StringComparison.OrdinalIgnoreCase));
            if (other == null) { Report.AppendLine("      (no second drive on this machine; skipped)"); return; }
            string target = Path.Combine(other.RootDirectory.FullName, "TidyTest-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(target);
            try
            {
                var d = Dir(work, "drive");
                Put(d, "big.mov", "video");
                try
                {
                    FileOps.MoveNoReplace(Path.Combine(d, "big.mov"), Path.Combine(target, "big.mov"));
                    throw new Exception("the move to another drive was allowed");
                }
                catch (MoveException) { }
                Check(File.ReadAllText(Path.Combine(d, "big.mov")) == "video", "the file left its folder");
                Check(!File.Exists(Path.Combine(target, "big.mov")), "a copy was made on the other drive");
                Check(!Planner.SameDisk(d, target), "SameDisk sees two drives");
                // with copying allowed (after the heads-up): copied, checked, original removed, Undo copies it back
                try
                {
                    FileOps.MoveOrCopy(Path.Combine(d, "big.mov"), Path.Combine(target, "big.mov"), false);
                    throw new Exception("MoveOrCopy copied without permission");
                }
                catch (MoveException) { }
                Check(File.Exists(Path.Combine(d, "big.mov")), "the file left its folder without permission");
                var item = Scanner.Item(Path.Combine(d, "big.mov"), 0, "big.mov");
                Check(item != null, "couldn't read the test file");
                var move = new PlannedMove(item, Path.Combine(target, "Videos", "big.mov"), "Videos", null);
                var outcome = Planner.Perform(new List<PlannedMove> { move }, d, null, true);
                Check(outcome.Failed.Count == 0 && outcome.Moved.Count == 1, "cross-drive move failed: " + string.Join("; ", outcome.Failed));
                Check(File.ReadAllText(Path.Combine(target, "Videos", "big.mov")) == "video", "the copy is missing or different");
                Check(!File.Exists(Path.Combine(d, "big.mov")), "the original wasn't removed after the copy was checked");
                var back = RunLog.Undo(RunLog.Latest(d));
                Check(back.Back == 1 && back.Failed == 0, $"undo across drives: back {back.Back}, failed {back.Failed}");
                Check(File.ReadAllText(Path.Combine(d, "big.mov")) == "video", "undo didn't bring the file back");
                Check(!File.Exists(Path.Combine(target, "Videos", "big.mov")), "undo left a copy behind");
                Check(!Directory.GetFiles(target, "*.tidypart", SearchOption.AllDirectories).Any(), "a temporary .tidypart copy was left behind");
                Report.AppendLine($"      (checked {here} → {other.RootDirectory.FullName})");
            }
            finally { try { Directory.Delete(target, true); } catch { } }
        }

        static void QueueRoundTrip(string work)
        {
            var a = Dir(work, @"qa\Photos");
            var b = Dir(work, @"qb\Photos");
            var output = Dir(work, "qout");
            Put(a, "one.jpg", "1");
            Put(b, "two.jpg", "2");
            var taken = new HashSet<string>();
            string da = Planner.FreeFolderName(output, Planner.SafeFolderName(a), taken);
            string db = Planner.FreeFolderName(output, Planner.SafeFolderName(b), taken);
            Check(Path.GetFileName(da) == "Photos" && Path.GetFileName(db) == "Photos (2)", $"names: {Path.GetFileName(da)}, {Path.GetFileName(db)}");
            Check(Planner.SafeFolderName(@"E:\") == "Drive E", "a drive root gets a usable name");
            var oa = Planner.Perform(Planner.Retarget(Planner.PlanSort(a), da), a, null, true);
            var ob = Planner.Perform(Planner.Retarget(Planner.PlanSort(b), db), b, null, true);
            Check(oa.Failed.Count == 0 && ob.Failed.Count == 0, "queue moves failed");
            Check(File.Exists(Path.Combine(da, "Images", "one.jpg")) && File.Exists(Path.Combine(db, "Images", "two.jpg")), "each folder got its own subfolder");
            Check(!File.Exists(Path.Combine(a, "one.jpg")) && !File.Exists(Path.Combine(b, "two.jpg")), "the sources still have their files");
            Check(RunLog.Undo(RunLog.Latest(a)).Back == 1 && RunLog.Undo(RunLog.Latest(b)).Back == 1, "undo didn't put both back");
            Check(File.ReadAllText(Path.Combine(a, "one.jpg")) == "1" && File.ReadAllText(Path.Combine(b, "two.jpg")) == "2", "files not back where they were");
        }

        static void SubfoldersOff(string work)
        {
            var d = Dir(work, "subOff");
            Put(d, "top.jpg", "t");
            Put(d, @"a\b\deep.jpg", "d");
            Put(d, @"a\note.txt", "n");
            var plan = Planner.PlanSort(d);
            Check(plan.Moves.Count == 1 && plan.Moves[0].File.Name == "top.jpg", "only top.jpg is planned, got " + string.Join(", ", plan.Moves.Select(m => m.File.RelativePath)));
            Check(!plan.IncludeSubfolders, "the plan says subfolders were left out");
            var explicitOff = Planner.PlanSort(d, null, null, false);
            Check(explicitOff.Moves.Count == 1, "explicit off matches the default");
        }

        static void SubfoldersOn(string work)
        {
            var d = Dir(work, "subOn");
            Put(d, "top.jpg", "t");
            Put(d, @"a\b\c\d\e\deep.jpg", "deep");
            Put(d, @"a\note.txt", "note");
            Put(d, @"a\b\song.mp3", "song");
            Put(d, @"z\sheet.xlsx", "sheet");
            Put(d, @"Images\existing.jpg", "already sorted");
            Put(d, @".hidden\x.txt", "hidden folder");
            Put(d, @"a\.dot.txt", "dot");
            Put(d, @"a\secret.txt", "secret");
            File.SetAttributes(Path.Combine(d, "a", "secret.txt"), FileAttributes.Hidden);
            Directory.CreateDirectory(Path.Combine(d, "empty", "nothing"));
            var before = Snapshot(d);
            var plan = Planner.PlanSort(d, null, null, true);
            var from = plan.Moves.Select(m => m.File.RelativePath).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            var expected = new[] { "top.jpg", @"a\b\c\d\e\deep.jpg", @"a\note.txt", @"a\b\song.mp3", @"z\sheet.xlsx" }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            Check(from.SequenceEqual(expected, StringComparer.OrdinalIgnoreCase), "planned: " + string.Join(", ", from));
            Check(plan.IncludeSubfolders && plan.NestedCount == 4, "four nested files counted, got " + plan.NestedCount);
            Check(plan.Moves.Select(m => m.From).Distinct(FileOps.PathComparer).Count() == plan.Moves.Count, "a file is planned twice");
            Check(plan.Moves.Select(m => m.To).Distinct(FileOps.PathComparer).Count() == plan.Moves.Count, "two files share a destination");
            Check(plan.Moves.All(m => FileOps.PathComparer.Equals(Path.GetDirectoryName(m.To), Path.Combine(d, m.Category))), "files go flat into the type folders");
            Check(plan.Moves.Single(m => m.File.Name == "deep.jpg").Category == "Images", "deep.jpg → Images");
            var outcome = Planner.Perform(plan.Moves, d);
            Check(outcome.Failed.Count == 0 && outcome.Moved.Count == 5, $"moved {outcome.Moved.Count}, failures: " + string.Join("; ", outcome.Failed));
            Check(File.Exists(Path.Combine(d, "Images", "deep.jpg")) && File.Exists(Path.Combine(d, "Images", "existing.jpg")), "files landed in Images, existing one untouched");
            Check(File.Exists(Path.Combine(d, ".hidden", "x.txt")) && File.Exists(Path.Combine(d, "a", ".dot.txt")) && File.Exists(Path.Combine(d, "a", "secret.txt")), "hidden files stay where they were");
            SameFiles(before, Snapshot(d), false);
            var again = Planner.PlanSort(d, null, null, true);
            Check(again.Moves.Count == 0, "sorting again found " + again.Moves.Count + " files (type folders must not be looked into)");
            var r = RunLog.Undo(RunLog.Latest(d));
            Check(r.Back == 5 && r.Failed == 0 && r.Missing == 0, $"undo: back {r.Back}, failed {r.Failed}, missing {r.Missing}");
            SameFiles(before, Snapshot(d), true);
        }

        static void SubfoldersClashes(string work)
        {
            var d = Dir(work, "subClash");
            Put(d, @"a\pic.png", "first picture", 5);
            Put(d, @"z\pic.png", "another picture");
            Put(d, @"a\doc.pdf", "same document", 9);
            Put(d, @"z\doc.pdf", "same document");
            Put(d, "readme.txt", "loose");
            Put(d, @"q\readme.txt", "nested, different");
            var before = Snapshot(d);
            var plan = Planner.PlanSort(d, null, null, true);
            Check(plan.Moves.Count == 6, "expected 6 moves, got " + plan.Moves.Count);
            var pics = plan.Moves.Where(m => m.File.Name == "pic.png").OrderBy(m => Path.GetFileName(m.To), StringComparer.Ordinal).ToList();
            Check(pics.Count == 2 && Path.GetFileName(pics[0].To) == "pic (1).png" && Path.GetFileName(pics[1].To) == "pic.png", "pictures: " + string.Join(", ", pics.Select(m => Path.GetFileName(m.To))));
            Check(pics.All(m => !m.IsDuplicate), "different pictures with one name are numbered, not flagged");
            var docs = plan.Moves.Where(m => m.File.Name == "doc.pdf").ToList();
            Check(docs.Count == 2 && docs.Select(m => Path.GetFileName(m.To)).OrderBy(x => x, StringComparer.Ordinal).SequenceEqual(new[] { "doc (1).pdf", "doc.pdf" }), "documents are both moved, one numbered");
            var copy = docs.Single(m => m.IsDuplicate);
            Check(copy.File.RelativePath == @"z\doc.pdf" && Path.GetFileName(copy.To) == "doc (1).pdf", "the newer copy is numbered and flagged");
            Check(copy.CopyOf != null && FileOps.PathComparer.Equals(copy.CopyOf, Path.Combine(d, "a", "doc.pdf")), "flagged as a copy of the older one");
            Check(Path.GetFileName(plan.Moves.Single(m => m.File.RelativePath == "readme.txt").To) == "readme.txt", "the loose file keeps the plain name");
            Check(Path.GetFileName(plan.Moves.Single(m => m.File.RelativePath == @"q\readme.txt").To) == "readme (1).txt", "the nested file gets the number");
            var outcome = Planner.Perform(plan.Moves, d);
            Check(outcome.Failed.Count == 0, "failures: " + string.Join("; ", outcome.Failed));
            Check(Directory.GetFiles(Path.Combine(d, "Images")).Length == 2, "both pictures are there");
            Check(Directory.GetFiles(Path.Combine(d, "Documents")).Length == 4, "nothing was overwritten in Documents");
            SameFiles(before, Snapshot(d), false);
            RunLog.Undo(RunLog.Latest(d));
            SameFiles(before, Snapshot(d), true);
        }

        static void OldFoldersRoundTrip(string work)
        {
            var d = Dir(work, "oldA");
            Put(d, "a.jpg", "a");
            Put(d, @"Trip\b.jpg", "b");
            Put(d, @"Trip\Sub\c.txt", "c");
            Directory.CreateDirectory(Path.Combine(d, "Empty", "Deeper"));
            Put(d, @"Images\mine.jpg", "my own Images folder");
            Put(d, @"Old folders\Trip\old.txt", "from an earlier sort");
            Put(d, @".hidden\x.txt", "hidden folder");
            var before = Snapshot(d);
            var plan = Planner.PlanSort(d, null, null, true, true);
            Check(plan.Moves.Count == 3, "planned " + plan.Moves.Count + ": " + string.Join(", ", plan.Moves.Select(m => m.File.RelativePath)));
            Check(!plan.Moves.Any(m => m.File.RelativePath.StartsWith("Old folders", StringComparison.OrdinalIgnoreCase)), "Old folders is never looked into");
            Check(plan.OldFolders == 2, "two folders will move (Trip, Empty), got " + plan.OldFolders);
            var outcome = Planner.Perform(plan.Moves, d);
            Check(outcome.Failed.Count == 0, "failures: " + string.Join("; ", outcome.Failed));
            var r = Planner.MoveOldFolders(d, true, null, null, outcome.Logs.LastOrDefault());
            Check(r.Moved == 2 && r.Notes.Count == 0, $"moved {r.Moved} folders, notes: " + string.Join("; ", r.Notes));
            Check(Directory.Exists(Path.Combine(d, "Old folders", "Trip (2)", "Sub")), "Trip became Trip (2) because Old folders already had a Trip");
            Check(File.Exists(Path.Combine(d, "Old folders", "Trip", "old.txt")), "the earlier Trip in Old folders was not touched");
            Check(Directory.Exists(Path.Combine(d, "Old folders", "Empty", "Deeper")), "an empty folder moved too, with its nesting");
            Check(!Directory.Exists(Path.Combine(d, "Trip")) && !Directory.Exists(Path.Combine(d, "Empty")), "the originals are gone from the top");
            Check(File.Exists(Path.Combine(d, "Images", "mine.jpg")) && File.Exists(Path.Combine(d, "Images", "a.jpg")) && File.Exists(Path.Combine(d, "Documents", "c.txt")), "Tidy's own folders stayed and hold the sorted files");
            Check(File.Exists(Path.Combine(d, ".hidden", "x.txt")), "a hidden folder was left alone");
            var again = Planner.PlanSort(d, null, null, true, true);
            Check(again.Moves.Count == 0 && again.OldFolders == 0, $"sorting again finds nothing ({again.Moves.Count} files, {again.OldFolders} folders)");
            var u = RunLog.Undo(RunLog.Latest(d));
            Check(u.Folders == 2 && u.FoldersLeft == 0 && u.Back == 3 && u.Failed == 0, $"undo: folders {u.Folders}, left {u.FoldersLeft}, files {u.Back}, failed {u.Failed}");
            Check(Directory.Exists(Path.Combine(d, "Trip", "Sub")) && Directory.Exists(Path.Combine(d, "Empty", "Deeper")), "undo put the folders back");
            Check(!Directory.Exists(Path.Combine(d, "Old folders", "Trip (2)")) && File.Exists(Path.Combine(d, "Old folders", "Trip", "old.txt")), "undo left the earlier Old folders content alone");
            SameFiles(before, Snapshot(d), true);
        }

        static void OldFoldersOutput(string work)
        {
            var s = Dir(work, @"oldB\src");
            var o = Dir(work, @"oldB\out");
            Put(s, @"Trip\b.jpg", "b");
            Put(s, @"Images\mine.jpg", "mine");
            Directory.CreateDirectory(Path.Combine(s, "Empty"));
            Put(s, @"Keep\Inner\q.txt", "queued folder inside");
            var before = Snapshot(s);
            var plan = Planner.PlanSort(s, null, null, true, false);
            Check(plan.OldFolders == 4, "four folders to move, got " + plan.OldFolders);
            string dest = Planner.FreeFolderName(o, Planner.SafeFolderName(s), new HashSet<string>());
            var outcome = Planner.Perform(Planner.Retarget(plan, dest), s, null, true, o);
            Check(outcome.Failed.Count == 0, "failures: " + string.Join("; ", outcome.Failed));
            var queuedInside = Path.Combine(s, "Keep", "Inner");
            var r = Planner.MoveOldFolders(s, false, null, new[] { queuedInside, o }, outcome.Logs.LastOrDefault());
            Check(r.Moved == 3, "Trip, Images (a normal folder when there is an output folder) and Empty moved, got " + r.Moved);
            Check(Directory.Exists(Path.Combine(s, "Keep", "Inner")), "a folder holding another queued folder stays");
            Check(Directory.Exists(Path.Combine(s, "Old folders", "Images")) && Directory.Exists(Path.Combine(s, "Old folders", "Trip")) && Directory.Exists(Path.Combine(s, "Old folders", "Empty")), "the old folders are in the original folder");
            Check(!Directory.Exists(Path.Combine(dest, "Old folders")) && Directory.GetDirectories(dest).All(x => Planner.IsTypeFolderName(Path.GetFileName(x))), "the output folder holds only sorted files");
            var u = RunLog.Undo(RunLog.Latest(s));
            Check(u.Folders == 3 && u.Failed == 0, $"undo: folders {u.Folders}, failed {u.Failed}");
            Check(Directory.GetDirectories(o).Length == 0 && !Directory.Exists(Path.Combine(s, "Old folders")), "undo removed what Tidy made");
            SameFiles(before, Snapshot(s), true);
        }

        static void OldFoldersPending(string work)
        {
            var d = Dir(work, "oldC");
            Put(d, @"Trip\b.jpg", "b");
            Put(d, @"Other\c.jpg", "c");
            var pending = new[] { Path.Combine(d, "Trip", "b.jpg") };
            var r = Planner.MoveOldFolders(d, true, pending, null, null);
            Check(r.Moved == 1 && Directory.Exists(Path.Combine(d, "Old folders", "Other")), "only Other moved, got " + r.Moved);
            Check(File.Exists(pending[0]), "the folder with the waiting file is exactly where it was");
            RunLog.Undo(r.Log);
            Check(File.Exists(Path.Combine(d, "Other", "c.jpg")), "undo put Other back");
        }

        static void OldFoldersLocked(string work)
        {
            var d = Dir(work, "oldD");
            Put(d, @"Locked\x.txt", "x");
            Put(d, @"Free\y.txt", "y");
            FileStream hold = new FileStream(Path.Combine(d, "Locked", "x.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
            Planner.OldFoldersResult r;
            try { r = Planner.MoveOldFolders(d, true, null, null, null); }
            finally { hold.Dispose(); }
            Check(r.Moved == 1 && Directory.Exists(Path.Combine(d, "Old folders", "Free")), "the free folder moved, got " + r.Moved);
            Check(r.Notes.Count == 1 && r.Notes[0].StartsWith("Locked stayed where it was"), "the open one is listed: " + string.Join("; ", r.Notes));
            Check(File.Exists(Path.Combine(d, "Locked", "x.txt")), "the folder with the open file is untouched");
            var u = RunLog.Undo(r.Log);
            Check(u.Folders == 1 && Directory.Exists(Path.Combine(d, "Free")) && !Directory.Exists(Path.Combine(d, "Old folders")), "undo put Free back and removed the empty Old folders");
        }

        static void OldFoldersNothing(string work)
        {
            var d = Dir(work, "oldE");
            Put(d, "a.jpg", "a");
            Directory.CreateDirectory(Path.Combine(d, "Images"));
            var r = Planner.MoveOldFolders(d, true, null, null, null);
            Check(r.Moved == 0 && r.Log == null && r.Notes.Count == 0, "nothing to do");
            Check(!Directory.Exists(Path.Combine(d, "Old folders")) && RunLog.Latest(d) == null, "no Old folders and no log were made");
        }

        static void UpdateDetails()
        {
            string text = "## 1.7.0\n- Seven\n- Seven b\n## 1.6.0\r\n- Six\nnot a change\n## 1.5.0\n- Five\n## junk\n- ignored\n## 1.4.0\n- Four\n";
            var all = Updater.ParseChangelog(text);
            Check(all.Count == 4 && all[0].Lines.Count == 2 && all[1].Lines.SequenceEqual(new[] { "Six" }), "read " + all.Count + " versions");
            var skipped = Updater.ChangesBetween(all, new Version(1, 4, 0), new Version(1, 7, 0));
            Check(skipped.Select(e => e.Version.ToString()).SequenceEqual(new[] { "1.7.0", "1.6.0", "1.5.0" }), "skipped versions are all listed, newest first: " + string.Join(",", skipped.Select(e => e.Version)));
            Check(Updater.ChangesBetween(all, new Version(1, 7, 0), new Version(1, 7, 0)).Count == 0, "nothing when you have the newest");
            Check(Updater.ParseChangelog("").Count == 0 && Updater.ParseChangelog(null).Count == 0, "empty text gives no versions");
            var embedded = Updater.ParseChangelog(Updater.EmbeddedNotes());
            Check(embedded.Count >= 5 && embedded.All(e => e.Lines.Count > 0), "the list inside Tidy.exe has " + embedded.Count + " versions");
            Check(embedded.Any(e => e.Version == Updater.Current), "the list covers the version that is running (" + Updater.Current + ")");
            string old = Updater.NotesUrlFormat;
            try
            {
                using (var gh = new FakeGitHub())
                {
                    Updater.NotesUrlFormat = gh.Base + "raw/{0}/CHANGELOG.txt";
                    string asked = null;
                    gh.Handler = path => { asked = path; return Tuple.Create(200, Utf8(text)); };
                    var got = Updater.ParseChangelog(Updater.FetchNotes(new ReleaseInfo { Tag = "v1.7.0" }));
                    Check(asked == "/raw/v1.7.0/CHANGELOG.txt" && got.Count == 4, "the list is fetched for the release's own tag: " + asked);
                    gh.Handler = path => Tuple.Create(404, Utf8("no"));
                    string msg = null;
                    try { Updater.FetchNotes(new ReleaseInfo { Tag = "v1.7.0" }); } catch (UpdateException e) { msg = e.Message; }
                    Check(msg != null && msg.Contains("404"), "a missing list gives a plain message: " + msg);
                }
            }
            finally { Updater.NotesUrlFormat = old; }
        }

        static void SubfoldersSeparate(string work)
        {
            var a = Dir(work, @"sepA\Trips");
            var b = Dir(work, @"sepB\Trips");
            var output = Dir(work, "sepOut");
            Put(a, @"2023\beach.jpg", "beach photo", 8);
            Put(b, @"2024\beach.jpg", "beach photo");   // the same file in the other source is not a duplicate of it
            Put(a, @"2023\a-only.txt", "a");
            Put(b, @"x\y\b-only.txt", "b");
            Put(a, @"Images\old.jpg", "kept in a's own Images folder");
            var taken = new HashSet<string>();
            string da = Planner.FreeFolderName(output, Planner.SafeFolderName(a), taken);
            string db = Planner.FreeFolderName(output, Planner.SafeFolderName(b), taken);
            var pa = Planner.PlanSort(a, null, null, true, false);
            var pb = Planner.PlanSort(b, null, null, true, false);
            Check(pa.Moves.Count == 3 && pb.Moves.Count == 2, $"planned {pa.Moves.Count} and {pb.Moves.Count}");
            Check(pa.Moves.All(m => !m.IsDuplicate) && pb.Moves.All(m => !m.IsDuplicate), "files in different sources are never called duplicates of each other");
            Check(pa.Moves.Any(m => m.File.RelativePath == @"Images\old.jpg"), "a type-named folder in a queued source is a normal source folder (its files go to the output)");
            var oa = Planner.Perform(Planner.Retarget(pa, da), a, null, true);
            var ob = Planner.Perform(Planner.Retarget(pb, db), b, null, true);
            Check(oa.Failed.Count == 0 && ob.Failed.Count == 0, "queue moves failed");
            Check(Directory.GetFiles(da, "*", SearchOption.AllDirectories).Length == 3, "A's output holds exactly A's files");
            Check(Directory.GetFiles(db, "*", SearchOption.AllDirectories).Length == 2, "B's output holds exactly B's files");
            Check(File.Exists(Path.Combine(da, "Images", "beach.jpg")) && File.Exists(Path.Combine(db, "Images", "beach.jpg")), "each source has its own beach.jpg, no numbering across sources");
            Check(!File.Exists(Path.Combine(da, "Documents", "b-only.txt")) && File.Exists(Path.Combine(db, "Documents", "b-only.txt")), "B's file is only in B's output");
            Check(RunLog.Undo(RunLog.Latest(a)).Back == 3 && RunLog.Undo(RunLog.Latest(b)).Back == 2, "undo put everything back");
            Check(File.Exists(Path.Combine(a, "2023", "beach.jpg")) && File.Exists(Path.Combine(b, "x", "y", "b-only.txt")), "files are back in their nested folders");
            // sorting inside the folder itself never looks into its own type folders
            var inside = Planner.PlanSort(a, null, null, true, true);
            Check(inside.Moves.All(m => !m.File.RelativePath.StartsWith(@"Images\", StringComparison.OrdinalIgnoreCase)), "type folders are skipped when files are sorted inside the folder");
        }


        static string FreeLetter()
        {
            for (char c = 'Q'; c >= 'F'; c--) if (!Directory.Exists(c + @":\")) return c + ":";
            return null;
        }

        static void InPlaceSeparate(string work)
        {
            var a = Dir(work, @"ipA\Trip");
            var b = Dir(work, @"ipB\Trip");
            Put(a, "one.jpg", "1"); Put(a, "a.txt", "a");
            Put(b, "two.png", "2"); Put(b, "b.mp3", "b");
            foreach (var f in new[] { a, b })
            {
                var plan = Planner.PlanSort(f);
                var o = Planner.Perform(plan.Moves, f, null, true);
                Check(o.Failed.Count == 0 && !o.Interrupted, "moves failed");
            }
            Check(File.Exists(Path.Combine(a, "Images", "one.jpg")) && File.Exists(Path.Combine(a, "Documents", "a.txt")), "A is sorted inside A");
            Check(File.Exists(Path.Combine(b, "Images", "two.png")) && File.Exists(Path.Combine(b, "Audio", "b.mp3")), "B is sorted inside B");
            Check(!File.Exists(Path.Combine(a, "Images", "two.png")) && Directory.GetFiles(a, "*", SearchOption.AllDirectories).Count(x => !Path.GetFileName(x).StartsWith(".tidy-app-")) == 2, "A holds only A's files");
            Check(Directory.GetFiles(b, "*", SearchOption.AllDirectories).Count(x => !Path.GetFileName(x).StartsWith(".tidy-app-")) == 2, "B holds only B's files");
        }

        static void OutputUndo(string work)
        {
            var a = Dir(work, @"ouA\Photos");
            var output = Dir(work, "ouOut");
            Put(a, "one.jpg", "1"); Put(a, "n.txt", "n");
            string da = Planner.FreeFolderName(output, Planner.SafeFolderName(a), new HashSet<string>());
            var o = Planner.Perform(Planner.Retarget(Planner.PlanSort(a, null, null, false, false), da), a, null, true, output);
            Check(o.Failed.Count == 0 && File.Exists(Path.Combine(da, "Images", "one.jpg")), "files went to the output subfolder");
            Check(RunLog.Undo(o.Logs[0]).Back == 2, "undo put both back");
            Check(File.Exists(Path.Combine(a, "one.jpg")) && File.Exists(Path.Combine(a, "n.txt")), "files are back");
            Check(!Directory.Exists(da), "the empty folders Tidy made in the output folder are removed");
            Check(Directory.Exists(output), "the output folder itself is kept");
        }

        static void CompareFlat(string work)
        {
            var a = Dir(work, "flat");
            Put(a, "x.txt", "same"); Put(a, "y.txt", "same"); Put(a, @"sub\x.txt", "same");
            Check(Planner.PlanCompare(new List<string> { a }, null, null, false).Sets.Single().Copies.Count == 2, "off: only the two loose files are compared");
            Check(Planner.PlanCompare(new List<string> { a }, null, null, true).Sets.Single().Copies.Count == 3, "on: the subfolder file counts too");
        }

        static void Interrupted(string work)
        {
            string gone = FreeLetter();
            if (gone == null) { Report.AppendLine("      (no free drive letter; skipped)"); return; }
            var d = Dir(work, "intr");
            Put(d, "a.txt", "a"); Put(d, "b.txt", "b");
            var plan = Planner.PlanSort(d);
            var moves = plan.Moves.Select(m => new PlannedMove(m.File, gone + @"\TidyGone\" + m.Category + @"\" + m.File.Name, m.Category, null)).ToList();
            var o = Planner.Perform(moves, d, null, true);
            Check(o.Interrupted && o.Missing == gone, "the missing drive wasn't noticed: " + o.Missing);
            Check(o.Remaining.Count == 2 && o.Moved.Count == 0 && o.Failed.Count == 0, "the files should all be listed as not moved");
            Check(File.Exists(Path.Combine(d, "a.txt")) && File.Exists(Path.Combine(d, "b.txt")), "an original was lost");
        }

        static void LockedFile(string work)
        {
            var d = Dir(work, "locked");
            Put(d, "a.txt", "a"); Put(d, "b.txt", "b");
            var plan = Planner.PlanSort(d);
            Check(!FileOps.IsCloudOnly(Path.Combine(d, "a.txt")), "an ordinary file isn't cloud-only");
            MoveOutcome o;
            using (new FileStream(Path.Combine(d, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                o = Planner.Perform(plan.Moves, d, null, true);
            Check(o.Moved.Count == 1 && o.Failed.Count == 1 && o.Retry.Count == 1 && !o.Interrupted, $"moved {o.Moved.Count}, failed {o.Failed.Count}, retry {o.Retry.Count}");
            Check(o.Failed[0].StartsWith("a.txt"), "the reason names the file: " + o.Failed[0]);
            Check(File.Exists(Path.Combine(d, "a.txt")), "the open file was moved");
            var again = Planner.Perform(o.Retry, d, null, true);
            Check(again.Moved.Count == 1 && again.Failed.Count == 0, "try again didn't move it");
            o.Absorb(again);
            Check(o.Moved.Count == 2 && !o.HasPending && o.Logs.Count == 2, "results weren't combined");
            foreach (var log in o.Logs) RunLog.Undo(log);
            Check(File.Exists(Path.Combine(d, "a.txt")) && File.Exists(Path.Combine(d, "b.txt")), "undo didn't put both back");
        }

        // ---------- Rename ----------

        static List<RenameRow> RenamePlan(string d, RenameRules rules, bool subs = false)
        {
            var rows = RenamePlanner.Scan(d, subs);
            RenamePlanner.Plan(rows, rules, RenamePlanner.NamesOnDisk);
            return rows;
        }

        static RenameOutcome RenameRun(List<RenameRow> rows, bool check = true)
        {
            var logs = new Dictionary<string, RunLog>(StringComparer.OrdinalIgnoreCase);
            try
            {
                return RenameRunner.Run(rows.Where(r => r.WillRename).ToList(),
                    root => { if (!logs.TryGetValue(root, out var l)) logs[root] = l = new RunLog(root, DateTime.Now, RunLog.RenamePrefix); return l; }, check, null, null);
            }
            finally { foreach (var l in logs.Values) l.Close(); }
        }

        static string Names(string d) => string.Join(",", new DirectoryInfo(d).GetFiles().Where(f => !f.Name.StartsWith(".")).Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal));

        static void RenameRoundTrip(string work)
        {
            var d = Dir(work, "ren1");
            Put(d, "IMG_1.jpg", "1"); Put(d, "IMG_2.jpg", "2"); Put(d, "notes.txt", "n"); Put(d, ".hidden-IMG", "h");
            var rows = RenamePlan(d, new RenameRules { ReplaceOn = true, Find = "img_", With = "Trip " });
            Check(rows.Count == 3, "the hidden file was listed: " + rows.Count);
            var o = RenameRun(rows);
            Check(o.Done.Count == 2 && o.Skipped.Count == 0 && o.Changed.Count == 0, $"done {o.Done.Count}, skipped {o.Skipped.Count}");
            Check(Names(d) == "Trip 1.jpg,Trip 2.jpg,notes.txt", "names: " + Names(d));
            Check(File.Exists(Path.Combine(d, ".hidden-IMG")), "the hidden file was touched");
            Check(RunLog.Latest(d) == null, "a rename left a Sort log, so Undo last on Sort would put it back");
            var log = RunLog.Latest(d, RunLog.RenamePrefix);
            Check(log != null, "no rename log");
            Check(RunLog.Undo(log).Back == 2, "undo didn't put both back");
            Check(Names(d) == "IMG_1.jpg,IMG_2.jpg,notes.txt", "after undo: " + Names(d));
            Check(RunLog.Latest(d, RunLog.RenamePrefix) == null, "undo can run twice");
        }

        static void RenameTwoStep(string work)
        {
            var d = Dir(work, "ren2");
            Put(d, "a.txt", "A", 5); Put(d, "01 a.txt", "B", 1); Put(d, "Photo.JPG", "P");
            // a.txt is the older file, so it becomes "01 a.txt", the name the other file gives up
            var rows = RenamePlan(d, new RenameRules { NumberOn = true, NumberBefore = true, ByDate = true, Digits = 2 });
            Check(rows.Where(r => r.OldName == "a.txt").Single().TwoStep, "the swap wasn't marked as two steps");
            var o = RenameRun(rows);
            Check(o.Done.Count == 3 && o.Skipped.Count == 0, $"done {o.Done.Count}, skipped {o.Skipped.Count}");
            var content = new DirectoryInfo(d).GetFiles().Where(f => !f.Name.StartsWith(".")).ToDictionary(f => f.Name, f => File.ReadAllText(f.FullName));
            Check(content.Count == 3, "a file went missing: " + Names(d));
            Check(content.Values.OrderBy(v => v).SequenceEqual(new[] { "A", "B", "P" }), "contents changed");
            Check(RunLog.Undo(RunLog.Latest(d, RunLog.RenamePrefix)).Failed == 0, "undo failed");
            Check(Names(d) == "01 a.txt,Photo.JPG,a.txt" && File.ReadAllText(Path.Combine(d, "a.txt")) == "A", "after undo: " + Names(d));
            // case only: Windows needs a way round to change the capitals of a name
            var rows2 = RenamePlan(d, new RenameRules { CaseOn = true, Case = CaseMode.Lower });
            var photo = rows2.Single(r => r.OldName == "Photo.JPG");
            Check(photo.WillRename && photo.TwoStep && photo.NewName == "photo.JPG", "case-only: " + photo.NewName + " " + photo.State);
            var o2 = RenameRun(rows2);
            Check(o2.Skipped.Count == 0, "case-only change was skipped");
            Check(new DirectoryInfo(d).GetFiles("photo.JPG").Single().Name == "photo.JPG", "the capitals didn't change: " + Names(d));
        }

        static void RenameClash(string work)
        {
            var d = Dir(work, "ren3");
            Put(d, "copy a.txt", "new"); Put(d, "a.txt", "old"); Put(d, "b1.txt", "b1"); Put(d, "b2.txt", "b2"); Put(d, ".b.txt", "hidden");
            var rows = RenamePlan(d, new RenameRules { ReplaceOn = true, Find = "copy ", With = "" });
            var o = RenameRun(rows);
            Check(o.Done.Count == 1, "done " + o.Done.Count);
            Check(File.ReadAllText(Path.Combine(d, "a.txt")) == "old", "an existing file was replaced");
            Check(File.ReadAllText(Path.Combine(d, "a (1).txt")) == "new", "the renamed file didn't get (1)");
            // two files get the same name, and a hidden file already has it
            var e = Dir(work, "ren3b");
            Put(e, "b1.txt", "b1"); Put(e, "b2.txt", "b2"); Put(e, "b.txt", "hidden");
            File.SetAttributes(Path.Combine(e, "b.txt"), FileAttributes.Hidden);
            var rows2 = RenamePlan(e, new RenameRules { RemoveOn = true, Chars = "12" });
            RenameRun(rows2);
            Check(Names(e) == "b (1).txt,b (2).txt,b.txt", "names: " + Names(e));
            Check(File.ReadAllText(Path.Combine(e, "b.txt")) == "hidden", "the hidden file was replaced");
        }

        static void RenameChanged(string work)
        {
            var d = Dir(work, "ren4");
            Put(d, "a.txt", "a"); Put(d, "b.txt", "b"); Put(d, "c.txt", "c");
            var rows = RenamePlan(d, new RenameRules { AddOn = true, Before = "X " });
            File.AppendAllText(Path.Combine(d, "b.txt"), "changed in another app");
            var o = RenameRun(rows);
            Check(o.Changed.Count == 1 && o.Done.Count == 0, $"changed {o.Changed.Count}, done {o.Done.Count}");
            Check(Names(d) == "a.txt,b.txt,c.txt", "something was renamed: " + Names(d));
            File.Delete(Path.Combine(d, "c.txt"));
            var rows2 = RenamePlan(d, new RenameRules { AddOn = true, Before = "X " });
            File.Delete(Path.Combine(d, "a.txt"));
            var o2 = RenameRun(rows2);
            Check(o2.Changed.Count == 1 && Names(d) == "b.txt", "a vanished file didn't stop the run: " + Names(d));
        }

        static void RenameLocked(string work)
        {
            var d = Dir(work, "ren5");
            Put(d, "a.txt", "a"); Put(d, "b.txt", "b");
            var rows = RenamePlan(d, new RenameRules { AddOn = true, Before = "X " });
            RenameOutcome o;
            using (new FileStream(Path.Combine(d, "a.txt"), FileMode.Open, FileAccess.Read, FileShare.None))
                o = RenameRun(rows);
            Check(o.Done.Count == 1 && o.Skipped.Count == 1 && o.MissingDrive == null, $"done {o.Done.Count}, skipped {o.Skipped.Count}");
            Check(o.Skipped[0].row.OldName == "a.txt" && File.Exists(Path.Combine(d, "a.txt")), "the open file was renamed");
            var again = RenameRun(o.Skipped.Select(s => s.row).ToList());
            Check(again.Done.Count == 1, "try again didn't rename it");
            Check(Names(d) == "X a.txt,X b.txt", "names: " + Names(d));
        }

        static void RenameSubfolders(string work)
        {
            var d = Dir(work, "ren6");
            Put(d, "top.txt", "t"); Put(d, @"sub\deep.txt", "d"); Put(d, @".git\config.txt", "g"); Put(d, @"sub\.secret.txt", "s");
            var flat = RenamePlan(d, new RenameRules { AddOn = true, Before = "X " }, false);
            Check(flat.Count == 1, "loose files only: " + flat.Count);
            var deep = RenamePlan(d, new RenameRules { AddOn = true, Before = "X " }, true);
            Check(deep.Count == 2 && deep.All(r => !r.Dir.Contains(".git")), "subfolders: " + deep.Count);
            RenameRun(deep);
            Check(File.Exists(Path.Combine(d, @"sub\X deep.txt")) && File.Exists(Path.Combine(d, "X top.txt")), "nested file wasn't renamed in place");
            Check(File.Exists(Path.Combine(d, @".git\config.txt")) && File.Exists(Path.Combine(d, @"sub\.secret.txt")), "a hidden thing was renamed");
            Check(Directory.GetFiles(d, ".tidy-app-rename-*").Length == 1, "the log is in the chosen folder");
            Check(RunLog.Undo(RunLog.Latest(d, RunLog.RenamePrefix)).Back == 2 && File.Exists(Path.Combine(d, @"sub\deep.txt")), "undo didn't reach the subfolder");
        }

        static void RenameLimits()
        {
            RenameRow Row(string name, string dir = @"C:\Pictures") => new RenameRow { File = new FileItem(Path.Combine(dir, name), 1, DateTime.Now), Root = dir, Dir = dir };
            var rows = new List<RenameRow> { Row("report.pdf"), Row("x.pdf"), Row("IMG_1.jpg"), Row(new string('a', 250) + ".txt") };
            RenamePlanner.Plan(rows, new RenameRules { ReplaceOn = true, Find = "report", With = "CON" });
            Check(rows[0].State == RowState.Skipped && rows[0].Why == "Reserved Windows name", "reserved name: " + rows[0].State);
            RenamePlanner.Plan(rows, new RenameRules { ReplaceOn = true, Find = "IMG_", With = "Day: 1/2 " });
            Check(rows[2].Fixed && rows[2].NewName == "Day- 1-2 1.jpg", "bad characters: " + rows[2].NewName);
            RenamePlanner.Plan(rows, new RenameRules { RemoveOn = true, First = 9 });
            Check(rows[1].State == RowState.Skipped && rows[1].Why == "Empty name", "empty name");
            RenamePlanner.Plan(rows, new RenameRules { AddOn = true, After = "bbbbbbbb" });
            Check(rows[3].Why == "Name too long", "long name: " + rows[3].Why);
            var deep = new List<RenameRow> { Row("a.txt", @"C:\" + new string('d', 250)) };
            RenamePlanner.Plan(deep, new RenameRules { AddOn = true, After = "bbb" });
            Check(deep[0].Why != null && deep[0].Why.StartsWith("Full path"), "long path: " + deep[0].Why);
            var nums = new List<RenameRow> { Row("a.jpg"), Row("b.jpg") };
            RenamePlanner.Plan(nums, new RenameRules { NumberOn = true, Start = -5, Digits = 99 });
            Check(nums[0].NewName == "a 000000.jpg", "number limits: " + nums[0].NewName);
        }

        static void SpaceCheck(string work)
        {
            var d = Dir(work, "space");
            Put(d, "a.txt", "a");
            var plan = Planner.PlanSort(d);
            Check(Planner.SpaceShortfall(plan.Moves) == null, "same-drive moves need no space");
            Check(FileOps.FreeSpace(d) > 0, "free space couldn't be read");
            string here = Path.GetPathRoot(work);
            var other = DriveInfo.GetDrives().FirstOrDefault(dr => dr.IsReady && dr.DriveType == DriveType.Fixed &&
                !string.Equals(dr.RootDirectory.FullName, here, StringComparison.OrdinalIgnoreCase));
            if (other == null) { Report.AppendLine("      (no second drive on this machine; skipped)"); return; }
            var huge = new FileItem(Path.Combine(d, "a.txt"), long.MaxValue / 4, DateTime.Now);
            var big = new List<PlannedMove> { new PlannedMove(huge, Path.Combine(other.RootDirectory.FullName, "TidyNoRoom", "a.txt"), "Others", null) };
            var sf = Planner.SpaceShortfall(big);
            Check(sf != null && sf.Needed > sf.Free && sf.Where.Length == 2, "an impossible move wasn't caught");
            var small = new List<PlannedMove> { new PlannedMove(new FileItem(Path.Combine(d, "a.txt"), 10, DateTime.Now), Path.Combine(other.RootDirectory.FullName, "TidyNoRoom", "a.txt"), "Others", null) };
            Check(Planner.SpaceShortfall(small) == null, "a tiny move was refused");
        }

        static void DropInnerTest()
        {
            var kept = Planner.DropInner(new[] { @"C:\a", @"C:\a\b", @"C:\c", @"C:\ab" }, out var left);
            Check(kept.SequenceEqual(new[] { @"C:\a", @"C:\c", @"C:\ab" }) && left.SequenceEqual(new[] { @"C:\a\b" }), "kept: " + string.Join(", ", kept));
        }

        static void MissingRootsTest(string work)
        {
            string gone = FreeLetter();
            if (gone == null) { Report.AppendLine("      (no free drive letter; skipped)"); return; }
            var d = Dir(work, "roots");
            var log = new RunLog(d);
            log.Moved(Path.Combine(d, "x.txt"), gone + @"\Y\x.txt");
            log.Close();
            var missing = RunLog.MissingRoots(log.Path);
            Check(missing.Count == 1 && missing[0] == gone, "missing: " + string.Join(",", missing));
        }

        static void UndoClash(string work)
        {
            var d = Dir(work, "undoclash");
            Put(d, "a.txt", "first");
            var plan = Planner.PlanSort(d);
            Planner.Perform(plan.Moves, d);
            Put(d, "a.txt", "newcomer");
            var r = RunLog.Undo(RunLog.Latest(d));
            Check(r.Renamed == 1, "renamed count");
            Check(File.ReadAllText(Path.Combine(d, "a.txt")) == "newcomer", "the newcomer was replaced");
            Check(File.ReadAllText(Path.Combine(d, "a (1).txt")) == "first", "the original came back as a (1).txt");
        }

        static void Refusals()
        {
            var places = Safety.Places.Current();
            string home = places.Home;
            foreach (var bad in new[] { places.SystemDrive, places.Windows, Path.Combine(places.Windows, "System32"), home, Path.GetDirectoryName(home),
                                        Path.Combine(home, "AppData"), Path.Combine(home, @"AppData\Local\Temp"),
                                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Common Files"),
                                        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                        Path.Combine(places.SystemDrive, "$Recycle.Bin") })
                Check(Safety.RefusalReason(bad, places) != null, "should refuse " + bad);
            foreach (var ok in new[] { Path.Combine(home, "Downloads"), Path.Combine(home, "Desktop"), Path.Combine(home, @"Documents\Photos"), @"E:\", @"E:\Camera" })
                Check(Safety.RefusalReason(ok, places) == null, "should allow " + ok + ": " + Safety.RefusalReason(ok, places));
            var fake = new Safety.Places { Home = @"C:\Users\pat", Windows = @"C:\Windows", SystemDrive = @"C:\", OneDrives = { @"C:\Users\pat\OneDrive" } };
            Check(Safety.RefusalReason(@"C:\Users\pat\OneDrive", fake) != null, "whole OneDrive refused");
            Check(Safety.RefusalReason(@"C:\Users\pat\OneDrive\Desktop", fake) == null, "folder inside OneDrive allowed");
            Check(Safety.RefusalReason(@"C:\Users\other\AppData\Roaming", fake) != null, "another user's AppData refused");
            Check(Safety.RefusalReason(@"C:\Users\other", fake) != null, "another user's whole folder refused");
        }

        static void JsonRoundTrip()
        {
            string tricky = "C:\\Users\\pat\\Down\"loads\\naïve 日本 \t file.txt";
            var row = Json.ParseFlatObject("{" + Json.Quote("from") + ":" + Json.Quote(tricky) + "," + Json.Quote("to") + ":" + Json.Quote("x") + "}");
            Check(row != null && row["from"] == tricky && row["to"] == "x", "round trip");
            var mac = Json.ParseFlatObject("{\"from\":\"/Users/pat/a.jpg\",\"to\":\"/Users/pat/Images/a.jpg\"}");
            Check(mac != null && mac["to"] == "/Users/pat/Images/a.jpg", "reads the Mac app's log format");
        }

        static void HiddenSkipped(string work)
        {
            var d = Dir(work, "hidden");
            Put(d, "desktop.ini", "x");
            Put(d, "secret.txt", "x");
            File.SetAttributes(Path.Combine(d, "secret.txt"), FileAttributes.Hidden);
            Put(d, ".dotfile", "x");
            Put(d, "~$lock.docx", "x");
            Put(d, "visible.txt", "x");
            var plan = Planner.PlanSort(d);
            Check(plan.Moves.Count == 1 && plan.Moves[0].File.Name == "visible.txt", "only visible.txt is sorted, got " + string.Join(", ", plan.Moves.Select(m => m.File.Name)));
        }

        // ---------- In-app updates ----------

        static void UpdateVersions()
        {
            Check(Updater.TryParseVersion("v1.5.0", out var a) && a == new Version(1, 5, 0), "v1.5.0");
            Check(Updater.TryParseVersion("1.10.2", out var b) && b > a, "1.10.2 is newer than 1.5.0");
            Check(Updater.TryParseVersion("v2.0", out var c) && c == new Version(2, 0, 0), "v2.0");
            Check(!Updater.TryParseVersion("latest", out _) && !Updater.TryParseVersion("", out _) && !Updater.TryParseVersion("1.2.3.4", out _) && !Updater.TryParseVersion("v1.x", out _), "junk refused");
            Check(Updater.Current.Major >= 1, "the running version is known: " + Updater.Current);
        }

        const string Digest = "0000000000000000000000000000000000000000000000000000000000000000";

        internal static string ReleaseJson(string tag, string url, long size, string sha = null, bool draft = false, bool pre = false, string asset = "Tidy.exe")
        {
            return "{\"tag_name\":\"" + tag + "\",\"html_url\":\"https://github.com/offclmmt29/Tidy/releases/tag/" + tag + "\",\"draft\":" + (draft ? "true" : "false") + ",\"prerelease\":" + (pre ? "true" : "false") +
                   ",\"assets\":[{\"name\":\"" + asset + "\",\"size\":" + size + ",\"browser_download_url\":\"" + url + "\"" + (sha != null ? ",\"digest\":\"sha256:" + sha + "\"" : "") + "}]}";
        }

        static void UpdateFindLatest()
        {
            string json = "[" + string.Join(",",
                ReleaseJson("v1.3.0", "https://github.com/x/1.3", 10),
                ReleaseJson("v1.6.0", "https://github.com/x/1.6", 20, Digest),
                ReleaseJson("v1.9.0", "https://github.com/x/mac", 30, null, asset: "Tidy.dmg"),
                ReleaseJson("v2.0.0", "https://github.com/x/draft", 40, null, draft: true),
                ReleaseJson("v2.1.0", "https://github.com/x/pre", 50, null, pre: true),
                ReleaseJson("v1.5.0", "https://github.com/x/1.5", 60)) + "]";
            var r = Updater.FindLatest(json);
            Check(r != null && r.Version == new Version(1, 6, 0) && r.Size == 20 && r.Sha256 == Digest && r.DownloadUrl.EndsWith("1.6"), "picked " + (r == null ? "nothing" : r.Tag));
            Check(Updater.FindLatest("[]") == null, "no releases gives null");
            bool threw = false;
            try { Updater.FindLatest("not json"); } catch (UpdateException) { threw = true; }
            Check(threw, "bad JSON gives a plain error");
        }

        /// <summary>A tiny web server on this PC that stands in for GitHub in the tests.</summary>
        internal sealed class FakeGitHub : IDisposable
        {
            static readonly Random PortPicker = new Random();
            readonly System.Net.HttpListener listener;
            public readonly string Base;
            public Func<string, Tuple<int, byte[]>> Handler;
            public FakeGitHub()
            {
                // A port can already be taken by something else on the PC, so try a few until one starts.
                System.Net.HttpListener started = null;
                string baseUrl = null;
                for (int attempt = 0; started == null; attempt++)
                {
                    int port;
                    lock (PortPicker) port = 49200 + PortPicker.Next(0, 5000);
                    baseUrl = "http://localhost:" + port + "/";
                    var l = new System.Net.HttpListener();
                    try { l.Prefixes.Add(baseUrl); l.Start(); started = l; }
                    catch (System.Net.HttpListenerException)
                    {
                        try { l.Close(); } catch { }
                        if (attempt >= 20) throw;
                    }
                }
                listener = started;
                Base = baseUrl;
                System.Threading.Tasks.Task.Run(() =>
                {
                    while (listener.IsListening)
                    {
                        System.Net.HttpListenerContext ctx;
                        try { ctx = listener.GetContext(); } catch { return; }
                        try
                        {
                            var r = Handler(ctx.Request.Url.AbsolutePath);
                            ctx.Response.StatusCode = r.Item1;
                            ctx.Response.OutputStream.Write(r.Item2, 0, r.Item2.Length);
                        }
                        catch { }
                        try { ctx.Response.Close(); } catch { }
                    }
                });
            }
            public void Dispose() { try { listener.Stop(); listener.Close(); } catch { } }
        }

        internal static byte[] Utf8(string s) => Encoding.UTF8.GetBytes(s);

        static void UpdateCheckOnline()
        {
            string oldApi = Updater.ApiUrl;
            try
            {
                using (var gh = new FakeGitHub())
                {
                    Updater.ApiUrl = gh.Base + "releases";
                    gh.Handler = path => Tuple.Create(200, Utf8("[" + ReleaseJson("v9.9.9", gh.Base + "dl/Tidy.exe", 5) + "]"));
                    var r = Updater.CheckOnline();
                    Check(r != null && r.Version == new Version(9, 9, 9), "found 9.9.9");
                    gh.Handler = path => Tuple.Create(500, Utf8("oops"));
                    string msg = null;
                    try { Updater.CheckOnline(); } catch (UpdateException e) { msg = e.Message; }
                    Check(msg != null && msg.Contains("500"), "server error gives a plain message: " + msg);
                    gh.Handler = path => Tuple.Create(403, Utf8("rate limited"));
                    msg = null;
                    try { Updater.CheckOnline(); } catch (UpdateException e) { msg = e.Message; }
                    Check(msg != null && msg.Contains("limiting"), "rate limit gives a plain message: " + msg);
                }
                Updater.ApiUrl = "http://localhost:1/releases"; // nothing there
                string offline = null;
                try { Updater.CheckOnline(); } catch (UpdateException e) { offline = e.Message; }
                Check(offline != null && offline.Contains("Couldn't reach"), "no connection gives a plain message: " + offline);
            }
            finally { Updater.ApiUrl = oldApi; }
        }

        static string Sha(string path)
        {
            using (var sha = SHA256.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        static void UpdateDownload(string work)
        {
            string real = Updater.CurrentExe; // the real Tidy.exe: a genuine Windows program with the right version inside
            string plainText = Path.Combine(work, "notanexe.exe");
            File.WriteAllText(plainText, "this is not a program");
            string oldPrefix = Updater.TrustedPrefix;
            try
            {
                using (var gh = new FakeGitHub())
                {
                    Updater.TrustedPrefix = gh.Base;
                    gh.Handler = path => Tuple.Create(200, path.EndsWith("text.exe") ? File.ReadAllBytes(plainText) : File.ReadAllBytes(real));
                    long size = new FileInfo(real).Length;
                    string folder = Path.Combine(work, "dl");
                    ReleaseInfo Make(string file, Version v = null, long? sz = null, string sha = null) => new ReleaseInfo
                    { Tag = "v" + (v ?? Updater.Current), Version = v ?? Updater.Current, DownloadUrl = gh.Base + "dl/" + file, Size = sz ?? size, Sha256 = sha };

                    double last = 0;
                    string good = Updater.Download(Make("Tidy.exe", sha: Sha(real)), folder, p => last = p);
                    Check(File.Exists(good) && new FileInfo(good).Length == size && last >= 0.99, "good download kept, progress reached " + last);

                    void Refused(ReleaseInfo r, string contains)
                    {
                        string msg = null;
                        try { Updater.Download(r, folder, null); } catch (UpdateException e) { msg = e.Message; }
                        Check(msg != null && msg.Contains(contains), "expected '" + contains + "' but got: " + (msg ?? "no error"));
                        Check(!File.Exists(Path.Combine(folder, "Tidy-" + r.Tag + ".exe")), "a refused download must be deleted");
                    }
                    File.Delete(good);
                    Refused(Make("Tidy.exe", sz: size + 5), "wrong size");
                    Refused(Make("Tidy.exe", sha: Digest), "checksum");
                    Refused(Make("Tidy.exe", v: new Version(Updater.Current.Major + 1, 0, 0)), "not " + new Version(Updater.Current.Major + 1, 0, 0));
                    Refused(Make("text.exe", sz: new FileInfo(plainText).Length), "isn't a Windows program");
                    var evil = Make("Tidy.exe"); evil.DownloadUrl = "http://evil.example/Tidy.exe";
                    string m2 = null;
                    try { Updater.Download(evil, folder, null); } catch (UpdateException e) { m2 = e.Message; }
                    Check(m2 != null && m2.Contains("isn't from the Tidy releases"), "a foreign address is refused: " + m2);
                    gh.Handler = path => Tuple.Create(404, Utf8("gone"));
                    string m3 = null;
                    try { Updater.Download(Make("Tidy.exe"), folder, null); } catch (UpdateException e) { m3 = e.Message; }
                    Check(m3 != null && m3.Contains("404"), "a missing file gives a plain message: " + m3);
                }
            }
            finally { Updater.TrustedPrefix = oldPrefix; }
        }

        static void UpdateSwap(string work)
        {
            string real = Updater.CurrentExe;
            string app = Path.Combine(work, "installed");
            Directory.CreateDirectory(app);
            string exe = Path.Combine(app, "Tidy.exe");
            File.Copy(real, exe, true);
            string newer = Path.Combine(work, "Tidy-new.exe");
            File.Copy(real, newer, true);
            using (var f = new FileStream(newer, FileMode.Append)) f.Write(new byte[] { 1, 2, 3, 4 }, 0, 4); // trailing bytes so we can tell new from old
            long oldLen = new FileInfo(exe).Length, newLen = new FileInfo(newer).Length;
            Check(newLen != oldLen, "test files differ");

            // The old version is running while it is replaced, exactly like a real update.
            var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--sleep 20000") { UseShellExecute = false, CreateNoWindow = true });
            try
            {
                System.Threading.Thread.Sleep(1500);
                Check(!child.HasExited, "the old version is running");
                Updater.Swap(newer, exe);
                Check(new FileInfo(exe).Length == newLen, "Tidy.exe is now the new file");
                Check(File.Exists(exe + ".old") && new FileInfo(exe + ".old").Length == oldLen, "the previous version is kept as Tidy.exe.old");
                Check(!File.Exists(exe + ".new"), "no staging file is left");
                Check(!child.HasExited, "the running copy was not disturbed");
            }
            finally
            {
                try { child.Kill(); child.WaitForExit(5000); } catch { }
            }
            Updater.CleanupOld(exe);
            Check(!File.Exists(exe + ".old"), "the .old file is removed once nothing is using it");

            // A swap that cannot finish must leave the app exactly as it was.
            long before = new FileInfo(exe).Length;
            bool threw = false;
            try { Updater.Swap(Path.Combine(work, "missing.exe"), exe); } catch (UpdateException) { threw = true; }
            Check(threw && new FileInfo(exe).Length == before && !File.Exists(exe + ".old"), "a missing download changes nothing");

            threw = false;
            try { Updater.Swap(newer, Path.Combine(work, "no-such-folder", "Tidy.exe")); } catch (UpdateException) { threw = true; }
            Check(threw, "a folder that can't be written to gives a plain error");

            // The target is locked so it cannot be renamed: the staged copy is removed and nothing changes.
            using (var lockStream = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                threw = false;
                try { Updater.Swap(newer, exe); } catch (UpdateException) { threw = true; }
                Check(threw, "a target that can't be renamed gives a plain error");
            }
            Check(!File.Exists(exe + ".new") && !File.Exists(exe + ".old") && new FileInfo(exe).Length == before, "after the failed swap nothing is left over and the app is unchanged");
        }
    }
}
