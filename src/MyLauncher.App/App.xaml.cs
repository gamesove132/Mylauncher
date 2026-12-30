using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using MyLauncher.App.Themes;
using MyLauncher.App.UI;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Presentation;
using MyLauncher.Settings;

namespace MyLauncher.App
{
    public partial class LauncherApplication : Application
    {
        [DllImport("shell32.dll")]
        static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string id);

        LauncherApp app;
        readonly System.Diagnostics.Stopwatch startup = System.Diagnostics.Stopwatch.StartNew();
        bool selfTest;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // режим помічника оновлення (копія лаунчера під назвою UpdateHelper.exe)
            if (e.Args.Length == 2 && (e.Args[0] == UpdateHelper.ApplyArgument || e.Args[0] == UpdateHelper.ElevatedArgument))
            {
                Shutdown(UpdateHelper.Run(e.Args, error =>
                    MessageBox.Show("Не вдалося оновити MyLauncher.\nUpdate failed: " + error, "MyLauncher", MessageBoxButton.OK, MessageBoxImage.Warning)));
                return;
            }
            selfTest = e.Args.Contains("--selftest");
            // помилки поза потоком вікна теж мають потрапити у звіт самоперевірки
            if (selfTest) AppDomain.CurrentDomain.UnhandledException += (s, args) => File.WriteAllText("selftest-error.txt", args.ExceptionObject.ToString());
            DispatcherUnhandledException += OnUnhandled;
            try { SetCurrentProcessExplicitAppUserModelID("MyLauncher.MyLauncher.2"); }
            catch (EntryPointNotFoundException) { }
            I18n.Loader = LoadLocale;

            try { Launch(); }
            catch (Exception error)
            {
                Fail(error);
            }
        }

        // не називати Run: такий метод перекрив би Application.Run(), який викликає точка входу
        void Launch()
        {
            var appDir = AppDomain.CurrentDomain.BaseDirectory;
            // самоперевірка працює в тимчасовій папці й не чіпає файлів користувача
            Storage storage;
            if (selfTest)
            {
                var temp = Path.Combine(Path.GetTempPath(), "mylauncher-selftest-" + Guid.NewGuid().ToString("N"));
                storage = new Storage(Path.Combine(temp, "settings"), Path.Combine(temp, "game"));
            }
            else storage = Storage.Default(appDir);
            storage.Init();

            I18n.SetLanguage(File.Exists(storage.ConfigPath) ? Config.Load(storage.ConfigPath).Language : "uk");
            if (!selfTest && !storage.IsAvailable())
            {
                Palette.Apply(Resources, "autumn");
                var answer = DialogWindow.Show(null, I18n.T("Сховище"), I18n.T("Диск із файлами гри недоступний: {path}", "path", storage.GameDir),
                    new[] { I18n.T("Стандартна папка тимчасово"), I18n.T("Закрити лаунчер") }, null);
                if (answer != 0) { Shutdown(); return; }
                storage.UseTemporarily(storage.DefaultGameDir);
            }

            var ui = new WpfUi(Dispatcher);
            app = new LauncherApp(ui, new Http(), new DpapiProtector(), storage);
            // самоперевірка не ходить у мережу: жодних фонових завдань і вікон помилок
            if (selfTest) app.Spawn = work => { };
            Palette.Apply(Resources, app.Config.Theme);
            var main = new MainViewModel(app);
            var metadata = Assembly.GetExecutingAssembly().GetCustomAttributes(typeof(AssemblyMetadataAttribute), false)
                .Cast<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo");
            main.UpdateRepo = metadata == null ? "" : metadata.Value;
#if NET46
            main.UpdateAsset = "MyLauncher-Legacy-Setup.exe";
#else
            main.UpdateAsset = "MyLauncher-Modern-Setup.exe";
#endif
            main.AppDir = appDir;
            main.AppExe = Path.GetFileName(System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName);
            var window = new MainWindow(main);
            ui.Window = window;
            MainWindow = window;

            if (selfTest)
            {
                window.Show();
                window.SelfTest();
                Shutdown(0);
                return;
            }

            window.Closed += (s, args) =>
            {
                main.Friends.Shutdown();
                Shutdown();
            };
            // спершу показуємо вікно з готовою сторінкою, а версії, друзів та оновлення - одразу після першого кадру
            main.Navigate(main.IsBedrock ? "bhome" : "home");
            window.ContentRendered += (s, args) =>
            {
                main.StartupMs = startup.ElapsedMilliseconds;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, (Action)main.Start);
            };
            window.Show();
        }

        static string LoadLocale(string code)
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Locales." + code + ".json");
            if (stream == null) return null;
            using (var reader = new StreamReader(stream, Encoding.UTF8)) return reader.ReadToEnd();
        }

        void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (selfTest) { Fail(e.Exception); return; }
            if (app != null) app.Log(e.Exception.ToString());
            MessageBox.Show(e.Exception.Message, "MyLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
        }

        void Fail(Exception error)
        {
            if (selfTest)
            {
                File.WriteAllText(Path.Combine(Directory.GetCurrentDirectory(), "selftest-error.txt"), error.ToString());
                Environment.Exit(1);
            }
            MessageBox.Show(error.ToString(), "MyLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
