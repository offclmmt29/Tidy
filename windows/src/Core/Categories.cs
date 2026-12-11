using System;
using System.Collections.Generic;
using System.Linq;

namespace Tidy.Core
{
    /// <summary>A folder that files get sorted into, with the colour Tidy shows it in.</summary>
    public sealed class FileCategory
    {
        public string Name { get; }
        public string ColorHex { get; }
        public HashSet<string> Extensions { get; }

        public FileCategory(string name, string colorHex, IEnumerable<string> extensions)
        {
            Name = name;
            ColorHex = colorHex;
            Extensions = new HashSet<string>(extensions, StringComparer.OrdinalIgnoreCase);
        }
    }

    public static class Categories
    {
        // Same folders, colours and order as the Mac app. Windows-only types (installers such as
        // .exe and .msi, and .bat/.ps1 scripts) are added to the matching folder.
        public static readonly FileCategory[] All =
        {
            Make("Images", "#2e9e5b", "jpg jpeg png gif heic heif webp tiff tif bmp svg raw cr2 cr3 nef arw dng ico avif jfif"),
            Make("Adobe Files", "#da1f26", "psd psb ai indd idml indt aep aet prproj prel mogrt xd abr ase aco sesx fla"),
            Make("Videos", "#d9480f", "mov mp4 m4v avi mkv wmv flv webm 3gp mts"),
            Make("Audio", "#7048e8", "mp3 m4a wav aac flac aiff aif ogg wma opus"),
            Make("Documents", "#1c7ed6", "pdf doc docx txt rtf pages odt md tex epub vcf"),
            Make("Spreadsheets", "#0ca678", "xls xlsx csv numbers ods tsv"),
            Make("Presentations", "#e8590c", "ppt pptx key odp"),
            Make("Archives", "#868e96", "zip rar 7z tar gz tgz bz2 xz"),
            Make("Installers", "#c2255c", "dmg pkg mpkg iso exe msi msix msixbundle appx appxbundle"),
            Make("Code", "#3b5bdb", "py js ts html css json xml yml yaml sh swift java c cpp h rb go php sql ipynb bat cmd ps1"),
            Make("Fonts", "#5f3dc4", "ttf otf woff woff2"),
        };

        public static readonly FileCategory Others = new FileCategory("Others", "#adb5bd", new string[0]);
        public static readonly FileCategory Duplicates = new FileCategory("Duplicates", "#f59f00", new string[0]);

        /// <summary>Every folder Tidy may create, in the order it shows them.</summary>
        public static readonly FileCategory[] Everything = All.Concat(new[] { Others, Duplicates }).ToArray();

        public static FileCategory ForFile(string name)
        {
            var ext = FileExtension(name);
            return All.FirstOrDefault(c => c.Extensions.Contains(ext)) ?? Others;
        }

        public static FileCategory Named(string name) =>
            Everything.FirstOrDefault(c => c.Name == name) ?? Others;

        /// <summary>Lower-case extension without the dot ("" when there is none).</summary>
        public static string FileExtension(string name)
        {
            int dot = name.LastIndexOf('.');
            if (dot <= 0) return "";
            return name.Substring(dot + 1).ToLowerInvariant();
        }

        static FileCategory Make(string name, string color, string exts) =>
            new FileCategory(name, color, exts.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
    }
}
