using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tidy.Core;

namespace Tidy.UI
{
    /// <summary>
    /// Settings: shows the version and updates Tidy from the GitHub releases. Nothing is checked or
    /// installed until the buttons are clicked, and installing waits while Tidy is moving files.
    /// </summary>
    public sealed class SettingsWindow : Window
    {
        public enum Stage { Idle, Checking, UpToDate, Available, Downloading, Installing, Failed }

        readonly AppModel model = AppModel.Shared;
        readonly Border body = new Border();
        public Stage Current { get; private set; } = Stage.Idle;
        public ReleaseInfo Release { get; private set; }
        public string Message { get; private set; } = "";
        Button action;
        double progress;
        bool cancel;
        public Func<string> UpdateFolder = () => Path.Combine(Path.GetTempPath(), "TidyUpdate");
        /// <summary>Set by tests so the window doesn't close the app when installing.</summary>
        public bool DryRunInstall;
        /// <summary>True while Tidy is moving files. Tests can replace it.</summary>
        public Func<bool> IsBusy;
        public bool InstallFinished { get; private set; }
        public string InstalledPath { get; private set; }

        public SettingsWindow(Window owner)
        {
            IsBusy = () => model.Busy;
            Title = "Settings";
            Width = 480;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            if (owner != null) { Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; }
            Background = Theme.Brush(Theme.Bg);
            Foreground = Theme.Brush(Theme.Ink);
            FontFamily = Theme.Font;
            FontSize = 13;
            UseLayoutRounding = true;
            try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(typeof(MainWindow).Assembly.GetManifestResourceStream("Tidy.ico")); } catch { }
            body.Padding = new Thickness(24, 20, 24, 22);
            Content = body;
            SourceInitialized += (s, e) => Shell.DarkTitleBar(this, Theme.Bar);
            Closing += (s, e) =>
            {
                if (Current == Stage.Installing) { e.Cancel = true; return; }
                cancel = true;
            };
            model.Changed += OnModelChanged;
            Closed += (s, e) => model.Changed -= OnModelChanged;
            Render();
        }

        void OnModelChanged(bool content) { if (IsLoaded || IsVisible) Render(); }

        void Set(Stage stage, string message = "")
        {
            Current = stage;
            Message = message;
            Render();
        }

        // ---------- What the buttons do ----------

        public async Task CheckAsync()
        {
            if (Current == Stage.Checking || Current == Stage.Downloading || Current == Stage.Installing) return;
            Set(Stage.Checking);
            try
            {
                var latest = await Task.Run(() => Updater.CheckOnline());
                if (latest == null) { Release = null; Set(Stage.UpToDate, "No Windows release was found on GitHub yet."); return; }
                Release = latest;
                if (latest.Version > Updater.Current) Set(Stage.Available);
                else Set(Stage.UpToDate);
            }
            catch (UpdateException e) { Set(Stage.Failed, e.Message); }
            catch (Exception e) { App.Log("update check: " + e); Set(Stage.Failed, "Something went wrong while checking: " + e.Message); }
        }

        /// <summary>Downloads, checks and installs the release, then reopens Tidy. Only runs from the Install update button.</summary>
        public async Task InstallAsync()
        {
            if (Current != Stage.Available || Release == null) return;
            if (IsBusy()) { Set(Stage.Available); return; } // the button is off while Tidy is busy; this is the backstop
            cancel = false;
            progress = 0;
            Set(Stage.Downloading);
            string file;
            try
            {
                var rel = Release;
                string folder = UpdateFolder();
                file = await Task.Run(() => Updater.Download(rel, folder, p => { progress = p; Dispatcher.BeginInvoke(new Action(Render)); }, () => cancel));
            }
            catch (UpdateException e) { Set(cancel ? Stage.Available : Stage.Failed, cancel ? "" : e.Message); return; }
            catch (Exception e) { App.Log("update download: " + e); Set(Stage.Failed, "Something went wrong while downloading: " + e.Message); return; }

            if (cancel) // Settings was closed just as the download finished: don't install behind the person's back
            {
                try { File.Delete(file); } catch { }
                Set(Stage.Available);
                return;
            }
            // The person may have started a move while the download ran: wait for it, don't cut it off.
            if (IsBusy())
            {
                try { File.Delete(file); } catch { }
                Set(Stage.Available, "Tidy started working on your files while the update downloaded, so nothing was installed. Click Install update again when it's finished.");
                return;
            }
            Set(Stage.Installing);
            try
            {
                string target = InstalledPath ?? Updater.CurrentExe;
                InstalledPath = target;
                Updater.Swap(file, target);
                try { File.Delete(file); } catch { }
            }
            catch (UpdateException e) { Set(Stage.Failed, e.Message); return; }
            catch (Exception e) { App.Log("update install: " + e); Set(Stage.Failed, "Something went wrong while installing: " + e.Message); return; }

            InstallFinished = true;
            if (DryRunInstall) { Set(Stage.Idle); return; }
            try
            {
                Process.Start(new ProcessStartInfo(InstalledPath, "--after-update") { UseShellExecute = false });
                Application.Current.Shutdown();
            }
            catch (Exception e)
            {
                App.Log("update relaunch: " + e);
                Set(Stage.Failed, "The update is installed, but Tidy couldn't reopen itself. Close Tidy and open it again.");
            }
        }

        public void Refresh() { Render(); }

        /// <summary>For tests: install to a different file than the running exe.</summary>
        public void SetInstallTarget(string path) { InstalledPath = path; }

        // ---------- Drawing ----------

        void Render()
        {
            bool busy = IsBusy();

            var card = new Border
            {
                Background = Theme.Brush(Theme.Card),
                BorderBrush = Theme.Brush(Theme.Line),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(16, 14, 16, 16),
            };
            var inner = new List<UIElement>();
            inner.Add(Ui.Text("Updates", 15, Theme.Ink, FontWeights.SemiBold));
            inner.Add(Ui.Text("You have Tidy " + Updater.Current, 13.5, Theme.Mute));

            switch (Current)
            {
                case Stage.Idle:
                    inner.Add(Ui.Text("Updates are only checked when you click the button.", 12.5, Theme.Mute, wrap: true));
                    break;
                case Stage.Checking:
                    inner.Add(Ui.Row(10, Ui.Spinner(16), Ui.Text("Looking for a newer version…", 13.5, Theme.Mute)));
                    break;
                case Stage.UpToDate:
                    inner.Add(IconLine("\uE73E", Theme.GreenText, Message.Length > 0 ? Message : "Tidy is up to date."));
                    break;
                case Stage.Available:
                    inner.Add(Ui.Text("Tidy " + Release.Version + " is available.", 13.5, Theme.Ink, FontWeights.Medium, wrap: true));
                    if (Message.Length > 0) inner.Add(Ui.Text(Message, 12.5, Theme.Mute, wrap: true));
                    if (busy) inner.Add(Ui.Text("Tidy is working on your files right now. You can install once it has finished.", 12.5, Theme.Warn, wrap: true));
                    else inner.Add(Ui.Text("Tidy will download it, check it, replace this version and reopen.", 12.5, Theme.Mute, wrap: true));
                    break;
                case Stage.Downloading:
                    inner.Add(Ui.Text("Downloading Tidy " + Release.Version + "…", 13.5, Theme.Ink));
                    inner.Add(new ProgressBar { Height = 8, Minimum = 0, Maximum = 1, Value = progress, Foreground = Theme.Brush(Theme.Blue), Background = Theme.Brush(Theme.Line), BorderThickness = new Thickness(0) });
                    break;
                case Stage.Installing:
                    inner.Add(Ui.Row(10, Ui.Spinner(16), Ui.Text("Installing. Tidy will reopen in a moment…", 13.5, Theme.Mute)));
                    break;
                case Stage.Failed:
                    inner.Add(IconLine("\uE783", Theme.Warn, Message));
                    break;
            }

            Button primary;
            if (Current == Stage.Available || (Current == Stage.Downloading) || Current == Stage.Installing)
            {
                primary = Ui.Button(Current == Stage.Available ? "Install update" : "Installing…", () => { var _ = InstallAsync(); }, primary: true, enabled: Current == Stage.Available && !busy);
            }
            else
            {
                primary = Ui.Button(Current == Stage.Failed ? "Try again" : "Check for updates", () => { var _ = CheckAsync(); }, enabled: Current != Stage.Checking);
            }
            primary.Padding = new Thickness(16, 7, 16, 7);
            primary.HorizontalAlignment = HorizontalAlignment.Left;
            action = primary;
            inner.Add(primary);
            card.Child = Ui.Column(10, inner.ToArray());

            var close = Ui.Button("Close", Close, enabled: Current != Stage.Installing);
            close.Padding = new Thickness(16, 7, 16, 7);
            close.HorizontalAlignment = HorizontalAlignment.Right;
            body.Child = Ui.Column(14, Ui.Text("Settings", 20, Theme.Ink, FontWeights.Bold), card, close);
        }

        /// <summary>An icon with text beside it that wraps inside the card.</summary>
        static FrameworkElement IconLine(string glyph, Color color, string text)
        {
            var line = new DockPanel();
            var icon = Ui.Icon(glyph, 14, color);
            icon.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(icon, Dock.Left);
            line.Children.Add(icon);
            line.Children.Add(Ui.Text(text, 13.5, Theme.Ink, wrap: true));
            return line;
        }

        /// <summary>The main button's text and state, for the window checks.</summary>
        public string ActionLabel => action?.Content as string;
        public bool ActionEnabled => action != null && action.IsEnabled;
        public void ClickAction() { action?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    }
}
