using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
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
            var key = value as string ?? "winter";
            ImageSource image;
            if (!cache.TryGetValue(key, out image))
                image = cache[key] = Scenes.Create(key, 320, 200, "", "", "");
            return image;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }
}
