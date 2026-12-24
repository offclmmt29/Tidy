using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Tidy.Core
{
    public sealed class MoveException : Exception
    {
        /// <summary>True when the move failed only because the target is on a different drive.</summary>
        public bool IsOtherDisk { get; }

        public MoveException(string message, bool otherDisk = false) : base(message) { IsOtherDisk = otherDisk; }

        public static MoveException SourceMissing() => new MoveException("The file isn't there any more.");
        public static MoveException OtherDisk() => new MoveException("It would have to go to a different drive, so it was left where it was.", true);
    }

    /// <summary>
    /// The only ways Tidy changes anything on disk. A move can never replace a file that's already
    /// there. The one delete is the original of a file that was copied to another drive and checked
    /// byte for byte first (see MoveOrCopy); it is never used any other way.
    /// </summary>
    public static class FileOps
    {
        public static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

        /// <summary>True if anything at all (file, folder, link) has this path.</summary>
        public static bool Exists(string path) =>
            Native.GetFileAttributesW(path) != Native.INVALID_FILE_ATTRIBUTES;

        public static bool IsFolder(string path)
        {
            uint a = Native.GetFileAttributesW(path);
            return a != Native.INVALID_FILE_ATTRIBUTES && (a & (uint)FileAttributes.Directory) != 0;
        }

        /// <summary>
        /// dest, or "name (1).ext", "name (2).ext"... if that name is used on disk or already planned
        /// in taken. Names are compared ignoring case, as Windows drives do.
        /// </summary>
        public static string FreeName(string dest, HashSet<string> taken)
        {
            string dir = Path.GetDirectoryName(dest);
            string name = Path.GetFileName(dest);
            int dot = name.LastIndexOf('.');
            string stem = dot > 0 ? name.Substring(0, dot) : name;
            string ext = dot > 0 ? name.Substring(dot) : "";
            string candidate = dest;
            int n = 1;
            while (taken.Contains(candidate.ToLowerInvariant()) || Exists(candidate))
            {
                candidate = Path.Combine(dir, $"{stem} ({n}){ext}");
                n++;
            }
            taken.Add(candidate.ToLowerInvariant());
            return candidate;
        }

        public static string FreeName(string dest) => FreeName(dest, new HashSet<string>());

        /// <summary>
        /// Move one file by renaming it. Never replaces anything: if the name is taken the file gets
        /// " (1)" and so on. Never copies-then-deletes: a move to another drive fails and the file
        /// stays where it was. Returns where the file ended up.
        /// </summary>
        public static string MoveNoReplace(string src, string dest)
        {
            if (!Exists(src)) throw MoveException.SourceMissing();
            for (int i = 0; i < 1000; i++)
            {
                string target = FreeName(dest);
                // Flags 0: no MOVEFILE_REPLACE_EXISTING and no MOVEFILE_COPY_ALLOWED, so Windows
                // itself refuses if something appeared at target, or if target is on another drive.
                if (Native.MoveFileExW(src, target, 0)) return target;
                int err = Marshal.GetLastWin32Error();
                if (err == Native.ERROR_ALREADY_EXISTS || err == Native.ERROR_FILE_EXISTS) continue; // taken just now
                if (err == Native.ERROR_NOT_SAME_DEVICE) throw MoveException.OtherDisk();
                if ((err == Native.ERROR_FILE_NOT_FOUND || err == Native.ERROR_PATH_NOT_FOUND) && !Exists(src))
                    throw MoveException.SourceMissing();
                if (err == Native.ERROR_ACCESS_DENIED)
                    throw new MoveException("Windows didn't allow it. The file may be open in another app, or read-only.");
                throw new MoveException(Native.Win32Message(err));
            }
            throw new MoveException("Couldn't find a free name for it.");
        }

        /// <summary>
        /// Move a whole folder (with everything in it) by renaming it. Never replaces anything: if the name
        /// is taken the folder becomes "name (n)", counting from firstNumber. Never copies: it only works
        /// within one drive. Windows itself refuses if anything inside is open in another app.
        /// </summary>
        public static string MoveFolderNoReplace(string src, string dest, int firstNumber)
        {
            if (!IsFolder(src)) throw MoveException.SourceMissing();
            string candidate = dest;
            int n = firstNumber;
            for (int i = 0; i < 1000; i++)
            {
                if (!Exists(candidate))
                {
                    if (Native.MoveFileExW(src, candidate, 0)) return candidate;
                    int err = Marshal.GetLastWin32Error();
                    if (err != Native.ERROR_ALREADY_EXISTS && err != Native.ERROR_FILE_EXISTS)
                    {
                        if (err == Native.ERROR_NOT_SAME_DEVICE) throw MoveException.OtherDisk();
                        if ((err == Native.ERROR_FILE_NOT_FOUND || err == Native.ERROR_PATH_NOT_FOUND) && !Exists(src)) throw MoveException.SourceMissing();
                        if (err == Native.ERROR_ACCESS_DENIED || err == 32)
                            throw new MoveException("Windows didn't allow it. A file inside may be open in another app.");
                        throw new MoveException(Native.Win32Message(err));
                    }
                }
                candidate = $"{dest} ({n})";
                n++;
            }
            throw new MoveException("Couldn't find a free name for it.");
        }

        /// <summary>
        /// Like MoveNoReplace, but when the target is on another drive and allowCopy is true, copies the
        /// file there, checks the copy is identical byte for byte, and only then removes the original.
        /// If anything goes wrong the original stays and the half-made copy is removed.
        /// </summary>
        public static string MoveOrCopy(string src, string dest, bool allowCopy)
        {
            try { return MoveNoReplace(src, dest); }
            catch (MoveException e) when (e.IsOtherDisk && allowCopy) { }
            return CopyVerifyRemove(src, dest);
        }

        static string CopyVerifyRemove(string src, string dest)
        {
            if (!Exists(src)) throw MoveException.SourceMissing();
            if (IsCloudOnly(src)) throw new MoveException("It's only in the cloud (not downloaded to this PC yet), so it was skipped.");
            for (int i = 0; i < 1000; i++)
            {
                string target = FreeName(dest);
                // The copy is written under a temporary name and only given its real name once it has been
                // checked, so a copy cut short (drive unplugged, Tidy closed) never looks like a real file.
                string temp = target + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tidypart";
                FileStream output;
                try { output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
                catch (UnauthorizedAccessException) { throw new MoveException("Windows didn't allow Tidy to write there."); }
                catch (IOException) when (Exists(temp)) { continue; }
                bool good = false, placed = false;
                try
                {
                    using (output)
                    using (var input = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read))
                        input.CopyTo(output, 1 << 20);
                    if (!SameBytes(src, temp)) throw new MoveException("The copy didn't match the original, so the original was kept.");
                    try { File.SetLastWriteTimeUtc(temp, File.GetLastWriteTimeUtc(src)); } catch { }
                    if (!Native.MoveFileExW(temp, target, 0))
                    {
                        int err = Marshal.GetLastWin32Error();
                        if (err == Native.ERROR_ALREADY_EXISTS || err == Native.ERROR_FILE_EXISTS) continue; // taken just now
                        throw new MoveException(Native.Win32Message(err));
                    }
                    placed = true;
                    try
                    {
                        File.SetAttributes(src, File.GetAttributes(src) & ~FileAttributes.ReadOnly);
                        File.Delete(src);
                    }
                    catch (Exception)
                    {
                        throw new MoveException("The file was copied but the original couldn't be removed (it may be open in another app), so nothing was changed.");
                    }
                    good = true;
                    return target;
                }
                catch (MoveException) { throw; }
                catch (Exception e) { throw new MoveException("Couldn't copy it to the other drive: " + e.Message); }
                finally
                {
                    // only ever removes the copy Tidy itself just made
                    if (!good) { try { File.Delete(placed ? target : temp); } catch { } }
                }
            }
            throw new MoveException("Couldn't find a free name for it.");
        }

        /// <summary>True for a file that is only in the cloud (OneDrive and similar), not on this PC.</summary>
        public static bool IsCloudOnly(string path)
        {
            uint a = Native.GetFileAttributesW(path);
            return a != Native.INVALID_FILE_ATTRIBUTES && (a & Native.CLOUD_ONLY) != 0;
        }

        /// <summary>The drive (like "E:") a path is on when that drive isn't there right now, otherwise null.</summary>
        public static string MissingRoot(string path)
        {
            try
            {
                string root = Path.GetPathRoot(path);
                if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\")) return null;
                return Directory.Exists(root) ? null : root.TrimEnd('\\');
            }
            catch { return null; }
        }

        /// <summary>The nearest folder at or above path that exists (a destination folder may not be made yet).</summary>
        public static string ExistingAncestor(string path)
        {
            string p = path;
            while (!string.IsNullOrEmpty(p) && !IsFolder(p))
            {
                string parent = Path.GetDirectoryName(p);
                if (parent == null || parent == p) return null;
                p = parent;
            }
            return string.IsNullOrEmpty(p) ? null : p;
        }

        /// <summary>Free bytes on the drive that holds path (or its nearest existing folder). -1 if unknown.</summary>
        public static long FreeSpace(string path)
        {
            string dir = ExistingAncestor(path);
            if (dir == null) return -1;
            return Native.GetDiskFreeSpaceExW(dir, out ulong free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : -1;
        }

        static bool SameBytes(string a, string b)
        {
            using (var x = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var y = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (x.Length != y.Length) return false;
                var bx = new byte[1 << 20];
                var by = new byte[1 << 20];
                while (true)
                {
                    int n = ReadBlock(x, bx), m = ReadBlock(y, by);
                    if (n != m) return false;
                    if (n == 0) return true;
                    for (int i = 0; i < n; i++) if (bx[i] != by[i]) return false;
                }
            }
        }

        static int ReadBlock(Stream s, byte[] buffer)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int r = s.Read(buffer, total, buffer.Length - total);
                if (r == 0) break;
                total += r;
            }
            return total;
        }

        /// <summary>
        /// Create the folders needed for target under root, one at a time, telling made about each
        /// folder Tidy creates so undo can tidy them away again if they end up empty.
        /// </summary>
        public static void MakeFolders(string target, string root, Action<string> made)
        {
            string rootPath = Trim(Path.GetFullPath(root));
            string dirPath = Trim(Path.GetFullPath(Path.GetDirectoryName(target)));
            if (!(PathComparer.Equals(dirPath, rootPath) || IsInside(dirPath, rootPath)))
            {
                Directory.CreateDirectory(dirPath);
                return;
            }
            string current = rootPath;
            string rest = dirPath.Substring(rootPath.Length);
            foreach (var part in rest.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                uint a = Native.GetFileAttributesW(current);
                if (a != Native.INVALID_FILE_ATTRIBUTES)
                {
                    if ((a & (uint)FileAttributes.Directory) == 0)
                        throw new MoveException($"There's a file called {part} where Tidy needs a folder.");
                    continue;
                }
                Directory.CreateDirectory(current);
                made(current);
            }
        }

        /// <summary>
        /// Remove a folder only if it is completely empty. Windows itself refuses to remove a folder
        /// with anything in it, so this can never remove a file.
        /// </summary>
        public static void RemoveIfEmpty(string folder) => Native.RemoveDirectoryW(folder);

        /// <summary>Full path without a trailing backslash (except for a drive root such as C:\).</summary>
        public static string Trim(string p)
        {
            while (p.Length > 3 && (p.EndsWith("\\") || p.EndsWith("/"))) p = p.Substring(0, p.Length - 1);
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return p;
        }

        /// <summary>True when child is inside parent (not equal to it).</summary>
        public static bool IsInside(string child, string parent)
        {
            string p = Trim(parent);
            if (!p.EndsWith("\\")) p += "\\";
            return child.StartsWith(p, StringComparison.OrdinalIgnoreCase) && child.Length > p.Length;
        }

        /// <summary>Path of child relative to parent, or just the file name if it isn't inside.</summary>
        public static string Relative(string child, string parent)
        {
            string p = Trim(parent);
            if (!p.EndsWith("\\")) p += "\\";
            return child.StartsWith(p, StringComparison.OrdinalIgnoreCase) ? child.Substring(p.Length) : Path.GetFileName(child);
        }

        /// <summary>The last part of a path, or the drive (like "E:") for a drive root.</summary>
        public static string NameOf(string path)
        {
            string t = Trim(path);
            string n = Path.GetFileName(t);
            if (string.IsNullOrEmpty(n)) return t.TrimEnd('\\');
            return n;
        }
    }
}
