using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace MyLauncher.Presentation
{
    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        public void Raise([CallerMemberName] string name = null)
        {
            var handler = PropertyChanged;
            if (handler != null) handler(this, new PropertyChangedEventArgs(name));
        }

        public void RaiseAll() { Raise(""); }

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }
    }

    public class Command : ICommand
    {
        readonly Action<object> run;
        readonly Func<object, bool> can;
        public event EventHandler CanExecuteChanged;

        public Command(Action run, Func<bool> can = null)
        {
            this.run = _ => run();
            if (can != null) this.can = _ => can();
        }

        public Command(Action<object> run) { this.run = run; }

        public bool CanExecute(object parameter) { return can == null || can(parameter); }
        public void Execute(object parameter) { if (CanExecute(parameter)) run(parameter); }

        public void Refresh()
        {
            var handler = CanExecuteChanged;
            if (handler != null) handler(this, EventArgs.Empty);
        }
    }

    /// <summary>Пара «значення + напис» для списків вибору.</summary>
    public class Choice
    {
        public string Key { get; set; }
        public string Title { get; set; }
        public Choice(string key, string title) { Key = key; Title = title; }
        public override string ToString() { return Title; }
    }

    public class Field
    {
        public string Label { get; set; }
        public string Value { get; set; }
        public bool Secret { get; set; }
        public Field(string label, string value = "", bool secret = false) { Label = label; Value = value; Secret = secret; }
    }

    /// <summary>Усе, що залежить від вікна. Реалізується у WPF (і підробкою в тестах).</summary>
    public interface IUi
    {
        /// <returns>номер натиснутої кнопки або -1, якщо вікно закрили</returns>
        int Dialog(string title, string text, string[] buttons, IList<Field> fields);
        string PickFile(string title, string filter);
        string PickFolder(string title);
        /// <summary>Відкриває теку, веб-адресу або URI у системі.</summary>
        void Open(string target);
        void CopyText(string text);
        void Post(Action action);
        void Close();
        void ShowLog();
    }
}
