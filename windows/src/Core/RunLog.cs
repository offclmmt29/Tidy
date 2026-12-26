using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Tidy.Core
{
    /// <summary>
    /// A hidden file in the tidied folder that records every move as it happens, so Undo works even
    /// if Tidy is closed or the PC restarts part-way through. One JSON object per line:
    /// {"made": folder} for each folder Tidy created, {"from": old, "to": new} for each move.
    /// (Same format as the Mac app.)
    /// </summary>
    public sealed class RunLog
    {
        public const string Prefix = ".tidy-app-log-";
        public const string UndonePrefix = ".tidy-app-undone-";
        /// <summary>Renames keep their own logs, so "Undo last" on Sort never puts back a rename or the other way round.</summary>
        public const string RenamePrefix = ".tidy-app-rename-";
        public const string RenameUndonePrefix = ".tidy-app-renameundone-";

        public string Path { get; }
        readonly FileStream stream;

        public RunLog(string folder) : this(folder, DateTime.Now) { }

        RunLog(string existing, FileStream append) { Path = existing; stream = append; }

        /// <summary>Open a log that already exists and add to the end of it (the folder moves of a sort go in the sort's own log).</summary>
        public static RunLog Append(string log) =>
            new RunLog(log, new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.Read));

        public RunLog(string folder, DateTime date, string prefix = Prefix)
        {
            string target = FileOps.FreeName(System.IO.Path.Combine(folder, $"{prefix}{date.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture)}.jsonl"));
            for (int i = 0; ; i++)
            {
                try
                {
                    // CreateNew never replaces an existing file
                    stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    break;
                }
                catch (IOException) when (i < 100 && FileOps.Exists(target))
                {
                    target = FileOps.FreeName(target);
                }
            }
            Path = target;
            try { File.SetAttributes(target, File.GetAttributes(target) | FileAttributes.Hidden); } catch { }
        }

        public void Made(string folder) => Write(new[] { ("made", folder) });
        public void Moved(string from, string to) => Write(new[] { ("from", from), ("to", to) });
        /// <summary>A whole folder moved (into Old folders). Undone before the files, because it was written after them.</summary>
        public void MovedFolder(string from, string to) => Write(new[] { ("dfrom", from), ("dto", to) });

        void Write((string key, string value)[] row)
        {
            var sb = new StringBuilder("{");
            for (int i = 0; i < row.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(Json.Quote(row[i].key)).Append(':').Append(Json.Quote(row[i].value));
            }
            sb.Append("}\n");
            var bytes = Encoding.UTF8.GetBytes(sb.ToString());
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(true);
        }

        public void Close() { try { stream.Dispose(); } catch { } }

        /// <summary>The most recent run in this folder that hasn't been undone.</summary>
        public static string Latest(string folder, string prefix = Prefix)
        {
            try
            {
                return new DirectoryInfo(folder).EnumerateFiles(prefix + "*")
                    .Where(f => f.Name.StartsWith(prefix, StringComparison.Ordinal))
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Select(f => f.FullName).FirstOrDefault();
            }
            catch { return null; }
        }

        /// <summary>Drives (like "E:") that this log's files are on, or came from, that aren't connected right now.</summary>
        public static List<string> MissingRoots(string log) =>
            Rows(log).SelectMany(r => new[] { r.TryGetValue("from", out var f) ? f : null, r.TryGetValue("to", out var t) ? t : null,
                    r.TryGetValue("dfrom", out var df) ? df : null, r.TryGetValue("dto", out var dt) ? dt : null })
                .Where(p => p != null).Select(FileOps.MissingRoot).Where(r => r != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public static int MoveCount(string log) => Rows(log).Count(r => r.ContainsKey("from"));

        public sealed class UndoResult
        {
            public int Back;     // files put back
            public int Renamed;  // put back with " (1)" because their old spot was taken
            public int Missing;  // no longer where Tidy put them (moved or binned since)
            public int Failed;
            public int Folders;        // old folders put back
            public int FoldersLeft;    // old folders that couldn't be put back (moved or deleted since, or in use)
        }

        /// <summary>
        /// Put back every move in a log, newest first. Never replaces anything; a file whose old spot
        /// is taken comes back with " (1)" added. Afterwards, folders Tidy made are removed only if
        /// they're completely empty, and the log is renamed so it isn't undone twice.
        /// </summary>
        public static UndoResult Undo(string log)
        {
            var result = new UndoResult();
            var made = new List<string>();
            var rows = Rows(log);
            rows.Reverse();
            foreach (var row in rows)
            {
                if (row.TryGetValue("made", out var m)) { made.Add(m); continue; }
                if (row.TryGetValue("dfrom", out var dfrom) && row.TryGetValue("dto", out var dto))
                {
                    if (!FileOps.IsFolder(dto)) { result.FoldersLeft++; continue; }
                    try
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dfrom));
                        FileOps.MoveFolderNoReplace(dto, dfrom, 1); // never replaces a folder that is there now
                        result.Folders++;
                    }
                    catch { result.FoldersLeft++; }
                    continue;
                }
                if (!row.TryGetValue("from", out var from) || !row.TryGetValue("to", out var to)) continue;
                if (!FileOps.Exists(to)) { result.Missing++; continue; }
                try
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(from));
                    string final = FileOps.MoveOrCopy(to, from, true); // a file that went to another drive is copied back, checked, then removed
                    result.Back++;
                    if (!FileOps.PathComparer.Equals(final, from)) result.Renamed++;
                }
                catch { result.Failed++; }
            }
            foreach (var folder in made) FileOps.RemoveIfEmpty(folder);
            string logName = System.IO.Path.GetFileName(log);
            string doneName = logName.StartsWith(RenamePrefix, StringComparison.Ordinal)
                ? RenameUndonePrefix + logName.Substring(RenamePrefix.Length)
                : logName.Replace(Prefix, UndonePrefix);
            string done = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(log), doneName);
            try { FileOps.MoveNoReplace(log, done); } catch { }
            return result;
        }

        static List<Dictionary<string, string>> Rows(string log)
        {
            var output = new List<Dictionary<string, string>>();
            string text;
            try
            {
                using (var fs = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var reader = new StreamReader(fs, Encoding.UTF8))
                    text = reader.ReadToEnd();
            }
            catch { return output; }
            foreach (var line in text.Split('\n'))
            {
                var row = Json.ParseFlatObject(line.Trim());
                if (row != null) output.Add(row);
            }
            return output;
        }
    }

    /// <summary>Just enough JSON for the undo log: one flat object of strings per line.</summary>
    public static class Json
    {
        public static string Quote(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.Append('"').ToString();
        }

        public static Dictionary<string, string> ParseFlatObject(string s)
        {
            int i = 0;
            void Ws() { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
            string Str()
            {
                if (i >= s.Length || s[i] != '"') throw new FormatException();
                i++;
                var sb = new StringBuilder();
                while (true)
                {
                    if (i >= s.Length) throw new FormatException();
                    char c = s[i++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (i >= s.Length) throw new FormatException();
                    char e = s[i++];
                    switch (e)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 > s.Length) throw new FormatException();
                            sb.Append((char)Convert.ToInt32(s.Substring(i, 4), 16));
                            i += 4;
                            break;
                        default: throw new FormatException();
                    }
                }
            }
            try
            {
                var d = new Dictionary<string, string>();
                Ws();
                if (i >= s.Length || s[i] != '{') return null;
                i++; Ws();
                if (i < s.Length && s[i] == '}') return d;
                while (true)
                {
                    Ws();
                    string k = Str();
                    Ws();
                    if (i >= s.Length || s[i] != ':') return null;
                    i++; Ws();
                    d[k] = Str();
                    Ws();
                    if (i >= s.Length) return null;
                    if (s[i] == ',') { i++; continue; }
                    if (s[i] == '}') return d;
                    return null;
                }
            }
            catch { return null; }
        }
    }
}
