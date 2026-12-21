using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>One piece of the scrolling page (a header, a bar, a row of cards...). Only the pieces on screen are made.</summary>
    public sealed class Block
    {
        public Func<FrameworkElement> Make;
        public double Top;
        public Block(double top, Func<FrameworkElement> make) { Top = top; Make = make; }
    }

    public sealed class BlockHost : ContentControl
    {
        public BlockHost()
        {
            Focusable = false;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            DataContextChanged += (s, e) =>
            {
                if (DataContext is Block b)
                {
                    try { Content = b.Make(); }
                    catch (Exception ex) { App.Log("block: " + ex); Content = null; }
                    Margin = new Thickness(16, b.Top, 16, 0);
                }
                else Content = null;
            };
        }
    }

    /// <summary>The pages of both tabs, built from the model, like the Mac app's views.</summary>
    public static class Pages
    {
        static AppModel Model => AppModel.Shared;

        // ================= Sort Folder =================

        public static List<Block> Sort(double width, TextBlock workingLabel)
        {
            var s = Model.SortState;
            switch (s.Kind)
            {
                case SortKind.Working:
                    return One(() => Ui.Working(workingLabel));
                case SortKind.Preview:
                    if (s.Plan.Moves.Count == 0)
                    {
                        var none = One(() => Ui.EmptyMessage("Already tidy", s.Plan.IncludeSubfolders
                            ? $"No files to sort in {s.Plan.Folder} or its subfolders."
                            : $"No loose files to sort and no duplicates found in {s.Plan.Folder}."));
                        none.Insert(0, SubfolderToggleBlock());
                        return none;
                    }
                    return SortPreview(s.Plan, width);
                case SortKind.Done:
                    return SortDone(s.Folder, s.Outcome, width);
                case SortKind.Message:
                    return One(() => Ui.EmptyMessage(s.Title, s.Body));
                case SortKind.Queue:
                    return SortQueue();
                default:
                    var start = One(() => Ui.EmptyMessage("Drop a folder here, or press Choose…",
                        "Drag any folder from File Explorer onto this window, including folders on external drives. Pick or drop several to sort them one after another, each into its own subfolder of an output folder. Tidy shows you every move first. Nothing happens until you press Move files, nothing is ever deleted, and Undo puts it all back."));
                    start.Insert(0, SubfolderToggleBlock());
                    return start;
            }
        }

        static Block SubfolderToggleBlock() => new Block(16, SubfolderToggle);

        /// <summary>The "Include Subfolder Contents" checkbox, shown before sorting starts.</summary>
        static FrameworkElement SubfolderToggle()
        {
            bool on = Model.IncludeSubfolders;
            var box = new Border
            {
                Width = 20, Height = 20, CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1.5),
                BorderBrush = Theme.Brush(on ? Theme.Blue : Theme.Mute),
                Background = on ? Theme.Brush(Theme.Blue) : Brushes.Transparent,
                VerticalAlignment = VerticalAlignment.Center,
            };
            if (on)
            {
                var tick = Ui.Icon("\uE73E", 12, Colors.White);
                tick.HorizontalAlignment = HorizontalAlignment.Center;
                box.Child = tick;
            }
            var texts = Ui.Column(2,
                Ui.Text("Include Subfolder Contents", 14, Theme.Ink, FontWeights.SemiBold),
                Ui.Text(on
                    ? "On: files inside every nested folder are sorted too, straight into the type folders (Images, Documents…). Each folder you sort stays separate."
                    : "Off: only files sitting directly in the folder are sorted. Turn on to include files in subfolders too.",
                    12, Theme.Mute, wrap: true));
            texts.Margin = new Thickness(12, 0, 0, 0);
            texts.VerticalAlignment = VerticalAlignment.Center;
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(box);
            Grid.SetColumn(texts, 1);
            row.Children.Add(texts);
            var card = new Border
            {
                Child = row,
                Padding = new Thickness(14, 10, 14, 10),
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(on ? Theme.Blue : Theme.Line, on ? 0.7 : 1),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                ToolTip = "Include files inside subfolders when sorting",
                Opacity = Model.Busy ? 0.5 : 1,
            };
            card.MouseLeftButtonUp += (s, e) => { if (!Model.Busy) Model.SetIncludeSubfolders(!Model.IncludeSubfolders); };
            return card;
        }

        static List<Block> One(Func<FrameworkElement> make) => new List<Block> { new Block(16, make) };

        static FrameworkElement TitleWithStats(string title, string subtitle, params UIElement[] stats)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = Ui.Column(2, Ui.Text(title, 26, Theme.Ink, FontWeights.Bold), Ui.Text(subtitle, 12.5, Theme.Mute));
            left.Margin = new Thickness(0, 0, 16, 0);
            g.Children.Add(left);
            var right = Ui.Row(22, stats);
            right.VerticalAlignment = VerticalAlignment.Top;
            foreach (FrameworkElement st in right.Children) st.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        }

        static List<Block> SortPreview(SortPlan plan, double width)
        {
            var moves = plan.Moves;
            var dupes = moves.Where(m => m.IsDuplicate).ToList();
            long total = moves.Sum(m => m.File.Size);
            var dates = moves.Select(m => m.File.Modified).Where(d => d.Year > 1601).ToList();
            var counts = moves.GroupBy(m => m.Category).ToDictionary(g => g.Key, g => g.Count());

            var blocks = new List<Block>();
            blocks.Add(new Block(16, () =>
            {
                var stats = new List<UIElement> { Ui.Stat(moves.Count.ToString(), "files"), Ui.Stat(Fmt.Size(total), "in total") };
                if (dates.Count > 0) { stats.Add(Ui.Stat(Fmt.Date(dates.Min()), "oldest")); stats.Add(Ui.Stat(Fmt.Date(dates.Max()), "newest")); }
                stats.Add(Ui.Stat(dupes.Count.ToString(), dupes.Count == 1 ? "duplicate" : "duplicates"));
                return TitleWithStats(Fmt.Name(plan.Folder), plan.Folder, stats.ToArray());
            }));
            blocks.Add(SubfolderToggleBlock());
            if (dupes.Count > 0) blocks.Add(new Block(14, () => DuplicatesNotice(dupes.Select(d =>
                plan.IncludeSubfolders ? $"{d.File.RelativePath}  ·  Copy of {FileOps.Relative(d.CopyOf, plan.Folder)}" : d.File.Name).ToList())));
            blocks.Add(new Block(14, () =>
            {
                var wrap = new WrapPanel();
                foreach (var cat in Categories.Everything.Where(c => counts.ContainsKey(c.Name)))
                    wrap.Children.Add(Ui.Drawer(counts[cat.Name], cat.Name, Theme.Hex(cat.ColorHex)));
                return wrap;
            }));
            blocks.Add(new Block(2, () =>
            {
                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = Ui.Text("This is a preview. Nothing has moved yet.", 13, Theme.Mute);
                label.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(label);
                var seg = Segmented();
                Grid.SetColumn(seg, 1);
                g.Children.Add(seg);
                return g;
            }));

            if (Model.ViewMode == ViewMode.Grid)
            {
                var (cols, cw) = Ui.Columns(width, 150, 210);
                for (int i = 0; i < moves.Count; i += cols)
                {
                    var chunk = moves.Skip(i).Take(cols).ToList();
                    blocks.Add(new Block(i == 0 ? 14 : 12, () => Ui.CardRow(chunk.Select(m => FileCard(m.From, m.File.RelativePath, Info(m), Note(plan, m), Ui.DestinationTag(m.Category))), cw)));
                }
            }
            else
            {
                for (int i = 0; i < moves.Count; i++)
                {
                    var m = moves[i];
                    bool first = i == 0, last = i == moves.Count - 1;
                    blocks.Add(new Block(first ? 14 : 0, () => ListRow(m, Info(m), Note(plan, m), first, last)));
                }
            }
            blocks.Add(new Block(16, () => new Border()));
            return blocks;
        }

        static string Info(PlannedMove m) =>
            m.File.Modified.Year > 1601 ? $"{Fmt.Size(m.File.Size)} · {Fmt.Date(m.File.Modified)}" : Fmt.Size(m.File.Size);

        static string Note(SortPlan plan, PlannedMove m)
        {
            var parts = new List<string>();
            if (m.CopyOf != null) parts.Add($"Same as {FileOps.Relative(m.CopyOf, plan.Folder)}.");
            if (!string.Equals(Path.GetFileName(m.To), Path.GetFileName(m.From), StringComparison.Ordinal))
                parts.Add($"Will be named {Path.GetFileName(m.To)} (name taken).");
            return string.Join(" ", parts);
        }

        static FrameworkElement Segmented()
        {
            var grid = new RadioButton { Content = "Grid", GroupName = "view", Style = (Style)Application.Current.Resources["Segment"], IsChecked = Model.ViewMode == ViewMode.Grid };
            var list = new RadioButton { Content = "List", GroupName = "view", Style = (Style)Application.Current.Resources["Segment"], IsChecked = Model.ViewMode == ViewMode.List };
            grid.Checked += (s, e) => Model.ViewMode = ViewMode.Grid;
            list.Checked += (s, e) => Model.ViewMode = ViewMode.List;
            var g = new UniformGrid2(grid, list);
            return new Border
            {
                Width = 130,
                Background = Theme.Brush(Theme.Hex("#2c2c2f")),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Child = g,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        sealed class UniformGrid2 : Grid
        {
            public UniformGrid2(UIElement a, UIElement b)
            {
                ColumnDefinitions.Add(new ColumnDefinition());
                ColumnDefinitions.Add(new ColumnDefinition());
                Children.Add(a);
                SetColumn(b, 1);
                Children.Add(b);
            }
        }

        /// <summary>A file in a grid: preview, name, size and date, and where it goes.</summary>
        public static FrameworkElement FileCard(string path, string title, string detail, string note, UIElement footer)
        {
            var col = new StackPanel();
            var tile = new FileTile(path);
            tile.Margin = new Thickness(0, 0, 0, 3);
            col.Children.Add(tile);
            var t = Ui.Text(title, 13, Theme.Ink, FontWeights.Medium, maxLines: 2);
            t.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(t);
            var d = Ui.Text(detail, 12, Theme.Mute);
            d.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(d);
            if (!string.IsNullOrEmpty(note))
            {
                var n = Ui.Text(note, 12, Theme.Amber, maxLines: 3);
                n.Margin = new Thickness(0, 3, 0, 0);
                col.Children.Add(n);
            }
            if (footer is FrameworkElement f)
            {
                f.Margin = new Thickness(0, 5, 0, 0);
                col.Children.Add(f);
            }
            var card = new Border
            {
                Child = col,
                Padding = new Thickness(8),
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                ToolTip = "Double-click to open",
                ContextMenu = Ui.Menu(("Open", () => Shell.Open(path)), ("Show in File Explorer", () => Shell.Reveal(path))),
            };
            Ui.OnDoubleClick(card, () => Shell.Open(path));
            return card;
        }

        static FrameworkElement ListRow(PlannedMove move, string detail, string note, bool first, bool last)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tile = new FileTile(move.From, 40);
            g.Children.Add(tile);
            var texts = Ui.Column(2,
                Ui.Text(move.File.RelativePath, 13, Theme.Ink, FontWeights.Medium),
                Ui.Text(string.IsNullOrEmpty(note) ? detail : detail + " · " + note, 12, string.IsNullOrEmpty(note) ? Theme.Mute : Theme.Amber));
            texts.Margin = new Thickness(12, 0, 12, 0);
            texts.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            var reveal = Ui.Link("Show in File Explorer", () => Shell.Reveal(move.From), 12);
            reveal.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(reveal, 2);
            g.Children.Add(reveal);
            var tag = Ui.DestinationTag(move.Category, false);
            var tagBox = new Border { MinWidth = 110, Margin = new Thickness(12, 0, 0, 0), Child = tag, VerticalAlignment = VerticalAlignment.Center };
            tag.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(tagBox, 3);
            g.Children.Add(tagBox);
            var row = new Border
            {
                Child = g,
                Padding = new Thickness(12, 7, 12, 7),
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1, first ? 1 : 0, 1, 1),
                CornerRadius = new CornerRadius(first ? 10 : 0, first ? 10 : 0, last ? 10 : 0, last ? 10 : 0),
                ContextMenu = Ui.Menu(("Open", () => Shell.Open(move.From)), ("Show in File Explorer", () => Shell.Reveal(move.From))),
            };
            Ui.OnDoubleClick(row, () => Shell.Open(move.From));
            return row;
        }

        // ================= Sort queue =================

        static List<Block> SortQueue()
        {
            var items = Model.Queue.ToList();
            var blocks = new List<Block>();
            if (Model.QueueFinished && !Model.Busy)
            {
                int moved = items.Sum(q => q.Outcome?.Moved.Count ?? 0);
                blocks.Add(new Block(16, () => Ui.OkBar($"Done. Moved {Fmt.Plural(moved, "file")}",
                    "Each folder went into its own subfolder of the output folder. Nothing was deleted.",
                    Ui.Button("Open output folder", () => { if (Model.OutputFolder != null) Shell.OpenFolder(Model.OutputFolder); }),
                    Ui.Button("Undo", Model.UndoQueue, enabled: !Model.Busy),
                    Ui.Button("Sort Another", Model.SortAnother, primary: true, enabled: !Model.Busy))));
            }
            if (!(Model.QueueFinished && !Model.Busy)) blocks.Add(SubfolderToggleBlock());
            blocks.Add(new Block(16, () => Ui.Column(2,
                Ui.Text("Sort several folders", 26, Theme.Ink, FontWeights.Bold),
                Ui.Text("Each folder is sorted by type into its own subfolder of the output folder, named after it. Nothing is deleted.", 12.5, Theme.Mute, wrap: true))));
            blocks.Add(new Block(14, () => OutputRow()));
            for (int i = 0; i < items.Count; i++)
            {
                int index = i;
                var item = items[i];
                blocks.Add(new Block(i == 0 ? 14 : 8, () => QueueRow(item, index)));
            }
            blocks.Add(new Block(16, () => new Border()));
            return blocks;
        }

        static FrameworkElement OutputRow()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bool none = Model.OutputFolder == null;
            var texts = Ui.Column(2,
                Ui.Text("Output folder", 12, Theme.Mute),
                Ui.Text(none ? "Not chosen yet. Press Choose output folder…" : Model.OutputFolder, 14, none ? Theme.Amber : Theme.Ink, FontWeights.SemiBold, wrap: true));
            texts.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(texts);
            var button = Ui.Button(none ? "Choose output folder…" : "Change…", Model.ChooseOutput, enabled: !Model.Busy);
            button.Padding = new Thickness(16, 7, 16, 7);
            button.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(button, 1);
            g.Children.Add(button);
            return new Border
            {
                Child = g,
                Padding = new Thickness(14, 10, 14, 10),
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(none ? Theme.Amber : Theme.Line, none ? 0.6 : 1),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
            };
        }

        static FrameworkElement QueueRow(QueueItem q, int index)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 10, Height = 10, Fill = Theme.Brush(Theme.FolderColor(index)),
                Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            g.Children.Add(dot);
            var lines = new List<UIElement>
            {
                Ui.Text(Fmt.Name(q.Source), 14, Theme.Ink, FontWeights.SemiBold),
                Ui.Text(q.Source, 12, Theme.Mute),
            };
            if (q.Dest != null) lines.Add(Ui.Text("→ " + q.Dest, 12, Theme.Mute));
            var texts = Ui.Column(2, lines.ToArray());
            texts.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            Color c = q.Status == QueueStatus.Done ? Theme.GreenText
                    : q.Status == QueueStatus.Failed ? Theme.Warn
                    : q.Status == QueueStatus.Working ? Theme.Blue : Theme.Mute;
            var status = Ui.Text(q.Text, 12.5, c, FontWeights.Medium, maxLines: 2);
            status.VerticalAlignment = VerticalAlignment.Center;
            status.Margin = new Thickness(12, 0, 0, 0);
            status.MaxWidth = 260;
            Grid.SetColumn(status, 2);
            g.Children.Add(status);
            if (!Model.Busy && q.Status != QueueStatus.Done)
            {
                var x = Ui.Icon("\uE711", 10, Theme.Mute);
                x.HorizontalAlignment = HorizontalAlignment.Center;
                var remove = Ui.Plain(new Border { Width = 24, Height = 24, Child = x, Background = Brushes.Transparent },
                    () => Model.RemoveFromQueue(q), $"Remove {Fmt.Name(q.Source)} from the list");
                remove.Margin = new Thickness(8, 0, 0, 0);
                Grid.SetColumn(remove, 3);
                g.Children.Add(remove);
            }
            return new Border
            {
                Child = g,
                Padding = new Thickness(14, 10, 12, 10),
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                ToolTip = q.Source,
            };
        }

        sealed class DoneGroup { public FileCategory Category; public List<DoneMove> Files; }

        static List<Block> SortDone(string folder, MoveOutcome outcome, double width)
        {
            var moved = outcome.Moved;
            var groups = Categories.Everything
                .Select(c => new DoneGroup { Category = c, Files = moved.Where(m => m.Plan.Category == c.Name).ToList() })
                .Where(g => g.Files.Count > 0).ToList();
            var blocks = new List<Block>();
            blocks.Add(new Block(16, () => Ui.OkBar($"Done. Moved {Fmt.Plural(moved.Count, "file")}",
                (outcome.Failed.Count == 0 ? "" : $"{outcome.Failed.Count} couldn't be moved and stayed put. ") + "Nothing was deleted.",
                Ui.Button("Open in File Explorer", () => Shell.OpenFolder(folder)),
                Ui.Button("Undo", Model.UndoSort, enabled: !Model.Busy),
                Ui.Button("Sort Another", Model.SortAnother, primary: true, enabled: !Model.Busy))));
            var dupes = moved.Where(m => m.Plan.IsDuplicate).ToList();
            bool nestedRun = moved.Any(m => m.Plan.File.RelativePath.IndexOf('\\') >= 0);
            if (dupes.Count > 0) blocks.Add(new Block(16, () => DuplicatesNotice(dupes.Select(d =>
                nestedRun ? $"{Path.GetFileName(d.Now)}  ·  Copy of {Path.GetFileName(d.Plan.CopyOf)}" : Path.GetFileName(d.Now)).ToList())));
            blocks.Add(new Block(16, () => Ui.Column(2,
                Ui.Text($"{Fmt.Name(folder)}, tidied", 24, Theme.Ink, FontWeights.Bold),
                Ui.Text($"{Fmt.Plural(groups.Count, "folder")} inside, {folder}", 12.5, Theme.Mute))));
            if (outcome.Failed.Count > 0)
                blocks.Add(new Block(16, () => Ui.Column(2, outcome.Failed.Take(20).Select(f => (UIElement)Ui.Text(f, 12, Theme.Warn, wrap: true)).ToArray())));
            var (cols, cw) = Ui.Columns(width, 150, 210);
            foreach (var group in groups)
            {
                var cat = group.Category;
                var files = group.Files;
                blocks.Add(new Block(16, () => SectionHeader(cat.Name,
                    $"{files.Count} new · {Fmt.Size(files.Sum(f => f.Plan.File.Size))}",
                    Theme.Hex(cat.ColorHex), Path.Combine(folder, cat.Name))));
                for (int i = 0; i < files.Count; i += cols)
                {
                    var chunk = files.Skip(i).Take(cols).ToList();
                    blocks.Add(new Block(i == 0 ? 10 : 12, () => Ui.CardRow(chunk.Select(m => FileCard(m.Now, Path.GetFileName(m.Now),
                        $"{Fmt.Size(m.Plan.File.Size)} · {Fmt.Date(m.Plan.File.Modified)}",
                        m.Plan.CopyOf != null ? $"Copy of {Path.GetFileName(m.Plan.CopyOf)}" : null, null)), cw)));
                }
                blocks.Add(new Block(18, () => new Border()));
            }
            blocks.Add(new Block(0, () => new Border()));
            return blocks;
        }

        /// <summary>A section of the finished folder, like "Images  2 new · 5.5 KB    Show in File Explorer".</summary>
        static FrameworkElement SectionHeader(string title, string detail, Color color, string folder)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = Ui.Row(10, Ui.Icon("\uE8D5", 18, color), Ui.Text(title, 16, Theme.Ink, FontWeights.SemiBold), Ui.Text(detail, 12.5, Theme.Mute));
            g.Children.Add(left);
            var link = Ui.Link("Show in File Explorer", () => Shell.OpenFolder(folder));
            Grid.SetColumn(link, 1);
            g.Children.Add(link);
            return new Border
            {
                Child = g,
                Padding = new Thickness(0, 0, 0, 6),
                BorderBrush = Theme.Brush(color, 0.55),
                BorderThickness = new Thickness(0, 0, 0, 2),
            };
        }

        /// <summary>An orange bar that says how many duplicates Tidy found in the folder.</summary>
        static FrameworkElement DuplicatesNotice(List<string> names)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var icon = Ui.Icon("\uE8C8", 17, Theme.Amber);
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 2, 0, 0);
            g.Children.Add(icon);
            var col = new StackPanel { Margin = new Thickness(12, 0, 8, 0) };
            col.Children.Add(Ui.Text($"{Fmt.Plural(names.Count, "duplicate")} found in this folder", 14.5, Theme.Ink, FontWeights.SemiBold));
            var shown = Model.ShowAllDuplicates ? names : names.Take(3).ToList();
            foreach (var n in shown)
            {
                var t = Ui.Text(n, 12.5, Theme.Mute);
                t.Margin = new Thickness(0, 1, 0, 0);
                col.Children.Add(t);
            }
            if (names.Count > 3)
            {
                var label = Ui.Row(4,
                    Ui.Icon(Model.ShowAllDuplicates ? "\uE70E" : "\uE70D", 10, Theme.Amber),
                    Ui.Text(Model.ShowAllDuplicates ? "Show less" : $"Show more ({names.Count - 3})", 12.5, Theme.Amber, FontWeights.SemiBold));
                label.Margin = new Thickness(4, 2, 6, 2);
                var more = Ui.Plain(label, Model.ToggleShowAllDuplicates);
                more.HorizontalAlignment = HorizontalAlignment.Left;
                more.Margin = new Thickness(-4, 3, 0, 0);
                col.Children.Add(more);
            }
            Grid.SetColumn(col, 1);
            g.Children.Add(col);
            var compare = Ui.Button("Compare in Check Duplicates", Model.CompareSortDuplicates, enabled: !Model.Busy);
            compare.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(compare, 2);
            g.Children.Add(compare);
            return new Border
            {
                Child = g,
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(10),
                Background = Theme.Brush(Theme.Amber, 0.10),
                BorderBrush = Theme.Brush(Theme.Amber, 0.45),
                BorderThickness = new Thickness(1),
            };
        }

        // ================= Check Duplicates =================

        public static List<Block> Compare(double width, TextBlock workingLabel)
        {
            var s = Model.CompareState;
            switch (s.Kind)
            {
                case CompareKind.Working:
                    return One(() => Ui.Working(workingLabel));
                case CompareKind.Results:
                    return CompareResults(s.Plan, width);
                case CompareKind.Done:
                    return CompareDone(s, width);
                case CompareKind.Message:
                    return One(() => Ui.EmptyMessage(s.Title, s.Body));
                default:
                    return One(() => Ui.EmptyMessage("Drop one or more folders here",
                        "Add one folder to find copies anywhere inside it, including its subfolders. Add several to also find copies shared between them. Tidy finds files that are exactly the same, even with different names. You choose which copy to keep. The extra copies go into a Duplicates folder. Nothing is deleted."));
            }
        }

        static List<Block> CompareResults(ComparePlan plan, double width)
        {
            var sets = plan.Sets;
            int shared = sets.Count(s => s.Copies.Select(c => c.Root).Distinct().Count() > 1);
            int extra = sets.Sum(s => s.Copies.Count - 1);
            long free = sets.Sum(s => s.Copies[0].Size * (s.Copies.Count - 1));
            var blocks = new List<Block>();
            blocks.Add(new Block(16, () =>
            {
                var stats = new List<UIElement>();
                if (plan.Folders.Count > 1) stats.Add(Ui.Stat(shared.ToString(), "in 2+ folders"));
                stats.Add(Ui.Stat((sets.Count - shared).ToString(), "within one folder"));
                stats.Add(Ui.Stat(extra.ToString(), "extra copies"));
                stats.Add(Ui.Stat(Fmt.Size(free), "could be freed"));
                return TitleWithStats(sets.Count == 0 ? "No duplicates" : Fmt.Plural(sets.Count, "set") + " of duplicates",
                    $"{Fmt.Plural(plan.Scanned, "file")} checked in {Fmt.Plural(plan.Folders.Count, "folder")}", stats.ToArray());
            }));
            blocks.Add(new Block(14, () =>
            {
                var wrap = new WrapPanel();
                for (int i = 0; i < plan.Folders.Count; i++)
                    wrap.Children.Add(Ui.Drawer(plan.FilesPerFolder[i], $"files in {Fmt.Name(plan.Folders[i])}", Theme.FolderColor(i)));
                return wrap;
            }));
            if (sets.Count == 0)
            {
                blocks.Add(new Block(0, () => Ui.EmptyMessage("Every file is one of a kind", plan.Folders.Count == 1
                    ? "No file appears twice in this folder or its subfolders."
                    : "None of these folders share a file, and none has a file twice.")));
                return blocks;
            }
            blocks.Add(new Block(2, () => Ui.Text(Model.CompareDestination != null
                ? $"Click a copy to keep it. The other copies move into {Fmt.Name(Model.CompareDestination)}. Nothing is deleted."
                : "Click a copy to keep it. The other copies move into a Duplicates folder inside the folder they're in. Nothing is deleted.", 13, Theme.Mute, wrap: true)));
            for (int i = 0; i < sets.Count; i++)
            {
                var set = sets[i];
                blocks.Add(new Block(14, () => SetBox(set, plan, width)));
            }
            blocks.Add(new Block(16, () => new Border()));
            return blocks;
        }

        static FrameworkElement SetBox(DupeSet set, ComparePlan plan, double width)
        {
            var first = set.Copies[0];
            var roots = set.Copies.Select(c => c.Root).Distinct().OrderBy(r => r).ToList();
            var names = roots.Select(r => Fmt.Name(plan.Folders[r])).ToList();
            var head = Ui.Row(8,
                Ui.Text(first.Name + (set.Copies.Count > 2 ? $" and {set.Copies.Count - 1} copies" : ""), 14, Theme.Ink, FontWeights.SemiBold),
                Ui.Text($"{Fmt.Size(first.Size)} each · " + (roots.Count > 1 ? "in " + string.Join(" and ", names) : (set.Copies.Count == 2 ? $"twice in {names[0]}" : $"all in {names[0]}")), 12.5, Theme.Mute));
            var (cols, cw) = Ui.Columns(width - 26, 160, 200);
            var wrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
            var refreshers = new List<Action>();
            for (int i = 0; i < set.Copies.Count; i++)
            {
                int index = i;
                var card = CopyCard(set, index, plan, out var refresh);
                card.Width = cw;
                card.Margin = new Thickness(0, 0, 12, 12);
                refreshers.Add(refresh);
                card.MouseLeftButtonDown += (s, e) =>
                {
                    if (e.ClickCount == 2) { Shell.Open(set.Copies[index].Path); e.Handled = true; return; }
                    Choose();
                };
                ((ContextMenu)card.ContextMenu).Items.Insert(0, MenuItem("Keep this copy", Choose));
                wrap.Children.Add(card);
                void Choose()
                {
                    if (Model.Busy) return;
                    Model.Keep(set.Id, index);
                    foreach (var r in refreshers) r();
                }
            }
            var col = new StackPanel();
            col.Children.Add(head);
            col.Children.Add(wrap);
            return new Border
            {
                Child = col,
                Padding = new Thickness(12, 12, 0, 0),
                Background = Theme.Brush(Theme.Bg),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
            };
        }

        static MenuItem MenuItem(string title, Action action)
        {
            var mi = new MenuItem { Header = title };
            mi.Click += (s, e) => action();
            return mi;
        }

        static Border CopyCard(DupeSet set, int index, ComparePlan plan, out Action refresh)
        {
            var copy = set.Copies[index];
            string sub = Path.GetDirectoryName(copy.RelativePath) ?? "";
            var col = new StackPanel();
            var tile = new FileTile(copy.Path) { Margin = new Thickness(0, 0, 0, 3) };
            col.Children.Add(tile);
            var name = Ui.Text(copy.Name, 13, Theme.Ink, FontWeights.Medium, maxLines: 2);
            name.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(name);
            var dot = new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = Theme.Brush(Theme.FolderColor(copy.Root)) };
            var where = Ui.Row(6, dot, Ui.Text(Fmt.Name(plan.Folders[copy.Root]) + (sub.Length == 0 ? "" : " / " + sub.Replace("\\", " / ")), 12, Theme.Mute));
            where.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(where);
            var date = Ui.Text(Fmt.Date(copy.Modified), 12, Theme.Mute);
            date.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(date);
            var pillHost = new ContentControl { Margin = new Thickness(0, 5, 0, 0), Focusable = false };
            col.Children.Add(pillHost);
            var card = new Border
            {
                Child = col,
                Padding = new Thickness(8),
                Background = Theme.Brush(Theme.Card),
                CornerRadius = new CornerRadius(10),
                Cursor = Cursors.Hand,
                ToolTip = "Click to keep this copy. Double-click to open it.",
                ContextMenu = Ui.Menu(("Open", () => Shell.Open(copy.Path)), ("Show in File Explorer", () => Shell.Reveal(copy.Path))),
            };
            refresh = () =>
            {
                bool keep = set.Keep == index;
                pillHost.Content = keep
                    ? Ui.Pill("Keep here", Theme.GreenText, Theme.Hex("#123d26"))
                    : Ui.Pill("Move to " + (Model.CompareDestination != null ? Fmt.Name(Model.CompareDestination) : "Duplicates"), Theme.Amber, Theme.Hex("#3a2a10"));
                card.BorderBrush = Theme.Brush(keep ? Theme.Green : Theme.Line);
                card.BorderThickness = new Thickness(keep ? 2 : 1);
                card.Padding = new Thickness(keep ? 7 : 8);
            };
            refresh();
            return card;
        }

        static List<Block> CompareDone(CompareState s, double width)
        {
            var moved = s.Moved;
            var folders = s.Folders;
            var destination = s.Destination;
            var blocks = new List<Block>();
            blocks.Add(new Block(16, () => Ui.OkBar(
                $"Done. Moved {moved.Count} extra {(moved.Count == 1 ? "copy" : "copies")} to {(destination != null ? Fmt.Name(destination) : "Duplicates")}",
                (s.Failed > 0 ? $"{s.Failed} couldn't be moved and stayed put. " : "") + "Nothing was deleted. One copy of every file stayed where it was.",
                Ui.Button("Undo", Model.UndoCompare, enabled: !Model.Busy))));
            var (cols, cw) = Ui.Columns(width, 150, 210);
            string KeptLabel(string path)
            {
                foreach (var f in folders)
                    if (FileOps.IsInside(path, f)) return Fmt.Name(f) + " / " + FileOps.Relative(path, f).Replace("\\", " / ");
                return Path.GetFileName(path);
            }
            void Section(string title, string detail, Color color, string folder, List<DoneMove> files)
            {
                blocks.Add(new Block(16, () => SectionHeader(title, detail, color, folder)));
                for (int i = 0; i < files.Count; i += cols)
                {
                    var chunk = files.Skip(i).Take(cols).ToList();
                    blocks.Add(new Block(i == 0 ? 10 : 12, () => Ui.CardRow(chunk.Select(m => FileCard(m.Now, Path.GetFileName(m.Now), Fmt.Size(m.Plan.File.Size),
                        m.Plan.CopyOf != null ? $"Kept copy: {KeptLabel(m.Plan.CopyOf)}" : null, null)), cw)));
                }
                blocks.Add(new Block(18, () => new Border()));
            }
            if (destination != null && moved.Count > 0)
                Section(Fmt.Name(destination), $"{Fmt.Plural(moved.Count, "file")} · {Fmt.Size(moved.Sum(m => m.Plan.File.Size))} · {destination}", Theme.Amber, destination, moved);
            for (int i = 0; i < folders.Count; i++)
            {
                int root = i;
                var here = destination == null ? moved.Where(m => m.Plan.File.Root == root).ToList() : new List<DoneMove>();
                if (here.Count == 0) continue;
                Section($"{Fmt.Name(folders[i])} / Duplicates", $"{Fmt.Plural(here.Count, "file")} · {Fmt.Size(here.Sum(m => m.Plan.File.Size))}",
                    Theme.FolderColor(i), Path.Combine(folders[i], Planner.DuplicatesFolder), here);
            }
            return blocks;
        }
    }
}
