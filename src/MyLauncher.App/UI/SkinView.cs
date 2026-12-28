using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLauncher.App.Themes;
using MyLauncher.Launch;

namespace MyLauncher.App.UI
{
    /// <summary>3D-перегляд скіна; обертається перетягуванням мишею.</summary>
    public class SkinView : FrameworkElement
    {
        public static readonly DependencyProperty SkinPathProperty = DependencyProperty.Register("SkinPath", typeof(string), typeof(SkinView),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (o, e) => ((SkinView)o).skin = null));
        public static readonly DependencyProperty ModelProperty = DependencyProperty.Register("Model", typeof(string), typeof(SkinView),
            new FrameworkPropertyMetadata("classic", FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty YawProperty = DependencyProperty.Register("Yaw", typeof(double), typeof(SkinView),
            new FrameworkPropertyMetadata(25.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public string SkinPath { get { return (string)GetValue(SkinPathProperty); } set { SetValue(SkinPathProperty, value); } }
        public string Model { get { return (string)GetValue(ModelProperty); } set { SetValue(ModelProperty, value); } }
        public double Yaw { get { return (double)GetValue(YawProperty); } set { SetValue(YawProperty, value); } }

        byte[] skin;
        double lastX;

        static byte[] Load(string path)
        {
            if (string.IsNullOrEmpty(path) || SkinPack.Validate(path) != null) return SkinModel.DefaultSkin();
            try
            {
                var image = new BitmapImage();
                using (var stream = File.OpenRead(path))
                {
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                }
                var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
                var data = new byte[64 * bgra.PixelHeight * 4];
                bgra.CopyPixels(data, 64 * 4, 0);
                for (int i = 0; i < data.Length; i += 4)
                {
                    var blue = data[i];
                    data[i] = data[i + 2];
                    data[i + 2] = blue;
                }
                return SkinModel.Upgrade(data, bgra.PixelHeight);
            }
            catch (IOException) { return SkinModel.DefaultSkin(); }
            catch (NotSupportedException) { return SkinModel.DefaultSkin(); }
        }

        protected override void OnRender(DrawingContext d)
        {
            d.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // щоб ловити мишу
            double height = Math.Min(ActualHeight, ActualWidth / 0.7);
            if (height < 40) return;
            if (skin == null) skin = Load(SkinPath);
            double dx = (ActualWidth - height * 0.7) / 2;
            foreach (var q in SkinModel.Quads(skin, Yaw, Model == "slim", height))
            {
                var brush = new SolidColorBrush(Color.FromRgb(q.R, q.G, q.B));
                brush.Freeze();
                Scenes.Polygon(d, brush, new Point(dx + q.X[0], q.Y[0]), new Point(dx + q.X[1], q.Y[1]),
                    new Point(dx + q.X[2], q.Y[2]), new Point(dx + q.X[3], q.Y[3]));
            }
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            lastX = e.GetPosition(this).X;
            CaptureMouse();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!IsMouseCaptured) return;
            var x = e.GetPosition(this).X;
            SetCurrentValue(YawProperty, Yaw + (x - lastX) * 1.2);
            lastX = x;
        }
    }
}
