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
        readonly Border header = new Border();
        readonly Border tabs = new Border();
        readonly Border bottom = new Border();
        readonly ListBox page = new ListBox();
        readonly Grid dropOverlay = new Grid();
        readonly TextBlock workingLabel;
        readonly TextBox pathBox;
        readonly Grid sortHeader;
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

            pathBox = new TextBox { Tag = "Choose a folder, or drop one here", Text = model.PathText, VerticalContentAlignment = VerticalAlignment.Center };
            pathBox.TextChanged += (s, e) => model.PathText = pathBox.Text;
            pathBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { model.UsePathText(); e.Handled = true; } };
            sortHeader = new Grid();
            sortHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sortHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sortHeader.Children.Add(pathBox);

            var root = new Grid();
            foreach (var h in new[] { GridLength.Auto, GridLength.Auto, new GridLength(1), new GridLength(1, GridUnitType.Star), new GridLength(1), GridLength.Auto })
                root.RowDefinitions.Add(new RowDefinition { Height = h });
            header.Background = Theme.Brush(Theme.Bar);
            header.Padding = new Thickness(16, 10, 16, 10);
            header.MinHeight = 56;
            tabs.Background = Theme.Brush(Theme.Bar);
            tabs.Padding = new Thickness(16, 8, 16, 8);
            bottom.Background = Theme.Brush(Theme.Bar);
            bottom.Padding = new Thickness(16, 10, 16, 10);
            page.Style = (Style)Application.Current.Resources["BlockList"];
            page.ItemTemplate = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(BlockHost)) };
            page.SizeChanged += (s, e) => { resizeTimer.Stop(); resizeTimer.Start(); };
            resizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            resizeTimer.Tick += (s, e) => { resizeTimer.Stop(); if (Math.Abs(ContentWidth - lastWidth) > 0.5) RenderPage(true); };

            Add(root, header, 0);
            Add(root, tabs, 1);
            Add(root, new Rectangle { Fill = Theme.Brush(Theme.Line) }, 2);
            Add(root, page, 3);
            Add(root, new Rectangle { Fill = Theme.Brush(Theme.Line) }, 4);
            Add(root, bottom, 5);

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
            Grid.SetRowSpan(dropOverlay, 6);
            root.Children.Add(dropOverlay);
            Content = root;

            PreviewDragOver += (s, e) =>
            {
                bool ok = e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effects = ok ? DragDropEffects.Link : DragDropEffects.None;
                if (ok && !model.Busy)
                {
                    dropText.Text = model.Tab == Tab.Sort ? "Drop a folder (or several)" : "Drop folders to check";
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

            InputBindings.Add(new KeyBinding(new Command(model.Choose), Key.O, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => model.Tab = Tab.Sort), Key.D1, ModifierKeys.Control));
            InputBindings.Add(new KeyBinding(new Command(() => model.Tab = Tab.Dupes), Key.D2, ModifierKeys.Control));

            SourceInitialized += (s, e) => Shell.DarkTitleBar(this, Theme.Bar);
            model.Changed += content => Render(content);
            Loaded += (s, e) => Render(true);
        }

        static void Add(Grid g, UIElement e, int row) { Grid.SetRow(e, row); g.Children.Add(e); }

        /// <summary>Width the page's cards can use (window minus margins and the scroll bar).</summary>
        public double ContentWidth => Math.Max(300, page.ActualWidth - 32 - 14);

        public void Render(bool content)
        {
            RenderHeader();
            RenderTabs();
            RenderBottom();
            workingLabel.Text = model.Status.Text;
            if (content) RenderPage(false);
        }

        void RenderPage(bool keepScroll)
        {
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

        Grid sortRoot;
        Button chooseButton;

        static Grid HeaderGrid()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var title = Ui.Text("Tidy", 16, Theme.Ink, FontWeights.Bold);
            title.VerticalAlignment = VerticalAlignment.Center;
            title.Margin = new Thickness(0, 0, 10, 0);
            g.Children.Add(title);
            return g;
        }

        void RenderHeader()
        {
            if (model.Tab == Tab.Sort)
            {
                if (sortRoot == null)
                {
                    sortRoot = HeaderGrid();
                    chooseButton = Ui.Button("Choose…", () => model.Choose());
                    chooseButton.Margin = new Thickness(10, 0, 0, 0);
                    chooseButton.Padding = new Thickness(16, 7, 16, 7);
                    Grid.SetColumn(chooseButton, 1);
                    sortHeader.Children.Add(chooseButton);
                    sortHeader.VerticalAlignment = VerticalAlignment.Center;
                    Grid.SetColumn(sortHeader, 1);
                    sortRoot.Children.Add(sortHeader);
                }
                if (pathBox.Text != model.PathText) pathBox.Text = model.PathText;
                pathBox.IsEnabled = !model.Busy;
                chooseButton.IsEnabled = !model.Busy;
                if (header.Child != sortRoot) header.Child = sortRoot;
                return;
            }
            var g = HeaderGrid();
            UIElement right;
            {
                var dg = new Grid();
                dg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                dg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                if (model.CompareFolders.Count == 0)
                {
                    var t = Ui.Text("No folders yet. Drop folders here or press Add folder…", 13, Theme.Mute);
                    t.VerticalAlignment = VerticalAlignment.Center;
                    dg.Children.Add(t);
                }
                else
                {
                    var wrap = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
                    for (int i = 0; i < model.CompareFolders.Count; i++) wrap.Children.Add(FolderChip(model.CompareFolders[i], Theme.FolderColor(i)));
                    dg.Children.Add(wrap);
                }
                var add = Ui.Button("Add folder…", model.Choose, enabled: !model.Busy);
                var dest = Ui.Button("Choose destination…", model.ChooseDestination, enabled: !model.Busy);
                add.MinWidth = dest.MinWidth = 170;
                add.HorizontalAlignment = dest.HorizontalAlignment = HorizontalAlignment.Right;
                var label = DestinationLabel();
                label.HorizontalAlignment = HorizontalAlignment.Right;
                var stack = Ui.Column(6, add, dest, label);
                stack.Margin = new Thickness(10, 0, 0, 0);
                Grid.SetColumn(stack, 1);
                dg.Children.Add(stack);
                right = dg;
            }
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            header.Child = g;
        }

        FrameworkElement FolderChip(string folder, Color color)
        {
            var x = Ui.Icon("\uE711", 9, Theme.Mute);
            x.HorizontalAlignment = HorizontalAlignment.Center;
            var remove = Ui.Plain(new Border { Width = 20, Height = 20, Child = x, Background = Brushes.Transparent }, () => model.RemoveCompareFolder(folder), $"Remove {Fmt.Name(folder)} from the list");
            string parent = System.IO.Path.GetDirectoryName(folder) ?? "";
            var parentText = Ui.Text(parent, 12, Theme.Mute);
            parentText.MaxWidth = 260;
            var row = Ui.Row(7,
                new Ellipse { Width = 9, Height = 9, Fill = Theme.Brush(color) },
                Ui.Text(Fmt.Name(folder), 13, Theme.Ink, FontWeights.SemiBold),
                parentText,
                remove);
            var chip = Ui.Capsule(row, Theme.Alpha(color, 0.12), Theme.Alpha(color, 0.5), new Thickness(12, 4, 5, 4));
            chip.Margin = new Thickness(0, 3, 8, 3);
            chip.ToolTip = folder;
            return chip;
        }

        FrameworkElement DestinationLabel()
        {
            var dest = model.CompareDestination;
            if (dest == null) return Ui.Text("Destination: Duplicates folder in each", 11.5, Theme.Mute);
            var x = Ui.Icon("\uE711", 8, Theme.Mute);
            x.HorizontalAlignment = HorizontalAlignment.Center;
            var clear = Ui.Plain(new Border { Width = 16, Height = 16, Child = x, Background = Brushes.Transparent }, () => model.SetDestination(null), "Stop using this destination");
            var name = Ui.Text(Fmt.Name(dest), 12, Theme.Amber, FontWeights.SemiBold);
            name.MaxWidth = 150;
            var row = Ui.Row(5, Ui.Icon("\uE72A", 10, Theme.Amber), name, clear);
            row.ToolTip = dest;
            return row;
        }

        void RenderTabs()
        {
            tabs.Child = Ui.Row(6,
                TabButton("Sort Folder", "\uE8F1", model.Tab == Tab.Sort, () => model.Tab = Tab.Sort),
                TabButton("Check Duplicates", "\uE8C8", model.Tab == Tab.Dupes, () => model.Tab = Tab.Dupes));
        }

        static FrameworkElement TabButton(string title, string glyph, bool selected, Action action)
        {
            var content = Ui.Row(8,
                Ui.Icon(glyph, 14, selected ? Theme.Blue : Theme.Mute),
                Ui.Text(title, 13.5, selected ? Theme.Ink : Theme.Mute, FontWeights.Medium));
            var box = new Border
            {
                Child = content,
                Padding = new Thickness(12, 7, 12, 7),
                CornerRadius = new CornerRadius(8),
                Background = selected ? Theme.Brush(Theme.TabSelected) : Brushes.Transparent,
                BorderBrush = selected ? Theme.Brush(Theme.Line) : Brushes.Transparent,
                BorderThickness = new Thickness(1),
            };
            return Ui.Plain(box, action);
        }

        void RenderBottom()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (model.Busy)
            {
                var spin = Ui.Spinner(16);
                spin.Margin = new Thickness(0, 0, 10, 0);
                spin.VerticalAlignment = VerticalAlignment.Center;
                g.Children.Add(spin);
            }
            var status = Ui.Text(model.Status.Text, 12.5, model.Status.IsError ? Theme.Warn : Theme.Mute, maxLines: 3);
            status.VerticalAlignment = VerticalAlignment.Center;
            status.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(status, 1);
            g.Children.Add(status);
            var buttons = new List<UIElement>();
            if (model.IsScanning) buttons.Add(Ui.Button("Stop", model.Stop));
            if (model.Tab == Tab.Sort)
            {
                buttons.Add(Ui.Button("Add folders…", model.AddFolders, enabled: !model.Busy));
                buttons.Add(Ui.Button("Undo last", model.UndoSort, enabled: !model.Busy));
                if (model.SortState.Kind == SortKind.Queue)
                {
                    if (model.QueueFinished) buttons.Add(Ui.Button("Sort Another", model.SortAnother, primary: true, enabled: !model.Busy));
                    else buttons.Add(Ui.Button("Start sorting", model.StartQueue, primary: true, enabled: model.CanStartQueue));
                }
                else
                {
                    buttons.Add(Ui.Button("Preview", model.Preview, enabled: !model.Busy && model.Folder != null));
                    buttons.Add(Ui.Button("Move files", model.MoveFiles, primary: true, enabled: model.CanMove));
                }
            }
            else
            {
                buttons.Add(Ui.Button("Undo last", model.UndoCompare, enabled: !model.Busy));
                buttons.Add(Ui.Button("Compare", model.Compare, enabled: !model.Busy && model.CompareFolders.Count > 0));
                buttons.Add(Ui.Button("Move extras to Duplicates", model.MoveExtras, primary: true, enabled: model.CanMoveExtras));
            }
            foreach (Button b in buttons) b.Padding = new Thickness(16, 7, 16, 7);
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
