using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using MyLauncher.Presentation;

namespace MyLauncher.App.UI
{
    /// <summary>Темна рамка вікна (Windows 10/11); на старших системах нічого не робить.</summary>
    static class TitleBar
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void Darken(Window window)
        {
            if (!MyLauncher.Core.Platform.IsWindows10OrNewer) return;
            window.SourceInitialized += (s, e) =>
            {
                var handle = new WindowInteropHelper(window).Handle;
                int on = 1;
                if (DwmSetWindowAttribute(handle, 20, ref on, 4) != 0) DwmSetWindowAttribute(handle, 19, ref on, 4);
            };
        }
    }

    /// <summary>Тематичний діалог: текст, поля вводу та кнопки.</summary>
    public static class DialogWindow
    {
        public static int Show(Window owner, string title, string text, string[] buttons, IList<Field> fields)
        {
            var result = -1;
            var window = new Window
            {
                Title = title,
                Width = 500,
                SizeToContent = SizeToContent.Height,
                MaxHeight = SystemParameters.WorkArea.Height - 40,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = owner == null,
                WindowStartupLocation = owner == null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            };
            if (owner != null && owner.IsVisible) window.Owner = owner;
            window.SetResourceReference(Window.BackgroundProperty, "DialogBack");
            window.SetResourceReference(Window.ForegroundProperty, "Fg");
            TitleBar.Darken(window);

            var panel = new StackPanel { Margin = new Thickness(22) };
            panel.Children.Add(new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap });
            panel.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 6), TextWrapping = TextWrapping.Wrap });

            var readers = new List<Action>();
            Control first = null;
            foreach (var field in fields ?? new Field[0])
            {
                var f = field;
                panel.Children.Add(new TextBlock { Text = f.Label, Margin = new Thickness(0, 8, 0, 3) });
                Control input;
                if (f.Secret)
                {
                    var box = new PasswordBox();
                    readers.Add(() => { f.Value = box.Password; box.Clear(); });
                    input = box;
                }
                else
                {
                    var box = new TextBox { Text = f.Value };
                    readers.Add(() => f.Value = box.Text);
                    input = box;
                }
                panel.Children.Add(input);
                first = first ?? input;
            }

            var row = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            for (int i = 0; i < buttons.Length; i++)
            {
                var index = i;
                var button = new Button { Content = buttons[i], Margin = new Thickness(8, 6, 0, 0), MinWidth = 96, IsDefault = i == 0 };
                button.SetResourceReference(FrameworkElement.StyleProperty, i == 0 ? "Primary" : "Secondary");
                button.Click += (s, e) =>
                {
                    result = index;
                    foreach (var read in readers) read();
                    window.Close();
                };
                row.Children.Add(button);
            }
            panel.Children.Add(row);

            window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            window.PreviewKeyDown += (s, e) => { if (e.Key == System.Windows.Input.Key.Escape) window.Close(); };
            if (first != null) window.Loaded += (s, e) => first.Focus();
            window.ShowDialog();
            return result;
        }
    }
}
