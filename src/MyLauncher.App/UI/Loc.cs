using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Markup;
using System.Windows.Media;
using MyLauncher.Core;

namespace MyLauncher.App.UI
{
    /// <summary>{ui:T 'Український текст'} - переклад під час створення елемента.</summary>
    [MarkupExtensionReturnType(typeof(string))]
    public class TExtension : MarkupExtension
    {
        public string Text { get; set; }
        public TExtension() { }
        public TExtension(string text) { Text = text; }
        public override object ProvideValue(IServiceProvider serviceProvider) { return I18n.T(Text ?? ""); }
    }

    /// <summary>bool -> Visibility; ConverterParameter=not інвертує.</summary>
    public class VisibleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool on = value is bool ? (bool)value : !string.IsNullOrEmpty(value as string);
            if ((parameter as string) == "not") on = !on;
            return on ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }

    /// <summary>Рівень стану (ok, warn, err, busy, online...) -> пензель теми.</summary>
    public class LevelBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var level = value as string;
            var key = level == "warn" || level == "busy" ? "Warn" : level == "err" ? "Err"
                : level == "offline" ? "Muted" : level == "incoming" ? "Accent" : "Ok";
            return Application.Current.TryFindResource(key) as Brush ?? Brushes.White;
        }
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) { return Binding.DoNothing; }
    }
}
