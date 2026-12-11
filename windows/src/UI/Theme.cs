using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Media;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>The same dark colours as the Mac app.</summary>
    public static class Theme
    {
        public static readonly Color Bg = Hex("#1c1c1e");
        public static readonly Color Bar = Hex("#242426");
        public static readonly Color Card = Hex("#232326");
        public static readonly Color Ink = Hex("#f2f2f4");
        public static readonly Color Mute = Hex("#a1a1a6");
        public static readonly Color Line = Hex("#3a3a3c");
        public static readonly Color Blue = Hex("#3d8bff");
        public static readonly Color Green = Hex("#1f9d55");
        public static readonly Color GreenText = Hex("#5fd38d");
        public static readonly Color Amber = Hex("#ffb547");
        public static readonly Color Warn = Hex("#ff6b5e");
        public static readonly Color TabSelected = Hex("#2f2f33");
        public static readonly Color ButtonBg = Hex("#3a3a3e");
        public static readonly Color ButtonHover = Hex("#46464b");

        /// <summary>Colours for the folders in Check Duplicates.</summary>
        static readonly Color[] FolderColors = new[] { "#4c8dff", "#2fb36b", "#f5a524", "#b07cff", "#ff6b9a", "#2bc4c4" }.Select(Hex).ToArray();
        public static Color FolderColor(int i) => FolderColors[i % FolderColors.Length];

        public static Color ForCategory(string name) => Hex(Categories.Named(name).ColorHex);
        public static Color ForFile(string name) => Hex(Categories.ForFile(name).ColorHex);

        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily DisplayFont = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        public static Color Hex(string hex)
        {
            var s = hex.TrimStart('#');
            uint v = uint.Parse(s, NumberStyles.HexNumber);
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        }

        public static Color Alpha(Color c, double opacity) => Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B);

        public static SolidColorBrush Brush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        public static SolidColorBrush Brush(Color c, double opacity) => Brush(Alpha(c, opacity));
    }

    public static class Fmt
    {
        public static string Size(long bytes)
        {
            double b = bytes;
            if (bytes < 1024) return $"{bytes} B";
            if (b < 1_048_576) return (b / 1024).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            if (b < 1_073_741_824) return (b / 1_048_576).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            return (b / 1_073_741_824).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        /// <summary>"Dec 11, 2026", in the PC's own date style.</summary>
        public static string Date(DateTime d) =>
            d.ToString(CultureInfo.CurrentCulture.Name == "en-US" ? "MMM d, yyyy" : "d MMM yyyy", CultureInfo.CurrentCulture);

        /// <summary>"~\Downloads" style is a Mac thing; on Windows show the full path.</summary>
        public static string Short(string path) => path;

        public static string Plural(int n, string one, string many = null) => $"{n} " + (n == 1 ? one : (many ?? one + "s"));

        public static string Ext(string name)
        {
            var e = Categories.FileExtension(name).ToUpperInvariant();
            return e.Length == 0 ? "FILE" : e;
        }

        public static string Name(string path) => FileOps.NameOf(path);
    }

    /// <summary>Remembers the folders and choices between runs, in %APPDATA%\Tidy\settings.txt.</summary>
    public static class Settings
    {
        static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tidy", "settings.txt");
        static Dictionary<string, string> values;

        static Dictionary<string, string> Values
        {
            get
            {
                if (values != null) return values;
                values = new Dictionary<string, string>();
                try
                {
                    foreach (var line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) values[line.Substring(0, eq)] = line.Substring(eq + 1);
                    }
                }
                catch { }
                return values;
            }
        }

        public static bool ReadOnly;

        public static string Get(string key) => Values.TryGetValue(key, out var v) && v.Length > 0 ? v : null;

        public static List<string> GetList(string key) =>
            (Get(key) ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();

        public static void Set(string key, string value)
        {
            if (value == null) Values.Remove(key); else Values[key] = value.Replace("\n", "").Replace("\r", "");
            Save();
        }

        public static void SetList(string key, IEnumerable<string> items) => Set(key, string.Join("|", items));

        static void Save()
        {
            if (ReadOnly) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllLines(FilePath, Values.Select(kv => kv.Key + "=" + kv.Value));
            }
            catch { }
        }
    }
}
