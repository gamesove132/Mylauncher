using System.Windows;
using System.Windows.Controls;
using MyLauncher.Presentation;

namespace MyLauncher.App.UI
{
    public partial class VersionPicker : UserControl
    {
        public VersionPicker() { InitializeComponent(); }

        void Open(object sender, RoutedEventArgs e)
        {
            var home = DataContext as HomePage;
            if (home != null) home.Filter(); // позначки «встановлено» актуальні
            Drop.IsOpen = true;
        }

        void Picked(object sender, SelectionChangedEventArgs e)
        {
            // закриваємо лише після вибору мишею, а не коли список перефільтрувався
            if (Drop.IsOpen && List.IsMouseOver && e.AddedItems.Count > 0) Drop.IsOpen = false;
        }
    }
}
