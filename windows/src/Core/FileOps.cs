using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace Tidy.Core
{
    public sealed class MoveException : Exception
    {
        public MoveException(string message) : base(message) { }

        public static MoveException SourceMissing() => new MoveException("The file isn't there any more.");
        public static MoveException OtherDisk() => new MoveException("It would have to go to a different drive, so it was left where it was.");
    }

    /// <summary>
    /// The only ways Tidy changes anything on disk. There is no delete here, and a move can never
    /// replace a file that's already there.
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
