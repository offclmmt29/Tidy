using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>Tidy's one window: header, the two tabs, the page, and the bar at the bottom.</summary>
    public sealed class MainWindow : Window
    {
        readonly AppModel model = AppModel.Shared;
        readonly Border tabs = new Border();
        readonly Border pillsBar = new Border();
        readonly Border noticeBar = new Border();
        readonly Border bottom = new Border();
        readonly ListBox page = new ListBox();
        readonly RenameView renameView = new RenameView();
        readonly Grid dropOverlay = new Grid();
        readonly TextBlock workingLabel;
        double lastWidth;
        object lastPageKey;
        readonly DispatcherTimer resizeTimer;

        public MainWindow()
        {
            Title = "Tidy";
            Width = 1000;
            Height = 780;
            MinWidth = 820;
            MinHeight = 560;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = Theme.Brush(Theme.Bg);
            Foreground = Theme.Brush(Theme.Ink);
            FontFamily = Theme.Font;
            FontSize = 13;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
            AllowDrop = true;
            try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(typeof(MainWindow).Assembly.GetManifestResourceStream("Tidy.ico")); } catch { }
            model.Owner = this;

            workingLabel = Ui.Text("", 13, Theme.Mute);

            var root = new Grid();
            foreach (var h in new[] { GridLength.Auto, GridLength.Auto, GridLength.Auto, new GridLength(1), new GridLength(1, GridUnitType.Star), new GridLength(1), GridLength.Auto })
                root.RowDefinitions.Add(new RowDefinition { Height = h });
            tabs.Background = Theme.Brush(Theme.Bar);
            tabs.Padding = new Thickness(16, 10, 16, 6);
            pillsBar.Background = Theme.Brush(Theme.Bar);
            pillsBar.Padding = new Thickness(16, 4, 16, 12);
            noticeBar.Background = Theme.Brush(Theme.Warn, 0.14);
            noticeBar.Padding = new Thickness(16, 8, 16, 8);
            bottom.Background = Theme.Brush(Theme.Bar);
            bottom.Padding = new Thickness(16, 10, 16, 10);
            page.Style = (Style)Application.Current.Resources["BlockList"];
            page.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(BlockHost)) };
            page.SizeChanged += (s, e) => { resizeTimer.Stop(); resizeTimer.Start(); };
            resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            resizeTimer.Tick += (s, e) => { resizeTimer.Stop(); if (Math.Abs(ContentWidth - lastWidth) > 0.5) RenderPage(true); };

            Add(root, tabs, 0);
            Add(root, pillsBar, 1);
            Add(root, noticeBar, 2);
            Add(root, new Rectangle { Fill = Theme.Brush(Theme.Line) }, 3);
            Add(root, page, 4);
            Add(root, renameView, 4);
            renameView.Visibility = Visibility.Collapsed;
            Add(root, new Rectangle { Fill = Theme.Brush(Theme.Line) }, 5);
            Add(root, bottom, 6);

            // the dashed "Drop a folder" frame shown while dragging
            dropOverlay.IsHitTestVisible = false;
            dropOverlay.Visibility = Visibility.Collapsed;
            dropOverlay.Margin = new Thickness(10);
            dropOverlay.Children.Add(new Rectangle
            {
                RadiusX = 14, RadiusY = 14,
                Stroke = Theme.Brush(Theme.Blue), StrokeThickness = 3, StrokeDashArray = new DoubleCollection { 3.3, 2 },
                Fill = Theme.Brush(Theme.Blue, 0.10),
            });
            var dropText = Ui.Text("", 22, Theme.Ink, FontWeights.Bold);
            dropText.HorizontalAlignment = HorizontalAlignment.Center;
            dropText.VerticalAlignment = VerticalAlignment.Center;
            dropOverlay.Children.Add(dropText);
            Grid.SetRowSpan(dropOverlay, 7);
            root.Children.Add(dropOverlay);
            Content = root;

            PreviewDragOver += (s, e) =>
            {
                bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects = ok ? DragDropEffects.Link : DragDropEffects.None;
                if (ok && !model.Busy)
                {
                    dropText.Text = model.Tab == Tab.Sort ? "Drop folders to sort" : model.Tab == Tab.Rename ? "Drop folders to rename in" : "Drop folders to check";
                    dropOverlay.Visibility = Visibility.Visible;
                }
                e.Handled = true;
            };
            PreviewDragLeave += (s, e) => dropOverlay.Visibility = Visibility.Collapsed;
            PreviewDrop += (s, e) =>
            {
                dropOverlay.Visibility = Visibility.Collapsed;
                if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                {
                    Activate();
                    model.HandleDrop(paths);
                }
                e.Handled = true;
            };

            InputBindings.Add(new KeyBinding(new Command(() => OpenSettings()), Key.OemComma, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(model.Choose), Key.O, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => model.Tab = Tab.Sort), Key.D1, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => model.Tab = Tab.Dupes), Key.D2, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => model.Tab = Tab.Rename), Key.D3, ModifierKeys.Control));

            SourceInitialized += (s, e) => Shell.DarkTitleBar(this, Theme.Bar);
            model.Changed += content => Render(content);
            Loaded += (s, e) => Render(true);
        }

        static void Add(Grid g, UIElement e, int row) { Grid.SetRow(e, row); g.Children.Add(e); }

        /// <summary>Width the page's cards can use (window minus margins and the scroll bar).</summary>
        public double ContentWidth => Math.Max(300, page.ActualWidth - 32 - 14);

        public void Render(bool content)
        {
            RenderTabs();
            RenderPills();
            RenderNotice();
            RenderBottom();
            workingLabel.Text = model.Status.Text;
            if (content) RenderPage(false);
        }

        void RenderPage(bool keepScroll)
        {
            bool rename = model.Tab == Tab.Rename;
            page.Visibility = rename ? Visibility.Collapsed : Visibility.Visible;
            renameView.Visibility = rename ? Visibility.Visible : Visibility.Collapsed;
            if (rename) { renameView.Sync(); return; }
            double width = ContentWidth;
            lastWidth = width;
            object key = model.Tab == Tab.Sort ? (object)model.SortState : model.CompareState;
            var sv = FindScroll();
            double offset = sv?.VerticalOffset ?? 0;
            bool samePage = ReferenceEquals(key, lastPageKey);
            lastPageKey = key;
            page.ItemsSource = model.Tab == Tab.Sort ? Pages.Sort(width, workingLabel) : Pages.Compare(width, workingLabel);
            if (sv != null)
            {
                if (keepScroll || samePage) Dispatcher.BeginInvoke(new Action(() => sv.ScrollToVerticalOffset(offset)), DispatcherPriority.Loaded);
                else sv.ScrollToTop();
            }
        }

        ScrollViewer FindScroll()
        {
            if (VisualTreeHelper.GetChildrenCount(page) == 0) return null;
            return page.Template?.FindName("sv", page) as ScrollViewer;
        }

        const double RowHeight = 34;

        void RenderNotice()
        {
            bool show = !model.Busy && model.Status.IsError && !string.IsNullOrEmpty(model.Status.Text);
            noticeBar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (!show) { noticeBar.Child = null; return; }
            var icon = Ui.Icon("\uE7BA", 14, Theme.Warn);
            var text = Ui.Text(model.Status.Text, 13, Theme.Ink, wrap: true, maxLines: 4);
            text.Margin = new Thickness(10, 0, 0, 0);
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(icon);
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            noticeBar.Child = g;
        }

        /// <summary>Lays out the folder pills in one line. Pills that don't fit are hidden behind a "+N more" button.</summary>
        sealed class PillPanel : Panel
        {
            public int Fit;
            public Action<int> SetHidden;
            const double Gap = 8;

            public PillPanel() { ClipToBounds = true; }

            protected override Size MeasureOverride(Size avail)
            {
                int n = Children.Count - 1;
                var more = Children[n];
                var inf = new Size(double.PositiveInfinity, RowHeight);
                var w = new double[n];
                double total = 0;
                for (int i = 0; i < n; i++) { Children[i].Measure(inf); w[i] = Children[i].DesiredSize.Width + Gap; total += w[i]; }
                SetHidden?.Invoke(0);
                more.Measure(inf);
                if (total <= avail.Width || n == 0) { Fit = n; return new Size(double.IsInfinity(avail.Width) ? total : Math.Min(total, avail.Width), RowHeight); }
                int fit = n;
                double used = 0;
                while (true)
                {
                    fit--;
                    SetHidden?.Invoke(n - fit);
                    more.Measure(inf);
                    used = w.Take(fit).Sum() + more.DesiredSize.Width;
                    if (used <= avail.Width || fit == 0) break;
                }
                Fit = fit;
                return new Size(Math.Min(used, avail.Width), RowHeight);
            }

            protected override Size ArrangeOverride(Size size)
            {
                int n = Children.Count - 1;
                double x = 0;
                for (int i = 0; i < n; i++)
                {
                    var c = Children[i];
                    double cw = c.DesiredSize.Width;
                    if (i < Fit) { c.Arrange(new Rect(x, 0, cw, RowHeight)); x += cw + Gap; }
                    else c.Arrange(new Rect(-10000, 0, cw, RowHeight));
                }
                var more = Children[n];
                if (Fit < n) more.Arrange(new Rect(x, 0, more.DesiredSize.Width, RowHeight));
                else more.Arrange(new Rect(-10000, 0, more.DesiredSize.Width, RowHeight));
                return size;
            }
        }

        /// <summary>Row 2: the folder pills on one line, then "+" and the output / destination button with its short name above.</summary>
        void RenderPills()
        {
            bool sort = model.Tab == Tab.Sort, rename = model.Tab == Tab.Rename;
            var folders = sort ? model.SortFolders.ToList() : rename ? model.RenameFolders.ToList() : model.CompareFolders.ToList();
            Action<string> remove = sort ? (Action<string>)model.RemoveSortFolder : rename ? (Action<string>)model.RemoveRenameFolder : model.RemoveCompareFolder;

            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement left;
            if (folders.Count == 0)
            {
                var t = Ui.Text(sort ? "No folders yet. Press + or drop folders here." : "No folders yet. Press + or drop folders here.", 13, Theme.Mute);
                t.VerticalAlignment = VerticalAlignment.Bottom;
                t.Margin = new Thickness(0, 0, 0, 8);
                left = t;
            }
            else
            {
                var panel = new PillPanel { VerticalAlignment = VerticalAlignment.Bottom };
                for (int i = 0; i < folders.Count; i++) panel.Children.Add(FolderChip(folders[i], Theme.FolderColor(i), remove));
                var moreText = Ui.Text("", 13, Theme.Ink, FontWeights.SemiBold);
                var more = new Border
                {
                    Height = RowHeight, Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(RowHeight / 2),
                    BorderBrush = Theme.Brush(Theme.Mute, 0.6), BorderThickness = new Thickness(1), Background = Brushes.Transparent,
                    Child = moreText, Cursor = Cursors.Hand,
                };
                moreText.VerticalAlignment = VerticalAlignment.Center;
                panel.SetHidden = h => moreText.Text = h == 0 ? "+0 more" : $"+{h} more";
                more.MouseLeftButtonUp += (s, e) =>
                {
                    var menu = new ContextMenu();
                    foreach (var f in folders.Skip(panel.Fit))
                    {
                        var path = f;
                        var mi = new MenuItem { Header = Fmt.Name(f) + "    \u2715", ToolTip = f };
                        mi.Click += (a, b) => remove(path);
                        menu.Items.Add(mi);
                    }
                    menu.PlacementTarget = more;
                    menu.IsOpen = true;
                };
                panel.Children.Add(more);
                left = panel;
            }
            g.Children.Add(left);

            var add = Ui.Button("+", model.Choose, enabled: !model.Busy);
            add.Width = RowHeight; add.Height = RowHeight;
            add.Padding = new Thickness(0);
            add.FontSize = 18;
            add.ToolTip = sort ? "Add folders to sort" : rename ? "Add folders to rename files in" : "Add folders to check";
            add.VerticalAlignment = VerticalAlignment.Bottom;
            add.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(add, 1);
            g.Children.Add(add);

            if (rename) { pillsBar.Child = g; return; }
            string place = sort ? model.SortOutput : model.CompareDestination;
            var name = Ui.Text(place == null ? (sort ? "In each folder" : "Duplicates folder in each folder") : ShortPlace(place), 12, place == null ? Theme.Mute : Theme.Ink, FontWeights.SemiBold);
            name.VerticalAlignment = VerticalAlignment.Center;
            var nameRow = Ui.Row(5, name);
            if (place != null)
            {
                var x = Ui.Icon("\uE711", 8, Theme.Mute);
                x.HorizontalAlignment = HorizontalAlignment.Center;
                nameRow.Children.Add(Ui.Plain(new Border { Width = 16, Height = 16, Child = x, Background = Brushes.Transparent },
                    () => { if (sort) model.SetSortOutput(null); else model.SetDestination(null); }, sort ? "Stop using this output folder" : "Stop using this destination"));
                nameRow.ToolTip = place;
            }
            nameRow.Margin = new Thickness(0, 0, 0, 3);
            var choose = Ui.Button(sort ? "Output folder…" : "Choose destination…", sort ? (Action)model.ChooseOutput : model.ChooseDestination, enabled: !model.Busy);
            choose.Height = RowHeight;
            choose.Padding = new Thickness(16, 0, 16, 0);
            var right = Ui.Column(0, nameRow, choose);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Bottom;
            right.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(right, 2);
            g.Children.Add(right);
            pillsBar.Child = g;
        }

        /// <summary>"Archive (E:)": a short name for a folder, with the drive it's on.</summary>
        static string ShortPlace(string path)
        {
            string root = System.IO.Path.GetPathRoot(path) ?? "";
            string drive = root.TrimEnd('\\');
            string label = null;
            try
            {
                if (root.Length == 3 && root[1] == ':')
                {
                    var di = new System.IO.DriveInfo(root);
                    if (di.IsReady && !string.IsNullOrWhiteSpace(di.VolumeLabel)) label = di.VolumeLabel;
                }
            }
            catch { }
            string name = FileOps.NameOf(path);
            bool isRoot = FileOps.Trim(path).Length <= 3;
            if (isRoot) name = label ?? "Drive";
            return drive.StartsWith(@"\\") || drive.Length == 0 ? name : $"{name} ({drive})";
        }

        FrameworkElement FolderChip(string folder, Color color, Action<string> remove)
        {
            var x = Ui.Icon("\uE711", 9, Theme.Mute);
            x.HorizontalAlignment = HorizontalAlignment.Center;
            var btn = Ui.Plain(new Border { Width = 20, Height = 20, Child = x, Background = Brushes.Transparent }, () => remove(folder), $"Remove {Fmt.Name(folder)} from the list");
            btn.IsEnabled = !model.Busy;
            var name = Ui.Text(Fmt.Name(folder), 13, Theme.Ink, FontWeights.SemiBold);
            name.MaxWidth = 220;
            name.VerticalAlignment = VerticalAlignment.Center;
            var dot = new Ellipse { Width = 9, Height = 9, Fill = Theme.Brush(color), VerticalAlignment = VerticalAlignment.Center };
            var row = Ui.Row(7, dot, name, btn);
            row.VerticalAlignment = VerticalAlignment.Center;
            return new Border
            {
                Child = row,
                Height = RowHeight,
                Padding = new Thickness(12, 0, 6, 0),
                CornerRadius = new CornerRadius(RowHeight / 2),
                BorderBrush = Theme.Brush(color, 0.6),
                BorderThickness = new Thickness(1),
                Background = Brushes.Transparent,
                ToolTip = folder,
            };
        }

        void RenderTabs()
        {
            var row = Ui.Row(6,
                TabButton("Sort Folder", "\uE8F1", model.Tab == Tab.Sort, () => model.Tab = Tab.Sort),
                TabButton("Check Duplicates", "\uE8C8", model.Tab == Tab.Dupes, () => model.Tab = Tab.Dupes),
                TabButton("Rename", "\uE8AC", model.Tab == Tab.Rename, () => model.Tab = Tab.Rename));
            var gear = Ui.Plain(new Border
            {
                Width = RowHeight, Height = RowHeight, CornerRadius = new CornerRadius(8), Background = Brushes.Transparent,
                Child = new TextBlock { Text = "\uE713", FontFamily = Theme.Icons, FontSize = 17, Foreground = Theme.Brush(Theme.Mute), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            }, () => OpenSettings(), "Settings");
            gear.HorizontalAlignment = HorizontalAlignment.Right;
            gear.VerticalAlignment = VerticalAlignment.Center;
            gear.Name = "SettingsButton";
            SettingsButton = gear;
            var g = new Grid();
            g.Children.Add(row);
            g.Children.Add(gear);
            tabs.Child = g;
        }

        public Button SettingsButton;
        SettingsWindow settings;

        /// <summary>Opens Settings (the gear at the top right). Only one Settings window at a time.</summary>
        public SettingsWindow OpenSettings()
        {
            if (settings != null) { settings.Activate(); return settings; }
            settings = new SettingsWindow(this);
            settings.Closed += (s, e) => settings = null;
            settings.Show();
            return settings;
        }

        static FrameworkElement TabButton(string title, string glyph, bool selected, Action action)
        {
            var content = Ui.Row(8,
                Ui.Icon(glyph, 14, selected ? Theme.Blue : Theme.Mute),
                Ui.Text(title, 13.5, selected ? Theme.Ink : Theme.Mute, FontWeights.Medium));
            content.VerticalAlignment = VerticalAlignment.Center;
            var box = new Border
            {
                Child = content,
                Height = RowHeight,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(8),
                Background = selected ? Theme.Brush(Theme.TabSelected) : Brushes.Transparent,
                BorderBrush = selected ? Theme.Brush(Theme.Line) : Brushes.Transparent,
                BorderThickness = new Thickness(1),
            };
            return Ui.Plain(box, action);
        }

        /// <summary>The "Include Subfolder Contents" checkbox at the bottom left. Each tab has its own setting.</summary>
        FrameworkElement SubfolderCheck()
        {
            bool on = model.IncludeSubfolders;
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
            var label = Ui.Text("Include Subfolder Contents", 13.5, Theme.Ink, FontWeights.Medium);
            var row = Ui.Row(9, box, label);
            row.VerticalAlignment = VerticalAlignment.Center;
            row.Cursor = Cursors.Hand;
            row.Opacity = model.Busy ? 0.5 : 1;
            row.Background = Brushes.Transparent;
            row.ToolTip = model.Tab == Tab.Sort
                ? "On: files inside every subfolder are sorted too, straight into the type folders. Off: only files directly in each folder."
                : model.Tab == Tab.Rename
                ? "On: files inside every subfolder are renamed too. Off: only files directly in each folder."
                : "On: copies are looked for inside subfolders too. Off: only files directly in each folder.";
            row.MouseLeftButtonUp += (s, e) => { if (!model.Busy) model.SetIncludeSubfolders(!model.IncludeSubfolders); };
            return row;
        }

        void RenderBottom()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var check = SubfolderCheck();
            g.Children.Add(check);
            if (model.Busy)
            {
                var progress = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
                if (model.Progress >= 0)
                {
                    progress.Children.Add(new System.Windows.Controls.ProgressBar { Width = 220, Height = 8, Minimum = 0, Maximum = 1, Value = model.Progress, Foreground = Theme.Brush(Theme.Blue), Background = Theme.Brush(Theme.Line), BorderThickness = new Thickness(0), Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
                }
                else
                {
                    var spin = Ui.Spinner(16);
                    spin.Margin = new Thickness(0, 0, 10, 0);
                    spin.VerticalAlignment = VerticalAlignment.Center;
                    progress.Children.Add(spin);
                }
                var status = Ui.Text(model.Status.Text, 12.5, Theme.Mute, maxLines: 1);
                status.VerticalAlignment = VerticalAlignment.Center;
                status.MaxWidth = 340;
                progress.Children.Add(status);
                Grid.SetColumn(progress, 1);
                g.Children.Add(progress);
            }
            var buttons = new List<UIElement>();
            if (model.IsScanning) buttons.Add(Ui.Button("Stop", model.Stop));
            if (model.Tab == Tab.Sort)
            {
                buttons.Add(Ui.Button("Undo last", model.UndoSort, enabled: !model.Busy));
                buttons.Add(Ui.Button("Preview", model.Preview, enabled: !model.Busy && model.SortFolders.Count > 0));
                if (model.SortState.Kind == SortKind.Done)
                    buttons.Add(Ui.Button("Sort Another", model.SortAnother, primary: true, enabled: !model.Busy));
                else
                    buttons.Add(Ui.Button("Move files", model.MoveFiles, primary: true, enabled: model.CanMove));
            }
            else if (model.Tab == Tab.Rename)
            {
                buttons.Add(Ui.Button("Undo last", model.UndoRename, enabled: model.CanRenameUndo));
                int n = model.LiveCount;
                buttons.Add(Ui.Button(n > 0 ? "Rename " + Fmt.Plural(n, "file") : "Rename", model.RenameNow, primary: true, enabled: model.CanRename));
            }
            else
            {
                buttons.Add(Ui.Button("Undo last", model.UndoCompare, enabled: !model.Busy));
                buttons.Add(Ui.Button("Compare", model.Compare, enabled: !model.Busy && model.CompareFolders.Count > 0));
                buttons.Add(Ui.Button("Move extras to Duplicates", model.MoveExtras, primary: true, enabled: model.CanMoveExtras));
            }
            foreach (Button b in buttons.OfType<Button>()) b.Padding = new Thickness(16, 7, 16, 7);
            var row = Ui.Row(10, buttons.ToArray());
            row.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(row, 2);
            g.Children.Add(row);
            bottom.Child = g;
        }

        sealed class Command : ICommand
        {
            readonly Action action;
            public Command(Action action) { this.action = action; }
            public event EventHandler CanExecuteChanged { add { } remove { } }
            public bool CanExecute(object parameter) => true;
            public void Execute(object parameter) => action();
        }
    }
}
