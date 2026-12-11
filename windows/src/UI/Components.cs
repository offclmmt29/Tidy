using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Tidy.UI
{
    /// <summary>Small building blocks, matching the Mac app's look.</summary>
    public static class Ui
    {
        public static TextBlock Text(string text, double size, Color color, FontWeight? weight = null, bool wrap = false, int maxLines = 0)
        {
            var t = new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = Theme.Brush(color),
                FontWeight = weight ?? FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = wrap || maxLines > 1 ? TextWrapping.Wrap : TextWrapping.NoWrap,
            };
            if (maxLines > 1)
            {
                double line = Math.Ceiling(size * 1.36);
                t.LineHeight = line;
                t.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
                t.MaxHeight = line * maxLines;
            }
            return t;
        }

        public static TextBlock Icon(string glyph, double size, Color color) => new TextBlock
        {
            Text = glyph,
            FontFamily = Theme.Icons,
            FontSize = size,
            Foreground = Theme.Brush(color),
            VerticalAlignment = VerticalAlignment.Center,
        };

        public static Button Button(string title, Action action, bool primary = false, bool enabled = true)
        {
            var b = new Button { Content = title, IsEnabled = enabled };
            if (primary) b.Style = (Style)Application.Current.Resources["Primary"];
            b.Click += (s, e) => action();
            return b;
        }

        public static Button Link(string title, Action action, double size = 13)
        {
            var b = new Button { Content = title, FontSize = size, Style = (Style)Application.Current.Resources["Link"] };
            b.Click += (s, e) => action();
            return b;
        }

        public static Button Plain(UIElement content, Action action, string tip = null)
        {
            var b = new Button { Content = content, Style = (Style)Application.Current.Resources["Plain"] };
            if (tip != null) b.ToolTip = tip;
            b.Click += (s, e) => action();
            return b;
        }

        public static StackPanel Row(double spacing, params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            for (int i = 0; i < items.Length; i++)
            {
                if (items[i] == null) continue;
                if (items[i] is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(spacing, fe.Margin.Top, fe.Margin.Right, fe.Margin.Bottom);
                if (items[i] is FrameworkElement f2 && f2.VerticalAlignment == VerticalAlignment.Stretch) f2.VerticalAlignment = VerticalAlignment.Center;
                p.Children.Add(items[i]);
            }
            return p;
        }

        public static StackPanel Column(double spacing, params UIElement[] items)
        {
            var p = new StackPanel { Orientation = Orientation.Vertical };
            foreach (var item in items)
            {
                if (item == null) continue;
                if (item is FrameworkElement fe && p.Children.Count > 0) fe.Margin = new Thickness(fe.Margin.Left, spacing, fe.Margin.Right, fe.Margin.Bottom);
                p.Children.Add(item);
            }
            return p;
        }

        public static Border Capsule(UIElement child, Color fill, Color? stroke = null, Thickness? padding = null) => new Border
        {
            Child = child,
            Background = Theme.Brush(fill),
            BorderBrush = stroke.HasValue ? Theme.Brush(stroke.Value) : null,
            BorderThickness = new Thickness(stroke.HasValue ? 1 : 0),
            CornerRadius = new CornerRadius(20),
            Padding = padding ?? new Thickness(9, 2, 9, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };

        public static Border Pill(string text, Color fg, Color bg) =>
            Capsule(Text(text, 12, fg, FontWeights.Medium), bg);

        /// <summary>"→ Images" in the folder's colour.</summary>
        public static Border DestinationTag(string category, bool arrow = true)
        {
            var c = Theme.ForCategory(category);
            return Capsule(Text((arrow ? "→ " : "") + category, 12, Theme.Alpha(c, 0.95), FontWeights.Medium), Theme.Alpha(c, 0.16), Theme.Alpha(c, 0.45));
        }

        public static StackPanel Stat(string value, string label) => Column(1,
            Text(value, 17, Theme.Ink, FontWeights.Bold),
            Text(label, 12, Theme.Mute));

        /// <summary>A count card that looks like a little folder ("drawer").</summary>
        public static FrameworkElement Drawer(int count, string label, Color color)
        {
            var box = new Border
            {
                Width = 128,
                MinHeight = 72,
                Background = Theme.Brush(color, 0.14),
                BorderBrush = Theme.Brush(color, 0.4),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Child = Column(2, Text(count.ToString(), 22, Theme.Ink, FontWeights.Bold), Text(label, 12.5, Theme.Mute, maxLines: 2)),
            };
            var tab = new Border { Width = 38, Height = 6, CornerRadius = new CornerRadius(3), Background = Theme.Brush(color, 0.6), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0) };
            var g = new Grid { Margin = new Thickness(0, 0, 12, 12) };
            box.Margin = new Thickness(0, 5, 0, 0);
            g.Children.Add(box);
            g.Children.Add(tab);
            return g;
        }

        /// <summary>The small green "Done" bar shown at the top after moving files.</summary>
        public static Border OkBar(string title, string subtitle, params UIElement[] actions)
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var tick = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
            tick.Children.Add(new Ellipse { Fill = Theme.Brush(Theme.Green) });
            var check = Icon("\uE73E", 12, Colors.White);
            check.FontWeight = FontWeights.Bold;
            check.HorizontalAlignment = HorizontalAlignment.Center;
            tick.Children.Add(check);
            g.Children.Add(tick);
            var texts = Column(1, Text(title, 14.5, Theme.Ink, FontWeights.SemiBold), Text(subtitle, 12.5, Theme.Mute, wrap: true));
            texts.Margin = new Thickness(12, 0, 8, 0);
            texts.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            var buttons = Row(8, actions);
            buttons.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(buttons, 2);
            g.Children.Add(buttons);
            return new Border
            {
                Child = g,
                Padding = new Thickness(14, 10, 14, 10),
                CornerRadius = new CornerRadius(10),
                Background = Theme.Brush(Theme.Green, 0.13),
                BorderBrush = Theme.Brush(Theme.Green, 0.45),
                BorderThickness = new Thickness(1),
            };
        }

        public static FrameworkElement EmptyMessage(string title, string detail)
        {
            var t = Text(title, 19, Theme.Ink, FontWeights.Bold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            var d = Text(detail, 14, Theme.Mute, wrap: true);
            d.TextAlignment = TextAlignment.Center;
            d.MaxWidth = 620;
            d.HorizontalAlignment = HorizontalAlignment.Center;
            var col = Column(8, t, d);
            col.Margin = new Thickness(0, 70, 0, 0);
            col.HorizontalAlignment = HorizontalAlignment.Stretch;
            return col;
        }

        public static FrameworkElement Working(TextBlock label)
        {
            (label.Parent as Panel)?.Children.Remove(label); // the same label is reused while working
            var spin = Spinner(30);
            spin.HorizontalAlignment = HorizontalAlignment.Center;
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var col = Column(14, spin, label);
            col.Margin = new Thickness(0, 90, 0, 0);
            return col;
        }

        /// <summary>A spinning ring, like the Mac's progress spinner.</summary>
        public static FrameworkElement Spinner(double size)
        {
            double r = size / 2 - 2;
            var arc = new PathFigure { StartPoint = new Point(size / 2, 2) };
            arc.Segments.Add(new ArcSegment(new Point(size / 2 + r * Math.Sin(4.5), size / 2 - r * Math.Cos(4.5)), new Size(r, r), 0, true, SweepDirection.Clockwise, true));
            var geo = new PathGeometry();
            geo.Figures.Add(arc);
            var ring = new Ellipse { Width = size, Height = size, Stroke = Theme.Brush(Theme.Line), StrokeThickness = Math.Max(2, size / 10) };
            var path = new Path { Data = geo, Stroke = Theme.Brush(Theme.Mute), StrokeThickness = Math.Max(2, size / 10), StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Width = size, Height = size };
            var rot = new RotateTransform(0, size / 2, size / 2);
            path.RenderTransform = rot;
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.9)) { RepeatBehavior = RepeatBehavior.Forever });
            var g = new Grid { Width = size, Height = size };
            g.Children.Add(ring);
            g.Children.Add(path);
            return g;
        }

        public static ContextMenu Menu(params (string title, Action action)[] items)
        {
            var m = new ContextMenu();
            foreach (var (title, action) in items)
            {
                var mi = new MenuItem { Header = title };
                mi.Click += (s, e) => action();
                m.Items.Add(mi);
            }
            return m;
        }

        public static void OnDoubleClick(FrameworkElement e, Action action)
        {
            e.MouseLeftButtonDown += (s, a) => { if (a.ClickCount == 2) { action(); a.Handled = true; } };
        }

        /// <summary>How many cards fit across, and how wide each is (like the Mac's adaptive grid).</summary>
        public static (int cols, double width) Columns(double available, double min, double max, double spacing = 12)
        {
            int cols = Math.Max(1, (int)Math.Floor((available + spacing) / (min + spacing)));
            double w = Math.Min(max, (available - spacing * (cols - 1)) / cols);
            return (cols, Math.Floor(w));
        }

        public static FrameworkElement CardRow(IEnumerable<FrameworkElement> cards, double width)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var c in cards)
            {
                c.Width = width;
                c.VerticalAlignment = VerticalAlignment.Top;
                if (p.Children.Count > 0) c.Margin = new Thickness(12, 0, 0, 0);
                p.Children.Add(c);
            }
            return p;
        }
    }
}
