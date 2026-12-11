using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Tidy.Core
{
    /// <summary>Rules that keep Tidy away from places it must never touch.</summary>
    public static class Safety
    {
        /// <summary>Windows' own files and anything Tidy writes.</summary>
        public static bool IsSkippedName(string name) =>
            name.StartsWith(".", StringComparison.Ordinal)
            || name.StartsWith(RunLog.Prefix, StringComparison.Ordinal)
            || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ehthumbs.db", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("~$", StringComparison.Ordinal);

        public sealed class Places
        {
            public string Home;
            public string Windows;
            public string SystemDrive;
            public List<string> ProgramFolders = new List<string>();
            public List<string> OneDrives = new List<string>();

            public static Places Current()
            {
                var p = new Places
                {
                    Home = Env(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)),
                    Windows = Env(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\Windows",
                };
                p.SystemDrive = Env(Path.GetPathRoot(p.Windows)) ?? @"C:\";
                foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.CommonApplicationData })
                {
                    var v = Env(Environment.GetFolderPath(f));
                    if (v != null) p.ProgramFolders.Add(v);
                }
                foreach (var v in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)", "ProgramData" }
                    .Select(n => Env(Environment.GetEnvironmentVariable(n))).Where(v => v != null)) p.ProgramFolders.Add(v);
                foreach (var v in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" }
                    .Select(n => Env(Environment.GetEnvironmentVariable(n))).Where(v => v != null)) p.OneDrives.Add(v);
                return p;
            }

            static string Env(string v)
            {
                if (string.IsNullOrWhiteSpace(v)) return null;
                try { return Normalized(v); } catch { return null; }
            }
        }

        /// <summary>Why Tidy refuses this folder, or null when it's fine to work in.</summary>
        public static string RefusalReason(string folder, Places places = null)
        {
            places = places ?? Places.Current();
            string path;
            try { path = Normalized(folder); } catch { return "That doesn't look like a folder path."; }
            bool Same(string a, string b) => b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
            bool Under(string a, string b) => b != null && (Same(a, b) || FileOps.IsInside(a, b));

            string usersFolder = places.Home != null ? Path.GetDirectoryName(places.Home) : null;
            string root = Path.GetPathRoot(path) ?? "";

            if (Same(path, places.SystemDrive) || Same(path, places.Home) || Same(path, usersFolder)
                || (usersFolder != null && Same(Path.GetDirectoryName(path), usersFolder)))
                return "For safety Tidy won't work on a whole user folder or the whole of the Windows drive. Pick a folder inside it, such as Downloads or Desktop.";

            if (Under(path, places.Windows) || places.ProgramFolders.Any(p => Under(path, p)))
                return "For safety Tidy won't touch Windows or Program Files.";

            var parts = path.Substring(root.Length).Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length > 0)
            {
                string top = parts[0];
                if (top.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase) || top.Equals("System Volume Information", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("Recovery", StringComparison.OrdinalIgnoreCase) || top.Equals("$WinREAgent", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("$SysReset", StringComparison.OrdinalIgnoreCase) || top.Equals("Config.Msi", StringComparison.OrdinalIgnoreCase)
                    || top.Equals("Windows.old", StringComparison.OrdinalIgnoreCase)
                    || (Same(root, places.SystemDrive) && (top.Equals("PerfLogs", StringComparison.OrdinalIgnoreCase) || top.Equals("Boot", StringComparison.OrdinalIgnoreCase))))
                    return "For safety Tidy won't touch Windows or Program Files.";
            }

            // AppData in any user folder, where apps keep their data
            if (usersFolder != null && FileOps.IsInside(path, usersFolder))
            {
                var rest = path.Substring(FileOps.Trim(usersFolder).TrimEnd('\\').Length + 1).Split('\\');
                if (rest.Length >= 2 && rest[1].Equals("AppData", StringComparison.OrdinalIgnoreCase))
                    return "For safety Tidy won't touch the AppData folder, where your apps keep their data.";
            }
            if (places.Home != null && Under(path, Path.Combine(places.Home, "AppData")))
                return "For safety Tidy won't touch the AppData folder, where your apps keep their data.";

            if (places.OneDrives.Any(o => Same(path, o)))
                return "For safety Tidy won't sort the whole of OneDrive. Pick a folder inside it.";

            return null;
        }

        /// <summary>Full path with no trailing backslash (a drive root keeps its backslash: "E:\").</summary>
        public static string Normalized(string folder)
        {
            string p = folder.Trim().Trim('"', '\'');
            p = Environment.ExpandEnvironmentVariables(p);
            if (p.StartsWith("~"))
            {
                string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                p = home + p.Substring(1);
            }
            p = p.Replace('/', '\\');
            if (p.Length == 2 && p[1] == ':') p += "\\";
            return FileOps.Trim(Path.GetFullPath(p));
        }
    }
}
