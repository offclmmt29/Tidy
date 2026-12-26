using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>
    /// The page of the Rename tab: a message at the top, the five rules, a summary line and the old / new name list.
    /// It is built once, so typing in a rule box is never interrupted; only the list below is drawn again.
    /// </summary>
    public sealed class RenameView : Grid
    {
        static AppModel Model => AppModel.Shared;
        const int ShownRows = 200;

        readonly ScrollViewer scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        readonly StackPanel stack = new StackPanel { Margin = new Thickness(16, 14, 16, 18) };
        readonly ContentControl empty = new ContentControl();
        readonly StackPanel notice = new StackPanel();
        readonly StackPanel head = new StackPanel();
        readonly StackPanel preview = new StackPanel();
        readonly List<Action> cardRefresh = new List<Action>();
        readonly DispatcherTimer typing;
        int rulesSeen = -1;
        bool loading;

        public RenameView()
        {
            Background = Theme.Brush(Theme.Bg);
            scroll.Content = stack;
            Children.Add(scroll);
            Children.Add(empty);
            stack.Children.Add(notice);
            stack.Children.Add(head);
            stack.Children.Add(BuildRules());
            stack.Children.Add(preview);
            typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            typing.Tick += (s, e) => { typing.Stop(); Model.RulesChanged(); };
            Model.PreviewChanged += () => { DrawPreview(); };
        }

        // ---------- the rules ----------

        FrameworkElement BuildRules()
        {
            var g = new Grid { Margin = new Thickness(0, 4, 0, 12) };
            for (int i = 0; i < 5; i++) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var R = Model.Rules;
            Func<RenameRules> r = () => Model.Rules;

            var cards = new[]
            {
                Card("Replace", () => r().ReplaceOn, v => r().ReplaceOn = v,
                    Field("Find", "e.g. IMG_", () => r().Find, v => { r().Find = v; r().ReplaceOn = true; }),
                    Field("Replace with", "(nothing)", () => r().With, v => { r().With = v; r().ReplaceOn = true; }),
                    Check("Match case", () => r().MatchCase, v => { r().MatchCase = v; r().ReplaceOn = true; })),
                Card("Case", () => r().CaseOn, v => r().CaseOn = v,
                    Labeled("Change to", Segments(new[] { "lower", "UPPER", "Title", "Sentence" }, () => (int)r().Case, i => { r().Case = (CaseMode)i; r().CaseOn = true; }, 2))),
                Card("Remove", () => r().RemoveOn, v => r().RemoveOn = v,
                    Field("First characters", "0", () => r().First == 0 ? "" : r().First.ToString(), v => { r().First = Num(v); r().RemoveOn = true; }, true),
                    Field("Last characters", "0", () => r().Last == 0 ? "" : r().Last.ToString(), v => { r().Last = Num(v); r().RemoveOn = true; }, true),
                    Field("These characters", "e.g. ()_", () => r().Chars, v => { r().Chars = v; r().RemoveOn = true; })),
                Card("Add", () => r().AddOn, v => r().AddOn = v,
                    Field("Before the name", "e.g. Holiday ", () => r().Before, v => { r().Before = v; r().AddOn = true; }),
                    Field("After the name", "e.g. _final", () => r().After, v => { r().After = v; r().AddOn = true; })),
                Card("Number", () => r().NumberOn, v => r().NumberOn = v,
                    Field("Start at", "1", () => r().Start.ToString(), v => { r().Start = v.Length == 0 ? 1 : Num(v); r().NumberOn = true; }, true),
                    Field("Digits", "2", () => r().Digits.ToString(), v => { r().Digits = Math.Max(1, Math.Min(6, v.Length == 0 ? 2 : Num(v))); r().NumberOn = true; }, true),
                    Labeled("Put it", Segments(new[] { "After", "Before" }, () => r().NumberBefore ? 1 : 0, i => { r().NumberBefore = i == 1; r().NumberOn = true; }, 2)),
                    Labeled("Number in order of", Segments(new[] { "Name", "Date" }, () => r().ByDate ? 1 : 0, i => { r().ByDate = i == 1; r().NumberOn = true; }, 2)),
                    Check("Start again in each folder", () => r().Restart, v => { r().Restart = v; r().NumberOn = true; })),
            };
            for (int i = 0; i < cards.Length; i++)
            {
                cards[i].Margin = new Thickness(i == 0 ? 0 : 4, 0, i == cards.Length - 1 ? 0 : 4, 0);
                Grid.SetColumn(cards[i], i);
                g.Children.Add(cards[i]);
            }
            return g;
        }

        static int Num(string s) { int n; return int.TryParse(s.Trim(), out n) ? Math.Max(0, Math.Min(999999, n)) : 0; }

        Border Card(string title, Func<bool> on, Action<bool> setOn, params FrameworkElement[] body)
        {
            var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center };
            var tickHolder = new Grid();
            box.Child = tickHolder;
            var header = Ui.Row(8, box, Ui.Text(title, 14, Theme.Ink, FontWeights.SemiBold));
            header.Cursor = Cursors.Hand;
            header.Background = Brushes.Transparent;
            header.Margin = new Thickness(0, 0, 0, 8);
            var fields = Ui.Column(8, body.Cast<UIElement>().ToArray());
            var card = new Border
            {
                Background = Theme.Brush(Theme.Card), BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 12),
                Child = Ui.Column(0, header, fields),
            };
            Action refresh = () =>
            {
                bool v = on();
                box.BorderBrush = Theme.Brush(v ? Theme.Blue : Theme.Mute);
                box.Background = v ? Theme.Brush(Theme.Blue) : Brushes.Transparent;
                tickHolder.Children.Clear();
                if (v) { var t = Ui.Icon("\uE73E", 11, Colors.White); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; tickHolder.Children.Add(t); }
                fields.Opacity = v ? 1 : 0.55;
            };
            cardRefresh.Add(refresh);
            header.MouseLeftButtonUp += (s, e) => { setOn(!on()); refresh(); Model.RulesChanged(); };
            card.Tag = refresh;
            refresh();
            return card;
        }

        void RefreshCards() { foreach (var r in cardRefresh) r(); }

        readonly List<(TextBox box, Func<string> get)> boxes = new List<(TextBox, Func<string>)>();
        readonly List<Action> segRefresh = new List<Action>();
        readonly List<Action> checkRefresh = new List<Action>();

        FrameworkElement Field(string label, string hint, Func<string> get, Action<string> set, bool number = false)
        {
            var tb = new TextBox { Tag = hint, Text = get(), Height = 30, Padding = new Thickness(8, 4, 8, 4) };
            if (number) tb.MaxLength = 6;
            tb.TextChanged += (s, e) =>
            {
                if (loading) return;   // set from the code, not typed
                string v = tb.Text;
                if (number && v.Any(ch => ch < '0' || ch > '9')) { v = new string(v.Where(char.IsDigit).ToArray()); tb.Text = v; tb.CaretIndex = v.Length; return; }
                set(v);
                RefreshCards();
                typing.Stop(); typing.Start();
            };
            boxes.Add((tb, get));
            return Labeled(label, tb);
        }

        FrameworkElement Check(string label, Func<bool> get, Action<bool> set)
        {
            var box = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center };
            var holder = new Grid(); box.Child = holder;
            var row = Ui.Row(8, box, Ui.Text(label, 12.5, Theme.Ink, wrap: true));
            row.Cursor = Cursors.Hand; row.Background = Brushes.Transparent;
            Action refresh = () =>
            {
                bool v = get();
                box.BorderBrush = Theme.Brush(v ? Theme.Blue : Theme.Mute);
                box.Background = v ? Theme.Brush(Theme.Blue) : Brushes.Transparent;
                holder.Children.Clear();
                if (v) { var t = Ui.Icon("\uE73E", 9, Colors.White); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; holder.Children.Add(t); }
            };
            checkRefresh.Add(refresh);
            row.MouseLeftButtonUp += (s, e) => { set(!get()); refresh(); RefreshCards(); Model.RulesChanged(); };
            refresh();
            return row;
        }

        FrameworkElement Segments(string[] names, Func<int> get, Action<int> set, int perRow)
        {
            string group = Guid.NewGuid().ToString("N");
            var panel = new WrapPanel();
            var buttons = new List<RadioButton>();
            bool setting = false;
            for (int i = 0; i < names.Length; i++)
            {
                int index = i;
                var b = new RadioButton { Content = names[i], GroupName = group, Style = (Style)Application.Current.Resources["Segment"], Padding = new Thickness(7, 0, 7, 0), MinWidth = 44 };
                b.Checked += (s, e) => { if (setting) return; set(index); RefreshCards(); Model.RulesChanged(); };
                buttons.Add(b);
                panel.Children.Add(b);
            }
            Action refresh = () => { setting = true; for (int i = 0; i < buttons.Count; i++) buttons[i].IsChecked = i == get(); setting = false; };
            segRefresh.Add(refresh);
            refresh();
            return new Border { Background = Theme.Brush(Theme.Bg), BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(1), Child = panel };
        }

        static FrameworkElement Labeled(string label, FrameworkElement inner)
        {
            var l = Ui.Text(label, 12, Theme.Mute);
            l.Margin = new Thickness(0, 0, 0, 3);
            return Ui.Column(0, l, inner);
        }

        // ---------- drawing ----------

        /// <summary>Called when the model changed. Rebuilds the message, the heading and the list; the rule boxes keep what is typed.</summary>
        public void Sync()
        {
            bool none = Model.RenameFolders.Count == 0;
            empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
            scroll.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
            if (none)
            {
                var msg = Ui.EmptyMessage("Rename files in bulk", "Add a folder, switch on the rules you want, and Tidy shows the old and new name of every file first. Nothing is renamed until you press Rename, and Undo puts the old names back.");
                var b = Ui.Button("Choose a folder…", Model.Choose, primary: true, enabled: !Model.Busy);
                b.HorizontalAlignment = HorizontalAlignment.Center; b.Padding = new Thickness(22, 9, 22, 9); b.Margin = new Thickness(0, 14, 0, 0);
                var hint = Ui.Text("Or drop one or more folders here.", 13, Theme.Mute);
                hint.HorizontalAlignment = HorizontalAlignment.Center; hint.Margin = new Thickness(0, 10, 0, 0);
                var col = (Panel)msg;
                col.Children.Add(b); col.Children.Add(hint);
                var holder = new StackPanel { Margin = new Thickness(16, 14, 16, 0) };
                var nb = BuildNotice();
                if (nb != null) holder.Children.Add(nb);
                holder.Children.Add(msg);
                empty.Content = holder;
                return;
            }
            if (rulesSeen != Model.RulesVersion)
            {
                rulesSeen = Model.RulesVersion;
                loading = true;
                foreach (var (box, get) in boxes) if (box.Text != get()) { box.Text = get(); }
                loading = false;
                foreach (var r in segRefresh) r();
                foreach (var r in checkRefresh) r();
                RefreshCards();
            }
            DrawNotice();
            DrawHead();
            DrawPreview();
        }

        FrameworkElement BuildNotice()
        {
            var n = Model.Notice;
            if (n == null) return null;
            Color c = n.Kind == NoticeKind.Done || n.Kind == NoticeKind.Undone ? Theme.Green : n.Kind == NoticeKind.Info ? Theme.Blue : n.Kind == NoticeKind.Problem ? Theme.Warn : Theme.Amber;
            var texts = Ui.Column(2, Ui.Text(n.Title, 14.5, Theme.Ink, FontWeights.SemiBold), Ui.Text(n.Body ?? "", 12.5, Theme.Mute, wrap: true));
            foreach (var l in n.Lines) { var t = Ui.Text(l, 12.5, Theme.Ink, wrap: true); t.Margin = new Thickness(0, 1, 0, 0); texts.Children.Add(t); }
            var buttons = new List<UIElement>();
            if (n.CanContinue) buttons.Add(Ui.Button("Continue", Model.RenameContinue, primary: true, enabled: !Model.Busy));
            if (n.CanTryAgain) buttons.Add(Ui.Button("Try again", Model.RenameTryAgain, enabled: !Model.Busy));
            if (n.CanUndo) buttons.Add(Ui.Button("Undo", Model.UndoRename, enabled: !Model.Busy));
            buttons.Add(Ui.Button("Got it", Model.DismissNotice));
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(texts);
            var bs = Ui.Row(8, buttons.ToArray()); bs.VerticalAlignment = VerticalAlignment.Top; bs.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(bs, 1); row.Children.Add(bs);
            return new Border
            {
                Child = row, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 12),
                Background = Theme.Brush(c, 0.13), BorderBrush = Theme.Brush(c, 0.45), BorderThickness = new Thickness(1),
            };
        }

        void DrawNotice()
        {
            notice.Children.Clear();
            var b = BuildNotice();
            if (b != null) notice.Children.Add(b);
        }

        void DrawHead()
        {
            head.Children.Clear();
            var rows = Model.RenameRows;
            var title = Ui.Text(Model.RenameScanning ? "Looking at the files…" : Fmt.Plural(rows.Count, "file"), 22, Theme.Ink, FontWeights.Bold);
            string where = string.Join(", ", Model.RenameFolders.Select(Fmt.Name)) + (Model.IncludeSubRename ? ", subfolders included." : ". Subfolders are left out.");
            head.Children.Add(title);
            head.Children.Add(Ui.Text("in " + where, 12.5, Theme.Mute, wrap: true));
        }

        void DrawPreview()
        {
            preview.Children.Clear();
            var m = Model;
            var rows = m.RenameRows;
            var rules = m.Rules;
            var live = rows.Where(r => r.WillRename).ToList();
            var skipped = rows.Where(r => r.On && r.State == RowState.Skipped).ToList();
            int same = rows.Count(r => r.On && r.State == RowState.Same);

            preview.Children.Add(Ui.Text("Switch on the rules you want. They run together, top to bottom: Replace, Case, Remove, Add, Number. The extension (.jpg, .pdf) never changes. Untick a file to leave it alone. Windows file name rules apply.", 12.5, Theme.Mute, wrap: true));
            ((TextBlock)preview.Children[0]).Margin = new Thickness(2, 0, 0, 8);

            string sum;
            if (m.RenameScanning) sum = "Looking at the files…";
            else if (!rules.Any) sum = "Switch on a rule to see the new names.";
            else if (live.Count == 0 && skipped.Count == 0)
            {
                if (rules.NumberOfRulesOn == 1 && rules.ReplaceOn && !string.IsNullOrEmpty(rules.Find) && m.PlanInfo.FindMatches == 0) sum = "No file name contains “" + rules.Find + "”.";
                else if (rules.NumberOfRulesOn == 1 && rules.ReplaceOn && string.IsNullOrEmpty(rules.Find)) sum = "Type what to find.";
                else sum = "These rules would not change any name.";
            }
            else sum = $"{live.Count:N0} will change · {same:N0} unchanged" + (skipped.Count > 0 ? $" · {skipped.Count:N0} skipped" : "");
            var s = Ui.Text(sum, 13.5, Theme.Ink, FontWeights.SemiBold);
            s.Margin = new Thickness(2, 0, 0, 10);
            preview.Children.Add(s);

            // messages about what was adjusted or skipped
            var lines = new List<string>();
            int fixN = rows.Count(r => r.On && r.Fixed && r.State == RowState.Ready), numN = rows.Count(r => r.On && r.Numbered > 0);
            if (fixN > 0) lines.Add($"{Fmt.Plural(fixN, "name had", "names had")} characters Windows does not allow (: ? / \\ * \" < > |). They were replaced with -.");
            if (numN > 0) lines.Add($"{Fmt.Plural(numN, "name was", "names were")} already taken, so (1), (2) was added. Nothing is overwritten.");
            foreach (var r in skipped.Take(5)) lines.Add($"{Short(r.OldName)}: {Explain(r.Why)}, so it is skipped.");
            if (skipped.Count > 5) lines.Add($"and {skipped.Count - 5} more skipped.");
            if (lines.Count > 0)
            {
                var warn = Ui.Column(2, Ui.Text(skipped.Count > 0 ? (skipped.Count == 1 ? "1 file will be skipped" : $"{skipped.Count} files will be skipped") : "Names were adjusted", 14, Theme.Ink, FontWeights.SemiBold));
                foreach (var l in lines) warn.Children.Add(Ui.Text(l, 12.5, Theme.Mute, wrap: true));
                preview.Children.Add(new Border { Child = warn, Padding = new Thickness(14, 10, 14, 10), CornerRadius = new CornerRadius(10), Margin = new Thickness(0, 0, 0, 10),
                    Background = Theme.Brush(Theme.Amber, 0.12), BorderBrush = Theme.Brush(Theme.Amber, 0.45), BorderThickness = new Thickness(1) });
            }

            // the list
            var table = new StackPanel();
            var headerRow = Row(HeaderBox(rows), Ui.Text("Old name", 12.5, Theme.Mute, FontWeights.SemiBold), Ui.Text("New name", 12.5, Theme.Mute, FontWeights.SemiBold), Ui.Text("Status", 12.5, Theme.Mute, FontWeights.SemiBold));
            headerRow.Background = Theme.Brush(Theme.Bar);
            table.Children.Add(headerRow);
            foreach (var r in rows.Take(ShownRows)) table.Children.Add(RowFor(r));
            if (rows.Count > ShownRows)
            {
                var more = Ui.Text($"Showing the first {ShownRows} of {rows.Count:N0} files. All of them are renamed by the rules, not only these.", 12.5, Theme.Mute, wrap: true);
                more.Margin = new Thickness(12, 8, 12, 8);
                table.Children.Add(more);
            }
            preview.Children.Add(new Border { Child = table, Background = Theme.Brush(Theme.Card), BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), ClipToBounds = true });
        }

        static string Short(string n) => n.Length > 40 ? n.Substring(0, 37) + "…" : n;

        static string Explain(string why)
        {
            switch (why)
            {
                case "Empty name": return "it would end up with no name";
                case "Reserved Windows name": return "the new name is reserved by Windows (CON, NUL, COM1…)";
                case "Name too long": return "the new name would be over " + RenamePlanner.MaxName + " characters";
                default: return why != null && why.StartsWith("Full path") ? "the full path would be over " + RenamePlanner.MaxPath + " characters" : (why ?? "it can't be renamed").ToLowerInvariant();
            }
        }

        FrameworkElement Tick(bool on, bool enabled, Action click)
        {
            var box = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, Background = Brushes.Transparent,
                BorderBrush = Theme.Brush(on ? Theme.Blue : Theme.Mute) };
            if (on) { box.Background = Theme.Brush(Theme.Blue); var t = Ui.Icon("\uE73E", 11, Colors.White); t.HorizontalAlignment = HorizontalAlignment.Center; box.Child = t; }
            box.Opacity = enabled ? 1 : 0.35;
            if (enabled) { box.Cursor = Cursors.Hand; box.MouseLeftButtonUp += (s, e) => click(); }
            return box;
        }

        FrameworkElement HeaderBox(List<RenameRow> rows)
        {
            bool all = rows.Count > 0 && rows.All(r => r.On);
            return Tick(all, rows.Count > 0, () => { bool v = !all; foreach (var r in rows) r.On = v; Model.RulesChanged(); });
        }

        static Grid Row(FrameworkElement tick, params FrameworkElement[] cells)
        {
            var g = new Grid { Margin = new Thickness(0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            tick.HorizontalAlignment = HorizontalAlignment.Center;
            g.Children.Add(tick);
            for (int i = 0; i < cells.Length; i++) { cells[i].Margin = new Thickness(0, 8, 10, 8); cells[i].VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(cells[i], i + 1); g.Children.Add(cells[i]); }
            return g;
        }

        FrameworkElement RowFor(RenameRow r)
        {
            bool canTick = r.State == RowState.Ready;
            var old = Ui.Text(r.OldName, 13.5, Theme.Ink, maxLines: 1);
            old.TextTrimming = TextTrimming.CharacterEllipsis; old.ToolTip = r.OldName;
            var where = Ui.Text(r.Where, 11.5, Theme.Mute, maxLines: 1);
            where.TextTrimming = TextTrimming.CharacterEllipsis;
            var oldCol = Ui.Column(0, old, where);
            string newText = r.State == RowState.Skipped ? "—" : r.State == RowState.Same ? "(same)" : r.NewName;
            var nn = Ui.Text(newText, 13.5, r.State == RowState.Ready ? Theme.Ink : Theme.Mute, r.State == RowState.Ready ? FontWeights.SemiBold : (FontWeight?)null, maxLines: 1);
            nn.TextTrimming = TextTrimming.CharacterEllipsis; nn.ToolTip = r.NewName;
            var status = Ui.Column(1, StatusPill(r));
            string note = r.State == RowState.Skipped ? r.Why : r.Note;
            if (!string.IsNullOrEmpty(note)) { var t = Ui.Text(note, 11.5, Theme.Mute, maxLines: 1); t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = note; status.Children.Add(t); }
            var row = Row(Tick(r.On && canTick, canTick, () => { r.On = !r.On; Model.RulesChanged(); }), oldCol, nn, status);
            if (!r.On && canTick) { oldCol.Opacity = 0.55; nn.Opacity = 0.55; }
            row.Margin = new Thickness(0);
            var line = new Border { BorderBrush = Theme.Brush(Theme.Line, 0.6), BorderThickness = new Thickness(0, 1, 0, 0), Child = row };
            return line;
        }

        static FrameworkElement StatusPill(RenameRow r)
        {
            if (!r.On && r.State == RowState.Ready) return Ui.Pill("Left out", Theme.Mute, Theme.ButtonBg);
            if (r.State == RowState.Skipped) return Ui.Pill("Skipped", Theme.Warn, Theme.Alpha(Theme.Warn, 0.2));
            if (r.State == RowState.Same) return Ui.Pill("No change", Theme.Mute, Theme.ButtonBg);
            if (r.Fixed) return Ui.Pill("Fixed", Theme.Amber, Theme.Alpha(Theme.Amber, 0.2));
            if (r.Numbered > 0) return Ui.Pill("Numbered", Theme.Blue, Theme.Alpha(Theme.Blue, 0.2));
            if (r.TwoStep) return Ui.Pill("Two steps", Theme.Blue, Theme.Alpha(Theme.Blue, 0.2));
            return Ui.Pill("Ready", Theme.GreenText, Theme.Alpha(Theme.Green, 0.22));
        }
    }
}
