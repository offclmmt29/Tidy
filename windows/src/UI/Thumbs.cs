using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Tidy.UI
{
    /// <summary>Real previews of files (photos, videos, PDFs...) made by Windows itself, made in the background.</summary>
    public static class Thumbs
    {
        static readonly object Lock = new object();
        static readonly Dictionary<string, BitmapSource> Cache = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
        static readonly Queue<string> CacheOrder = new Queue<string>();
        static readonly HashSet<string> None = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Dictionary<string, int> Wanted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        static readonly LinkedList<(string path, int side)> Pending = new LinkedList<(string, int)>();
        static readonly Dictionary<string, List<Action<BitmapSource>>> Waiting = new Dictionary<string, List<Action<BitmapSource>>>(StringComparer.OrdinalIgnoreCase);
        static readonly SemaphoreSlim Signal = new SemaphoreSlim(0);
        static bool started;

        /// <summary>How many previews are still being made (the screenshots wait for them).</summary>
        public static int Busy { get { lock (Lock) return Pending.Count + working; } }
        static int working;

        static void Start()
        {
            if (started) return;
            started = true;
            for (int i = 0; i < 3; i++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "Tidy previews" };
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
            }
        }

        public static BitmapSource Cached(string path)
        {
            lock (Lock) return Cache.TryGetValue(path, out var b) ? b : null;
        }

        /// <summary>After a move, the preview made for the old place is reused for the new one.</summary>
        public static void Alias(string from, string to)
        {
            lock (Lock)
            {
                if (Cache.TryGetValue(from, out var b)) Put(to, b);
                else if (None.Contains(from)) None.Add(to);
            }
        }

        static void Put(string path, BitmapSource b)
        {
            Cache[path] = b;
            CacheOrder.Enqueue(path);
            while (CacheOrder.Count > 1500) Cache.Remove(CacheOrder.Dequeue());
        }

        public static void Want(string path, int side, Action<BitmapSource> done)
        {
            Start();
            lock (Lock)
            {
                if (Cache.TryGetValue(path, out var hit)) { done(hit); return; }
                if (None.Contains(path)) return;
                Wanted[path] = (Wanted.TryGetValue(path, out var n) ? n : 0) + 1;
                if (!Waiting.TryGetValue(path, out var list)) Waiting[path] = list = new List<Action<BitmapSource>>();
                list.Add(done);
                Pending.AddFirst((path, side)); // newest first: what's on screen now
            }
            Signal.Release();
        }

        public static void Unwant(string path)
        {
            lock (Lock)
            {
                if (Wanted.TryGetValue(path, out var n))
                {
                    if (n <= 1) { Wanted.Remove(path); Waiting.Remove(path); } else Wanted[path] = n - 1;
                }
            }
        }

        static void Work()
        {
            while (true)
            {
                Signal.Wait();
                (string path, int side) job;
                lock (Lock)
                {
                    if (Pending.Count == 0) continue;
                    job = Pending.First.Value;
                    Pending.RemoveFirst();
                    if (!Wanted.ContainsKey(job.path) || Cache.ContainsKey(job.path) || None.Contains(job.path))
                    {
                        if (Cache.TryGetValue(job.path, out var b)) Deliver(job.path, b);
                        continue;
                    }
                    working++;
                }
                BitmapSource image = null;
                try { image = Shell.Thumbnail(job.path, job.side); } catch { }
                lock (Lock)
                {
                    working--;
                    if (image != null) Put(job.path, image); else None.Add(job.path);
                    if (image != null) Deliver(job.path, image);
                    else { Waiting.Remove(job.path); Wanted.Remove(job.path); }
                }
            }
        }

        static void Deliver(string path, BitmapSource image)
        {
            Wanted.Remove(path);
            if (!Waiting.TryGetValue(path, out var list)) return;
            Waiting.Remove(path);
            var app = Application.Current;
            if (app == null) return;
            app.Dispatcher.BeginInvoke(new Action(() => { foreach (var d in list) d(image); }));
        }
    }

    /// <summary>
    /// The picture at the top of a file card: a real preview when Windows can make one, otherwise a
    /// coloured tile with the file type, like "PSD".
    /// </summary>
    public sealed class FileTile : Border
    {
        readonly string path;
        readonly int side;
        readonly Grid grid = new Grid();
        bool wanted;

        public FileTile(string path, double height = 112)
        {
            this.path = path;
            Height = height;
            side = (int)Math.Max(height, 120) * 2;
            var color = Theme.ForFile(System.IO.Path.GetFileName(path));
            Background = Theme.Brush(color, 0.18);
            CornerRadius = new CornerRadius(7);
            Child = grid;
            grid.Children.Add(new TextBlock
            {
                Text = Fmt.Ext(System.IO.Path.GetFileName(path)),
                FontSize = height > 60 ? 18 : 10,
                FontWeight = FontWeights.Bold,
                Foreground = Theme.Brush(color, 0.95),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(4),
            });
            SizeChanged += (s, e) => Clip = new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight), 7, 7);
            var hit = Thumbs.Cached(path);
            if (hit != null) Show(hit);
            Loaded += (s, e) =>
            {
                if (wanted || Thumbs.Cached(path) != null) return;
                wanted = true;
                Thumbs.Want(path, side, Show);
            };
            Unloaded += (s, e) =>
            {
                if (!wanted) return;
                wanted = false;
                Thumbs.Unwant(path);
            };
        }

        void Show(BitmapSource image)
        {
            wanted = false;
            if (grid.Children.Count > 1) return;
            var img = new Image { Source = image, Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            grid.Children.Add(img);
        }
    }
}
