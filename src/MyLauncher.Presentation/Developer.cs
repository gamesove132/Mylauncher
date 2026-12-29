using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using MyLauncher.Core;
using MyLauncher.Java;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    /// <summary>Прихована вкладка: технічні відомості, діагностика, журнали помилок.</summary>
    public class DeveloperPage : Observable
    {
        const int TailBytes = 256 * 1024, MaxErrorLines = 200;

        readonly LauncherApp app;
        readonly MainViewModel main;
        string tech = "", memory = "", java = "", diagnostics = "", errors = "";

        public Command RefreshCommand { get; private set; }
        public Command DiagnoseCommand { get; private set; }
        public Command JavaCommand { get; private set; }
        public Command ErrorsCommand { get; private set; }
        public Command CopyCommand { get; private set; }
        public Command LogCommand { get; private set; }
        public Command FolderCommand { get; private set; }
        public Command DisableCommand { get; private set; }
        public List<Choice> Scales { get; private set; }

        public DeveloperPage(LauncherApp app, MainViewModel main)
        {
            this.app = app;
            this.main = main;
            Scales = new List<Choice> { new Choice("90", "90%"), new Choice("100", "100%"), new Choice("110", "110%") };
            RefreshCommand = new Command(Refresh);
            DiagnoseCommand = new Command(Diagnose);
            JavaCommand = new Command(FindJava);
            ErrorsCommand = new Command(ReadErrors);
            CopyCommand = new Command(Copy);
            LogCommand = new Command(app.Ui.ShowLog);
            FolderCommand = new Command(() =>
            {
                var dir = Path.GetDirectoryName(app.LogPath);
                Directory.CreateDirectory(dir);
                app.Ui.Open(dir);
            });
            DisableCommand = new Command(main.DisableDeveloperMode);
        }

        public string TechText { get { return tech; } private set { Set(ref tech, value); } }
        public string MemoryText { get { return memory; } private set { Set(ref memory, value); } }
        public string JavaText { get { return java; } private set { Set(ref java, value); } }
        public string DiagnosticsText { get { return diagnostics; } private set { Set(ref diagnostics, value); } }
        public string ErrorsText { get { return errors; } private set { Set(ref errors, value); } }

        public bool Particles
        {
            get { return app.Config.DevParticles; }
            set { app.Config.DevParticles = value; app.Config.Save(); Raise(); main.Appearance(); }
        }

        public bool Blur
        {
            get { return app.Config.DevBlur; }
            set { app.Config.DevBlur = value; app.Config.Save(); Raise(); main.Appearance(); }
        }

        public string Scale
        {
            get { return app.Config.UiScale.ToString(); }
            set
            {
                int percent;
                if (!int.TryParse(value, out percent)) return;
                app.Config.UiScale = percent; app.Config.Save(); Raise(); main.Appearance();
            }
        }

        public void Refresh()
        {
            var text = new StringBuilder();
            Action<string, object> line = (name, value) => text.Append(name).Append(": ").Append(value).AppendLine();
            line("MyLauncher", app.AppVersion);
            line(I18n.T("Середовище .NET"), Environment.Version);
            line("Windows / OS", Platform.OsVersion + (Platform.Is64Bit ? " x64" : " x86"));
            line(I18n.T("Процес"), IntPtr.Size == 8 ? "64-bit" : "32-bit");
            var cpu = Performance.CpuName();
            line("CPU", (cpu.Length > 0 ? cpu + ", " : "") + I18n.T("ядер: {n}", "n", Environment.ProcessorCount));
            var h = main.Hardware;
            line("GPU (WPF tier)", h == null || h.GpuTier < 0 ? "—" : h.GpuTier.ToString());
            line(I18n.T("Плавні переходи та анімації"), app.Config.Motion + " → " + (main.FullEffects ? PerfRating.Full : PerfRating.Light));
            line(I18n.T("Запуск лаунчера, мс"), main.StartupMs > 0 ? main.StartupMs.ToString() : "—");
            line(I18n.T("Папка гри"), app.GameDir);
            line(I18n.T("Файл налаштувань"), app.Storage.ConfigPath);
            line(I18n.T("Тема"), app.Config.Theme);
            line(I18n.T("Портативний режим"), app.Storage.Portable ? I18n.T("Так") : I18n.T("Ні"));
            TechText = text.ToString().TrimEnd();

            var m = LauncherApp.Memory();
            using (var process = Process.GetCurrentProcess())
                MemoryText = string.Join(Environment.NewLine,
                    I18n.T("ОЗП: вільно {free} з {total} ГБ", "free", m[1].ToString("0.0"), "total", m[0].ToString("0.0")),
                    I18n.T("Лаунчер займає: {size}", "size", Files.Human(process.WorkingSet64)),
                    I18n.T("Керована пам'ять: {size}", "size", Files.Human(GC.GetTotalMemory(false))),
                    I18n.T("Грі можна віддати до {max} ГБ", "max", LauncherApp.MaxRam));
        }

        void FindJava()
        {
            JavaText = I18n.T("Шукаю Java...");
            var gameDir = app.GameDir;
            var custom = app.Config.JavaPath;
            app.Run(() =>
            {
                var found = new List<string>();
                if (custom.Length > 0) found.Add(custom);
                var runtime = Path.Combine(gameDir, "runtime");
                if (Directory.Exists(runtime))
                    foreach (var component in Directory.GetDirectories(runtime))
                    {
                        var exe = JavaRuntimes.Executable(gameDir, Path.GetFileName(component));
                        if (exe != null) found.Add(exe);
                    }
                found.AddRange(JavaLocator.FindInstalled());
                return string.Join(Environment.NewLine, found.Distinct().Select(path =>
                {
                    var info = JavaInfo.Inspect(path);
                    var what = info.Major > 0 ? "Java " + info.Major + (info.Is64Bit ? " x64" : " x86") + (info.OpenJ9 ? " OpenJ9" : "") : I18n.T("не запускається");
                    return what + " — " + path;
                }));
            }, text => JavaText = text.Length > 0 ? text : I18n.T("Java не знайдено."));
        }

        void Diagnose()
        {
            DiagnosticsText = I18n.T("Перевіряю...");
            var gameDir = app.GameDir;
            var config = app.Storage.ConfigPath;
            var version = app.Config.Version;
            app.Run(() =>
            {
                var report = new List<string>();
                Action<bool, string> add = (ok, text) => report.Add((ok ? "✓ " : "✗ ") + text);
                add(Writable(gameDir), I18n.T("Запис у папку гри"));
                add(Readable(config), I18n.T("Файл налаштувань читається"));
                long free = -1;
                try { free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(gameDir))).AvailableFreeSpace; }
                catch (Exception e) { app.Log(e.Message); }
                add(free > 2L << 30, I18n.T("Вільне місце на диску: {size}", "size", free < 0 ? "—" : Files.Human(free)));
                add(version.Length > 0 && VersionCatalog.IsInstalled(gameDir, version), I18n.T("Вибрана версія встановлена: {v}", "v", version.Length > 0 ? version : "—"));
                bool online;
                try { online = app.Http.Send("GET", VersionCatalog.ManifestUrl, null, null, null, 15).Ok; }
                catch (IOException) { online = false; }
                add(online, I18n.T("Сервери Mojang доступні"));
                return string.Join(Environment.NewLine, report);
            }, text => DiagnosticsText = text);
        }

        static bool Writable(string dir)
        {
            var probe = Path.Combine(dir, ".write-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool Readable(string config)
        {
            try
            {
                if (File.Exists(config)) Json.ReadFile(config);
                return true;
            }
            catch (FormatException) { return false; }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        void ReadErrors()
        {
            ErrorsText = I18n.T("Перевіряю...");
            var gameDir = app.GameDir;
            var launcher = app.LogPath;
            app.Run(() =>
            {
                var report = new StringBuilder();
                Section(report, "launcher.log", ErrorLines(launcher));
                Section(report, "latest.log", ErrorLines(Path.Combine(Path.Combine(gameDir, "logs"), "latest.log")));
                var crashes = Path.Combine(gameDir, "crash-reports");
                if (Directory.Exists(crashes))
                    Section(report, "crash-reports", new DirectoryInfo(crashes).GetFiles("*.txt")
                        .OrderByDescending(f => f.LastWriteTimeUtc).Take(5).Select(f => f.Name).ToList());
                return report.ToString().TrimEnd();
            }, text => ErrorsText = text.Length > 0 ? text : I18n.T("Помилок у журналах не знайдено."));
        }

        static void Section(StringBuilder report, string title, IList<string> lines)
        {
            if (lines.Count == 0) return;
            report.Append("── ").Append(title).AppendLine(" ──");
            foreach (var line in lines) report.AppendLine(line);
        }

        static readonly string[] ErrorMarks = { "Exception", "ERROR", "FATAL", "Error:", "Помилка", "Не вдалося", "   at " };

        /// <summary>Рядки з помилками з кінця файлу (великі журнали цілком не читаються).</summary>
        public static List<string> ErrorLines(string path)
        {
            try
            {
                if (!File.Exists(path)) return new List<string>();
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (stream.Length > TailBytes) stream.Seek(-TailBytes, SeekOrigin.End);
                    using (var reader = new StreamReader(stream, Encoding.UTF8))
                    {
                        var found = new List<string>();
                        string line;
                        while ((line = reader.ReadLine()) != null)
                            if (ErrorMarks.Any(mark => line.Contains(mark))) found.Add(line);
                        return found.Skip(Math.Max(0, found.Count - MaxErrorLines)).ToList();
                    }
                }
            }
            catch (IOException) { return new List<string>(); }
            catch (UnauthorizedAccessException) { return new List<string>(); }
        }

        void Copy()
        {
            Refresh();
            app.Ui.CopyText(string.Join(Environment.NewLine + Environment.NewLine,
                new[] { TechText, MemoryText, JavaText, DiagnosticsText }.Where(t => t.Length > 0)));
            app.Info(I18n.T("Розробник"), I18n.T("Звіт скопійовано в буфер обміну."));
        }
    }
}
