using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace MyLauncher.App.Themes
{
    /// <summary>Процедурні фони, намальовані кодом (без чужих текстур), як у 2.3.</summary>
    public static class Scenes
    {
        static double pixelScale = 1; // лише потік інтерфейсу

        public static BitmapSource Create(string theme, int w, int h, string customImage, bool decor = true, double scale = 1)
        {
            pixelScale = scale;
            try { return Paint(theme, w, h, customImage, decor); }
            finally { pixelScale = 1; }
        }

        static BitmapSource Paint(string theme, int w, int h, string customImage, bool decor)
        {
            if (theme == "winter") return Winter(w, h, decor);
            if (theme == "glass" && !string.IsNullOrEmpty(customImage))
            {
                var picture = Load(customImage);
                if (picture != null) return Render(w, h, d => Cover(d, picture, w, h));
            }
            if (theme == "glass") return Blobs(w, h, new[] { "#1a0f3d", "#4b2fb8", "#b455d6", "#ff8bb8" }, false);
            if (theme == "aero") return Blobs(w, h, new[] { "#06316b", "#1769c4", "#3fa6e8", "#9fdcf6" }, true);
            if (theme == "autumn") return Voxel("autumn", w, h);
            return Voxel("classic", w, h);
        }

        /// <summary>
        /// Розмиває зменшену копію фону: у factor^2 разів менше пікселів, а після розтягування різниці не видно.
        /// </summary>
        public static BitmapSource Blur(BitmapSource source, double radius, int factor)
        {
            if (radius <= 0) return source;
            int w = Math.Max(1, (int)source.Width / factor), h = Math.Max(1, (int)source.Height / factor);
            radius /= factor;
            var visual = new DrawingVisual { Effect = new BlurEffect { Radius = radius, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } };
            using (var d = visual.RenderOpen())
                d.DrawImage(source, new Rect(-radius, -radius, w + 2 * radius, h + 2 * radius));
            return ToBitmap(visual, w, h);
        }

        /// <param name="scale">фізичних пікселів на одиницю WPF (1.5 при масштабі 150%)</param>
        static BitmapSource ToBitmap(Visual visual, int w, int h, double scale = 1)
        {
            var bitmap = new RenderTargetBitmap((int)Math.Ceiling(w * scale), (int)Math.Ceiling(h * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        static BitmapSource Render(int w, int h, Action<DrawingContext> paint)
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            using (var d = visual.RenderOpen()) paint(d);
            return ToBitmap(visual, w, h, pixelScale);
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

        // ---------------- зимова ніч ----------------

        static BitmapSource Winter(int w, int h, bool decor)
        {
            var rng = new Random(42);
            return Render(w, h, d =>
            {
                Sky(d, w, h, new[] { "#06112b", "#0f2f5e", "#2a679c", "#86bfe0" });
                double size = Math.Min(w, h);
                Glow(d, w * 0.16, h * 0.20, size * 0.75, C("#664fd8d0"));
                Glow(d, w * 0.62, h * 0.08, size * 0.85, C("#557f9dff"));
                Glow(d, w * 0.92, h * 0.46, size * 0.60, C("#4cbfeaff"));
                for (int i = 0; i < w * h / 11000; i++)
                    d.DrawEllipse(B(235, 246, 255, rng.Next(70, 220)), null, new Point(rng.Next(w), rng.Next((int)(h * 0.5) + 1)), 1, 1);
                // місяць з ореолом
                var moon = new Point(w * 0.80, h * 0.17);
                Glow(d, moon.X, moon.Y, size * 0.17, C("#88d8efff"));
                d.DrawEllipse(B(240, 248, 255), null, moon, size * 0.042, size * 0.042);
                // косі смуги світла в дусі Aero
                foreach (var ray in new[] { new[] { 0.08, 0.09, 20 }, new[] { 0.26, 0.04, 14 }, new[] { 0.55, 0.12, 16 } })
                {
                    double a = w * ray[0], b = w * (ray[0] + ray[1]), run = w * 0.35;
                    Polygon(d, B(220, 242, 255, (int)ray[2]), new Point(a, 0), new Point(b, 0), new Point(b - run, h), new Point(a - run, h));
                }

                Hill(d, w, h, 0.66, 0.050, 1.3, B(58, 104, 152));
                Pines(d, rng, w, h, 0.66, 0.050, 1.3, size * 0.055, B(38, 78, 124));
                Hill(d, w, h, 0.77, 0.045, 3.9, B(104, 150, 194));
                Pines(d, rng, w, h, 0.77, 0.045, 3.9, size * 0.085, B(24, 58, 98));
                Hill(d, w, h, 0.88, 0.035, 0.4, B(176, 208, 236));

                if (!decor) return;
                for (int i = 0; i < 14; i++)
                    Glow(d, rng.Next(w), rng.Next(h), size * (0.012 + rng.NextDouble() * 0.028), C("#40e6f6ff"));
            });
        }

        static double Ridge(double x, int w, int h, double level, double amplitude, double phase)
        {
            double t = x / w * Math.PI * 2;
            return h * (level + amplitude * (Math.Sin(t * 1.1 + phase) * 0.7 + Math.Sin(t * 2.7 + phase * 2) * 0.3));
        }

        static void Hill(DrawingContext d, int w, int h, double level, double amplitude, double phase, Brush brush)
        {
            var points = new List<Point>();
            for (int i = 0; i <= 64; i++) points.Add(new Point(w * i / 64.0, Ridge(w * i / 64.0, w, h, level, amplitude, phase)));
            points.Add(new Point(w, h));
            points.Add(new Point(0, h));
            Polygon(d, brush, points.ToArray());
        }

        static void Pines(DrawingContext d, Random rng, int w, int h, double level, double amplitude, double phase, double height, Brush brush)
        {
            for (double x = rng.Next(20, 60); x < w; x += height * (0.55 + rng.NextDouble() * 1.9))
            {
                double tall = height * (0.6 + rng.NextDouble() * 0.7), ground = Ridge(x, w, h, level, amplitude, phase) + tall * 0.08;
                for (int tier = 0; tier < 3; tier++)
                {
                    double top = ground - tall + tier * tall * 0.24, bottom = top + tall * 0.52, half = tall * (0.15 + tier * 0.055);
                    Polygon(d, brush, new Point(x, top), new Point(x + half, bottom), new Point(x - half, bottom));
                }
            }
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
            bool autumn = kind == "autumn";
            var p = new Painter { Rng = new Random(autumn ? 11 : 7), T = Math.Max(12, h / 32) };
            return Render(w, h, d =>
            {
                p.D = d;
                int t = p.T;
                var rng = p.Rng;
                Sky(d, w, h, autumn ? new[] { "#2c1d46", "#9b4566", "#ee8a4c", "#ffd08e" } : new[] { "#4f9fe8", "#8fcbf5", "#d6eeff" });
                if (autumn)
                    for (int i = 0; i < w * h / 14000; i++)
                        d.DrawRectangle(B(230, 240, 255, rng.Next(120, 255)), null, new Rect(rng.Next(w), rng.Next((int)(h * 0.22)), 2, 2));

                double cx = w * (autumn ? 0.30 : 0.78), cy = h * (autumn ? 0.36 : 0.15), s = t * (autumn ? 3 : 2.6);
                Glow(d, cx + s / 2, cy + s / 2, s * 3, autumn ? C("#96ffbe6e") : C("#8cfff0aa"));
                d.DrawRectangle(autumn ? B(255, 226, 150) : B(255, 232, 110), null, new Rect(cx, cy, s, s));

                var cloud = autumn ? B(255, 196, 160, 120) : B(255, 255, 255, 190);
                for (int n = 0; n < 4; n++)
                {
                    int x = rng.Next(w), y = rng.Next((int)(h * 0.08), (int)(h * 0.30) + 1);
                    for (int row = 0; row < 2; row++)
                        for (int c = 0, count = rng.Next(3, 7); c < count; c++)
                            d.DrawRectangle(cloud, null, new Rect(x + c * t + row * t / 2, y + row * t, t, t));
                }

                var layers = autumn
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
            var leaves = new[] { Rgb(218, 98, 34), Rgb(236, 146, 42), Rgb(190, 62, 38), Rgb(238, 190, 60) };
            for (int r = 1; r <= 3; r++) p.Tile(x, ground - r * t, kind == "autumn" ? Rgb(104, 74, 46) : Rgb(110, 78, 44));
            foreach (var row in new[] { new[] { 4, 5 }, new[] { 5, 5 }, new[] { 6, 3 } })
                for (int c = 0; c < row[1]; c++)
                    p.Tile(x + (c - row[1] / 2) * t, ground - row[0] * t, kind == "autumn" ? leaves[p.Rng.Next(4)] : Rgb(58, 138, 46));
        }
    }
}
