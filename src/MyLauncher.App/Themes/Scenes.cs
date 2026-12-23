using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using MyLauncher.Launch;

namespace MyLauncher.App.Themes
{
    /// <summary>Процедурні фони, намальовані кодом (без чужих текстур), як у 2.3.</summary>
    public static class Scenes
    {
        public static BitmapSource Create(string theme, int w, int h, string customImage, string gameDir, string version)
        {
            if (theme == "glass" && !string.IsNullOrEmpty(customImage))
            {
                var picture = Load(customImage);
                if (picture != null) return Render(w, h, d => Cover(d, picture, w, h));
            }
            if (theme == "glass") return Blobs(w, h, new[] { "#1a0f3d", "#4b2fb8", "#b455d6", "#ff8bb8" }, false);
            if (theme == "aero") return Blobs(w, h, new[] { "#06316b", "#1769c4", "#3fa6e8", "#9fdcf6" }, true);
            if (theme == "autumn") return Voxel("autumn", w, h);
            if (theme == "minecraft")
            {
                var panorama = Panorama(gameDir, version, w, h);
                if (panorama != null) return panorama;
                return Voxel("classic", w, h);
            }
            return Voxel(theme == "winter" ? "winter" : "classic", w, h);
        }

        public static BitmapSource Blur(BitmapSource source, double radius)
        {
            if (radius <= 0) return source;
            int w = source.PixelWidth, h = source.PixelHeight;
            var visual = new DrawingVisual { Effect = new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian } };
            using (var d = visual.RenderOpen())
                d.DrawImage(source, new Rect(-radius, -radius, w + 2 * radius, h + 2 * radius));
            return ToBitmap(visual, w, h);
        }

        static BitmapSource ToBitmap(Visual visual, int w, int h)
        {
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        static BitmapSource Render(int w, int h, Action<DrawingContext> paint)
        {
            var visual = new DrawingVisual();
            using (var d = visual.RenderOpen()) paint(d);
            return ToBitmap(visual, w, h);
        }

        static BitmapImage Load(string path)
        {
            try
            {
                using (var stream = File.OpenRead(path)) return Decode(stream);
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (NotSupportedException) { return null; }
            catch (ArgumentException) { return null; }
        }

        static BitmapImage Decode(Stream stream)
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        static void Cover(DrawingContext d, BitmapSource image, int w, int h)
        {
            double k = Math.Max((double)w / image.PixelWidth, (double)h / image.PixelHeight);
            double iw = image.PixelWidth * k, ih = image.PixelHeight * k;
            d.DrawImage(image, new Rect((w - iw) / 2, (h - ih) / 2, iw, ih));
        }

        static BitmapSource Panorama(string gameDir, string version, int w, int h)
        {
            if (string.IsNullOrEmpty(version)) return null;
            var data = MyLauncher.Launch.Panorama.Faces(gameDir, version);
            if (data == null || data.Count != 3) return null;
            var faces = new List<BitmapImage>();
            try
            {
                foreach (var bytes in data) using (var m = new MemoryStream(bytes)) faces.Add(Decode(m));
            }
            catch (NotSupportedException) { return null; }
            catch (IOException) { return null; }
            // три грані панорами в стрічку, кадр по центру
            var strip = Render(w, h, d =>
            {
                double side = Math.Max(h, w / 3.0);
                double left = (w - side * 3) / 2, top = (h - side) / 2;
                for (int i = 0; i < 3; i++) d.DrawImage(faces[i], new Rect(left + i * side, top, side + 1, side));
            });
            return Blur(strip, 3);
        }

        static Color C(string hex) { return (Color)ColorConverter.ConvertFromString(hex); }
        static SolidColorBrush B(int r, int g, int b, int a = 255)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b));
            brush.Freeze();
            return brush;
        }

        static void Sky(DrawingContext d, int w, int h, string[] stops)
        {
            var list = new GradientStopCollection();
            for (int i = 0; i < stops.Length; i++) list.Add(new GradientStop(C(stops[i]), (double)i / (stops.Length - 1)));
            d.DrawRectangle(new LinearGradientBrush(list, 90), null, new Rect(0, 0, w, h));
        }

        static void Glow(DrawingContext d, double x, double y, double radius, Color color)
        {
            var brush = new RadialGradientBrush(color, Color.FromArgb(0, color.R, color.G, color.B));
            d.DrawEllipse(brush, null, new Point(x, y), radius, radius);
        }

        static BitmapSource Blobs(int w, int h, string[] sky, bool rays)
        {
            var blobs = rays
                ? new[] { new object[] { 0.18, 0.25, 0.30, "#be78e1ff" }, new object[] { 0.82, 0.18, 0.34, "#78ffffff" },
                          new object[] { 0.60, 0.85, 0.40, "#aa3cc8be" }, new object[] { 0.35, 0.70, 0.22, "#968caaff" } }
                : new[] { new object[] { 0.12, 0.18, 0.34, "#d7ff78c8" }, new object[] { 0.88, 0.30, 0.38, "#c850cdff" },
                          new object[] { 0.55, 0.92, 0.42, "#c8ffb96e" }, new object[] { 0.40, 0.35, 0.20, "#aa8264ff" } };
            return Render(w, h, d =>
            {
                Sky(d, w, h, sky);
                foreach (var blob in blobs)
                    Glow(d, (double)blob[0] * w, (double)blob[1] * h, (double)blob[2] * Math.Min(w, h) * 1.7, C((string)blob[3]));
                if (!rays) return;
                foreach (var ray in new[] { new[] { 0.05, 0.10, 34 }, new[] { 0.30, 0.05, 24 }, new[] { 0.52, 0.14, 30 }, new[] { 0.78, 0.07, 26 } })
                {
                    double a = w * ray[0], b = w * (ray[0] + ray[1]), run = w * 0.45;
                    Polygon(d, B(255, 255, 255, (int)ray[2]), new Point(a, 0), new Point(b, 0), new Point(b - run, h), new Point(a - run, h));
                }
            });
        }

        public static void Polygon(DrawingContext d, Brush brush, params Point[] points)
        {
            var geometry = new StreamGeometry();
            using (var c = geometry.Open())
            {
                c.BeginFigure(points[0], true, true);
                for (int i = 1; i < points.Length; i++) c.LineTo(points[i], false, false);
            }
            geometry.Freeze();
            d.DrawGeometry(brush, null, geometry);
        }

        // ---------------- блокові пейзажі ----------------

        class Painter
        {
            public DrawingContext D;
            public Random Rng;
            public int T;

            /// <summary>Один «блок» з легким шумом кольору та тінню по краях.</summary>
            public void Tile(double x, double y, int[] color, bool shade = true)
            {
                int j = Rng.Next(-7, 8);
                Func<int, int> k = v => Math.Max(0, Math.Min(255, v + j));
                int r = k(color[0]), g = k(color[1]), b = k(color[2]);
                D.DrawRectangle(B(r, g, b), null, new Rect(x, y, T, T));
                if (!shade) return;
                D.DrawRectangle(B(0, 0, 0, 40), null, new Rect(x, y + T - 1, T, 1));
                D.DrawRectangle(B(0, 0, 0, 22), null, new Rect(x + T - 1, y, 1, T));
            }
        }

        static int[] Rgb(int r, int g, int b) { return new[] { r, g, b }; }

        static BitmapSource Voxel(string kind, int w, int h)
        {
            bool winter = kind == "winter", autumn = kind == "autumn";
            var p = new Painter { Rng = new Random(winter ? 42 : autumn ? 11 : 7), T = Math.Max(12, h / 32) };
            return Render(w, h, d =>
            {
                p.D = d;
                int t = p.T;
                var rng = p.Rng;
                Sky(d, w, h, winter ? new[] { "#0a1430", "#1b3a68", "#5b8fbd", "#b6d9ee" }
                    : autumn ? new[] { "#2c1d46", "#9b4566", "#ee8a4c", "#ffd08e" } : new[] { "#4f9fe8", "#8fcbf5", "#d6eeff" });
                if (winter || autumn)
                    for (int i = 0; i < w * h / (winter ? 9000 : 14000); i++)
                        d.DrawRectangle(B(230, 240, 255, rng.Next(120, 255)), null, new Rect(rng.Next(w), rng.Next((int)(h * (winter ? 0.45 : 0.22))), 2, 2));

                double cx = w * (autumn ? 0.30 : 0.78), cy = h * (autumn ? 0.36 : 0.15), s = t * (autumn ? 3 : 2.6);
                Glow(d, cx + s / 2, cy + s / 2, s * 3, winter ? C("#66bed7ff") : autumn ? C("#96ffbe6e") : C("#8cfff0aa"));
                d.DrawRectangle(winter ? B(232, 240, 255) : autumn ? B(255, 226, 150) : B(255, 232, 110), null, new Rect(cx, cy, s, s));
                if (winter) d.DrawRectangle(B(205, 218, 240), null, new Rect(cx + s / 4, cy + s / 4, s / 4, s / 4));

                var cloud = winter ? B(150, 180, 220, 80) : autumn ? B(255, 196, 160, 120) : B(255, 255, 255, 190);
                for (int n = 0; n < (winter ? 3 : 4); n++)
                {
                    int x = rng.Next(w), y = rng.Next((int)(h * 0.08), (int)(h * 0.30) + 1);
                    for (int row = 0; row < 2; row++)
                        for (int c = 0, count = rng.Next(3, 7); c < count; c++)
                            d.DrawRectangle(cloud, null, new Rect(x + c * t + row * t / 2, y + row * t, t, t));
                }

                var layers = winter
                    ? new[] { new[] { Rgb(132,165,200), Rgb(108,140,178), Rgb(88,118,152) }, new[] { Rgb(222,237,248), Rgb(176,205,228), Rgb(130,160,190) }, new[] { Rgb(255,255,255), Rgb(118,96,72), Rgb(78,62,46) } }
                    : autumn
                    ? new[] { new[] { Rgb(150,86,64), Rgb(120,66,52), Rgb(92,54,44) }, new[] { Rgb(214,120,40), Rgb(130,84,50), Rgb(96,66,44) }, new[] { Rgb(200,92,32), Rgb(126,86,52), Rgb(104,104,104) } }
                    : new[] { new[] { Rgb(112,168,120), Rgb(92,148,104), Rgb(74,124,88) }, new[] { Rgb(84,160,64), Rgb(122,90,58), Rgb(92,66,42) }, new[] { Rgb(96,188,58), Rgb(138,96,58), Rgb(108,108,108) } };
                double[] ratios = { 0.58, 0.69, 0.81 };
                int[] amps = { 4, 3, 2 };
                var heights = new List<int>();
                var steps = new[] { -1, 0, 0, 0, 1 };
                for (int layer = 0; layer < 3; layer++)
                {
                    heights.Clear();
                    int k = 0;
                    for (int i = 0; i < w / t + 2; i++)
                    {
                        k = Math.Max(-amps[layer], Math.Min(amps[layer], k + steps[rng.Next(steps.Length)]));
                        int y = (int)(h * ratios[layer]) + k * t;
                        heights.Add(y);
                        p.Tile(i * t, y, layers[layer][0]);
                        p.Tile(i * t, y + t, layers[layer][1]);
                        p.Tile(i * t, y + 2 * t, layers[layer][1]);
                        if (y + 3 * t < h)
                            d.DrawRectangle(B(layers[layer][2][0], layers[layer][2][1], layers[layer][2][2]), null, new Rect(i * t, y + 3 * t, t, h - y - 3 * t));
                    }
                }
                for (int i = 3; i < heights.Count - 3; i++)
                    if (rng.NextDouble() < 0.13) Tree(p, i * t, heights[i], kind);
            });
        }

        static void Tree(Painter p, int x, int ground, string kind)
        {
            int t = p.T;
            if (kind == "winter")
            {
                for (int r = 1; r <= 2; r++) p.Tile(x, ground - r * t, Rgb(96, 72, 48));
                foreach (var row in new[] { new[] { 5, 3 }, new[] { 3, 4 }, new[] { 1, 5 } })
                    for (int c = 0; c < row[0]; c++)
                    {
                        bool snow = row[1] == 5 || (c == 0 || c == row[0] - 1) && p.Rng.NextDouble() < 0.5;
                        p.Tile(x + (c - row[0] / 2) * t, ground - row[1] * t, snow ? Rgb(240, 247, 252) : Rgb(28, 78, 58));
                    }
                return;
            }
            var leaves = new[] { Rgb(218, 98, 34), Rgb(236, 146, 42), Rgb(190, 62, 38), Rgb(238, 190, 60) };
            for (int r = 1; r <= 3; r++) p.Tile(x, ground - r * t, kind == "autumn" ? Rgb(104, 74, 46) : Rgb(110, 78, 44));
            foreach (var row in new[] { new[] { 4, 5 }, new[] { 5, 5 }, new[] { 6, 3 } })
                for (int c = 0; c < row[1]; c++)
                    p.Tile(x + (c - row[1] / 2) * t, ground - row[0] * t, kind == "autumn" ? leaves[p.Rng.Next(4)] : Rgb(58, 138, 46));
        }
    }
}
