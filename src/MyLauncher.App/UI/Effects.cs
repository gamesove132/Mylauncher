using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace MyLauncher.App.UI
{
    /// <summary>Делікатні сніжинки (зима) або листя (осінь).</summary>
    public class Particles : FrameworkElement
    {
        class Flake { public double X, Y, Down, Side, R, Phase; public Brush Brush; public Pen Pen; }

        readonly List<Flake> flakes = new List<Flake>();
        readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        readonly Random random = new Random();
        string kind = "";
        double time;

        public Particles()
        {
            IsHitTestVisible = false;
            timer.Tick += (s, e) => Step();
        }

        public void Start(string theme, bool animate)
        {
            var next = animate && (theme == "winter" || theme == "autumn") ? theme : "";
            if (next == kind && next.Length > 0) return; // зміна розміру вікна не перезапускає снігопад
            timer.Stop();
            flakes.Clear();
            kind = next;
            InvalidateVisual();
            if (kind.Length == 0) return;
            bool snow = kind == "winter";
            var colors = snow ? new[] { "#d8ffffff", "#b0dcefff", "#90c4e2ff" } : new[] { "#f08a2c", "#d9531e", "#e8b030", "#b8431f" };
            double w = Math.Max(ActualWidth, 1000), h = Math.Max(ActualHeight, 700);
            for (int i = 0; i < (snow ? 30 : 46); i++)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[random.Next(colors.Length)]));
                brush.Freeze();
                var pen = new Pen(brush, 1);
                pen.Freeze();
                flakes.Add(new Flake
                {
                    X = random.NextDouble() * w, Y = random.NextDouble() * h,
                    Down = snow ? 0.4 + random.NextDouble() * 0.8 : 0.8 + random.NextDouble() * 1.2,
                    Side = random.NextDouble() - 0.5, Phase = random.NextDouble() * Math.PI * 2,
                    // кожна п'ята сніжинка - шестипроменева
                    R = snow ? (i % 5 == 0 ? 4.5 + random.NextDouble() * 2 : 1 + random.NextDouble() * 1.4) : new[] { 2.0, 2, 3, 3, 4 }[random.Next(5)],
                    Brush = brush, Pen = pen,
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
            time += 0.05;
            foreach (var f in flakes)
            {
                f.X += f.Side * (kind == "winter" ? 0.5 : 1) + (kind == "winter" ? Math.Sin(time + f.Phase) * 0.25 : 0);
                f.Y += f.Down;
                if (f.Y > ActualHeight + 8) { f.Y = -8; f.X = random.NextDouble() * ActualWidth; }
            }
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext d)
        {
            foreach (var f in flakes)
            {
                if (kind == "winter" && f.R > 4) Snowflake(d, f.Pen, f.X, f.Y, f.R);
                else d.DrawEllipse(f.Brush, null, new Point(f.X, f.Y), f.R, kind == "autumn" ? f.R * 0.6 : f.R);
            }
        }

        public static void Snowflake(DrawingContext d, Pen pen, double x, double y, double r)
        {
            for (int i = 0; i < 3; i++)
            {
                double a = i * Math.PI / 3 + Math.PI / 2, dx = Math.Cos(a) * r, dy = Math.Sin(a) * r;
                d.DrawLine(pen, new Point(x - dx, y - dy), new Point(x + dx, y + dy));
            }
        }
    }

    /// <summary>Зимовий декор: іній і кілька маленьких сніжинок на верхньому краї панелі.</summary>
    public class SnowCap : FrameworkElement
    {
        public SnowCap() { IsHitTestVisible = false; }

        protected override void OnRender(DrawingContext d)
        {
            if (ActualWidth < 80) return;
            var frost = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
            frost.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 0));
            frost.GradientStops.Add(new GradientStop(Color.FromArgb(230, 235, 248, 255), 0.5));
            frost.GradientStops.Add(new GradientStop(Color.FromArgb(0, 255, 255, 255), 1));
            d.DrawRoundedRectangle(frost, null, new Rect(20, 0, ActualWidth - 40, 2), 1, 1);
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(150, 230, 246, 255)), 1);
            Particles.Snowflake(d, pen, ActualWidth - 16, 14, 6);
            Particles.Snowflake(d, pen, ActualWidth - 30, 8, 3);
        }
    }
}
