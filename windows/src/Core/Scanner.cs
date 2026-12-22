using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Tidy.Core
{
    /// <summary>One file Tidy looked at.</summary>
    public sealed class FileItem
    {
        public string Path { get; }
        public long Size { get; }
        public DateTime Modified { get; }
        /// <summary>Which of the chosen folders it was found in (Check Duplicates), 0 otherwise.</summary>
        public int Root { get; }
        /// <summary>Path inside that folder, such as "Trip\IMG_1.jpg".</summary>
        public string RelativePath { get; }

        public string Name => System.IO.Path.GetFileName(Path);

        public FileItem(string path, long size, DateTime modified, int root = 0, string relativePath = "")
        {
            Path = path;
            Size = size;
            Modified = modified;
            Root = root;
            RelativePath = string.IsNullOrEmpty(relativePath) ? System.IO.Path.GetFileName(path) : relativePath;
        }
    }

    public static class Scanner
    {
        const FileAttributes Unwanted = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint;

        /// <summary>Plain files sitting at the top of folder (not hidden, not links or folders).</summary>
        public static List<FileItem> LooseFiles(string folder, int root = 0)
        {
            var output = new List<FileItem>();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(folder).EnumerateFileSystemInfos().ToList(); }
            catch { return output; }
            foreach (var e in entries)
            {
                if (Safety.IsSkippedName(e.Name)) continue;
                var item = Item(e, root, e.Name);
                if (item != null) output.Add(item);
            }
            output.Sort((a, b) => Native.StrCmpLogicalW(a.Name, b.Name));
            return output;
        }

        /// <summary>
        /// Every plain file in folder and its subfolders, leaving out hidden things, links and
        /// junctions, and the folder skip (Tidy's own Duplicates folder).
        /// </summary>
        public static List<FileItem> AllFiles(string folder, int root = 0, string skip = null,
                                              Action<int> progress = null, Func<bool> cancelled = null,
                                              Func<string, bool> skipTopFolder = null)
        {
            string baseDir = FileOps.Trim(folder);
            var output = new List<FileItem>();
            var stack = new Stack<DirectoryInfo>();
            stack.Push(new DirectoryInfo(baseDir));
            while (stack.Count > 0)
            {
                if (cancelled != null && cancelled()) break;
                var dir = stack.Pop();
                List<FileSystemInfo> entries;
                try { entries = dir.EnumerateFileSystemInfos().ToList(); }
                catch { continue; }
                foreach (var e in entries)
                {
                    if (Safety.IsSkippedName(e.Name)) continue;
                    FileAttributes attrs;
                    try { attrs = e.Attributes; } catch { continue; }
                    if ((attrs & Unwanted) != 0) continue;
                    if ((attrs & FileAttributes.Directory) != 0)
                    {
                        if (skip != null && FileOps.PathComparer.Equals(FileOps.Trim(e.FullName), FileOps.Trim(skip))) continue;
                        // a folder directly inside the chosen one that the caller wants left out (such as Tidy's own type folders)
                        if (skipTopFolder != null && FileOps.PathComparer.Equals(FileOps.Trim(dir.FullName), baseDir) && skipTopFolder(e.Name)) continue;
                        stack.Push((DirectoryInfo)e);
                        continue;
                    }
                    var item = Item(e, root, FileOps.Relative(e.FullName, baseDir));
                    if (item != null)
                    {
                        output.Add(item);
                        if (output.Count % 250 == 0) progress?.Invoke(output.Count);
                    }
                }
            }
            return output;
        }

        public static FileItem Item(string path, int root, string relative)
        {
            try { return Item(new FileInfo(path), root, relative); } catch { return null; }
        }

        static FileItem Item(FileSystemInfo e, int root, string relative)
        {
            try
            {
                if (!(e is FileInfo f)) return null;
                f.Refresh();
                if (!f.Exists) return null;
                if ((f.Attributes & (Unwanted | FileAttributes.Directory)) != 0) return null;
                return new FileItem(f.FullName, f.Length, f.LastWriteTime, root, relative);
            }
            catch { return null; }
        }
    }

    /// <summary>Finding files with exactly the same contents.</summary>
    public static class Duplicates
    {
        /// <summary>
        /// Groups of files whose contents are identical. Only files of the same size are read: first a
        /// quick look at the start and end, then the whole file, in pieces, so even very large video
        /// files never have to fit in memory. Files that can't be read are left out.
        /// </summary>
        public static (List<List<FileItem>> groups, int unreadable) Groups(List<FileItem> files,
            Action<int, int> progress = null, Func<bool> cancelled = null)
        {
            var bySize = new Dictionary<long, List<FileItem>>();
            foreach (var f in files.Where(f => f.Size > 0))
            {
                if (!bySize.TryGetValue(f.Size, out var list)) bySize[f.Size] = list = new List<FileItem>();
                list.Add(f);
            }
            var candidates = bySize.Values.Where(v => v.Count > 1).ToList();
            int total = candidates.Sum(c => c.Count);
            int done = 0, unreadable = 0;
            var result = new List<List<FileItem>>();
            foreach (var same in candidates)
            {
                if (cancelled != null && cancelled()) break;
                var byQuick = new Dictionary<string, List<FileItem>>();
                foreach (var f in same)
                {
                    var q = QuickHash(f.Path, f.Size);
                    if (q != null)
                    {
                        if (!byQuick.TryGetValue(q, out var l)) byQuick[q] = l = new List<FileItem>();
                        l.Add(f);
                    }
                    else unreadable++;
                    done++;
                    progress?.Invoke(done, total);
                }
                foreach (var quick in byQuick.Values.Where(v => v.Count > 1))
                {
                    var byFull = new Dictionary<string, List<FileItem>>();
                    foreach (var f in quick)
                    {
                        if (cancelled != null && cancelled()) break;
                        var h = FullHash(f.Path);
                        if (h != null)
                        {
                            if (!byFull.TryGetValue(h, out var l)) byFull[h] = l = new List<FileItem>();
                            l.Add(f);
                        }
                        else unreadable++;
                    }
                    result.AddRange(byFull.Values.Where(v => v.Count > 1));
                }
            }
            return (result, unreadable);
        }

        const int Chunk = 4 * 1024 * 1024;

        static FileStream OpenRead(string path) =>
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, FileOptions.SequentialScan);

        /// <summary>SHA-256 of the first and last 64 KB.</summary>
        static string QuickHash(string path, long size)
        {
            try
            {
                using (var fs = OpenRead(path))
                using (var sha = SHA256.Create())
                {
                    var buf = new byte[65536];
                    int n = ReadFully(fs, buf);
                    sha.TransformBlock(buf, 0, n, null, 0);
                    if (size > 131072)
                    {
                        fs.Seek(size - 65536, SeekOrigin.Begin);
                        n = ReadFully(fs, buf);
                        sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return Hex(sha.Hash);
                }
            }
            catch { return null; }
        }

        /// <summary>SHA-256 of the whole file, read a few MB at a time.</summary>
        static string FullHash(string path)
        {
            try
            {
                using (var fs = OpenRead(path))
                using (var sha = SHA256.Create())
                {
                    var buf = new byte[Chunk];
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0) sha.TransformBlock(buf, 0, n, null, 0);
                    sha.TransformFinalBlock(new byte[0], 0, 0);
                    return Hex(sha.Hash);
                }
            }
            catch { return null; } // a file that can't be read in full is never called a duplicate
        }

        static int ReadFully(Stream s, byte[] buf)
        {
            int total = 0;
            while (total < buf.Length)
            {
                int n = s.Read(buf, total, buf.Length - total);
                if (n <= 0) break;
                total += n;
            }
            return total;
        }

        static string Hex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        /// <summary>The copy to keep by default: the oldest, then the shortest path.</summary>
        public static FileItem DefaultKeeper(List<FileItem> group) =>
            group.OrderBy(f => f.Modified).ThenBy(f => f.Path.Length).ThenBy(f => f.Path, StringComparer.Ordinal).First();
    }
}
