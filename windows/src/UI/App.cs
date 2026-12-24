using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Threading;

namespace Tidy.UI
{
    public sealed class App : Application
    {
        static string logPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tidy", "tidy.log");

        [STAThread]
        public static int Main(string[] args)
        {
            int i = Array.IndexOf(args, "--selftest");
            if (i >= 0)
            {
                string outFile = i + 1 < args.Length ? args[i + 1] : "selftest.txt";
                return SelfTest.Run(outFile);
            }

            i = Array.IndexOf(args, "--sleep"); // used by the tests: stays running for a few seconds, does nothing
            if (i >= 0) { System.Threading.Thread.Sleep(i + 1 < args.Length && int.TryParse(args[i + 1], out int ms) ? ms : 5000); return 0; }

            // Used after publishing: finds and downloads the newest release from the real GitHub, without signing in or installing it.
            i = Array.IndexOf(args, "--updatecheck");
            if (i >= 0 && i + 1 < args.Length)
            {
                string folder = Path.Combine(Path.GetTempPath(), "TidyUpdateCheck");
                try
                {
                    var r = Tidy.Core.Updater.CheckOnline();
                    if (r == null) throw new Exception("no release with a Tidy.exe was found");
                    string file = Tidy.Core.Updater.Download(r, folder, null);
                    File.WriteAllText(args[i + 1], $"REAL UPDATE OK: running {Tidy.Core.Updater.Current}, found {r.Version}, downloaded and verified {new FileInfo(file).Length} bytes from {r.DownloadUrl}, checksum listed: {r.Sha256 != null}");
                    File.Delete(file);
                    return 0;
                }
                catch (Exception e) { File.WriteAllText(args[i + 1], "REAL UPDATE FAILED: " + e.Message); return 1; }
            }

            string shots = null;
            i = Array.IndexOf(args, "--screenshots");
            if (i >= 0 && i + 1 < args.Length)
            {
                shots = args[i + 1];
                Directory.CreateDirectory(shots);
                logPath = Path.Combine(shots, "log.txt");
                Settings.ReadOnly = true;
            }

            if (shots == null)
            {
                // After an update the previous version is left next to this one as Tidy.exe.old: remove it.
                try
                {
                    string me = Tidy.Core.Updater.CurrentExe;
                    System.Threading.Tasks.Task.Run(() =>
                    {
                        for (int tries = 0; tries < 8; tries++)
                        {
                            Tidy.Core.Updater.CleanupOld(me); // the old copy may still be closing for a second or two
                            if (!File.Exists(me + ".old")) break;
                            System.Threading.Thread.Sleep(1500);
                        }
                    });
                }
                catch { }
            }

            var app = new App { ShutdownMode = ShutdownMode.OnMainWindowClose };
            app.Resources.MergedDictionaries.Add(Styles.Load());
            app.DispatcherUnhandledException += (s, e) =>
            {
                Log("crash: " + e.Exception);
                if (shots == null)
                {
                    MessageBox.Show("Something went wrong: " + e.Exception.Message + "\n\nNothing was deleted. Tidy will keep running.", "Tidy");
                    e.Handled = true;
                }
            };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log("fatal: " + e.ExceptionObject);

            var window = new MainWindow();
            if (args.Contains("--updatetest"))
            {
                window.Loaded += async (s, e) => await Screenshots.UpdateForReal(window);
            }
            else if (shots != null)
            {
                window.Loaded += async (s, e) => await Screenshots.Run(window, shots);
            }
            else
            {
                // Folders dropped on Tidy.exe (or passed by "Open with")
                var paths = args.Where(a => !a.StartsWith("--")).ToList();
                if (paths.Count > 0) window.Loaded += (s, e) => AppModel.Shared.HandleDrop(paths);
            }
            return app.Run(window);
        }

        public static void Log(string text)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                File.AppendAllText(logPath, DateTime.Now.ToString("s") + " " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}
