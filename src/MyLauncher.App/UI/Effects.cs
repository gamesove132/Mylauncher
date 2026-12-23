using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using MyLauncher.App.Themes;

namespace MyLauncher.App.UI
{
    /// <summary>Сніг (зима) або листя (осінь): 46 частинок.</summary>
    public class Particles : FrameworkElement
    {
        class Flake { public double X, Y, Down, Side, R; public Brush Brush; }

        readonly List<Flake> flakes = new List<Flake>();
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        readonly Random random = new Random();
        string kind = "";

        public Particles()
        {
            IsHitTestVisible = false;
            timer.Tick += (s, e) => Step();
        }

        public void Start(string theme, bool animate)
        {
            timer.Stop();
            flakes.Clear();
            kind = animate && (theme == "winter" || theme == "autumn") ? theme : "";
            InvalidateVisual();
            if (kind.Length == 0) return;
            var colors = kind == "autumn" ? new[] { "#f08a2c", "#d9531e", "#e8b030", "#b8431f" } : new[] { "#ffffff", "#dcefff", "#c4e2ff" };
            double w = Math.Max(ActualWidth, 1000), h = Math.Max(ActualHeight, 700);
            for (int i = 0; i < 46; i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[random.Next(colors.Length)]));
                brush.Freeze();
                flakes.Add(new Flake
                {
                    X = random.NextDouble() * w, Y = random.NextDouble() * h, Down = 0.9 + random.NextDouble() * 1.4,
                    Side = random.NextDouble() - 0.5, R = new[] { 2.0, 2, 3, 3, 4 }[random.Next(5)], Brush = brush
                });
            }
            timer.Start();
        }

        public void Pause(bool paused)
        {
            if (paused) timer.Stop();
            else if (kind.Length > 0) timer.Start();
        }

        void Step()
        {
            foreach (var f in flakes)
            {
                f.X += f.Side;
                f.Y += f.Down;
                if (f.Y > ActualHeight + 6) { f.Y = -6; f.X = random.NextDouble() * ActualWidth; }
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext d)
        {
            foreach (var f in flakes)
                d.DrawEllipse(f.Brush, null, new Point(f.X, f.Y), f.R, kind == "autumn" ? f.R * 0.6 : f.R);
        }
    }

    /// <summary>Зимовий декор: сніг і бурульки на верхньому краї панелі.</summary>
    public class SnowCap : FrameworkElement
    {
        public SnowCap() { IsHitTestVisible = false; }

        protected override void OnRender(DrawingContext d)
        {
            var random = new Random(3);
            var snow = new SolidColorBrush(Color.FromRgb(240, 248, 255));
            var ice = new SolidColorBrush(Color.FromRgb(190, 225, 255));
            for (double x = 16; x < ActualWidth - 22; x += 8)
            {
                double top = -4 - new[] { 0, 0, 2, 4 }[random.Next(4)];
                d.DrawRectangle(snow, null, new Rect(x, top, 8, 1 - top));
                if (random.NextDouble() >= 0.16) continue;
                int n = random.Next(6, 14);
                Scenes.Polygon(d, ice, new Point(x, 2), new Point(x + 6, 2), new Point(x + 3, 2 + n));
            }
        }
    }
}
