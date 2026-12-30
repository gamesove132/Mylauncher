using System;
using System.Net.Cache;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MyLauncher.App.Themes;

namespace MyLauncher.App.UI
{
    /// <summary>Колір значка версії за її видом.</summary>
    public class KindBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            switch (value as string)
            {
                case "forge": return Brushes.Peru;
                case "fabric": return Brushes.Tan;
                case "neoforge": return Brushes.Orange;
                case "quilt": return Brushes.MediumPurple;
                case "snapshot": return Brushes.Gold;
                case "old": return Brushes.Gray;
                default: return Brushes.LimeGreen;
            }
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }

    /// <summary>Мініатюра фону теми для карток на головній.</summary>
    public class ThemeThumbConverter : IValueConverter
    {
        readonly Dictionary<string, ImageSource> cache = new Dictionary<string, ImageSource>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var key = value as string ?? "autumn";
            ImageSource image;
            if (!cache.TryGetValue(key, out image))
                image = cache[key] = Scenes.Create(key, 320, 200, "");
            return image;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }

    /// <summary>
    /// Зображення каталогу: завантажується асинхронно, зменшується під розмір показу й кешується системою.
    /// Якщо формат не підтримується (WebP без кодека Windows), лишається заглушка під зображенням.
    /// </summary>
    public class RemoteImageConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            Uri uri;
            if (!Uri.TryCreate(value as string, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                image.UriSource = uri;
                image.DecodePixelWidth = int.Parse((string)parameter, CultureInfo.InvariantCulture);
                image.UriCachePolicy = new RequestCachePolicy(RequestCacheLevel.CacheIfAvailable);
                image.EndInit();
                return image;
            }
            catch (NotSupportedException) { return null; }
            catch (System.IO.IOException) { return null; }
            catch (System.Net.WebException) { return null; }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.COMException) { return null; }
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }
}
